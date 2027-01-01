using WDE.Common.Database;
using WDE.Common.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

public class SniffObject
{
    public TimedValue<bool> Exists { get; } = new();
    public TimedValue<Vector3> Position { get; } = new(Vector3.Lerp);

    /// <summary>Is the object there at the time? Before it was seen for the first time it is not.</summary>
    public bool ExistsAt(long time) => Exists.FirstTimestamp is { } first && time >= first && Exists.GetValueAt(time);

    private const int TurnMs = 200;
    // packets which come closer together than this are of one move: who turned meanwhile turned all that time
    private const long MaxSteadyTurnMs = 600;

    public TimedValue<float> Orientation { get; } = new(LerpAngle, TurnMs);
    /// <summary>Of those who move on their own and say where they look (players, what they steer): where they go as
    /// they look, from the time on. Empty = always ahead.</summary>
    public TimedValue<MoveDirection> MoveDirection { get; } = new();

    /// <summary>Somebody who moves on their own said where they are and where they look.</summary>
    /// <param name="time">When they said it</param>
    /// <param name="position">Where they are</param>
    /// <param name="facing">null when the sniff doesn't tell it: they then look where they go</param>
    /// <param name="continues">false when the place before was told from something else, or long ago</param>
    public void AddMove(long time, Vector3 position, float? facing, bool continues)
    {
        continues &= Position.Count > 0;
        var before = Position.LastValue;
        if (facing is not { } looks)
        {
            if (continues && Vector3.Distance(before, position) > 0.01f)
                Orientation.Add(time, MathF.Atan2(position.Y - before.Y, position.X - before.X));
            AddPosition(time, position);
            return;
        }

        if (continues && Orientation.Count > 0)
        {
            float looked = Orientation.LastValue;
            if (MoveDirections.Find(before, position, looked, looks) is { } direction && direction != MoveDirection.LastValue)
            {
                long since = Position.LastTimestamp!.Value;
                if (MoveDirection.Count == 0)
                    MoveDirection.Add(since - 1, default); // ahead until then
                MoveDirection.Add(since, direction);
            }
            if (Orientation.LastTimestamp is { } last && time - last <= MaxSteadyTurnMs)
                for (long at = last + TurnMs; at < time; at += TurnMs)
                    Orientation.Add(at, LerpAngle(looked, looks, (at - last) / (float)(time - last)));
        }
        Orientation.Add(time, looks);
        AddPosition(time, position);
    }

    /// <summary>Somebody is set to another place at once: they don't go there</summary>
    public void Teleport(long time, Vector3 position, float? facing)
    {
        if (Position.LastTimestamp < time - 1)
        {
            AddPosition(time - 1, Position.LastValue);
            if (Orientation.LastTimestamp < time - 1)
                Orientation.Add(time - 1, Orientation.LastValue);
        }
        AddMove(time, position, facing, false);
    }

    /// <summary>Shortest-arc angle lerp: a naive linear blend swings the long way around whenever
    /// the yaw crosses the 0/2π seam (units visibly spinning backwards mid-path).</summary>
    private static float LerpAngle(float a, float b, float t)
    {
        float diff = (b - a) % MathF.Tau;
        if (diff > MathF.PI)
            diff -= MathF.Tau;
        else if (diff < -MathF.PI)
            diff += MathF.Tau;
        return a + diff * t;
    }
    public TimedValue<int> Model { get; } = new();
    // players and their mirror images: race, sex, customization and visible items
    public TimedValue<PlayerAppearance?> Appearance { get; } = new();
    // gameobjects only: the full rotation of the create block (null = only Orientation is known) and the GO state
    // byte (0 active/open, 1 ready/closed, 2 alternative). Units too: how big it is (0 = not sent)
    public TimedValue<Quaternion?> Rotation { get; } = new();
    public TimedValue<int> GameObjectState { get; } = new();
    public TimedValue<GameObjectAnimation> GameObjectAnimations { get; } = new();
    public TimedValue<float> Scale { get; } = new();
    // the last sent parts of Scale: of the object, and of its model (sent since 8.x)
    internal float ObjectScale = 1;
    internal float DisplayScale = 1;

    // the maps of the game end long before this
    private const float FarthestPlace = 100_000;
    // nothing is this near to an axis without being on it: such a number is what is left of a packet which was read wrongly
    private const float SmallestCoordinate = 1e-10f;

    /// <summary>Can something be there? Movement which a parser read wrongly (a client it doesn't know well) gives
    /// numbers which are no places: a camera which followed them was thrown out of the world.</summary>
    public static bool IsPlace(Vector3 position) =>
        IsCoordinate(position.X) && IsCoordinate(position.Y) && IsCoordinate(position.Z);

    private static bool IsCoordinate(float value)
    {
        float size = MathF.Abs(value);
        return size <= FarthestPlace && (size == 0 || size >= SmallestCoordinate); // false for NaN too
    }

    private const float SameWay = 5;

