using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Modules;
using WDE.Common.Services.MessageBox;
using WDE.Common.Utils;
using WDE.DatabaseEditors.Data.Interfaces;
using WDE.DatabaseEditors.Data.Structs;
using WDE.DatabaseEditors.Services;
using WDE.Module.Attributes;

namespace WDE.DatabaseEditors.Data
{
    [SingleInstance]
    [AutoRegister]
    public class TableDefinitionProvider : ITableDefinitionProvider, IGlobalAsyncInitializer
    {
        private readonly ITableDefinitionDeserializer serializationProvider;
        private readonly Lazy<ITableDefinitionJsonProvider> jsonProvider;
        private readonly ICurrentCoreVersion currentCoreVersion;
        private readonly IMessageBoxService messageBoxService;
        private readonly Lazy<IDatabaseQueryExecutor> queryExecutor;
        private readonly List<DatabaseTableDefinitionJson> incompatibleDefinitionList = new();
        private readonly Dictionary<DatabaseTable, DatabaseTableDefinitionJson> incompatibleDefinitions = new();
        private readonly Dictionary<DatabaseTable, DatabaseTableDefinitionJson> definitions = new();
        private readonly Dictionary<DatabaseTable, DatabaseTableDefinitionJson> definitionsOfFiles = new();
        private readonly Dictionary<DatabaseTable, DatabaseTableDefinitionJson> definitionsByTableName = new();
        private readonly Dictionary<DatabaseTable, DatabaseTableDefinitionJson> definitionsByForeignTableName = new();

        private CancellationTokenSource? cancellationTokenSource;

        public TableDefinitionProvider(ITableDefinitionDeserializer serializationProvider,
            Lazy<ITableDefinitionJsonProvider> jsonProvider,
            ICurrentCoreVersion currentCoreVersion,
            IMessageBoxService messageBoxService,
            Lazy<IDatabaseQueryExecutor> queryExecutor)
        {
            this.serializationProvider = serializationProvider;
            this.jsonProvider = jsonProvider;
            this.currentCoreVersion = currentCoreVersion;
            this.messageBoxService = messageBoxService;
            this.queryExecutor = queryExecutor;
        }

        private async Task LoadDefinitions(bool invokeEvent, CancellationToken token)
        {
            var references = await jsonProvider.Value.GetDefinitionReferences();
            var definitionSources = await jsonProvider.Value.GetDefinitionSources();

            Dictionary<string, List<DatabaseTableReferenceJson>> fileToExtraCompatibility = new();
            foreach (var source in references)
            {
                try
                {
                    var reference =
                        serializationProvider.DeserializeTableDefinition<DatabaseTableReferenceJson>(source.content);
                    if (!fileToExtraCompatibility.ContainsKey(reference.File))
                        fileToExtraCompatibility[reference.File] = new List<DatabaseTableReferenceJson>();
                    fileToExtraCompatibility[reference.File].Add(reference);
                }
                catch (Exception e)
                {
                    ShowLoadingError(source.file, e);
                }
            }

            bool IsCompatible(DatabaseTableDefinitionJson definition, string file) => definition.Compatibility.Contains(currentCoreVersion.Current.Tag) ||
                fileToExtraCompatibility.TryGetValue(file, out var reference) && reference.Any(r => r.Compatibility == currentCoreVersion.Current.Tag);

            // before anything is cleared, because others can ask for definitions during the queries
            var databaseColumns = await LoadColumnsOfOptionalParts(definitionSources, IsCompatible);

            if (token.IsCancellationRequested)
                return;

            incompatibleDefinitionList.Clear();
            incompatibleDefinitions.Clear();
            definitions.Clear();
            definitionsOfFiles.Clear();
            definitionsByTableName.Clear();
            definitionsByForeignTableName.Clear();

            foreach (var source in definitionSources)
            {
                try
                {
                    if (string.IsNullOrEmpty(source.content))
                        continue;

                    var definition =
                        serializationProvider.DeserializeTableDefinition<DatabaseTableDefinitionJson>(source.content);

                    if (IsCompatible(definition, source.file))
                    {
                        var ofFile = definition;
                        if (definition.HasOptionalParts())
                        {
                            ofFile = serializationProvider.DeserializeTableDefinition<DatabaseTableDefinitionJson>(source.content);
                            Complete(ofFile, source.file);
                        }
                        definitionsOfFiles[ofFile.Id] = ofFile;
                        if (!definition.FitTo(databaseColumns.GetValueOrDefault))
                            continue;
                    }

                    Complete(definition, source.file);

                    if (IsCompatible(definition, source.file))
                    {
                        definitions[new DatabaseTable(definition.DataDatabaseType, definition.TableName)] = definition;
                        definitionsByTableName[new DatabaseTable(definition.DataDatabaseType, definition.TableName)] = definition;
                        if (definition.ForeignTable != null)
                        {
                            foreach (var foreign in definition.ForeignTable)
                                definitionsByForeignTableName[new DatabaseTable(definition.DataDatabaseType, foreign.TableName)] = definition;
                        }
                    }
                    else
                    {
                        incompatibleDefinitions[new DatabaseTable(definition.DataDatabaseType, definition.TableName)] = definition;
                        incompatibleDefinitionList.Add(definition);
                    }
                }
                catch (Exception e)
                {
                    ShowLoadingError(source.file, e);
                }
            }
            if (invokeEvent)
                DefinitionsChanged?.Invoke();
        }

