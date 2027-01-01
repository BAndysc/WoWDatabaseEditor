using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>What the cores with SmartScript do in their own way.</summary>
[UniqueProvider]
public interface ISmartScriptDialect
{
    /// <summary>The parameters of the event for a hurt friend.</summary>
    ScriptParameters FriendlyHealth(CombatSpell spell);
    /// <summary>The same parameters, read back.</summary>
    FriendlyHealthEvent ReadFriendlyHealth(ScriptParameters e);
    /// <summary>The parameters of the event for a victim in the range.</summary>
    ScriptParameters Range(CombatSpell spell);
    /// <summary>The same parameters, read back.</summary>
    RangeEvent ReadRange(ScriptParameters e);
    SmartAction JumpTo(float[] to, JumpSpeed speed);
    /// <summary>The speed of such an action, null = it doesn't tell it.</summary>
    JumpSpeed? SpeedOfJump(ScriptParameters action);
    SmartAction Go(RelativeMove move);
    /// <summary>It walks or runs with this speed from now on, in yards per second.</summary>
    SmartAction SetSpeed(bool runs, float speed);
    /// <summary>What such an action says, in yards per second.</summary>
    float SpeedOf(ScriptParameters setSpeed);
    /// <summary>The parameter for a creature which stops so many yards away from the middle of something.</summary>
    int ContactDistance(float yards);
    /// <summary>The way of such an action, null = it is another one, or it goes to the side.</summary>
    RelativeMove? ReadRelativeMove(SmartAction action);
    /// <summary>The client has animation kits, and the core sends them.</summary>
    bool HasAnimKits { get; }
    /// <summary>Scripts keep creatures active when they walk in a scene.</summary>
    bool KeepsWalkersActive { get; }
    /// <summary>The actions which give or take the flags, without those which scripts of the core can't change.</summary>
    IReadOnlyList<SmartAction> ChangeUnitFlags(GameDefines.UnitFlags flags, bool adds);
    /// <summary>The events have a list of difficulties, and not flags.</summary>
    bool ListsDifficulties { get; }
    /// <summary>The path which a script starts.</summary>
    Task<IReadOnlyList<SmartPathPoint>> PathOf(IDatabaseProvider database, uint path);
    /// <summary>The same path, when a draft adds it.</summary>
    IReadOnlyList<SmartPathPoint> PathOf(ScriptDrafts drafts, uint path);
    /// <summary>A path of the creatures which walk without a script, some cores have them in another table.</summary>
    Task<IReadOnlyList<SmartPathPoint>> MovementPathOf(IDatabaseProvider database, uint path);
    /// <summary>The same path, when a draft adds it.</summary>
    IReadOnlyList<SmartPathPoint> MovementPathOf(ScriptDrafts drafts, uint path);
    /// <summary>New rows for the path. Its first point is 1: the events of most cores take 0 for any point.</summary>
    IReadOnlyList<SniffScriptDraft> DraftPath(uint path, SceneRoute route, bool runs);
    /// <summary>What the events of paths and movements take for any point.</summary>
    long AnyPoint { get; }
    /// <summary>The tables of the paths have a speed.</summary>
    bool HasPathSpeeds { get; }
    /// <summary>A path can be one curve through its points, for a creature which flies.</summary>
    bool HasCurvedPaths { get; }
    SmartAction StartPath(uint path, bool runs);
    /// <summary>The points of the paths which creatures walk without a script.</summary>
    PathPointColumns PointColumns { get; }
    /// <summary>The event of a creature which comes to a point of its own path, not of one which a script starts.</summary>
    SmartEventType PathPointReached { get; }
    /// <summary>The event at the end of a path which a script started.</summary>
    SmartEvent PathEnded(uint path, int lastPoint);
    /// <summary>The event of the summoner has not all cores.</summary>
    bool TellsDeathsOfSummons { get; }
    /// <summary>A quest waits for a script because of <see cref="WDE.Common.Database.QuestFlags"/> of its template. false = because of its special flags.</summary>
    bool HasEventInQuestFlags { get; }
    /// <summary>The quest of the player is done, only because the script says so.</summary>
    SmartAction CompleteQuest(uint quest, SmartTarget player);
    /// <summary>An event which a spell or an object sends can have a SmartScript.</summary>
    bool HasScriptsOfEvents { get; }
    /// <summary>What <see cref="SmartActionType.WaypointStart"/> says about it, null = it moves as before.</summary>
    bool? RunsOnPath(ScriptParameters action);
}

