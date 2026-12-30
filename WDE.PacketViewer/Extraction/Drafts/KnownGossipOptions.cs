using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A script waits for the numbers of a gossip option: other clients have the same option with other numbers.</summary>
/// <param name="database">of the menus</param>
/// <param name="creatureMenus">null = creature_template has them</param>
public sealed class KnownGossipOptions(ICachedDatabaseProvider database, ICreatureGossipMenusProvider? creatureMenus)
{
    /// <returns>null = the database has the option, or something else starts the scene</returns>
    public async Task<string?> NoteOf(SceneTrigger trigger)
    {
        if ((trigger.Summon?.Cause ?? trigger) is not { Kind: SceneTriggerKind.GossipSelect } selected)
            return null;
        var options = await database.GetGossipMenuOptionsAsync(selected.Id);
        if (options.Any(o => o.OptionIndex == selected.Option))
            return null;
        // (the creature has other menus, too, and the one with this number can be of nobody)
        var known = await SameIn(await MenusOf(selected), selected);
        if (known.Count == 0)
            known = SameAs(options, selected);
        return DraftQuestion.Of(known.Count == 0
            ? $"The database has no option {selected.Option} in the gossip menu {selected.Id}, so nobody can select it: add it first, the suggestion 'gossip:menu:{selected.Id}' does it"
            : $"The database has no option {selected.Option} in the gossip menu {selected.Id}, but the same text is {string.Join(" and ", known.Select(o => $"option {o.OptionIndex} of the menu {o.MenuId}"))}: " +
              $"the numbers are probably only other ones in the client of the sniff. Start the script with {(known.Count == 1 ? "that one" : "one of these, or with an event for each")}");
    }

    private async Task<IReadOnlyList<uint>> MenusOf(SceneTrigger selected) => selected is not { Entry: { } entry, IsGameObject: false } ? []
        : creatureMenus != null ? await creatureMenus.GetMenus(entry)
        : database.GetCachedCreatureTemplate(entry) is { GossipMenuId: > 0 and var menu } ? [menu] : [];

    private async Task<List<IGossipMenuOption>> SameIn(IReadOnlyList<uint> menus, SceneTrigger selected)
    {
        var same = new List<IGossipMenuOption>();
        foreach (var menu in menus)
            if (menu != selected.Id)
                same.AddRange(SameAs(await database.GetGossipMenuOptionsAsync(menu), selected));
        return same;
    }

    private static List<IGossipMenuOption> SameAs(IReadOnlyList<IGossipMenuOption> options, SceneTrigger selected) => [.. options.Where(o => SceneText.Same(o.Text, selected.OptionText))];
}
