using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The steps which a scene leaves out.</summary>
/// <param name="Entry">of the actor</param>
/// <param name="Count">of the steps</param>
/// <param name="What">they are, for the reader</param>
/// <param name="FirstPacket">of the first one</param>
/// <param name="Why">for the reader of the draft</param>
public readonly record struct LeftOutSteps(uint Entry, int Count, string What, int FirstPacket, string Why)
{
    /// <summary>Removes the steps and tells of which creatures they were.</summary>
    internal static List<LeftOutSteps> Remove(List<SceneStep> steps, Predicate<SceneStep> isLeftOut, string why, string what = "moves")
    {
        var left = steps.Where(s => isLeftOut(s)).GroupBy(s => s.Entry).Select(g => new LeftOutSteps(g.Key, g.Count(), what, g.First().Packet, why)).ToList();
        steps.RemoveAll(isLeftOut);
        return left;
    }
}

/// <summary>What the actors of a scene do because they fight: the server moves them, and no script.</summary>
public static class SceneFights
{
    /// <summary>It goes to its enemy so long before the client is told that it fights.</summary>
    private const int OpeningMs = 500;

    /// <param name="FromMs">a bit before the client is told</param>
    /// <param name="ToMs">the end</param>
    /// <param name="Packet">which tells the client</param>
    private readonly record struct Fight(long FromMs, long ToMs, int Packet);

    /// <param name="steps">of the scene, without the moves of fights afterwards</param>
    /// <param name="events">of the sniff</param>
    /// <param name="startMs">when the scene starts in the sniff</param>
    public static IReadOnlyList<LeftOutSteps> RemoveMoves(List<SceneStep> steps, IReadOnlyList<SniffEvent> events, long startMs)
    {
        var fights = FightsOf(steps, kind => kind is SceneStepKind.Move or SceneStepKind.Teleport, events, endsWhenSpared: true);
        return LeftOutSteps.Remove(steps, step => step.Kind is SceneStepKind.Move or SceneStepKind.Teleport && IsInFight(step, fights, startMs), "it goes to its enemy in a fight");
    }

    /// <summary>Nobody can talk to who fights: the server takes the flags away when the fight begins, and gives them back.</summary>
    /// <param name="steps">of the scene, without these flags afterwards</param>
    /// <param name="events">of the sniff</param>
    /// <param name="startMs">when the scene starts in the sniff</param>
    public static IReadOnlyList<LeftOutSteps> RemoveFlags(List<SceneStep> steps, IReadOnlyList<SniffEvent> events, long startMs)
    {
        var fights = FightsOf(steps, kind => kind == SceneStepKind.RemoveNpcFlags, events);
        var ofFights = new HashSet<SceneStep>(ReferenceEqualityComparer.Instance);
        foreach (var taken in steps.Where(s => s.Kind == SceneStepKind.RemoveNpcFlags && s.Actor != null && fights[s.Actor].Exists(f => Math.Abs(s.Time + startMs - f.FromMs - OpeningMs) <= OpeningMs)))
        {
            ofFights.Add(taken);
            if (steps.Find(s => s.Kind == SceneStepKind.AddNpcFlags && s.Actor == taken.Actor && s.Id == taken.Id && s.Time > taken.Time) is { } back)
                ofFights.Add(back);
        }
        return LeftOutSteps.Remove(steps, ofFights.Contains, "nobody can talk to it while it fights", "changes of the npc flags");
    }

    /// <summary>The server lets it take the pose with its weapon, and leave it, while it fights. (What comes with the beginning can be the end of a pose of the scene)</summary>
    /// <param name="steps">of the scene, without these states afterwards</param>
    /// <param name="events">of the sniff</param>
    /// <param name="startMs">when the scene starts in the sniff</param>
    public static IReadOnlyList<LeftOutSteps> RemoveEmoteStates(List<SceneStep> steps, IReadOnlyList<SniffEvent> events, long startMs)
    {
        var fights = FightsOf(steps, kind => kind == SceneStepKind.EmoteState, events);
        return LeftOutSteps.Remove(steps, s => s is { Kind: SceneStepKind.EmoteState, Actor: { } actor } && s.Time + startMs is var at && fights[actor].Exists(f => at > f.FromMs + OpeningMs + SceneBuilder.SameMomentMs && at < f.ToMs),
            "it only takes its weapon in a fight", "emote states");
    }