public static class SmartScriptDialectExtensions
{
    extension(ISmartScriptDialect dialect)
    {
        /// <summary>The event, only in these difficulties of dungeons. None = everywhere.</summary>
        public SmartEvent Only(SmartEvent e, DungeonModes modes) => modes == DungeonModes.None ? e
            : dialect.ListsDifficulties ? e with { Difficulties = [.. modes.ToDifficulties()] } : e with { Flags = (e.Flags ?? SmartEventFlags.None) | (SmartEventFlags)modes.ToEventFlags() };
    }
}

/// <param name="Id">of the point</param>
/// <param name="Position">where it is</param>
/// <param name="WaitMs">how long the creature stays there</param>
/// <param name="Runs">null = as the script says</param>
/// <param name="Velocity">on the way to it, in yards per second. null or 0 = the one of the creature</param>
public readonly record struct SmartPathPoint(long Id, ScenePosition Position, int WaitMs, bool? Runs = null, float? Velocity = null)
{
    public static async Task<IReadOnlyList<SmartPathPoint>> OfSmartAi(IDatabaseProvider database, uint path) =>
        [.. (await database.GetSmartScriptWaypoints(path) ?? []).Select(p => new SmartPathPoint(p.PointId, new ScenePosition(p.X, p.Y, p.Z), (int)p.Delay, Velocity: p.Velocity))];
}

/// <summary>The paths in the table waypoints.</summary>
public static class SmartWaypoints
{
    /// <summary>The action sets the state of the creature, and 0 means that it does not defend itself any more.</summary>
    private const int Aggressive = 2;

    public static IReadOnlyList<SmartPathPoint> PathOf(ScriptDrafts drafts, uint path) =>
        [.. drafts.RowsOf<SmartWaypointRow>(SmartWaypointRow.Table).Where(r => r.Path == path).OrderBy(r => r.Point).Select(r => new SmartPathPoint(r.Point, new ScenePosition(r.X, r.Y, r.Z), 0, Velocity: r.Velocity))];

    /// <param name="path">the id</param>
    /// <param name="route">of the sniff</param>
    public static IReadOnlyList<SniffScriptDraft> DraftPath(uint path, SceneRoute route) =>
    [
        SniffScriptDraft.Insert(SmartWaypointRow.Table, route.Points.Select((p, i) => new SmartWaypointRow
        {
            Path = path, Point = i + 1, X = p.X, Y = p.Y, Z = p.Z, Velocity = route.PathSpeed,
            SmoothTransition = route.IsSmooth ? 1 : null
        }).ToList())
    ];

    public static SmartAction Start(uint path, long movement) => new(SmartActionType.WaypointStart, [movement, path, 0, 0, 0, Aggressive]);
}

public readonly record struct FriendlyHealthEvent(int HealthPct, int RepeatMin, int RepeatMax);
/// <summary>In yards and milliseconds.</summary>
public readonly record struct RangeEvent(int RangeMin, int RangeMax, int RepeatMin, int RepeatMax);

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath")]
public class WrathSmartScriptDialect : ISmartScriptDialect
{
    protected const int FriendDistance = 40;

    public virtual bool HasAnimKits => false;

    public virtual long AnyPoint => 0;
    public virtual bool HasPathSpeeds => false;
    public virtual bool HasCurvedPaths => false;
    public virtual bool TellsDeathsOfSummons => true;
    public virtual bool HasEventInQuestFlags => false;
    public virtual bool HasScriptsOfEvents => false;
    public virtual SmartEventType PathPointReached => SmartEventType.WaypointReached;

