using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>The targets which were seen next to the ones of the database.</summary>
/// <param name="Seen">all of the sniff</param>
/// <param name="Hits">the ones which the database can have, the most frequent first</param>
/// <param name="Known">what the database has</param>
/// <param name="Missing">the hit ones which it does not have</param>
public sealed record CheckedSpellTargets(SeenSpellTargets Seen, IReadOnlyList<(SpellTargetEntry Target, int Times)> Hits, KnownSpellTargets Known, IReadOnlyList<SpellTargetEntry> Missing)
{
    /// <summary>Among many others it hit a rat or a frog, which nobody would choose.</summary>
    public bool HitsCritters { get; init; }
    /// <summary>The spell needs such an object nearby, and without rows the server takes that one.</summary>
    public bool TakesFocus { get; init; }

    /// <summary>With fewer entries the spell can still be meant for them, and the player only stood in the way.</summary>
    private const int ManyEntries = 2;

    /// <summary>Players and all kinds of creatures alike: it works without any rows.</summary>
    public bool HitsAll => !Seen.Search.IsNearby && Known.IsEmpty &&
                           (HitsCritters || Seen.Hits.Keys.Any(h => h.Kind == SpellTargetKind.Player) && Seen.Hits.Keys.Count(h => h.Kind == SpellTargetKind.Creature) >= ManyEntries);

    /// <summary>The database only lets it hit others than the seen ones.</summary>
    public bool MissesAll => Known is { HasOther: false, Targets.Count: > 0 } && Missing.Count == Hits.Count;

    public string Id => $"{SpellTargetExtractor.CandidateKind}:{Seen.Spell}";
}

/// <summary>Compares whom the spells hit with what the database lets them look for.</summary>
[AutoRegister]
[SingleInstance]
public class SpellTargetCheck
{
    public const int MaxShown = 5;
    /// <summary>`type` of the template.</summary>
    public const byte CritterType = 8;

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly ISpellTargetProvider? targets;

    public SpellTargetCheck(ICachedDatabaseProvider database, IDbcSpellService spells, IEnumerable<ISpellTargetProvider> targets)
    {
        this.database = database;
        this.spells = spells;
        this.targets = targets.FirstOrDefault();
    }

    /// <returns>null = nobody was seen whom the database could have</returns>
    public async Task<CheckedSpellTargets?> Compare(SeenSpellTargets seen)
    {
        if (targets == null)
            return null;
        var hits = seen.Hits.Where(h => targets.Supports(h.Key.Kind) && Exists(h.Key)).OrderByDescending(h => h.Value).Select(h => (h.Key, h.Value)).ToList();
        if (hits.Count == 0)
            return null;
        var known = await targets.GetTargets(seen.Spell);
        // (another effect hits the player: the packet does not tell which one it was)
        if (seen.Search.HasOtherTargets && hits.Count > 1)
            hits.RemoveAll(h => h.Key.Kind == SpellTargetKind.Player);
        return new CheckedSpellTargets(seen, hits, known, hits.Select(h => h.Key).Where(h => !known.Targets.Contains(h)).ToList())
        {
            TakesFocus = targets.TakesFocusObjects && seen.Search.IsNearby && known.IsEmpty && spells.GetSpellFocus(seen.Spell) is { } focus and > 0 && hits.TrueForAll(h => IsFocus(h.Key, focus)),
            HitsCritters = hits.Count > 1 && hits.Any(h => h.Key.Kind == SpellTargetKind.Creature && database.GetCachedCreatureTemplate(h.Key.Entry)?.Type == CritterType)
        };
    }

    /// <summary>The object is what a spell with that requirement needs.</summary>
    private bool IsFocus(SpellTargetEntry target, uint focus) => target.Kind == SpellTargetKind.GameObject &&
        database.GetCachedGameObjectTemplate(target.Entry) is { Type: GameobjectType.SpellFocus } template && template[0] == focus;

