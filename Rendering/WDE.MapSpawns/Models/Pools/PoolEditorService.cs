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

namespace WDE.MapSpawns.Models.Pools;

public class PoolEditorService : IPoolEditorService
{
    public bool MemberPickArmed { get; set; }

    private readonly IDatabaseProvider databaseProvider;
    private readonly IMySqlExecutor mySqlExecutor;
    private readonly IMainThread mainThread;
    private readonly IEventAggregator eventAggregator;
    private readonly IQueryGenerator<IPoolTemplate> templateGen;
    private readonly IQueryGenerator<IPoolCreatureMember> creatureGen;
    private readonly IQueryGenerator<IPoolGameObjectMember> gameObjectGen;
    private readonly IQueryGenerator<IPoolCreatureEntryMember> creatureEntryGen;
    private readonly IQueryGenerator<IPoolGameObjectEntryMember> gameObjectEntryGen;
    private readonly IQueryGenerator<IPoolNesting> nestingGen;
    private readonly IPoolSchemaInfoProvider? schemaInfo;

    private sealed class Loaded
    {
        public required int MapId;
        public required Dictionary<uint, string> Names;
        public required Dictionary<uint, HashSet<PoolMember>> Members;
        public required Dictionary<uint, PoolDetails> Details;
    }

    // swapped in on the engine thread by PumpPendingLoads
    private volatile Loaded? pending;

    private readonly Dictionary<uint, string> names = new();
    private readonly Dictionary<uint, HashSet<PoolMember>> original = new();
    private readonly Dictionary<uint, HashSet<PoolMember>> current = new();
    private readonly Dictionary<PoolMember, uint> memberToPool = new();
    private readonly Dictionary<PoolEntryKey, uint> entryToPool = new();
    private readonly Dictionary<uint, PoolDetails> details = new();
    private readonly HashSet<uint> dirty = new();
    private readonly HashSet<uint> newPools = new();
    private readonly HashSet<uint> deletedPools = new();

    public int LoadedMap { get; private set; } = -1;
    public bool AnyDirty => dirty.Count > 0;
    public bool HasData { get; private set; }
    public int Revision { get; private set; }
    public int StructureRevision { get; private set; }
    public IReadOnlyDictionary<uint, string> PoolNames => names;
    public bool IsSupported => templateGen.TableName != null && creatureGen.TableName != null &&
                               gameObjectGen.TableName != null;
    public bool SupportsNestedPools => nestingGen.TableName != null;
    public bool SupportsEntryPooling => creatureEntryGen.TableName != null && gameObjectEntryGen.TableName != null;
    public bool ExplicitChanceRequiresMaxLimitOne => schemaInfo?.ExplicitChanceRequiresMaxLimitOne ?? false;

    public PoolEditorService(IDatabaseProvider databaseProvider,
        IMySqlExecutor mySqlExecutor,
        IMainThread mainThread,
        IEventAggregator eventAggregator,
        IQueryGenerator<IPoolTemplate> templateGen,
        IQueryGenerator<IPoolCreatureMember> creatureGen,
        IQueryGenerator<IPoolGameObjectMember> gameObjectGen,
        IQueryGenerator<IPoolCreatureEntryMember> creatureEntryGen,
        IQueryGenerator<IPoolGameObjectEntryMember> gameObjectEntryGen,
        IQueryGenerator<IPoolNesting> nestingGen,
        IEnumerable<IPoolSchemaInfoProvider> schemaInfoProviders)
    {
        this.databaseProvider = databaseProvider;
        this.mySqlExecutor = mySqlExecutor;
        this.mainThread = mainThread;
        this.eventAggregator = eventAggregator;
        this.templateGen = templateGen;
        this.creatureGen = creatureGen;
        this.gameObjectGen = gameObjectGen;
        this.creatureEntryGen = creatureEntryGen;
        this.gameObjectEntryGen = gameObjectEntryGen;
        this.nestingGen = nestingGen;
        schemaInfo = schemaInfoProviders.FirstOrDefault(); // at most one per core ([RequiresCore])
    }

