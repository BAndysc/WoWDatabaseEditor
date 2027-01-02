using NUnit.Framework;
using WDE.EventAiEditor.Inspections;

namespace WDE.EventAiEditor.Test.Inspections;

public class ActionTargetInspectionTests
{
    private const uint Timer = 0, OutOfCombatTimer = 1, Aggro = 4, SpellHit = 8, Summoned = 17, AiEvent = 30;
    private const uint Cast = 11, KilledMonster = 33;
    private const long Self = 0, Hostile = 1, Invoker = 6, Sender = 10, Spawner = 11;

    [TestCase(Timer, Cast, Invoker, "no invoker")]
    [TestCase(Aggro, Cast, Invoker, null)]
    [TestCase(Summoned, Cast, Invoker, null)]
    [TestCase(Timer, Cast, Hostile, null)]
    [TestCase(OutOfCombatTimer, Cast, Hostile, "out of combat")]
    [TestCase(OutOfCombatTimer, Cast, Spawner, null)]
    [TestCase(Timer, Cast, Sender, "no sender")]
    [TestCase(AiEvent, Cast, Sender, null)]
    [TestCase(SpellHit, KilledMonster, Self, "has to be a player")]
    [TestCase(SpellHit, Cast, Self, null)]
    public void TellsTargetsWhichAreNobody(uint eventId, uint action, long target, string? problem) =>
        Assert.That(ActionTargetInspection.ProblemOf(eventId, action, target), problem == null ? Is.Null : Does.Contain(problem));
}
