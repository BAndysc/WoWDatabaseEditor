using Prism.Ioc;
using Unity;
using Unity.Lifetime;
using WDE.Common.Database;
using WDE.Module;
using WDE.Module.Attributes;
using WDE.MySqlDatabaseCommon.Database;
using WDE.MySqlDatabaseCommon.Database.Auth;
using WDE.MySqlDatabaseCommon.Database.World;
using WDE.MySqlDatabaseCommon.Services;
using WDE.MySqlDatabaseCommon.Tools;
using WDE.CMMySqlDatabase.Database;
using WDE.CMMySqlDatabase.Sqlite;
using WDE.MySqlDatabaseCommon.Providers;


[assembly: ModuleRequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
[assembly: ModuleBlocksOtherAttribute("WDE.TrinityMySqlDatabase")]

namespace WDE.CMMySqlDatabase
{
    [AutoRegister]
    [SingleInstance]
    public class CMMySqlDatabaseModule : ModuleBase
    {
        public override void RegisterTypes(IContainerRegistry containerRegistry)
        {
            base.RegisterTypes(containerRegistry);
            containerRegistry.RegisterSingleton<CachedDatabaseProvider>();
            containerRegistry.RegisterSingleton<NullWorldDatabaseProvider>();
            containerRegistry.RegisterSingleton<NullAuthDatabaseProvider>();
            var container = ((IContainerExtension<IUnityContainer>)containerRegistry).Instance;
            container.RegisterFactory<IMySqlExecutor>(c => c.Resolve<IWorldDatabaseSettingsProvider>().Settings.UseSqlite
                ? c.Resolve<SqliteExecutor>()
                : c.Resolve<WorldMySqlExecutor>(), new ContainerControlledLifetimeManager());
            containerRegistry.RegisterSingleton<IMySqlHotfixExecutor, NullHotfixMysqlExecutor>();
            container.RegisterFactory<IAuthMySqlExecutor>(c => c.Resolve<IAuthDatabaseSettingsProvider>().Settings.UseSqlite
                ? c.Resolve<SqliteAuthExecutor>()
                : c.Resolve<AuthMySqlExecutor>(), new ContainerControlledLifetimeManager());
            containerRegistry.RegisterSingleton<ICreatureStatCalculatorService, CreatureStatCalculatorService>();
            containerRegistry.RegisterSingleton<ICodeEditorViewModel, DebugQueryToolViewModel>();
        }
    }
}