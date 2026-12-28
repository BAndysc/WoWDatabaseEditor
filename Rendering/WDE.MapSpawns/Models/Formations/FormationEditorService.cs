using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Prism.Events;
using TheMaths;
using WDE.Common.Database;
using WDE.Common.Tasks;
using WDE.MapSpawns.Models.Solution;
using WDE.MapSpawns.ViewModels;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.MapSpawns.Models.Formations;

/// <summary>What kind of formation edit a mutation is, for undo coalescing: continuous gestures
/// (per-frame geometry updates while a member is dragged, per-keystroke param typing) repeat the
/// same kind (+ member guid) and collapse into ONE undo step; <see cref="None"/> never coalesces
/// (structural link add/remove).</summary>
public enum FormationEditKind
{
    None,
    Geometry,
    Params,
}

public class FormationEditorService : IFormationEditorService
{
    private readonly ISpawnsContainer spawnsContainer;
    private readonly ISpawnSelectionService spawnSelectionService;
    private readonly IDatabaseProvider databaseProvider;
    private readonly IMySqlExecutor mySqlExecutor;
    private readonly IMainThread mainThread;
    private readonly IEventAggregator eventAggregator;
    private readonly IQueryGenerator<ICreatureFormation> formationGen;

    // guid -> creature spawn, rebuilt per map; endpoint positions are read live from these.
    private readonly Dictionary<uint, CreatureSpawnInstance> creatureByGuid = new();
    private int indexedRevision;

    // formations loaded off-thread land here first, merged into LoadedFormations on the engine thread.
    private readonly ConcurrentQueue<EditableFormation> pendingAdds = new();

    // leader guids whose group changed by a deletion (so save rewrites the whole group).
    private readonly HashSet<uint> dirtyLeaders = new();

    // reused each frame to gather the leader groups currently shown in the editor list.
    private readonly HashSet<uint> shownLeadersScratch = new();

    // last live positions (guid -> pos) + leader orientations, used by SyncConstraints to tell whether
    // the leader or a member was moved this frame. leaderStateScratch is reused (no per-frame alloc).
    private readonly Dictionary<uint, Vector3> prevPos = new();
    private readonly Dictionary<uint, float> prevLeaderOri = new();
    private readonly Dictionary<uint, (Vector3 pos, float ori, bool moved)> leaderStateScratch = new();
    private const float MoveEpsSq = 0.02f * 0.02f; // ignore < 2cm jitter
    private const float OriEps = 0.0017f;          // ignore < ~0.1deg jitter

    public ObservableCollection<EditableFormation> LoadedFormations { get; } = new();
    public EditableFormation? Selected { get; set; }
    public bool ToolEnabled { get; set; }
    public int LoadedMap { get; private set; } = -1;

    public bool DragActive { get; set; }
    public Vector3 DragFrom { get; set; }
    public Vector3 DragTo { get; set; }
    public bool DragSnapped { get; set; }

    public bool IsSupported => formationGen.TableName != null;

    public bool AnyDirty => dirtyLeaders.Count > 0 || LoadedFormations.Any(f => f.IsDirty);

    public FormationEditorService(ISpawnsContainer spawnsContainer,
        ISpawnSelectionService spawnSelectionService,
        IDatabaseProvider databaseProvider,
        IMySqlExecutor mySqlExecutor,
        IMainThread mainThread,
        IEventAggregator eventAggregator,
        IQueryGenerator<ICreatureFormation> formationGen)
    {
        this.spawnsContainer = spawnsContainer;
        this.spawnSelectionService = spawnSelectionService;
        this.databaseProvider = databaseProvider;
        this.mySqlExecutor = mySqlExecutor;
        this.mainThread = mainThread;
        this.eventAggregator = eventAggregator;
        this.formationGen = formationGen;
    }

