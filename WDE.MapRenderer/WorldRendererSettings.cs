using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.MPQ.ViewModels;

namespace WDE.MapRenderer
{
    [AutoRegister]
    [SingleInstance]
    internal class WorldRendererSettings : IMpqSettings
    {
        private readonly IUserSettings userSettings;
        private readonly IWoWFilesVerifier verifier;
        private string? path;
        private MpqOpenType openType;

        public WorldRendererSettings(IUserSettings userSettings, IWoWFilesVerifier verifier)
        {
            this.userSettings = userSettings;
            this.verifier = verifier;
            var saved = userSettings.Get<Data>();

            if (string.IsNullOrEmpty(saved.Path))
            {
                // migrate the path from the legacy settings file
                var legacy = userSettings.Get<MpqSettings.Data>();
                if (!string.IsNullOrEmpty(legacy.Path))
                    saved = new Data() { Path = legacy.Path, OpenType = legacy.OpenType };
            }

            if (verifier.VerifyFolder(saved.Path) != WoWFilesType.Invalid)
                path = saved.Path;

            openType = saved.OpenType;
        }

        private struct Data : ISettings
        {
            public string? Path { get; set; }
            public MpqOpenType OpenType { get; set; }
        }

        public string? Path
        {
            get => path;
            set => path = value;
        }

        public MpqOpenType OpenType
        {
            get => openType;
            set => openType = value;
        }

        public void Save()
        {
            userSettings.Update(new Data(){Path = path, OpenType = openType});
        }
    }
}
