using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Mcp;

namespace WDE.PacketViewer.Test.Mcp;

public class SqlDumpBlockTests
{
    private static string? Only(string sql, params long[] ids) => SqlDumpBlock.Split(sql).Single().Of(new HashSet<long>(ids))?.Sql;

    [Test]
    public void BlankLinesSeparateAndCommentsAreTheTitleOfTheNext()
    {
        var blocks = SqlDumpBlock.Split("-- Old MacDonald\n\nDELETE FROM `creature_text` WHERE `CreatureID` = 10;\r\nINSERT INTO `creature_text` (`CreatureID`, `GroupID`) VALUES\n(10, 0);\n\n\nUPDATE `a` SET `b` = 5 WHERE `c` = 20;");

        Assert.That(blocks.Select(b => b.Title), Is.EqualTo(new[] { "Old MacDonald", "UPDATE `a` SET `b` = 5 WHERE `c` = 20;" }));
        Assert.That(blocks[0].Ids, Is.EquivalentTo(new long[] { 10 }));
        Assert.That(blocks[1].Ids, Is.EquivalentTo(new long[] { 20 }), "a new value is no id");
        Assert.That(blocks[0].Sql, Does.StartWith("-- Old MacDonald\nDELETE"));
    }

    [Test]
    public void OnlyTheRowsOfTheIdsAreLeft()
    {
        const string sql = "INSERT INTO `gossip_menu` (`MenuID`, `TextID`) VALUES\n(1, 100), -- first; one\n(2, 200),\n(3, 300); -- last";

        Assert.That(Only(sql, 1, 2), Is.EqualTo("INSERT INTO `gossip_menu` (`MenuID`, `TextID`) VALUES\n(1, 100), -- first; one\n(2, 200);"));
        Assert.That(Only(sql, 3), Is.EqualTo("INSERT INTO `gossip_menu` (`MenuID`, `TextID`) VALUES\n(3, 300); -- last"));
        Assert.That(Only(sql, 100), Is.Null, "not the first value");
    }

    [Test]
    public void ADeleteStaysWithItsInsert()
    {
        // the row begins with the creature, the id is the menu
        const string sql = "DELETE FROM `creature_template_gossip` WHERE `CreatureID` = 963 AND `MenuID` = 1631;\nINSERT INTO `creature_template_gossip` (`CreatureID`, `MenuID`) VALUES (963, 1631);";

        Assert.That(Only(sql, 1631), Is.EqualTo(sql));
        Assert.That(Only(sql, 963), Is.EqualTo(sql));
        Assert.That(Only(sql, 5), Is.Null);
    }

    [Test]
    public void TheRowsOfSeveralDeletesAreNotOfTheLastOne()
    {
        const string sql = "DELETE FROM `gossip_menu` WHERE `MenuID` = 1;\nDELETE FROM `gossip_menu` WHERE `MenuID` = 2;\nINSERT INTO `gossip_menu` (`MenuID`, `TextID`) VALUES\n(1, 100),\n(2, 200);";

        Assert.That(Only(sql, 1), Is.EqualTo("DELETE FROM `gossip_menu` WHERE `MenuID` = 1;\nINSERT INTO `gossip_menu` (`MenuID`, `TextID`) VALUES\n(1, 100);"));
    }

    [Test]
    public void ConditionsAreOfTheirSource()
    {
        // the rows begin with the type of the source
        const string sql = "DELETE FROM `conditions` WHERE `SourceTypeOrReferenceId` = 13 AND `SourceEntry` = 5000;\nINSERT INTO `conditions` (`SourceTypeOrReferenceId`, `SourceEntry`) VALUES\n(13, 5000),\n(13, 5000);";

        Assert.That(Only(sql, 5000), Is.EqualTo(sql));
    }

    [Test]
    public void ACommentAloneIsNothing() =>
        Assert.That(Only("-- menu 7\nUPDATE `a` SET `b` = 1 WHERE `c` = 7;\nUPDATE `a` SET `b` = 1 WHERE `c` = 8;", 1), Is.Null);
}
