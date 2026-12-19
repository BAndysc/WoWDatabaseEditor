using System;
using System.Linq;
using System.Windows.Input;
using Prism.Commands;
using WDE.Common.Managers;
using WDE.Common.Menu;
using WDE.Module.Attributes;
using WDE.SpellInfo.ViewModels;

namespace WDE.SpellInfo.Services;

[UniqueProvider]
public interface ISpellInfoPageService
{
    /// <summary>Shows the spell in a spell info tab: the tab already showing it, else a new one.</summary>
    void Open(int spellId);

    /// <summary>Opens a new spell info tab (showing the spell when given).</summary>
    void OpenNew(int? spellId = null);
}

[AutoRegister]
[SingleInstance]
public class SpellInfoPageService : ISpellInfoPageService
{
    private readonly IDocumentManager documentManager;
    private readonly Func<SpellInfoViewModel> factory;

    public SpellInfoPageService(IDocumentManager documentManager, Func<SpellInfoViewModel> factory)
    {
        this.documentManager = documentManager;
        this.factory = factory;
    }

    public void Open(int spellId)
    {
        foreach (var document in documentManager.OpenedDocuments)
        {
            if (document is SpellInfoViewModel spellInfo && spellInfo.SpellId == spellId)
            {
                documentManager.ActiveDocument = spellInfo;
                return;
            }
        }
        OpenNew(spellId);
    }

    public void OpenNew(int? spellId = null)
    {
        var document = factory();
        documentManager.OpenDocument(document);
        if (spellId.HasValue)
            document.Open(spellId.Value);
    }
}

[AutoRegister]
public class SpellInfoToolMenu : IToolMenuItem
{
    public string ItemName => "Spell info";
    public ICommand ItemCommand { get; }
    public MenuShortcut? Shortcut => null;

    public SpellInfoToolMenu(Lazy<ISpellInfoPageService> pageService)
    {
        ItemCommand = new DelegateCommand(() => pageService.Value.OpenNew());
    }
}
