using System;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.MapRenderer.Utils;

namespace WDE.MapSpawns.Test;

public class CreatureModelTests
{
    private class Template : AbstractCreatureTemplate, ICreatureTemplate
    {
        public (uint Model, float Probability, float Scale)[] Models = Array.Empty<(uint, float, float)>();
        int ICreatureTemplate.ModelsCount => Models.Length;
        uint ICreatureTemplate.GetModel(int index) => Models[index].Model;
        float ICreatureTemplate.GetModelProbability(int index) => Models[index].Probability;
        float ICreatureTemplate.GetModelScale(int index) => Models[index].Scale;
    }

    private static ICreatureTemplate Create(float scale, params (uint, float, float)[] models) => new Template { Scale = scale, Models = models };

    [Test]
    public void ModelIsPickedByItsProbability()
    {
        var template = Create(1, (1, 0, 1), (0, 50, 1), (2, 30, 1), (3, 10, 1));
        Assert.That(template.PickModel(0), Is.EqualTo(2));
        Assert.That(template.PickModel(0.74f), Is.EqualTo(2));
        Assert.That(template.PickModel(0.76f), Is.EqualTo(3));
        Assert.That(template.PickModel(1), Is.EqualTo(3));
    }

    [Test]
    public void WithoutProbabilitiesAnyModelIsPicked()
    {
        var template = Create(1, (1, 0, 1), (0, 0, 1), (2, 0, 1));
        Assert.That(template.PickModel(0.4f), Is.EqualTo(1));
        Assert.That(template.PickModel(0.6f), Is.EqualTo(2));
        Assert.That(Create(1).PickModel(0.5f), Is.EqualTo(0));
    }

    [Test]
    public void ScaleOfTheModelIsOnTopOfTheOneOfTheCreature()
    {
        var template = Create(2, (1, 1, 1.5f), (2, 1, 0));
        Assert.That(template.GetScale(1), Is.EqualTo(3));
        Assert.That(template.GetScale(2), Is.EqualTo(2));
        Assert.That(template.GetScale(7), Is.EqualTo(2));
        Assert.That(Create(0, (1, 1, 1)).GetScale(1), Is.EqualTo(1));
    }
}
