using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Prism.Events;
using WDE.Common.Database;
using WDE.Common.Tasks;
using WDE.MapSpawns.Models.Solution;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.MapSpawns.Models.SpawnGroups;

public class SpawnGroupEditorService : ISpawnGroupEditorService
{
    private readonly IDatabaseProvider databaseProvider;
    private readonly IMySqlExecutor mySqlExecutor;
    private readonly IMainThread mainThread;
    private readonly IEventAggregator eventAggregator;
    private readonly IQueryGenerator<ISpawnGroupTemplate> templateGen;
    private readonly IQueryGenerator<ISpawnGroupSpawn> spawnGen;
    private readonly IQueryGenerator<ISpawnGroupFormation> formationGen;
    private readonly IQueryGenerator<ISpawnGroupRandomEntry> randomEntryGen;
    private readonly IQueryGenerator<ISpawnGroupLinkedGroup> linkedGroupGen;
    private readonly IQueryGenerator<ISpawnGroupSquadMember> squadGen;
    private readonly ISpawnGroupSchemaInfoProvider? schemaInfo;

    private sealed class Loaded
    {
        public required int MapId;
        public required Dictionary<uint, string> Names;
        public required Dictionary<uint, HashSet<SpawnGroupMember>> Members;
        public required Dictionary<uint, SpawnGroupDetails> Details;
    }

    // swapped in on the engine thread by PumpPendingLoads
    private volatile Loaded? pending;

    private readonly Dictionary<uint, string> names = new();
    private readonly Dictionary<uint, HashSet<SpawnGroupMember>> original = new();
    private readonly Dictionary<uint, HashSet<SpawnGroupMember>> current = new();
    private readonly Dictionary<SpawnGroupMember, uint> memberToGroup = new();
    private readonly Dictionary<uint, SpawnGroupDetails> details = new();
    private readonly HashSet<uint> dirty = new();
    private readonly HashSet<uint> newGroups = new();
    private readonly HashSet<uint> deletedGroups = new();

    public uint? RequestedEditGroup { get; set; }
    public bool MemberPickArmed { get; set; }
    public int LoadedMap { get; private set; } = -1;
    public bool AnyDirty => dirty.Count > 0;
    public bool HasData { get; private set; }
    public int Revision { get; private set; }
    public int StructureRevision { get; private set; }
    public IReadOnlyDictionary<uint, string> GroupNames => names;
    public bool IsSupported => spawnGen.TableName != null && templateGen.TableName != null;

    public bool SupportsAdvancedEditing => schemaInfo is { SupportsFullSpawnGroupRow: true };
    public bool SupportsFormations => formationGen.TableName != null;
    public bool SupportsRandomEntries => randomEntryGen.TableName != null;
    public bool SupportsLinkedGroups => linkedGroupGen.TableName != null;
    public bool SupportsSquads => squadGen.TableName != null;
    public IReadOnlyList<SpawnGroupFlagDefinition> GroupFlags =>
        schemaInfo?.GroupFlags ?? Array.Empty<SpawnGroupFlagDefinition>();
    public bool GroupsAreStrictlyTyped => schemaInfo?.GroupsAreStrictlyTyped ?? false;

    public SpawnGroupEditorService(IDatabaseProvider databaseProvider,
        IMySqlExecutor mySqlExecutor,
        IMainThread mainThread,
        IEventAggregator eventAggregator,
        IQueryGenerator<ISpawnGroupTemplate> templateGen,
        IQueryGenerator<ISpawnGroupSpawn> spawnGen,
        IQueryGenerator<ISpawnGroupFormation> formationGen,
        IQueryGenerator<ISpawnGroupRandomEntry> randomEntryGen,
        IQueryGenerator<ISpawnGroupLinkedGroup> linkedGroupGen,
        IQueryGenerator<ISpawnGroupSquadMember> squadGen,
        IEnumerable<ISpawnGroupSchemaInfoProvider> schemaInfoProviders)
    {
        this.databaseProvider = databaseProvider;
        this.mySqlExecutor = mySqlExecutor;
        this.mainThread = mainThread;
        this.eventAggregator = eventAggregator;
        this.templateGen = templateGen;
        this.spawnGen = spawnGen;
        this.formationGen = formationGen;
        this.randomEntryGen = randomEntryGen;
        this.linkedGroupGen = linkedGroupGen;
        this.squadGen = squadGen;
        schemaInfo = schemaInfoProviders.FirstOrDefault(); // at most one per core ([RequiresCore])
    }

