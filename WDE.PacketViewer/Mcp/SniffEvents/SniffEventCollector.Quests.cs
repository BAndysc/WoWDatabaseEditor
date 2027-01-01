using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.DBC.Structs;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Phases;
using WDE.PacketViewer.Utils;
using WDE.QueryGenerators.Base;
using WDE.PacketViewer.Processing.Processors.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <content>Gossip, quests, and what the player does with creatures and objects.</content>
public unsafe partial class SniffEventCollector
{
    private readonly Dictionary<uint, Dictionary<uint, string>> gossipOptions = new();
    // what the player did last and the server did not answer yet
    private UniversalGuid? gossipHello;
    // two clicks get two answers, and an addon can choose an option between them
    private int gossipHellosPending;
    private DateTime gossipHelloTime;
    private (UniversalGuid Source, uint Menu, uint Option, SniffEvent Event)? gossipSelected;

    /// <summary>The gossip menus which the player saw.</summary>
    public List<GossipWindow> GossipWindows { get; } = new();
    /// <summary>The broadcast texts of the texts of gossip menus.</summary>
    public Dictionary<uint, IReadOnlyList<NpcTextOption>> NpcTexts { get; } = new();
    /// <summary>Those which the server sent, the database can have older ones or none.</summary>
    public Dictionary<uint, IBroadcastText> BroadcastTexts { get; } = new();

