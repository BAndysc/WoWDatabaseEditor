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
    internal static class MangosConditionSharing
    {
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