    public async Task LoadForMap(int mapId)
    {
        // claim the map BEFORE the first await - the module's per-frame SyncMap compares against
        // LoadedMap, and the getters can stall behind the app cache warm-up; without this a new
        // full load is queued every frame until the first one lands (see PoolEditorService)
        LoadedMap = mapId;

        var templates = (await databaseProvider.GetSpawnGroupTemplatesAsync())
            .GroupBy(x => x.Id).ToDictionary(x => x.Key, x => x.First());
        var creatureGroupIds = templates.Values
            .Where(t => t.Type == SpawnGroupTemplateType.Creature)
            .Select(t => t.Id).ToHashSet();

        var spawns = await databaseProvider.GetSpawnGroupSpawnsAsync();
        var members = new Dictionary<uint, HashSet<SpawnGroupMember>>();
        foreach (var gs in spawns)
        {
            var type = gs.Type == SpawnGroupTemplateType.Any
                ? (creatureGroupIds.Contains(gs.TemplateId) ? SpawnGroupTemplateType.Creature : SpawnGroupTemplateType.GameObject)
                : gs.Type;
            if (!members.TryGetValue(gs.TemplateId, out var set))
                members[gs.TemplateId] = set = new HashSet<SpawnGroupMember>();
            set.Add(new SpawnGroupMember(type == SpawnGroupTemplateType.Creature, gs.Guid));
        }

        var detailsMap = new Dictionary<uint, SpawnGroupDetails>();
        if (SupportsAdvancedEditing)
        {
            foreach (var t in templates.Values)
                detailsMap[t.Id] = BuildDetails(t);

            foreach (var gs in spawns)
            {
                if (detailsMap.TryGetValue(gs.TemplateId, out var d))
                    d.MemberSlots[gs.Guid] = new SpawnGroupMemberSlot { SlotId = gs.SlotId ?? -1, Chance = gs.Chance ?? 0 };
            }

            if (SupportsFormations && await databaseProvider.GetSpawnGroupFormations() is { } formations)
            {
                foreach (var f in formations)
                {
                    if (detailsMap.TryGetValue(f.Id, out var d))
                        d.Formation = new SpawnGroupFormationData
                        {
                            Shape = f.FormationType,
                            Spread = f.Spread,
                            Options = f.Options,
                            PathId = f.PathId,
                            MovementType = f.MovementType,
                            Comment = f.Comment,
                        };
                }
            }

            if (SupportsRandomEntries && await databaseProvider.GetSpawnGroupRandomEntriesAsync() is { } entries)
            {
                foreach (var e in entries)
                {
                    if (detailsMap.TryGetValue(e.GroupId, out var d))
                        d.RandomEntries.Add(new SpawnGroupRandomEntryRow
                            { Entry = e.Entry, MinCount = e.MinCount, MaxCount = e.MaxCount, Chance = e.Chance });
                }
            }

            if (SupportsLinkedGroups && await databaseProvider.GetSpawnGroupLinkedGroupsAsync() is { } links)
            {
                foreach (var l in links)
                {
                    if (detailsMap.TryGetValue(l.GroupId, out var d))
                        d.LinkedGroups.Add(l.LinkedGroupId);
                }
            }

            if (SupportsSquads && await databaseProvider.GetSpawnGroupSquadsAsync() is { } squads)
            {
                foreach (var s in squads)
                {
                    if (detailsMap.TryGetValue(s.GroupId, out var d))
                        d.Squads.Add(new SpawnGroupSquadRow { SquadId = s.SquadId, Guid = s.Guid, Entry = s.Entry });
                }
            }
        }

        pending = new Loaded
        {
            MapId = mapId,
            Names = templates.ToDictionary(x => x.Key, x => x.Value.Name),
            Members = members,
            Details = detailsMap,
        };
    }

    private static SpawnGroupDetails BuildDetails(ISpawnGroupTemplate t)
    {
        var adv = t as ISpawnGroupTemplateAdvanced;
        return new SpawnGroupDetails
        {
            Id = t.Id,
            Name = t.Name,
            Type = t.Type,
            Flags = t.MangosFlags ?? t.TrinityFlags ?? 0,
            MaxCount = adv?.MaxCount ?? 0,
            WorldState = adv?.WorldState ?? 0,
            WorldStateExpression = adv?.WorldStateExpression ?? 0,
            StringId = adv?.StringId ?? 0,
            RespawnOverrideMin = adv?.RespawnOverrideMin,
            RespawnOverrideMax = adv?.RespawnOverrideMax,
        };
    }

