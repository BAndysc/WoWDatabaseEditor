using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction.Looks;

/// <summary>Compares how creatures looked with what their addon rows give them.</summary>
[AutoRegister]
[SingleInstance]
public class CreatureLookReader
{
    private const byte StandStateDead = 7;
    /// <summary>What the core sets without an addon.</summary>
    public const byte SheathMelee = 1;

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly IParameterFactory parameters;
    private readonly CreatureAddonColumns columns;
    private readonly ISniffScriptReader? scripts;

    public CreatureLookReader(ICachedDatabaseProvider database, IDbcSpellService spells, IParameterFactory parameters,
        IEnumerable<ICreatureAddonSchemaInfoProvider> schema, IEnumerable<ISniffScriptReader> scripts)
    {
        this.database = database;
        this.spells = spells;
        this.parameters = parameters;
        this.scripts = scripts.FirstOrDefault();
        columns = schema.Aggregate(CreatureAddonColumns.None, (all, s) => all | s.Columns);
    }

    public bool HasScript(uint entry) => database.GetCachedCreatureTemplate(entry) is { } creature && (!string.IsNullOrEmpty(creature.AIName) || !string.IsNullOrEmpty(creature.ScriptName));

    public async Task<List<CreatureLook>> LooksOf(IEnumerable<SniffedObject> units, IBaseCreatureAddon? template, SwitchedAuras switchedAuras)
    {
        var looks = new List<CreatureLook>();
        IReadOnlySet<uint>? ofScript = null;
        var seen = new List<(SniffedObject Unit, SniffCreatureState State)>();
        foreach (var unit in units)
            if (unit.Sightings.Select(s => s.Info.State).FirstOrDefault(s => s != null) is { StandState: not StandStateDead } state)
                seen.Add((unit, state));
        var switched = switchedAuras.Of(seen.Select(s => s.Unit));
        var changing = new ChangingPose(SwitchedBy(seen, s => s.StandStates), SwitchedBy(seen, s => s.Emotes));
        var shared = new Pose(SharedBy(seen, s => s.StandStates), SharedBy(seen, s => s.Emotes));
        foreach (var (unit, state) in seen)
        {
            var own = unit.DatabaseCreature is { } spawn ? await database.GetCreatureAddon(unit.Entry, spawn.Guid) : null;
            if (state.Auras.Count > 0)
                ofScript ??= await CastsOfScript(unit.Entry);
            looks.Add(new CreatureLook(unit, state, own, Compare(state, own ?? template, ofScript, switched, WalksAround(unit) ? shared : null, changing)));
        }
        return looks;
    }

    /// <summary>What the script of the creature casts itself: such an aura is no part of its look.</summary>
    private async Task<IReadOnlySet<uint>> CastsOfScript(uint entry) =>
        scripts != null && HasScript(entry) ? (await scripts.ReadCreature(entry, entry, ScriptDrafts.None)).AllCasts.ToHashSet() : ImmutableHashSet<uint>.Empty;

    /// <summary>They play dead, and most spawns were not seen: the others can be alive.</summary>
    private bool IsOfFewCorpses(LookDifference look, List<CreatureLook> looks, int spawnCount) => looks.DistinctBy(l => l.Unit.DatabaseGuid).Count() * 2 < spawnCount && look.AuraSpells.Any(spells.CanBeFeignDeath);

    /// <summary>What they do there, or which effect they show, is of the place, and most spawns are in others.</summary>
    private static bool IsOfPlace(LookDifference look, List<CreatureLook> looks, IReadOnlyList<ICreature> spawns) =>
        (look.Emote != null || look.Auras.Length > 0) && SpawnsElsewhere.Find(spawns, [.. looks.Select(l => l.Unit)], ImmutableHashSet<string>.Empty) is { AreMost: true };

    private bool CanBeOfEntry(LookDifference look, List<CreatureLook> looks, IReadOnlyList<ICreature> spawns) =>
        !IsOfFewCorpses(look, looks, spawns.Count) && !IsOfPlace(look, looks, spawns);

    /// <returns>null = the spawns look different, or it is not known that all do the same</returns>
    public LookDifference? CommonOfEntry(List<CreatureLook> looks, IReadOnlyList<ICreature> spawns) =>
        looks.Count > 0 && SameForAll(looks, spawns.Count) is { } common && CanBeOfEntry(common, looks, spawns) ? common : null;