    // (the editor writes the one who gets it as the source)
    public virtual SmartAction CompleteQuest(uint quest, SmartTarget player) => new(SmartActionType.CallEventHappens, [quest]) { Source = player };

    public virtual bool ListsDifficulties => false;
    public virtual bool KeepsWalkersActive => false;

    /// <summary>An action for each flag.</summary>
    public virtual IReadOnlyList<SmartAction> ChangeUnitFlags(GameDefines.UnitFlags flags, bool adds)
    {
        var actions = new List<SmartAction>();
        AddFor(GameDefines.UnitFlags.ImmuneToPc, SmartActionType.SetImmuneToPlayers);
        AddFor(GameDefines.UnitFlags.ImmuneToNpc, SmartActionType.SetImmuneToCreatures);
        AddFor(GameDefines.UnitFlags.Uninteractible, SmartActionType.SetUninteractible);
        return actions;

        void AddFor(GameDefines.UnitFlags flag, SmartActionType action)
        {
            if (flags.HasFlag(flag))
                actions.Add(new SmartAction(action, [adds ? 1 : 0]));
        }
    }

    /// <summary>One action for all of them.</summary>
    protected static IReadOnlyList<SmartAction> ChangeUnitFlagsAtOnce(GameDefines.UnitFlags flags, bool adds) => [new(adds ? SmartActionType.SetUnitFlags : SmartActionType.RemoveUnitFlags, [(long)flags])];

    public virtual ScriptParameters FriendlyHealth(CombatSpell spell) => [0, spell.HealthPct, spell.RepeatMin, spell.RepeatMax, FriendDistance];

    public virtual FriendlyHealthEvent ReadFriendlyHealth(ScriptParameters e) => new((int)e[1], (int)e[2], (int)e[3]);

    public virtual ScriptParameters Range(CombatSpell spell) => [spell.RangeMin, spell.RangeMax, spell.RepeatMin, spell.RepeatMax];

    public virtual RangeEvent ReadRange(ScriptParameters e) => new((int)e[0], (int)e[1], (int)e[2], (int)e[3]);

    /// <summary>The target jumps, to its own coordinates.</summary>
    public virtual SmartAction JumpTo(float[] to, JumpSpeed speed) => new(SmartActionType.Jump, [Yards(speed.Horizontal), Yards(speed.Vertical)])
    {
        Source = new SmartTarget(SmartTargetType.Self) { X = to[0], Y = to[1], Z = to[2] }
    };

    public virtual JumpSpeed? SpeedOfJump(ScriptParameters action) => action[0] > 0 && action[1] > 0 ? JumpSpeed.WithVertical(action[0], action[1]) : null;

    // (x of the offset is to the right, y is to the front)
    /// <summary>In yards: the core adds the reach of the creature, for most of them it is this one.</summary>
    private const float UsualReach = 1.5f;
    /// <summary>With 0 it goes into the thing.</summary>
    private const int LeastContactDistance = 1;

    public virtual int ContactDistance(float yards) => WholeYards(yards - UsualReach);

    protected static int WholeYards(float yards) => Math.Max((int)MathF.Round(yards), LeastContactDistance);

    public virtual SmartAction Go(RelativeMove move) => new(SmartActionType.MoveOffset)
    {
        // (the other cores have another action with this id, and the enum knows only one name)
        Name = nameof(SmartActionType.MoveOffset),
        Source = new SmartTarget(SmartTargetType.Self) { X = 0, Y = move.Direction == RelativeDirection.Ahead ? move.Yards : 0, Z = move.Direction == RelativeDirection.Up ? move.Yards : 0 }
    };

    /// <summary>What a core has to multiply with the number in the action to get yards per second.</summary>
    /// <param name="runs">or it walks</param>
    protected virtual float SpeedUnit(bool runs) => 1;