    public void PumpPendingLoads()
    {
        var p = pending;
        if (p == null)
            return;
        pending = null;

        names.Clear();
        original.Clear();
        current.Clear();
        memberToGroup.Clear();
        details.Clear();
        dirty.Clear();
        newGroups.Clear();
        deletedGroups.Clear();
        history.Clear(); // load doubles as Revert - discarded edits must not stay undoable
        baselines.Clear();

        foreach (var (id, name) in p.Names)
            names[id] = name;
        foreach (var (id, set) in p.Members)
        {
            original[id] = new HashSet<SpawnGroupMember>(set);
            current[id] = new HashSet<SpawnGroupMember>(set);
            foreach (var m in set)
                memberToGroup[m] = id;
        }
        foreach (var (id, d) in p.Details)
            details[id] = d;
        LoadedMap = p.MapId;
        HasData = true;
        Revision++;
        StructureRevision++;
    }

    public uint? GroupOf(SpawnGroupMember member) =>
        memberToGroup.TryGetValue(member, out var id) ? id : null;

    public bool IsRealGroup(uint groupId) =>
        !current.TryGetValue(groupId, out var set) || set.Count <= ISpawnGroupEditorService.MaxMembersOfRealGroup;

    public void CollectMembers(uint templateId, List<SpawnGroupMember> output)
    {
        output.Clear();
        if (current.TryGetValue(templateId, out var set))
            output.AddRange(set); // AddRange over a HashSet (ICollection) uses CopyTo - no per-item alloc
    }

    public SpawnGroupDetails? GetDetails(uint groupId) =>
        details.TryGetValue(groupId, out var d) ? d : null;

    public void PrepareDetailsEdit(uint groupId)
    {
        // the pre-edit state for the NEXT recorded details step; refreshed lazily after each
        // recorded step / structural edit / restore, so the per-frame call allocates only then
        if (!baselines.ContainsKey(groupId) && names.ContainsKey(groupId))
            baselines[groupId] = CaptureSlice(groupId);
    }

    public void NotifyDetailsChanged(uint groupId)
    {
        if (!details.TryGetValue(groupId, out var d))
            return;

        // record against the baseline PrepareDetailsEdit captured before this frame's mutation;
        // notifies inside the coalesce window keep accumulating on the already-pushed action
        if (history.TryContinueGesture<GroupAction>(DetailsEditKind, groupId) is null)
        {
            if (baselines.TryGetValue(groupId, out var pre))
                history.Push(new GroupAction(this, "Edit group", new[] { pre }), DetailsEditKind, groupId);
        }
        baselines.Remove(groupId);

        if (string.IsNullOrWhiteSpace(d.Name))
            d.Name = $"Group {groupId}";
        // structure bump only when the tree-visible name changed - flag/slot edits must not
        // trigger a spawns-tree regroup
        if (!names.TryGetValue(groupId, out var oldName) || oldName != d.Name)
            StructureRevision++;
        names[groupId] = d.Name; // keep the tree/picker name in sync
        dirty.Add(groupId);
        Revision++;
    }

    public uint CreateGroup(string name, IReadOnlyList<SpawnGroupMember> members)
    {
        uint id = NextFreeId();
        RecordStructural("Create group", id, members);
        names[id] = string.IsNullOrWhiteSpace(name) ? $"Group {id}" : name;
        current[id] = new HashSet<SpawnGroupMember>();
        newGroups.Add(id);
        if (SupportsAdvancedEditing)
            details[id] = new SpawnGroupDetails
            {
                Id = id,
                Name = names[id],
                Type = TypeOf(members) == SpawnGroupTemplateType.GameObject
                    ? SpawnGroupTemplateType.GameObject
                    : SpawnGroupTemplateType.Creature,
            };
        AddToGroupCore(id, members);
        dirty.Add(id); // even if all members were rejected, the template row itself is new
        return id;
    }

    public void AddToGroup(uint templateId, IReadOnlyList<SpawnGroupMember> members)
    {
        RecordStructural("Add group member", templateId, members);
        AddToGroupCore(templateId, members);
    }

