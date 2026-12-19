using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using Prism.Commands;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Utils;
using WDE.DatabaseEditors.CustomCommands;
using WDE.DatabaseEditors.Data.Interfaces;
using WDE.DatabaseEditors.Data.Structs;
using WDE.DatabaseEditors.Models;
using WDE.DatabaseEditors.Utils;
using WDE.Module.Attributes;

namespace WDE.DatabaseEditors.ViewModels;

[UniqueProvider]
public interface IMetaColumnsSupportService
{
    (ICommand, string) GenerateCommand(ViewModelBase? viewModel, DataDatabaseType database, string metaColumn, DatabaseEntity entity, DatabaseKey realKey);
}

[AutoRegister]
[SingleInstance]
public class MetaColumnsSupportService : IMetaColumnsSupportService
{
    private readonly ITableEditorPickerService tableEditorPickerService;
    private readonly ITableDefinitionProvider definitionProvider;
    private readonly IRemoteConnectorService remoteConnectorService;
    private readonly IDatabaseTableCommandService commandService;
    private readonly IMangosConditionService mangosConditionService;
    private readonly IMangosUnitConditionService mangosUnitConditionService;
    private readonly WDE.Common.Services.IdGenerator.IIdGeneratorService idGenerator;
    private readonly IWorldPositionPickerService positionPicker;

    public MetaColumnsSupportService(ITableEditorPickerService tableEditorPickerService,
        ITableDefinitionProvider definitionProvider,
        IRemoteConnectorService remoteConnectorService,
        IDatabaseTableCommandService commandService,
        IMangosConditionService mangosConditionService,
        IMangosUnitConditionService mangosUnitConditionService,
        WDE.Common.Services.IdGenerator.IIdGeneratorService idGenerator,
        IWorldPositionPickerService positionPicker)
    {
        this.positionPicker = positionPicker;
        this.idGenerator = idGenerator;
        this.tableEditorPickerService = tableEditorPickerService;
        this.definitionProvider = definitionProvider;
        this.remoteConnectorService = remoteConnectorService;
        this.commandService = commandService;
        this.mangosConditionService = mangosConditionService;
        this.mangosUnitConditionService = mangosUnitConditionService;
    }
    
