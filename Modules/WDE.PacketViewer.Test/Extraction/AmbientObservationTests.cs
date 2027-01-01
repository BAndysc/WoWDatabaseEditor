using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class AmbientObservationTests
{
    private static AmbientObservation Said(params string[] lines)
    {
        var seen = new AmbientObservation();
        string? before = null;
        foreach (var line in lines)
        {
            seen.Count++;
            seen.AddLine(new SniffEvent { Type = SniffEventType.Chat, Text = line }, before);
            before = line;
        }
        return seen;
    }

    [TestCase("d e f", 2)]
    [TestCase("d e a", 0, Description = "they share a line")]
    [TestCase("d e", 0, Description = "too few lines to tell")]
    public void CreaturesWithLinesOfTheirOwn(string lines, int units)
    {
        var seen = new AmbientObservation();
        foreach (var (guid, said) in new[] { ("1", "a b c"), ("2", lines) })
            foreach (var line in said.Split(' '))
                seen.AddLine(new SniffEvent { Type = SniffEventType.Chat, Guid = guid, Text = line }, null);
        Assert.That(seen.UnitsWithOwnLines(), Has.Count.EqualTo(units));
    }

    [TestCase("a b c a", true, true)]
    [TestCase("a a a b", true, false, Description = "the closest one was gone once")]
    [TestCase("a b c a", false, false, Description = "it walks, so another one is the closest")]
    public void WhoStandsAndChangesTheTargetTakesAny(string targets, bool stands, bool takesAny)
    {
        var seen = new AmbientObservation();
        foreach (var target in targets.Split(' '))
            seen.AddTarget("caster", target, 42126);
        Assert.That(seen.TakesAnyTarget(_ => stands), Is.EqualTo(takesAny));
    }

    [TestCase(2, true, Description = "a timer which was interrupted")]
    [TestCase(15, false)]
    public void ATimerCanBeInterrupted(int interrupted, bool isTimer)
    {
        var seen = new AmbientObservation();
        seen.Intervals.AddRange(Enumerable.Range(0, 30).Select(i => 4800 + i % 4 * 1200));
        seen.Intervals.AddRange(Enumerable.Repeat(660000, interrupted));
        Assert.That(seen.RegularPauses, Is.EqualTo(isTimer ? new TimeRange(4800, 8400) : (TimeRange?)null));
        Assert.That(seen.IsNoTimerOfEmotes, Is.EqualTo(!isTimer));
    }

    [TestCase(30_400, 30_900, true)]
    [TestCase(1100, 1300, false, Description = "the server renews it")]
    [TestCase(30_400, 95_000, false, Description = "it came again after something took it away")]
    public void ATimerCanShowAnEndlessAuraAgain(int pause, int otherPause, bool isShownAgain)
    {
        var seen = new AmbientObservation();
        seen.Intervals.AddRange([pause, pause, otherPause, pause, pause]);
        Assert.That(seen.IsShownAgain, Is.EqualTo(isShownAgain));
    }

    [TestCase(9700, 9700, Description = "nearly as long as the others: the timer can be so short")]
    [TestCase(3000, 10800, Description = "something else made it")]
    public void OneShortPauseIsOfTheTimer(int shortest, int expected)
    {
        var seen = new AmbientObservation();
        seen.Intervals.AddRange([shortest, .. Enumerable.Range(0, 40).Select(i => 10800 + i % 3 * 1200), 131000]);
        Assert.That(seen.RegularPauses, Is.EqualTo(new TimeRange(expected, 13200)));
    }

    [TestCase(10, 0, 7, true)]
    [TestCase(10, 0, 5, false)]
    [TestCase(10, 5, 3, true, Description = "the ones on itself kill nobody")]
    [TestCase(2, 0, 2, false, Description = "too few")]
    public void MostTargetsDieAfterIt(int casts, int onSelf, int died, bool kills) =>
        Assert.That(new AmbientObservation { Count = casts, OnSelf = onSelf, TargetsDied = died }.KillsTarget, Is.EqualTo(kills));

    [TestCase(1, 1, 7300, true)]
    [TestCase(1, 1, 5000, false, Description = "it only waited a little longer by chance")]
    [TestCase(9, 1, 7300, false, Description = "one of many was held up")]
    public void SomeCreaturesHaveAnotherTimer(int fast, int slow, int slowMs, bool areDifferent)
    {
        var seen = new AmbientObservation();
        for (int unit = 0; unit < fast + slow; ++unit)
            for (int i = 0; i < 12; ++i)
                seen.AddPause($"unit {unit}", (unit < fast ? 4800 : slowMs) + i % 3 * 1200);
        Assert.That(seen.FindDifferentTimers()?.Slow.Count, Is.EqualTo(areDifferent ? slow : null));
    }

    [TestCase(6000, true, Description = "until the next cast")]
    [TestCase(2000, false, Description = "something took it away")]
    public void ACastCanReplaceTheAuraOfTheLastOne(int kept, bool replaces)
    {
        var seen = new AmbientObservation();
        seen.Intervals.AddRange([6000, 6050, 6020]);
        seen.AuraKept.AddRange([kept, kept + 50]);
        Assert.That(seen.ReplacesItsAura, Is.EqualTo(replaces));
    }

    [Test]
    public void RandomLinesAreNoScene() => Assert.That(Said("a", "b", "a", "c", "c", "b", "c", "a", "a", "b").IsScene, Is.False);

    [Test]
    public void OneRepeatedLineIsNoScene() => Assert.That(Said("a", "a", "a", "a").IsScene, Is.False);

    [Test]
    public void LinesInTheSameOrderAreAScene() => Assert.That(Said("a", "b", "c", "a", "b", "c", "a", "b", "c").IsScene);

    [Test]
    public void LinesSaidOnceAreAScene() => Assert.That(Said("a", "b", "c", "d").IsScene);

    [Test]
    public void LinesWithAnswersAreAScene()
    {
        var seen = Said("a", "b", "a", "a", "b");
        seen.InTalk = 3;
        Assert.That(seen.IsScene);
        Assert.That(seen.Lines.Values.Sum(l => l.Count), Is.EqualTo(5));
    }

    [Test]
    public void ASpellWithTheSamePauseFollowsTheFirstOfTheChain()
    {
        var record = new AmbientRecord { Entry = 7 };
        foreach (var spell in new uint[] { 1, 2, 3, 4 })
            record.Actions[AmbientKey.Of(spell)] = new AmbientObservation { Count = 4 };
        record.Pauses[(1, AmbientKey.Of(2))] = [4500, 4600, 4550, 4500];
        record.Pauses[(1, AmbientKey.Of(3))] = [5000, 5100, 5050, 5000];
        record.Pauses[(2, AmbientKey.Of(3))] = [500, 500, 500, 500];
        record.Pauses[(1, AmbientKey.Of(4))] = [500, 3000, 9000, 700];
        Assert.That(record.Follows.OrderBy(f => f.Key.Spell).Select(f => (f.Key.Spell, f.Value.First, f.Value.DelayMs)), Is.EqualTo(new[] { (2u, 1u, 4550), (3u, 1u, 5050) }));
    }

    [TestCase(30000, new[] { 4400, 4800, 4900, 5300, 9000, 4900 }, true)]
    [TestCase(30000, new[] { 1000, 4800, 9900, 7000, 9000, 3000 }, false, Description = "at any time")]
    [TestCase(5000, new[] { 4400, 4800, 4900, 5300, 9000, 4900 }, false, Description = "the first one is cast all the time")]
    public void WhatMostlyComesAfterASpellIsAStep(int betweenTheFirst, int[] pauses, bool isStep)
    {
        var record = new AmbientRecord { Entry = 7 };
        record.Actions[AmbientKey.Of(1)] = new AmbientObservation { Count = 20 };
        record.Actions[AmbientKey.Of(1)].Intervals.AddRange(Enumerable.Repeat(betweenTheFirst, 10));
        record.Actions[AmbientKey.Of(2)] = new AmbientObservation { Count = pauses.Length };
        record.Pauses[(1, AmbientKey.Of(2))] = [.. pauses];
        Assert.That(record.StepAfter(AmbientKey.Of(2)), Is.EqualTo(isStep ? new AmbientFollow(1, 4900, 5) : (AmbientFollow?)null));
        Assert.That(record.Follows, Is.Empty);
    }

    [TestCase(3, true)]
    [TestCase(12, false, Description = "others cast it without the emote")]
    public void WhoCastsTheSpellPlaysTheEmote(int casts, bool isCause)
    {
        var record = new AmbientRecord { Entry = 7 };
        record.Actions[AmbientKey.Of(1)] = new AmbientObservation { Count = casts };
        var seen = record.Actions[AmbientKey.Emotes] = new AmbientObservation { Count = 6 };
        seen.Units.UnionWith(["a", "b", "c"]);
        record.Pauses[(1, AmbientKey.Emotes)] = [0, 3300, 30, 3350, 0, 3300]; // (twice after each cast)
        Assert.That(record.CauseOfFew(AmbientKey.Emotes, seen), Is.EqualTo(isCause ? new AmbientFollow(1, 0, 3) : (AmbientFollow?)null));
    }

    /// <summary>With several emotes nobody knows which one comes then.</summary>
    [TestCase(1, true)]
    [TestCase(2, false)]
    public void TheOnlyEmoteCanFollowASpell(int emotes, bool follows)
    {
        var record = new AmbientRecord { Entry = 7 };
        record.Actions[AmbientKey.Of(1)] = new AmbientObservation { Count = 4 };
        var seen = record.Actions[AmbientKey.Emotes] = new AmbientObservation { Count = 4 };
        for (uint emote = 0; emote < emotes; ++emote)
            seen.Emotes[emote + 15] = 2;
        record.Pauses[(1, AmbientKey.Emotes)] = [4800, 4850, 4900, 4800];
        Assert.That(record.Follows.ContainsKey(AmbientKey.Emotes), Is.EqualTo(follows));
    }

    [Test]
    public void ASpellWhichComesOnlyWithAnotherIsAPartOfIt()
    {
        var record = new AmbientRecord { Entry = 7 };
        for (int i = 0; i < 6; ++i)
            record.Runs.Add([new TimedCast(1, 0), new TimedCast(2, 20), new TimedCast(1, 9000), new TimedCast(3, 15000)]);
        Assert.That(record.Parts, Is.EqualTo(new Dictionary<uint, AmbientFollow> { [2] = new(1, 0, 6) }));
    }

    [TestCase(new[] { 5000, 9000, 12000 }, false)]
    [TestCase(new[] { 2300, 2400, 41000 }, true)]
    public void BurstsAreNoTimer(int[] pauses, bool isIrregular)
    {
        var seen = new AmbientObservation();
        seen.Intervals.AddRange(pauses);
        Assert.That(seen.IsIrregular, Is.EqualTo(isIrregular));
    }

    [TestCase(60000, 60000, true)]
    [TestCase(1000, 60000, false)]
    public void WhatStopsForLongHasNoTimer(int before, int after, bool stops)
    {
        var seen = new AmbientObservation { Runs = 3 };
        for (int i = 0; i < seen.Runs; ++i)
        {
            seen.Intervals.Add(2400);
            seen.SilentBefore.Add(before);
            seen.SilentAfter.Add(i == 0 ? 1000 : after);
        }
        Assert.That(seen.Stops, Is.EqualTo(stops));
    }

    [TestCase(4900, 12_000, true)]
    [TestCase(4900, 6000, false, Description = "they went out of sight too early")]
    [TestCase(9000, 20_000, false, Description = "the pauses of a timer")]
    public void ACoupleOfTimesWithTheSamePauseIsNoTimer(int longest, int after, bool stops)
    {
        var seen = new AmbientObservation { Runs = 5 };
        for (int i = 0; i < seen.Runs; ++i)
        {
            seen.Intervals.Add(i == 0 ? longest : 4800);
            seen.SilentAfter.Add(after);
        }
        Assert.That(seen.Stops, Is.EqualTo(stops));
    }

    [Test]
    public void ABuffWhichWasNotThereForLongIsNoBuffOfTheScript()
    {
        var seen = new AmbientObservation { Count = 3, OnSelf = 3 };
        seen.Units.UnionWith(["a", "b", "c"]);
        seen.SilentBefore.AddRange([1_200_000, 1_200_000, 100]);
        Assert.That((seen.IsOwnBuff(60_000), seen.IsOwnBuff(1_800_000)), Is.EqualTo((false, true)));
    }

    [TestCase(3, 3, true)]
    [TestCase(2, 2, false)]
    [TestCase(3, 2, false)]
    public void ABuffWhichEachCastsOnItselfIsOneOfTheScript(int units, int onSelf, bool expected)
    {
        var seen = new AmbientObservation { Count = units, OnSelf = onSelf };
        seen.Units.UnionWith(Enumerable.Range(0, units).Select(i => i.ToString()));
        Assert.That(seen.IsOwnBuff(1_800_000), Is.EqualTo(expected));
        seen.Intervals.Add(5000);
        Assert.That(seen.IsOwnBuff(1_800_000), Is.False);
    }

    [TestCase(30000, 30000, true)]
    [TestCase(30000, 900, false, Description = "the player left")]
    public void OneBurstWithSilenceAroundItIsNoTimer(int before, int after, bool stops)
    {
        var seen = new AmbientObservation { Count = 5, Runs = 1 };
        seen.Intervals.AddRange([1000, 1000, 1100, 1000]);
        seen.SilentBefore.Add(before);
        seen.SilentAfter.Add(after);
        Assert.That(seen.Stops, Is.EqualTo(stops));
    }

    [Test]
    public void WhatFewCreaturesDoIsOfSomeSpawns()
    {
        var record = new AmbientRecord { Entry = 7 };
        foreach (var unit in new[] { "a", "b", "c", "d", "e" })
            record.LongestSight[unit] = 20000;
        // it was gone before it could do it
        record.LongestSight["f"] = 3000;
        var kicks = new AmbientObservation();
        kicks.AddPause("a", 8000);
        kicks.Units.Add("a");
        Assert.That(record.UnitsWithTimeFor(kicks), Is.EqualTo(5));
        Assert.That(record.ShareOf(kicks), Is.EqualTo(AmbientShare.Few));
        kicks.Units.Add("b");
        Assert.That(record.ShareOf(kicks), Is.EqualTo(AmbientShare.Some));
        Assert.That(record.IsOfEntry(new AmbientKey(AmbientKind.Spell, 5), kicks), Is.False);
        Assert.That(record.IsOfEntry(AmbientKey.Emotes, kicks), Is.False);
        Assert.That(record.IsOfEntry(AmbientKey.Lines, kicks));
        kicks.Units.Add("c");
        Assert.That(record.ShareOf(kicks), Is.EqualTo(AmbientShare.Most));
    }

    [TestCase(1, 2000, 2500, Description = "one was too early")]
    [TestCase(4, 1000, 2500, Description = "that often it belongs to the timer")]
    public void ATimerIsNearlyAlwaysTheSamePause(int early, int min, int max)
    {
        List<int> pauses = [.. Enumerable.Repeat(1100, early), .. Enumerable.Repeat(2400, 9)];
        Assert.That(AmbientPlanner.TimerOf(pauses), Is.EqualTo(new TimeRange(min, max)));
    }

    [TestCase(16u, 1, Description = "it only kneels")]
    [TestCase(1u, 2)]
    public void WhoPlaysOtherEmotesDoesSomethingElse(uint emote, int alike)
    {
        var seen = new AmbientObservation();
        foreach (var (unit, plays) in new[] { ("a", 1u), ("a", 1u), ("a", 5u), ("b", emote) })
        {
            seen.Units.Add(unit);
            seen.AddEmote(unit, plays);
        }
        Assert.That(seen.UnitsAlike, Is.EqualTo(alike));
    }

    [TestCase(20000, true)]
    [TestCase(8000, false, Description = "with so few pauses it can be a chance")]
    public void FewPausesTellATimerWhichIsFarAway(int slowMs, bool areDifferent)
    {
        var seen = new AmbientObservation();
        for (int i = 0; i < 5; ++i)
        {
            seen.AddPause("fast", 4800 + i % 3 * 600);
            seen.AddPause("slow", slowMs + i % 3 * 600);
        }
        Assert.That(seen.FindDifferentTimers() != null, Is.EqualTo(areDifferent));
    }

    [TestCase(44, 1, 1)]
    [TestCase(44, 2, 2, Description = "it does that now and then")]
    [TestCase(12, 1, 2, Description = "too few to tell")]
    public void AnEmoteSeenOnceIsOfSomethingElse(int often, int rare, int kept) =>
        Assert.That(AmbientObservation.WithoutStrays(new Dictionary<uint, int> { [5] = often, [6] = rare }), Has.Count.EqualTo(kept));

    [TestCase(60, 92u)]
    [TestCase(5, null, Description = "too few to tell")]
    public void WhoOnlyDrinksHasAScriptOfItsOwn(int times, uint? drinks)
    {
        var seen = new AmbientObservation();
        for (int i = 0; i < times; ++i)
        {
            seen.AddEmote("drinker", 92);
            seen.AddEmote("talker", (uint)(i % 4 == 0 ? 92 : 5 + i % 4));
        }
        var found = seen.FindOneGesture();
        Assert.That(found?.Emote, Is.EqualTo(drinks));
        if (found is { } gesture)
        {
            Assert.That(gesture.Units, Is.EqualTo(new[] { "drinker" }));
            Assert.That(gesture.EmotesOfOthers[92], Is.EqualTo(times / 4));
        }
    }

    [TestCase(1, false, Description = "a random choice")]
    [TestCase(15, true)]
    public void TheSameEmoteManyTimesInARowIsNoRandomChoice(int inARow, bool isRun)
    {
        var seen = new AmbientObservation();
        for (int i = 0; i < 60; ++i)
            seen.AddEmote("a", i / inARow % 2 == 0 ? 35u : 7);
        Assert.That(seen.HasRunsOfEmotes, Is.EqualTo(isRun));
    }

    [TestCase(new[] { 12f, 12.1f, 11.9f, 12f, 4f }, 12f)]
    [TestCase(new[] { 12f, 8f, 3f, 20f, 15f }, null)]
    [TestCase(new[] { 12f, 12f, 12f }, null, Description = "too few")]
    public void ItGoesToItsTargetWhenItStopsAlwaysSoFarAway(float[] yards, float? approach)
    {
        var seen = new AmbientObservation();
        seen.YardsAtArrival.AddRange(yards);
        Assert.That(seen.ApproachYards, Is.EqualTo(approach));
    }
}