    private static string NameOf(uint id, string description) =>
        string.IsNullOrWhiteSpace(description) ? $"Pool {id}" : description;

    public async Task LoadForMap(int mapId)
    {
        // claim the map BEFORE the first await: the module's per-frame SyncMap compares against
        // LoadedMap, and the getters below can stall for seconds behind the app cache warm-up
        // (CachedDatabaseProvider.WaitForCache) - without this, a new full load would be queued
        // EVERY FRAME until the first one lands (hundreds of 6-query loads + a tree rebuild per
        // pumped result: massive load time + memory churn)
        LoadedMap = mapId;

        // every getter may return null (e.g. a CMaNGOS profile over HttpDatabase, where the
        // generators claim support but the provider has no pass-through) - treat null as empty
        var templates = (await databaseProvider.GetPoolTemplatesAsync()) ?? Array.Empty<IPoolTemplate>();
        var creatures = (await databaseProvider.GetPoolCreaturesAsync()) ?? Array.Empty<IPoolCreatureMember>();
        var gameObjects = (await databaseProvider.GetPoolGameObjectsAsync()) ?? Array.Empty<IPoolGameObjectMember>();
        var creatureEntries = SupportsEntryPooling
            ? (await databaseProvider.GetPoolCreatureEntryPoolsAsync()) ?? Array.Empty<IPoolCreatureEntryMember>()
            : Array.Empty<IPoolCreatureEntryMember>();
        var gameObjectEntries = SupportsEntryPooling
            ? (await databaseProvider.GetPoolGameObjectEntryPoolsAsync()) ?? Array.Empty<IPoolGameObjectEntryMember>()
            : Array.Empty<IPoolGameObjectEntryMember>();
        var nestings = SupportsNestedPools
            ? (await databaseProvider.GetPoolNestingsAsync()) ?? Array.Empty<IPoolNesting>()
            : Array.Empty<IPoolNesting>();

        var namesMap = new Dictionary<uint, string>();
        var detailsMap = new Dictionary<uint, PoolDetails>();

        PoolDetails Details(uint id)
        {
            if (!detailsMap.TryGetValue(id, out var d))
            {
                // member row referencing a missing pool_template - still editable, saved on rewrite
                detailsMap[id] = d = new PoolDetails { Id = id };
                namesMap[id] = NameOf(id, "");
            }
            return d;
        }

        foreach (var t in templates.GroupBy(x => x.Entry).Select(g => g.First()))
        {
            detailsMap[t.Entry] = new PoolDetails { Id = t.Entry, Description = t.Description, MaxLimit = t.MaxLimit };
            namesMap[t.Entry] = NameOf(t.Entry, t.Description);
        }

        var members = new Dictionary<uint, HashSet<PoolMember>>();
        void AddMember(uint pool, PoolMember m, float chance, string? description)
        {
            if (!members.TryGetValue(pool, out var set))
                members[pool] = set = new HashSet<PoolMember>();
            set.Add(m);
            Details(pool).SetData(m, new PoolMemberData { Chance = chance, Description = description });
        }

        foreach (var c in creatures)
            AddMember(c.PoolEntry, new PoolMember(true, c.Guid), c.Chance, c.Description);
        foreach (var g in gameObjects)
            AddMember(g.PoolEntry, new PoolMember(false, g.Guid), g.Chance, g.Description);

        foreach (var e in creatureEntries)
            Details(e.PoolEntry).EntryMembers[new PoolEntryKey(true, e.Entry)] =
                new PoolMemberData { Chance = e.Chance, Description = e.Description };
        foreach (var e in gameObjectEntries)
            Details(e.PoolEntry).EntryMembers[new PoolEntryKey(false, e.Entry)] =
                new PoolMemberData { Chance = e.Chance, Description = e.Description };

        foreach (var n in nestings)
        {
            var child = Details(n.PoolId);
            Details(n.MotherPool); // make sure the mother exists too
            child.MotherPool = n.MotherPool;
            child.MotherChance = n.Chance;
            child.MotherDescription = n.Description;
        }

        pending = new Loaded
        {
            MapId = mapId,
            Names = namesMap,
            Members = members,
            Details = detailsMap,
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
        memberToPool.Clear();
        entryToPool.Clear();
        details.Clear();
        dirty.Clear();
        newPools.Clear();
        deletedPools.Clear();
        history.Clear(); // load doubles as Revert - discarded edits must not stay undoable

        foreach (var (id, name) in p.Names)
            names[id] = name;
        foreach (var (id, set) in p.Members)
        {
            original[id] = new HashSet<PoolMember>(set);
            current[id] = new HashSet<PoolMember>(set);
            foreach (var m in set)
                memberToPool[m] = id;
        }
        foreach (var (id, d) in p.Details)
        {
            details[id] = d;
            foreach (var entry in d.EntryMembers.Keys)
                entryToPool[entry] = id;
        }
        LoadedMap = p.MapId;
        HasData = true;
        Revision++;
        StructureRevision++;
    }

    public uint? PoolOf(PoolMember member) =>
        memberToPool.TryGetValue(member, out var id) ? id : null;

    public uint? PoolOfEntry(PoolEntryKey entry) =>
        entryToPool.TryGetValue(entry, out var id) ? id : null;

    public uint? MotherOf(uint poolId) =>
        details.TryGetValue(poolId, out var d) ? d.MotherPool : null;

    public void CollectChildren(uint poolId, List<uint> output)
    {
        output.Clear();
        foreach (var (id, d) in details)
        {
            if (d.MotherPool == poolId)
                output.Add(id);
        }
    }

    public void CollectMembers(uint poolId, List<PoolMember> output)
    {
        output.Clear();
        if (current.TryGetValue(poolId, out var set))
            output.AddRange(set); // AddRange over a HashSet (ICollection) uses CopyTo - no per-item alloc
    }

    public PoolDetails? GetDetails(uint poolId) =>
        details.TryGetValue(poolId, out var d) ? d : null;

    public void NotifyDetailsChanged(uint poolId)
    {
        if (!details.TryGetValue(poolId, out var d))
            return;
        // structure bump only when the tree-visible name changed - chance edits must not
        // trigger a spawns-tree regroup
        var newName = NameOf(poolId, d.Description);
        if (!names.TryGetValue(poolId, out var oldName) || oldName != newName)
            StructureRevision++;
        names[poolId] = newName; // keep the tree/picker name in sync
        dirty.Add(poolId);
        Revision++;
    }

    public uint CreatePool(string description, IReadOnlyList<PoolMember> members)
    {
        uint id = NextFreeId();
        RecordStructural("Create pool", id, members);
        names[id] = NameOf(id, description);
        current[id] = new HashSet<PoolMember>();
        details[id] = new PoolDetails { Id = id, Description = description };
        newPools.Add(id);
        AddToPoolCore(id, members);
        dirty.Add(id); // even with no members, the template row itself is new
        return id;
    }

    public void AddToPool(uint poolId, IReadOnlyList<PoolMember> members)
    {
        RecordStructural("Add pool member", poolId, members);
        AddToPoolCore(poolId, members);
    }

    // shared with CreatePool, whose action already covers the new pool + the members' old owners
    private void AddToPoolCore(uint poolId, IReadOnlyList<PoolMember> members)
    {
        if (!current.TryGetValue(poolId, out var set))
            current[poolId] = set = new HashSet<PoolMember>();

        var d = GetDetails(poolId);

        foreach (var m in members)
        {
            // a spawn belongs to exactly one pool - detach from a previous one
            if (memberToPool.TryGetValue(m, out var old) && old != poolId)
            {
                if (current.TryGetValue(old, out var oldSet) && oldSet.Remove(m))
                {
                    GetDetails(old)?.RemoveData(m);
                    dirty.Add(old);
                }
            }
            if (set.Add(m))
            {
                if (d != null && !((m.IsCreature ? d.CreatureMemberData : d.GameObjectMemberData).ContainsKey(m.Guid)))
                    d.SetData(m, default);
                dirty.Add(poolId);
            }
            memberToPool[m] = poolId;
        }
        Revision++;
        StructureRevision++;
    }

    public void RemoveMember(uint poolId, PoolMember member)
    {
        if (current.TryGetValue(poolId, out var set) && set.Contains(member))
        {
            RecordStructural("Remove pool member", poolId);
            set.Remove(member);
            GetDetails(poolId)?.RemoveData(member);
            dirty.Add(poolId);
            if (memberToPool.TryGetValue(member, out var p) && p == poolId)
                memberToPool.Remove(member);
            Revision++;
            StructureRevision++;
        }
    }

    public void AddEntryMember(uint poolId, PoolEntryKey entry)
    {
        if (GetDetails(poolId) is not { } d)
            return;

        // an entry belongs to exactly one pool - detach from a previous one
        uint? oldOwner = entryToPool.TryGetValue(entry, out var old) && old != poolId ? old : null;
        RecordStructural("Add entry member", poolId, oldOwner);
        if (oldOwner is { } o && GetDetails(o) is { } oldDetails && oldDetails.EntryMembers.Remove(entry))
            dirty.Add(o);
        if (d.EntryMembers.TryAdd(entry, default))
            dirty.Add(poolId);
        entryToPool[entry] = poolId;
        Revision++;
        StructureRevision++;
    }

    public void RemoveEntryMember(uint poolId, PoolEntryKey entry)
    {
        if (GetDetails(poolId) is { } d && d.EntryMembers.ContainsKey(entry))
        {
            RecordStructural("Remove entry member", poolId);
            d.EntryMembers.Remove(entry);
            dirty.Add(poolId);
            if (entryToPool.TryGetValue(entry, out var p) && p == poolId)
                entryToPool.Remove(entry);
            Revision++;
            StructureRevision++;
        }
    }

    public bool TrySetMotherPool(uint poolId, uint? motherPoolId)
    {
        if (GetDetails(poolId) is not { } d)
            return false;
        if (motherPoolId is { } mother)
        {
            if (mother == poolId || GetDetails(mother) == null)
                return false;
            // walking up from the proposed mother must never reach the pool itself - since child
            // lists are derived from MotherPool, this single check prevents all cycles
            for (uint? walk = mother; walk != null; walk = MotherOf(walk.Value))
            {
                if (walk == poolId)
                    return false;
            }
        }
        if (d.MotherPool == motherPoolId)
            return true;
        RecordStructural("Change mother pool", poolId);
        d.MotherPool = motherPoolId;
        if (motherPoolId == null)
        {
            d.MotherChance = 0;
            d.MotherDescription = null;
        }
        dirty.Add(poolId);
        Revision++;
        StructureRevision++; // nesting is part of the tree
        return true;
    }

    public void DeletePool(uint poolId)
    {
        if (!names.ContainsKey(poolId))
            return;

        // the action must cover every pool the delete touches: the pool itself plus every child
        // whose MotherPool it clears
        childScratch.Clear();
        foreach (var (otherId, other) in details)
        {
            if (otherId != poolId && other.MotherPool == poolId)
                childScratch.Add(otherId);
        }
        RecordStructural("Delete pool", poolId, childScratch);

        names.Remove(poolId);

        if (current.TryGetValue(poolId, out var set))
        {
            foreach (var m in set)
            {
                if (memberToPool.TryGetValue(m, out var p) && p == poolId)
                    memberToPool.Remove(m);
            }
            current.Remove(poolId);
        }
        if (details.TryGetValue(poolId, out var d))
        {
            foreach (var entry in d.EntryMembers.Keys)
            {
                if (entryToPool.TryGetValue(entry, out var p) && p == poolId)
                    entryToPool.Remove(entry);
            }
            details.Remove(poolId);
        }

        // children become top-level - their pool_pool rows must go away on their own rewrite
        foreach (var (otherId, other) in details)
        {
            if (other.MotherPool == poolId)
            {
                other.MotherPool = null;
                other.MotherChance = 0;
                other.MotherDescription = null;
                dirty.Add(otherId);
            }
        }

        if (newPools.Remove(poolId))
            dirty.Remove(poolId); // never saved - nothing to delete in the database
        else
        {
            deletedPools.Add(poolId);
            dirty.Add(poolId);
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
        // again would let a later unsaved delete of the new pool forget the pending DB delete
        foreach (var id in deletedPools)
            max = Math.Max(max, id);
        return max + 1;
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

        foreach (var pid in dirty)
        {
            if (deletedPools.Contains(pid))
            {
                // the whole pool is gone: delete every table's rows, insert nothing
                // (Try* are no-ops on cores without the table; nesting DeleteAll covers both
                // directions - the pool's own mother link and its children's links)
                Add(templateGen.TryDelete(new AbstractPoolTemplate { Entry = pid }));
                Add(creatureGen.TryDeleteAll(new AbstractPoolCreatureMember { PoolEntry = pid }));
                Add(gameObjectGen.TryDeleteAll(new AbstractPoolGameObjectMember { PoolEntry = pid }));
                Add(creatureEntryGen.TryDeleteAll(new AbstractPoolCreatureEntryMember { PoolEntry = pid }));
                Add(gameObjectEntryGen.TryDeleteAll(new AbstractPoolGameObjectEntryMember { PoolEntry = pid }));
                Add(nestingGen.TryDeleteAll(new AbstractPoolNesting { PoolId = pid }));
                continue;
            }

            var cur = current.TryGetValue(pid, out var c) ? c : new HashSet<PoolMember>();
            var d = GetDetails(pid) ?? new PoolDetails { Id = pid };

            // idempotent per-pool rewrite: DELETE everything first, then INSERT the current state
            var tpl = new AbstractPoolTemplate { Entry = pid, MaxLimit = d.MaxLimit, Description = d.Description };
            Add(templateGen.TryDelete(tpl));
            Add(templateGen.TryInsert(tpl));

            Add(creatureGen.TryDeleteAll(new AbstractPoolCreatureMember { PoolEntry = pid }));
            var creatureRows = cur.Where(m => m.IsCreature).Select(m =>
            {
                var data = d.DataOf(m);
                return (IPoolCreatureMember)new AbstractPoolCreatureMember
                    { Guid = m.Guid, PoolEntry = pid, Chance = data.Chance, Description = data.Description };
            }).ToList();
            if (creatureRows.Count > 0)
                Add(creatureGen.TryBulkInsert(creatureRows));

            Add(gameObjectGen.TryDeleteAll(new AbstractPoolGameObjectMember { PoolEntry = pid }));
            var gameObjectRows = cur.Where(m => !m.IsCreature).Select(m =>
            {
                var data = d.DataOf(m);
                return (IPoolGameObjectMember)new AbstractPoolGameObjectMember
                    { Guid = m.Guid, PoolEntry = pid, Chance = data.Chance, Description = data.Description };
            }).ToList();
            if (gameObjectRows.Count > 0)
                Add(gameObjectGen.TryBulkInsert(gameObjectRows));

            Add(creatureEntryGen.TryDeleteAll(new AbstractPoolCreatureEntryMember { PoolEntry = pid }));
            var creatureEntryRows = d.EntryMembers.Where(kv => kv.Key.IsCreature).Select(kv =>
                (IPoolCreatureEntryMember)new AbstractPoolCreatureEntryMember
                    { Entry = kv.Key.Entry, PoolEntry = pid, Chance = kv.Value.Chance, Description = kv.Value.Description }).ToList();
            if (creatureEntryRows.Count > 0)
                Add(creatureEntryGen.TryBulkInsert(creatureEntryRows));

            Add(gameObjectEntryGen.TryDeleteAll(new AbstractPoolGameObjectEntryMember { PoolEntry = pid }));
            var gameObjectEntryRows = d.EntryMembers.Where(kv => !kv.Key.IsCreature).Select(kv =>
                (IPoolGameObjectEntryMember)new AbstractPoolGameObjectEntryMember
                    { Entry = kv.Key.Entry, PoolEntry = pid, Chance = kv.Value.Chance, Description = kv.Value.Description }).ToList();
            if (gameObjectEntryRows.Count > 0)
                Add(gameObjectEntryGen.TryBulkInsert(gameObjectEntryRows));

            // nesting: DeleteAll covers both directions (own mother link + children's links), so the
            // reinserts must too - own row from this pool's details, children's rows from the
            // CHILDREN's current details (an unsaved child edit is never clobbered)
            Add(nestingGen.TryDeleteAll(new AbstractPoolNesting { PoolId = pid }));
            var nestingRows = new List<IPoolNesting>();
            if (d.MotherPool is { } mother)
                nestingRows.Add(new AbstractPoolNesting
                    { PoolId = pid, MotherPool = mother, Chance = d.MotherChance, Description = d.MotherDescription });
            foreach (var (childId, child) in details)
            {
                if (child.MotherPool == pid)
                    nestingRows.Add(new AbstractPoolNesting
                        { PoolId = childId, MotherPool = pid, Chance = child.MotherChance, Description = child.MotherDescription });
            }
            if (nestingRows.Count > 0)
                Add(nestingGen.TryBulkInsert(nestingRows));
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

        // hand the just-saved pools to the session (full app only; the bridge upserts each per-pool
        // KEY-ONLY item — the session query re-reads the pool's template + members + nesting from
        // the DB, which the live save above just wrote)
        var items = dirty.Select(pid => new PoolsSolutionItem { PoolId = pid }).ToList();
        eventAggregator.GetEvent<PoolsSavedEvent>().Publish(items);

        // commit in-memory: originals now match currents; deleted pools are gone for good
        foreach (var pid in dirty)
        {
            if (deletedPools.Contains(pid))
                original.Remove(pid);
            else
                original[pid] = current.TryGetValue(pid, out var c) ? new HashSet<PoolMember>(c) : new HashSet<PoolMember>();
        }
        dirty.Clear();
        newPools.Clear();
        deletedPools.Clear();
        saveGeneration++; // undo actions recorded before this save restore as dirty again
        Revision++;
    }

    // --- undo / redo -----------------------------------------------------------------------------

    // action-based, per-pool SLICES: pools are loaded DB-wide (thousands possible), so an action
    // captures only the pools it touches - the pool itself plus any pool the edit mutates as a side
    // effect (a member's previous owner, a deleted pool's children). The redo-side slices are
    // captured lazily at first Undo, so recording an edit costs one slice per touched pool.
    private readonly EditHistory history = new();
    private int saveGeneration;
    private readonly List<uint> childScratch = new();

    public bool CanUndo => history.CanUndo;
    public bool CanRedo => history.CanRedo;
    public void Undo() => history.Undo();
    public void Redo() => history.Redo();

    public void SetDescription(uint poolId, string description)
    {
        if (GetDetails(poolId) is not { } d)
            return;
        RecordDetailEdit(PoolEditKind.Description, "Edit pool description", poolId, poolId);
        d.Description = description;
        NotifyDetailsChanged(poolId); // also syncs the tree-visible name
    }

    public void SetMaxLimit(uint poolId, uint maxLimit)
    {
        if (GetDetails(poolId) is not { } d)
            return;
        RecordDetailEdit(PoolEditKind.MaxLimit, "Edit pool max limit", poolId, poolId);
        d.MaxLimit = maxLimit;
        NotifyDetailsChanged(poolId);
    }

    public void SetMotherChance(uint poolId, float chance)
    {
        if (GetDetails(poolId) is not { } d)
            return;
        RecordDetailEdit(PoolEditKind.MotherChance, "Edit pool chance", poolId, poolId);
        d.MotherChance = chance;
        NotifyDetailsChanged(poolId);
    }

    public void SetMemberChance(uint poolId, PoolMember member, PoolMemberData data)
    {
        if (GetDetails(poolId) is not { } d)
            return;
        long key = ((long)poolId << 33) | ((long)(member.IsCreature ? 1 : 0) << 32) | member.Guid;
        RecordDetailEdit(PoolEditKind.MemberChance, "Edit member chance", poolId, key);
        d.SetData(member, data);
        NotifyDetailsChanged(poolId);
    }

    public void SetEntryChance(uint poolId, PoolEntryKey entry, PoolMemberData data)
    {
        if (GetDetails(poolId) is not { } d)
            return;
        long key = ((long)poolId << 33) | ((long)(entry.IsCreature ? 1 : 0) << 32) | entry.Entry;
        RecordDetailEdit(PoolEditKind.EntryChance, "Edit entry chance", poolId, key);
        d.EntryMembers[entry] = data;
        NotifyDetailsChanged(poolId);
    }

    /// <summary>What kind of pool detail edit, for undo coalescing (per pool + field/row key).</summary>
    private enum PoolEditKind
    {
        None,
        Description,
        MaxLimit,
        MotherChance,
        MemberChance,
        EntryChance,
    }

    private void RecordDetailEdit(PoolEditKind kind, string description, uint poolId, long gestureKey)
    {
        // the open gesture's before-slice already covers this pool - typing/scrubbing just keeps
        // mutating the live state, and the redo-side is captured lazily at undo time
        if (history.TryContinueGesture<PoolAction>((int)kind, gestureKey) is not null)
            return;
        history.Push(new PoolAction(this, description, new[] { CaptureSlice(poolId) }), (int)kind, gestureKey);
    }

    private void RecordStructural(string description, uint poolId, uint? otherPool = null)
    {
        var slices = otherPool is { } other && other != poolId
            ? new[] { CaptureSlice(poolId), CaptureSlice(other) }
            : new[] { CaptureSlice(poolId) };
        history.Push(new PoolAction(this, description, slices));
    }

    private void RecordStructural(string description, uint poolId, IReadOnlyList<PoolMember> members)
    {
        // the edit also mutates each member's previous owner pool - capture those too
        var ids = new List<uint> { poolId };
        foreach (var m in members)
        {
            if (memberToPool.TryGetValue(m, out var old) && old != poolId && !ids.Contains(old))
                ids.Add(old);
        }
        PushSlices(description, ids);
    }

    private void RecordStructural(string description, uint poolId, List<uint> extraIds)
    {
        var ids = new List<uint> { poolId };
        foreach (var id in extraIds)
        {
            if (!ids.Contains(id))
                ids.Add(id);
        }
        PushSlices(description, ids);
    }

    private void PushSlices(string description, List<uint> ids)
    {
        var slices = new PoolSlice[ids.Count];
        for (int i = 0; i < ids.Count; ++i)
            slices[i] = CaptureSlice(ids[i]);
        history.Push(new PoolAction(this, description, slices));
    }

    /// <summary>Captured state of ONE pool: template fields, membership, per-member data and the
    /// dirty/new/deleted bookkeeping - everything a restore must reinstate.</summary>
    private sealed class PoolSlice
    {
        public required uint Id;
        public required bool Present;
        public string? Name;
        public string Description = "";
        public uint MaxLimit;
        public uint? MotherPool;
        public float MotherChance;
        public string? MotherDescription;
        public PoolMember[]? Members;
        public KeyValuePair<uint, PoolMemberData>[]? CreatureData;
        public KeyValuePair<uint, PoolMemberData>[]? GameObjectData;
        public KeyValuePair<PoolEntryKey, PoolMemberData>[]? EntryMembers;
        public bool WasDirty, WasNew, WasDeleted;
    }

    private PoolSlice CaptureSlice(uint id)
    {
        bool present = names.TryGetValue(id, out var name);
        var slice = new PoolSlice
        {
            Id = id,
            Present = present,
            WasDirty = dirty.Contains(id),
            WasNew = newPools.Contains(id),
            WasDeleted = deletedPools.Contains(id),
        };
        if (!present)
            return slice;

        slice.Name = name;
        if (details.TryGetValue(id, out var d))
        {
            slice.Description = d.Description;
            slice.MaxLimit = d.MaxLimit;
            slice.MotherPool = d.MotherPool;
            slice.MotherChance = d.MotherChance;
            slice.MotherDescription = d.MotherDescription;
            slice.CreatureData = d.CreatureMemberData.ToArray();
            slice.GameObjectData = d.GameObjectMemberData.ToArray();
            slice.EntryMembers = d.EntryMembers.ToArray();
        }
        slice.Members = current.TryGetValue(id, out var set) ? set.ToArray() : Array.Empty<PoolMember>();
        return slice;
    }

    private void RestoreSlice(PoolSlice s, bool crossedSave)
    {
        if (!s.Present)
        {
            bool existed = names.Remove(s.Id);
            current.Remove(s.Id);
            details.Remove(s.Id);
            if (crossedSave)
            {
                // the save materialized the pool - removing it again needs the DELETEs, and the id
                // must stay reserved so NextFreeId can't recycle it
                newPools.Remove(s.Id);
                if (existed)
                {
                    deletedPools.Add(s.Id);
                    dirty.Add(s.Id);
                }
            }
            else
            {
                SetMembership(newPools, s.Id, s.WasNew);
                SetMembership(deletedPools, s.Id, s.WasDeleted);
                SetMembership(dirty, s.Id, s.WasDirty);
            }
            return;
        }

        names[s.Id] = s.Name!;
        if (!details.TryGetValue(s.Id, out var d))
            details[s.Id] = d = new PoolDetails { Id = s.Id };
        d.Description = s.Description;
        d.MaxLimit = s.MaxLimit;
        d.MotherPool = s.MotherPool;
        d.MotherChance = s.MotherChance;
        d.MotherDescription = s.MotherDescription;
        d.CreatureMemberData.Clear();
        foreach (var kv in s.CreatureData ?? Array.Empty<KeyValuePair<uint, PoolMemberData>>())
            d.CreatureMemberData[kv.Key] = kv.Value;
        d.GameObjectMemberData.Clear();
        foreach (var kv in s.GameObjectData ?? Array.Empty<KeyValuePair<uint, PoolMemberData>>())
            d.GameObjectMemberData[kv.Key] = kv.Value;
        d.EntryMembers.Clear();
        foreach (var kv in s.EntryMembers ?? Array.Empty<KeyValuePair<PoolEntryKey, PoolMemberData>>())
            d.EntryMembers[kv.Key] = kv.Value;

        if (!current.TryGetValue(s.Id, out var set))
            current[s.Id] = set = new HashSet<PoolMember>();
        set.Clear();
        foreach (var m in s.Members ?? Array.Empty<PoolMember>())
            set.Add(m);

        if (crossedSave)
        {
            // a state captured before the last save always differs from the just-saved rows
            dirty.Add(s.Id);
            newPools.Remove(s.Id);
            deletedPools.Remove(s.Id);
        }
        else
        {
            SetMembership(dirty, s.Id, s.WasDirty);
            SetMembership(newPools, s.Id, s.WasNew);
            SetMembership(deletedPools, s.Id, s.WasDeleted);
        }
    }

    private static void SetMembership(HashSet<uint> set, uint id, bool member)
    {
        if (member)
            set.Add(id);
        else
            set.Remove(id);
    }

    /// <summary>The reverse indices are pure derivations - after slices were put back, rebuilding
    /// them wholesale is simpler than diffing and immune to cross-pool moves.</summary>
    private void AfterRestore()
    {
        memberToPool.Clear();
        foreach (var (id, set) in current)
            foreach (var m in set)
                memberToPool[m] = id;
        entryToPool.Clear();
        foreach (var (id, d) in details)
            foreach (var entry in d.EntryMembers.Keys)
                entryToPool[entry] = id;
        Revision++;
        StructureRevision++; // membership/nesting/names may all have changed - the tree regroups async
    }

    private sealed class PoolAction : IEditAction
    {
        private readonly PoolEditorService service;
        private readonly string description;
        private readonly PoolSlice[] before;
        private PoolSlice[]? after; // captured lazily at first Undo - see the region comment
        private readonly int beforeGeneration;
        private int afterGeneration;

        public PoolAction(PoolEditorService service, string description, PoolSlice[] before)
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
                after = new PoolSlice[before.Length];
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
