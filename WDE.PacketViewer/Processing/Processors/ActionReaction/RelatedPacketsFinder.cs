using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using WDE.Module.Attributes;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Services;
using WDE.PacketViewer.Utils;
using WDE.PacketViewer.ViewModels;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Processing.Processors.ActionReaction
{
    public interface IRelatedPacketsFinder
    {
        /// <exception cref="RelatedPacketsFinder.NoRelatedActionsException">Nothing belongs to the packet, the message tells why.</exception>
        IFilterData Find(ulong gameBuild, IList<PacketViewModel> packets, IList<PacketViewModel> unfilteredPackets, int start, CancellationToken token);
    }

    [AutoRegister]
    [SingleInstance]
    public class RelatedPacketsFinder : IRelatedPacketsFinder
    {
        private readonly Func<SniffEventCollector> collectorCreator;
        // the events of a sniff are collected once, until its packets are split again or the document is closed
        private readonly ConditionalWeakTable<IList<PacketViewModel>, Index> indexes = new();

        private sealed record Index(int Count, DateTime Start, RelatedSceneFinder Finder, Dictionary<string, UniversalGuid> Guids);

        public RelatedPacketsFinder(Func<SniffEventCollector> collectorCreator)
        {
            this.collectorCreator = collectorCreator;
        }

        public class NoRelatedActionsException : Exception
        {
            public NoRelatedActionsException(string message) : base(message)
            {
            }
        }

        public IFilterData Find(ulong gameBuild, IList<PacketViewModel> packets, IList<PacketViewModel> unfilteredPackets, int start, CancellationToken token)
        {
            // all the packets: what a filter hides can belong to the scene too
            var index = GetIndex(gameBuild, unfilteredPackets, token);
            if (FindPacket(unfilteredPackets, start) is not { } selected)
                throw new NoRelatedActionsException("The selected packet is not in the sniff.");

            var time = (long)(selected.Time - index.Start).TotalMilliseconds;
            string? selectedActor = null;
            if (selected.MainActor is { } mainActor)
                selectedActor = mainActor.ToHexString();
            var scene = index.Finder.Find(start, time, selectedActor, out var failure);
            if (scene == null)
                throw new NoRelatedActionsException(failure switch
                {
                    RelatedSceneFailure.NothingToStartFrom => "This packet is not about a creature or a gameobject, and it is not something the player does which can start a scene (a quest, a gossip option, a spell, an item, an area trigger).\n\nSelect a packet of the scene itself, e.g. a text, a spell or a move of a creature.",
                    RelatedSceneFailure.NothingFollows => $"Nothing follows this action of the player within {RelatedSceneFinder.TriggerDelay / 1000} seconds: nothing is summoned and no creature near speaks, and who it was done with does nothing within {RelatedSceneFinder.MaxPause / 1000} seconds.",
                    _ => $"Nothing else happens around this packet: within {RelatedSceneFinder.MaxPause / 1000} seconds before and after it no creature or gameobject of the packet does anything more, and nobody acts on them or speaks next to them."
                });

            var filterData = new FilterData();
            filterData.SetMinMax(scene.FromPacket, scene.ToPacket);
            foreach (var actor in scene.Actors)
                if (index.Guids.TryGetValue(actor, out var guid))
                    filterData.IncludeGuid(guid);
            foreach (var packet in scene.Packets)
                filterData.IncludePacketNumber(packet);
            return filterData;
        }

        private Index GetIndex(ulong gameBuild, IList<PacketViewModel> all, CancellationToken token)
        {
            lock (indexes)
            {
                if (indexes.TryGetValue(all, out var known) && known.Count == all.Count)
                    return known;
            }

            var collector = collectorCreator();
            collector.Initialize(gameBuild);
            foreach (var packet in all)
            {
                collector.PreProcess(ref packet.Packet);
                if (token.IsCancellationRequested)
                    throw new TaskCanceledException();
            }
            collector.PostProcessFirstStep().GetAwaiter().GetResult();
            var start = all.Count > 0 ? all[0].Time : default;
            var playerPath = new List<(long, Vector3)>();
            foreach (var packet in all)
            {
                collector.Process(ref packet.Packet);
                if (packet.Packet.KindCase == PacketHolder.KindOneofCase.ClientMove)
                {
                    var at = packet.Packet.ClientMove.Position;
                    playerPath.Add(((long)(packet.Time - start).TotalMilliseconds, new Vector3(at.X, at.Y, at.Z)));
                }
                if (token.IsCancellationRequested)
                    throw new TaskCanceledException();
            }

            var guids = new Dictionary<string, UniversalGuid>(collector.Objects.Count);
            foreach (var (guid, info) in collector.Objects)
                guids[info.Guid] = guid;
            string? player = null;
            if (collector.PlayerGuid is { } playerGuid)
                player = playerGuid.ToHexString();
            var index = new Index(all.Count, start, new RelatedSceneFinder(collector.Events, collector.Objects.Values, player, playerPath), guids);
            lock (indexes)
                indexes.AddOrUpdate(all, index);
            return index;
        }

        // the packets are in the order of their numbers
        private static PacketViewModel? FindPacket(IList<PacketViewModel> all, int number)
        {
            int low = 0, high = all.Count - 1;
            while (low <= high)
            {
                int middle = (low + high) / 2;
                int id = all[middle].Id;
                if (id == number)
                    return all[middle];
                if (id < number)
                    low = middle + 1;
                else
                    high = middle - 1;
            }
            return null;
        }
    }
}
