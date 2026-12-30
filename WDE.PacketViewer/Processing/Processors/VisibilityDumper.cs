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
        // an instance is seen further in than the world outside: each map tells its own range
        private readonly Dictionary<int, SniffVisibility> ofMaps = new();
        private int map = -1;
        private ulong gameBuild;
        private readonly Dictionary<(bool GameObject, uint Entry), List<(int Map, float Distance)>> sightings = new();
        private readonly Dictionary<(bool GameObject, uint Entry), string> names = new();
        // where the gameobjects stand (they don't go anywhere), for how far they are when they go out of range
        private readonly Dictionary<UniversalGuid, Vector3> standing = new();
        private Vector3 playerAt;
        private DateTime playerAtTime;

        public VisibilityDumper(ICachedDatabaseProvider databaseProvider)
        {
            this.databaseProvider = databaseProvider;
        }

        public override void Initialize(ulong gameBuild)
        {
            base.Initialize(gameBuild);
            this.gameBuild = gameBuild;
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

        protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketInitWorldStates packet)
        {
            map = packet.MapId;
            return true;
        }

        private SniffVisibility OfMap(int id) => ofMaps.TryGetValue(id, out var ofMap) && ofMap.Range > 0 ? ofMap : visibility;

        protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketUpdateObject packet)
        {
            if (packet.TellsMap(gameBuild))
                map = (int)packet.MapId;
            if (!ofMaps.TryGetValue(map, out var ofThisMap))
                ofMaps[map] = ofThisMap = new SniffVisibility();
            bool fresh = (basePacket.Time.ToDateTime() - playerAtTime).TotalMilliseconds <= FreshPlaceMs;
            foreach (ref readonly var gone in packet.OutOfRange.AsSpan())
            {
                if (standing.Remove(gone.Guid, out var stood) && fresh)
                {
                    float left = Vector2.Distance(new Vector2(stood.X, stood.Y), new Vector2(playerAt.X, playerAt.Y));
                    visibility.AddLeaving(left);
                    ofThisMap.AddLeaving(left);
                }
            }
            foreach (ref readonly var create in packet.Created.AsSpan())
            {
                if (create.Guid.Type is UniversalHighGuid.GameObject && create.Movement == null && create.Stationary != null &&
                    create.Transport == null && create.Stationary->Position.ToVector3() != default)
                    standing[create.Guid] = create.Stationary->Position.ToVector3();
                if (!fresh || create.CreateType != CreateObjectType.InRange)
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
                ofThisMap.Add(distance);
                if (create.Guid.Type is UniversalHighGuid.Player || create.Guid.Entry == 0)
                    continue;
                if (!sightings.TryGetValue((gameObject, create.Guid.Entry), out var list))
                    sightings[(gameObject, create.Guid.Entry)] = list = new List<(int, float)>();
                list.Add((map, distance));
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

        // who is always seen only from much nearer than the range, and often enough for it to be no chance
        private const float NearShare = 0.6f;
        private const int FewestNearSightings = 5;

        /// <summary>What only came into sight near the player: in stealth or invisible until then, or with a short
        /// visibility distance.</summary>
        private void TellOfNear(StringBuilder text)
        {
            var near = sightings
                .Where(pair => pair.Value.Count >= FewestNearSightings)
                .Select(pair => (What: pair.Key, All: pair.Value.Count, Distances: pair.Value.Select(seen => seen.Distance).Order().ToList(),
                    Range: pair.Value.Min(seen => OfMap(seen.Map).Range)))
                // nearly all of the times: one of them can be a chance
                .Select(entry => (entry.What, entry.All, entry.Range, Usual: entry.Distances[(int)((entry.Distances.Count - 1) * 0.9f)]))
                .Where(entry => entry.Range > 0 && entry.Usual <= entry.Range * NearShare)
                .OrderBy(entry => entry.What.GameObject).ThenBy(entry => entry.Usual)
                .ToList();
            if (near.Count == 0)
                return;
            text.AppendLine("Seen only from near: in stealth or invisible until then (that is from how far the player finds them),");
            text.AppendLine("or with a short visibility distance in the database of the server.");
            text.AppendLine();
            text.AppendLine("kind         entry    within (yd)  sightings  name");
            foreach (var entry in near)
                text.AppendLine($"{(entry.What.GameObject ? "gameobject" : "creature"),-12} {entry.What.Entry,-8} {entry.Usual,-12:0} {entry.All,-10} {NameOf(entry.What)}");
            text.AppendLine();
        }

        private static void Tell(StringBuilder text, string who, SniffVisibility seen)
        {
            text.Append($"{who} saw others from about {seen.Range:0} yards");
            if (seen.FarRange > 0)
                text.Append($", some from further away: from about {seen.FarRange:0} yards");
            text.AppendLine(".");
            if (seen.LeavingRange > 0)
                text.AppendLine($"  Gameobjects went out of its range from about {seen.LeavingRange:0} yards on (the server notices that a bit late).");
        }

        // what comes into range is seen a bit inside of its range, never outside of it
        private static string KindOfRange(float seenFrom) => seenFrom switch
        {
            <= 205 => "large",
            <= 410 => "gigantic",
            _ => "infinite"
        };

        public Task<string> Generate()
        {
            var text = new StringBuilder();
            float range = visibility.Range;
            if (range <= 0)
            {
                text.AppendLine("The sniff doesn't tell from how far the player saw others: too few came into its range while it moved.");
                return Task.FromResult(text.ToString());
            }

            var maps = ofMaps.Where(pair => pair.Value.Range > 0).OrderBy(pair => pair.Key).ToList();
            if (maps.Count <= 1)
                Tell(text, "The player", visibility);
            else
            {
                foreach (var (id, ofMap) in maps)
                    Tell(text, id < 0 ? "On the first map the player" : $"On map {id} the player", ofMap);
            }
            text.AppendLine();
            text.AppendLine("How it is told: the server tells of somebody when they come into the range of the player. How far from the");
            text.AppendLine("player they are at that moment (along the ground, and only right after the client said where the player is),");
            text.AppendLine("counted over the whole sniff, piles up just under one distance and ends there.");
            text.AppendLine();

            var far = sightings
                .Select(pair => (What: pair.Key, Far: pair.Value.Where(seen => OfMap(seen.Map).IsFar(seen.Distance)).Select(seen => seen.Distance).Order().ToList(), All: pair.Value.Count))
                // now and then the server moves the player and tells of everything around its new place before the
                // client says where it is: what is seen from far away is so most of the times it comes into range
                .Where(entry => entry.Far.Count > 0 && entry.Far.Count * 2 >= entry.All)
                // the one in the middle of the far sightings: a single odd one says little
                .Select(entry => (entry.What, Far: entry.Far.Count, entry.All, Usual: entry.Far[entry.Far.Count / 2], Farthest: entry.Far[^1]))
                .OrderBy(entry => entry.What.GameObject).ThenByDescending(entry => entry.Usual)
                .ToList();
            TellOfNear(text);
            if (far.Count == 0)
            {
                text.AppendLine("No creature or gameobject was seen from further away than that.");
                return Task.FromResult(text.ToString());
            }

            text.AppendLine("Seen from further away than the rest (they may need a longer visibility distance in the database).");
            text.AppendLine("Only what was so at least half of the times it came into range. One sighting can still be a chance");
            text.AppendLine("(the player was moved by the server, the object was only then shown); several from the same distance are not.");
            text.AppendLine();
            text.AppendLine("The servers know a few ranges only: the kind is the one which fits how far away it was seen.");
            text.AppendLine();
            text.AppendLine("kind         entry    from (yd)  farthest   range     sightings from far / all  name");
            foreach (var entry in far)
            {
                text.AppendLine($"{(entry.What.GameObject ? "gameobject" : "creature"),-12} {entry.What.Entry,-8} {entry.Usual,-10:0} {entry.Farthest,-10:0} " +
                                $"{KindOfRange(entry.Usual),-9} {entry.Far + " / " + entry.All,-25} {NameOf(entry.What)}");
            }
            return Task.FromResult(text.ToString());
        }
    }
}
