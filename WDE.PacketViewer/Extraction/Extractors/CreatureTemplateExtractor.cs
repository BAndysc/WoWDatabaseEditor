using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>What the template of a creature says otherwise than the sniff: its faction, flags, speeds and seats.</summary>
[AutoRegister]
[SingleInstance]
public class CreatureTemplateExtractor : ISniffCandidateExtractor
{
    // the flags which the template has to have for the creature to work. A spell click needs its spell as well (without
    // one the cores take the flag away), the cores add the flag of vehicles themselves, and gossip comes with its menu
    private const uint TemplateNpcFlags = 0x7FFFFFF & ~(uint)(GameDefines.NpcFlags.Unk1 | GameDefines.NpcFlags.Unk2 |
                                                              GameDefines.NpcFlags.SpellClick | GameDefines.NpcFlags.PlayerVehicle |
                                                              GameDefines.NpcFlags.Gossip);
    private const uint VendorNpcFlags = (uint)(GameDefines.NpcFlags.Vendor | GameDefines.NpcFlags.VendorAmmo | GameDefines.NpcFlags.VendorFood |
                                               GameDefines.NpcFlags.VendorPoison | GameDefines.NpcFlags.VendorReagent);
    /// <summary>Whether it can be fought and clicked. The server changes others on its own.</summary>
    private const GameDefines.UnitFlags TemplateUnitFlags = GameDefines.UnitFlags.ImmuneToPc | GameDefines.UnitFlags.ImmuneToNpc | GameDefines.UnitFlags.Uninteractible;
    private const float SameSpeed = 0.01f;

    private readonly ICachedDatabaseProvider database;
    private readonly IParameterFactory parameters;
    private readonly IQueryGenerator<CreatureTemplateUpdate> templates;
    private readonly IVendorItemProvider? vendors;
    private readonly bool sameNpcFlags;

    public CreatureTemplateExtractor(ICachedDatabaseProvider database, IParameterFactory parameters,
        IQueryGenerator<CreatureTemplateUpdate> templates, ICurrentCoreVersion core, IEnumerable<IVendorItemProvider> vendors)
    {
        this.database = database;
        this.parameters = parameters;
        this.templates = templates;
        this.vendors = vendors.FirstOrDefault();
        // the first client had other numbers, no client which is sniffed today has them
        sameNpcFlags = core.Current.Version.Major > 1;
    }

    public string Kind => "template";
    public string Description => "Faction, npc flags, immunity to players and creatures, speeds, and seats (the vehicle id) of creatures which are not as in the database";

    private const int UsualPercent = 75;
    private const int SpeedDecimals = 5;
    /// <summary>So many creatures are enough to be sure.</summary>
    private const int ManyCreatures = 3;

    /// <summary>What nearly all of them have. Null = they differ, so something (a script, a spell) changes it.</summary>
    public static T? Usual<T>(IEnumerable<T> values) where T : struct
    {
        var all = values.ToList();
        if (all.Count == 0)
            return null;
        var usual = all.GroupBy(v => v).MaxBy(g => g.Count())!;
        return Amounts.IsAtLeast(usual.Count(), all.Count, UsualPercent) ? usual.Key : null;
    }

