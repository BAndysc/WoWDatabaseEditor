using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.CMangosConditions.Data;
using WDE.CMangosConditions.Models;
using WDE.CMangosConditions.ViewModels;
using WDE.Common.Database;
using WDE.Common.Parameters;

namespace WDE.CMangosConditions.Test
{
    public class TreeCodecTests
    {
        private IMangosConditionsFactory factory = null!;

        [SetUp]
        public async Task Setup()
        {
            var parameterFactory = Substitute.For<IParameterFactory>();
            parameterFactory.Factory(Arg.Any<string>()).Returns(Parameter.Instance);
            var dataManager = new MangosConditionDataManager(new MangosConditionDataProvider(new TestRuntimeDataService()));
            await dataManager.Initialize();
            factory = new MangosConditionsFactory(dataManager, parameterFactory);
        }

        private static AbstractMangosConditionLine Line(uint entry, int type, uint v1 = 0, uint v2 = 0, uint v3 = 0, uint v4 = 0, uint flags = 0) =>
            new() { ConditionEntry = entry, ConditionType = type, Value1 = v1, Value2 = v2, Value3 = v3, Value4 = v4, Flags = flags };

        [Test]
        public void LeafOnly_Roundtrips()
        {
            // quest 123 rewarded, negated
            var roots = MangosConditionTreeCodec.BuildTree(new[] { Line(10, 8, 123, flags: 1) }, factory);
            Assert.AreEqual(1, roots.Count);
            Assert.AreEqual(8, roots[0].ConditionType);
            Assert.AreEqual(123, roots[0].Value1.Value);
            Assert.AreEqual(1, roots[0].Negate.Value);

            var result = MangosConditionTreeCodec.Serialize(roots, 11);
            Assert.AreEqual(1, result.Lines.Count);
            var line = result.Lines[0];
            Assert.AreEqual(10u, line.ConditionEntry);
            Assert.AreEqual(8, line.ConditionType);
            Assert.AreEqual(123u, line.Value1);
            Assert.AreEqual(1u, line.Flags);
            Assert.AreEqual(new List<uint> { 10 }, result.RootEntries);
        }

        // AND(world script 2066, game event 120) - the shape of cmangos condition 2040, whose child 2035 (the game event)
        // is a child of 31 more conditions
        private static AbstractMangosConditionLine[] SharedChildTree() => new[]
        {
            Line(2035, 12, 120),
            Line(2039, 40, 2066),
            Line(2040, -1, 2039, 2035),
        };

        private static Dictionary<uint, IMangosConditionLine> Originals(IEnumerable<AbstractMangosConditionLine> lines) =>
            lines.ToDictionary(l => l.ConditionEntry, l => (IMangosConditionLine)l);

        [Test]
        public void SharedChild_Changed_GetsNewEntry_AndIsKept()
        {
            var lines = SharedChildTree();
            var roots = MangosConditionTreeCodec.BuildTree(lines, factory);
            roots[0].Children.Single(c => c.OriginalEntry == 2035).Value1.Value = 121;

            var result = MangosConditionTreeCodec.Serialize(roots, 3000, new HashSet<uint> { 2035 }, Originals(lines));

            // the changed event is a new row; 2035 is left for its other users and must not be deleted
            Assert.IsFalse(result.Lines.Any(l => l.ConditionEntry == 2035));
            Assert.IsTrue(result.Lines.Any(l => l.ConditionType == 12 && l.Value1 == 121 && l.ConditionEntry >= 3000));
            // 2035 stays for its other users; the root moved to a new entry (a child must have a lower entry than its
            // parent) and the old root stays too - other tables may reference it
            CollectionAssert.AreEquivalent(new uint[] { 2035, 2040 }, result.KeepEntries);
            var root = result.Lines.Single(l => l.ConditionType == -1);
            Assert.Greater(root.ConditionEntry, result.Lines.Single(l => l.ConditionType == 12).ConditionEntry);
            Assert.AreEqual(root.ConditionEntry, result.RootEntries[0]);
        }

        [Test]
        public void SharedChild_Unchanged_KeepsItsEntry()
        {
            var lines = SharedChildTree();
            var roots = MangosConditionTreeCodec.BuildTree(lines, factory);
            roots[0].Children.Single(c => c.OriginalEntry == 2039).Value1.Value = 2067; // another child changes

            var result = MangosConditionTreeCodec.Serialize(roots, 3000, new HashSet<uint> { 2035 }, Originals(lines));

            Assert.IsTrue(result.Lines.Any(l => l.ConditionEntry == 2035 && l.Value1 == 120));
            Assert.IsEmpty(result.KeepEntries);
            // the unshared child is still edited in place, and so the root keeps its entry
            Assert.IsTrue(result.Lines.Any(l => l.ConditionEntry == 2039 && l.Value1 == 2067));
            Assert.AreEqual(2040u, result.RootEntries[0]);
        }

