using System;
using System.Collections.Generic;
using WDE.CMangosConditions.ViewModels;
using WDE.Common.Database;

namespace WDE.CMangosConditions.Models
{
    public class MangosConditionSerializeResult
    {
        /// <summary>Dependency-ordered (children before parents) rows, entries assigned.</summary>
        public List<AbstractMangosConditionLine> Lines { get; } = new();
        /// <summary>Assigned entry of each root, in root order.</summary>
        public List<uint> RootEntries { get; } = new();
        /// <summary>Original entries that were changed but are also used by conditions outside the edited tree: the
        /// edit got a new entry instead, and these rows must NOT be deleted on save (the other users still need
        /// them). Remove them from the DELETE list.</summary>
        public HashSet<uint> KeepEntries { get; } = new();
        /// <summary>Rows the tree now uses that are NOT written (an existing row with the same content, a kept row),
        /// with their subtrees: not for the INSERT, but whoever shows or re-edits the tree needs them (without them
        /// a reloaded tree showed "missing condition" nodes).</summary>
        public List<AbstractMangosConditionLine> ReusedLines { get; } = new();
        /// <summary>Lines + ReusedLines: the complete tree as it is after the save.</summary>
        public IEnumerable<AbstractMangosConditionLine> TreeLines => System.Linq.Enumerable.Concat(Lines, ReusedLines);
    }

    /// <summary>
    /// Converts between flat `conditions` rows (logical types reference children via value1..4)
    /// and the editor's tree of view models, and back.
    /// </summary>
    internal static class MangosConditionTreeCodec
    {
        public const int TypeNot = -3;
        public const int TypeOr = -2;
        public const int TypeAnd = -1;

        public static bool IsLogicalType(int type) => type is TypeNot or TypeOr or TypeAnd;

        public static IEnumerable<uint> ChildRefs(IMangosConditionLine line)
        {
            if (line.ConditionType == TypeNot)
            {
                if (line.Value1 != 0)
                    yield return line.Value1;
            }
            else if (line.ConditionType is TypeOr or TypeAnd)
            {
                if (line.Value1 != 0)
                    yield return line.Value1;
                if (line.Value2 != 0)
                    yield return line.Value2;
                if (line.Value3 != 0)
                    yield return line.Value3;
                if (line.Value4 != 0)
                    yield return line.Value4;
            }
        }

        public static List<MangosConditionViewModel> BuildTree(IReadOnlyList<IMangosConditionLine> lines,
            IMangosConditionsFactory factory)
        {
            var byEntry = new Dictionary<uint, IMangosConditionLine>();
            foreach (var line in lines)
                if (line.ConditionEntry != 0)
                    byEntry.TryAdd(line.ConditionEntry, line);

            var referenced = new HashSet<uint>();
            foreach (var line in lines)
                foreach (var r in ChildRefs(line))
                    referenced.Add(r);

            var roots = new List<MangosConditionViewModel>();
            foreach (var line in lines)
            {
                if (line.ConditionEntry != 0 && referenced.Contains(line.ConditionEntry))
                    continue;
                roots.Add(BuildNode(line, byEntry, factory, new HashSet<uint>()));
            }

            foreach (var root in roots)
                foreach (var node in root.Descendants())
                    node.MarkLoaded();
            return roots;
        }

        private static MangosConditionViewModel BuildNode(IMangosConditionLine line,
            Dictionary<uint, IMangosConditionLine> byEntry, IMangosConditionsFactory factory, HashSet<uint> path)
        {
            var vm = factory.Create(line);
            if (!IsLogicalType(line.ConditionType))
                return vm;

            if (line.ConditionEntry != 0)
                path.Add(line.ConditionEntry);
            foreach (var childEntry in ChildRefs(line))
            {
                if (path.Contains(childEntry))
                    continue; // broken data: cycle - skip the back edge

                var child = byEntry.TryGetValue(childEntry, out var childLine)
                    ? BuildNode(childLine, byEntry, factory, path)
                    : factory.CreateMissing(childEntry);
                child.Parent = vm;
                vm.Children.Add(child);
            }
            if (line.ConditionEntry != 0)
                path.Remove(line.ConditionEntry);

            return vm;
        }