    // shared with CreateGroup, whose action already covers the new group + the members' old owners
    private void AddToGroupCore(uint templateId, IReadOnlyList<SpawnGroupMember> members)
    {
        if (!current.TryGetValue(templateId, out var set))
            current[templateId] = set = new HashSet<SpawnGroupMember>();

        var d = GetDetails(templateId);

        foreach (var m in members)
        {
            // CMaNGOS groups are strictly typed - never mix creatures and gameobjects
            if (GroupsAreStrictlyTyped && d != null &&
                m.IsCreature != (d.Type == SpawnGroupTemplateType.Creature))
                continue;

            // a spawn belongs to exactly one group - detach from a previous one
            if (memberToGroup.TryGetValue(m, out var old) && old != templateId)
            {
                if (current.TryGetValue(old, out var oldSet) && oldSet.Remove(m))
                {
                    GetDetails(old)?.MemberSlots.Remove(m.Guid);
                    dirty.Add(old);
                }
            }
            if (set.Add(m))
            {
                dirty.Add(templateId);
                // slot-capable cores: a new member joins the formation right away - the first
                // one leads (slot 0), later ones append after the highest used slot
                if (d != null && m.IsCreature && SupportsFormations &&
                    d.Type == SpawnGroupTemplateType.Creature && !d.MemberSlots.ContainsKey(m.Guid))
                {
                    int next = 0;
                    foreach (var slot in d.MemberSlots.Values)
                        if (slot.SlotId >= 0)
                            next = Math.Max(next, slot.SlotId + 1);
                    d.MemberSlots[m.Guid] = new SpawnGroupMemberSlot { SlotId = next };
                }
            }
            memberToGroup[m] = templateId;
        }
        Revision++;
        StructureRevision++;
    }

    public void RemoveMember(uint templateId, SpawnGroupMember member)
    {
        if (current.TryGetValue(templateId, out var set) && set.Contains(member))
        {
            RecordStructural("Remove group member", templateId);
            set.Remove(member);
            GetDetails(templateId)?.MemberSlots.Remove(member.Guid);
            dirty.Add(templateId);
            if (memberToGroup.TryGetValue(member, out var g) && g == templateId)
                memberToGroup.Remove(member);
            Revision++;
            StructureRevision++;
        }
    }

    public void DeleteGroup(uint groupId)
    {
        if (!names.ContainsKey(groupId))
            return;

        // the action must cover every group the delete touches: the group itself plus every group
        // whose LinkedGroups reference it strips
        linkedScratch.Clear();
        foreach (var (otherId, other) in details)
        {
            if (otherId != groupId && other.LinkedGroups.Contains(groupId))
                linkedScratch.Add(otherId);
        }
        RecordStructural("Delete group", groupId, linkedScratch);

        names.Remove(groupId);
        if (current.TryGetValue(groupId, out var set))
        {
            foreach (var m in set)
            {
                if (memberToGroup.TryGetValue(m, out var g) && g == groupId)
                    memberToGroup.Remove(m);
            }
            current.Remove(groupId);
        }
        details.Remove(groupId);

        // other groups may link to this one - drop those references too, so their rewrite
        // removes the now-dangling spawn_group_linked_group rows
        foreach (var (otherId, d) in details)
        {
            if (d.LinkedGroups.Remove(groupId))
                dirty.Add(otherId);
        }

        if (newGroups.Remove(groupId))
            dirty.Remove(groupId); // never saved - nothing to delete in the database
        else
        {
            deletedGroups.Add(groupId);
            dirty.Add(groupId);
        }

        Revision++;
        StructureRevision++;
    }

    private uint NextFreeId()
    {
        uint max = 0;
        foreach (var id in names.Keys)
            max = Math.Max(max, id);
        // ids deleted this session stay reserved until Save applies the deletes - handing one out
        // again would let a later unsaved delete of the new group forget the pending DB delete
        foreach (var id in deletedGroups)
            max = Math.Max(max, id);
        return max + 1;
    }

    private static SpawnGroupTemplateType TypeOf(IEnumerable<SpawnGroupMember> members)
    {
        bool anyCreature = false, anyGo = false;
        foreach (var m in members)
        {
            anyCreature |= m.IsCreature;
            anyGo |= !m.IsCreature;
        }
        if (anyCreature && anyGo)
            return SpawnGroupTemplateType.Any;
        return anyGo ? SpawnGroupTemplateType.GameObject : SpawnGroupTemplateType.Creature;
    }

    private static ISpawnGroupSpawn Row(uint groupId, SpawnGroupMember m,
        Dictionary<uint, SpawnGroupMemberSlot>? slots)
    {
        SpawnGroupMemberSlot slot = slots != null && slots.TryGetValue(m.Guid, out var v)
            ? v
            : new SpawnGroupMemberSlot { SlotId = -1 };
        return new AbstractSpawnGroupSpawn
        {
            TemplateId = groupId,
            Guid = m.Guid,
            Type = m.IsCreature ? SpawnGroupTemplateType.Creature : SpawnGroupTemplateType.GameObject,
            SlotId = slot.SlotId,
            Chance = slot.Chance,
        };
    }

