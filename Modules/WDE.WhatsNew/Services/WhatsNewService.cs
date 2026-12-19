using System;
using System.IO;
using Newtonsoft.Json;
using WDE.Common.Managers;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.WhatsNew.ViewModels;

namespace WDE.WhatsNew.Services;

[AutoRegister]
[SingleInstance]
public class WhatsNewService : IWhatsNewService
{
    // the page lives next to the executable, see WDE.WhatsNew.csproj (AppContext.BaseDirectory is the exe folder
    // also in the single-file Windows/Linux builds and inside the macOS app bundle)
    public static string PageFolder => Path.Combine(AppContext.BaseDirectory, "WhatsNew");
    public static string IndexPath => Path.Combine(PageFolder, "index.html");
    private static string ReleasePath => Path.Combine(PageFolder, "release.json");

    private readonly IDocumentManager documentManager;
    private readonly IUserSettings userSettings;
    private readonly Func<WhatsNewViewModel> viewModelFactory;
    private WhatsNewViewModel? openedDocument;

    public WhatsNewService(IDocumentManager documentManager,
        IUserSettings userSettings,
        Func<WhatsNewViewModel> viewModelFactory)
    {
        this.documentManager = documentManager;
        this.userSettings = userSettings;
        this.viewModelFactory = viewModelFactory;
    }

    public bool IsAvailable => File.Exists(IndexPath);

    public void Open()
    {
        if (!IsAvailable)
            return;

        if (openedDocument != null && documentManager.OpenedDocuments.Contains(openedDocument))
        {
            documentManager.ActiveDocument = openedDocument;
            return;
        }

        openedDocument = viewModelFactory();
        documentManager.OpenDocument(openedDocument);
    }

    public void OpenIfNotSeen()
    {
        if (!IsAvailable)
            return;

        var pageId = ReadPageId();
        if (pageId == null)
            return;

        var data = userSettings.Get<Data>();
        if (data.LastSeenPage == pageId)
            return;

        // marked as seen before opening: a page that crashes the web view must not reopen on every start
        data.LastSeenPage = pageId;
        userSettings.Update(data);
        Open();
    }

    private static string? ReadPageId()
    {
        try
        {
            if (!File.Exists(ReleasePath))
                return null;
            return JsonConvert.DeserializeObject<ReleaseInfo>(File.ReadAllText(ReleasePath))?.Id;
        }
        catch (Exception e)
        {
            Console.WriteLine("Couldn't read the What's new page info: " + e.Message);
            return null;
        }
    }

    private class ReleaseInfo
    {
        public string? Id { get; set; }
    }

    public struct Data : ISettings
    {
        public string? LastSeenPage { get; set; }
    }
}
