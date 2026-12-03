using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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
            var shared = await FindSharedEntries(executor, treeEntries);
            var inTree = treeEntries.ToHashSet();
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
