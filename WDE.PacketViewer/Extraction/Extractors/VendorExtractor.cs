using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>What vendors sold in the sniff and do not sell in the database.</summary>
[AutoRegister]
[SingleInstance]
public class VendorExtractor : ISniffCandidateExtractor
{
    private const uint TypeCurrency = 2;

    private readonly ICachedDatabaseProvider database;
    private readonly IParameterFactory parameters;
    private readonly IVendorItemProvider? vendors;

    public VendorExtractor(ICachedDatabaseProvider database, IParameterFactory parameters, IEnumerable<IVendorItemProvider> vendors)
    {
        this.database = database;
        this.parameters = parameters;
        this.vendors = vendors.FirstOrDefault();
    }

    public string Kind => "vendor";
    public string Description => "Items a vendor sells in the sniff, but not in the database";

    /// <summary>What is not in the database. Old clients do not tell the type: it is an item.</summary>
    public static List<VendorItemRow> Missing(IEnumerable<VendorItemRow> sniffed, IReadOnlyList<VendorItemRow> known, bool compareCost)
    {
        static uint TypeOf(uint type) => type == TypeCurrency ? TypeCurrency : 1u;
        var taken = known.Select(k => (k.Item, TypeOf(k.Type), compareCost ? k.ExtendedCost : 0)).ToHashSet();
        return sniffed.Where(s => taken.Add((s.Item, TypeOf(s.Type), compareCost ? s.ExtendedCost : 0))).Select(s => s with { Type = TypeOf(s.Type) }).ToList();
    }

    /// <summary>Old rewards were bought with tokens and badges, later clients sell many of them for gold: then an old item has no
    /// price in gold, and would be free. What the vendor sells already only got another price.</summary>
    /// <returns>how many were taken out of <paramref name="missing"/></returns>
    public static int RemoveRepriced(List<VendorItemRow> missing, IReadOnlyList<VendorItemRow> known)
    {
        var sold = known.Select(k => k.Item).ToHashSet();
        var takesTokens = known.Where(k => k.ExtendedCost != 0).Select(k => k.Item).Distinct().Count() * 2 > known.Count;
        return missing.RemoveAll(m => sold.Contains(m.Item) || takesTokens && m.ExtendedCost == 0);
    }

    /// <summary>The sniff tells only what was left of a limited item: most other vendors of the database know how many there are, and when one more comes.</summary>
    /// <param name="item">as it was seen</param>
    /// <param name="stocks">of the items in the database</param>
    public static VendorItemRow WithUsualStock(VendorItemRow item, IReadOnlyList<VendorStock> stocks)
    {
        if (!item.IsLimited)
            return item;
        var usual = stocks.Where(s => s.Item == item.Item && s.MaxCount >= item.MaxCount).OrderByDescending(s => s.Vendors).ThenBy(s => s.MaxCount).FirstOrDefault();
        return usual.Vendors == 0 ? item : item with { MaxCount = usual.MaxCount, Restock = usual.RestockSeconds };
    }

    /// <summary>The numbers of the client are of its own list: here they go on after the ones of the database, or stay 0 when it has none.</summary>
    /// <param name="added">the new items</param>
    /// <param name="known">of the database</param>
    public static List<VendorItemRow> WithSlots(IReadOnlyList<VendorItemRow> added, IReadOnlyList<VendorItemRow> known)
    {
        if (known.Count == 0)
            return [.. added];
        var last = known.Max(k => k.Slot);
        return [.. added.Select((item, i) => item with { Slot = last <= 0 ? 0 : last + 1 + i })];
    }

    /// <summary>The number is what was left at that moment, the time in which it comes back is never sent.</summary>
    private async Task<List<VendorItemRow>> FillStocks(List<VendorItemRow> missing, List<string> notes)
    {
        var stocks = await vendors!.GetStocks([.. missing.Where(i => i.IsLimited).Select(i => i.Item).Distinct()]);
        List<VendorItemRow> filled = [.. missing.Select(i => WithUsualStock(i, stocks))];
        var limited = missing.Count(i => i.IsLimited);
        var knownStocks = filled.Count(i => i.Restock != null);
        if (knownStocks > 0)
            notes.Add($"{knownStocks} items with a limited number: the most and the time until a new one comes (incrtime) are the ones of most other vendors, the sniff tells only what was left");
        if (knownStocks < limited)
            notes.Add($"{limited - knownStocks} items with a limited number: it is what was left then, the most can be more. A new one comes every {VendorItemRow.UsualRestock} s (incrtime) like at most vendors, the sniff does not tell it");
        return filled;
    }

    private Dictionary<long, SelectOption>? OptionsOf(VendorItemRow item) =>
        parameters.Factory(item.Type == TypeCurrency ? "CurrencyTypeParameter" : "ItemParameter").Items;

    private string? NameOf(VendorItemRow item) => OptionsOf(item) is { } options && options.TryGetValue(item.Item, out var option) && option.Name.Length > 0 ? option.Name : null;