        /// <summary>
        /// Flattens the tree back to rows. Children are emitted before parents and always get
        /// a lower condition_entry than any parent referencing them (cmangos validates this
        /// at load). Nodes keep their original entry when possible ("edit in place"); nodes
        /// that cannot (new, duplicated entry, or ordering violation) get fresh ids starting
        /// at firstFreeEntry, which must be greater than every entry known to the caller.
        /// Structurally identical rows (same type, values and flags) collapse into one entry,
        /// matching the table's unique key.
        /// </summary>
        /// <param name="roots">The edited trees.</param>
        /// <param name="firstFreeEntry">First entry free for new nodes.</param>
        /// <param name="sharedEntries">Entries of the edited tree that conditions outside it reference too
        /// (<see cref="MangosConditionSharing"/>). A shared entry is edited in place only while its row stays the
        /// same; a change gets a new entry, so the other conditions keep their meaning - in place, editing condition
        /// 2040's child 2035 silently changed the 31 other conditions built on 2035.</param>
        /// <param name="originalRows">The rows as loaded, to tell whether a shared node changed.</param>
        /// <param name="existingByContent">Content (type, value1..4, flags) of the rows outside the tree: the table has a
        /// unique key on it, so a node with existing content reuses that entry instead of inserting a duplicate.</param>
        /// <param name="outsideRows">The rows outside the tree by entry, to report reused rows (with their subtrees) in ReusedLines.</param>
        public static MangosConditionSerializeResult Serialize(IReadOnlyList<MangosConditionViewModel> roots,
            uint firstFreeEntry, IReadOnlySet<uint>? sharedEntries = null,
            IReadOnlyDictionary<uint, IMangosConditionLine>? originalRows = null,
            IReadOnlyDictionary<(int, uint, uint, uint, uint, uint), uint>? existingByContent = null,
            IReadOnlyDictionary<uint, IMangosConditionLine>? outsideRows = null)
        {
            // a root that has to move (a new child got a higher entry, or an existing row has its content) keeps its
            // old row for the rows of other tables using it - and that old row must keep its meaning: serialize
            // again with the moved roots shared, so their subtrees are copied on write, not edited in place. More
            // shared rows can make another root move: repeat until none does (at most once per root).
            var shared = sharedEntries == null ? new HashSet<uint>() : new HashSet<uint>(sharedEntries);
            var result = SerializeOnce(roots, firstFreeEntry, sharedEntries, originalRows, existingByContent, outsideRows);
            for (int pass = 0; pass < roots.Count; ++pass)
            {
                bool added = false;
                for (int i = 0; i < roots.Count && i < result.RootEntries.Count; ++i)
                    if (roots[i].OriginalEntry != 0 && result.RootEntries[i] != roots[i].OriginalEntry &&
                        shared.Add(roots[i].OriginalEntry))
                        added = true;
                if (!added)
                    break;
                result = SerializeOnce(roots, firstFreeEntry, shared, originalRows, existingByContent, outsideRows);
            }
            return result;
        }

