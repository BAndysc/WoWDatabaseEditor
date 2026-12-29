using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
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
    /// <summary>What the usual chance of an item weighs at least, in corpses.</summary>
    private const int UsualWeight = 10;
    /// <summary>An item of a shared loot is dropped everywhere, when so few have it on their own.</summary>
    private const int FewSources = 5;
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

    /// <param name="Id">of the item or the currency</param>
    /// <param name="IsCurrency">they have numbers of their own</param>
    public readonly record struct DroppedItem(int Id, bool IsCurrency);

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
        public Dictionary<DroppedItem, SeenItem> Items { get; } = new();
        public SeenMoney Money { get; set; }
        public List<int> Packets { get; } = new();
    }

    /// <summary>One corpse is told in several packets (a part for the money, a part per player, once more when it is
    /// opened again): all of them are one opening. A chest comes back with the same guid.</summary>
    public static SeenLoot Count(IEnumerable<IReadOnlyList<SniffedLoot>> sniffs, bool isGameObject)
    {
        var result = new SeenLoot();
        var money = new SeenMoney();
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
            foreach (var item in items.GroupBy(i => new DroppedItem(i.Item, i.IsCurrency)))
            {
                if (!result.Items.TryGetValue(item.Key, out var seen))
                    seen = result.Items[item.Key] = new SeenItem();
                // stacks of one item are one drop
                var count = (uint)item.Sum(i => i.Quantity);
                seen.Times++;
                seen.MinCount = Math.Min(seen.MinCount, count);
                seen.MaxCount = Math.Max(seen.MaxCount, count);
            }
            money.Add(opening.Max(l => l.Coins));
            result.Packets.Add((opening.Find(l => l.Items.Count > 0 || l.Coins > 0) ?? opening[0]).Packet);
        }
        result.Openings = openings.Count;
        result.Money = money;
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

    /// <summary>What a creature or a chest dropped, compared with its loot in the database.</summary>
    private sealed record Findings(uint Entry, LootSourceType Type, string Name, SeenLoot Seen)
    {
        public bool IsGameObject => Type == LootSourceType.GameObject;
        /// <summary>The ids of its loot in the database. Empty = it has none.</summary>
        public required IReadOnlyList<uint> LootIds { get; init; }
        public required IReadOnlySet<DroppedItem> Known { get; init; }
        /// <summary>The most dropped one first.</summary>
        public required IReadOnlyList<KeyValuePair<DroppedItem, SeenItem>> Missing { get; init; }
        /// <summary>The missing ones which only those get who have the quest.</summary>
        public required IReadOnlySet<int> QuestItems { get; init; }
        /// <summary>The missing ones which quests want: nobody else drops them, so it is not known who gets them.</summary>
        public required IReadOnlyList<int> WantedItems { get; init; }
        /// <summary>It dropped money, but has none in the database.</summary>
        public required bool SetMoney { get; init; }
        public required LeftOutItems LeftOut { get; init; }
        /// <summary>How others drop the missing ones.</summary>
        public required IReadOnlyDictionary<int, UsualDrop> Usual { get; init; }
        /// <summary>It nearly always drops these in the database, but none dropped in the sniff of a newer client: the missing ones are in their place.</summary>
        public required IReadOnlyList<int> Replaced { get; init; }

        public uint LootId => LootIds.Count > 0 ? LootIds[0] : Entry;
        public bool SetLootId => LootIds.Count == 0 && Missing.Count > 0;
        public bool HasNews => Missing.Count > 0 || SetMoney;
    }

    /// <summary>How many missing items can't be added.</summary>
    /// <param name="Unknown">the client of the editor does not have them</param>
    /// <param name="Taken">a reference in the loot has the same number</param>
    /// <param name="Currencies">the core has none in loot</param>
    /// <param name="Everywhere">world drops: they belong into a loot shared by many</param>
    /// <param name="OfHigherLevels">only creatures of higher levels drop them: in newer clients the zones have other levels</param>
    private readonly record struct LeftOutItems(int Unknown, int Taken, int Currencies, IReadOnlyList<UsualDrop> Everywhere, IReadOnlyList<int> OfHigherLevels);

    /// <summary>So rarely an item is missing in all corpses by chance, in percent.</summary>
    private const float RarelyByChance = 10;

    /// <param name="chance">of the item in the database, in percent</param>
    /// <param name="corpses">without it</param>
    /// <returns>that is no chance</returns>
    internal static bool IsGone(float chance, int corpses) => MathF.Pow(1 - Math.Clamp(chance, 0, 100) / 100, corpses) * 100 <= RarelyByChance;

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (rows == null)
            return;
        var dropLevels = new DropLevels(database);
        var loots = context.Sniffs.SelectMany((s, i) => s.Loots.Select(l => (Sniff: i, Loot: l, Type: TypeOf(l))))
            .Where(l => l.Type != null && l.Loot.Entry != 0 && (context.OnlyEntry is not { } only || only == l.Loot.Entry))
            .GroupBy(l => (Entry: l.Loot.IsGameObject ? l.Loot.Entry : EntryIn(l.Loot.Entry, l.Loot.Mode), Type: l.Type!.Value));
        foreach (var group in loots)
        {
            token.ThrowIfCancellationRequested();
            var ofSniffs = group.GroupBy(l => l.Sniff).Select(g => (IReadOnlyList<SniffedLoot>)g.Select(l => l.Loot).ToList());
            var isNewer = group.Any(l => new SniffAge(context.Sniffs[l.Sniff].ClientMajorVersion, context.CoreMajorVersion).IsNewer);
            if (await Compare(rows, group.Key.Entry, group.Key.Type, ofSniffs, isNewer ? dropLevels : null) is { } findings && (findings.HasNews || context.IncludeExisting))
            {
                var notes = await NotesOf(findings);
                if (group.First().Loot.Entry is var normal && normal != group.Key.Entry)
                    notes.Insert(0, $"Seen in a more difficult dungeon: there the core uses the template {group.Key.Entry} for {normal}, with loot and money of its own");
                result.Add(CandidateOf(rows, findings, notes));
            }
        }
    }

    /// <summary>In the more difficult dungeons the core takes the loot of another template, the sniff shows the normal one.</summary>
    private uint EntryIn(uint entry, DungeonModes? mode)
    {
        if (database.GetCachedCreatureTemplate(entry) is not { } normal)
            return entry;
        var other = mode switch
        {
            DungeonModes.Heroic => normal.DifficultyEntry1,
            DungeonModes.HeroicOf10 => normal.DifficultyEntry2,
            DungeonModes.HeroicOf25 => normal.DifficultyEntry3,
            _ => 0u
        };
        return other > 0 && database.GetCachedCreatureTemplate(other) != null ? other : entry;
    }

    /// <param name="rows">of the core</param>
    /// <param name="entry">whose loot it is</param>
    /// <param name="type">of the loot</param>
    /// <param name="loots">of each sniff</param>
    /// <param name="levelsOfNewer">null = no sniff is of a newer client</param>
    /// <returns>null = it is not in the database, or can't have loot</returns>
    private async Task<Findings?> Compare(ILootRowProvider rows, uint entry, LootSourceType type, IEnumerable<IReadOnlyList<SniffedLoot>> loots, DropLevels? levelsOfNewer)
    {
        var isGameObject = type == LootSourceType.GameObject;
        var name = isGameObject ? database.GetCachedGameObjectTemplate(entry)?.Name : database.GetCachedCreatureTemplate(entry)?.Name;
        if (name == null || await GetLootIds(entry, type) is not { } ids)
            return null;
        var seen = Count(loots, isGameObject);
        var known = new HashSet<DroppedItem>();
        foreach (var id in ids)
            await Collect(type, id, known, new HashSet<uint>());

        var missing = seen.Items.Where(i => !known.Contains(i.Key)).OrderByDescending(i => i.Value.Times).ToList();
        var unknown = missing.RemoveAll(i => !Exists(i.Key));
        var currencies = rows.HasCurrencies ? 0 : missing.RemoveAll(i => i.Key.IsCurrency);
        var taken = 0;
        if (rows.ReferencesTakeItemNumbers && missing.Count > 0 && ids.Count > 0)
        {
            var references = (await database.GetLoot(type, ids[0])).Where(l => l.IsReference()).Select(l => l.ItemOrCurrencyId).ToHashSet();
            taken = missing.RemoveAll(i => references.Contains(i.Key.Id));
        }
        var usual = (await rows.GetUsualDrops(type, missing.Where(i => !i.Key.IsCurrency).Select(i => i.Key.Id).ToList())).ToDictionary(u => u.Item);
        var everywhere = missing.Where(i => !i.Key.IsCurrency).Select(i => usual.GetValueOrDefault(i.Key.Id))
            .Where(u => u is { Reference: not null, Sources: <= FewSources }).ToList();
        missing.RemoveAll(i => !i.Key.IsCurrency && everywhere.Any(u => u.Item == i.Key.Id));
        List<int> ofHigherLevels = [];
        if (type == LootSourceType.Creature && levelsOfNewer != null && database.GetCachedCreatureTemplate(entry) is { MaxLevel: > 0 and var level })
            ofHigherLevels = [.. missing.Select(i => i.Key).Where(i => !i.IsCurrency && levelsOfNewer.LowestOf(usual.GetValueOrDefault(i.Id)) > level).Select(i => i.Id)];
        missing.RemoveAll(i => !i.Key.IsCurrency && ofHigherLevels.Contains(i.Key.Id));
        List<int> replaced = levelsOfNewer == null || missing.Count == 0 || ids.Count != 1 ? []
            : [.. (await database.GetLoot(type, ids[0])).Where(l => !l.IsReference() && l.Reference == 0 && !l.IsCurrency() && !l.QuestRequired && IsGone(l.Chance, seen.Openings)
                && !seen.Items.ContainsKey(new DroppedItem(l.ItemOrCurrencyId, false))).Select(l => l.ItemOrCurrencyId)];
        var items = missing.Where(i => !i.Key.IsCurrency).Select(i => i.Key.Id).ToList();
        var ofQuests = items.Count == 0 ? new HashSet<int>() : await rows.GetQuestItemsOf(type, entry);
        var wanted = (await rows.GetQuestItems(items)).Where(i => !usual.ContainsKey(i) && !ofQuests.Contains(i)).ToList();
        return new Findings(entry, type, name, seen)
        {
            LootIds = ids, Known = known, Missing = missing, LeftOut = new LeftOutItems(unknown, taken, currencies, everywhere, ofHigherLevels), Usual = usual, Replaced = replaced,
            QuestItems = items.Where(i => ofQuests.Contains(i) || usual.GetValueOrDefault(i).ForQuest || rows.KnowsQuestItems && wanted.Contains(i)).ToHashSet(),
            WantedItems = rows.KnowsQuestItems ? [] : wanted,
            SetMoney = type == LootSourceType.Creature && seen.Money.Corpses > 0 && await rows.GetMaxMoney(entry) == 0
        };
    }

    private async Task<List<string>> NotesOf(Findings loot)
    {
        var seen = loot.Seen;
        var what = (loot.IsGameObject ? "opening" : loot.Type == LootSourceType.Creature ? "corpse" : "creature") + (seen.Openings == 1 ? "" : "s");
        var notes = new List<string>
        {
            loot.Missing.Count == 0 ? $"{seen.Openings} {what} seen" : $"The chances are of {seen.Openings} {what}{(seen.Openings >= GoodSample ? ": check them"
                : loot.Missing.Any(i => UsualChance(loot, i.Key) != null) ? " and of how others drop the items: check them" : ": only a guess, set them yourself")}"
        };
        if (loot.Known.Count == 0)
            notes.Add("It has no loot in the database");
        if (loot.QuestItems.Count > 0)
            notes.Add($"Set as dropped only for those who have the quest: {NamesOf(loot.QuestItems)}");
        if (loot.WantedItems.Count > 0)
            notes.Add($"Quests want {NamesOf(loot.WantedItems)}: set QuestRequired when only those who have the quest get it");
        if (loot.LootIds.Count > 1)
            notes.Add($"{(loot.IsGameObject ? "The chest has several kinds of loot" : "The difficulties have loot of their own")} ({string.Join(", ", loot.LootIds)}) and the sniff does not tell which one it is: the rows go to {loot.LootId}");
        if (loot.LeftOut.Unknown > 0)
            notes.Add($"{loot.LeftOut.Unknown} items left out, the editor does not have them");
        if (loot.LeftOut.Taken > 0)
            notes.Add($"{loot.LeftOut.Taken} items left out, a reference in the loot has the same number");
        if (loot.LeftOut.Everywhere.Count > 0)
            notes.Add("World drops, left out: " + string.Join(", ", loot.LeftOut.Everywhere.Select(u => $"{NameOf(new DroppedItem(u.Item, false))} (of the reference {u.Reference})")) +
                      ". When it has no world drops yet, give it the references the others of its level have");
        if (loot.LeftOut.OfHigherLevels.Count > 0)
            notes.Add($"Left out: {NamesOf(loot.LeftOut.OfHigherLevels)}. In the database only creatures of higher levels drop that, and the creatures of the newer client have other levels");
        if (loot.Replaced.Count > 0)
            notes.Add($"{NamesOf(loot.Replaced)} often drops in the database, but never did in the sniff of a newer client: probably that was replaced, and then the creature would drop both");
        if (loot.LeftOut.Currencies > 0)
            notes.Add($"{loot.LeftOut.Currencies} currencies left out, this core has none in loot");
        if (loot.Type == LootSourceType.Creature && seen.Money is { Corpses: > 0 } money)
            notes.Add($"Money: {(money.Min == money.Max ? money.Min : $"{money.Min} - {money.Max}")} copper{(loot.SetMoney ? ", none in the database. A group shares it" : "")}" +
                      (loot.SetMoney && money.IsRangeGuessed ? $". Seen only {money.Corpses.Times()}: the usual range around it is set" : ""));
        if (loot.IsGameObject && loot.LootIds.Count == 0)
            notes.Add("The template has no loot id: nothing to add the rows to");
        // the entry is the usual id, unless another creature has it already
        if (loot is { SetLootId: true, IsGameObject: false } && (await database.GetLoot(loot.Type, loot.LootId)).Count > 0)
            notes.Add($"There is loot with the id {loot.LootId} already, check whose it is: it will be used");
        return notes;
    }

    private SniffCandidate CandidateOf(ILootRowProvider rows, Findings loot, List<string> notes)
    {
        var (entry, type, seen, missing) = (loot.Entry, loot.Type, loot.Seen, loot.Missing);
        var typeName = type.ToString().ToLowerInvariant();
        return new SniffCandidate
        {
            Id = $"loot:{typeName}:{entry}", Kind = Kind, Entry = entry, Notes = notes,
            Packets = seen.Packets.Take(SniffCandidate.MaxPackets).ToList(),
            Confidence = loot.Replaced.Count > 0 ? ExtractionConfidence.Low : seen.Openings >= GoodSample ? ExtractionConfidence.High : ExtractionConfidence.Medium,
            Title = $"{loot.Name} ({entry}){(type is LootSourceType.Creature or LootSourceType.GameObject ? "" : $", {typeName}")}: " +
                    (missing.Count > 0 ? $"drops {missing.OrderByDescending(i => i.Value.Times).Select(i => i.Key).ToList().First(ShownItems.InTitle, TitleOf)}, not in its loot" : loot.SetMoney
                        ? "has money, but none in the database" : "drops what the database has"),
            Details = new
            {
                opened = seen.Openings, coins = seen.Money.Corpses > 0 ? new[] { seen.Money.Min, seen.Money.Max } : null, inDatabase = loot.Known.Count,
                missing = missing.Select(i => new { item = i.Key.Id, currency = i.Key.IsCurrency, name = NameOf(i.Key),
                    times = i.Value.Times, min = i.Value.MinCount, max = i.Value.MaxCount }).ToList()
            },
            CreateQuery = !loot.HasNews || loot is { IsGameObject: true, SetLootId: true } ? null : _ => Task.FromResult<IQuery?>(QueryOf(rows, loot))
        };
    }

    private IQuery QueryOf(ILootRowProvider rows, Findings loot)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        if (loot.SetLootId)
            transaction.Add(rows.SetCreatureLootId(loot.Type, loot.Entry, loot.LootId));
        if (loot.SetMoney)
        {
            var (min, max) = loot.Seen.Money.Range();
            transaction.Add(rows.SetMoney(loot.Entry, min, max));
        }
        if (loot.Missing.Count > 0)
            transaction.Add(rows.Insert(loot.Type, loot.LootId, loot.Missing.Select(i => new LootRow(i.Key.Id, i.Key.IsCurrency,
                Chance(i.Value.Times, loot.Seen.Openings, UsualChance(loot, i.Key)), !i.Key.IsCurrency && loot.QuestItems.Contains(i.Key.Id),
                Math.Clamp(i.Value.MinCount, 1, MaxCount), Math.Clamp(i.Value.MaxCount, 1, MaxCount), NameOf(i.Key))).ToList()));
        return transaction.Close();
    }

    private static float? UsualChance(Findings loot, DroppedItem item) =>
        !item.IsCurrency && loot.Usual.TryGetValue(item.Id, out var usual) && usual.Sources > 0 ? usual.Chance : null;

    /// <summary>In percents. Few corpses say little: the usual chance of the item counts like some more of them.</summary>
    public static float Chance(int times, int openings, float? usual) => openings < GoodSample && usual is { } others
        ? MathF.Max(1, MathF.Round((100f * times + others * WeightOf(others)) / (openings + WeightOf(others))))
        : MathF.Round(100f * times / openings, 1);

    /// <summary>In corpses: a rare item weighs as many as it needs to drop once. One which dropped by chance would look frequent otherwise.</summary>
    private static float WeightOf(float usual) => usual > 0 ? MathF.Max(UsualWeight, 100 / usual) : UsualWeight;

    /// <summary>Null = it can't have loot, empty = it has none yet.</summary>
    private async Task<List<uint>?> GetLootIds(uint entry, LootSourceType type)
    {
        if (type == LootSourceType.GameObject)
            return database.GetCachedGameObjectTemplate(entry) is { } chest && chest.GetLootId() != null ? chest.GetLootIds().ToList() : null;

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

    private async Task Collect(LootSourceType type, uint id, HashSet<DroppedItem> items, HashSet<uint> visited)
    {
        foreach (var loot in await database.GetLoot(type, id))
        {
            if (!loot.IsReference() && loot.Reference == 0)
                items.Add(new DroppedItem(Math.Abs(loot.ItemOrCurrencyId), loot.IsCurrency() || (int)loot.LootType == MasterCurrencyType));
            else if (visited.Add(loot.Reference))
                await Collect(LootSourceType.Reference, loot.Reference, items, visited);
        }
    }

    private Dictionary<long, SelectOption>? OptionsOf(bool isCurrency) => parameters.Factory(isCurrency ? "CurrencyTypeParameter" : "ItemParameter").Items;

    private string? NameOf(DroppedItem item) => OptionsOf(item.IsCurrency) is { } options && options.TryGetValue(item.Id, out var option) && option.Name.Length > 0 ? option.Name : null;

    private string TitleOf(DroppedItem item) => NameOf(item) is { } name ? $"{name} ({item.Id})" : $"{(item.IsCurrency ? "currency" : "item")} {item.Id}";

    private string NamesOf(IEnumerable<int> items) => string.Join(", ", items.Select(i => NameOf(new DroppedItem(i, false)) ?? i.ToString()));

    // loot of a newer client has items which this one can't show
    private bool Exists(DroppedItem item) => OptionsOf(item.IsCurrency) is not { Count: > 0 } options || options.ContainsKey(item.Id);
}
