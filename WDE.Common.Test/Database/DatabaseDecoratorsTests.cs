using System;
using System.Linq;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.MySqlDatabaseCommon.Database.World;

namespace WDE.Common.Test.Database;

public class DatabaseDecoratorsTests
{
    /// <summary>A method with a default body which a decorator does not forward compiles fine, but the default (nothing, or
    /// everything loaded from the database) is used instead of what the provider of the core does.</summary>
    [TestCase(typeof(CachedDatabaseProvider))]
    [TestCase(typeof(WorldDatabaseDecorator))]
    public void DecoratorsForwardAlsoTheMethodsWithADefault(Type decorator)
    {
        var map = decorator.GetInterfaceMap(typeof(IDatabaseProvider));
        var forgotten = map.InterfaceMethods.Zip(map.TargetMethods).Where(m => m.Second?.DeclaringType is not { IsInterface: false }).Select(m => m.First.Name);
        Assert.That(forgotten, Is.Empty);
    }
}