        private static MangosConditionSerializeResult SerializeOnce(IReadOnlyList<MangosConditionViewModel> roots,
            uint firstFreeEntry, IReadOnlySet<uint>? sharedEntries,
            IReadOnlyDictionary<uint, IMangosConditionLine>? originalRows,
            IReadOnlyDictionary<(int, uint, uint, uint, uint, uint), uint>? existingByContent,
            IReadOnlyDictionary<uint, IMangosConditionLine>? outsideRows)
        {
            var result = new MangosConditionSerializeResult();
            var byContent = new Dictionary<(int, uint, uint, uint, uint, uint), uint>();
            var usedEntries = new HashSet<uint>();
            uint next = firstFreeEntry;
            // everything under a shared row is reachable from outside the tree too: editing a child of a shared root
            // in place changed what the root means for its other users
            if (sharedEntries is { Count: > 0 } && originalRows != null)
            {
                var closed = new HashSet<uint>();
                var stack = new Stack<uint>(sharedEntries);
                while (stack.Count > 0)
                {
                    var entry = stack.Pop();
                    if (!closed.Add(entry))
                        continue;
                    if (originalRows.TryGetValue(entry, out var row))
                        foreach (var child in ChildRefs(row))
                            stack.Push(child);
                }
                sharedEntries = closed;
            }

            // shared rows stay in the database whatever this tree does with them, so their content can be reused
            var sharedByContent = new Dictionary<(int, uint, uint, uint, uint, uint), uint>();
            if (sharedEntries != null && originalRows != null)
                foreach (var entry in sharedEntries)
                    if (originalRows.TryGetValue(entry, out var row))
                        sharedByContent.TryAdd(Key(row), entry);

            var context = new SerializeContext(sharedEntries, originalRows, result.KeepEntries, existingByContent,
                sharedByContent, outsideRows, result.ReusedLines, new HashSet<uint>());

            foreach (var root in roots)
            {
                var rootEntry = SerializeNode(root, result.Lines, byContent, usedEntries, ref next, context);
                result.RootEntries.Add(rootEntry);
                // the root may be the condition of rows in other tables (gossip_menu_option.condition_id...), which
                // this editor can't see: a root that ends up with another entry (renumbered, an existing row reused)
                // keeps its old row - deleting it left those rows pointing at nothing
                if (root.OriginalEntry != 0 && rootEntry != root.OriginalEntry)
                    KeepWithDescendants(root.OriginalEntry, context);
            }

            // a shared row is used outside the tree: it stays even when the tree no longer uses it (a removed node)
            if (sharedEntries != null)
                foreach (var entry in sharedEntries)
                    if (originalRows == null || originalRows.ContainsKey(entry))
                        result.KeepEntries.Add(entry);

            // a kept subtree row that this tree still uses unchanged is written again with the other lines: it is
            // deleted and re-inserted like them (left out of the DELETE, its INSERT failed on the duplicate key)
            foreach (var line in result.Lines)
                result.KeepEntries.Remove(line.ConditionEntry);
            result.ReusedLines.RemoveAll(l => result.Lines.Exists(w => w.ConditionEntry == l.ConditionEntry));
            return result;
        }

        private static (int, uint, uint, uint, uint, uint) Key(IMangosConditionLine row) =>
            (row.ConditionType, row.Value1, row.Value2, row.Value3, row.Value4, row.Flags);

        private sealed record SerializeContext(IReadOnlySet<uint>? SharedEntries,
            IReadOnlyDictionary<uint, IMangosConditionLine>? OriginalRows, HashSet<uint> KeepEntries,
            IReadOnlyDictionary<(int, uint, uint, uint, uint, uint), uint>? ExistingByContent,
            Dictionary<(int, uint, uint, uint, uint, uint), uint> SharedByContent,
            IReadOnlyDictionary<uint, IMangosConditionLine>? OutsideRows,
            List<AbstractMangosConditionLine> ReusedLines, HashSet<uint> ReusedEntries);

