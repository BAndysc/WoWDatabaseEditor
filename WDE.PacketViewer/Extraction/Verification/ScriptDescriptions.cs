using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>What a script does, in words.</summary>
public static class ScriptDescriptions
{
    /// <summary>When it is cast, without the spell: "after 2 - 5 s, every 10 s, casts".</summary>
    public static string Describe(this ScriptedCast cast) => cast is { How: null, InPhase: { } inPhase } ? $"in its phase {Describe(cast with { How = inPhase })}" : cast.How switch
    {
        null when cast.Answers is { } answer => $"{(answer.IsAtOnce ? "when" : $"{answer.After} after")} the spell {answer.Hit} hits it casts",
        null => "casts",
        { Cast: CombatCast.Timed } how => $"after {new TimeRange(how.FirstMin, how.FirstMax)}{Repeats(how)} casts",
        { Cast: CombatCast.Aggro } => "at the beginning of the fight casts",
        { Cast: CombatCast.Death } => "when it dies casts",
        { Cast: CombatCast.Spawn } => "when it spawns casts",
        { Cast: CombatCast.LowHealth } how => $"{(how.HealthMinPct > 0 ? $"from {how.HealthMinPct} to" : "below")} {how.HealthPct}% health{Repeats(how)} casts",
        { Cast: CombatCast.Range, RangeMin: 0, RangeMax: >= SceneStep.UsualSearch } how => $"when the enemy is in reach{Repeats(how)} casts",
        { Cast: CombatCast.Range, RangeMax: >= SceneStep.UsualSearch } how => $"when the enemy is {how.RangeMin} yd or farther away{Repeats(how)} casts",
        { Cast: CombatCast.Range } how => $"from {how.RangeMin} - {how.RangeMax} yd{Repeats(how)} casts",
        { Cast: CombatCast.HurtFriend } how => $"for a hurt friend{Repeats(how)} casts",
        { } how => $"for a friend without the aura{Repeats(how)} casts"
    };

    public static string Describe(this CombatTarget target) => target switch
    {
        CombatTarget.Victim => "its victim",
        CombatTarget.Self => "itself",
        CombatTarget.Friend => "the friend",
        CombatTarget.RandomEnemy => "a random enemy",
        CombatTarget.RandomEnemyButVictim => "a random enemy, but not its victim",
        _ => "nobody"
    };

    private static string Repeats(CombatSpell how) => how.RepeatMax > 0 ? $", every {new TimeRange(how.RepeatMin, how.RepeatMax)}," : "";

    public static string Describe(this AmbientAction action, IDbcSpellService spells, EmoteNames emotes, bool alsoInFights = false) =>
        $"{(alsoInFights ? "in and out of fights" : "outside of fights")} {(action.IsOnce ? $"once{(action.First is { } first ? $" after {first}" : "")}, and again after a fight," : $"every {new TimeRange(action.RepeatMin, action.RepeatMax)}")} " + action.Kind switch
        {
            AmbientKind.Spell => $"casts {spells.Named(action.Spell)}",
            AmbientKind.Emotes => $"plays the emotes {emotes.Of(action.Emotes)}",
            _ => $"says {OneOf((action.Line?.Texts ?? []).Take(VerificationLimits.ShownTexts))}"
        };

    public static string Describe(this ScriptedEmoteAnswer answer, IDbcSpellService spells, EmoteNames emotes) =>
        $"plays one of the emotes {emotes.Of(answer.Emotes)} when {spells.Named(answer.Hit)} hits it";

    /// <summary>'one text' or 'another'</summary>
    internal static string OneOf(IEnumerable<string> texts) => string.Join(" or ", texts.Select(t => $"'{t}'"));
}
