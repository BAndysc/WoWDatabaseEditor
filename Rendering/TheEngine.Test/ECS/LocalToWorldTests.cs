using System;
using System.Numerics;
using NUnit.Framework;
using TheEngine.Components;

namespace TheEngine.Test.ECS;

public class LocalToWorldTests
{
    [Test]
    public void InverseFollowsEveryChange()
    {
        var transform = LocalToWorld.Identity;
        transform.Position = new Vector3(10, 20, 30);
        AssertInverse(in transform);
        transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.6f);
        AssertInverse(in transform);
        transform.Scale = new Vector3(2);
        AssertInverse(in transform);
        transform.Matrix = Matrix4x4.CreateTranslation(1, 2, 3);
        AssertInverse(in transform);
    }

    private static void AssertInverse(in LocalToWorld transform)
    {
        var product = transform.Matrix * transform.Inverse;
        for (int row = 0; row < 4; ++row)
            for (int column = 0; column < 4; ++column)
                Assert.That(product[row, column], Is.EqualTo(row == column ? 1 : 0).Within(0.0001f));
    }
}
