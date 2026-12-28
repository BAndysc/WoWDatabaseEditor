using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>What creatures and chests dropped in the sniff and can't drop in the database.</summary>
[AutoRegister]
[SingleInstance]
public class LootExtractor : ISniffCandidateExtractor
{
    /// <summary>From how many corpses a chance is more than a guess.</summary>
    private const int GoodSample = 20;
    /// <summary>A chest which is opened again after this time has new loot.</summary>
    private const long SameOpeningMs = 60_000;
    /// <summary>The counts are a tinyint.</summary>
    private const uint MaxCount = 255;
    private const int MasterCurrencyType = 2;

    private readonly ICachedDatabaseProvider database;
    private readonly IParameterFactory parameters;
    private readonly ILootRowProvider? rows;

    public LootExtractor(ICachedDatabaseProvider database, IParameterFactory parameters, IEnumerable<ILootRowProvider> rows)
    {
        this.database = database;
        this.parameters = parameters;
        this.rows = rows.FirstOrDefault();
    }

    public string Kind => "loot";
    public string Description => "Items a creature (corpse, skinning, pickpocketing) or a chest dropped in the sniff, but can't drop in the database";

    public sealed class SeenItem
    {
        public int Times { get; set; }
        public uint MinCount { get; set; } = uint.MaxValue;
        public uint MaxCount { get; set; }
    }

    public sealed class SeenLoot
    {
        /// <summary>How many corpses or chests were opened.</summary>
        public int Openings { get; set; }
        public Dictionary<(int Item, bool IsCurrency), SeenItem> Items { get; } = new();
        public uint MinCoins { get; set; } = uint.MaxValue;
        public uint MaxCoins { get; set; }
        public List<int> Packets { get; } = new();
    }

    /// <summary>One corpse is told in several packets (a part for the money, a part per player, once more when it is
    /// opened again): all of them are one opening. A chest comes back with the same guid.</summary>
    public static SeenLoot Count(IEnumerable<IReadOnlyList<SniffedLoot>> sniffs, bool isGameObject)
    {
        var result = new SeenLoot();
        var openings = new List<List<SniffedLoot>>();
        foreach (var loots in sniffs)
            foreach (var ofOwner in loots.GroupBy(l => l.Owner))
            {
                List<SniffedLoot>? opening = null;
                foreach (var loot in ofOwner)
                {
                    if (opening == null || isGameObject && loot.TimeMs - opening[^1].TimeMs > SameOpeningMs)
                        openings.Add(opening = new List<SniffedLoot>());
                    opening.Add(loot);
                }
            }

        foreach (var opening in openings)
        {
            // items of an opened again corpse are the same places of the same list
            var items = opening.SelectMany(l => l.Items.Select(i => (Place: (l.LootObject, i.ListId, i.Item, i.IsCurrency), i.Quantity)))
                .GroupBy(i => i.Place).Select(g => (g.Key.Item, g.Key.IsCurrency, Quantity: g.Max(i => i.Quantity)));
            foreach (var item in items.GroupBy(i => (i.Item, i.IsCurrency)))
            {
                if (!result.Items.TryGetValue(item.Key, out var seen))
                    seen = result.Items[item.Key] = new SeenItem();
                // stacks of one item are one drop
                var count = (uint)item.Sum(i => i.Quantity);
                seen.Times++;
                seen.MinCount = Math.Min(seen.MinCount, count);
                seen.MaxCount = Math.Max(seen.MaxCount, count);
            }
            var coins = opening.Max(l => l.Coins);
            result.MinCoins = Math.Min(result.MinCoins, coins);
            result.MaxCoins = Math.Max(result.MaxCoins, coins);
            result.Packets.Add(opening[0].Packet);
        }
        result.Openings = openings.Count;
        return result;
    }