        /// <summary>Fills in what the file leaves out.</summary>
        private static void Complete(DatabaseTableDefinitionJson definition, string file)
        {
            if (string.IsNullOrEmpty(definition.MultiSolutionName))
                definition.MultiSolutionName = definition.Name;

            if (string.IsNullOrEmpty(definition.SingleSolutionName))
                definition.SingleSolutionName = definition.Name;

            if (string.IsNullOrEmpty(definition.IconPath))
                definition.IconPath = "Icons/document_table.png";

            definition.TableColumns = new Dictionary<ColumnFullName, DatabaseColumnJson>();
            foreach (var group in definition.Groups)
            {
                foreach (var column in group.Fields)
                {
                    definition.TableColumns[column.DbColumnFullName] = column;
                }
            }

            definition.FileName = file;
            definition.AbsoluteFileName = new FileInfo(file).FullName;

            if (definition.ForeignTable != null)
            {
                definition.ForeignTableByName = new Dictionary<string, DatabaseForeignTableJson>();
                foreach (var foreign in definition.ForeignTable)
                {
                    definition.ForeignTableByName[foreign.TableName] = foreign;
                }
            }
        }

        /// <returns>the columns which the database has, no entry = not known</returns>
        private async Task<Dictionary<DatabaseTable, IReadOnlySet<string>?>> LoadColumnsOfOptionalParts(IEnumerable<(string file, string content)> sources,
            Func<DatabaseTableDefinitionJson, string, bool> isCompatible)
        {
            var columns = new Dictionary<DatabaseTable, IReadOnlySet<string>?>();
            foreach (var (file, content) in sources)
            {
                // (most files have none, and need not be read twice)
                if (string.IsNullOrEmpty(content) || !content.Contains("\"optional\""))
                    continue;
                try
                {
                    var definition = serializationProvider.DeserializeTableDefinition<DatabaseTableDefinitionJson>(content);
                    if (!isCompatible(definition, file) || !queryExecutor.Value.IsConnected(definition))
                        continue;
                    foreach (var table in definition.TablesWithOptionalParts())
                        if (!columns.ContainsKey(table))
                            columns[table] = (await queryExecutor.Value.GetTableColumns(table.Database, table.Table)).Select(c => c.ColumnName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                }
                catch (Exception e)
                {
                    // faults of the file are told when it is loaded
                    LOG.LogError(e, "Can't tell which optional columns the database has: " + file);
                }
            }
            return columns;
        }

        public async Task Initialize()
        {
            await LoadDefinitions(false, default);
            jsonProvider.Value.FilesChanged += OnSourceFileChanged;
        }

        private void OnSourceFileChanged()
        {
            cancellationTokenSource?.Cancel();
            cancellationTokenSource = new();
            LoadDefinitions(true, cancellationTokenSource.Token).ListenErrors();
        }

        private void ShowLoadingError(string sourceFile, Exception e)
        {
            LOG.LogError(e);
            messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
                    .SetTitle("Error")
                    .SetMainInstruction("Cannot load table definition")
                    .SetContent("Can't load table definition: " + sourceFile+".\n\n" + e.ToString())
                    .WithOkButton(true)
                    .Build())
                .ListenErrors();
        }

        public IEnumerable<string>? CoreCompatibility(DatabaseTable definitionId)
        {
            if (incompatibleDefinitions.TryGetValue(definitionId, out var definition))
                return definition.Compatibility;
            return null;
        }

        public DatabaseTableDefinitionJson? GetDefinitionByTableName(DatabaseTable? tableName)
        {
            if (tableName == null)
                return null;
            
            if (definitionsByTableName.TryGetValue(tableName.Value, out var definition))
                return definition;
            
            return null;
        }
        
        public DatabaseTableDefinitionJson? GetDefinitionByForeignTableName(DatabaseTable? tableName)
        {
            if (tableName == null)
                return null;
            
            if (definitionsByForeignTableName.TryGetValue(tableName.Value, out var definition))
                return definition;
            
            return null;
        }

        public IEnumerable<DatabaseTableDefinitionJson> IncompatibleDefinitions => incompatibleDefinitions.Values;
        public IEnumerable<DatabaseTableDefinitionJson> AllDefinitions =>
            definitionsOfFiles.Values.Concat(incompatibleDefinitionList);
        public IEnumerable<DatabaseTableDefinitionJson> Definitions => definitions.Values;
        public IEnumerable<DatabaseTableDefinitionJson> DefinitionsOfFiles => definitionsOfFiles.Values;
        public event Action? DefinitionsChanged;
    }
}