        private static uint SerializeNode(MangosConditionViewModel node, List<AbstractMangosConditionLine> lines,
            Dictionary<(int, uint, uint, uint, uint, uint), uint> byContent, HashSet<uint> usedEntries, ref uint next,
            SerializeContext context)
        {
            var line = node.ToLine();
            uint maxChildEntry = 0;

            if (node.IsLogical)
            {
                Span<uint> childEntries = stackalloc uint[4];
                int count = 0;
                foreach (var child in node.Children)
                {
                    var childEntry = SerializeNode(child, lines, byContent, usedEntries, ref next, context);
                    if (count < 4)
                        childEntries[count++] = childEntry;
                    if (childEntry > maxChildEntry)
                        maxChildEntry = childEntry;
                }

                line.Value1 = count > 0 ? childEntries[0] : 0;
                line.Value2 = count > 1 ? childEntries[1] : 0;
                line.Value3 = count > 2 ? childEntries[2] : 0;
                line.Value4 = count > 3 ? childEntries[3] : 0;
            }

            var key = (line.ConditionType, line.Value1, line.Value2, line.Value3, line.Value4, line.Flags);

            // decide about the original row first: the shortcuts below return early
            bool sharedAndChanged = node.OriginalEntry != 0 &&
                                    context.SharedEntries != null && context.SharedEntries.Contains(node.OriginalEntry) &&
                                    (context.OriginalRows == null ||
                                     !context.OriginalRows.TryGetValue(node.OriginalEntry, out var original) ||
                                     Key(original) != key);
            if (sharedAndChanged)
                KeepWithDescendants(node.OriginalEntry, context);

            if (byContent.TryGetValue(key, out var existingEntry))
                return existingEntry;

            // the table has a unique key on the content: a row that stays in the database (outside the tree, or a
            // shared row of it) is reused, not inserted again ("Duplicate entry ... for key 'conditions.unique_conditions'")
            if (context.SharedByContent.TryGetValue(key, out var sharedRow) && !(sharedRow == node.OriginalEntry && !sharedAndChanged))
            {
                byContent[key] = sharedRow;
                AddReused(sharedRow, context);
                return sharedRow;
            }
            if (context.ExistingByContent != null && context.ExistingByContent.TryGetValue(key, out var existingOutside))
            {
                byContent[key] = existingOutside;
                AddReused(existingOutside, context);
                return existingOutside;
            }

            uint entry;
            if (!sharedAndChanged && node.OriginalEntry != 0 && node.OriginalEntry > maxChildEntry && usedEntries.Add(node.OriginalEntry))
                entry = node.OriginalEntry;
            else
            {
                entry = next++;
                usedEntries.Add(entry);
            }

            line.ConditionEntry = entry;
            byContent[key] = entry;
            lines.Add(line);
            return entry;
        }

        // a reused row is not written: remember it (and its subtree) for whoever shows the tree after the save
        private static void AddReused(uint entry, SerializeContext context)
        {
            if (!context.ReusedEntries.Add(entry))
                return;
            IMangosConditionLine? row = null;
            if (context.OriginalRows != null && context.OriginalRows.TryGetValue(entry, out var original))
                row = original;
            else if (context.OutsideRows != null && context.OutsideRows.TryGetValue(entry, out var outside))
                row = outside;
            if (row == null)
                return;
            context.ReusedLines.Add(new AbstractMangosConditionLine(row));
            foreach (var child in ChildRefs(row))
                AddReused(child, context);
        }

        // a kept row still references its original children: they stay too (the kept root 521 lost its child 164
        // "holiday 324 active" when this tree changed the holiday)
        private static void KeepWithDescendants(uint entry, SerializeContext context)
        {
            if (!context.KeepEntries.Add(entry))
                return;
            if (context.OriginalRows == null || !context.OriginalRows.TryGetValue(entry, out var original))
                return;
            foreach (var child in ChildRefs(original))
                KeepWithDescendants(child, context);
        }

        /// <summary>Structural validation errors that must block saving.</summary>
        public static List<string> Validate(IReadOnlyList<MangosConditionViewModel> roots)
        {
            var errors = new List<string>();
            foreach (var root in roots)
                foreach (var node in root.Descendants())
                {
                    var label = node.Readable.RemoveTagsSafe();
                    if (node.IsLogical)
                    {
                        if (node.Children.Count < node.MinChildren || node.Children.Count > node.MaxChildren)
                            errors.Add(node.MinChildren == node.MaxChildren
                                ? $"\"{label}\" requires exactly {node.MinChildren} nested condition(s), has {node.Children.Count}."
                                : $"\"{label}\" requires {node.MinChildren} to {node.MaxChildren} nested conditions, has {node.Children.Count}.");
                    }
                    else if (node.Children.Count > 0)
                        errors.Add($"\"{label}\" is not AND/OR/NOT and cannot have nested conditions.");
                }

            return errors;
        }

        private static string RemoveTagsSafe(this string text) =>
            text.Replace("[p]", "").Replace("[/p]", "").Replace("[s]", "").Replace("[/s]", "");
    }
}
