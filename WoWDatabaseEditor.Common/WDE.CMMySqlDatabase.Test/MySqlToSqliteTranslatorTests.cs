using System;
using System.Linq;
using NUnit.Framework;
using WDE.CMMySqlDatabase.Sqlite;

namespace WDE.CMMySqlDatabase.Test;

public class MySqlToSqliteTranslatorTests
{
    private static string One(string sql) => MySqlToSqliteTranslator.Translate(sql).Single().Sql;

    [TestCase("SELECT * FROM `creature` WHERE `guid` = 5;")]
    [TestCase("DELETE FROM `creature` WHERE (`id` = 1) AND (`map` IN (0, 1))")]
    [TestCase("UPDATE `creature_template` SET `UnitFlags` = `UnitFlags` | 2, `Scale` = 1.5e-3 WHERE `Entry` = 0x1F")]
    [TestCase("REPLACE INTO `a` (`b`) VALUES (-1)")]
    public void CommonQueriesStayTheSame(string sql) => Assert.AreEqual(sql.TrimEnd(';'), One(sql));

    [TestCase(@"SELECT 'it\'s'", "SELECT 'it''s'")]
    [TestCase("SELECT 'it''s'", "SELECT 'it''s'")]
    [TestCase("SELECT \"say \\\"hi\\\" it's\"", "SELECT 'say \"hi\" it''s'")]
    [TestCase(@"SELECT 'a\\b\nc'", "SELECT 'a\\b\nc'")]
    [TestCase("SELECT 'a;b -- c /* d'", "SELECT 'a;b -- c /* d'")]
    [TestCase(@"SELECT 1 WHERE a LIKE '%50\%%'", @"SELECT 1 WHERE a LIKE '%50\%%' ESCAPE '\'")]
    public void Texts(string sql, string expected) => Assert.AreEqual(expected, One(sql));

    [Test]
    public void TextWhichIsNotClosedIsAnError() => Assert.Throws<FormatException>(() => MySqlToSqliteTranslator.Translate("SELECT 'abc"));

    [TestCase("INSERT IGNORE INTO `a` VALUES (1)", "INSERT OR IGNORE INTO `a` VALUES (1)")]
    [TestCase("INSERT INTO `a` (`b`, `c`) VALUES (1, 2) ON DUPLICATE KEY UPDATE `c` = VALUES(`c`)", "INSERT INTO `a` (`b`, `c`) VALUES (1, 2) ON CONFLICT DO UPDATE SET `c` = excluded.`c`")]
    [TestCase("SELECT a&&b||c", "SELECT a AND b OR c")]
    [TestCase("SELECT a / 2 DIV 3", "SELECT a * 1.0 / 2 / 3")]
    [TestCase("SELECT 5--3", "SELECT 5- -3")]
    [TestCase("TRUNCATE TABLE `a`", "DELETE FROM `a`")]
    public void Dialect(string sql, string expected) => Assert.AreEqual(expected, One(sql));

    [Test]
    public void CommentsAndTransactionsAreSkipped()
    {
        var statements = MySqlToSqliteTranslator.Translate("""
            -- a comment; with a semicolon
            SET NAMES utf8;
            START TRANSACTION;
            # another
            DELETE FROM `a`; -- why
            /* INSERT INTO `a` VALUES (1); */
            COMMIT;
            """);
        CollectionAssert.AreEqual(new[] { "DELETE FROM `a`" }, statements.Select(s => s.Sql));
        Assert.Throws<NotSupportedException>(() => MySqlToSqliteTranslator.Translate("DELETE FROM `a`; ROLLBACK;"));
    }

    [Test]
    public void SessionVariables()
    {
        var statements = MySqlToSqliteTranslator.Translate("SET @GUID := (SELECT MAX(`guid`) FROM `creature`), @b = 2; SELECT @c := 1; INSERT INTO `a` VALUES (@guid + 1, @b)");
        CollectionAssert.AreEqual(new[] { "SELECT (SELECT MAX(`guid`) FROM `creature`)", "SELECT 2", "SELECT 1", "INSERT INTO `a` VALUES (@guid + 1, @b)" }, statements.Select(s => s.Sql));
        CollectionAssert.AreEqual(new[] { "@guid", "@b", "@c", null }, statements.Select(s => s.AssignedVariable));
        CollectionAssert.AreEqual(new[] { "@guid", "@b" }, statements[3].Variables);
    }
}