    /// <summary>What to change, null = nothing.</summary>
    public static CreatureTemplateUpdate? Compare(ICreatureTemplate template, IReadOnlyList<SniffCreatureLook> looks, bool sameNpcFlags)
    {
        var faction = Usual(looks.Where(l => l.Faction != 0).Select(l => l.Faction));
        var walk = Usual(looks.Where(l => l is { SpeedWalk: > 0, IsMounted: false }).Select(l => MathF.Round(l.SpeedWalk, SpeedDecimals)));
        var run = Usual(looks.Where(l => l is { SpeedRun: > 0, IsMounted: false }).Select(l => MathF.Round(l.SpeedRun, SpeedDecimals)));
        // not every player gets every flag, but whoever gets it, gets it from the template
        var npcFlags = sameNpcFlags ? looks.Aggregate(0u, (all, l) => all | l.NpcFlags) & TemplateNpcFlags & ~(uint)template.NpcFlags : 0;
        var unitFlags = Usual(looks.Select(l => l.UnitFlags & TemplateUnitFlags)) ?? template.UnitFlags;
        var (addUnitFlags, removeUnitFlags) = (unitFlags & TemplateUnitFlags & ~template.UnitFlags, template.UnitFlags & TemplateUnitFlags & ~unitFlags);
        var update = new CreatureTemplateUpdate
        {
            Entry = template.Entry, Comment = template.Name,
            Faction = faction.HasValue && faction != template.FactionTemplate ? faction : null,
            AddNpcFlags = npcFlags != 0 ? npcFlags : null,
            AddUnitFlags = addUnitFlags != 0 ? addUnitFlags : null,
            // (a script can take them away for a scene)
            RemoveUnitFlags = removeUnitFlags != 0 && looks.Count >= ManyCreatures && looks.All(l => (l.UnitFlags & removeUnitFlags) == 0) ? removeUnitFlags : null,
            SpeedWalk = walk.HasValue && MathF.Abs(walk.Value - template.SpeedWalk) > SameSpeed ? walk : null,
            SpeedRun = run.HasValue && MathF.Abs(run.Value - template.SpeedRun) > SameSpeed ? run : null
        };
        return update.IsEmpty ? null : update;
    }

    /// <summary>Of every creature without a speed of its own.</summary>
    private const float UsualWalk = 1, UsualRun = 8 / 7f;

    /// <summary>Later clients took the own speeds of many creatures away: there the usual one says nothing about the older ones.</summary>
    internal static CreatureTemplateUpdate WithoutUsualSpeeds(CreatureTemplateUpdate update) => update with
    {
        SpeedWalk = update.SpeedWalk is { } walk && MathF.Abs(walk - UsualWalk) <= SameSpeed ? null : update.SpeedWalk,
        SpeedRun = update.SpeedRun is { } run && MathF.Abs(run - UsualRun) <= SameSpeed ? null : update.SpeedRun
    };

    private static bool GivesQuests(SniffExtractionContext context, uint entry) => context.Sniffs.Any(s => s.Events.Any(e => e.Entry == entry && e.Type.IsQuest()));