    /// <summary>Key-only row for <c>TryDeleteAll</c> (deletes the group's whole membership).</summary>
    private static ISpawnGroupSpawn GroupKeyRow(uint groupId) => new AbstractSpawnGroupSpawn
    {
        TemplateId = groupId,
        Type = SpawnGroupTemplateType.Creature, // unused by DeleteAll; anything but `Any`
    };

    private ISpawnGroupTemplate TemplateRow(uint groupId, HashSet<SpawnGroupMember> members)
    {
        if (GetDetails(groupId) is { } d)
            return new AbstractSpawnGroupTemplateAdvanced
            {
                Id = groupId,
                Name = d.Name,
                Type = d.Type,
                MangosFlags = d.Flags,
                MaxCount = d.MaxCount,
                WorldState = d.WorldState,
                WorldStateExpression = d.WorldStateExpression,
                StringId = d.StringId,
                RespawnOverrideMin = d.RespawnOverrideMin,
                RespawnOverrideMax = d.RespawnOverrideMax,
            };
        return new AbstractSpawnGroupTemplate { Id = groupId, Name = names[groupId], Type = TypeOf(members) };
    }

    /// <summary>The core requires non-negative slot ids to be gapless 0..N-1 (see the ObjectMgr
    /// LoadSpawnGroups fixup); the generated rows are normalized WITHOUT touching the model -
    /// BuildSaveQuery is also the toolbar's read-only SQL preview and must stay pure (a model
    /// mutation here would silently desync the undo history).</summary>
    private static Dictionary<uint, SpawnGroupMemberSlot> NormalizedSlots(SpawnGroupDetails d)
    {
        var slots = new Dictionary<uint, SpawnGroupMemberSlot>(d.MemberSlots);
        var inFormation = slots.Where(kv => kv.Value.SlotId >= 0)
            .OrderBy(kv => kv.Value.SlotId).ToList();
        for (int i = 0; i < inFormation.Count; ++i)
        {
            var slot = inFormation[i].Value;
            slot.SlotId = i;
            slots[inFormation[i].Key] = slot;
        }
        return slots;
    }

    public IQuery? BuildSaveQuery()
    {
        if (dirty.Count == 0)
            return null;

        IMultiQuery? multi = null;
        void Add(IQuery? q)
        {
            if (q == null)
                return;
            multi ??= Queries.BeginTransaction(q.Database);
            multi.Add(q);
        }

        foreach (var gid in dirty)
        {
            if (deletedGroups.Contains(gid))
            {
                // the whole group is gone: delete every table's rows, insert nothing
                // (Try* are no-ops on cores without the table)
                Add(templateGen.TryDelete(new AbstractSpawnGroupTemplate { Id = gid, Name = "" }));
                Add(spawnGen.TryDeleteAll(GroupKeyRow(gid)));
                Add(formationGen.TryDeleteAll(new AbstractSpawnGroupFormation { Id = gid }));
                Add(randomEntryGen.TryDeleteAll(new AbstractSpawnGroupRandomEntry { GroupId = gid }));
                Add(linkedGroupGen.TryDeleteAll(new AbstractSpawnGroupLinkedGroup { GroupId = gid }));
                Add(squadGen.TryDeleteAll(new AbstractSpawnGroupSquadMember { GroupId = gid }));
                continue;
            }

            var cur = current.TryGetValue(gid, out var c) ? c : new HashSet<SpawnGroupMember>();
            var d = GetDetails(gid);
            var slots = d != null ? NormalizedSlots(d) : null;

            // idempotent per-group rewrite: DELETE everything first, then INSERT the current state.
            // The full template row is rewritten whenever advanced properties are editable (they may
            // have changed); on basic cores only brand new groups write a template.
            if (d != null || newGroups.Contains(gid))
            {
                var tpl = TemplateRow(gid, cur);
                Add(templateGen.TryDelete(tpl));
                Add(templateGen.TryInsert(tpl));
            }

            Add(spawnGen.TryDeleteAll(GroupKeyRow(gid)));
            if (cur.Count > 0)
                Add(spawnGen.TryBulkInsert(cur.Select(m => Row(gid, m, slots)).ToList()));

            if (d != null)
            {
                var formationKey = new AbstractSpawnGroupFormation { Id = gid };
                Add(formationGen.TryDeleteAll(formationKey));
                if (d.Formation is { } f)
                    Add(formationGen.TryInsert(new AbstractSpawnGroupFormation
                    {
                        Id = gid,
                        FormationType = f.Shape,
                        Spread = Math.Clamp(f.Spread, -15f, 15f), // core-enforced range, model untouched
                        Options = f.Options,
                        PathId = f.PathId,
                        MovementType = f.MovementType,
                        Comment = f.Comment,
                    }));

                Add(randomEntryGen.TryDeleteAll(new AbstractSpawnGroupRandomEntry { GroupId = gid }));
                if (d.RandomEntries.Count > 0)
                    Add(randomEntryGen.TryBulkInsert(d.RandomEntries.Select(e => (ISpawnGroupRandomEntry)
                        new AbstractSpawnGroupRandomEntry
                        {
                            GroupId = gid, Entry = e.Entry, MinCount = e.MinCount, MaxCount = e.MaxCount, Chance = e.Chance,
                        }).ToList()));

                Add(linkedGroupGen.TryDeleteAll(new AbstractSpawnGroupLinkedGroup { GroupId = gid }));
                if (d.LinkedGroups.Count > 0)
                    Add(linkedGroupGen.TryBulkInsert(d.LinkedGroups.Distinct().Select(l => (ISpawnGroupLinkedGroup)
                        new AbstractSpawnGroupLinkedGroup { GroupId = gid, LinkedGroupId = l }).ToList()));

                Add(squadGen.TryDeleteAll(new AbstractSpawnGroupSquadMember { GroupId = gid }));
                if (d.Squads.Count > 0)
                    Add(squadGen.TryBulkInsert(d.Squads.Select(s => (ISpawnGroupSquadMember)
                        new AbstractSpawnGroupSquadMember
                        {
                            GroupId = gid, SquadId = s.SquadId, Guid = s.Guid, Entry = s.Entry,
                        }).ToList()));
            }
        }

        return multi?.Close();
    }

