using System.Collections.Generic;
using WDE.Common.Database;

namespace WDE.DatabaseEditors.Models
{
    /// <summary>
    /// A pending, unsaved edit of a cmangos condition tree referenced by an entity's
    /// condition_id-style column (meta type "mangos_conditions:column").
    /// </summary>
    public class MangosConditionsChange
    {
        public MangosConditionsChange(IReadOnlyList<IMangosConditionLine> lines, IReadOnlyList<uint> affectedEntries,
            IReadOnlyList<IMangosConditionLine>? reusedLines = null)
        {
            Lines = lines;
            AffectedEntries = affectedEntries;
            KnownLines = reusedLines is { Count: > 0 } ? System.Linq.Enumerable.ToList(System.Linq.Enumerable.Concat(lines, reusedLines)) : lines;
        }

        /// <summary>The whole tree after the edit (Lines + existing rows it reuses unchanged), to show or re-edit it.
        /// Only Lines are written.</summary>
        public IReadOnlyList<IMangosConditionLine> KnownLines { get; }

        /// <summary>The edited tree flattened to rows, dependency-ordered (empty = tree removed).</summary>
        public IReadOnlyList<IMangosConditionLine> Lines { get; }

        /// <summary>Every condition_entry to delete before inserting Lines (old closure + new).</summary>
        public IReadOnlyList<uint> AffectedEntries { get; }
    }
}
