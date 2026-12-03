using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common;
using WDE.Common.Database;

namespace WDE.CMangosConditions.Models
{
    /// <summary>
    /// cmangos condition rows are building blocks: an AND/OR/NOT row references other rows by entry, and one row can
    /// be a child of many parents (entry 2035 "game event 120 active" is under 32 conditions). An edited tree must not
    /// rewrite or delete such a row in place - see <see cref="MangosConditionTreeCodec.Serialize"/>.
    /// </summary>
    /// <summary>What the database holds around an edited tree: the tree's rows other conditions also use, and the
    /// content of every row outside the tree. `conditions` has a unique key on (type, value1..4, flags), so a saved
    /// row whose content already exists elsewhere must reuse that entry ("Duplicate entry '12-121-0-0-0-0' for key
    /// 'conditions.unique_conditions'" when an edit turned game event 120 into 121, which already had a row).</summary>
    public sealed class MangosConditionDatabaseState
    {
        public MangosConditionDatabaseState(IReadOnlySet<uint> sharedEntries,
            IReadOnlyDictionary<(int, uint, uint, uint, uint, uint), uint> existingByContent,
            IReadOnlyDictionary<uint, IMangosConditionLine>? outsideRows = null)
        {
            SharedEntries = sharedEntries;
            ExistingByContent = existingByContent;
            OutsideRows = outsideRows ?? new Dictionary<uint, IMangosConditionLine>();
        }

        /// <summary>The rows outside the tree by entry (to show a reused row with its subtree).</summary>
        public IReadOnlyDictionary<uint, IMangosConditionLine> OutsideRows { get; }

        public IReadOnlySet<uint> SharedEntries { get; }
        public IReadOnlyDictionary<(int, uint, uint, uint, uint, uint), uint> ExistingByContent { get; }
    }

    internal static class MangosConditionSharing
    {
        public static async Task<MangosConditionDatabaseState> LoadState(IMySqlExecutor executor, IReadOnlyCollection<uint> treeEntries)
        {
            var inTree = treeEntries.ToHashSet();
            // the roots of the tree are what the caller edits: rows of other tables using them are meant to see it
            var referencedInTree = new HashSet<uint>();
            var rootsResult = inTree.Count == 0 ? null : await executor.ExecuteSelectSql(
                "SELECT `type`, `value1`, `value2`, `value3`, `value4` FROM `conditions` WHERE `condition_entry` IN (" + string.Join(", ", inTree) + ")");
            if (rootsResult != null)
                for (int row = 0; row < rootsResult.Rows; ++row)
                {
                    var type = Convert.ToInt32(rootsResult.Value(row, 0));
                    int references = type == -3 ? 1 : type is -1 or -2 ? 4 : 0;
                    for (int i = 0; i < references; ++i)
                        referencedInTree.Add(Convert.ToUInt32(rootsResult.Value(row, 1 + i)));
                }
            var roots = inTree.Where(e => !referencedInTree.Contains(e)).ToList();
            var shared = await FindSharedEntries(executor, treeEntries, roots);
            var existing = new Dictionary<(int, uint, uint, uint, uint, uint), uint>();
            var outside = new Dictionary<uint, IMangosConditionLine>();
            var result = await executor.ExecuteSelectSql(
                "SELECT `condition_entry`, `type`, `value1`, `value2`, `value3`, `value4`, `flags`, `comments` FROM `conditions`");
            for (int row = 0; row < result.Rows; ++row)
            {
                var entry = Convert.ToUInt32(result.Value(row, 0));
                if (inTree.Contains(entry))
                    continue;
                var key = (Convert.ToInt32(result.Value(row, 1)), Convert.ToUInt32(result.Value(row, 2)),
                    Convert.ToUInt32(result.Value(row, 3)), Convert.ToUInt32(result.Value(row, 4)),
                    Convert.ToUInt32(result.Value(row, 5)), Convert.ToUInt32(result.Value(row, 6)));
                existing.TryAdd(key, entry);
                outside[entry] = new AbstractMangosConditionLine
                {
                    ConditionEntry = entry, ConditionType = key.Item1, Value1 = key.Item2, Value2 = key.Item3,
                    Value3 = key.Item4, Value4 = key.Item5, Flags = key.Item6, Comments = result.Value(row, 7) as string
                };
            }
            return new MangosConditionDatabaseState(shared, existing, outside);
        }

        private static IReadOnlyList<(string table, string column)>? referencingColumns;

        // every column of the world database that holds a condition_entry: gossip_menu_option.condition_id,
        // npc_vendor.condition_id, loot condition_id, dbscripts condition_id, quest_template.RequiredCondition...
        private static async Task<IReadOnlyList<(string table, string column)>> ReferencingColumns(IMySqlExecutor executor)
        {
            if (referencingColumns != null)
                return referencingColumns;
            var list = new List<(string, string)>();
            var result = await executor.ExecuteSelectSql(
                "SELECT `TABLE_NAME`, `COLUMN_NAME` FROM `information_schema`.`COLUMNS` WHERE `TABLE_SCHEMA` = DATABASE() AND " +
                "(`COLUMN_NAME` = 'condition_id' OR (`TABLE_NAME` = 'quest_template' AND `COLUMN_NAME` = 'RequiredCondition'))");
            for (int row = 0; row < result.Rows; ++row)
                list.Add((Convert.ToString(result.Value(row, 0))!, Convert.ToString(result.Value(row, 1))!));
            return referencingColumns = list;
        }