        [Test]
        public void ChangedRow_WhoseContentExistsElsewhere_ReusesThatEntry()
        {
            // event 121 already has a row (2036); `conditions` has a unique key on the content, inserting a second
            // one failed with "Duplicate entry '12-121-0-0-0-0'"
            var lines = SharedChildTree();
            var roots = MangosConditionTreeCodec.BuildTree(lines, factory);
            roots[0].Children.Single(c => c.OriginalEntry == 2035).Value1.Value = 121;
            var existing = new Dictionary<(int, uint, uint, uint, uint, uint), uint> { [(12, 121, 0, 0, 0, 0)] = 2036 };

            var result = MangosConditionTreeCodec.Serialize(roots, 3000, new HashSet<uint> { 2035 }, Originals(lines), existing);

            Assert.IsFalse(result.Lines.Any(l => l.ConditionType == 12), "no new event row");
            CollectionAssert.AreEquivalent(new uint[] { 2035 }, result.KeepEntries);
            var root = result.Lines.Single(l => l.ConditionType == -1);
            Assert.AreEqual(2040u, root.ConditionEntry, "2036 is below the root, the root keeps its entry");
            CollectionAssert.AreEquivalent(new uint[] { 2039, 2036 }, new[] { root.Value1, root.Value2 });
        }

        [Test]
        public void WholeTree_EqualToAnExistingCondition_ReusesIt()
        {
            var lines = SharedChildTree();
            var roots = MangosConditionTreeCodec.BuildTree(lines, factory);
            roots[0].Children.Single(c => c.OriginalEntry == 2035).Value1.Value = 121;
            var existing = new Dictionary<(int, uint, uint, uint, uint, uint), uint>
            {
                [(12, 121, 0, 0, 0, 0)] = 2036,
                [(-1, 2039, 2036, 0, 0, 0)] = 2500,
            };

            var result = MangosConditionTreeCodec.Serialize(roots, 3000, new HashSet<uint>(), Originals(lines), existing);

            Assert.AreEqual(2500u, result.RootEntries[0]);
            Assert.IsFalse(result.Lines.Any(l => l.ConditionType == -1 || l.ConditionType == 12));
        }

        [Test]
        public void Comment_OfAChangedNode_IsRegenerated_UnlessTheUserEditedIt()
        {
            var lines = SharedChildTree();
            lines[0].Comments = "Event ID 120 Active";
            lines[1].Comments = "WorldStateID: 2066 Event: 0";
            lines[2].Comments = "(WorldStateID: 2066 Event: 0 AND Event ID 120 Active)";
            var roots = MangosConditionTreeCodec.BuildTree(lines, factory);
            var ev = roots[0].Children.Single(c => c.OriginalEntry == 2035);
            var ws = roots[0].Children.Single(c => c.OriginalEntry == 2039);

            var unchanged = MangosConditionTreeCodec.Serialize(roots, 3000);
            CollectionAssert.AreEquivalent(lines.Select(l => l.Comments), unchanged.Lines.Select(l => l.Comments), "unchanged rows keep their comments");

            ev.Value1.Value = 121;
            ws.Comment.Value = "my note";
            var result = MangosConditionTreeCodec.Serialize(roots, 3000);
            Assert.AreNotEqual("Event ID 120 Active", result.Lines.Single(l => l.ConditionType == 12).Comments);
            Assert.AreEqual("my note", result.Lines.Single(l => l.ConditionType == 40).Comments);
            // the AND describes its children, one of them changed
            Assert.AreEqual("(my note AND " + result.Lines.Single(l => l.ConditionType == 12).Comments + ")",
                result.Lines.Single(l => l.ConditionType == -1).Comments);
        }

