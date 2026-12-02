using WDE.Common.Services;

namespace WDE.MPQ.ViewModels
{
    /// <summary>
    /// The client data settings used to be stored by WDE.MPQ.ViewModels.MpqSettings, now they are owned by the world renderer settings.
    /// This type exists only so that the old settings file (WDE.MPQ.ViewModels.MpqSettings.Data.json) can still be read
    /// and migrated, otherwise the configured WoW path is lost after the update.
    /// </summary>
    public static class MpqSettings
    {
        public struct Data : ISettings
        {
            public string? Path { get; set; }
            public MpqOpenType OpenType { get; set; }
        }
    }
}
