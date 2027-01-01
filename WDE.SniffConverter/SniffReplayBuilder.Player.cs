using WDE.Common.Database;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

// What the player does and gets.
public partial class SniffReplayBuilder
{
    // the same corpse can be opened again: what was left in it is not new
    private readonly HashSet<(UniversalGuid Loot, uint Place, int Item)> looted = new();
    // when an item was last seen in something the player opened
    private readonly Dictionary<int, long> lootedAt = new();
    // nobody looks at an open corpse for longer
    private const long LootOpenMs = 60_000;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketLootResponse packet)
    {
        List<SniffLootItem>? items = null;
        // new clients have a guid for each part of the loot of a corpse
        var loot = packet.LootObject.IsEmpty() ? packet.Owner : packet.LootObject;
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        foreach (ref readonly var item in packet.Items.AsSpan())
        {
            if (!item.IsCurrency)
                lootedAt[item.Item] = time;
            if (looted.Add((loot, item.ListId, item.Item)))
                (items ??= new List<SniffLootItem>()).Add(new SniffLootItem(item.Item, item.IsCurrency, item.Quantity));
        }
        if (items != null || packet.Coins > 0)
        {
            reply.PlayerUpdates.AddEvent(time, PlayerUpdate.Looted(basePacket.Number, new SniffLoot(packet.Owner, packet.Coins, (IReadOnlyList<SniffLootItem>?)items ?? [])));
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverAcceptQuest packet)
    {
        if (questStarters.Accept(packet.QuestId, packet.QuestGiver, out _))
            AddAcceptedQuest(in basePacket, packet.QuestId);
        return base.Process(in basePacket, in packet);
    }

    private readonly QuestStarters questStarters = new();

    private void AddAcceptedQuest(ref readonly PacketBase basePacket, uint quest)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.QuestAccepted(basePacket.Number, quest));
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverQuestComplete packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.QuestRewarded(basePacket.Number, packet.QuestId));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestComplete packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.QuestCompleted(basePacket.Number, packet.QuestId));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestFailed packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.QuestFailed(basePacket.Number, packet.QuestId));
        return base.Process(in basePacket, in packet);
    }

    protected override unsafe bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestAddKillCredit packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        var credit = packet.IsOfPlace() ? new SniffQuestCredit(QuestObjectiveType.AreaTrigger, 0, 0, 0, default)
            : new SniffQuestCredit((QuestObjectiveType)packet.ObjectiveType, packet.KillCredit, packet.Count, packet.RequiredCount, packet.Victim != null ? *packet.Victim : default);
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.QuestCredit(basePacket.Number, packet.QuestId, credit));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketItemPushResult packet)
    {
        // the others of the group get items too
        if (packet.Item == 0 || !packet.Player.IsEmpty() && !reply.PlayerGuid.IsEmpty() && packet.Player != reply.PlayerGuid)
            return base.Process(in basePacket, in packet);
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        bool fromLoot = lootedAt.TryGetValue(packet.Item, out var opened) && time - opened < LootOpenMs;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.ItemGained(basePacket.Number,
            new SniffItemGain(new SniffLootItem(packet.Item, false, Math.Max(1, packet.Count)), packet.InInventory, fromLoot)));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketExperienceGain packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (packet.Amount > 0)
            reply.PlayerUpdates.AddEvent(time, PlayerUpdate.ExperienceGained(basePacket.Number, packet.Amount, packet.Victim));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketLevelUp packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.LevelGained(basePacket.Number, packet.Level));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketExploration packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.AreaExplored(basePacket.Number, packet.Area));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketLearnedSpells packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (!packet.IsSilent)
            foreach (var spell in packet.Spells.AsSpan())
                reply.PlayerUpdates.AddEvent(time, PlayerUpdate.SpellLearned(basePacket.Number, spell));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientTextEmote packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.TextEmote(basePacket.Number, (uint)packet.TextEmote, packet.Target));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientUseItem packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.UseItem(basePacket.Number, packet.SpellId));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientUseGameObject packet)
    {
        if (packet.GameObject.IsEmpty())
            return base.Process(in basePacket, in packet); // not a use: older parsers gave this for what the server says of a gameobject
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        actors.Add(packet.GameObject);
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.UseGameObject(basePacket.Number, packet.GameObject));
        return base.Process(in basePacket, in packet);
    }
}
