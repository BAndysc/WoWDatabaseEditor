using System.Collections.Generic;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.MapSpawns.Models;

namespace WDE.MapSpawns.Test;

public class SpawnChoicesTests
{
    private const uint Adept = 8546, Shadowmage = 8550, WithoutTemplate = 1;
    private static readonly SpawnCandidate[] Both = [new(Adept, "Adept"), new(Shadowmage, "Shadowmage")];
    private static readonly Dictionary<uint, string> Names = new() { [Adept] = "Adept", [Shadowmage] = "Shadowmage" };

    private static PendingCreatureData Spawn(uint guid, uint entry) => new() { Guid = guid, Entry = entry };

    private static SpawnChoices Choices(PendingCreatureData spawn, params uint[] entries) =>
        new(System.Array.ConvertAll(entries, entry => new SpawnChoice<ICreature>(spawn, entry)), [], entry => Names.GetValueOrDefault(entry), _ => null);

    [Test]
    public void ARowWithoutAnEntryShowsTheFirstOfItsCreatures()
    {
        var row = Spawn(5, 0);
        var choices = Choices(row, Adept, Shadowmage);
        var shown = choices.Shown(row);

        Assert.That(shown.Entry, Is.EqualTo(Adept));
        Assert.That((shown as ChosenCreature)?.Spawn.Entry, Is.Zero, "the row stays as it is");
        Assert.That(choices.CandidatesOf(row), Is.EqualTo(Both));
        Assert.That(choices.CandidatesOf(shown), Is.EqualTo(Both), "the shown one is no entry of the row");
    }

    [Test]
    public void ThePickedOneIsShown()
    {
        var row = Spawn(5, 0);
        var choices = Choices(row, Adept, Shadowmage);
        choices.Pick(new SpawnRef(true, 5), Shadowmage);
        Assert.That(choices.Shown(row).Entry, Is.EqualTo(Shadowmage));
        choices.Pick(new SpawnRef(true, 5), 7);
        Assert.That(choices.Shown(row).Entry, Is.EqualTo(Adept), "not one of them");
    }

    [Test]
    public void OthersCanComeBesidesTheEntryOfTheRow()
    {
        var row = Spawn(5, Adept);
        var choices = Choices(row, Shadowmage);
        Assert.That(choices.Shown(row), Is.SameAs(row));
        Assert.That(choices.CandidatesOf(row), Is.EqualTo(Both));
    }

    [Test]
    public void ACreatureWithoutATemplateIsNotShown()
    {
        var row = Spawn(5, 0);
        Assert.That(Choices(row, WithoutTemplate, Shadowmage).Shown(row).Entry, Is.EqualTo(Shadowmage));
    }

    [Test]
    public void AUsualSpawnHasNothingToChoose()
    {
        var row = Spawn(6, Adept);
        var choices = Choices(Spawn(5, 0), Shadowmage);
        Assert.That(choices.Shown(row), Is.SameAs(row));
        Assert.That(choices.CandidatesOf(row), Is.Empty);
    }
}