    public async Task Save()
    {
        var query = BuildSaveQuery();
        if (query == null)
            return;

        await mainThread.Schedule(async () =>
        {
            await mySqlExecutor.ExecuteSql(query);
            return true;
        });

        // hand the just-saved groups to the session (full app only; the bridge upserts each per-group
        // KEY-ONLY item — the session query re-reads the group's template + membership from the DB,
        // which the live save above just wrote)
        var items = dirty.Select(gid => new SpawnGroupsSolutionItem { GroupId = gid }).ToList();
        eventAggregator.GetEvent<SpawnGroupsSavedEvent>().Publish(items);

        // commit in-memory: originals now match currents; deleted groups are gone for good
        foreach (var gid in dirty)
        {
            if (deletedGroups.Contains(gid))
                original.Remove(gid);
            else
                original[gid] = current.TryGetValue(gid, out var c) ? new HashSet<SpawnGroupMember>(c) : new HashSet<SpawnGroupMember>();
        }
        dirty.Clear();
        newGroups.Clear();
        deletedGroups.Clear();
        saveGeneration++; // undo actions recorded before this save restore as dirty again
        baselines.Clear();
        Revision++;
    }

    // --- undo / redo -----------------------------------------------------------------------------

    // action-based, per-group SLICES: groups are loaded DB-wide (thousands possible), so an action
    // captures only the groups it touches - the group itself plus any group the edit mutates as a
    // side effect (a member's previous owner, a deleted group's LinkedGroups referrers). Details
    // edits have no pre-mutation hook (the inspector mutates SpawnGroupDetails in place and
    // notifies afterwards), so PrepareDetailsEdit keeps a per-group BASELINE slice captured before
    // the frame's mutations; NotifyDetailsChanged pushes it. The redo-side slices are captured
    // lazily at first Undo.
    private readonly EditHistory history = new();
    private int saveGeneration;
    private readonly Dictionary<uint, GroupSlice> baselines = new();
    private readonly List<uint> linkedScratch = new();
    private const int DetailsEditKind = 1; // the only coalescing kind; structural edits never coalesce

    public bool CanUndo => history.CanUndo;
    public bool CanRedo => history.CanRedo;
    public void Undo() => history.Undo();
    public void Redo() => history.Redo();

    private void RecordStructural(string description, uint groupId, IReadOnlyList<SpawnGroupMember> members)
    {
        // the edit also mutates each member's previous owner group - capture those too
        var ids = new List<uint> { groupId };
        foreach (var m in members)
        {
            if (memberToGroup.TryGetValue(m, out var old) && old != groupId && !ids.Contains(old))
                ids.Add(old);
        }
        PushSlices(description, ids);
    }

