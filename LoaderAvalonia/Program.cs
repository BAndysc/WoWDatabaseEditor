using System;
using System.Reflection;
using Avalonia;
using Avalonia.Input;
using BaseDesktopLoader;
using ReactiveUI.Avalonia;
using WDE.AzerothCore;
using WDE.CMaNGOS;
using WDE.CMMySqlDatabase;
using WDE.Common.Avalonia;
using WDE.CommonViews.Avalonia;
using WDE.Conditions;
using WDE.Conditions.Avalonia;
using WDE.DatabaseEditors;
using WDE.DatabaseEditors.Avalonia;
using WDE.DbcStore;
using WDE.History;
using WDE.MapRenderer;
using WDE.MPQ;
using WDE.MySqlDatabaseCommon;
using WDE.PacketViewer;
using WDE.PacketViewer.Avalonia;
using WDE.Parameters;
using WDE.RemoteSOAP;
using WDE.Sessions;
using WDE.SmartScriptEditor.Avalonia;
using WDE.Solutions;
using WDE.SourceCodeIntegrationEditor;
using WDE.Spells;
using WDE.SQLEditor;
using WDE.SqlInterpreter;
using WDE.Trinity;
using WDE.TrinityMySqlDatabase;
using WDE.TrinitySmartScriptEditor;
using WDE.Updater;
using WDE.WorldMap;
using WDE.WoWHeadConnector;
using WDE.AnniversaryInfo;
using WDE.WhatsNew;
using WDE.SpellInfo;
using WDE.DatabaseDefinitionEditor;
using WDE.Debugger;
using WDE.CMangosConditions;
using WDE.CMangosConditions.Avalonia;
using WDE.WorldStateExpressions;
using WDE.WorldStateExpressions.Avalonia;
using WDE.DbScriptsEditor;
using WDE.DbScriptsEditor.Avalonia;
using WDE.EventAiEditor.Avalonia;
using WDE.EventScriptsEditor;
using WDE.MangosEventAiEditor;
using WDE.MapSpawns;
using WDE.MapSpawns.Bridge;
using WDE.PathPreviewTool;
using WDE.FirstTimeWizard;
using WDE.LootEditor;
using WDE.QueryGenerators;
using WDE.Profiles;
using WDE.SniffRenderer;
using WDE.SqlWorkbench;
using WDE.Mcp;
using WoWDatabaseEditorCore.Avalonia;

namespace LoaderAvalonia
{
    public class Program
    {
        // COM on the UI thread must be single-threaded on Windows: WebView2 (the What's new page) fails with
        // RPC_E_CHANGED_MODE otherwise, and Avalonia's clipboard and drag and drop expect it too
        [System.STAThread]
        public static void Main(string[] args)
        {
            var modules = new System.Type[]
            {
                typeof(CommonAvaloniaModule),
                typeof(CommonViewsModule),
                typeof(ConditionsModule),
                typeof(ConditionsAvaloniaModule),
                typeof(DatabaseEditorsModule),
                typeof(DatabaseEditorsAvaloniaModule),
                typeof(MapRendererModule),
                typeof(MpqModule),
                typeof(MySqlDatabaseCommonModule),
                typeof(PacketViewerModule),
                typeof(PacketViewerAvaloniaModule),
                typeof(ParametersModule),
                typeof(RemoteSOAPModule),
                typeof(SmartScriptAvaloniaModule),
                typeof(SolutionsModule),
                typeof(SourceCodeIntegrationEditorModule),
                typeof(SpellsModule),
                typeof(SqlEditorModule),
                typeof(SqlInterpreterModule),
                typeof(UpdaterModule),
                typeof(WorldMapModule),
                typeof(WoWHeadConnectorModule),
                typeof(DbcStoreModule),
                typeof(HistoryModule),
                typeof(TrinityMySqlDatabaseModule),
                typeof(SmartScriptModule),
                typeof(TrinityModule),
                typeof(AzerothModule),
                typeof(CMaNGOSModule),
                typeof(CMMySqlDatabaseModule),
                typeof(AnniversaryModule),
                typeof(WhatsNewModule),
                typeof(SpellInfoModule),
                typeof(EventScriptsModule),
                typeof(MapSpawnsModule),
                typeof(MapSpawnsBridgeModule),
                typeof(PathPreviewToolModule),
                typeof(EventAiModule),
                typeof(EventAiAvaloniaModule),
                typeof(DbScriptsModule),
                typeof(DbScriptsAvaloniaModule),
                typeof(CMangosConditionsModule),
                typeof(CMangosConditionsAvaloniaModule),
                typeof(WorldStateExpressionsModule),
                typeof(WorldStateExpressionsAvaloniaModule),
                typeof(QueryGeneratorModule),
                typeof(SessionsModule),
                typeof(FirstTimeWizardModule),
                typeof(ProfilesModule),
                typeof(DatabaseDefinitionEditorModule),
                typeof(LootEditorModule),
                typeof(SqlWorkbenchModule),
                typeof(DebuggerModule),
                typeof(McpModule),
                typeof(SniffRendererModule)
            };
            BaseProgramLoader.Main(modules, args);
        }

        // Avalonia configuration, don't remove; only used by visual designer.
        public static AppBuilder BuildAvaloniaApp()
        {
            var configuration = AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .WithDeveloperTools(options => options.Gesture = new KeyGesture(Key.A))
                .UseReactiveUI(_ => { })
                .LogToTrace();

            return configuration;
        }
    }
}
