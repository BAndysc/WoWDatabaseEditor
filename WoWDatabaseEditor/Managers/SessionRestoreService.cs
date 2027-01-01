using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Prism.Events;
using WDE.Common;
using WDE.Common.Database;
using WDE.Common.Events;
using WDE.Common.Managers;
using WDE.Common.Services.MessageBox;
using WDE.Common.Solution;
using WDE.Common.Tasks;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WoWDatabaseEditorCore.Services.FileSystemService;
using WoWDatabaseEditorCore.Settings;

namespace WoWDatabaseEditorCore.Managers;

[AutoRegister]
[SingleInstance]
public class SessionRestoreService
{
    private static readonly TimeSpan SessionRestoreInterval = TimeSpan.FromSeconds(60);
    private const string LastSessionFile = "~/last_session.json";
   
    private readonly IDocumentManager documentManager;
    private readonly ISolutionItemSerializerRegistry serializerRegistry;
    private readonly ISolutionItemDeserializerRegistry deserializerRegistry;
    private readonly ITaskRunner taskRunner;
    private readonly IEventAggregator eventAggregator;
    private readonly IMessageBoxService messageBoxService;
    private readonly IStatusBar statusBar;
    private readonly IVirtualFileSystem vfs;
    private readonly IGeneralEditorSettingsProvider settings;
    private readonly FileInfo lastSessionFile;
    
    public SessionRestoreService(IDocumentManager documentManager,
        ISolutionItemSerializerRegistry serializerRegistry,
        ISolutionItemDeserializerRegistry deserializerRegistry,
        ITaskRunner taskRunner,
        IEventAggregator eventAggregator,
        IMessageBoxService messageBoxService,
        IStatusBar statusBar,
        IVirtualFileSystem vfs,
        IGeneralEditorSettingsProvider settings)
    {
        this.documentManager = documentManager;
        this.serializerRegistry = serializerRegistry;
        this.deserializerRegistry = deserializerRegistry;
        this.taskRunner = taskRunner;
        this.eventAggregator = eventAggregator;
        this.messageBoxService = messageBoxService;
        this.statusBar = statusBar;
        this.vfs = vfs;
        this.settings = settings;
        lastSessionFile = vfs.ResolvePath(LastSessionFile);
        if (lastSessionFile.Exists && this.settings.RestoreOpenTabsMode != RestoreOpenTabsMode.NeverRestore)
        {
            // read now: snapshots taken from here on (documents opening at startup) overwrite the file
            var snapshots = ReadLastSession();
            if (snapshots is { Count: > 0 })
            {
                if (this.settings.RestoreOpenTabsMode == RestoreOpenTabsMode.RestoreWhenCrashed)
                    ShowMessage().ListenErrors();
                taskRunner.ScheduleTask("Restore last session", async () => Restore(snapshots));
            }
        }
        // a snapshot only every minute lost everything opened shortly before a crash: also take one soon after
        // a document is opened or closed
        documentManager.OpenedDocuments.CollectionChanged += (_, _) => SnapshotSoon().ListenErrors();
        Run().ListenErrors();
    }

    private bool snapshotPending;
    private async Task SnapshotSoon()
    {
        if (snapshotPending)
            return;
        snapshotPending = true;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            Snapshot(silent: true);
        }
        finally
        {
            snapshotPending = false;
        }
    }

    private List<SavedSnapshot>? ReadLastSession()
    {
        try
        {
            return JsonConvert.DeserializeObject<List<SavedSnapshot>>(File.ReadAllText(lastSessionFile.FullName));
        }
        catch (Exception e)
        {
            LOG.LogError(e);
            lastSessionFile.Delete();
            return null;
        }
    }

    private async Task ShowMessage()
    {
        await messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
            .SetTitle("Restore last session")
            .SetMainInstruction("The editor wasn't properly closed")
            .SetContent(
                "Unfortunately the editor wasn't properly closed last time. The recently opened documents will be restored.")
            .WithOkButton(true)
            .Build());
    }

    private bool shutDown;

    public void GracefulShutdown()
    {
        if (settings.RestoreOpenTabsMode is RestoreOpenTabsMode.RestoreWhenCrashed or RestoreOpenTabsMode.NeverRestore)
            lastSessionFile.Delete();
        else
            Snapshot();
        shutDown = true; // documents closing on exit must not write the file again
    }

    private void Restore(List<SavedSnapshot> snapshots)
    {
        try
        {
            var alreadyOpen = documentManager.OpenedDocuments.OfType<ISolutionItemDocument>().Select(KeyOf).OfType<ItemKey>().ToList();
            foreach (var snapshot in snapshots)
            {
                // (not every kind of document is recognised as the one which is open already)
                if (snapshot.State == null && alreadyOpen.Remove(ItemKey.Of(snapshot.Item)))
                    continue;
                if (deserializerRegistry.TryDeserialize(snapshot.Item, out var solutionItem) && solutionItem != null)
                {
                    try
                    {
                        var editor = documentManager.OpenDocument(solutionItem);
                        if (editor is IPeriodicSnapshotDocument psd && snapshot.State != null)
                            psd.RestoreSnapshot(snapshot.State);
                    }
                    catch (Exception)
                    {
                        // ignore
                    }
                }
            }
        }
        catch (Exception e)
        {
            LOG.LogError(e);
            lastSessionFile.Delete();
        }
    }
    
    /// <summary>What tells two saved items apart.</summary>
    internal readonly record struct ItemKey(byte Type, int Value, int? Value2, string? StringValue)
    {
        public static ItemKey Of(ISmartScriptProjectItem item) => new(item.Type, item.Value, item.Value2, item.StringValue);
    }

    /// <returns>null = it can't be saved</returns>
    private ItemKey? KeyOf(ISolutionItemDocument document)
    {
        try
        {
            return serializerRegistry.Serialize(document.SolutionItem, true) is { } item ? ItemKey.Of(item) : null;
        }
        catch (Exception e)
        {
            LOG.LogError(e, message: "Couldn't serialize " + document.SolutionItem);
            return null;
        }
    }

    private async Task Run()
    {
        while (true)
        {
            await Task.Delay(SessionRestoreInterval);

            Snapshot();
        }
    }

    private void Snapshot(bool silent = false)
    {
        if (shutDown)
            return;
        if (settings.RestoreOpenTabsMode == RestoreOpenTabsMode.NeverRestore)
            return;
            
        List<SavedSnapshot> items = new();
        foreach (var doc in documentManager.OpenedDocuments)
        {
            if (doc is ISolutionItemDocument si)
            {
                string? state = null;
                if (doc is IPeriodicSnapshotDocument psd)
                {
                    state = psd.TakeSnapshot();
                }

                try
                {
                    var serialized = serializerRegistry.Serialize(si.SolutionItem, true);
                    if (serialized == null)
                        continue;
                    var item = new AbstractSmartScriptProjectItem(serialized);
                    items.Add(new SavedSnapshot() { Item = item, State = state });
                }
                catch (Exception e)
                {
                    LOG.LogError(e, message: "Couldn't serialize " + si.SolutionItem);
                }
            }
        }

        File.WriteAllText(lastSessionFile.FullName, JsonConvert.SerializeObject(items));
        if (!silent)
            statusBar.PublishNotification(new PlainNotification(NotificationType.Info, "Session saved"));
    }

    public struct SavedSnapshot
    {
        public AbstractSmartScriptProjectItem Item { get; set; }
        public string? State { get; set; }
    }
}