    private void RecordStructural(string description, uint groupId, List<uint>? extraIds = null)
    {
        var ids = new List<uint> { groupId };
        if (extraIds != null)
        {
            foreach (var id in extraIds)
            {
                if (!ids.Contains(id))
                    ids.Add(id);
            }
        }
        PushSlices(description, ids);
    }

    private void PushSlices(string description, List<uint> ids)
    {
        var slices = new GroupSlice[ids.Count];
        for (int i = 0; i < ids.Count; ++i)
        {
            slices[i] = CaptureSlice(ids[i]);
            baselines.Remove(ids[i]); // the structural edit invalidates the held pre-edit state
        }
        history.Push(new GroupAction(this, description, slices));
    }

    /// <summary>Captured state of ONE group: template fields, membership, formation/slots/entries/
    /// links/squads and the dirty/new/deleted bookkeeping - everything a restore must reinstate.</summary>
    private sealed class GroupSlice
    {
        public required uint Id;
        public required bool Present;
        public string? Name;
        public bool HasDetails;
        public string DetailsName = "";
        public SpawnGroupTemplateType Type;
        public uint Flags;
        public int MaxCount;
        public int WorldState;
        public int WorldStateExpression;
        public uint StringId;
        public uint? RespawnOverrideMin;
        public uint? RespawnOverrideMax;
        public bool HasFormation;
        public FormationShape FormationShape;
        public float FormationSpread;
        public int FormationOptions;
        public int FormationPathId;
        public MovementType FormationMovementType;
        public string? FormationComment;
        public KeyValuePair<uint, SpawnGroupMemberSlot>[]? MemberSlots;
        public SpawnGroupRandomEntryRow[]? RandomEntries;
        public uint[]? LinkedGroups;
        public SpawnGroupSquadRow[]? Squads;
        public SpawnGroupMember[]? Members;
        public bool WasDirty, WasNew, WasDeleted;
    }

    private GroupSlice CaptureSlice(uint id)
    {
        bool present = names.TryGetValue(id, out var name);
        var slice = new GroupSlice
        {
            Id = id,
            Present = present,
            WasDirty = dirty.Contains(id),
            WasNew = newGroups.Contains(id),
            WasDeleted = deletedGroups.Contains(id),
        };
        if (!present)
            return slice;

        slice.Name = name;
        if (details.TryGetValue(id, out var d))
        {
            slice.HasDetails = true;
            slice.DetailsName = d.Name;
            slice.Type = d.Type;
            slice.Flags = d.Flags;
            slice.MaxCount = d.MaxCount;
            slice.WorldState = d.WorldState;
            slice.WorldStateExpression = d.WorldStateExpression;
            slice.StringId = d.StringId;
            slice.RespawnOverrideMin = d.RespawnOverrideMin;
            slice.RespawnOverrideMax = d.RespawnOverrideMax;
            if (d.Formation is { } f)
            {
                slice.HasFormation = true;
                slice.FormationShape = f.Shape;
                slice.FormationSpread = f.Spread;
                slice.FormationOptions = f.Options;
                slice.FormationPathId = f.PathId;
                slice.FormationMovementType = f.MovementType;
                slice.FormationComment = f.Comment;
            }
            slice.MemberSlots = d.MemberSlots.ToArray();
            slice.RandomEntries = d.RandomEntries.ToArray();
            slice.LinkedGroups = d.LinkedGroups.ToArray();
            slice.Squads = d.Squads.ToArray();
        }
        slice.Members = current.TryGetValue(id, out var set) ? set.ToArray() : Array.Empty<SpawnGroupMember>();
        return slice;
    }

