using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common;
using WDE.Common.CoreVersion;
using WDE.Common.Services;
using WDE.Common.Services.MessageBox;
using WDE.Common.Tasks;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WDE.MVVM.Observable;

namespace WoWDatabaseEditorCore.Services.AnalyticsUsage;

[AutoRegister]
[SingleInstance]
public class UsageManager
{
    private readonly UsageConfigService configService;
    private readonly AptabaseAnalyticsService analyticsService;
    private readonly DocumentUsageService documentTracker;
    private readonly IMessageBoxService messageBoxService;
    private readonly ILoadingEventAggregator loadingEventAggregator;
    private readonly IMainThread mainThread;
    private readonly ICurrentCoreVersion currentCoreVersion;
    private readonly IEnumerable<IAnalyticsSessionPropsProvider> sessionPropsProviders;

    public UsageManager(UsageConfigService configService,
        AptabaseAnalyticsService analyticsService,
        DocumentUsageService documentTracker,
        IMessageBoxService messageBoxService,
        ILoadingEventAggregator loadingEventAggregator,
        IMainThread mainThread,
        ICurrentCoreVersion currentCoreVersion,
        IEnumerable<IAnalyticsSessionPropsProvider> sessionPropsProviders)
    {
        this.configService = configService;
        this.analyticsService = analyticsService;
        this.documentTracker = documentTracker;
        this.messageBoxService = messageBoxService;
        this.loadingEventAggregator = loadingEventAggregator;
        this.mainThread = mainThread;
        this.currentCoreVersion = currentCoreVersion;
        this.sessionPropsProviders = sessionPropsProviders;

        if (OperatingSystem.IsBrowser())
            return;

        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        TrackStart();
        if (configService.NeedsNotice)
            ShowNotice().ListenErrors();
    }

    private const int MaxNoticeAttempts = 5;
    private static readonly TimeSpan NoticeDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan NoticeRetryDelay = TimeSpan.FromSeconds(5);

    // Without an activated main window the message box silently never shows: wait for the editor and then some.
    // New users see the first time wizard by then, which tells the same.
    private async Task ShowNotice()
    {
        await WaitForEditorLoaded();
        await Delay(NoticeDelay);

        for (int attempt = 0; attempt < MaxNoticeAttempts && configService is { NeedsNotice: true, Text: { } text }; ++attempt)
        {
            try
            {
                await messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
                    .SetTitle("Anonymous usage statistics")
                    .SetMainInstruction("Anonymous usage statistics are now enabled by default")
                    .SetContent(text)
                    .WithOkButton(true)
                    .Build());
                configService.MarkAsSeen();
            }
            catch (Exception e)
            {
                LOG.LogWarning(e, "Couldn't show the notice about the usage statistics, retrying");
                await Delay(NoticeRetryDelay);
            }
        }
    }

    private Task WaitForEditorLoaded()
    {
        var completionSource = new TaskCompletionSource();
        loadingEventAggregator.OnEvent<EditorLoaded>().SubscribeOnce(_ => completionSource.TrySetResult());
        return completionSource.Task;
    }

    private Task Delay(TimeSpan delay)
    {
        var completionSource = new TaskCompletionSource();
        mainThread.Delay(() => completionSource.TrySetResult(), delay);
        return completionSource.Task;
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
