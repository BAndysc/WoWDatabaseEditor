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

/// <summary>What the template of a creature says otherwise than the sniff: its faction, npc flags and speeds.</summary>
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
    public string Description => "Faction, npc flags and speeds of creatures which are not as in the database";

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
        var update = new CreatureTemplateUpdate
        {
            Entry = template.Entry, Comment = template.Name,
            Faction = faction.HasValue && faction != template.FactionTemplate ? faction : null,
            AddNpcFlags = npcFlags != 0 ? npcFlags : null,
            SpeedWalk = walk.HasValue && MathF.Abs(walk.Value - template.SpeedWalk) > SameSpeed ? walk : null,
            SpeedRun = run.HasValue && MathF.Abs(run.Value - template.SpeedRun) > SameSpeed ? run : null
        };
        return update is { Faction: null, AddNpcFlags: null, SpeedWalk: null, SpeedRun: null } ? null : update;
    }

    /// <summary>Of every creature without a speed of its own.</summary>
    private const float UsualWalk = 1, UsualRun = 8 / 7f;

    /// <summary>Later clients took the own speeds of many creatures away: there the usual one says nothing about the older ones.</summary>
    internal static CreatureTemplateUpdate WithoutUsualSpeeds(CreatureTemplateUpdate update) => update with
    {
        SpeedWalk = update.SpeedWalk is { } walk && MathF.Abs(walk - UsualWalk) <= SameSpeed ? null : update.SpeedWalk,
        SpeedRun = update.SpeedRun is { } run && MathF.Abs(run - UsualRun) <= SameSpeed ? null : update.SpeedRun
    };

    /// <summary>The faction of the one who summoned it, null = not known.</summary>
    private static uint? FactionOfSummoner(SniffExtractionContext context, SniffedObject summon) => summon.First.SummonedBy is { } summoner
        ? context.Creatures.Find(c => c.GuidString == summoner)?.First.Look?.Faction : null;

    private static bool GivesQuests(SniffExtractionContext context, uint entry) => context.Sniffs.Any(s => s.Events.Any(e => e.Entry == entry && e.Type.IsQuest()));

    private async Task<bool> SellsSomething(uint entry) => vendors != null && (await vendors.GetItems(entry)).Count > 0;

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var factions = parameters.Factory("FactionTemplateParameter");
        var npcFlags = parameters.Factory("NpcFlagParameter");
        foreach (var group in context.Creatures.Where(c => c.First.Look != null && !c.First.SummonedByPlayer).GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            var entry = group.Key;
            if (database.GetCachedCreatureTemplate(entry) is not { } template || context.PlayerSummons.Of(entry) != null)
                continue;
            var units = group.ToList();
            var update = Compare(template, units.Select(u => u.First.Look!).ToList(), sameNpcFlags);
            var notes = new List<string>();
            // later clients made vendors of others: without items it would be an empty shop
            if (update?.AddNpcFlags is { } added && (added & VendorNpcFlags) != 0 && context.AgeOf(units[0]).IsNewer && !await SellsSomething(entry))
            {
                var others = added & ~VendorNpcFlags;
                update = update.Value with { AddNpcFlags = others == 0 ? null : others };
                notes.Add("The flag of vendors is left out: it sells nothing in the database, and the sniff is of a newer client");
            }
            // later clients have no ammunition, its vendors sell food there
            if (update?.AddNpcFlags is { } food && (food & (uint)GameDefines.NpcFlags.VendorFood) != 0 && (template.NpcFlags & GameDefines.NpcFlags.VendorAmmo) != 0
                && units.TrueForAll(u => (u.First.Look!.NpcFlags & (uint)GameDefines.NpcFlags.VendorAmmo) == 0) && context.AgeOf(units[0]).IsNewer)
            {
                var others = food & ~(uint)GameDefines.NpcFlags.VendorFood;
                update = update.Value with { AddNpcFlags = others == 0 ? null : others };
                notes.Add("The flag of food is left out: the newer client has no ammunition, and its vendors sell food instead");
            }
            // later clients made givers of quests of others
            if (update?.AddNpcFlags is { } giver && (giver & (uint)GameDefines.NpcFlags.QuestGiver) != 0 && context.AgeOf(units[0]).IsNewer && !GivesQuests(context, entry))
            {
                var others = giver & ~(uint)GameDefines.NpcFlags.QuestGiver;
                update = update.Value with { AddNpcFlags = others == 0 ? null : others };
                notes.Add("The flag of quest givers is left out: no quest of it was seen, and the sniff is of a newer client");
            }
            if (update is { } speeds && context.AgeOf(units[0]).IsNewer)
                update = WithoutUsualSpeeds(speeds);
            // summons, e.g. totems, get the one of their summoner, whatever their template says
            if (update?.Faction is { } summoned && units.Exists(u => FactionOfSummoner(context, u) == summoned))
                update = update.Value with { Faction = null };
            // of a newer client, this one can't show it
            if (update is { Faction: { } sniffedFaction } && factions.Items is { Count: > 0 } known && !known.ContainsKey(sniffedFaction))
            {
                update = update.Value with { Faction = null };
                notes.Add($"The faction {sniffedFaction} is left out, the editor does not have it");
            }
            bool changes = update is { } u2 && (u2.Faction.HasValue || u2.AddNpcFlags.HasValue || u2.SpeedWalk.HasValue || u2.SpeedRun.HasValue);
            if (!changes && !context.IncludeExisting)
                continue;

            var parts = new List<string>();
            bool maybeByScript = false;
            if (changes)
            {
                var diff = update!.Value;
                if (diff.Faction is { } faction)
                {
                    parts.Add($"faction {factions.ToString(faction)}");
                    notes.Add($"The faction is {factions.ToString(template.FactionTemplate)} in the database");
                    maybeByScript = units.All(u => u.First.Spawned);
                    if (maybeByScript)
                        notes.Add("It was only seen appearing: a script may have set the faction");
                }
                if (diff.AddNpcFlags is { } flags)
                    parts.Add($"npc flags {npcFlags.ToString(flags)}");
                if (diff.SpeedWalk is { } walk)
                    parts.Add($"walks {Speed(walk)} (not {Speed(template.SpeedWalk)})");
                if (diff.SpeedRun is { } run)
                    parts.Add($"runs {Speed(run)} (not {Speed(template.SpeedRun)})");
                if ((diff.SpeedWalk ?? diff.SpeedRun).HasValue && units.Count < ManyCreatures)
                    notes.Add("A spell on it (a slow, a haste) can change the speed, few were seen");
            }
            result.Add(new SniffCandidate
            {
                Id = $"template:{entry}", Kind = Kind, Entry = entry, Notes = notes,
                SniffGuids = units.Select(u => u.GuidString).Take(SniffCandidate.MaxGuids).ToList(),
                Packets = units.Select(u => u.First.FirstPacket).Order().Take(SniffCandidate.MaxPackets).ToList(),
                Confidence = units.Count >= ManyCreatures && !maybeByScript ? ExtractionConfidence.High : ExtractionConfidence.Medium,
                Title = changes ? $"{template.Name} ({entry}): {string.Join(", ", parts)}" : $"{template.Name} ({entry}) is as in the database",
                Details = new
                {
                    seen = units.Count, faction = update?.Faction, addNpcFlags = update?.AddNpcFlags, speedWalk = update?.SpeedWalk, speedRun = update?.SpeedRun,
                    database = new { faction = template.FactionTemplate, npcFlags = (ulong)template.NpcFlags, speedWalk = template.SpeedWalk, speedRun = template.SpeedRun }
                },
                CreateQuery = changes ? _ => Task.FromResult<IQuery?>(templates.Update(update!.Value)) : null
            });
        }
    }

    private static string Speed(float speed) => speed.ToString("0.####", CultureInfo.InvariantCulture);
}
