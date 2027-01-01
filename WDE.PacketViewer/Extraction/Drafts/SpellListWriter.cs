using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;
using static WDE.PacketViewer.Extraction.Drafts.Models.ScriptJson;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The server casts the spells of fights from the spell list of the creature. Only what a list can't do stays in the script.</summary>
internal sealed class SpellListWriter(MangosSpellLists lists, IDbcSpellService spells, string creature)
{
    /// <summary>In percent, as nearly all casters of the database have it.</summary>
    private const int UsualRangedChance = 75;
    private const int FirstPosition = 1;

    /// <param name="Event">the index in the script</param>
    /// <param name="Spell">how the list casts it</param>
    private readonly record struct MovedEvent(int Event, ListedSpell Spell);

    public async Task<NativeDrafts> Move(NativeRequest request, IReadOnlyList<SniffScriptDraft> drafts)
    {
        if (drafts.FirstOrDefault(d => d.Tool == ScriptTools.EventAiUpdate && (long)d.ToJson()[EntryOrGuid]! == request.Entry) is not { } script)
            return NativeDrafts.Same(drafts);
        var arguments = script.ToJson();
        var events = arguments[Script]![Events]!.AsArray();
        var read = events.Select(e => DraftJson.Read<EventAiEvent>(e!.ToJsonString())).ToList();
        // the script changes the list by itself
        if (read.Any(e => e.Actions?.Any(a => a.Id == EventAiActionType.SetSpellSet) == true))
            return NativeDrafts.Same(drafts);

        var list = request.IgnoresTables ? null : await lists.Find(request.Entry, ScriptDrafts.None);
        var moved = Choose(read, list, request);
        if (moved.Count == 0 || request.Changed is { } changed && !moved.Any(m => changed.Contains(m.Event)))
            return NativeDrafts.Same(drafts);

        var rows = new List<SniffScriptDraft>();
        var positions = await Write(request.Entry, list, moved, rows);
        var places = new List<ScriptPlace>();
        var left = 0;
        for (int i = 0; i < read.Count; ++i)
            places.Add(positions.TryGetValue(i, out var position) ? new ScriptPlace(ScriptPart.SpellList, position) : new ScriptPlace(ScriptPart.Event, left++));
        foreach (var e in moved.OrderByDescending(m => m.Event))
            events.RemoveAt(e.Event);

        var result = new List<SniffScriptDraft>();
        foreach (var draft in drafts)
            if (draft != script)
                result.Add(draft);
            else
            {
                result.AddRange(rows);
                if (events.Count > 0 || request.HasScript)
                    result.Add(new SniffScriptDraft { Tool = script.Tool, Arguments = arguments });
            }
        return new NativeDrafts(result, places, await NotesOf(request, list, moved));
    }

    /// <summary>The cooldown of a list is the one of the spell: two events with the same one can't both be in it. And its random targets are only players:
    /// a creature which fights other creatures would never cast the spell again, also when nobody saw it.</summary>
    private List<MovedEvent> Choose(IReadOnlyList<EventAiEvent> events, MangosSpellList? list, NativeRequest request)
    {
        var found = new List<MovedEvent>();
        // (a script in the code of the server can turn it on, too: then the list has such a spell already)
        var hasRangedMode = events.Any(e => e.Actions?.Any(a => a.Id == EventAiActionType.SetRangedMode) == true) || list?.Rows.Any(r => r.Flags.HasFlag(SpellListFlags.RangedAction)) == true;
        foreach (var (index, e) in events.Index())
            if (SpellListSpells.Of(e, spells, hasRangedMode) is { } spell && !(spell.Target.IsRandomPlayer() && request.SpellsOnCreatures is { Count: > 0 }))
                found.Add(new MovedEvent(index, spell));
        return
        [
            .. found.GroupBy(f => f.Spell.Spell).Where(g => g.Count() == 1).Select(g => g.First())
                .Where(f => (list?.Rows.Count(r => r.SpellId == f.Spell.Spell) ?? 0) is var there && (there == 0 || there == 1 && request.Changed?.Contains(f.Event) != false))
                // the first position comes first: what a caster does all the time comes last
                .OrderBy(f => f.Spell.Flags.HasFlag(SpellListFlags.RangedAction))
        ];
    }

