using NUnit.Framework;
using WDE.Mcp.Tools.Sql;

namespace WDE.Mcp.Test;

[TestFixture]
public class SqlReadOnlyGuardTests
{
    [TestCase("SELECT * FROM creature_template WHERE entry = 448")]
    [TestCase("  select 1;")]
    [TestCase("SELECT 1;;")]
    [TestCase("SELECT 'a;b' AS t, `x;y` FROM t")]
    [TestCase("SELECT \"it's; fine\" AS t")]
    [TestCase("SELECT 1 -- ; DELETE FROM t\n")]
    [TestCase("SELECT 1 # ; DELETE FROM t")]
    [TestCase("SELECT 1 /* ; DELETE FROM t */")]
    [TestCase("SELECT REPLACE(name, 'a', 'b'), INSERT(name, 1, 1, 'x') FROM creature_template")]
    [TestCase("SELECT entry INTO @x FROM creature_template LIMIT 1")]
    [TestCase("SHOW TABLES")]
    [TestCase("DESCRIBE creature")]
    [TestCase("EXPLAIN SELECT * FROM creature")]
    [TestCase("WITH a AS (SELECT 1 AS v) SELECT * FROM a")]
    [TestCase("WITH a AS (SELECT 1 AS v), b AS (SELECT v FROM a) SELECT * FROM b")]
    [TestCase("SELECT `update`, `delete` FROM t")]
    public void Allowed(string query)
    {
        Assert.IsNull(SqlReadOnlyGuard.Check(query), query);
    }

    [TestCase("SELECT 1; INSERT INTO t VALUES (1)")]
    [TestCase("SELECT 1; DELETE FROM t")]
    [TestCase("(SELECT 1); DROP TABLE t")]
    [TestCase("SELECT 1 /*!; DELETE FROM t */")]
    [TestCase("SELECT * FROM t INTO OUTFILE '/tmp/x'")]
    [TestCase("SELECT * FROM t INTO DUMPFILE '/tmp/x'")]
    [TestCase("WITH a AS (SELECT 1) DELETE FROM t")]
    [TestCase("WITH a AS (SELECT 1) UPDATE t SET v = 1")]
    [TestCase("EXPLAIN ANALYZE DELETE FROM t")]
    [TestCase("DELETE FROM t")]
    [TestCase("UPDATE t SET v = 1")]
    [TestCase("")]
    [TestCase("   ")]
    public void Refused(string query)
    {
        Assert.IsNotNull(SqlReadOnlyGuard.Check(query), query);
    }
}