    /// <summary>
    /// The subset of <see cref="LoadedFormations"/> shown in the editor list (the world still draws
    /// them all). Like the waypoints editor's "loaded paths", a group is listed when it belongs to the
    /// selected spawn OR it has unsaved changes - so a group stays "open" after the spawn is deselected
    /// as long as it's dirty. Fills <paramref name="output"/> (self-rows excluded).
    /// </summary>
    public void CollectListedFormations(List<EditableFormation> output)
    {
        output.Clear();
        shownLeadersScratch.Clear();

        // dirty groups stay listed regardless of selection (edited rows, or groups a deletion touched)
        foreach (var leader in dirtyLeaders)
            shownLeadersScratch.Add(leader);
        foreach (var f in LoadedFormations)
            if (f.IsDirty)
                shownLeadersScratch.Add(f.LeaderGuid);

        // the selected spawn's group: whether it's the leader or any member, show the whole group
        uint selectedGuid = SelectedSpawnGuid;
        if (selectedGuid != 0)
            foreach (var f in LoadedFormations)
                if (f.LeaderGuid == selectedGuid || f.MemberGuid == selectedGuid)
                    shownLeadersScratch.Add(f.LeaderGuid);

        foreach (var f in LoadedFormations)
            if (!f.IsLeaderSelfRow && shownLeadersScratch.Contains(f.LeaderGuid))
                output.Add(f);
    }

    private uint SelectedSpawnGuid =>
        spawnSelectionService.SelectedSpawn.Value is CreatureSpawnInstance creature ? creature.Guid : 0;

    // reused every traversal so FlatTreeList.GetChildren never allocates iterators (see GetChildren(List<C>))
    private readonly List<SpawnInstance> spawnsScratch = new();

    public async Task LoadForMap(int mapId)
    {
        LoadedMap = mapId;
        LoadedFormations.Clear();
        Selected = null;
        dirtyLeaders.Clear();
        prevPos.Clear();
        prevLeaderOri.Clear();
        // load doubles as Revert - discarded edits must not stay undoable
        history.Clear();

        RebuildIndex();

        var all = await databaseProvider.GetCreatureFormations();
        foreach (var row in all)
        {
            // keep only links whose leader AND member are creatures on this map (self-rows qualify too)
            if (!creatureByGuid.ContainsKey(row.LeaderGuid) || !creatureByGuid.ContainsKey(row.MemberGuid))
                continue;
            pendingAdds.Enqueue(new EditableFormation(row.LeaderGuid, row.MemberGuid, row.Dist,
                row.Angle, row.GroupAi, row.Point1, row.Point2));
        }
    }

    private void RebuildIndex()
    {
        indexedRevision = spawnsContainer.Revision;
        creatureByGuid.Clear();
        spawnsScratch.Clear();
        spawnsContainer.Spawns.GetChildren(spawnsScratch);
        foreach (var spawn in spawnsScratch)
        {
            if (spawn is CreatureSpawnInstance creature)
                creatureByGuid[creature.Guid] = creature;
        }
    }

    public void PumpPendingLoads()
    {
        // a spawn which was read again is another instance
        if (indexedRevision != spawnsContainer.Revision)
            RebuildIndex();
        while (pendingAdds.TryDequeue(out var f))
        {
            if (LoadedFormations.Any(x => x.MemberGuid == f.MemberGuid))
                continue;
            LoadedFormations.Add(f);
        }
    }

    /// <summary>Resolves a creature spawn by guid. The per-map dictionary is a snapshot taken at
    /// map load, so spawns placed AFTER it (session-created pending spawns) miss - fall back to a
    /// container scan and cache the hit, so they become formation-editable immediately.</summary>
    private CreatureSpawnInstance? TryGetCreature(uint guid)
    {
        if (creatureByGuid.TryGetValue(guid, out var creature))
            return creature;

        spawnsScratch.Clear();
        spawnsContainer.Spawns.GetChildren(spawnsScratch);
        foreach (var spawn in spawnsScratch)
        {
            if (spawn is CreatureSpawnInstance c && c.Guid == guid)
            {
                creatureByGuid[guid] = c;
                return c;
            }
        }
        return null;
    }

    public void CollectMemberCreatures(uint leaderGuid, List<CreatureSpawnInstance> output)
    {
        foreach (var f in LoadedFormations)
        {
            if (f.LeaderGuid != leaderGuid || f.IsLeaderSelfRow)
                continue;
            if (TryGetCreature(f.MemberGuid) is { } member)
                output.Add(member);
        }
    }

