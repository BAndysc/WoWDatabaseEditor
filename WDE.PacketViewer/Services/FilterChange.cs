using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Services;

/// <summary>What to do with an object in the filter of a sniff</summary>
[JsonConverter(typeof(FilterChangeJsonConverter))]
public enum FilterChange
{
    /// <summary>Only packets about the object</summary>
    OnlyThis,
    /// <summary>Only packets about objects with the same entry</summary>
    OnlyEntry,
    /// <summary>Packets about the object too, besides what the filter lets through</summary>
    AddThis,
    /// <summary>Packets about all the objects with the same entry too</summary>
    AddEntry,
    HideThis,
    HideEntry
}

internal sealed class FilterChangeJsonConverter() : JsonStringEnumConverter<FilterChange>(JsonNamingPolicy.SnakeCaseLower);

public static class FilterChanges
{
    /// <summary>Does the filter name objects or entries, so that everybody else is left out?</summary>
    public static bool ShowsOnlySome(this IReadOnlyFilterData filter) => filter.IncludedGuids is { Count: > 0 } || filter.IncludedEntries is { Count: > 0 };

    /// <summary>A new filter, the old one stays as it was.</summary>
    /// <param name="filter">which is there</param>
    /// <param name="change">what to do</param>
    /// <param name="objects">with whom</param>
    /// <param name="known">all objects of the sniff, looked at only when entries have to be told as objects</param>
    public static IFilterData With(this IReadOnlyFilterData filter, FilterChange change, IReadOnlyCollection<UniversalGuid> objects, IEnumerable<UniversalGuid> known)
    {
        var entries = objects.Select(o => o.Entry).Where(entry => entry != 0).ToHashSet();
        // nobody was chosen yet: the first who is added is the only one
        if (change is FilterChange.AddThis or FilterChange.AddEntry && !filter.ShowsOnlySome())
        {
            var first = new FilterData(filter);
            Include(first, change == FilterChange.AddThis, objects, entries);
            return first;
        }

        switch (change)
        {
            case FilterChange.OnlyThis:
            case FilterChange.OnlyEntry:
                var only = new FilterData();
                Include(only, change == FilterChange.OnlyThis, objects, entries);
                return only;
            case FilterChange.AddThis:
            case FilterChange.AddEntry:
                if (change == FilterChange.AddEntry && filter.IncludedGuids is not { Count: > 0 })
                {
                    var wider = new FilterData(filter);
                    Include(wider, false, objects, entries);
                    return wider;
                }
                // a filter with both lets through only who is in both, so entries become the objects which have them
                return AsObjects(filter, change == FilterChange.AddEntry ? entries : [], objects, known);
            case FilterChange.HideThis:
                var hidden = new FilterData(filter);
                foreach (var guid in objects)
                    hidden.ExcludeGuid(guid);
                return hidden;
            default:
                var hiddenEntries = new FilterData(filter);
                foreach (var entry in entries)
                    hiddenEntries.ExcludeEntry(entry);
                foreach (var guid in filter.IncludedGuids ?? Enumerable.Empty<UniversalGuid>())
                    if (entries.Contains(guid.Entry))
                        hiddenEntries.ExcludeGuid(guid);
                return hiddenEntries;
        }
    }

    private static void Include(FilterData filter, bool asObjects, IEnumerable<UniversalGuid> objects, IEnumerable<uint> entries)
    {
        if (asObjects)
        {
            foreach (var guid in objects)
                filter.IncludeGuid(guid);
        }
        else
        {
            foreach (var entry in entries)
                filter.IncludeEntry(entry);
        }
    }

    private static FilterData AsObjects(IReadOnlyFilterData filter, IReadOnlySet<uint> newEntries, IReadOnlyCollection<UniversalGuid> added, IEnumerable<UniversalGuid> known)
    {
        var oldEntries = filter.IncludedEntries is { Count: > 0 } some ? some : null;
        var oldGuids = filter.IncludedGuids is { Count: > 0 } named ? named : null;
        var guids = added.Where(guid => !guid.IsEmpty()).ToHashSet();
        if (oldGuids != null)
            guids.UnionWith(oldEntries == null ? oldGuids : oldGuids.Where(guid => oldEntries.Contains(guid.Entry)));
        if (newEntries.Count > 0 || oldGuids == null)
            guids.UnionWith(known.Where(guid => newEntries.Contains(guid.Entry) || oldGuids == null && oldEntries!.Contains(guid.Entry)));

        var result = new FilterData(filter.MinPacketNumber, filter.MaxPacketNumber, filter.ExcludedEntries?.ToList(), null, filter.ExcludedGuids?.ToList(), null,
            filter.ExcludedOpcodes?.ToList(), filter.IncludedOpcodes?.ToList(), filter.ForceIncludePacketNumbers?.ToList());
        foreach (var guid in guids)
            result.IncludeGuid(guid);
        // who was hidden with its entry is wanted now
        foreach (var entry in added.Select(guid => guid.Entry))
            result.ShowEntry(entry);
        return result;
    }
}
