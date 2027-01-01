using System.Collections.Generic;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

internal sealed partial class FightRecorder
{
    private readonly record struct LastCast(uint Spell, long TimeMs, bool IsOnSelf);

    /// <summary>What has to be known about a creature to understand its next event.</summary>
    private sealed class Unit(uint entry)
    {
        public uint Entry => entry;
        public Fight? Fight;
        /// <summary>Since its spawn.</summary>
        public bool HasFought;
        /// <summary>It can go on.</summary>
        public Fight? LastFight;
        public long? FoughtUntil;
        /// <summary>When its last fight went on after a short break.</summary>
        public long? WentOnAt;
        /// <summary>By their auras.</summary>
        public Dictionary<uint, long> StunnedSince { get; } = [];
        public long? SpawnedAt;
        /// <summary>Since then the player sees it: what it began before is not known. null = it was seen since its spawn, or since the beginning of the sniff.</summary>
        public long? SeenSince;
        /// <summary>When a player chose an option of its gossip.</summary>
        public long? AnsweredAt;
        /// <summary>When it said something the last time.</summary>
        public long? SpokeAt;
        /// <summary>When it saw an enemy the last time.</summary>
        public long? ReactedAt;
        /// <summary>When a script changed what it is the last time.</summary>
        public long? ChangedAt;
        public bool WasCharmed;
        /// <summary>null = it is, or it never was.</summary>
        public long? CharmedUntil;
        /// <summary>It has the faction of who charmed it, and gets its own one back right after that.</summary>
        public bool IsCharmed(long timeMs) => WasCharmed && !(timeMs - CharmedUntil > CharmEndsMs);
        /// <summary>The one before the first change, null = it did not change yet.</summary>
        public uint? FirstFaction;
        public FightEnablers.Pending Changes { get; } = new();
        public AurasUntilFight.Pending Auras { get; } = new();
        /// <summary>When it got the auras without an end in the current fight, by the spell.</summary>
        public Dictionary<uint, long> AurasOfFight { get; } = new();
        /// <summary>The ones which came with a spawn, and the time of that.</summary>
        public HashSet<(uint Aura, long? SpawnedAt)> AurasOfSpawn { get; } = new();
        /// <summary>It changed its faction in a fight, or could not be attacked any more.</summary>
        public Surrender? Surrender;
        /// <summary>The last time when it cast something on itself with all of its health.</summary>
        public long? HealedUpAt { get; set; }
        /// <summary>When something else made it cast in the current fight the last time, by the spell.</summary>
        public Dictionary<uint, long> TriggeredAt { get; } = new();
        /// <summary>The casts with a cast bar in the fight which are not done yet.</summary>
        public Dictionary<uint, long> Started { get; } = new();
        /// <summary>When it began the casts which are not done yet, in fights and outside of them.</summary>
        public Dictionary<uint, long> Begun { get; } = new();
        /// <summary>What it cast lately: some of it can be the end.</summary>
        public List<LastCast> LastCasts { get; } = new();
        /// <summary>When it saw an enemy and what it cast outside of fights: the last of it can begin the next fight.</summary>
        public List<SniffEvent> Opening { get; } = new();

        public bool IsAtReaction(SniffEvent e) => e.Type is SniffEventType.SpellCastStart or SniffEventType.SpellCast && e.TimeMs - ReactedAt <= SameUpdateMs;

        public void AddToOpening(SniffEvent e)
        {
            if (Opening.Count > 0 && e.TimeMs - Opening[^1].TimeMs > OpeningMs)
                Opening.Clear();
            Opening.Add(e);
        }

        /// <summary>What belongs to the fight: it begins when the creature sees the enemy, or with a cast on somebody.</summary>
        public List<SniffEvent> TakeOpening(long fightMs)
        {
            var first = Opening.FindIndex(e => fightMs - e.TimeMs <= OpeningMs && (e.Type == SniffEventType.AiReaction || IsCastOnOther(e) || fightMs - e.TimeMs <= SameUpdateMs));
            var taken = first == -1 ? [] : Opening.GetRange(first, Opening.Count - first);
            Opening.Clear();
            return taken;
        }
    }
}
