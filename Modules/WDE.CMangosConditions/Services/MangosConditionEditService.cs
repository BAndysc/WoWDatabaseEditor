using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Prism.Ioc;
using WDE.CMangosConditions.Models;
using WDE.CMangosConditions.ViewModels;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services;
using WDE.Common.Services.IdGenerator;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.CMangosConditions.Services
{
    // requires IMangosDatabaseProvider, which only cmangos cores register;
    // other cores fall back to FallbackMangosConditionService
    [AutoRegister]
    [RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
    internal class MangosConditionEditService : IMangosConditionService
    {
        private readonly IWindowManager windowManager;
        private readonly IContainerProvider containerProvider;
        private readonly IMangosConditionQueryGenerator queryGenerator;
        private readonly IMySqlExecutor executor;
        private readonly IMangosDatabaseProvider databaseProvider;
        private readonly IIdGeneratorService idGenerator;

        public MangosConditionEditService(IWindowManager windowManager,
            IContainerProvider containerProvider,
            IMangosConditionQueryGenerator queryGenerator,
            IMySqlExecutor executor,
            IMangosDatabaseProvider databaseProvider,
            IIdGeneratorService idGenerator)
        {
            this.windowManager = windowManager;
            this.containerProvider = containerProvider;
            this.queryGenerator = queryGenerator;
            this.executor = executor;
            this.databaseProvider = databaseProvider;
            this.idGenerator = idGenerator;
        }

        public async Task<IReadOnlyList<IMangosConditionLine>?> EditConditions(IReadOnlyList<IMangosConditionLine> conditions, string? customTitle = null,
            MangosConditionSourceTarget? sourceTarget = null)
        {
            var result = await Edit(conditions, requireSingleRoot: false, customTitle, sourceTarget);
            return result?.Lines;
        }

        public async Task<MangosConditionTreeEditResult?> EditConditionTree(uint rootEntry,
            IReadOnlyList<IMangosConditionLine> knownConditions, uint firstFreeEntry, string? customTitle = null,
            MangosConditionSourceTarget? sourceTarget = null)
        {
            var closure = FilterClosure(rootEntry, knownConditions);

            // this edits the condition of one row (a gossip option, a dbscript step...) and the root entry may be the
            // condition of other rows too - condition 521 is the condition of 5 gossip options. Changing it in place
            // changed all of them: a changed root gets a new entry for this row, the old one stays for the others.
            // the caller's other rows (other unsaved edits of the same document) are not in the database yet: two
            // edits creating a row with the same content failed on save with a duplicate key
            var inTree = closure.Select(c => c.ConditionEntry).ToHashSet();
            var otherKnown = knownConditions.Where(l => !inTree.Contains(l.ConditionEntry)).ToList();
            var result = await Edit(closure, requireSingleRoot: true, customTitle, sourceTarget,
                firstFreeEntryProvider: _ => Task.FromResult(firstFreeEntry), contextualRoot: rootEntry, otherKnown: otherKnown);
            if (result == null)
                return null;

            return new MangosConditionTreeEditResult(result.Lines,
                result.RootEntries.Count > 0 ? result.RootEntries[0] : 0, result.KeepEntries, result.ReusedLines);
        }

        public string BuildReadable(uint rootEntry, IReadOnlyList<IMangosConditionLine> knownConditions,
            MangosConditionSourceTarget? sourceTarget = null)
        {
            if (rootEntry == 0)
                return "";
            var closure = FilterClosure(rootEntry, knownConditions);
            var factory = containerProvider.Resolve<IMangosConditionsFactory>();
            var root = MangosConditionTreeCodec.BuildTree(closure, factory)
                .FirstOrDefault(r => r.OriginalEntry == rootEntry);
            if (root == null)
                return $"condition {rootEntry}";
            if (sourceTarget != null)
                foreach (var node in root.Descendants())
                    node.SetSourceTarget(sourceTarget);
            return RenderReadable(root, topLevel: true);
        }

        private static string RenderReadable(MangosConditionViewModel node, bool topLevel)
        {
            string Wrap(string text) => topLevel ? text : "(" + text + ")";
            switch (node.ConditionType)
            {
                case MangosConditionTreeCodec.TypeAnd:
                    return Wrap(string.Join(" AND ", node.Children.Select(c => RenderReadable(c, false))));
                case MangosConditionTreeCodec.TypeOr:
                    return Wrap(string.Join(" OR ", node.Children.Select(c => RenderReadable(c, false))));
                case MangosConditionTreeCodec.TypeNot:
                    return node.Children.Count == 1
                        ? "NOT (" + RenderReadable(node.Children[0], true) + ")"
                        : "NOT (?)";
                default:
                    return node.GetReadable(withTags: false, withEntry: false);
            }
        }

        /// <summary>rootEntry's row plus everything it transitively references, out of the passed rows.</summary>
        private static IReadOnlyList<IMangosConditionLine> FilterClosure(uint rootEntry, IReadOnlyList<IMangosConditionLine> known)
        {
            if (rootEntry == 0)
                return Array.Empty<IMangosConditionLine>();

            var byEntry = new Dictionary<uint, IMangosConditionLine>();
            foreach (var line in known)
                if (line.ConditionEntry != 0)
                    byEntry.TryAdd(line.ConditionEntry, line);

            var result = new List<IMangosConditionLine>();
            var seen = new HashSet<uint>();
            var queue = new Queue<uint>();
            queue.Enqueue(rootEntry);
            seen.Add(rootEntry);
            while (queue.Count > 0)
            {
                if (!byEntry.TryGetValue(queue.Dequeue(), out var line))
                    continue;
                result.Add(line);
                foreach (var reference in MangosConditionTreeCodec.ChildRefs(line))
                    if (seen.Add(reference))
                        queue.Enqueue(reference);
            }

            return result;
        }

        public Task<IReadOnlyList<IMangosConditionLine>> LoadConditionsClosure(uint rootEntry)
        {
            return MangosConditionClosureLoader.Load(databaseProvider, rootEntry);
        }

        public async Task<uint> GetFirstFreeConditionEntry(uint localMax)
        {
            return (uint)await idGenerator.GetNext(new MangosConditionEntryIdType { LocalMax = localMax });
        }

        public async Task<uint?> EditConditions(uint rootEntry, string? customTitle = null,
            MangosConditionSourceTarget? sourceTarget = null)
        {
            var loaded = await MangosConditionClosureLoader.Load(databaseProvider, rootEntry);

            var result = await Edit(loaded, requireSingleRoot: true, customTitle, sourceTarget,
                firstFreeEntryProvider: GetFirstFreeConditionEntry);
            if (result == null)
                return null;

            // accepted unchanged: same root and every row already stored as it is - nothing to write (it rewrote the
            // rows, filling generated comments into rows stored without one). Comments are not compared for that reason.
            var newRoot = result.RootEntries.Count > 0 ? result.RootEntries[0] : 0;
            if (newRoot == rootEntry && result.Lines.All(line => loaded.Any(l =>
                    l.ConditionEntry == line.ConditionEntry && l.ConditionType == line.ConditionType &&
                    l.Value1 == line.Value1 && l.Value2 == line.Value2 && l.Value3 == line.Value3 &&
                    l.Value4 == line.Value4 && l.Flags == line.Flags)))
                return rootEntry;

            var affected = loaded.Select(l => l.ConditionEntry)
                .Concat(result.Lines.Select(l => l.ConditionEntry))
                .Distinct()
                .Except(result.KeepEntries)
                .ToList();

            var transaction = Queries.BeginTransaction(DataDatabaseType.World);
            transaction.Add(queryGenerator.BuildDeleteQuery(affected));
            transaction.Add(queryGenerator.BuildInsertQuery(result.Lines));
            await executor.ExecuteSql(transaction.Close());
            MangosConditionSharing.InvalidateReferences();

            return result.RootEntries.Count > 0 ? result.RootEntries[0] : 0;
        }

        private async Task<MangosConditionSerializeResult?> Edit(IReadOnlyList<IMangosConditionLine> conditions,
            bool requireSingleRoot, string? customTitle, MangosConditionSourceTarget? sourceTarget,
            Func<uint, Task<uint>>? firstFreeEntryProvider = null, uint contextualRoot = 0,
            IReadOnlyList<IMangosConditionLine>? otherKnown = null)
        {
            using var vm = containerProvider.Resolve<MangosConditionsEditorViewModel>(
                (typeof(IReadOnlyList<IMangosConditionLine>), conditions),
                (typeof(bool), requireSingleRoot));
            vm.Title = customTitle ?? vm.Title;
            vm.SetSourceTarget(sourceTarget);
            var state = await MangosConditionSharing.LoadState(executor, conditions.Select(c => c.ConditionEntry).ToList());
            if (contextualRoot != 0 && !state.SharedEntries.Contains(contextualRoot))
                state = new MangosConditionDatabaseState(state.SharedEntries.Append(contextualRoot).ToHashSet(), state.ExistingByContent, state.OutsideRows);
            if (otherKnown is { Count: > 0 })
            {
                var byContent = state.ExistingByContent.ToDictionary(p => p.Key, p => p.Value);
                var rows = state.OutsideRows.ToDictionary(p => p.Key, p => p.Value);
                var shared = state.SharedEntries.ToHashSet();
                var treeEntries = conditions.Select(c => c.ConditionEntry).ToHashSet();
                foreach (var line in otherKnown)
                {
                    // the document's version of a row wins: the database still has the content from before an
                    // unsaved edit, reusing the entry for that old content would point at a row that changes on save
                    if (rows.TryGetValue(line.ConditionEntry, out var stale))
                    {
                        var staleKey = (stale.ConditionType, stale.Value1, stale.Value2, stale.Value3, stale.Value4, stale.Flags);
                        if (byContent.TryGetValue(staleKey, out var staleEntry) && staleEntry == line.ConditionEntry)
                            byContent.Remove(staleKey);
                    }
                    byContent[(line.ConditionType, line.Value1, line.Value2, line.Value3, line.Value4, line.Flags)] = line.ConditionEntry;
                    rows[line.ConditionEntry] = line;
                    // an unsaved logical row of another edit using a row of this tree: the database doesn't know yet
                    foreach (var child in MangosConditionTreeCodec.ChildRefs(line))
                        if (treeEntries.Contains(child))
                            shared.Add(child);
                }
                state = new MangosConditionDatabaseState(shared, byContent, rows);
            }
            vm.DatabaseState = state;

            if (!await windowManager.ShowDialog(vm))
                return null;

            uint localMax = conditions.Count == 0 ? 0 : conditions.Max(c => c.ConditionEntry);
            uint firstFree = firstFreeEntryProvider != null
                ? await firstFreeEntryProvider(localMax)
                : localMax + 1;
            var result = vm.GenerateResult(firstFree);
            if (firstFreeEntryProvider != null && result.Lines.Count > 0)
            {
                // the serializer numbers new nodes sequentially above firstFree on its own -
                // tell the generator, so the next allocation starts above them
                uint maxAssigned = result.Lines.Max(l => l.ConditionEntry);
                if (maxAssigned >= firstFree)
                    idGenerator.MarkUsed(new MangosConditionEntryIdType(), firstFree, maxAssigned);
            }
            return result;
        }

    }
}