    private static LootSourceType? TypeOf(SniffedLoot loot)
    {
        if (loot.IsGameObject)
            return loot.Reason == SniffedLoot.ReasonFishing ? null : LootSourceType.GameObject;
        return loot.Reason switch
        {
            SniffedLoot.ReasonCorpse => LootSourceType.Creature,
            SniffedLoot.ReasonPickpocketing => LootSourceType.Pickpocketing,
            SniffedLoot.ReasonSkinning => LootSourceType.Skinning,
            _ => null
        };
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (rows == null)
            return;
        var loots = context.Sniffs.SelectMany((s, i) => s.Loots.Select(l => (Sniff: i, Loot: l, Type: TypeOf(l))))
            .Where(l => l.Type != null && l.Loot.Entry != 0 && (context.OnlyEntry is not { } only || only == l.Loot.Entry))
            .GroupBy(l => (l.Loot.Entry, Type: l.Type!.Value));
        foreach (var group in loots)
        {
            token.ThrowIfCancellationRequested();
            var (entry, type) = group.Key;
            var isGameObject = type == LootSourceType.GameObject;
            var name = isGameObject ? database.GetCachedGameObjectTemplate(entry)?.Name : database.GetCachedCreatureTemplate(entry)?.Name;
            if (name == null)
                continue;
            var seen = Count(group.GroupBy(l => l.Sniff).Select(g => (IReadOnlyList<SniffedLoot>)g.Select(l => l.Loot).ToList()), isGameObject);
            var ids = await GetLootIds(entry, type);
            if (ids == null)
                continue; // not something with a loot table
            var known = new HashSet<(int, bool)>();
            foreach (var id in ids)
                await Collect(type, id, known, new HashSet<uint>());

            var missing = seen.Items.Where(i => !known.Contains(i.Key)).OrderByDescending(i => i.Value.Times).ToList();
            var unknown = missing.RemoveAll(i => !Exists(i.Key.Item, i.Key.IsCurrency));
            var currencies = rows.HasCurrencies ? 0 : missing.RemoveAll(i => i.Key.IsCurrency);
            var taken = 0;
            if (rows.ReferencesTakeItemNumbers && missing.Count > 0 && ids.Count > 0)
            {
                var references = (await database.GetLoot(type, ids[0])).Where(l => l.IsReference()).Select(l => l.ItemOrCurrencyId).ToHashSet();
                taken = missing.RemoveAll(i => references.Contains(i.Key.Item));
            }
            // seen money of a creature which has none
            var setMoney = type == LootSourceType.Creature && seen.MaxCoins > 0 && await rows.GetMaxMoney(entry) == 0;
            if (missing.Count == 0 && !setMoney && !context.IncludeExisting)
                continue;

            var questItems = await rows.GetQuestItems(missing.Where(i => !i.Key.IsCurrency).Select(i => i.Key.Item).ToList());
            var newRows = missing.Select(i => new LootRow(i.Key.Item, i.Key.IsCurrency, MathF.Round(100f * i.Value.Times / seen.Openings, 1),
                rows.KnowsQuestItems && questItems.Contains(i.Key.Item), Math.Clamp(i.Value.MinCount, 1, MaxCount), Math.Clamp(i.Value.MaxCount, 1, MaxCount),
                NameOf(i.Key.Item, i.Key.IsCurrency))).ToList();

            var what = (isGameObject ? "opening" : type == LootSourceType.Creature ? "corpse" : "creature") + (seen.Openings == 1 ? "" : "s");
            var notes = new List<string> { $"The chances are of {seen.Openings} {what}: {(seen.Openings < GoodSample ? "only a guess, set them yourself" : "check them")}" };
            if (known.Count == 0)
                notes.Add("It has no loot in the database");
            if (questItems.Count > 0)
                notes.Add(rows.KnowsQuestItems
                    ? $"{questItems.Count} quest items: set as dropped only for those who have the quest"
                    : $"Quests want {string.Join(", ", questItems.Select(i => NameOf(i, false) ?? i.ToString()))}: set QuestRequired when only those who have the quest get it");
            if (ids.Count > 1)
                notes.Add($"The difficulties have loot of their own ({string.Join(", ", ids)}) and the sniff does not tell which one it is: the rows go to {ids[0]}");
            if (unknown > 0)
                notes.Add($"{unknown} items left out, the editor does not have them");
            if (taken > 0)
                notes.Add($"{taken} items left out, a reference in the loot has the same number");
            if (currencies > 0)
                notes.Add($"{currencies} currencies left out, this core has none in loot");
            if (type == LootSourceType.Creature && seen.MaxCoins > 0)
                notes.Add($"Money: {seen.MinCoins} - {seen.MaxCoins} copper{(setMoney ? ", none in the database. A group shares it" : "")}");
            if (isGameObject && ids.Count == 0)
                notes.Add("The template has no loot id: nothing to add the rows to");

            var lootId = ids.Count > 0 ? ids[0] : entry;
            var setLootId = ids.Count == 0 && missing.Count > 0;
            if (setLootId && !isGameObject)
            {
                // the entry is the usual id, unless another creature has it already
                var existing = await database.GetLoot(type, entry);
                if (existing.Count > 0)
                    notes.Add($"There is loot with the id {entry} already, check whose it is: it will be used");
            }
            result.Add(new SniffCandidate
            {
                Id = $"loot:{type.ToString().ToLowerInvariant()}:{entry}", Kind = Kind, Entry = entry, Notes = notes,
                Packets = seen.Packets.Take(SniffCandidate.MaxPackets).ToList(),
                Confidence = seen.Openings >= GoodSample ? ExtractionConfidence.High : ExtractionConfidence.Medium,
                Title = $"{name} ({entry}){(type is LootSourceType.Creature or LootSourceType.GameObject ? "" : $", {type.ToString().ToLowerInvariant()}")}: " +
                        (missing.Count > 0 ? $"{missing.Count} dropped {(missing.Count == 1 ? "item is" : "items are")} not in its loot" : setMoney
                            ? "has money, but none in the database" : "drops what the database has"),
                Details = new
                {
                    opened = seen.Openings, coins = seen.MaxCoins > 0 ? new[] { seen.MinCoins, seen.MaxCoins } : null, inDatabase = known.Count,
                    missing = missing.Select(i => new { item = i.Key.Item, currency = i.Key.IsCurrency, name = NameOf(i.Key.Item, i.Key.IsCurrency),
                        times = i.Value.Times, min = i.Value.MinCount, max = i.Value.MaxCount }).ToList()
                },
                CreateQuery = missing.Count == 0 && !setMoney || isGameObject && setLootId ? null : _ =>
                {
                    var transaction = Queries.BeginTransaction(DataDatabaseType.World);
                    if (setLootId)
                        transaction.Add(rows.SetCreatureLootId(type, entry, lootId));
                    if (setMoney)
                        transaction.Add(rows.SetMoney(entry, Math.Max(1, seen.MinCoins), seen.MaxCoins));
                    if (newRows.Count > 0)
                        transaction.Add(rows.Insert(type, lootId, newRows));
                    return Task.FromResult<IQuery?>(transaction.Close());
                }
            });
        }
    }

