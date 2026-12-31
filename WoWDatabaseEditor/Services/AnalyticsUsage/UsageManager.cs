using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using WDE.Common;
using WDE.Common.CoreVersion;
using WDE.Common.Services;
using WDE.Module.Attributes;

namespace WoWDatabaseEditorCore.Services.AnalyticsUsage;

[AutoRegister]
[SingleInstance]
public class UsageManager
{
    private readonly AptabaseAnalyticsService analyticsService;
    private readonly DocumentUsageService documentTracker;
    private readonly ICurrentCoreVersion currentCoreVersion;
    private readonly IEnumerable<IAnalyticsSessionPropsProvider> sessionPropsProviders;

    public UsageManager(AptabaseAnalyticsService analyticsService,
        DocumentUsageService documentTracker,
        ICurrentCoreVersion currentCoreVersion,
        IEnumerable<IAnalyticsSessionPropsProvider> sessionPropsProviders)
    {
        this.analyticsService = analyticsService;
        this.documentTracker = documentTracker;
        this.currentCoreVersion = currentCoreVersion;
        this.sessionPropsProviders = sessionPropsProviders;

        if (OperatingSystem.IsBrowser())
            return;

        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        TrackStart();
    }

    private void TrackStart()
    {
        // the time from the process start to the editor being fully loaded (UsageManager is resolved right after EditorLoaded)
        var startupMs = (int)(DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds;

        var props = new Dictionary<string, object>()
        {
            ["core"] = currentCoreVersion.IsSpecified ? currentCoreVersion.Current.Tag : "unspecified",
            ["startup_ms"] = startupMs
        };
        foreach (var provider in sessionPropsProviders)
        {
            try
            {
                foreach (var (key, value) in provider.GetSessionProps())
                    props[key] = value;
            }
            catch (Exception e)
            {
                LOG.LogWarning(e, "Usage session props provider {0} failed", provider.GetType().Name);
            }
        }
        analyticsService.TrackEvent("app_started", props.Select(p => (p.Key, p.Value)).ToArray());
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        // order matters: first the tracker enqueues its final aggregates,
        // then the service sends (or persists) everything that wasn't sent yet
        documentTracker.FlushOnExit();
        analyticsService.FlushOnExit();
    }
}