        [Test]
        public void KeptRoot_KeepsItsChildren()
        {
            // the root is the condition of other rows too (contextual edit): changing a child gets a new root, and
            // the old root keeps referencing BOTH old children - none of them may be deleted
            var lines = SharedChildTree();
            var roots = MangosConditionTreeCodec.BuildTree(lines, factory);
            roots[0].Children.Single(c => c.OriginalEntry == 2035).Value1.Value = 121;

            var result = MangosConditionTreeCodec.Serialize(roots, 3000, new HashSet<uint> { 2040 }, Originals(lines));

            CollectionAssert.IsSubsetOf(new uint[] { 2040, 2035 }, result.KeepEntries);
            Assert.AreNotEqual(2040u, result.RootEntries[0]);
            // 2039 is unchanged and used by the new root too: written again with the other lines, so not "kept"
            // (kept rows are left out of the DELETE - an INSERT of one would hit the duplicate key)
            Assert.IsTrue(result.Lines.Any(l => l.ConditionEntry == 2039));
            Assert.IsFalse(result.KeepEntries.Overlaps(result.Lines.Select(l => l.ConditionEntry)));
        }

        [Test]
        public void SharedChild_RemovedFromTheTree_IsKept()
        {
            // review finding: a removed node is never visited, its shared row was deleted under its other parents
            var lines = SharedChildTree();
            var roots = MangosConditionTreeCodec.BuildTree(lines, factory);
            roots[0].Children.Remove(roots[0].Children.Single(c => c.OriginalEntry == 2035));
            roots[0].Children.Add(factory.Create(8)); // AND needs two children

            var result = MangosConditionTreeCodec.Serialize(roots, 3000, new HashSet<uint> { 2035 }, Originals(lines));

            CollectionAssert.Contains(result.KeepEntries, 2035u);
        }

        [Test]
        public void SharedChild_ChangedToTheContentOfASibling_IsKept()
        {
            // review finding: the duplicate-content shortcut returned before the keep decision
            var lines = new[]
            {
                Line(77, 12, 121),
                Line(2035, 12, 120),
                Line(2040, -2, 77, 2035),
            };
            var roots = MangosConditionTreeCodec.BuildTree(lines, factory);
            roots[0].Children.Single(c => c.OriginalEntry == 2035).Value1.Value = 121;

            var result = MangosConditionTreeCodec.Serialize(roots, 3000, new HashSet<uint> { 2035 }, Originals(lines));

            CollectionAssert.Contains(result.KeepEntries, 2035u);
        }

        [Test]
        public void Root_ThatGetsAnotherEntry_IsKept()
        {
            // review finding: other tables (gossip_menu_option.condition_id) may use the root: switching it to an
            // existing row with the same content deleted the old root under them
            var lines = SharedChildTree();
            var roots = MangosConditionTreeCodec.BuildTree(lines, factory);
            roots[0].Children.Single(c => c.OriginalEntry == 2035).Value1.Value = 121;
            var existing = new Dictionary<(int, uint, uint, uint, uint, uint), uint>
            {
                [(12, 121, 0, 0, 0, 0)] = 2036,
                [(-1, 2039, 2036, 0, 0, 0)] = 2500,
            };

            var result = MangosConditionTreeCodec.Serialize(roots, 3000, new HashSet<uint>(), Originals(lines), existing);

            Assert.AreEqual(2500u, result.RootEntries[0]);
            CollectionAssert.Contains(result.KeepEntries, 2040u);
        }

        [Test]
        public void NewNode_WithTheContentOfAKeptRow_ReusesIt()
        {
            // review finding: kept rows stay in the database but were not in the content map - a new node with the
            // same content was INSERTed next to them (duplicate key on unique_conditions)
            var lines = SharedChildTree();
            var roots = MangosConditionTreeCodec.BuildTree(lines, factory);
            var root = roots[0];
            root.Children.Remove(root.Children.Single(c => c.OriginalEntry == 2035));
            var again = factory.Create(12);
            again.Value1.Value = 120;
            root.Children.Add(again);

            // the root is shared (contextual edit), so everything under it stays
            var result = MangosConditionTreeCodec.Serialize(roots, 3000, new HashSet<uint> { 2040 }, Originals(lines));

            Assert.IsFalse(result.Lines.Any(l => l.ConditionType == 12), "the kept row 2035 is reused");
            var written = result.Lines.Select(l => (l.ConditionType, l.Value1, l.Value2, l.Value3, l.Value4, l.Flags)).ToList();
            Assert.AreEqual(written.Count, written.Distinct().Count());
        }