    private void RestoreSlice(GroupSlice s, bool crossedSave)
    {
        if (!s.Present)
        {
            bool existed = names.Remove(s.Id);
            current.Remove(s.Id);
            details.Remove(s.Id);
            if (crossedSave)
            {
                // the save materialized the group - removing it again needs the DELETEs, and the id
                // must stay reserved so NextFreeId can't recycle it
                newGroups.Remove(s.Id);
                if (existed)
                {
                    deletedGroups.Add(s.Id);
                    dirty.Add(s.Id);
                }
            }
            else
            {
                SetMembership(newGroups, s.Id, s.WasNew);
                SetMembership(deletedGroups, s.Id, s.WasDeleted);
                SetMembership(dirty, s.Id, s.WasDirty);
            }
            return;
        }

        names[s.Id] = s.Name!;
        if (s.HasDetails)
        {
            if (!details.TryGetValue(s.Id, out var d))
                details[s.Id] = d = new SpawnGroupDetails { Id = s.Id };
            d.Name = s.DetailsName;
            d.Type = s.Type;
            d.Flags = s.Flags;
            d.MaxCount = s.MaxCount;
            d.WorldState = s.WorldState;
            d.WorldStateExpression = s.WorldStateExpression;
            d.StringId = s.StringId;
            d.RespawnOverrideMin = s.RespawnOverrideMin;
            d.RespawnOverrideMax = s.RespawnOverrideMax;
            if (s.HasFormation)
            {
                // restore INTO the existing instance when both sides have one - deferred writers
                // (the formation path picker resuming after an await) hold the reference
                var f = d.Formation ??= new SpawnGroupFormationData();
                f.Shape = s.FormationShape;
                f.Spread = s.FormationSpread;
                f.Options = s.FormationOptions;
                f.PathId = s.FormationPathId;
                f.MovementType = s.FormationMovementType;
                f.Comment = s.FormationComment;
            }
            else
                d.Formation = null;
            d.MemberSlots.Clear();
            foreach (var kv in s.MemberSlots ?? Array.Empty<KeyValuePair<uint, SpawnGroupMemberSlot>>())
                d.MemberSlots[kv.Key] = kv.Value;
            d.RandomEntries.Clear();
            d.RandomEntries.AddRange(s.RandomEntries ?? Array.Empty<SpawnGroupRandomEntryRow>());
            d.LinkedGroups.Clear();
            d.LinkedGroups.AddRange(s.LinkedGroups ?? Array.Empty<uint>());
            d.Squads.Clear();
            d.Squads.AddRange(s.Squads ?? Array.Empty<SpawnGroupSquadRow>());
        }
        else
            details.Remove(s.Id);

        if (!current.TryGetValue(s.Id, out var set))
            current[s.Id] = set = new HashSet<SpawnGroupMember>();
        set.Clear();
        foreach (var m in s.Members ?? Array.Empty<SpawnGroupMember>())
            set.Add(m);

        if (crossedSave)
        {
            // a state captured before the last save always differs from the just-saved rows
            dirty.Add(s.Id);
            newGroups.Remove(s.Id);
            deletedGroups.Remove(s.Id);
        }
        else
        {
            SetMembership(dirty, s.Id, s.WasDirty);
            SetMembership(newGroups, s.Id, s.WasNew);
            SetMembership(deletedGroups, s.Id, s.WasDeleted);
        }
    }

    private static void SetMembership(HashSet<uint> set, uint id, bool member)
    {
        if (member)
            set.Add(id);
        else
            set.Remove(id);
    }

    /// <summary>memberToGroup is a pure derivation - after slices were put back, rebuilding it
    /// wholesale is simpler than diffing and immune to cross-group moves. Names may have changed
    /// too, so the tree regroups (async).</summary>
    private void AfterRestore()
    {
        memberToGroup.Clear();
        foreach (var (id, set) in current)
            foreach (var m in set)
                memberToGroup[m] = id;
        baselines.Clear(); // held pre-edit states describe a world that no longer exists
        Revision++;
        StructureRevision++;
    }

    private sealed class GroupAction : IEditAction
    {
        private readonly SpawnGroupEditorService service;
        private readonly string description;
        private readonly GroupSlice[] before;
        private GroupSlice[]? after; // captured lazily at first Undo - see the region comment
        private readonly int beforeGeneration;
        private int afterGeneration;

        public GroupAction(SpawnGroupEditorService service, string description, GroupSlice[] before)
        {
            this.service = service;
            this.description = description;
            this.before = before;
            beforeGeneration = service.saveGeneration;
        }

        public string Description => description;

        public void Undo()
        {
            if (after == null)
            {
                after = new GroupSlice[before.Length];
                for (int i = 0; i < before.Length; ++i)
                    after[i] = service.CaptureSlice(before[i].Id);
                afterGeneration = service.saveGeneration;
            }
            bool crossedSave = beforeGeneration != service.saveGeneration;
            foreach (var slice in before)
                service.RestoreSlice(slice, crossedSave);
            service.AfterRestore();
        }

        public void Redo()
        {
            bool crossedSave = afterGeneration != service.saveGeneration;
            foreach (var slice in after!)
                service.RestoreSlice(slice, crossedSave);
            service.AfterRestore();
        }
    }
}