    /// <summary>The server sent it on a way which is not over, and the place is on it: who tells the place then only confirms
    /// that. As a move of its own it would end the way there.</summary>
    public bool IsOnItsWayAt(long time, Vector3 place) => Position.LastTimestamp > time && Vector3.Distance(Position.GetValueAt(time), place) <= SameWay;

    /// <summary>Records where the object is, unless it is no place at all (then it stays where it was).</summary>
    public void AddPosition(long time, Vector3 position)
    {
        if (IsPlace(position))
            Position.Add(time, position);
    }

    /// <summary>Where a create block puts the object: units carry a movement block, gameobjects (and other
    /// non moving objects) a stationary position and optionally a rotation. Without any of them nothing is
    /// recorded and the object keeps its last known place.</summary>
    public void SetCreatePlacement(long time, Vector3? movementPosition, float movementOrientation,
        Vector3? stationaryPosition, float stationaryOrientation, Quaternion? rotation)
    {
        if (movementPosition.HasValue)
        {
            AddPosition(time, movementPosition.Value);
            Orientation.Add(time, movementOrientation);
        }
        else if (stationaryPosition.HasValue)
        {
            AddPosition(time, stationaryPosition.Value);
            Orientation.Add(time, stationaryOrientation);
        }

        // not a unit quaternion = "use the orientation" (same rule the cores apply)
        if (rotation.HasValue && MathF.Abs(rotation.Value.LengthSquared() - 1) < 0.01f)
            Rotation.Add(time, rotation);
        else if (movementPosition.HasValue || stationaryPosition.HasValue)
            Rotation.Add(time, null);
    }
    public TimedValue<bool> IsDead { get; } = new();
    /// <summary>It has health, but lies there like a corpse</summary>
    public TimedValue<bool> FeignsDeath { get; } = new();

    /// <summary>The client lets it sparkle: the player can loot the corpse, or the object is for one of their quests</summary>
    public TimedValue<bool> Sparkles { get; } = new();

    /// <summary>Only what it wears and holds is seen of it</summary>
    public TimedValue<bool> HidesBody { get; } = new();
    /// <summary>It looks like the player who created it</summary>
    internal TimedValue<bool> IsMirrorImage { get; } = new();
    internal UniversalGuid CreatedBy;

    /// <summary>Does it lie there as if it were dead, whether it is or not?</summary>
    public bool LooksDeadAt(long time) => IsDead.GetValueAt(time) || FeignsDeath.GetValueAt(time);

    /// <summary>0 of both = the sniff never said it</summary>
    public TimedValue<long> Health { get; } = new();
    public TimedValue<long> MaxHealth { get; } = new();
    public TimedValue<GameDefines.NpcFlags> NpcFlags { get; } = new();
    internal UnitPowers Powers;
    public TimedValue<UnitPowerKind> PowerKind { get; } = new();
    /// <summary>The power which the unit shows, for a vehicle mostly its energy</summary>
    public TimedValue<long> Power { get; } = new();
    public TimedValue<long> MaxPower { get; } = new();
    /// <summary>Whom the unit has as its target, e.g. whom it fights with</summary>
    public TimedValue<UniversalGuid> Target { get; } = new();
    public TimedValue<bool> IsInCombat { get; } = new();
    public TimedValue<bool> IsCastingSpell { get; } = new();
    // the spell which the unit keeps up after casting it, e.g. a drain: 0 = none
    public TimedValue<uint> ChannelSpell { get; } = new();
    public TimedValue<int> EmoteState { get; } = new();
    /// <summary>What the unit does or has on it as long as it stands (since Legion): an animation, an anim kit and a
    /// spell visual, 0 = none</summary>
    public TimedValue<uint> StateAnimation { get; } = new();
    public TimedValue<uint> StateAnimKit { get; } = new();
    public TimedValue<uint> StateVisual { get; } = new();
    /// <summary>What the player had above the head of the quest giver, empty when the server never said it</summary>
    public TimedValue<QuestGiverMark> QuestMark { get; } = new();
    public TimedValue<OneShotEmote> OneShotEmotes { get; } = new();
    /// <summary>Since the player opened a window of it, the first one is null</summary>
    public TimedValue<SniffWindowEmotes?> WindowEmotes { get; } = new();
    // animation kits (since Cataclysm): the one which the unit keeps playing (0 = none) and the ones played once
    public TimedValue<uint> AiAnimKit { get; } = new();
    public TimedValue<OneShotAnimKit> OneShotAnimKits { get; } = new();
    // swings the unit made and the ones made at it
    public TimedValue<MeleeHit> Swings { get; } = new();
    public TimedValue<MeleeHit> HitsTaken { get; } = new();
    public TimedValue<SpellHit> SpellHitsTaken { get; } = new();
    public TimedValue<int> StandState { get; } = new();
    public TimedValue<bool> IsRunning { get; } = new();
    // speed of the current spline in yards per second (0 = unknown) and whether it is a flying one
    public TimedValue<float> MoveSpeed { get; } = new();
    public TimedValue<bool> IsFlying { get; } = new();
    // players only, as their client says it: the server tells of the others with the anim tier
    public TimedValue<bool> IsSwimming { get; } = new();
    // UNIT_FIELD_BYTES_1 anim tier: 0 ground, 1 swim, 2 hover, 3 fly, 4 submerged
    public TimedValue<int> AnimTier { get; } = new();
    // UNIT_FIELD_BYTES_2 sheath state: 0 unarmed, 1 melee, 2 ranged
    public TimedValue<int> SheathState { get; } = new();
    // UNIT_VIRTUAL_ITEM_SLOT_ID (main hand, off hand, ranged)
    public TimedValue<(uint MainHand, uint OffHand, uint Ranged)> VirtualItems { get; } = new();
    public TimedValue<ChatMessage> Chats { get; } = new();
    public TimedValue<SmallList<uint>> Auras { get; } = new();
    public TimedValue<(uint Creature, uint DisplayId)> Mount { get; } = new();
    public TimedValue<(UniversalGuid Vehicle, int Seat, Vector4 offset)> Vehicle { get; } = new();
    public TimedValue<uint> VehicleId { get; } = new();
    /// <summary>In the order of their time</summary>
    public List<SniffJump> Jumps { get; } = new();
    /// <summary>What the object stands on (a ship, a zeppelin), empty = the ground. While it stands on something its
    /// position and orientation are told from that, not from the world.</summary>
    public TimedValue<UniversalGuid> Transport { get; } = new();
    /// <summary>How far from the player (along the ground) the object was each time it came into the range of the
    /// player, by when that was; empty when the sniff doesn't tell.</summary>
    public TimedValue<float> SeenFrom { get; } = new();
    /// <summary>The entry which the object was created with (the guids of some clients don't have it), 0 = not told</summary>
    public uint Entry;
    /// <summary>A script can turn a creature into another one: from then on it has the entry of that. Empty = it never was
    /// another one than <see cref="Entry"/></summary>
    public TimedValue<EntryChange> EntryChanges { get; } = new();
    /// <summary>A transport which goes along a path (a ship, a zeppelin): the server tells it at the origin of the
    /// map, where it is has to be worked out. Not a lift: that stays where it was made.</summary>
    public bool FollowsPath;
    /// <summary>Of a transport which follows a path: how long its round takes and how far on the path it was, in
    /// milliseconds. A round of 0 = not told.</summary>
    public TimedValue<(uint Period, uint PathTime)> PathTimes { get; } = new();