    public (ICommand, string) GenerateCommand(ViewModelBase? viewModel, DataDatabaseType database, string metaColumn, DatabaseEntity entity, DatabaseKey realKey)
    {
        if (metaColumn.StartsWith("table:"))
        {
            var parts = metaColumn.Substring(6).Split(';');
            if (parts.Length < 2)
                throw new NotSupportedException("Invalid table meta column: " + metaColumn + ". Expected `table:<tableName>;<condition>(;<keys>)?`");
            var table = DatabaseTable.Parse(parts[0], database);
            var condition = parts[1];
            var keyParts = parts.Length == 3 ? parts[2].Split(',') : new string[]{};
            // a button into a table without an editor for this core did nothing at all (cmangos creature_template's
            // "On-Kill Reputation", "Pet Level Stats"...): disabled instead
            bool available = definitionProvider.GetDefinitionByTableName(table) != null;
            return (new DelegateCommand(
                () =>
                {
                    var newCondition = entity.FillTemplate(condition);
                    tableEditorPickerService.ShowTable(table, newCondition, keyParts.Length == 0 ? null : new DatabaseKey(keyParts.Select(key => entity.GetTypedValueOrThrow<long>(new ColumnFullName(null, key))))).ListenErrors();
                }, () => available), available ? "Open" : "No editor for this table yet");
        }
        if (metaColumn.StartsWith("tableByKey:"))
        {
            var table = DatabaseTable.Parse(metaColumn.Substring(11, metaColumn.IndexOf(";") - 11), database);
            var key = metaColumn.Substring(metaColumn.IndexOf(";") + 1);
            bool available = definitionProvider.GetDefinitionByTableName(table) != null;
            return (new DelegateCommand(() =>
            {
                tableEditorPickerService.ShowTable(table, null, new DatabaseKey(entity.GetTypedValueOrThrow<long>(new ColumnFullName(null, key)))).ListenErrors();
            }, () => available), available ? "Open" : "No editor for this table yet");
        }
        if (metaColumn.StartsWith("one2one:"))
        {
            var table = DatabaseTable.Parse(metaColumn.Substring(8), database);
            return (new DelegateCommand(
                () =>
                {
                    tableEditorPickerService.ShowForeignKey1To1(table, entity.Key).ListenErrors();
                }, () => !entity.Phantom), "Open");
        }
        if (metaColumn.StartsWith("one2one_dynamic_key:"))
        {
            var table = DatabaseTable.Parse(metaColumn.Substring(20), database);
            return (new DelegateCommand(
                () =>
                {
                    var definition = definitionProvider.GetDefinitionByTableName(table);
                    if (definition == null)
                        throw new UnsupportedTableException(table);
                    var generatedKey = entity.ForceGenerateKey(definition);
                    tableEditorPickerService.ShowForeignKey1To1(table, generatedKey).ListenErrors();
                }, () => !entity.Phantom), "Open");
        }
        if (metaColumn.StartsWith("invoke:"))
        {
            var command = metaColumn.Substring(7);
            return (new AsyncAutoCommand(
                () =>
                {
                    var result = entity.FillTemplate(command);
                    return remoteConnectorService.ExecuteCommand(new AnonymousRemoteCommand(result));
                }, () => !entity.Phantom), "Invoke");
        }
        if (metaColumn.StartsWith("command:"))
        {
            var commandName = metaColumn.Substring(8);
            string text = "⏩";
            if (commandName.Contains(":"))
            {
                var colon = commandName.IndexOf(":", StringComparison.Ordinal);
                text = commandName.Substring(colon + 1);
                commandName = commandName.Substring(0, colon);
            }
            var command = commandService.FindCommand(commandName);
            if (command == null || viewModel == null)
                return (new AlwaysDisabledCommand(), "(invalid)");

            var definition = new DatabaseCommandDefinitionJson() { CommandId = commandName };
            
            return (new AsyncAutoCommand(async () =>
            {
                await command.Process(definition, new DatabaseTableData(viewModel.TableDefinition, viewModel.Entities), entity, viewModel);
            }, () => command.CanExecute(definition, entity, viewModel)), text);
        }

        if (metaColumn.StartsWith(PositionPickColumns.MetaPrefix))
        {
            // pick_position:<x>,<y>,<z>,<orientation or empty>[;map=<map column>] - see PositionPickColumns
            var spec = metaColumn.Substring(PositionPickColumns.MetaPrefix.Length).Split(';');
            var columns = spec[0].Split(',');
            var xColumn = ColumnFullName.Parse(columns[0]);
            var yColumn = ColumnFullName.Parse(columns[1]);
            var zColumn = ColumnFullName.Parse(columns[2]);
            ColumnFullName? oColumn = columns.Length > 3 && columns[3] != "" ? ColumnFullName.Parse(columns[3]) : null;
            ColumnFullName? mapColumn = spec.Skip(1).FirstOrDefault(p => p.StartsWith("map=")) is { } m ? ColumnFullName.Parse(m.Substring(4)) : null;
            return (new AsyncAutoCommand(async () =>
            {
                long? map = mapColumn is { } mc ? entity.GetTypedValueOrThrow<long>(mc) : null;
                var picked = await positionPicker.PickPosition(new WorldPositionPickRequest
                {
                    Title = viewModel?.Title,
                    MapId = map.HasValue ? (int)map.Value : null,
                    Initial = new System.Numerics.Vector3(GetFloat(entity, xColumn), GetFloat(entity, yColumn), GetFloat(entity, zColumn)),
                    InitialOrientation = oColumn is { } oc ? GetFloat(entity, oc) : null,
                    WithOrientation = oColumn != null
                });
                if (picked is not { } p)
                    return;
                using var bulk = viewModel?.BulkEdit("Pick position"); // one undo step
                SetFloat(entity, xColumn, p.X);
                SetFloat(entity, yColumn, p.Y);
                SetFloat(entity, zColumn, p.Z);
                if (oColumn is { } o && p.HasOrientation)
                    SetFloat(entity, o, p.Orientation);
                if (mapColumn is { } mapC && map != p.MapId)
                    entity.SetTypedCellOrThrow(mapC, (long)p.MapId);
            }, () => positionPicker.IsSupported), "Pick from 3D");
        }

        if (metaColumn.StartsWith("mangos_conditions:"))
        {
            // cmangos style conditions: the referenced column holds a conditions.condition_entry
            // id and the whole tree is edited in memory; the pending edit is stashed on the
            // entity and exported by the query generator together with the row.
            // Optional actor context (what the core passes as the condition's source/target):
            //   mangos_conditions:<column>[;source=<text>][;target=<text>]
            // target present without source = the core passes no source object there.
            var spec = metaColumn.Substring("mangos_conditions:".Length).Split(';');
            var conditionIdColumn = ColumnFullName.Parse(spec[0]);
            string? sourceActor = null, targetActor = null;
            foreach (var part in spec.Skip(1))
            {
                if (part.StartsWith("source="))
                    sourceActor = part.Substring("source=".Length);
                else if (part.StartsWith("target="))
                    targetActor = part.Substring("target=".Length);
            }
            var sourceTarget = targetActor == null ? null : new MangosConditionSourceTarget(targetActor, sourceActor);
            return (new AsyncAutoCommand(async () =>
            {
                var currentRoot = (uint)entity.GetTypedValueOrThrow<long>(conditionIdColumn);
                var pending = entity.GetMangosConditions(conditionIdColumn);
                var known = pending?.KnownLines ?? await mangosConditionService.LoadConditionsClosure(currentRoot);

                // the unsaved condition edits of the document's other cells aren't in the database yet: give them to the
                // service too, or two cells creating the same content INSERT it twice (duplicate key on save). Only
                // this cell's rows (known) are deleted on save.
                var otherPending = viewModel?.Entities
                    .SelectMany(e => e.MangosConditions?.Where(c => !(ReferenceEquals(e, entity) && c.Key == conditionIdColumn))
                                     .SelectMany(c => c.Value.KnownLines) ?? Enumerable.Empty<IMangosConditionLine>())
                    .ToList() ?? new List<IMangosConditionLine>();
                var everything = otherPending.Count == 0
                    ? known
                    : known.Concat(otherPending).GroupBy(l => l.ConditionEntry).Select(g => g.First()).ToList();
                // new rows are numbered firstFree, firstFree + 1, ... by the editor: above every unsaved row of the
                // document, and told to the generator, so another cell's new rows can't take the same entries
                var localMax = everything.Count == 0 ? 0 : everything.Max(l => l.ConditionEntry);
                var firstFreeEntry = await mangosConditionService.GetFirstFreeConditionEntry(localMax);
                var result = await mangosConditionService.EditConditionTree(currentRoot, everything, firstFreeEntry,
                    customTitle: null, sourceTarget: sourceTarget);
                if (result == null)
                    return;
                // Accept without changes: same root, and every row it would write is already there as it is - no edit
                // (it marked the document modified and rewrote the shared rows with identical values)
                if (result.RootEntry == currentRoot && result.Lines.All(line => known.Any(k => SameConditionLine(k, line))))
                    return;
                var maxAssigned = result.Lines.Count == 0 ? 0 : result.Lines.Max(l => l.ConditionEntry);
                if (maxAssigned >= firstFreeEntry)
                    idGenerator.MarkUsed(new WDE.Common.Services.IdGenerator.MangosConditionEntryIdType(), firstFreeEntry, maxAssigned);

                var affectedEntries = known.Select(l => l.ConditionEntry)
                    .Concat(result.Lines.Select(l => l.ConditionEntry))
                    .Concat(pending?.AffectedEntries ?? (IReadOnlyList<uint>)Array.Empty<uint>())
                    .Distinct()
                    .Except(result.KeepEntries) // still used by other conditions
                    .ToList();

                // a row the previous unsaved edit of this cell created and this one reuses is in nobody's INSERT any
                // more once this change replaces that one: write it again, or the tree points at a missing row
                var previousPending = pending?.Lines.Select(l => l.ConditionEntry).ToHashSet() ?? new HashSet<uint>();
                // ...and so is a row another cell's unsaved edit writes: that edit can still change, this one must not
                // end up pointing at nothing (each change deletes its rows before inserting, writing it twice is fine)
                foreach (var otherEntity in viewModel?.Entities ?? Enumerable.Empty<DatabaseEntity>())
                    foreach (var other in otherEntity.MangosConditions ?? new Dictionary<ColumnFullName, MangosConditionsChange>())
                        if (!(ReferenceEquals(otherEntity, entity) && other.Key == conditionIdColumn))
                            foreach (var line in other.Value.Lines)
                                previousPending.Add(line.ConditionEntry);
                var carried = result.ReusedLines.Where(l => previousPending.Contains(l.ConditionEntry)).ToList();
                var toWrite = result.Lines.Concat(carried).ToList();
                var reusedFromDatabase = result.ReusedLines.Where(l => !previousPending.Contains(l.ConditionEntry)).ToList();
                // one undo step for the tree and its root id (it took two Ctrl+Z, the first left the tree change behind)
                using var bulk = viewModel?.BulkEdit("Edit conditions");
                entity.SetMangosConditions(conditionIdColumn, new MangosConditionsChange(toWrite,
                    affectedEntries.Concat(carried.Select(l => l.ConditionEntry)).Distinct().ToList(), reusedFromDatabase));
                entity.SetTypedCellOrThrow(conditionIdColumn, (long)result.RootEntry);
            }), "Edit");
        }

        if (metaColumn.StartsWith("mangos_unit_conditions:"))
        {
            // cmangos unit_condition: the referenced column holds a unit_condition.Id
            // (-1 = no condition); the edited row is stashed on the entity and exported
            // by the query generator together with the row
            var idColumn = ColumnFullName.Parse(metaColumn.Substring("mangos_unit_conditions:".Length));
            return (new AsyncAutoCommand(async () =>
            {
                var currentId = (int)entity.GetTypedValueOrThrow<long>(idColumn);
                var pending = entity.GetMangosUnitConditions(idColumn);
                var line = pending?.Line ?? (currentId is -1 or 0
                    ? null
                    : await mangosUnitConditionService.LoadUnitCondition(currentId));

                var suggestedId = await mangosUnitConditionService.GetFreeUnitConditionId(pending?.Line.Id ?? 0);

                var edited = await mangosUnitConditionService.EditUnitConditionInMemory(line, suggestedId);
                if (edited == null)
                    return;
                // accepted without changes: not an edit (it marked the document modified, with nothing to save)
                if (line != null && SameUnitCondition(line, edited))
                    return;

                var affectedIds = (pending?.AffectedIds ?? (IReadOnlyList<int>)Array.Empty<int>())
                    .Concat(line != null ? new[] { line.Id } : Array.Empty<int>())
                    .Append(edited.Id)
                    .Distinct()
                    .ToList();

                using var bulk = viewModel?.BulkEdit("Edit unit condition");
                entity.SetMangosUnitConditions(idColumn, new MangosUnitConditionChange(edited, affectedIds));
                entity.SetTypedCellOrThrow(idColumn, (long)edited.Id);
            }), "Edit");
        }

        if (metaColumn.StartsWith("picker"))
        {
            if (viewModel == null)
                return  (new AlwaysDisabledCommand(), "⬅");
            return (new DelegateCommand(() =>
            {
                viewModel.TryPick(entity);
            }), "⬅");
        }

        return (new AlwaysDisabledCommand(), "(invalid)");
    }

