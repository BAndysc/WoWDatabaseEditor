using TheEngine.Interfaces;
using WDE.Common.Services;
using WDE.Common.Utils;
using WDE.MapRenderer.Managers;
using WDE.MpqReader.Structures;

namespace WDE.SniffRenderer.Rendering;

/// <summary>The icons of spells for the GUI of a replay. Each is loaded when it is asked for the first time.</summary>
public sealed class ReplaySpellIcons : IDisposable
{
    private readonly IGameContext gameContext;
    private readonly ISpellButtonService spellButtons;
    // null = it is loaded, or the client has none
    private readonly Dictionary<uint, ITexture?> icons = new();
    private readonly List<uint> asked = new();
    private bool isLoading;
    private bool disposed;

    public ReplaySpellIcons(IGameContext gameContext, ISpellButtonService spellButtons)
    {
        this.gameContext = gameContext;
        this.spellButtons = spellButtons;
    }

    /// <returns>null = not loaded yet, or there is none</returns>
    public ITexture? Find(uint spell)
    {
        if (icons.TryGetValue(spell, out var icon))
            return icon;
        icons[spell] = null;
        asked.Add(spell);
        if (!isLoading)
            Load().ListenErrors();
        return null;
    }

    private async Task Load()
    {
        isLoading = true;
        try
        {
            while (asked.Count > 0 && !disposed)
            {
                var wanted = asked.ToArray();
                asked.Clear();
                // the tables of the client are opened for it
                var found = await Task.Run(() => Array.ConvertAll(wanted, spell => (Spell: spell, Button: spellButtons.Find(spell))));
                await gameContext.Engine.EnterGameLoop;
                foreach (var (spell, button) in found)
                {
                    if (disposed)
                        return;
                    if (FileOf(button) is not { } file)
                        continue;
                    var icon = await gameContext.TextureManager.GetTexture(file, optional: true);
                    if (icon != gameContext.TextureManager.EmptyTexture)
                        icons[spell] = icon;
                }
            }
        }
        finally
        {
            isLoading = false;
        }
    }

    private static FileId? FileOf(SpellButton? button) => button switch
    {
        { IconFile: { } path } => new FileId(path),
        { IconFileId: > 0 and var id } => new FileId(id),
        _ => (FileId?)null
    };

    public void Dispose()
    {
        disposed = true;
        icons.Clear();
    }
}