    private async Task<bool> SellsSomething(uint entry) => vendors != null && (await vendors.GetItems(entry)).Count > 0;

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        foreach (var group in context.Creatures.Where(c => c.First.Look != null).GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            if (database.GetCachedCreatureTemplate(group.Key) is not { } template)
                continue;
            var units = group.ToList();
            var notes = new List<string>();
            // (what a player summons has seats as well, but it takes the rest from the player)
            var vehicle = VehicleOf(template, units, notes);
            var ownLooks = context.PlayerSummons.Of(group.Key) != null ? [] : units.Where(u => !u.First.SummonedByPlayer).ToList();
            if (ownLooks.Count > 0)
                units = ownLooks;
            else if (vehicle == null)
                continue;
            var update = Compare(template, ownLooks.Select(u => u.First.Look!).ToList(), sameNpcFlags);
            if (update is { } newer && context.AgeOf(units[0]).IsNewer)
                update = await WithoutNewerClient(context, template, units, newer, notes);
            if (update is { } seen)
                update = WithoutForeignFaction(units, seen, notes);
            if (vehicle != null)
                update = (update ?? new CreatureTemplateUpdate { Entry = template.Entry, Comment = template.Name }) with { VehicleId = vehicle };
            var changes = update is { IsEmpty: false };
            if (changes || context.IncludeExisting)
                result.Add(Suggest(template, units, update, context.AgeOf(units[0]).IsNewer, notes));
        }
    }

    /// <summary>The seats which it has in the sniff and not in the database: nobody can sit on it there.</summary>
    /// <returns>null = it has seats in the database, or in the sniff it has none</returns>
    private uint? VehicleOf(ICreatureTemplate template, List<SniffedObject> units, List<string> notes)
    {
        if (template.VehicleId != 0 || Usual(units.Select(u => u.First.VehicleId ?? 0)) is not (> 0 and var vehicle))
            return null;
        if (parameters.Factory("VehicleIdParameter").Items is { Count: > 0 } known && !known.ContainsKey(vehicle))
        {
            notes.Add($"It is the vehicle {vehicle} in the sniff, which the client of the core does not have: left out");
            return null;
        }
        notes.Add("It has no seats in the database, so nobody can sit on it there");
        return vehicle;
    }

    /// <summary>Later clients changed some creatures: that is no mistake of the database.</summary>
    private async Task<CreatureTemplateUpdate> WithoutNewerClient(SniffExtractionContext context, ICreatureTemplate template, List<SniffedObject> units, CreatureTemplateUpdate update, List<string> notes)
    {
        // they made vendors of others: without items it would be an empty shop
        if (Adds(VendorNpcFlags) && !await SellsSomething(template.Entry))
            LeaveOut(VendorNpcFlags, "The flag of vendors is left out: it sells nothing in the database, and the sniff is of a newer client");
        // they have no ammunition, its vendors sell food there
        if (Adds((uint)GameDefines.NpcFlags.VendorFood) && (template.NpcFlags & GameDefines.NpcFlags.VendorAmmo) != 0 && units.TrueForAll(u => (u.First.Look!.NpcFlags & (uint)GameDefines.NpcFlags.VendorAmmo) == 0))
            LeaveOut((uint)GameDefines.NpcFlags.VendorFood, "The flag of food is left out: the newer client has no ammunition, and its vendors sell food instead");
        // they made givers of quests of others
        if (Adds((uint)GameDefines.NpcFlags.QuestGiver) && !GivesQuests(context, template.Entry))
            LeaveOut((uint)GameDefines.NpcFlags.QuestGiver, "The flag of quest givers is left out: no quest of it was seen, and the sniff is of a newer client");
        return WithoutUsualSpeeds(update);

        bool Adds(uint flags) => ((update.AddNpcFlags ?? 0) & flags) != 0;

        void LeaveOut(uint flags, string why)
        {
            var others = update.AddNpcFlags!.Value & ~flags;
            update = update with { AddNpcFlags = others == 0 ? null : others };
            notes.Add(why);
        }
    }

    private CreatureTemplateUpdate WithoutForeignFaction(List<SniffedObject> units, CreatureTemplateUpdate update, List<string> notes)
    {
        if (update.Faction is not { } faction)
            return update;
        // summons, e.g. totems and pets, get the one of their summoner, whatever their template says
        if (!units.Exists(u => u.First.SummonedBy == null && u.First.Look!.Faction == faction))
            return update with { Faction = null };
        // of a newer client, this one can't show it
        if (Factions.Items is not { Count: > 0 } known || known.ContainsKey(faction))
            return update;
        notes.Add($"The faction {faction} is left out, the editor does not have it");
        return update with { Faction = null };
    }

    private IParameter<long> Factions => parameters.Factory("FactionTemplateParameter");

    /// <param name="template">in the database</param>
    /// <param name="units">the ones which were seen</param>
    /// <param name="update">null = it is as in the database</param>
    /// <param name="isNewer">the sniff is of a later client than the core</param>
    /// <param name="notes">get more</param>
    private SniffCandidate Suggest(ICreatureTemplate template, List<SniffedObject> units, CreatureTemplateUpdate? update, bool isNewer, List<string> notes)
    {
        var changes = update is { IsEmpty: false };
        var maybeByScript = false;
        if (update?.Faction != null)
        {
            notes.Add($"The faction is {Factions.ToString(template.FactionTemplate)} in the database");
            maybeByScript = units.TrueForAll(u => u.First.Spawned);
            if (maybeByScript)
                notes.Add("It was only seen appearing: a script may have set the faction");
        }
        if ((update?.SpeedWalk ?? update?.SpeedRun).HasValue && units.Count < ManyCreatures)
            notes.Add("A spell on it (a slow, a haste) can change the speed, few were seen");
        var hasUnitFlags = update is { } flags && (flags.AddUnitFlags ?? flags.RemoveUnitFlags) != null;
        if (hasUnitFlags && units.Count < ManyCreatures)
            notes.Add("Few were seen: a script can have set the unit flags for a scene");
        if (hasUnitFlags && isNewer)
            notes.Add("The sniff is of a newer client: later the creature can have got other unit flags");
        return new SniffCandidate
        {
            Id = $"template:{template.Entry}", Kind = Kind, Entry = template.Entry, Notes = notes,
            SniffGuids = units.Select(u => u.GuidString).Take(SniffCandidate.MaxGuids).ToList(),
            Packets = units.Select(u => u.First.FirstPacket).Order().Take(SniffCandidate.MaxPackets).ToList(),
            Confidence = units.Count >= ManyCreatures && !maybeByScript && !(hasUnitFlags && isNewer) ? ExtractionConfidence.High : ExtractionConfidence.Medium,
            Title = changes ? $"{template.Name} ({template.Entry}): {string.Join(", ", Describe(template, update!.Value))}" : $"{template.Name} ({template.Entry}) is as in the database",
            Details = new
            {
                seen = units.Count, faction = update?.Faction, addNpcFlags = update?.AddNpcFlags, addUnitFlags = (uint?)update?.AddUnitFlags, removeUnitFlags = (uint?)update?.RemoveUnitFlags, speedWalk = update?.SpeedWalk, speedRun = update?.SpeedRun, vehicleId = update?.VehicleId,
                database = new { faction = template.FactionTemplate, npcFlags = (ulong)template.NpcFlags, unitFlags = (uint)template.UnitFlags, speedWalk = template.SpeedWalk, speedRun = template.SpeedRun }
            },
            CreateQuery = changes ? _ => Task.FromResult<IQuery?>(templates.Update(update!.Value)) : null
        };
    }

    private IEnumerable<string> Describe(ICreatureTemplate template, CreatureTemplateUpdate update)
    {
        if (update.Faction is { } faction)
            yield return $"faction {Factions.ToString(faction)}";
        if (update.VehicleId is { } vehicle)
            yield return $"has the seats of vehicle {vehicle}";
        if (update.AddNpcFlags is { } flags)
            yield return $"npc flags {parameters.Factory("NpcFlagParameter").ToString(flags)}";
        foreach (var change in Describe(update.AddUnitFlags ?? 0, true).Concat(Describe(update.RemoveUnitFlags ?? 0, false)))
            yield return change;
        if (update.SpeedWalk is { } walk)
            yield return $"walks {Speed(walk)} (not {Speed(template.SpeedWalk)})";
        if (update.SpeedRun is { } run)
            yield return $"runs {Speed(run)} (not {Speed(template.SpeedRun)})";
    }

    /// <param name="flags">some of <see cref="TemplateUnitFlags"/></param>
    /// <param name="has">false = the creature does not have them</param>
    internal static IEnumerable<string> Describe(GameDefines.UnitFlags flags, bool has)
    {
        var (byPlayers, byCreatures) = (flags.HasFlag(GameDefines.UnitFlags.ImmuneToPc), flags.HasFlag(GameDefines.UnitFlags.ImmuneToNpc));
        if (byPlayers || byCreatures)
            yield return $"{(has ? "is" : "isn't")} immune to {(byPlayers && byCreatures ? has ? "players and creatures" : "players or creatures" : byPlayers ? "players" : "creatures")}";
        if (flags.HasFlag(GameDefines.UnitFlags.Uninteractible))
            yield return has ? "can't be clicked" : "can be clicked";
    }

    private static string Speed(float speed) => speed.ToString("0.####", CultureInfo.InvariantCulture);
}
