using WDE.Module.Attributes;

namespace WDE.Common.Services;

/// <summary>
/// The "What's new" page shipped with the release (highlights of the version, with screenshots).
/// </summary>
[UniqueProvider]
public interface IWhatsNewService
{
    /// <summary>false when the release has no page (e.g. a self-compiled build without the page folder)</summary>
    bool IsAvailable { get; }

    /// <summary>Opens the page as a document tab (or focuses the open one).</summary>
    void Open();

    /// <summary>Opens the page once per page version: on the first start of a fresh install and after an update that brings a new page.</summary>
    void OpenIfNotSeen();
}

/// <summary>loaders without the WDE.WhatsNew module (e.g. the web build)</summary>
[FallbackAutoRegister]
public class NoWhatsNewService : IWhatsNewService
{
    public bool IsAvailable => false;
    public void Open() { }
    public void OpenIfNotSeen() { }
}