    public bool TryGetCreaturePosition(uint guid, out Vector3 pos)
    {
        if (TryGetCreature(guid) is { } creature)
        {
            pos = LivePos(creature);
            return true;
        }
        pos = default;
        return false;
    }

    // The live world position of the spawned object (its entity's LocalToWorld), so arrows track an
    // object being dragged. Falls back to the DB spawn position before the object is rendered.
    private static Vector3 LivePos(SpawnInstance spawn) => spawn.WorldObject?.Position ?? spawn.Position;

    // The live facing (entity yaw, WoW-convention radians) of the leader, falling back to the DB
    // orientation before it is rendered.
    private static float LiveOri(CreatureSpawnInstance creature) =>
        creature.Creature?.Orientation ?? creature.Orientation;

    public bool TryGetEndpoints(EditableFormation f, out Vector3 leaderPos, out Vector3 memberPos)
    {
        memberPos = default;
        return TryGetCreaturePosition(f.LeaderGuid, out leaderPos) &&
               TryGetCreaturePosition(f.MemberGuid, out memberPos);
    }

    public EditableFormation? Add(uint memberGuid, uint leaderGuid)
    {
        if (TryGetCreature(leaderGuid) is not { } leader ||
            TryGetCreature(memberGuid) is not { } member)
            return null;

        // a member belongs to exactly one leader (memberGUID is the PK) - drop any prior link
        var existing = LoadedFormations.FirstOrDefault(x => x.MemberGuid == memberGuid);

        float leaderFacing = LiveOri(leader);
        ComputeGeometry(LivePos(leader), leaderFacing, LivePos(member), out var dist, out var angleDeg);
        var formation = new EditableFormation(leaderGuid, memberGuid, dist, angleDeg, 0, 0, 0, dirty: true);

        history.Push(new AddLinkAction(this, formation, existing,
            existing != null && dirtyLeaders.Contains(existing.LeaderGuid),
            Selected, member.Creature?.Orientation, leaderFacing));

        if (existing != null)
        {
            dirtyLeaders.Add(existing.LeaderGuid);
            LoadedFormations.Remove(existing);
        }
        LoadedFormations.Add(formation);
        Selected = formation;

        // auto-rotate the member to its in-formation facing (during formation movement it travels
        // parallel to the leader, i.e. faces the leader's heading), and seed the constraint cache so
        // this placement isn't mistaken for a manual member move next frame.
        if (member.Creature != null)
            member.Creature.Orientation = leaderFacing;
        prevPos[memberGuid] = LivePos(member);
        return formation;
    }

    public void Remove(EditableFormation f)
    {
        history.Push(new RemoveLinkAction(this, f, LoadedFormations.IndexOf(f),
            dirtyLeaders.Contains(f.LeaderGuid), ReferenceEquals(Selected, f)));
        dirtyLeaders.Add(f.LeaderGuid);
        LoadedFormations.Remove(f);
        if (Selected == f)
            Selected = null;
    }

    public void EditParams(EditableFormation f, float dist, float angle, uint groupAi, int point1, int point2)
    {
        RecordLinkEdit(FormationEditKind.Params, f, dist, angle, groupAi, point1, point2);
        f.SetParams(dist, angle, groupAi, point1, point2);
    }

    /// <summary>
    /// Keeps the formation data and the spawn placements in sync as objects are dragged in the editor,
    /// each frame:
    ///  - move a MEMBER -> recompute its dist/angle from its new spot (the member is the free DOF).
    ///  - move/rotate a LEADER -> dist/angle stay; every member is repositioned to its formation slot
    ///    around the leader and re-oriented to the leader's facing (the whole formation drags along).
    /// A leader move takes precedence over a member move in the same frame.
    /// </summary>
    public void RebaselinePositions()
    {
        for (int i = 0; i < LoadedFormations.Count; ++i)
        {
            var f = LoadedFormations[i];
            if (creatureByGuid.TryGetValue(f.LeaderGuid, out var leader))
            {
                prevPos[f.LeaderGuid] = LivePos(leader);
                prevLeaderOri[f.LeaderGuid] = LiveOri(leader);
            }
            if (!f.IsLeaderSelfRow && creatureByGuid.TryGetValue(f.MemberGuid, out var member))
                prevPos[f.MemberGuid] = LivePos(member);
        }
    }