    /// <summary>Of a transport which stays at its place (a lift): where it was made, from which its round is told,
    /// and what the server said of how far in its round it is: the clock of the round in milliseconds, or (IsPart)
    /// the part of the round which is done, of 65535. How long a round takes the client knows.</summary>
    public Vector3? Home;
    public TimedValue<(uint Value, bool IsPart)> RoundClock { get; } = new();

    /// <summary>The object got on or off a transport: where it was before is not blended with where it is told now,
    /// the two places are told from different things.</summary>
    public void SetTransport(long time, UniversalGuid transport)
    {
        if (Transport.LastValue == transport)
            return;
        BreakPlacement(time);
        Transport.Add(time, transport);
    }

    /// <summary>What is recorded from now on is not blended with where the object was before: it stays there until
    /// now and is at its new place at once.</summary>
    public void BreakPlacement(long time)
    {
        if (Position.LastTimestamp is { } moved && moved < time - 1)
            Position.Add(time - 1, Position.LastValue);
        if (Orientation.LastTimestamp is { } turned && turned < time - 1)
            Orientation.Add(time - 1, Orientation.LastValue);
    }

    public SniffObject()
    {
        Chats.Add(0, default); // Add an empty chat message at the start to avoid issues with empty messages
        IsDead.Add(0, false);
        FeignsDeath.Add(0, false);
        HidesBody.Add(0, false);
        IsInCombat.Add(0, false);
        IsCastingSpell.Add(0, false);
        ChannelSpell.Add(0, 0);
        EmoteState.Add(0, 0);
        IsRunning.Add(0, false);
        StandState.Add(0, 0);
        OneShotEmotes.Add(0, default);
        WindowEmotes.Add(0, null);
        AiAnimKit.Add(0, 0);
        OneShotAnimKits.Add(0, default);
        Swings.Add(0, default);
        HitsTaken.Add(0, default);
        SpellHitsTaken.Add(0, default);
        Auras.Add(0, default);
        Mount.Add(0, default);
        Vehicle.Add(0, default);
        VehicleId.Add(0, 0);
        Transport.Add(0, default);
        GameObjectState.Add(0, 1);
        GameObjectAnimations.Add(0, default);
        MoveSpeed.Add(0, 0);
        IsFlying.Add(0, false);
        IsSwimming.Add(0, false);
        AnimTier.Add(0, 0);
        SheathState.Add(0, 0);
        VirtualItems.Add(0, default);
        Scale.Add(0, 0);
    }
}