        [Test]
        public void ReusedOutsideRow_IsReportedWithItsSubtree()
        {
            // review finding: a reused row was missing from the lines the editors reload the tree from
            var lines = SharedChildTree();
            var roots = MangosConditionTreeCodec.BuildTree(lines, factory);
            roots[0].Children.Single(c => c.OriginalEntry == 2035).Value1.Value = 121;
            var existing = new Dictionary<(int, uint, uint, uint, uint, uint), uint> { [(12, 121, 0, 0, 0, 0)] = 2036 };
            var outside = new Dictionary<uint, IMangosConditionLine> { [2036] = Line(2036, 12, 121) };

            var result = MangosConditionTreeCodec.Serialize(roots, 3000, new HashSet<uint> { 2035 }, Originals(lines), existing, outside);

            CollectionAssert.AreEquivalent(new uint[] { 2036 }, result.ReusedLines.Select(l => l.ConditionEntry));
            var tree = MangosConditionTreeCodec.BuildTree(result.TreeLines.ToList<IMangosConditionLine>(), factory);
            Assert.AreEqual(1, tree.Count);
            Assert.IsTrue(tree[0].Children.Any(c => c.ConditionType == 12 && c.Value1.Value == 121));
        }

        [Test]
        public void MovedRoot_KeepsItsWholeOldTree_AndItsContentIsReused()
        {
            // second review: a root that has to move keeps its old row - but its subtree was still edited in place
            // (changing what the kept root means) and a fresh node with a kept row's content was INSERTed again
            var lines = new[]
            {
                Line(10, 12, 120),           // a "X"
                Line(11, 40, 2066),          // b "Y"
                Line(12, -1, 10, 11),        // R
            };
            var roots = MangosConditionTreeCodec.BuildTree(lines, factory);
            var r = roots[0];
            r.Children.Single(c => c.OriginalEntry == 11).Value2.Value = 1;     // b edited
            r.Children.Remove(r.Children.Single(c => c.OriginalEntry == 10));    // a removed...
            var fresh = factory.Create(12);
            fresh.Value1.Value = 120;                                             // ...and added again as a new node
            r.Children.Add(fresh);

            var result = MangosConditionTreeCodec.Serialize(roots, 3000, new HashSet<uint>(), Originals(lines));

            Assert.AreNotEqual(12u, result.RootEntries[0], "the root moved above its new child");
            CollectionAssert.IsSubsetOf(new uint[] { 10, 11, 12 }, result.KeepEntries, "the old root keeps its whole tree");
            Assert.IsFalse(result.Lines.Any(l => l.ConditionEntry == 11), "b is copied, not edited in place");
            Assert.IsFalse(result.Lines.Any(l => l.ConditionType == 12), "the fresh \"X\" reuses the kept row 10");
        }

        [Test]
        public void NoSharingInformation_EditsInPlace_AsBefore()
        {
            var lines = SharedChildTree();
            var roots = MangosConditionTreeCodec.BuildTree(lines, factory);
            roots[0].Children.Single(c => c.OriginalEntry == 2035).Value1.Value = 121;

            var result = MangosConditionTreeCodec.Serialize(roots, 3000);

            Assert.IsTrue(result.Lines.Any(l => l.ConditionEntry == 2035 && l.Value1 == 121));
            Assert.IsEmpty(result.KeepEntries);
        }

        [Test]
        public void NestedLogical_Roundtrips()
        {
            // AND(OR(quest 1, quest 2), NOT(aura 3))
            var lines = new[]
            {
                Line(1, 8, 100),
                Line(2, 8, 200),
                Line(3, 1, 300, 0),
                Line(4, -2, 1, 2),
                Line(5, -3, 3),
                Line(6, -1, 4, 5),
            };
            var roots = MangosConditionTreeCodec.BuildTree(lines, factory);
            Assert.AreEqual(1, roots.Count);
            var and = roots[0];
            Assert.AreEqual(-1, and.ConditionType);
            Assert.AreEqual(2, and.Children.Count);
            var or = and.Children[0];
            var not = and.Children[1];
            Assert.AreEqual(-2, or.ConditionType);
            Assert.AreEqual(2, or.Children.Count);
            Assert.AreEqual(-3, not.ConditionType);
            Assert.AreEqual(1, not.Children.Count);
            Assert.AreEqual(1, not.Children[0].ConditionType);

            var result = MangosConditionTreeCodec.Serialize(roots, 7);
            Assert.AreEqual(6, result.Lines.Count);
            // unchanged tree keeps all entries
            CollectionAssert.AreEquivalent(new uint[] { 1, 2, 3, 4, 5, 6 }, result.Lines.Select(l => l.ConditionEntry));
            var rootLine = result.Lines.Single(l => l.ConditionEntry == 6);
            Assert.AreEqual(4u, rootLine.Value1);
            Assert.AreEqual(5u, rootLine.Value2);
            // children serialized before parents
            foreach (var l in result.Lines)
                foreach (var r in MangosConditionTreeCodec.ChildRefs(l))
                    Assert.Less(r, l.ConditionEntry);
        }