    public void SyncConstraints()
    {
        if (LoadedFormations.Count == 0)
            return;

        // pass 1: per-leader live state + whether it moved/rotated since last frame
        leaderStateScratch.Clear();
        for (int i = 0; i < LoadedFormations.Count; ++i)
        {
            uint leaderGuid = LoadedFormations[i].LeaderGuid;
            if (leaderStateScratch.ContainsKey(leaderGuid) ||
                !creatureByGuid.TryGetValue(leaderGuid, out var leader))
                continue;

            var pos = LivePos(leader);
            float ori = LiveOri(leader);
            bool moved = prevPos.TryGetValue(leaderGuid, out var prev) &&
                         (DistSq(pos, prev) > MoveEpsSq ||
                          (prevLeaderOri.TryGetValue(leaderGuid, out var prevOri) && AngleDiff(ori, prevOri) > OriEps));
            leaderStateScratch[leaderGuid] = (pos, ori, moved);
        }

        // pass 2: apply per member
        for (int i = 0; i < LoadedFormations.Count; ++i)
        {
            var f = LoadedFormations[i];
            if (f.IsLeaderSelfRow ||
                !leaderStateScratch.TryGetValue(f.LeaderGuid, out var ls) ||
                !creatureByGuid.TryGetValue(f.MemberGuid, out var member))
                continue;

            var memberPos = LivePos(member);
            if (ls.moved)
            {
                // leader dragged: re-place the member at its formation slot, keeping dist/angle
                float leaderDz = prevPos.TryGetValue(f.LeaderGuid, out var pl) ? ls.pos.Z - pl.Z : 0f;
                var slot = MemberSlot(ls.pos, ls.ori, f.Dist, f.Angle, memberPos.Z + leaderDz);
                if (member.WorldObject != null)
                    member.WorldObject.Position = slot;
                if (member.Creature != null)
                    member.Creature.Orientation = ls.ori;
                prevPos[f.MemberGuid] = slot;
            }
            else if (prevPos.TryGetValue(f.MemberGuid, out var prevMember) && DistSq(memberPos, prevMember) > MoveEpsSq)
            {
                // member dragged: recompute dist/angle from its new position
                ComputeGeometry(ls.pos, ls.ori, memberPos, out var dist, out var angleDeg);
                RecordLinkEdit(FormationEditKind.Geometry, f, dist, angleDeg, f.GroupAi, f.Point1, f.Point2); // coalesces the whole drag
                f.SetGeometry(dist, angleDeg);
                prevPos[f.MemberGuid] = memberPos;
            }
            else
            {
                prevPos[f.MemberGuid] = memberPos;
            }
        }

        // pass 3: commit leader caches
        foreach (var (leaderGuid, ls) in leaderStateScratch)
        {
            prevPos[leaderGuid] = ls.pos;
            prevLeaderOri[leaderGuid] = ls.ori;
        }
    }

    private static float DistSq(Vector3 a, Vector3 b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return dx * dx + dy * dy + dz * dz;
    }

    private static float AngleDiff(float a, float b)
    {
        float d = MathF.Abs(a - b) % (2f * MathF.PI);
        return d > MathF.PI ? 2f * MathF.PI - d : d;
    }

    /// <summary>
    /// Matches how TrinityCore stores + applies creature_formations:
    ///  - dist  = 2D leader↔member distance (GetExactDist2d).
    ///  - angle = the member's bearing AROUND THE LEADER, measured relative to the LEADER's facing,
    ///            in DEGREES [0,360). FormationMovementGenerator places the member at
    ///            leaderPos + dist·dir(followAngle + π + leaderHeading), and CreatureGroups inverts
    ///            the relative angle by π - so followAngle = atan2(member-leader) + π - leaderFacing.
    /// Only the LEADER's orientation is involved; the member's own facing does not affect placement.
    /// </summary>
    private static void ComputeGeometry(Vector3 leaderPos, float leaderFacing, Vector3 memberPos,
        out float dist, out float angleDeg)
    {
        float dx = memberPos.X - leaderPos.X;
        float dy = memberPos.Y - leaderPos.Y;
        dist = MathF.Sqrt(dx * dx + dy * dy);

        float angleRad = MathF.Atan2(dy, dx) + MathF.PI - leaderFacing;
        angleDeg = angleRad * (180f / MathF.PI) % 360f;
        if (angleDeg < 0)
            angleDeg += 360f;
    }