    /// <summary>The number has two parameters: the ones before the point, and one after it.</summary>
    public SmartAction SetSpeed(bool runs, float speed)
    {
        var tenths = Math.Max(1, (int)MathF.Round(speed / SpeedUnit(runs) * SpeedTenths));
        return new SmartAction(SmartActionType.SetMovementSpeed, [runs ? 1 : 0, tenths / SpeedTenths, tenths % SpeedTenths]);
    }

    private const int SpeedTenths = 10;

    public float SpeedOf(ScriptParameters setSpeed) => float.Parse($"{setSpeed[1]}.{setSpeed[2]}", CultureInfo.InvariantCulture) * SpeedUnit(setSpeed[0] != 0);

    public virtual RelativeMove? ReadRelativeMove(SmartAction action) => action is { Id: SmartActionType.MoveOffset, Source: { } offset }
        ? RelativeMove.Of((float)(offset.Y ?? 0), (float)(offset.X ?? 0), (float)(offset.Z ?? 0)) : null;

    public virtual async Task<IReadOnlyList<SmartPathPoint>> PathOf(IDatabaseProvider database, uint path) => AsScriptSays(await MovementPathOf(database, path));

    public virtual IReadOnlyList<SmartPathPoint> PathOf(ScriptDrafts drafts, uint path) => AsScriptSays(MovementPathOf(drafts, path));

    public async Task<IReadOnlyList<SmartPathPoint>> MovementPathOf(IDatabaseProvider database, uint path) =>
        [.. (await database.GetWaypointData(path) ?? []).Select(p => new SmartPathPoint(p.PointId, new ScenePosition(p.X, p.Y, p.Z), (int)p.Delay, Runs((WaypointMoveType)p.MoveType), p.Velocity))];

    public IReadOnlyList<SmartPathPoint> MovementPathOf(ScriptDrafts drafts, uint path) =>
        [.. drafts.RowsOf<WaypointDataRow>(WaypointDataRow.Table).Where(r => r.Path == path).OrderBy(r => r.Point)
            .Select(r => new SmartPathPoint(r.Point, new ScenePosition(r.X, r.Y, r.Z), 0, Runs(r.MoveType), r.Velocity))];

    private static bool Runs(WaypointMoveType type) => type == WaypointMoveType.Run;

    /// <summary>The action which starts the path tells if the creature runs, and not the points.</summary>
    private static IReadOnlyList<SmartPathPoint> AsScriptSays(IReadOnlyList<SmartPathPoint> path) => [.. path.Select(p => p with { Runs = null })];

    public virtual IReadOnlyList<SniffScriptDraft> DraftPath(uint path, SceneRoute route, bool runs) => DraftMovementPath(path, route, runs, HasPathSpeeds);

    /// <param name="path">the id</param>
    /// <param name="route">of the sniff</param>
    /// <param name="runs">or it walks</param>
    /// <param name="hasSpeed">the table has the speed and the curves</param>
    protected static IReadOnlyList<SniffScriptDraft> DraftMovementPath(uint path, SceneRoute route, bool runs, bool hasSpeed) =>
    [
        SniffScriptDraft.Insert(WaypointDataRow.Table, route.Points.Select((p, i) => new WaypointDataRow
        {
            Path = path, Point = i + 1, X = p.X, Y = p.Y, Z = p.Z, MoveType = MoveTypeOf(runs), Velocity = hasSpeed ? route.PathSpeed : null,
            SmoothTransition = hasSpeed && route.IsSmooth ? 1 : null
        }).ToList())
    ];

    public virtual SmartAction StartPath(uint path, bool runs) => new(SmartActionType.WaypointStart, [runs ? 1 : 0, path]);

    public virtual SmartEvent PathEnded(uint path, int lastPoint) => new() { Id = SmartEventType.WaypointEnded, Params = [lastPoint, path] };

    public virtual PathPointColumns PointColumns => WaypointDataRow.Columns;