        [Test]
        public void NewNodes_GetIdsAboveFirstFree_ChildrenBelowParents()
        {
            var and = factory.Create(-1);
            var leaf1 = factory.Create(8);
            leaf1.Value1.Value = 100;
            var leaf2 = factory.Create(8);
            leaf2.Value1.Value = 200;
            and.Children.Add(leaf1);
            and.Children.Add(leaf2);

            var result = MangosConditionTreeCodec.Serialize(new[] { and }, 50);
            Assert.AreEqual(3, result.Lines.Count);
            Assert.IsTrue(result.Lines.All(l => l.ConditionEntry >= 50));
            var parent = result.Lines.Single(l => l.ConditionType == -1);
            Assert.Greater(parent.ConditionEntry, parent.Value1);
            Assert.Greater(parent.ConditionEntry, parent.Value2);
        }

        [Test]
        public void OrderingViolation_ReassignsParent()
        {
            // an old NOT (entry 5) gets an old child with a HIGHER entry (20): parent must be reassigned
            var not = factory.Create(Line(5, -3));
            var leaf = factory.Create(Line(20, 8, 100));
            not.Children.Add(leaf);

            var result = MangosConditionTreeCodec.Serialize(new[] { not }, 21);
            var parent = result.Lines.Single(l => l.ConditionType == -3);
            Assert.AreEqual(20u, result.Lines.Single(l => l.ConditionType == 8).ConditionEntry);
            Assert.GreaterOrEqual(parent.ConditionEntry, 21);
            Assert.AreEqual(20u, parent.Value1);
            Assert.AreEqual(parent.ConditionEntry, result.RootEntries[0]);
        }

        [Test]
        public void IdenticalContent_DedupesToOneEntry()
        {
            var a = factory.Create(8);
            a.Value1.Value = 100;
            var b = factory.Create(8);
            b.Value1.Value = 100;
            var and = factory.Create(-1);
            and.Children.Add(a);
            and.Children.Add(b);

            var result = MangosConditionTreeCodec.Serialize(new[] { and }, 1);
            // both identical leaves collapse into one row (unique key on type+values+flags)
            Assert.AreEqual(2, result.Lines.Count);
            var parent = result.Lines.Single(l => l.ConditionType == -1);
            Assert.AreEqual(parent.Value1, parent.Value2);
        }

        [Test]
        public void Validation_ChecksChildCounts()
        {
            var not = factory.Create(-3); // 0 children, needs exactly 1
            var and = factory.Create(-1); // 0 children, needs 2-4
            var leaf = factory.Create(8);

            Assert.AreEqual(1, MangosConditionTreeCodec.Validate(new[] { not }).Count);
            Assert.AreEqual(1, MangosConditionTreeCodec.Validate(new[] { and }).Count);
            Assert.AreEqual(0, MangosConditionTreeCodec.Validate(new[] { leaf }).Count);

            var okNot = factory.Create(-3);
            okNot.Children.Add(factory.Create(8));
            Assert.AreEqual(0, MangosConditionTreeCodec.Validate(new[] { okNot }).Count);
        }

        [Test]
        public void MissingReference_BecomesPlaceholder()
        {
            var roots = MangosConditionTreeCodec.BuildTree(new[] { Line(5, -3, 3) }, factory);
            Assert.AreEqual(1, roots.Count);
            Assert.AreEqual(1, roots[0].Children.Count);
            Assert.AreEqual(3u, roots[0].Children[0].OriginalEntry);
        }

        [Test]
        public void MultipleRoots_AllReturned()
        {
            var roots = MangosConditionTreeCodec.BuildTree(new[] { Line(1, 8, 100), Line(2, 8, 200) }, factory);
            Assert.AreEqual(2, roots.Count);
            var result = MangosConditionTreeCodec.Serialize(roots, 3);
            Assert.AreEqual(new List<uint> { 1, 2 }, result.RootEntries);
        }

        [Test]
        public void LogicalTypes_ComeFromJson()
        {
            var and = factory.Create(-1);
            Assert.IsTrue(and.IsLogical);
            Assert.AreEqual(2, and.MinChildren);
            Assert.AreEqual(4, and.MaxChildren);
            var not = factory.Create(-3);
            Assert.AreEqual(1, not.MinChildren);
            Assert.AreEqual(1, not.MaxChildren);
            var leaf = factory.Create(8);
            Assert.IsFalse(leaf.IsLogical);
        }
    }
}