    // Inverse of ComputeGeometry: where the member sits for a given dist/angle around the leader -
    // exactly the spot FormationMovementGenerator drives it to (leader + dist·dir(angle+π+facing)).
    private static Vector3 MemberSlot(Vector3 leaderPos, float leaderFacing, float dist, float angleDeg, float z)
    {
        float ang = angleDeg * (MathF.PI / 180f) + MathF.PI + leaderFacing;
        return new Vector3(leaderPos.X + dist * MathF.Cos(ang), leaderPos.Y + dist * MathF.Sin(ang), z);
    }

    /// <summary>Every leader group touched by an edit or a deletion (rewritten wholesale on save).</summary>
    private HashSet<uint> CollectDirtyLeaders()
    {
        var leaders = new HashSet<uint>(dirtyLeaders);
        foreach (var f in LoadedFormations)
            if (f.IsDirty)
                leaders.Add(f.LeaderGuid);
        return leaders;
    }

    public IQuery? BuildSaveQuery()
    {
        var leaders = CollectDirtyLeaders();
        if (leaders.Count == 0)
            return null;

        IMultiQuery? multi = null;
        foreach (var leader in leaders)
        {
            var delete = formationGen.TryDelete(new EditableFormation(leader, leader, 0, 0, 0, 0, 0));
            if (delete == null)
                throw new Exception("The current core has no creature_formations SQL provider.");

            multi ??= Queries.BeginTransaction(delete.Database);
            multi.Add(delete);

            var members = LoadedFormations.Where(f => f.LeaderGuid == leader)
                .Cast<ICreatureFormation>().ToList();
            if (members.Count > 0)
            {
                var insert = formationGen.TryBulkInsert(members);
                if (insert != null)
                    multi.Add(insert);
            }
        }

        return multi!.Close();
    }

    public async Task Save()
    {
        var leaders = CollectDirtyLeaders();
        var query = BuildSaveQuery();
        if (query == null)
            return;

        await mainThread.Schedule(async () =>
        {
            await mySqlExecutor.ExecuteSql(query);
            return true;
        });

        // hand the just-saved formations to the session (full app only; the bridge upserts each
        // per-leader KEY-ONLY item — the session query re-reads the group's rows from the DB, which
        // the live save above just wrote)
        var items = leaders.Select(leader => new FormationsSolutionItem { LeaderGuid = leader }).ToList();
        eventAggregator.GetEvent<FormationsSavedEvent>().Publish(items);

        dirtyLeaders.Clear();
        foreach (var f in LoadedFormations)
            f.ClearDirty();
        saveGeneration++; // undo snapshots captured before this save restore as dirty again
    }

    // --- undo / redo -----------------------------------------------------------------------------

    // action-based: every mutation records an action holding the touched values before (and, for
    // gesture-updatable edits, after) the change. The stack lives here, not on EditableFormation -
    // link add/remove and the per-leader dirty bookkeeping cannot be expressed by a single row.
    private readonly EditHistory history = new();
    private int saveGeneration;

    public bool CanUndo => history.CanUndo;
    public bool CanRedo => history.CanRedo;

    public void Undo() => history.Undo();
    public void Redo() => history.Redo();

    /// <summary>Records a link value edit; the same kind+member within the coalesce window updates
    /// the open action's after-values instead (a member drag's per-frame SetGeometry stream and the
    /// inspector's per-keystroke typing are one undo step each, allocation-free while open).</summary>
    private void RecordLinkEdit(FormationEditKind kind, EditableFormation f,
        float dist, float angle, uint groupAi, int point1, int point2)
    {
        if (history.TryContinueGesture<EditLinkAction>((int)kind, f.MemberGuid) is { } gesture)
            gesture.UpdateAfter(dist, angle, groupAi, point1, point2);
        else
            history.Push(new EditLinkAction(this, f, dist, angle, groupAi, point1, point2), (int)kind, f.MemberGuid);
    }