    public virtual bool? RunsOnPath(ScriptParameters action) => action[0] != 0;

    protected static WaypointMoveType MoveTypeOf(bool runs) => runs ? WaypointMoveType.Run : WaypointMoveType.Walk;

    protected static long Yards(float value) => Math.Max(1, (long)MathF.Round(value));
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster")]
public class MasterSmartScriptDialect : WrathSmartScriptDialect
{
    public override long AnyPoint => uint.MaxValue;
    public override bool HasPathSpeeds => true;
    public override bool HasCurvedPaths => true;
    public override bool HasEventInQuestFlags => true;
    public override bool HasScriptsOfEvents => true;
    public override bool HasAnimKits => true;
    public override PathPointColumns PointColumns => WaypointPathNodeRow.Columns;
    public override bool ListsDifficulties => true;
    /// <summary>It skips rows with the action of the other cores.</summary>
    public override SmartAction CompleteQuest(uint quest, SmartTarget player) => new(SmartActionType.CompleteQuest, [quest]) { Target = player };
    public override SmartAction JumpTo(float[] to, JumpSpeed speed) => new(SmartActionType.Jump, [Yards(speed.Horizontal), Yards(speed.Height), Yards(speed.Height)])
    {
        Source = new SmartTarget(SmartTargetType.Self), Target = SmartTarget.At(to[0], to[1], to[2], 0)
    };

    public override JumpSpeed? SpeedOfJump(ScriptParameters action) => action[0] > 0 && action[1] > 0 && action[1] == action[2] ? JumpSpeed.WithHeight(action[0], action[1]) : null;

    /// <summary>The speed is one of the path here, and not of its points.</summary>
    public override async Task<IReadOnlyList<SmartPathPoint>> PathOf(IDatabaseProvider database, uint path)
    {
        var points = await base.PathOf(database, path);
        return points.Count > 0 && await database.GetWaypointPathHeader(path) is { Velocity: > 0 } header ? [.. points.Select(p => p with { Velocity = header.Velocity })] : points;
    }

    public override IReadOnlyList<SmartPathPoint> PathOf(ScriptDrafts drafts, uint path) =>
        [.. drafts.RowsOf<WaypointPathNodeRow>(WaypointPathNodeRow.Table).Where(r => r.PathId == path).OrderBy(r => r.NodeId)
            .Select(r => new SmartPathPoint(r.NodeId, new ScenePosition(r.X, r.Y, r.Z), 0, Velocity: drafts.RowsOf<WaypointPathRow>(WaypointPathRow.Table).FirstOrDefault(p => p.PathId == path)?.Velocity))];

