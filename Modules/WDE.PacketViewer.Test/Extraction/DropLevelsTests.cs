using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Test.Extraction;

public class DropLevelsTests
{
    [TestCase(1, 72, true, Description = "far away")]
    [TestCase(1, 50, false, Description = "one row can be a mistake")]
    [TestCase(5, 50, true)]
    [TestCase(5, 45, false)]
    public void OnlyHigherCreaturesDropIt(int sources, int levelOfSources, bool isOnlyOfHigher)
    {
        var database = Substitute.For<ICachedDatabaseProvider>();
        List<ICreatureTemplate> templates = [];
        for (uint id = 1; id <= sources; ++id)
        {
            var template = Substitute.For<ICreatureTemplate>();
            template.MaxLevel.Returns((short)levelOfSources);
            template.LootCount.Returns(1);
            template.GetLootId(0).Returns(id);
            templates.Add(template);
        }
        database.GetCachedCreatureTemplates().Returns(templates);
        var drop = new UsualDrop(1, sources, 50, null, false, [.. Enumerable.Range(1, sources).Select(id => (uint)id)]);
        Assert.That(new DropLevels(database).IsOnlyOfHigher(drop, 45), Is.EqualTo(isOnlyOfHigher));
    }
}