    /// <summary>After restoring a link's dist/angle the live member still stands at its old spot -
    /// SyncConstraints only repositions members when the LEADER moved, so an undone geometry change
    /// would stay invisible. Places the member back at its slot (facing is left alone - it is not
    /// formation state) and seeds prevPos so the next SyncConstraints doesn't read the placement as
    /// a manual member drag.</summary>
    private void ReapplyMemberPlacement(EditableFormation f)
    {
        if (f.IsLeaderSelfRow ||
            TryGetCreature(f.LeaderGuid) is not { } leader ||
            TryGetCreature(f.MemberGuid) is not { } member)
            return;

        var leaderPos = LivePos(leader);
        float leaderOri = LiveOri(leader);
        var slot = MemberSlot(leaderPos, leaderOri, f.Dist, f.Angle, LivePos(member).Z);
        if (member.WorldObject != null)
            member.WorldObject.Position = slot;
        prevPos[f.MemberGuid] = slot;
        prevPos[f.LeaderGuid] = leaderPos;
        prevLeaderOri[f.LeaderGuid] = leaderOri;
    }

    private void SetMemberOrientation(uint memberGuid, float orientation)
    {
        if (TryGetCreature(memberGuid) is { Creature: { } creature })
            creature.Orientation = orientation;
    }

    /// <summary>Value edit of one link (geometry from a drag / params from the inspector). Rows
    /// keep object identity, so undo/redo assign the captured values back into the SAME instance.
    /// A state captured before the last save differs from the just-saved DB rows, so restoring it
    /// across the save boundary re-dirties the row (save is an idempotent per-leader rewrite -
    /// re-saving is always safe); the redo-side dirty/generation are captured lazily at Undo time,
    /// after a save may have made the after-state the clean one.</summary>
    private sealed class EditLinkAction : IEditAction
    {
        private readonly FormationEditorService service;
        private readonly EditableFormation link;
        private readonly float beforeDist, beforeAngle;
        private readonly uint beforeGroupAi;
        private readonly int beforePoint1, beforePoint2;
        private readonly bool beforeDirty;
        private readonly int beforeGeneration;
        private float afterDist, afterAngle;
        private uint afterGroupAi;
        private int afterPoint1, afterPoint2;
        private bool afterDirty;
        private int afterGeneration;

        public EditLinkAction(FormationEditorService service, EditableFormation link,
            float dist, float angle, uint groupAi, int point1, int point2)
        {
            this.service = service;
            this.link = link;
            beforeDist = link.Dist;
            beforeAngle = link.Angle;
            beforeGroupAi = link.GroupAi;
            beforePoint1 = link.Point1;
            beforePoint2 = link.Point2;
            beforeDirty = link.IsDirty;
            beforeGeneration = service.saveGeneration;
            UpdateAfter(dist, angle, groupAi, point1, point2);
        }

        public string Description => "Edit link";

        public void UpdateAfter(float dist, float angle, uint groupAi, int point1, int point2)
        {
            afterDist = dist;
            afterAngle = angle;
            afterGroupAi = groupAi;
            afterPoint1 = point1;
            afterPoint2 = point2;
        }

        public void Undo()
        {
            afterDirty = link.IsDirty;
            afterGeneration = service.saveGeneration;
            link.Restore(beforeDist, beforeAngle, beforeGroupAi, beforePoint1, beforePoint2,
                beforeDirty || beforeGeneration != service.saveGeneration);
            service.ReapplyMemberPlacement(link);
        }

        public void Redo()
        {
            link.Restore(afterDist, afterAngle, afterGroupAi, afterPoint1, afterPoint2,
                afterDirty || afterGeneration != service.saveGeneration);
            service.ReapplyMemberPlacement(link);
        }
    }

