using System;
using WDE.Common.Services;
using WDE.Module.Attributes;

namespace WoWDatabaseEditorCore.Services.AnalyticsUsage;

[SingleInstance]
[AutoRegister]
public class UsageConfigService : IUsageStatisticsNotice
{
    private readonly IUserSettings userSettings;

    private Config config;

    public event Action? EnabledChanged;

    /// <summary>On, unless the user turned it off.</summary>
    public bool Enabled
    {
        get => config.Enabled ?? true;
        set
        {
            config.Enabled = value;
            Save();
            EnabledChanged?.Invoke();
        }
    }

    /// <summary>
    /// A random, persistent identifier of this installation, used only when
    /// the build has no UPDATE_KEY (i.e. self-compiled builds).
    /// </summary>
    public Guid InstallId
    {
        get
        {
            if (config.InstallId == Guid.Empty)
            {
                config.InstallId = Guid.NewGuid();
                Save();
            }
            return config.InstallId;
        }
    }

    /// <summary>Those who chose themselves know it.</summary>
    public bool NeedsNotice => config is { Enabled: null, NoticeSeen: false };

    public string? Text => !Enabled ? null
        : "The editor sends anonymous usage statistics: which editors and tools are used and how much time is spent in them, together with an anonymous installation identifier. " +
          "No database content, queries, file paths nor any personal data is ever sent. This is enabled by default, you can disable it any time in File -> Settings -> General settings.";

    public void MarkAsSeen()
    {
        if (config.NoticeSeen)
            return;
        config.NoticeSeen = true;
        Save();
    }

    public UsageConfigService(IUserSettings userSettings)
    {
        this.userSettings = userSettings;
        config = userSettings.Get<Config>();
    }

    private void Save()
    {
        userSettings.Update(config);
    }

    public struct Config : ISettings
    {
        /// <summary>null = the user never chose</summary>
        public bool? Enabled { get; set; }
        public Guid InstallId { get; set; }
        public bool NoticeSeen { get; set; }
    }
}