    // a list of a newer client has items which this one can't show
    private bool Exists(VendorItemRow item) => OptionsOf(item) is not { Count: > 0 } options || options.ContainsKey(item.Item);

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (vendors == null)
            return;
        foreach (var lists in context.Sniffs.SelectMany(s => s.VendorLists).GroupBy(l => l.Entry))
        {
            token.ThrowIfCancellationRequested();
            var entry = lists.Key;
            if (context.OnlyEntry is { } only && entry != only || database.GetCachedCreatureTemplate(entry) is not { } template)
                continue;
            var sniffed = lists.SelectMany(l => l.Items).ToList();
            var known = await vendors.GetItems(entry);
            var missing = Missing(sniffed, known, vendors.HasExtendedCost);
            var unknown = missing.RemoveAll(i => !Exists(i));
            var isNewer = context.Sniffs.Any(s => new SniffAge(s.ClientMajorVersion, context.CoreMajorVersion).IsNewer && s.VendorLists.Exists(l => l.Entry == entry));
            var repriced = isNewer && vendors.HasExtendedCost ? RemoveRepriced(missing, known) : 0;
            if (missing.Count == 0 && !context.IncludeExisting)
                continue;

            var notes = new List<string>();
            if (repriced > 0)
                notes.Add($"Left out: {repriced} items with another price than in the database: the newer client changed the prices");
            if (known.Count == 0)
                notes.Add("The vendor sells nothing in the database");
            var notSeen = Missing(known, sniffed, vendors.HasExtendedCost).Count;
            if (notSeen > 0)
                notes.Add($"Not in the sniff: {notSeen} items of the database, the client gets only those the player may see (class, reputation, quests)");
            // later clients have no ammunition: its vendors sell food in the place of it
            var soldAmmo = isNewer && (template.NpcFlags & GameDefines.NpcFlags.VendorAmmo) != 0
                && context.Creatures.Where(c => c.Entry == entry).All(c => c.First.Look is not { } look || (look.NpcFlags & (uint)GameDefines.NpcFlags.VendorAmmo) == 0);
            if (soldAmmo)
                notes.Add("It sells ammunition in the database, which the newer client does not have any more: probably these items only took its place");
            // the whole list was made again
            var isOtherList = isNewer && known.Count > 0 && notSeen * 2 > known.Count;
            // there is nothing to decide
            if ((soldAmmo || isOtherList) && !context.IncludeExisting)
                continue;
            if (isOtherList)
                notes.Add($"Most of what it sells in the database is not in the sniff ({notSeen} of {known.Count}): probably the newer client gave it another list");
            // e.g. another parchment in the place of the old one
            var tookPlaces = isNewer && notSeen > 0 && notSeen >= missing.Count;
            if (tookPlaces && missing.Count > 0)
                notes.Add($"{(unknown > 0 ? "The list has items which only the newer client knows, and" : "The sniff is of a newer client, and")} {notSeen} {(notSeen == 1 ? "item" : "items")} of the database {(notSeen == 1 ? "is" : "are")} gone: what it adds can have taken their place later");
            else if (isNewer && unknown > 0 && missing.Count > 0)
                notes.Add("The list has items which only the newer client knows: the others can have been added later as well");
            if (unknown > 0)
                notes.Add($"Left out: {unknown} items which the editor does not have");
            var limited = missing.Count(i => i.IsLimited);
            if (limited > 0)
                missing = await FillStocks(missing, notes);
            if ((template.NpcFlags & GameDefines.NpcFlags.Vendor) == 0)
                notes.Add("The creature has no vendor npc flag in the database");
            result.Add(new SniffCandidate
            {
                Id = $"vendor:{entry}", Kind = Kind, Entry = entry, Notes = notes,
                Packets = lists.Select(l => l.Packet).Take(SniffCandidate.MaxPackets).ToList(),
                Confidence = soldAmmo || isOtherList || tookPlaces && missing.Count > 0 ? ExtractionConfidence.Low : limited > 0 || isNewer ? ExtractionConfidence.Medium : ExtractionConfidence.High,
                Title = missing.Count == 0 ? $"{template.Name} ({entry}) sells the same as in the database"
                    : $"{template.Name} ({entry}) sells {missing.Count} more {(missing.Count == 1 ? "item" : "items")}",
                Details = new
                {
                    inDatabase = known.Count, inSniff = sniffed.Select(i => (i.Item, i.Type, i.ExtendedCost)).Distinct().Count(),
                    missing = missing.Select(i => new { item = i.Item, name = NameOf(i), i.Type, i.ExtendedCost, i.MaxCount, i.PlayerCondition }).ToList()
                },
                CreateQuery = missing.Count == 0 ? null : _ => Task.FromResult<IQuery?>(vendors.Insert(entry, [.. WithSlots(missing, known).Select(i => i with { Comment = NameOf(i) })]))
            });
        }
    }
}
