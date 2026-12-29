using NUnit.Framework;
using WDE.PacketViewer.Extraction;

namespace WDE.PacketViewer.Test.Extraction;

public class ModelSizeTests
{
    [Test]
    public void TheScaleOfTheCreatureIsTakenOut()
    {
        Assert.That(ModelSize.Of(0.612f, 3, 2), Is.EqualTo(new ModelSize(0.306f, 1.5f)));
        Assert.That(ModelSize.Of(null, 1.5f, 1), Is.EqualTo(new ModelSize(null, 1.5f)));
        Assert.That(ModelSize.Of(0.3f, 0, 1), Is.Null);
        Assert.That(ModelSize.Of(0.3f, 1.5f, 0), Is.Null);
    }

    [Test]
    public void ARoundedScaleIsNoDifference()
    {
        Assert.That(new ModelSize(0.306f, 1.5f).IsLike(new ModelSize(0.3065f, 1.51f)), Is.True);
        Assert.That(new ModelSize(0.306f, 1.5f).IsLike(new ModelSize(1, 1.5f)), Is.False);
        Assert.That(new ModelSize(null, 1.5f).IsLike(new ModelSize(1, 1.5f)), Is.True);
        Assert.That(new ModelSize(0.306f, 1.5f).IsLike(new ModelSize(0, 0)), Is.False);
    }

    [Test]
    public void MostHaveToHaveTheSame()
    {
        ModelSize usual = new(0.3f, 1.5f), other = new(0.6f, 3);
        Assert.That(ModelSize.Usual([usual, usual, usual, other]), Is.EqualTo(usual));
        Assert.That(ModelSize.Usual([usual, other]), Is.Null);
        Assert.That(ModelSize.Usual([]), Is.Null);
    }
}