    /// <returns>the positions of the events by their index in the script</returns>
    private async Task<IReadOnlyDictionary<int, int>> Write(uint entry, MangosSpellList? list, IReadOnlyList<MovedEvent> moved, List<SniffScriptDraft> drafts)
    {
        var id = list?.Id ?? await lists.FreeId(entry);
        var ranged = moved.Any(m => m.Spell.Flags.HasFlag(SpellListFlags.RangedAction)) ? UsualRangedChance : 0;
        // (the list of the template can be one which nobody has written)
        if (list == null || await lists.RangedChanceOf(id) is not { } chance)
            drafts.Add(SniffScriptDraft.Insert(CreatureSpellListEntryRow.Table, (IReadOnlyList<CreatureSpellListEntryRow>)[new() { Id = id, Name = creature, ChanceRangedAttack = ranged }]));
        else if (chance == 0 && ranged > 0)
            drafts.Add(SniffScriptDraft.Update(CreatureSpellListEntryRow.Table, [id], nameof(CreatureSpellListEntryRow.ChanceRangedAttack), ranged));

        var positions = new Dictionary<int, int>();
        var added = new List<CreatureSpellListRow>();
        var next = list is { Rows.Count: > 0 } ? list.Rows[^1].Position + 1 : FirstPosition;
        foreach (var (index, spell) in moved)
        {
            var before = list?.Rows.FirstOrDefault(r => r.SpellId == spell.Spell);
            var row = spell.At(id, before?.Position ?? next++, $"{creature} - {spells.GetName(spell.Spell) ?? $"spell {spell.Spell}"} - {spell.Target.Describe()}");
            positions[index] = row.Position;
            if (before == null)
                added.Add(row);
            else if (before.ChangesTo(row) is { Count: > 0 } changes)
                drafts.Add(new SniffScriptDraft { Tool = ScriptTools.TableChange, Arguments = new TableUpdateDraft<long>(CreatureSpellListRow.Table, [id, row.Position], changes) });
        }
        if (added.Count > 0)
            drafts.Add(SniffScriptDraft.Insert(CreatureSpellListRow.Table, added));
        if (list == null)
            drafts.Add(SniffScriptDraft.Update(MangosSpellLists.CreatureTemplate, [entry], MangosSpellLists.SpellList, id));
        return positions;
    }

    private async Task<IReadOnlyList<string>> NotesOf(NativeRequest request, MangosSpellList? list, IReadOnlyList<MovedEvent> moved)
    {
        var notes = new List<string>();
        if (list != null && await lists.UsersOf(list.Id) is > 1 and var users)
            notes.Add($"The spell list {list.Id} is the one of {users} creatures: the changes are for all of them");
        if (!request.IgnoresTables)
            notes.AddRange(await UnusedOf(request.Entry));
        // what the user did not ask for, but both at once would be hard to follow
        var untouched = request.Changed is { } changed ? moved.Where(m => !changed.Contains(m.Event)).Select(m => spells.Named(m.Spell.Spell)).ToList() : [];
        if (untouched.Count > 0)
            notes.Add($"Moved from the script to the spell list as they were, so that all timers of the fight are in one place: {string.Join(", ", untouched)}");
        return notes;
    }

    /// <summary>The lists of the creature which it doesn't cast from.</summary>
    private async Task<IReadOnlyList<string>> UnusedOf(uint entry) =>
    [
        .. (await lists.UnusedOf(entry)).Select(list => $"The database has the spell list {list.Id} of it, too, which no {MangosSpellLists.CreatureTemplate} uses: " +
            $"{string.Join(", ", list.Rows.Select(Describe))}. Such lists mostly have the times of many sniffs: compare them, this sniff can have too few fights")
    ];

    private string Describe(CreatureSpellListRow row) =>
        $"{spells.Named(row.SpellId)}{(row.RepeatMax > 0 ? $" every {new TimeRange(row.RepeatMin, row.RepeatMax)}" : "")}";
}