    private static bool SameUnitCondition(IMangosUnitConditionLine a, IMangosUnitConditionLine b)
    {
        if (a.Id != b.Id || a.Flags != b.Flags)
            return false;
        for (int i = 0; i < IMangosUnitConditionLine.ClausesCount; i++)
        {
            var x = a.GetClause(i);
            var y = b.GetClause(i);
            if (x.Variable != y.Variable || x.Op != y.Op || x.Value != y.Value)
                return false;
        }
        return true;
    }

    // comments are ignored: the editor generates one for rows stored without, so those always looked changed
    private static bool SameConditionLine(IMangosConditionLine a, IMangosConditionLine b) =>
        a.ConditionEntry == b.ConditionEntry && a.ConditionType == b.ConditionType &&
        a.Value1 == b.Value1 && a.Value2 == b.Value2 && a.Value3 == b.Value3 && a.Value4 == b.Value4 &&
        a.Flags == b.Flags;

    // position columns are "float" in the definitions, but a few tables store them as double
    private static float GetFloat(DatabaseEntity entity, ColumnFullName column)
    {
        try
        {
            return entity.GetTypedValueOrThrow<float>(column);
        }
        catch (Exception)
        {
            return (float)entity.GetTypedValueOrThrow<double>(column);
        }
    }

    private static void SetFloat(DatabaseEntity entity, ColumnFullName column, float value)
    {
        try
        {
            entity.SetTypedCellOrThrow(column, value);
        }
        catch (Exception)
        {
            entity.SetTypedCellOrThrow(column, (double)value);
        }
    }
}