        /// <summary>The entries among <paramref name="treeEntries"/> that a logical row OUTSIDE that set references,
        /// or (except <paramref name="editedRoots"/>, whose users are meant to see the edit) a row of another table.</summary>
        public static async Task<HashSet<uint>> FindSharedEntries(IMySqlExecutor executor, IReadOnlyCollection<uint> treeEntries,
            IReadOnlyCollection<uint> editedRoots)
        {
            var shared = await FindSharedEntries(executor, treeEntries);
            var candidates = treeEntries.Where(e => e != 0 && !editedRoots.Contains(e) && !shared.Contains(e)).Distinct().ToList();
            if (candidates.Count == 0)
                return shared;
            // a row of the tree used directly by e.g. a gossip option: editing it in place changed that option too
            var referenced = await DirectlyReferencedEntries(executor);
            foreach (var candidate in candidates)
                if (referenced.Contains(candidate))
                    shared.Add(candidate);
            return shared;
        }

        private static HashSet<uint>? directlyReferenced;
        private static DateTime directlyReferencedLoaded;
        private static string? directlyReferencedDatabase;
        private static int referencesGeneration;

        /// <summary>A table was written: forget the cached references when it may hold condition references.</summary>
        public static void OnTableChanged(string table)
        {
            var columns = referencingColumns;
            if (table == "conditions" || columns == null || columns.Any(c => c.table == table))
            {
                directlyReferenced = null;
                System.Threading.Interlocked.Increment(ref referencesGeneration);
            }
        }

        // the referencing columns aren't indexed (220k loot rows scanned): load them all at once and keep the set
        // for a short while - an agent's bulk edits paid the scan on every update
        private static async Task<HashSet<uint>> DirectlyReferencedEntries(IMySqlExecutor executor)
        {
            var database = Convert.ToString((await executor.ExecuteSelectSql("SELECT DATABASE()")).Value(0, 0));
            if (database != directlyReferencedDatabase)
            {
                // another database (the connection settings changed): its tables differ
                referencingColumns = null;
                directlyReferenced = null;
                directlyReferencedDatabase = database;
            }
            if (directlyReferenced != null && DateTime.UtcNow - directlyReferencedLoaded < TimeSpan.FromSeconds(30))
                return directlyReferenced;
            var generation = referencesGeneration;
            var set = new HashSet<uint>();
            var columns = await ReferencingColumns(executor);
            if (columns.Count > 0)
            {
                var union = string.Join(" UNION ", columns.Select(c => $"SELECT DISTINCT `{c.column}` FROM `{c.table}` WHERE `{c.column}` > 0"));
                try
                {
                    var result = await executor.ExecuteSelectSql(union);
                    for (int row = 0; row < result.Rows; ++row)
                        set.Add(Convert.ToUInt32(result.Value(row, 0)));
                }
                catch (Exception e)
                {
                    // the columns come from information_schema, so this is unexpected: say so, don't cache it
                    LOG.LogWarning(e, "Couldn't read the condition references of other tables");
                    referencingColumns = null;
                    return set;
                }
            }
            // a table changed while scanning: use the result, don't keep it
            if (generation != referencesGeneration)
                return set;
            directlyReferencedLoaded = DateTime.UtcNow;
            return directlyReferenced = set;
        }

        /// <summary>Forget the cached references (after a save that may have added some).</summary>
        public static void InvalidateReferences()
        {
            directlyReferenced = null;
            System.Threading.Interlocked.Increment(ref referencesGeneration);
        }

        /// <summary>The entries among <paramref name="treeEntries"/> that a logical row OUTSIDE that set references.</summary>
        public static async Task<HashSet<uint>> FindSharedEntries(IMySqlExecutor executor, IReadOnlyCollection<uint> treeEntries)
        {
            var shared = new HashSet<uint>();
            if (treeEntries.Count == 0)
                return shared;
            var inTree = treeEntries.ToHashSet();
            var list = string.Join(", ", inTree);
            var result = await executor.ExecuteSelectSql(
                "SELECT `condition_entry`, `type`, `value1`, `value2`, `value3`, `value4` FROM `conditions` " +
                $"WHERE `type` IN (-1, -2, -3) AND (`value1` IN ({list}) OR `value2` IN ({list}) OR `value3` IN ({list}) OR `value4` IN ({list}))");
            for (int row = 0; row < result.Rows; ++row)
            {
                var parent = Convert.ToUInt32(result.Value(row, 0));
                if (inTree.Contains(parent))
                    continue;
                var type = Convert.ToInt32(result.Value(row, 1));
                int references = type == -3 ? 1 : 4; // NOT references value1 only
                for (int i = 0; i < references; ++i)
                {
                    var child = Convert.ToUInt32(result.Value(row, 2 + i));
                    if (inTree.Contains(child))
                        shared.Add(child);
                }
            }
            return shared;
        }
    }
}
