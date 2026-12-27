using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>A creature casts it because a spell of somebody else hit it, and not by a timer.</summary>
/// <param name="Spell">what it casts</param>
/// <param name="To">what hit it before, each time</param>
/// <param name="After">how long after that, the first time</param>
/// <param name="Count">how many of the hits it answered</param>
/// <param name="ByClick">the spell is the one of a player who clicked the creature</param>
public readonly record struct SpellReaction(uint Spell, uint To, TimeRange After, int Count, bool ByClick)
{
    public string Caster => ByClick ? "the player who clicks it" : "another creature";
}

/// <summary>Finds the reactions of the creatures of one entry. The events have to come in the order of time.</summary>
internal sealed class SpellReactions
{
    /// <summary>From the hit to the answer.</summary>
    private const int AnswerMs = 3000;
    /// <summary>An event of a script takes always about the same time, a timer of a fight does not.</summary>
    private const int MaxSpreadMs = 1000;
    /// <summary>It can do it more than once, e.g. while it eats.</summary>
    private const int AgainMs = 8000;
    /// <summary>Two times can be an accident.</summary>
    private const int MinCount = 3;

    /// <summary>A player rarely clicks a creature, so what follows is no accident.</summary>
    private const int MinCountOfClicks = 1;

    private readonly record struct Pair(uint Spell, uint To);

    /// <summary>What a creature cast after a hit, and when it did it last.</summary>
    private readonly record struct Chain(Pair Pair, long LastMs);

    private sealed class Creature
    {
        public readonly Dictionary<uint, long> Hits = new();
        public readonly List<Chain> Chains = new();
        /// <summary>When it cast each spell the last time.</summary>
        public readonly Dictionary<uint, long> Casts = new();
    }

    private sealed class Answers
    {
        /// <summary>From the hits to the first casts.</summary>
        public readonly List<int> FirstMs = new();
        /// <summary>With the ones after the first.</summary>
        public int Casts;
    }

    private readonly Dictionary<string, Creature> creatures = new();
    private readonly Dictionary<uint, int> hits = new();
    private readonly Dictionary<uint, int> casts = new();
    private readonly HashSet<uint> ofClicks = new();
    private readonly Dictionary<Pair, Answers> answers = new();

    /// <summary>The spell of a player who clicked it.</summary>
    public void AddClick(string guid, uint spell, long timeMs)
    {
        ofClicks.Add(spell);
        AddHit(guid, spell, timeMs);
    }

    /// <summary>A spell of another creature hit it.</summary>
    public void AddHit(string guid, uint spell, long timeMs)
    {
        if (!creatures.TryGetValue(guid, out var creature))
            creature = creatures[guid] = new Creature();
        creature.Hits[spell] = timeMs;
        creature.Chains.RemoveAll(c => c.Pair.To == spell);
        hits[spell] = hits.GetValueOrDefault(spell) + 1;
    }

    /// <summary>It cast a spell on its own.</summary>
    public void AddCast(string guid, uint spell, long timeMs)
    {
        casts[spell] = casts.GetValueOrDefault(spell) + 1;
        if (!creatures.TryGetValue(guid, out var creature))
            creature = creatures[guid] = new Creature();
        // what it does all the time comes after every hit, too
        var isGoingOn = creature.Casts.TryGetValue(spell, out var lastMs) && timeMs - lastMs <= AgainMs;
        creature.Casts[spell] = timeMs;
        foreach (var (to, hitMs) in creature.Hits)
        {
            var pair = new Pair(spell, to);
            var index = creature.Chains.FindIndex(c => c.Pair == pair);
            if (index == -1 ? timeMs - hitMs > AnswerMs : timeMs - creature.Chains[index].LastMs > AgainMs)
                continue;
            if (!answers.TryGetValue(pair, out var known))
                known = answers[pair] = new Answers();
            known.Casts++;
            if (index != -1)
                creature.Chains[index] = new Chain(pair, timeMs);
            else
            {
                if (!isGoingOn)
                    known.FirstMs.Add((int)(timeMs - hitMs));
                creature.Chains.Add(new Chain(pair, timeMs));
            }
        }
    }

    /// <summary>The spells which are never cast without such a hit before, and which most of these hits make it cast.</summary>
    public IEnumerable<SpellReaction> Find()
    {
        foreach (var ofSpell in answers.Where(a => a.Value.Casts == casts[a.Key.Spell]).GroupBy(a => a.Key.Spell))
        {
            SpellReaction? best = null;
            foreach (var (pair, known) in ofSpell)
                if (known.FirstMs.Count >= (ofClicks.Contains(pair.To) ? MinCountOfClicks : MinCount) && known.FirstMs.Count * 3 >= hits[pair.To] * 2 && TimeRange.Of(known.FirstMs) is { } after &&
                    after.Max - after.Min <= MaxSpreadMs && (best == null || after.Max < best.Value.After.Max))
                    best = new SpellReaction(pair.Spell, pair.To, after, known.FirstMs.Count, ofClicks.Contains(pair.To));
            if (best is { } reaction)
                yield return reaction;
        }
    }
}