    /// <summary>For the reader of a script: its casts are right, but on the server they hit nobody.</summary>
    /// <param name="sniffs">the events</param>
    /// <param name="casts">the spells of the script</param>
    public async Task<IReadOnlyList<string>> NotesOf(IReadOnlyList<SniffEventCollector> sniffs, IEnumerable<uint> casts)
    {
        var notes = new List<string>();
        if (targets == null || casts.Where(s => SpellTargetSearch.Of(spells, s) != null).ToHashSet() is not { Count: > 0 } wanted)
            return notes;
        foreach (var seen in SpellTargetFinder.Find(sniffs, spells, wanted))
            if (await Compare(seen) is { HitsAll: false, TakesFocus: false } check && (check.Known.IsEmpty || check.MissesAll))
                notes.Add((check.MissesAll
                              ? $"The database only lets {spells.Named(seen.Spell)} hit {string.Join(", ", check.Known.Targets.Take(MaxShown).Select(Describe))}: none of them was hit here. "
                              : $"{spells.Named(seen.Spell)} looks for its targets by their entry, but the database does not say which one: {EffectOf(seen.Search)}. ") +
                          $"In the sniff it hit {string.Join(", ", check.Hits.Take(MaxShown).Select(h => Describe(h.Target)))}: sniff_apply_candidates with '{check.Id}' adds that");
            else if (seen is { Hits.Count: 0 } && UnseenSpellTargets.PlaceOf(seen) is { } place && (await targets.GetTargets(seen.Spell)).IsEmpty && (await database.GetSpellScriptNames((int)seen.Spell)).Count == 0)
                notes.Add($"{spells.Named(seen.Spell)} goes to somebody at {SpellPlaceExtractor.Describe(place)} whom players can't see, and the database does not say whom: {EffectOf(seen.Search)}. " +
                          "Put an invisible trigger creature there and let the spell look for its entry, or set the place in a script of the spell");
        return notes;
    }

    /// <summary>Auras which cast another spell again and again, and the database does not say whom that one hits: with the aura the creature would hit everybody.</summary>
    /// <param name="auras">which a creature gets</param>
    public async Task<IReadOnlyList<string>> NotesOfAuras(IEnumerable<uint> auras)
    {
        var notes = new List<string>();
        if (targets == null)
            return notes;
        foreach (var aura in auras)
            foreach (var spell in spells.TriggeredSpells(aura).Distinct())
                if (spells.CastsAgainAndAgain(aura, spell) && SpellTargetSearch.Of(spells, spell) is { } search && (await targets.GetTargets(spell)).IsEmpty
                    && (await database.GetSpellScriptNames((int)spell)).Count == 0)
                    notes.Add($"{spells.Named(aura)} casts {spells.Named(spell)} again and again. That one looks for its targets by their entry, but the database does not say which one: {EffectOf(search)}. Add its targets before the aura");
        return notes;
    }

    /// <param name="spell">the name</param>
    /// <param name="chosen">what they choose</param>
    /// <returns>a hint for who can't look into the database</returns>
    public static string AskForConditions(string spell, string chosen) => $"{spell}{ConditionsChoose}{chosen}, check that they are there";
    private const string ConditionsChoose = ": conditions of the database choose ";

    /// <summary>What the database has was looked up: nobody has to check it.</summary>
    /// <param name="note">one of <see cref="AskForConditions"/> or any other</param>
    /// <param name="lookedUp">of <see cref="NotesOf"/></param>
    /// <param name="names">of the spells of the script</param>
    public static bool IsAnswered(string note, IReadOnlyList<string> lookedUp, IEnumerable<string> names) =>
        names.Any(name => note.StartsWith(name + ConditionsChoose, StringComparison.Ordinal) && lookedUp.Any(n => n.Contains(name, StringComparison.Ordinal)));

    /// <summary>What the server does without the rows.</summary>
    public static string EffectOf(SpellTargetSearch search) => search.IsNearby ? "on the server it takes the closest one of all around, or nothing" : "on the server it hits everything around, or nothing";

    private bool Exists(SpellTargetEntry target) => target.Kind switch
    {
        SpellTargetKind.Creature => database.GetCachedCreatureTemplate(target.Entry) != null,
        SpellTargetKind.GameObject => database.GetCachedGameObjectTemplate(target.Entry) != null,
        _ => true
    };

    public string Describe(SpellTargetEntry target) => target.Kind switch
    {
        SpellTargetKind.Creature => $"{database.GetCachedCreatureTemplate(target.Entry)?.Name} ({target.Entry})",
        SpellTargetKind.GameObject => $"the object {database.GetCachedGameObjectTemplate(target.Entry)?.Name} ({target.Entry})",
        _ => "players"
    };
}