    /// <returns>what all have though they look different, null = nothing, or it is not known that all have it</returns>
    public LookDifference? SharedOfEntry(List<CreatureLook> looks, IReadOnlyList<ICreature> spawns) =>
        LookDifference.SharedBy(looks) is { } shared && CanBeOfEntry(shared, looks, spawns) ? shared : null;

    private static LookDifference? SameForAll(List<CreatureLook> looks, int spawnCount)
    {
        if (looks.Exists(l => l.Own != null))
            return null;
        // one spawn is the entry. A script gives random looks to some creatures: only what it had each time belongs to it
        if (spawnCount <= 1)
            return looks.Select(l => l.Difference).Aggregate(LookDifference.Common);
        return looks.Count > 1 && looks.TrueForAll(l => l.Difference == looks[0].Difference) ? looks[0].Difference : null;
    }

    /// <summary>Auras of the entry which the spawn never had. The same creature can stand at several places, each for another step of a quest.</summary>
    /// <param name="template">of the entry</param>
    /// <param name="looks">of the spawn</param>
    /// <param name="seenAuras">the server tells the client of these, others can be there without being seen</param>
    public IReadOnlyList<uint> AurasOfOthers(IBaseCreatureAddon? template, IReadOnlyList<CreatureLook> looks, IReadOnlySet<uint> seenAuras)
    {
        bool isHidden = looks.Any(l => l.State.Auras.Exists(IsInvisibility));
        return [.. template.AuraSpells().Where(a => !looks.Any(l => l.State.Auras.Contains(a)) && (seenAuras.Contains(a) || isHidden && IsInvisibility(a))).Order()];
    }

    private bool IsInvisibility(uint aura) => spells.HasAura(aura, type => type == SpellAuraType.ModInvisibility);

    /// <param name="StandState">null = they differ</param>
    /// <param name="Emote">null = they differ</param>
    private readonly record struct Pose(uint? StandState, uint? Emote);

    /// <summary>What some creatures of the entry switch on and off: one which was only seen for a moment has it by chance.</summary>
    private readonly record struct ChangingPose(IReadOnlySet<uint> StandStates, IReadOnlySet<uint> Emotes);

    /// <summary>What one does can be special.</summary>
    private const int EnoughSwitching = 2;

    private static IReadOnlySet<uint> SwitchedBy(List<(SniffedObject Unit, SniffCreatureState State)> seen, Func<SniffCreatureState, UsualValue> value) =>
        seen.SelectMany(s => value(s.State).Switched).CountBy(v => v).Where(v => v.Value >= EnoughSwitching).Select(v => v.Key).ToHashSet();

    private const int EnoughCreatures = 3;
    /// <summary>In percent.</summary>
    private const int NearlyAll = 75;

    /// <returns>what nearly all creatures of the entry do, null = they differ, or too few were seen</returns>
    private static uint? SharedBy(List<(SniffedObject Unit, SniffCreatureState State)> seen, Func<SniffCreatureState, UsualValue> value)
    {
        if (seen.Count < EnoughCreatures)
            return null;
        var most = seen.GroupBy(s => value(s.State).Usual).MaxBy(same => same.Count())!;
        return Amounts.IsAtLeast(most.Count(), seen.Count, NearlyAll) ? most.Key : null;
    }

    /// <summary>So much more often it came into sight than it moved: it stands there, and goes away only for something special.</summary>
    private const int StandsMostly = 5;

    private static bool WalksAround(SniffedObject unit) => unit.DatabaseCreature?.MovementType.HasPath() == true || unit.Moves > 0 && unit.Sightings.Sum(s => s.Info.TimesInRange) < unit.Moves * StandsMostly;

