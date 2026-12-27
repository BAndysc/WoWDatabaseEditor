using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;
using WowPacketParser.Proto.Processing;

namespace WDE.PacketViewer.Processing.Processors
{
    /// <summary>From how far the player of a sniff saw others, and which creatures and gameobjects it saw from further
    /// away than the rest. The server tells of somebody when they come into the range of the player: how far from
    /// the player they are then is how far the player sees them.</summary>
    public unsafe class VisibilityDumper : PacketProcessor<bool>, IPacketTextDumper
    {
        // only a place which the client told just now says how far the player is from somebody
        private const long FreshPlaceMs = 700;

        private readonly ICachedDatabaseProvider databaseProvider;
        private readonly SniffVisibility visibility = new();
        private readonly Dictionary<(bool GameObject, uint Entry), List<float>> sightings = new();
        private readonly Dictionary<(bool GameObject, uint Entry), string> names = new();
        private Vector3 playerAt;
        private DateTime playerAtTime;

        public VisibilityDumper(ICachedDatabaseProvider databaseProvider)
        {
            this.databaseProvider = databaseProvider;
        }

        protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientMove packet)
        {
            playerAt = new Vector3(packet.Position.X, packet.Position.Y, packet.Position.Z);
            playerAtTime = basePacket.Time.ToDateTime();
            return true;
        }

        protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryCreatureResponse packet)
        {
            names[(false, packet.Entry)] = packet.Name.ToString() ?? "";
            return true;
        }

        protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryCreatureResponses packet)
        {
            foreach (ref readonly var response in packet.Responses.AsSpan())
                names[(false, response.Entry)] = response.Name.ToString() ?? "";
            return true;
        }

        protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryGameObjectResponse packet)
        {
            names[(true, packet.Entry)] = packet.Name.ToString() ?? "";
            return true;
        }

        protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketUpdateObject packet)
        {
            if ((basePacket.Time.ToDateTime() - playerAtTime).TotalMilliseconds > FreshPlaceMs)
                return true;
            foreach (ref readonly var create in packet.Created.AsSpan())
            {
                if (create.CreateType != CreateObjectType.InRange)
                    continue;
                bool gameObject = create.Guid.Type is UniversalHighGuid.GameObject;
                if (!gameObject && create.Guid.Type is not (UniversalHighGuid.Creature or UniversalHighGuid.Vehicle or UniversalHighGuid.Player))
                    continue;
                Vector3 place;
                if (create.Movement != null && create.Movement->Transport == null)
                    place = create.Movement->Position.ToVector3();
                else if (create.Movement == null && create.Stationary != null && create.Transport == null)
                    place = create.Stationary->Position.ToVector3();
                else
                    continue; // on a ship: its place is told from that
                if (place == default)
                    continue;
                // along the ground: who flies high sees no further for it
                float distance = Vector2.Distance(new Vector2(place.X, place.Y), new Vector2(playerAt.X, playerAt.Y));
                visibility.Add(distance);
                if (create.Guid.Type is UniversalHighGuid.Player || create.Guid.Entry == 0)
                    continue;
                if (!sightings.TryGetValue((gameObject, create.Guid.Entry), out var list))
                    sightings[(gameObject, create.Guid.Entry)] = list = new List<float>();
                list.Add(distance);
            }
            return true;
        }

        private string NameOf((bool GameObject, uint Entry) what)
        {
            if (names.TryGetValue(what, out var name) && name.Length > 0)
                return name;
            return (what.GameObject
                ? databaseProvider.GetCachedGameObjectTemplate(what.Entry)?.Name
                : databaseProvider.GetCachedCreatureTemplate(what.Entry)?.Name) ?? "?";
        }

        public Task<string> Generate()
        {
            var text = new StringBuilder();
            float range = visibility.Range;
            if (range <= 0)
            {
                text.AppendLine("The sniff doesn't tell from how far the player saw others: too few came into its range while it moved.");
                return Task.FromResult(text.ToString());
            }

            text.AppendLine($"The player saw others from about {range:0} yards.");
            if (visibility.FarRange > 0)
                text.AppendLine($"Some were seen from further away: from about {visibility.FarRange:0} yards.");
            text.AppendLine();
            text.AppendLine("How it is told: the server tells of somebody when they come into the range of the player. How far from the");
            text.AppendLine("player they are at that moment (along the ground, and only right after the client said where the player is),");
            text.AppendLine("counted over the whole sniff, piles up just under one distance and ends there.");
            text.AppendLine();

            var far = sightings
                .Select(pair => (What: pair.Key, Far: pair.Value.Where(visibility.IsFar).Order().ToList(), All: pair.Value.Count))
                .Where(entry => entry.Far.Count > 0)
                // the one in the middle of the far sightings: a single odd one says little
                .Select(entry => (entry.What, Far: entry.Far.Count, entry.All, Usual: entry.Far[entry.Far.Count / 2], Farthest: entry.Far[^1]))
                .OrderBy(entry => entry.What.GameObject).ThenByDescending(entry => entry.Usual)
                .ToList();
            if (far.Count == 0)
            {
                text.AppendLine("No creature or gameobject was seen from further away than that.");
                return Task.FromResult(text.ToString());
            }

            text.AppendLine("Seen from further away than the rest (they may need a longer visibility distance in the database).");
            text.AppendLine("One sighting can be a chance (the player was moved by the server, the object was only then shown);");
            text.AppendLine("several from the same distance are not.");
            text.AppendLine();
            text.AppendLine("kind         entry    from (yd)  farthest   sightings from far / all  name");
            foreach (var entry in far)
            {
                text.AppendLine($"{(entry.What.GameObject ? "gameobject" : "creature"),-12} {entry.What.Entry,-8} {entry.Usual,-10:0} {entry.Farthest,-10:0} " +
                                $"{entry.Far + " / " + entry.All,-25} {NameOf(entry.What)}");
            }
            return Task.FromResult(text.ToString());
        }
    }
}