    /// <summary>Creation of a member→leader link, including the side effects Add applies: dropping
    /// the member's previous link (a member has exactly one leader), rotating the member to the
    /// leader's facing and selecting the new link.</summary>
    private sealed class AddLinkAction : IEditAction
    {
        private readonly FormationEditorService service;
        private readonly EditableFormation added;
        private readonly EditableFormation? replaced;
        private readonly bool replacedLeaderWasDirty;
        private readonly EditableFormation? selectedBefore;
        private readonly float? memberOrientationBefore;
        private readonly float leaderFacing;
        private readonly int beforeGeneration;
        private bool afterAddedDirty;
        private int afterGeneration;

        public AddLinkAction(FormationEditorService service, EditableFormation added,
            EditableFormation? replaced, bool replacedLeaderWasDirty,
            EditableFormation? selectedBefore, float? memberOrientationBefore, float leaderFacing)
        {
            this.service = service;
            this.added = added;
            this.replaced = replaced;
            this.replacedLeaderWasDirty = replacedLeaderWasDirty;
            this.selectedBefore = selectedBefore;
            this.memberOrientationBefore = memberOrientationBefore;
            this.leaderFacing = leaderFacing;
            beforeGeneration = service.saveGeneration;
        }

        public string Description => "Add link";

        public void Undo()
        {
            afterAddedDirty = added.IsDirty;
            afterGeneration = service.saveGeneration;
            bool crossedSave = beforeGeneration != service.saveGeneration;

            service.LoadedFormations.Remove(added);
            // the save wrote the added link into the DB - removing it again needs the group rewrite
            if (crossedSave)
                service.dirtyLeaders.Add(added.LeaderGuid);

            if (replaced != null)
            {
                service.LoadedFormations.Add(replaced);
                if (!replacedLeaderWasDirty)
                    service.dirtyLeaders.Remove(replaced.LeaderGuid);
                if (crossedSave)
                    replaced.MarkDirty(); // the save's rewrite dropped this row from the DB
                service.ReapplyMemberPlacement(replaced);
            }

            if (memberOrientationBefore is { } orientation)
                service.SetMemberOrientation(added.MemberGuid, orientation);
            if (ReferenceEquals(service.Selected, added))
                service.Selected = selectedBefore != null && service.LoadedFormations.Contains(selectedBefore)
                    ? selectedBefore
                    : null;
        }

        public void Redo()
        {
            if (replaced != null)
            {
                service.dirtyLeaders.Add(replaced.LeaderGuid);
                service.LoadedFormations.Remove(replaced);
            }

            service.LoadedFormations.Add(added);
            if (afterAddedDirty || afterGeneration != service.saveGeneration)
                added.MarkDirty();
            else
                added.ClearDirty();
            service.SetMemberOrientation(added.MemberGuid, leaderFacing);
            service.ReapplyMemberPlacement(added);
            service.Selected = added;
        }
    }

    private sealed class RemoveLinkAction : IEditAction
    {
        private readonly FormationEditorService service;
        private readonly EditableFormation link;
        private readonly int index;
        private readonly bool leaderWasDirty;
        private readonly bool wasSelected;
        private readonly int beforeGeneration;

        public RemoveLinkAction(FormationEditorService service, EditableFormation link, int index,
            bool leaderWasDirty, bool wasSelected)
        {
            this.service = service;
            this.link = link;
            this.index = index;
            this.leaderWasDirty = leaderWasDirty;
            this.wasSelected = wasSelected;
            beforeGeneration = service.saveGeneration;
        }

        public string Description => "Remove link";

        public void Undo()
        {
            service.LoadedFormations.Insert(Math.Min(index, service.LoadedFormations.Count), link);
            if (!leaderWasDirty)
                service.dirtyLeaders.Remove(link.LeaderGuid);
            // the save committed the removal - the reinserted link must be written back
            if (beforeGeneration != service.saveGeneration)
                link.MarkDirty();
            if (wasSelected)
                service.Selected = link;
            service.ReapplyMemberPlacement(link);
        }

        public void Redo()
        {
            service.dirtyLeaders.Add(link.LeaderGuid);
            service.LoadedFormations.Remove(link);
            if (ReferenceEquals(service.Selected, link))
                service.Selected = null;
        }
    }
}