    /// <param name="state">as it was seen</param>
    /// <param name="addon">of the database</param>
    /// <param name="ofScript">the spells which its script casts</param>
    /// <param name="switched">the auras which it loses and gets again</param>
    /// <param name="onlyPose">other poses do not count, null = all do</param>
    /// <param name="changing">these poses do not count</param>
    private LookDifference Compare(SniffCreatureState state, IBaseCreatureAddon? addon, IReadOnlySet<uint>? ofScript, IReadOnlySet<uint> switched, Pose? onlyPose, ChangingPose changing)
    {
        // what a walking creature does is of the places on its way, unless the others of the entry do the same
        bool IsOfPlace(uint? value, uint? shared) => onlyPose != null && value != shared;
        // (it had the one of the database, too, and a script changed it)
        bool IsNoLook(UsualValue pose, uint value, uint known, IReadOnlySet<uint> switched) => switched.Contains(value) || known != 0 && pose.Had(known);
        T? Changed<T>(T sniffed, T? current) where T : struct, IEquatable<T> => sniffed.Equals(current ?? default) ? null : sniffed;

        var known = addon.AuraSpells();
        var missing = state.Auras.Where(a => !known.Contains(a) && ofScript?.Contains(a) != true && !switched.Contains(a) && spells.Exists(a) && !IsTemporary(a)).Order();
        var ofAuras = VisFlagsOfAuras(known.Union(state.Auras));
        return new LookDifference(
            Changed(state.Mount, addon?.Mount),
            // (one which walks and was never seen in the pose of its row would slide over the ground in it)
            state.StandStates.Usual is not { } stands || stands != 0 && IsOfPlace(stands, onlyPose?.StandState) || IsNoLook(state.StandStates, stands, addon?.StandState ?? 0, changing.StandStates) ? null : Changed((byte)stands, addon?.StandState),
            (columns & CreatureAddonColumns.AnimTier) != 0 ? Changed(state.AnimTier, addon?.AnimTier) : null,
            (columns & CreatureAddonColumns.VisFlags) != 0 ? Changed((byte)(state.VisFlags & ~ofAuras), (byte)((addon?.VisFlags ?? 0) & ~ofAuras)) : null,
            // melee is what the core sets without an addon
            state.Sheath == SheathMelee ? null : Changed(state.Sheath, addon?.Sheath),
            state.Emotes.Usual is not { } emote || IsOfPlace(emote, onlyPose?.Emote) || IsNoLook(state.Emotes, emote, addon?.Emote ?? 0, changing.Emotes) ? null : Changed(emote, addon?.Emote),
            string.Join(' ', missing));
    }

    private const byte VisFlagInvisible = 1, VisFlagStealth = 2, VisFlagUntrackable = 4;

    /// <summary>The auras set these flags on their own.</summary>
    private int VisFlagsOfAuras(IEnumerable<uint> auras)
    {
        int flags = 0;
        foreach (var aura in auras)
            for (int i = 0, count = spells.Exists(aura) ? spells.GetSpellEffectsCount(aura) : 0; i < count; ++i)
                flags |= spells.GetSpellAuraType(aura, i) switch
                {
                    SpellAuraType.ModInvisibility => VisFlagInvisible,
                    SpellAuraType.ModStealth => VisFlagStealth,
                    SpellAuraType.Untrackable => VisFlagUntrackable,
                    _ => 0
                };
        return flags;
    }

    private bool IsTemporary(uint spell) => spells.GetSpellDuration(spell) is { } duration && duration > TimeSpan.Zero && duration < TimeSpan.FromDays(1);

    /// <summary>The row with what it has now and the difference.</summary>
    public CreatureAddonUpdate UpdateOf(AddonRow row, SniffCreatureState state, LookDifference difference, string comment)
    {
        bool isNew = !row.Exists && row.Current == null;
        return new CreatureAddonUpdate
        {
            Key = row.Key, IsTemplate = row.IsTemplate, RowExists = row.Exists, Current = row.Current,
            Mount = difference.Mount, StandState = difference.StandState, AnimTier = difference.AnimTier, VisFlags = difference.VisFlags, Emote = difference.Emote,
            // the core reads these from the row as soon as there is one, instead of its defaults
            Sheath = isNew ? state.Sheath : difference.Sheath,
            PvP = isNew && (columns & CreatureAddonColumns.PvP) != 0 ? state.PvP : null,
            Auras = row.AurasWith(difference.Auras),
            Comment = comment
        };
    }

    public string NamesOf(IEnumerable<uint> auras) => spells.Named(auras);

    public string Describe(LookDifference diff)
    {
        var parts = new List<string>();
        if (diff.Emote.HasValue) parts.Add("emote " + parameters.Named("EmoteParameter", diff.Emote.Value));
        if (diff.StandState.HasValue) parts.Add("stand state " + parameters.Named("StandStateParameter", diff.StandState.Value));
        if (diff.Mount.HasValue) parts.Add($"mount {diff.Mount}");
        if (diff.Sheath.HasValue) parts.Add("sheath " + parameters.Named("SheathStateParameter", diff.Sheath.Value));
        if (diff.AnimTier.HasValue) parts.Add("anim tier " + parameters.Named("AnimTierParameter", diff.AnimTier.Value));
        if (diff.VisFlags.HasValue) parts.Add($"vis flags {diff.VisFlags}");
        if (diff.Auras.Length > 0) parts.Add("auras " + string.Join(", ", diff.Auras.Split(' ').Select(a => spells.Named(uint.Parse(a)))));
        return string.Join(", ", parts);
    }
}
