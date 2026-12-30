using WDE.Common.Database;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.PacketViewer.Filtering;
using WDE.PacketViewer.Services;
using WDE.PacketViewer.Utils;
using WDE.PacketViewer.ViewModels;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Filtering;

public class FilterChangesTests
{
    private const uint Wolf = 1, Bear = 2;
    private static readonly UniversalGuid WolfA = Guid(Wolf, 10), WolfB = Guid(Wolf, 11), BearA = Guid(Bear, 20);
    private static readonly UniversalGuid[] Known = [WolfA, WolfB, BearA];

    private static UniversalGuid Guid(uint entry, ulong low)
    {
        var guid = new UniversalGuid { Entry = entry, Type = UniversalHighGuid.Creature, KindCase = UniversalGuid.KindOneofCase.Guid128 };
        guid.Guid128.Low = low;
        guid.Guid128.High = entry;
        return guid;
    }

    private static IFilterData Change(IReadOnlyFilterData filter, FilterChange change, UniversalGuid guid) => filter.With(change, [guid], Known);

    [Test]
    public void TheFirstWhoIsAddedIsTheOnlyOne() =>
        Assert.That(Change(new FilterData(), FilterChange.AddThis, WolfA).IncludedGuids, Is.EquivalentTo(new[] { WolfA }));

    [Test]
    public void TheOldFilterStaysAsItWas()
    {
        var filter = new FilterData();
        filter.IncludeGuid(WolfA);

        Change(filter, FilterChange.AddThis, BearA);
        Change(filter, FilterChange.HideThis, WolfA);

        Assert.That(filter.IncludedGuids, Is.EquivalentTo(new[] { WolfA }));
        Assert.That(filter.ExcludedGuids, Is.Null);
    }

    [Test]
    public void AnEntryBesidesObjectsBecomesItsObjects()
    {
        var filter = new FilterData();
        filter.IncludeGuid(BearA);

        var changed = Change(filter, FilterChange.AddEntry, WolfA);

        Assert.That(changed.IncludedGuids, Is.EquivalentTo(new[] { WolfA, WolfB, BearA }));
        Assert.That(changed.IncludedEntries, Is.Null.Or.Empty);
    }

    [Test]
    public void AnObjectBesidesEntriesKeepsTheObjectsOfThem()
    {
        var filter = new FilterData();
        filter.IncludeEntry(Wolf);

        var changed = Change(filter, FilterChange.AddThis, BearA);

        Assert.That(changed.IncludedGuids, Is.EquivalentTo(new[] { WolfA, WolfB, BearA }));
        Assert.That(changed.IncludedEntries, Is.Null.Or.Empty);
    }

    [Test]
    public void AnEntryWhoseObjectIsntKnownDoesntLetEverybodyThrough()
    {
        var filter = new FilterData();
        filter.IncludeGuid(BearA);

        var changed = Change(filter, FilterChange.AddEntry, new UniversalGuid { Entry = Wolf });

        Assert.That(changed.IncludedGuids, Is.EquivalentTo(new[] { WolfA, WolfB, BearA }));
    }

    [Test]
    public void WhoWasHiddenWithItsEntryIsShownWhenItIsAdded()
    {
        var filter = new FilterData();
        filter.IncludeGuid(BearA);
        filter.ExcludeEntry(Wolf);

        Assert.That(Change(filter, FilterChange.AddThis, WolfA).ExcludedEntries, Is.Empty);
    }

    [Test]
    public void AHiddenEntryTakesItsObjectsAway()
    {
        var filter = new FilterData();
        filter.IncludeGuid(WolfA);
        filter.IncludeGuid(BearA);

        Assert.That(Change(filter, FilterChange.HideEntry, WolfB).IncludedGuids, Is.EquivalentTo(new[] { BearA }));
    }

    private static async Task<List<int>> Filter(IReadOnlyFilterData filter)
    {
        var packets = new List<PacketViewModel>();
        var store = Substitute.For<IPacketViewModelStore>();
        unsafe
        {
            var names = new PacketObjectNames(Substitute.For<ICachedDatabaseProvider>());
            for (int i = 0; i < Known.Length; ++i)
            {
                var packet = new PacketViewModel(null, i, Known[i].Entry, Known[i], names, null, null);
                store.GetText(packet).Returns("Guid: " + Known[i].ToHexString());
                packets.Add(packet);
            }
        }
        var found = await new ParallelPacketFilteringService().Filter(packets, store, "", filter, CancellationToken.None, new Progress<float>());
        return found!.ConvertAllIds();
    }

    [TestCase("")]
    [TestCase("packet.entry == 1")]
    public void NothingIsFilteredAtOnce(string text)
    {
        var filtering = new ParallelPacketFilteringService().Filter([], Substitute.For<IPacketViewModelStore>(), text, new FilterData(), CancellationToken.None, new Progress<float>());

        Assert.That(filtering.IsCompletedSuccessfully);
    }

    [Test]
    public async Task HidingTheOnlyOneDoesntHideEverybody()
    {
        var filter = new FilterData();
        filter.IncludeGuid(WolfA);

        Assert.That(await Filter(filter), Is.EqualTo(new[] { 0 }));
        Assert.That(await Filter(Change(filter, FilterChange.HideThis, WolfA)), Is.EqualTo(new[] { 1, 2 }));
    }
}

file static class PacketIds
{
    public static List<int> ConvertAllIds(this IReadOnlyList<PacketViewModel> packets)
    {
        var ids = new List<int>();
        foreach (var packet in packets)
            ids.Add(packet.OriginalId);
        return ids;
    }
}