    public List<NamedQuestEnder> QuestEnders { get; } = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestEnders packet)
    {
        foreach (var quest in packet.Quests.AsSpan())
        {
            foreach (var creature in quest.Creatures.AsSpan())
                QuestEnders.Add(new NamedQuestEnder(basePacket.Number, quest.Quest, creature, false));
            foreach (var gameObject in quest.GameObjects.AsSpan())
                QuestEnders.Add(new NamedQuestEnder(basePacket.Number, quest.Quest, gameObject, true));
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketNpcText packet)
    {
        var texts = new List<NpcTextOption>();
        foreach (ref readonly var text in packet.Texts.AsSpan())
            texts.Add(new NpcTextOption(text.BroadcastTextId, text.Probability));
        NpcTexts[packet.Entry] = texts;
        return base.Process(in basePacket, in packet);
    }

    protected override unsafe bool Process(ref readonly PacketBase basePacket, ref readonly PacketDbReply packet)
    {
        if (packet.KindCase == PacketDbReply.KindOneofCase.BroadcastText)
            BroadcastTexts[packet.BroadcastText.Id] = SniffNpcText.BroadcastTextOf(packet.BroadcastText);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipHello packet)
    {
        Add(basePacket, SniffEventType.GossipHello, packet.GossipSource);
        var helloTime = basePacket.Time.ToDateTime();
        bool again = gossipHello is { } last && last.Equals(packet.GossipSource) && helloTime - gossipHelloTime < TimeSpan.FromSeconds(1);
        gossipHellosPending = again ? gossipHellosPending + 1 : 1;
        gossipHello = packet.GossipSource;
        gossipHelloTime = helloTime;
        gossipSelected = null;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipMessage packet)
    {
        var options = new Dictionary<uint, string>();
        foreach (ref readonly var option in packet.Options.AsSpan())
            options[option.OptionIndex] = option.Text.ToString() ?? "";
        gossipOptions[packet.MenuId] = options;
        foreach (ref readonly var quest in packet.Quests.AsSpan())
            AddQuestName(quest.QuestId, quest.Title.ToString());
        var windowOptions = new List<GossipWindowOption>();
        foreach (ref readonly var option in packet.Options.AsSpan())
            windowOptions.Add(new GossipWindowOption(option.OptionIndex, option.OptionNpc, option.Text.ToString() ?? "", option.BoxCoded, option.BoxCost,
                option.BoxText.BytesLength == 0 ? null : option.BoxText.ToString(), option.GossipOptionId));
        bool isFirst = gossipHellosPending > 0 && gossipHello is { } hello && hello.Equals(packet.GossipSource);
        GossipWindows.Add(new GossipWindow(basePacket.Number, packet.GossipSource.Entry, packet.GossipSource.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle,
            packet.MenuId, packet.TextId, windowOptions)
        {
            IsFirst = isFirst,
            // another object: the option did something else and it is a later conversation
            OpenedBy = !isFirst && gossipSelected is { } selected && selected.Source.Equals(packet.GossipSource) ? new GossipChoice(selected.Menu, selected.Option) : null
        });
        gossipHellosPending = isFirst ? gossipHellosPending - 1 : 0;
        gossipSelected = null;
        var e = Add(basePacket, SniffEventType.GossipMenu, packet.GossipSource);
        e.Id = packet.MenuId;
        e.TextId = packet.TextId;
        e.Options = options.Select(o => $"{o.Key}: {o.Value}").ToList();
        if (packet.Quests.Count > 0)
            e.Quests = packet.Quests.AsSpan().ToArray().Select(q => q.QuestId).ToList();
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipSelect packet)
    {
        var e = Add(basePacket, SniffEventType.GossipSelect, packet.GossipUnit);
        e.Id = packet.MenuId;
        e.OptionId = packet.OptionId;
        gossipSelected = (packet.GossipUnit, packet.MenuId, packet.OptionId, e);
        if (gossipOptions.TryGetValue(packet.MenuId, out var options) && options.TryGetValue(packet.OptionId, out var text))
            e.Text = text;
        var (menu, option) = (packet.MenuId, packet.OptionId);
        e.IsOfService = GossipWindows.FindLast(w => w.Menu == menu)?.Options.FirstOrDefault(o => o.Index == option)?.IsService == true;
        return base.Process(in basePacket, in packet);
    }

    private readonly Dictionary<UniversalGuid, int> gameObjectStates = new();

    private void GameObjectStateChanged(PacketBase basePacket, UniversalGuid guid, int state)
    {
        int? before = gameObjectStates.TryGetValue(guid, out var known) ? known : null;
        if (before == state)
            return;
        gameObjectStates[guid] = state;
        var e = Add(basePacket, SniffEventType.GameobjectState, guid);
        e.Value = state;
        e.OldValue = before;
        e.Text = state switch { 0 => "Active (open, used)", 1 => "Ready (closed)", 2 => "Destroyed", _ => null };
    }

    /// <summary>The gameobjects which the player needs for a quest right now.</summary>
    private readonly HashSet<UniversalGuid> sparkling = new();

    private void GameObjectSparkles(PacketBase basePacket, UniversalGuid guid, bool sparkles)
    {
        if (!(sparkles ? sparkling.Add(guid) : sparkling.Remove(guid)))
            return;
        var e = Add(basePacket, SniffEventType.GameobjectForQuest, guid);
        e.Value = sparkles ? 1 : 0;
        e.Text = sparkles ? "The player needs it for a quest: it sparkles" : "The player doesn't need it for a quest any more";
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGameObjectCustomAnim packet)
    {
        Add(basePacket, SniffEventType.GameobjectCustomAnim, packet.GameObject).Id = (uint)packet.Anim;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGameObjectAnimKit packet)
    {
        Add(basePacket, SniffEventType.GameobjectAnimKit, packet.GameObject).Id = packet.AnimKit;
        return base.Process(in basePacket, in packet);
    }

    private readonly Dictionary<UniversalGuid, QuestGiverMark> questMarks = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverStatus packet)
    {
        foreach (ref readonly var status in packet.Statuses.AsSpan())
        {
            // the client asks for all of them again and again, and most of who it asks for have no quests
            if (questMarks.GetValueOrDefault(status.Guid) == status.Mark)
                continue;
            questMarks[status.Guid] = status.Mark;
            Add(basePacket, SniffEventType.QuestMark, status.Guid).Text = status.Mark.ToString().Replace("QuestMark", "");
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverAcceptQuest packet)
    {
        if (questStarters.Accept(packet.QuestId, packet.QuestGiver, out var giver))
            Add(basePacket, SniffEventType.QuestAccept, giver).Quest = packet.QuestId;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestComplete packet)
    {
        Add(basePacket, SniffEventType.QuestObjectivesComplete, null).Quest = packet.QuestId;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverQuestComplete packet)
    {
        questEnders.Remove(packet.QuestId, out var ender);
        Add(basePacket, SniffEventType.QuestReward, ender).Quest = packet.QuestId;
        return base.Process(in basePacket, in packet);
    }

    // the packet of the reward does not tell who gives it, the ones before it do
    private readonly Dictionary<uint, UniversalGuid> questEnders = new();
    private readonly QuestStarters questStarters = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverCompleteQuestRequest packet)
    {
        AddQuestEnder(packet.QuestId, packet.QuestGiver);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverRequestItems packet)
    {
        AddQuestEnder(packet.QuestId, packet.QuestGiver);
        AddQuestName(packet.QuestId, packet.QuestTitle.ToString());
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryQuestResponse packet)
    {
        AddQuestName(packet.QuestId, packet.Title.ToString());
        return base.Process(in basePacket, in packet);
    }

    private void AddQuestName(uint quest, string? title)
    {
        if (!string.IsNullOrEmpty(title))
            QuestNames.TryAdd(quest, title);
    }

    /// <summary>What vendors showed to the player.</summary>
    public List<VendorWindow> VendorLists { get; } = new();
    /// <summary>The windows of quests the player opened.</summary>
    public List<QuestWindow> QuestWindows { get; } = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketVendorInventory packet)
    {
        var items = new List<VendorItemRow>();
        foreach (ref readonly var item in packet.Items.AsSpan())
            items.Add(new VendorItemRow(item.Item, item.Type, item.ExtendedCost, item.Slot, item.MaxCount, item.PlayerConditionId, item.IgnoreFiltering));
        VendorLists.Add(new VendorWindow(basePacket.Number, packet.Entry, items));
        var e = Add(basePacket, SniffEventType.VendorList, null);
        e.Entry = packet.Entry;
        e.ObjectType = UniversalHighGuid.Creature;
        e.Count = (uint)items.Count;
        return base.Process(in basePacket, in packet);
    }

    /// <summary>The difficulties of the maps, each from the packet on. In order.</summary>
    private readonly List<(int Packet, SeenDifficulty Difficulty)> difficulties = new();

    /// <returns>null = not known: the client is not told, or it is a difficulty which old clients don't have</returns>
    public DungeonModes? ModeOf(SniffEvent e) =>
        e.Map is { } map && maps.GetMapById((uint)map) is { Type: InstanceType.RegularMap } ? DungeonModes.Outside : DifficultyAt(e.Packet)?.Mode;

    /// <returns>an id of Difficulty.db2, 0 = in no dungeon, null = the client was not told</returns>
    private uint? DifficultyOf(SniffEvent e) => e.Map is not { } map ? null : IsDungeon(map) ? DifficultyAt(e.Packet)?.IdOn(IsRaid(map)) : 0;

    public bool IsInDungeon(SniffEvent e) => e.Map is { } map && IsDungeon(map);

    public bool IsRaid(int map) => maps.GetMapById((uint)map) is { Type: InstanceType.Raid };

    public bool IsDungeon(int map) => maps.GetMapById((uint)map) is { Type: not InstanceType.RegularMap };

    /// <returns>of the map where the player was, null = the client is not told</returns>
    public SeenDifficulty? DifficultyAt(int packet)
    {
        for (int i = difficulties.Count - 1; i >= 0; --i)
            if (difficulties[i].Packet <= packet)
                return difficulties[i].Difficulty;
        return null;
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketWorldServerInfo packet)
    {
        difficulties.Add((basePacket.Number, new SeenDifficulty(packet.DifficultyId, packet.IsIndex)));
        return base.Process(in basePacket, in packet);
    }

    /// <summary>What the player found in corpses and chests.</summary>
    public List<SniffedLoot> Loots { get; } = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketLootResponse packet)
    {
        var items = new List<SniffedLootItem>(packet.Items.Count);
        foreach (ref readonly var item in packet.Items.AsSpan())
            items.Add(new SniffedLootItem(item.Item, item.IsCurrency, item.Quantity, item.ListId));
        var e = Add(basePacket, SniffEventType.Loot, packet.Owner);
        e.Id = packet.Reason;
        e.Value = packet.Coins;
        e.Count = (uint)items.Count;
        e.Options = items.Count == 0 ? null : items.Select(i => $"{(i.IsCurrency ? "currency" : "item")} {i.Item} x{i.Quantity}").ToList();
        // the guid keeps the first entry of who became another one in the fight
        var owner = IsCreature(packet.Owner) ? (uint)updateObjectFollower.GetIntOrDefault(packet.Owner, UpdateFields.ObjectEntry, packet.Owner.Entry) : packet.Owner.Entry;
        Loots.Add(new SniffedLoot(basePacket.Number, e.TimeMs, owner, packet.Owner.Type == UniversalHighGuid.GameObject,
            packet.Owner.ToHexString(), packet.LootObject.ToHexString(), packet.Reason, packet.Coins, items) { Mode = ModeOf(e), Difficulty = DifficultyOf(e) });
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverOfferReward packet)
    {
        var text = packet.RewardText.ToString() ?? "";
        QuestWindows.Add(new QuestWindow(basePacket.Number, QuestTextKind.OfferReward, packet.QuestId, new QuestTextRow(text, EmotesOf(packet.Emotes.AsSpan())) { Build = gameBuild }));
        AddQuestEnder(packet.QuestId, packet.QuestGiver);
        var e = Add(basePacket, SniffEventType.QuestOfferReward, packet.QuestGiver);
        e.Quest = packet.QuestId;
        e.Text = text;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverQuestDetails packet)
    {
        QuestWindows.Add(new QuestWindow(basePacket.Number, QuestTextKind.Details, packet.QuestId, new QuestTextRow(null, EmotesOf(packet.Emotes.AsSpan())) { Build = gameBuild }));
        Add(basePacket, SniffEventType.QuestDetails, packet.QuestGiver).Quest = packet.QuestId;
        if (questStarters.Offered(in packet))
            Add(basePacket, SniffEventType.QuestAccept, packet.QuestGiver).Quest = packet.QuestId;
        return base.Process(in basePacket, in packet);
    }

    private static List<QuestTextEmote> EmotesOf(ReadOnlySpan<QuestEmote> emotes)
    {
        var result = new List<QuestTextEmote>(emotes.Length);
        foreach (ref readonly var emote in emotes)
            result.Add(new QuestTextEmote(emote.Emote, emote.Delay));
        return result;
    }

    private void AddQuestEnder(uint quest, UniversalGuid guid)
    {
        // the player: a quest which completes itself
        if (guid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle or UniversalHighGuid.GameObject)
            questEnders[quest] = guid;
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestFailed packet)
    {
        Add(basePacket, SniffEventType.QuestFailed, null).Quest = packet.QuestId;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestAddKillCredit packet)
    {
        if (packet.IsOfPlace())
        {
            Add(basePacket, SniffEventType.QuestPlaceExplored, null).Quest = packet.QuestId;
            return base.Process(in basePacket, in packet);
        }
        UniversalGuid? victim = packet.Victim != null ? *packet.Victim : null;
        var e = Add(basePacket, SniffEventType.QuestKillCredit, victim);
        e.Quest = packet.QuestId;
        e.Id = packet.KillCredit;
        e.Count = packet.Count;
        e.Required = packet.RequiredCount;
        return base.Process(in basePacket, in packet);
    }

    private readonly record struct UsedGameObject(UniversalGuid GameObject, DateTime Time);
    private UsedGameObject? lastUse;
    private const int SameClickMs = 50;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientUseGameObject packet)
    {
        // the client sends a request and a report of one click
        var time = basePacket.Time.ToDateTime();
        if (lastUse is not { } last || !last.GameObject.Equals(packet.GameObject) || (time - last.Time).TotalMilliseconds > SameClickMs)
            Add(basePacket, SniffEventType.PlayerUseGameobject, packet.GameObject);
        lastUse = new UsedGameObject(packet.GameObject, time);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellClick packet)
    {
        Add(basePacket, SniffEventType.PlayerSpellClick, packet.Target);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientUseItem packet)
    {
        Add(basePacket, SniffEventType.PlayerUseItem, null).Spell = packet.SpellId;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientTextEmote packet)
    {
        Add(basePacket, SniffEventType.PlayerTextEmote, packet.Target).Id = (uint)packet.TextEmote;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketItemPushResult packet)
    {
        if (packet.Item > 0 && (packet.Player.IsEmpty() || PlayerGuid is not { } player || packet.Player == player))
        {
            var e = Add(basePacket, SniffEventType.ItemReceived, null);
            e.Id = (uint)packet.Item;
            e.Count = Math.Max(1, packet.Count);
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketExperienceGain packet)
    {
        if (packet.Amount > 0)
            Add(basePacket, SniffEventType.ExperienceGained, packet.Victim).Count = packet.Amount;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketLevelUp packet)
    {
        Add(basePacket, SniffEventType.LevelUp, null).Value = packet.Level;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketExploration packet)
    {
        var e = Add(basePacket, SniffEventType.AreaExplored, null);
        e.Id = packet.Area;
        e.Count = packet.Experience;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketLearnedSpells packet)
    {
        if (!packet.IsSilent)
            foreach (var spell in packet.Spells.AsSpan())
                Add(basePacket, SniffEventType.SpellLearned, null).Spell = spell;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientAreaTrigger packet)
    {
        var e = Add(basePacket, packet.Enter ? SniffEventType.PlayerEnterAreatrigger : SniffEventType.PlayerLeaveAreatrigger, null);
        e.Id = packet.AreaTrigger;
        return base.Process(in basePacket, in packet);
    }

    private List<uint>? phases;
    private readonly ObjectPhaseTracker<UniversalGuid> objectPhases = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPhaseShift packet)
    {
        var e = Add(basePacket, SniffEventType.PhaseShift, null);
        e.Phases = packet.Phases.AsSpan().ToArray().ToList();
        if (phases != null)
        {
            var added = e.Phases.Except(phases).ToList();
            var removed = phases.Except(e.Phases).ToList();
            e.PhasesAdded = added.Count > 0 ? added : null;
            e.PhasesRemoved = removed.Count > 0 ? removed : null;
            objectPhases.PhasesChanged(e.TimeMs, e.PhasesAdded, e.PhasesRemoved);
        }
        phases = e.Phases;
        return base.Process(in basePacket, in packet);
    }

}
