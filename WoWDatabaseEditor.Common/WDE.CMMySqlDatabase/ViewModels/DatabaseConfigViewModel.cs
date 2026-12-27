using WDE.Common.Managers;
using WDE.Module.Attributes;
using WDE.MySqlDatabaseCommon.Providers;
using WDE.MySqlDatabaseCommon.ViewModels;

namespace WDE.CMMySqlDatabase.ViewModels
{
    [AutoRegister(Platforms.Desktop)]
    public class CMDatabaseConfigViewModel : BaseDatabaseConfigViewModel
    {
        public CMDatabaseConfigViewModel(IWorldDatabaseSettingsProvider worldSettingsProvider,
            IAuthDatabaseSettingsProvider authDatabaseSettingsProvider,
            IHotfixDatabaseSettingsProvider hotfixDatabaseSettingsProvider,
            IWindowManager windowManager) : base(worldSettingsProvider, authDatabaseSettingsProvider, hotfixDatabaseSettingsProvider, windowManager)
        {
        }

        public override bool SupportsSqlite => true;
        public override string Name => "CMaNGOS Database";
        public override string ShortDescription => "To get all editor features, you have to connect to any CMaNGOS compatible database.";
    }
}