    /// <summary>Null = it can't have loot, empty = it has none yet.</summary>
    private async Task<List<uint>?> GetLootIds(uint entry, LootSourceType type)
    {
        if (type == LootSourceType.GameObject)
            return database.GetCachedGameObjectTemplate(entry)?.GetLootId() is { } id ? id == 0 ? new List<uint>() : new List<uint> { id } : null;

        var template = database.GetCachedCreatureTemplate(entry)!;
        var ids = new List<uint>();
        if (type == LootSourceType.Creature)
            for (int i = 0; i < template.LootCount; ++i)
                ids.Add(template.GetLootId(i));
        else
            ids.Add(type == LootSourceType.Skinning ? template.SkinningLootId : template.PickpocketLootId);
        foreach (var difficulty in await database.GetCreatureTemplateDifficulties(entry))
            ids.Add(type switch
            {
                LootSourceType.Creature => difficulty.LootId,
                LootSourceType.Skinning => difficulty.SkinningLootId,
                _ => difficulty.PickpocketLootId
            });
        return ids.Where(i => i != 0).Distinct().ToList();
    }

    private async Task Collect(LootSourceType type, uint id, HashSet<(int, bool)> items, HashSet<uint> visited)
    {
        foreach (var loot in await database.GetLoot(type, id))
        {
            if (!loot.IsReference() && loot.Reference == 0)
                items.Add((Math.Abs(loot.ItemOrCurrencyId), loot.IsCurrency() || (int)loot.LootType == MasterCurrencyType));
            else if (visited.Add(loot.Reference))
                await Collect(LootSourceType.Reference, loot.Reference, items, visited);
        }
    }

    private Dictionary<long, SelectOption>? OptionsOf(bool isCurrency) => parameters.Factory(isCurrency ? "CurrencyTypeParameter" : "ItemParameter").Items;

    private string? NameOf(int item, bool isCurrency) => OptionsOf(isCurrency) is { } options && options.TryGetValue(item, out var option) && option.Name.Length > 0 ? option.Name : null;

    // loot of a newer client has items which this one can't show
    private bool Exists(int item, bool isCurrency) => OptionsOf(isCurrency) is not { Count: > 0 } options || options.ContainsKey(item);
}
