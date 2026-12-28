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
            if (missing.Count == 0 && !context.IncludeExisting)
                continue;

            var notes = new List<string>();
            if (known.Count == 0)
                notes.Add("The vendor sells nothing in the database");
            var notSeen = Missing(known, sniffed, vendors.HasExtendedCost).Count;
            if (notSeen > 0)
                notes.Add($"{notSeen} items of the database are not in the sniff: the client gets only those the player may see (class, reputation, quests)");
            if (unknown > 0)
                notes.Add($"{unknown} items left out, the editor does not have them");
            // the number is what was left at that moment, the time in which it comes back is never sent
            var limited = missing.Count(i => i is { MaxCount: > 0, Type: not TypeCurrency });
            if (limited > 0)
                notes.Add($"{limited} items with a limited number: it is what was left then, the most can be more. Set incrtime, the sniff does not tell it");
            if ((template.NpcFlags & GameDefines.NpcFlags.Vendor) == 0)
                notes.Add("The creature has no vendor npc flag in the database");
            result.Add(new SniffCandidate
            {
                Id = $"vendor:{entry}", Kind = Kind, Entry = entry, Notes = notes,
                Packets = lists.Select(l => l.Packet).Take(SniffCandidate.MaxPackets).ToList(),
                Confidence = limited > 0 ? ExtractionConfidence.Medium : ExtractionConfidence.High,
                Title = missing.Count == 0 ? $"{template.Name} ({entry}) sells the same as in the database"
                    : $"{template.Name} ({entry}) sells {missing.Count} more {(missing.Count == 1 ? "item" : "items")}",
                Details = new
                {
                    inDatabase = known.Count, inSniff = sniffed.Select(i => (i.Item, i.Type, i.ExtendedCost)).Distinct().Count(),
                    missing = missing.Select(i => new { item = i.Item, name = NameOf(i), i.Type, i.ExtendedCost, i.MaxCount, i.PlayerCondition }).ToList()
                },
                CreateQuery = missing.Count == 0 ? null : _ => Task.FromResult<IQuery?>(vendors.Insert(entry, missing.Select(i => i with { Comment = NameOf(i) }).ToList()))
            });
        }
    }
}