    /// <summary>The script of its fights casts them, on the enemy it has then. What comes with a line, brings the enemies, makes it give up or is no attack, is a step all the same.</summary>
    /// <param name="steps">of the scene, the casts of fights get a mark</param>
    /// <param name="events">of the sniff</param>
    /// <param name="startMs">when the scene starts in the sniff</param>
    /// <param name="spells">tells credits and signals</param>
    public static void MarkCasts(IReadOnlyList<SceneStep> steps, IReadOnlyList<SniffEvent> events, long startMs, IDbcSpellService spells)
    {
        var fights = FightsOf(steps, kind => kind == SceneStepKind.Cast, events);
        foreach (var step in steps)
            step.IsOfFight = step.Kind == SceneStepKind.Cast && IsInFight(step, fights, startMs) && !spells.IsNoCombatSpell(step.Id) && !LeadsToFight(step) && !IsOfSurrender(step) &&
                             !steps.Any(line => line.Kind == SceneStepKind.Talk && line.Actor == step.Actor && step.Time - line.Time is >= 0 and <= WithLineMs) && !IsWithCredit(step);

        // (it answers the player)
        bool IsWithCredit(SceneStep cast) => steps.Any(s => s.Kind == SceneStepKind.KillCredit && s.Actor == cast.Actor && Math.Abs(s.Time - cast.Time) <= WithCreditMs);

        bool LeadsToFight(SceneStep cast) => fights[cast.Actor!].Exists(f => cast.Time + startMs >= f.FromMs && cast.Packet < f.Packet) &&
            (spells.SummonedBy(cast.Id).Any() || spells.Exists(cast.Id) && !spells.IsOnCaster(cast.Id) && !spells.NeedsEnemy(cast.Id) && !spells.Damages(cast.Id));
        bool IsOfSurrender(SceneStep cast) => (spells.IsHeal(cast.Id) || spells.IsOnCaster(cast.Id)) && steps.Any(s => s.Kind == SceneStepKind.Faction && s.Actor == cast.Actor && Math.Abs(s.Time - cast.Time) <= SceneBuilder.SameMomentMs);
    }

    /// <summary>What comes in the very moment of a credit is of the same script.</summary>
    private const int WithCreditMs = 10;

    /// <summary>A cast so soon after a line belongs to it.</summary>
    private const int WithLineMs = 1500;

    private static bool IsInFight(SceneStep step, IReadOnlyDictionary<string, List<Fight>> fights, long startMs) =>
        step.Actor is { } actor && step.Time + startMs is var at && fights.TryGetValue(actor, out var ofActor) && ofActor.Exists(f => at >= f.FromMs && at < f.ToMs);

    /// <summary>The fights of the actors with such steps, by the guid.</summary>
    /// <param name="steps">of the scene</param>
    /// <param name="isIt">the steps which count</param>
    /// <param name="events">of the sniff</param>
    /// <param name="endsWhenSpared">a script makes it give up, and the client hears only later that the fight is over. (A boss can cast then, too)</param>
    private static Dictionary<string, List<Fight>> FightsOf(IReadOnlyList<SceneStep> steps, Func<SceneStepKind, bool> isIt, IReadOnlyList<SniffEvent> events, bool endsWhenSpared = false)
    {
        var fights = new Dictionary<string, List<Fight>>();
        foreach (var actor in steps.Where(s => isIt(s.Kind) && s.Actor != null).Select(s => s.Actor!).Distinct())
            fights[actor] = [];
        var since = new Dictionary<string, SniffEvent>();
        // (who comes into sight in the middle of a fight doesn't begin one)
        var back = new Dictionary<string, SniffEvent>();
        foreach (var e in events)
            if (e.Guid == null || !fights.TryGetValue(e.Guid, out var ofActor))
                continue;
            else if (e.Type == SniffEventType.CombatEnter)
                since.TryAdd(e.Guid, e);
            else if (e.Type == SniffEventType.InRange)
                back[e.Guid] = e;
            else if (e.InCombat == true && back.Remove(e.Guid, out var appeared))
                since.TryAdd(e.Guid, appeared);
            else if ((e.Type is SniffEventType.CombatExit or SniffEventType.Death or SniffEventType.Despawn or SniffEventType.OutOfRange || endsWhenSpared && IsSpared(e)) && since.Remove(e.Guid, out var from))
                ofActor.Add(new Fight(from.TimeMs - OpeningMs, e.TimeMs, from.Packet));
        foreach (var (actor, from) in since)
            fights[actor].Add(new Fight(from.TimeMs - OpeningMs, long.MaxValue, from.Packet));
        return fights;

        static bool IsSpared(SniffEvent e) => e is { Type: SniffEventType.UnitFlagsChanged, Id: { } flags } && (flags & (uint)WaypointsProcessor.SparingFlags) != 0 && ((uint)(e.OldValue ?? 0) & (uint)WaypointsProcessor.SparingFlags) == 0;
    }
}