    public override IReadOnlyList<SniffScriptDraft> DraftPath(uint path, SceneRoute route, bool runs) =>
    [
        SniffScriptDraft.Insert(WaypointPathRow.Table, (IReadOnlyList<WaypointPathRow>)[new() { PathId = path, MoveType = MoveTypeOf(runs),
            Velocity = route.PathSpeed, Flags = route.IsSmooth ? IWaypointPathHeader.ExactSplinePath : 0 }]),
        SniffScriptDraft.Insert(WaypointPathNodeRow.Table, route.Points.Select((p, i) => new WaypointPathNodeRow { PathId = path, NodeId = i + 1, X = p.X, Y = p.Y, Z = p.Z }).ToList())
    ];
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata")]
public class CataSmartScriptDialect : WrathSmartScriptDialect
{
    public override bool HasPathSpeeds => true;
    public override bool TellsDeathsOfSummons => false;
    public override bool HasEventInQuestFlags => true;
    public override bool HasAnimKits => true;
    public override IReadOnlyList<SmartAction> ChangeUnitFlags(GameDefines.UnitFlags flags, bool adds) => ChangeUnitFlagsAtOnce(flags, adds);
    public override ScriptParameters FriendlyHealth(CombatSpell spell) => [0, spell.HealthPct, FriendDistance, spell.RepeatMin, spell.RepeatMax];
    public override FriendlyHealthEvent ReadFriendlyHealth(ScriptParameters e) => new((int)e[1], (int)e[3], (int)e[4]);
    public override Task<IReadOnlyList<SmartPathPoint>> PathOf(IDatabaseProvider database, uint path) => SmartPathPoint.OfSmartAi(database, path);
    public override IReadOnlyList<SmartPathPoint> PathOf(ScriptDrafts drafts, uint path) => SmartWaypoints.PathOf(drafts, path);
    public override IReadOnlyList<SniffScriptDraft> DraftPath(uint path, SceneRoute route, bool runs) => SmartWaypoints.DraftPath(path, route);
    public override SmartAction StartPath(uint path, bool runs) => SmartWaypoints.Start(path, runs ? 1 : 0);
}

[AutoRegister]
[SingleInstance]
[RequiresCore("Azeroth")]
public class AzerothSmartScriptDialect : WrathSmartScriptDialect
{
    public override bool HasPathSpeeds => true;
    public override bool KeepsWalkersActive => true;
    public override IReadOnlyList<SmartAction> ChangeUnitFlags(GameDefines.UnitFlags flags, bool adds) => ChangeUnitFlagsAtOnce(flags, adds);
    public override SmartEventType PathPointReached => SmartEventType.MovementPathReached;
    public override SmartEvent PathEnded(uint path, int lastPoint) => new() { Id = SmartEventType.MovementPathEnded, Params = [0, path] };

    public override ScriptParameters FriendlyHealth(CombatSpell spell) => [0, 0, spell.RepeatMin, spell.RepeatMax, spell.HealthPct, FriendDistance];
    public override FriendlyHealthEvent ReadFriendlyHealth(ScriptParameters e) => new((int)e[4], (int)e[2], (int)e[3]);
    public override ScriptParameters Range(CombatSpell spell) => [spell.FirstMin, spell.FirstMax, spell.RepeatMin, spell.RepeatMax, spell.RangeMin, spell.RangeMax];
    public override RangeEvent ReadRange(ScriptParameters e) => new((int)e[4], (int)e[5], (int)e[2], (int)e[3]);
    public override Task<IReadOnlyList<SmartPathPoint>> PathOf(IDatabaseProvider database, uint path) => SmartPathPoint.OfSmartAi(database, path);
    public override IReadOnlyList<SmartPathPoint> PathOf(ScriptDrafts drafts, uint path) => SmartWaypoints.PathOf(drafts, path);
    // (the other table and its action are for escorts)
    public override IReadOnlyList<SniffScriptDraft> DraftPath(uint path, SceneRoute route, bool runs) => DraftMovementPath(path, route, runs, HasPathSpeeds);
    public override SmartAction StartPath(uint path, bool runs) => new(SmartActionType.MovementPathStart, [path]);
    public override int ContactDistance(float yards) => WholeYards(yards);
    /// <summary>1 = the speed of a player.</summary>
    protected override float SpeedUnit(bool runs) => runs ? PathTravel.RunSpeed : PathTravel.WalkSpeed;
    public override SmartAction Go(RelativeMove move) => new(move.Direction == RelativeDirection.Up ? SmartActionType.RiseUp : SmartActionType.MoveForward, [(long)MathF.Round(move.Yards)])
    {
        Name = move.Direction == RelativeDirection.Up ? nameof(SmartActionType.RiseUp) : nameof(SmartActionType.MoveForward)
    };
    public override RelativeMove? ReadRelativeMove(SmartAction action) => action.Id switch
    {
        SmartActionType.MoveForward => RelativeMove.Of(action.Params[0], 0, 0),
        SmartActionType.RiseUp => RelativeMove.Of(0, 0, action.Params[0]),
        _ => null
    };
    public override bool? RunsOnPath(ScriptParameters action) => (AzerothForcedMovement)action[0] switch
    {
        AzerothForcedMovement.Walk => false,
        AzerothForcedMovement.Run => true,
        _ => null
    };
}
