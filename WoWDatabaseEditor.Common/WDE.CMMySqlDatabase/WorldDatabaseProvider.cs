using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Prism.Events;
using Prism.Ioc;
using WDE.Common.Database;
using WDE.Common.Events;
using WDE.Common.Services;
using WDE.Common.Services.MessageBox;
using WDE.Common.Tasks;
using WDE.CMMySqlDatabase.Sqlite;
using WDE.Module.Attributes;
using WDE.MySqlDatabaseCommon.Database.World;
using WDE.MySqlDatabaseCommon.Providers;

namespace WDE.CMMySqlDatabase
{
    [AutoRegister]
    [SingleInstance]
    public class WorldDatabaseProvider : WorldDatabaseDecorator, IMangosDatabaseProvider
    {
        private readonly ILoadingEventAggregator loadingEventAggregator;
        private readonly IMainThread mainThread;

        private IMangosDatabaseProvider? mangosImpl = null;
        
        public WorldDatabaseProvider(DatabaseResolver databaseResolver,
            NullWorldDatabaseProvider nullWorldDatabaseProvider,
            IWorldDatabaseSettingsProvider settingsProvider,
            IMessageBoxService messageBoxService,
            ILoadingEventAggregator loadingEventAggregator,
            IMainThread mainThread,
            IEventAggregator eventAggregator,
            IContainerProvider containerProvider) : base(nullWorldDatabaseProvider)
        {
            this.loadingEventAggregator = loadingEventAggregator;
            this.mainThread = mainThread;
            if (settingsProvider.Settings.IsEmpty)
            {
                PublishLoadedEvent();
                return;
            }

            try
            {
                SqliteConnections.ThrowIfMissing(settingsProvider.Settings);
                var cachedDatabase = containerProvider.Resolve<CachedDatabaseProvider>((typeof(IAsyncDatabaseProvider), databaseResolver.ResolveWorld()));
                cachedDatabase.TryConnect();
                impl = cachedDatabase;
                mangosImpl = databaseResolver.ResolveMangosWorld();
            }
            catch (Exception e)
            {
                impl = nullWorldDatabaseProvider;
                PublishLoadedEvent();
                messageBoxService.ShowDialog(new MessageBoxFactory<bool>().SetTitle("Database error")
                    .SetIcon(MessageBoxIcon.Error)
                    .SetMainInstruction("Couldn't connect to the database")
                    .SetContent(e.Message)
                    .WithOkButton(true)
                    .Build());
            }
        }

        private void PublishLoadedEvent()
        {
            mainThread.Dispatch(loadingEventAggregator.Publish<DatabaseLoadedEvent>);
        }

        public Task<IReadOnlyList<IDbScriptRandomTemplate>?> GetScriptRandomTemplates(uint id, IMangosDatabaseProvider.RandomTemplateType type)
        {
            return mangosImpl?.GetScriptRandomTemplates(id, type) ?? Task.FromResult<IReadOnlyList<IDbScriptRandomTemplate>?>(null);
        }

        public Task<ICreatureAiSummon?> GetCreatureAiSummon(uint entry)
        {
            return mangosImpl?.GetCreatureAiSummon(entry) ?? Task.FromResult<ICreatureAiSummon?>(null);
        }

        public Task<IReadOnlyList<IDbScriptLine>> GetDbScript(string tableName, uint id)
        {
            return mangosImpl?.GetDbScript(tableName, id) ?? Task.FromResult<IReadOnlyList<IDbScriptLine>>(new List<IDbScriptLine>());
        }

        public Task<IReadOnlyList<uint>> GetDbScriptIds(string tableName)
        {
            return mangosImpl?.GetDbScriptIds(tableName) ?? Task.FromResult<IReadOnlyList<uint>>(new List<uint>());
        }

        public Task<IReadOnlyList<IMangosConditionLine>> GetConditionsByEntries(IReadOnlyList<uint> entries)
        {
            return mangosImpl?.GetConditionsByEntries(entries) ?? Task.FromResult<IReadOnlyList<IMangosConditionLine>>(new List<IMangosConditionLine>());
        }

        public Task<uint> GetMaxConditionEntry()
        {
            return mangosImpl?.GetMaxConditionEntry() ?? Task.FromResult(0u);
        }

        public Task<IMangosUnitConditionLine?> GetUnitConditionById(int id)
        {
            return mangosImpl?.GetUnitConditionById(id) ?? Task.FromResult<IMangosUnitConditionLine?>(null);
        }

        public Task<int> GetMinUnitConditionId()
        {
            return mangosImpl?.GetMinUnitConditionId() ?? Task.FromResult(0);
        }
    }
}