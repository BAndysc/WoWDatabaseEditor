using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

// The windows of the npcs.
public partial class SniffReplayBuilder
{
    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverRequestItems packet)
    {
        if (packet.QuestTitle.ToString() is { Length: > 0 } title)
            reply.QuestNames.TryAdd(packet.QuestId, title);
        ShowQuest(in basePacket, PlayerUpdateKind.QuestAskedFor, packet.QuestId, packet.CompletionText.ToString(), packet.QuestGiver,
            packet.EmoteType > 0 ? [new WindowEmote(packet.EmoteType, (uint)Math.Max(0, packet.EmoteDelay))] : []);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverQuestDetails packet)
    {
        ShowQuest(in basePacket, PlayerUpdateKind.QuestOffered, packet.QuestId, null, packet.QuestGiver, EmotesOf(packet.Emotes.AsSpan()));
        if (questStarters.Offered(in packet))
            AddAcceptedQuest(in basePacket, packet.QuestId);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverOfferReward packet)
    {
        ShowQuest(in basePacket, PlayerUpdateKind.QuestRewardOffered, packet.QuestId, packet.RewardText.ToString(), packet.QuestGiver, EmotesOf(packet.Emotes.AsSpan()));
        return base.Process(in basePacket, in packet);
    }

    private static WindowEmote[] EmotesOf(ReadOnlySpan<QuestEmote> emotes)
    {
        var played = new List<WindowEmote>(emotes.Length);
        foreach (ref readonly var emote in emotes)
            if (emote.Emote > 0)
                played.Add(new WindowEmote(emote.Emote, emote.Delay));
        return [.. played];
    }

    private (PlayerUpdateKind Window, uint Quest, long Time) questWindow;

    private void ShowQuest(ref readonly PacketBase basePacket, PlayerUpdateKind window, uint quest, string? text, UniversalGuid questGiver, WindowEmote[] emotes)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        bool isAgain = questWindow.Window == window && questWindow.Quest == quest && time - questWindow.Time < SameGossipMs;
        questWindow = (window, quest, time);
        if (!isInReplay || isAgain)
            return;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.QuestWindow(basePacket.Number, window, quest, string.IsNullOrEmpty(text) ? null : text, questGiver));
        AddWindowEmotes(basePacket.Number, time, questGiver, emotes);
    }

    private void AddWindowEmotes(int packet, long time, UniversalGuid npc, WindowEmote[] emotes)
    {
        if (emotes.Length > 0 && TryGetObject(npc, out var obj))
            obj.WindowEmotes.Add(time, new SniffWindowEmotes(packet, emotes));
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipPoi packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.PlaceShown(basePacket.Number, packet.Name.ToString() ?? ""));
        return base.Process(in basePacket, in packet);
    }

    // the menu which the player looks at, and since when
    private SniffGossipMenu? gossipMenu;
    private UniversalGuid gossipSource;
    private long gossipShownAt;

    // who clicks twice is answered twice
    private const long SameGossipMs = 2000;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipMessage packet)
    {
        var options = new SniffGossipOption[packet.Options.Count];
        for (int i = 0; i < options.Length; ++i)
            options[i] = new SniffGossipOption(packet.Options[i].OptionIndex, packet.Options[i].Text.ToString() ?? "");
        var quests = new uint[packet.Quests.Count];
        for (int i = 0; i < quests.Length; ++i)
        {
            quests[i] = packet.Quests[i].QuestId;
            if (packet.Quests[i].Title.ToString() is { Length: > 0 } title)
                reply.QuestNames.TryAdd(quests[i], title);
        }
        var menu = new SniffGossipMenu(packet.MenuId, packet.TextId, options, quests);

        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        bool isAgain = time - gossipShownAt < SameGossipMs && gossipSource.Equals(packet.GossipSource) && gossipMenu?.IsSameAs(menu) == true;
        (gossipMenu, gossipSource, gossipShownAt) = (menu, packet.GossipSource, time);
        if (isInReplay && !isAgain)
        {
            reply.PlayerUpdates.AddEvent(time, PlayerUpdate.GossipShown(basePacket.Number, menu, packet.GossipSource));
            if (npcTextEmotes.TryGetValue(menu.Text, out var emotes))
                AddWindowEmotes(basePacket.Number, time, packet.GossipSource, emotes);
            awaitsNpcText = emotes == null;
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipSelect packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.GossipSelected(basePacket.Number, packet.OptionId,
            gossipMenu?.Menu == packet.MenuId ? gossipMenu.FindOption(packet.OptionId) : null, packet.GossipUnit));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketNpcTextOld packet)
    {
        foreach (ref readonly var text in packet.Texts.AsSpan())
            AddNpcText(in basePacket, packet.Entry, new SaidText(text.Text0.ToString(), text.Text1.ToString(), EmotesOf(text.Emotes.AsSpan())));
        return base.Process(in basePacket, in packet);
    }

    // newer clients: a text is made of broadcast texts, which come in packets of their own, before it or after it
    private readonly Dictionary<uint, List<uint>> npcTextsOfBroadcasts = new();
    private readonly Dictionary<uint, SaidText> broadcastTexts = new();
    private readonly Dictionary<uint, WindowEmote[]> npcTextEmotes = new();
    // the client asks for a text when it is shown the first time
    private bool awaitsNpcText;

    private readonly record struct SaidText(string? Male, string? Female, WindowEmote[] Emotes);

    private static WindowEmote[] EmotesOf(ReadOnlySpan<BroadcastTextEmote> emotes)
    {
        var played = new List<WindowEmote>(emotes.Length);
        foreach (ref readonly var emote in emotes)
            if (emote.EmoteId > 0)
                played.Add(new WindowEmote((int)emote.EmoteId, emote.Delay));
        return [.. played];
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketNpcText packet)
    {
        foreach (ref readonly var text in packet.Texts.AsSpan())
        {
            if (text.BroadcastTextId == 0)
                continue;
            if (broadcastTexts.TryGetValue(text.BroadcastTextId, out var known))
                AddNpcText(in basePacket, packet.Entry, known);
            else if (npcTextsOfBroadcasts.TryGetValue(text.BroadcastTextId, out var waiting))
                waiting.Add(packet.Entry);
            else
                npcTextsOfBroadcasts[text.BroadcastTextId] = [packet.Entry];
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketDbReply packet)
    {
        if (packet.KindCase == PacketDbReply.KindOneofCase.BroadcastText)
        {
            var text = new SaidText(packet.BroadcastText.Text0.ToString(), packet.BroadcastText.Text1.ToString(), EmotesOf(packet.BroadcastText.Emotes.AsSpan()));
            broadcastTexts[packet.BroadcastText.Id] = text;
            if (npcTextsOfBroadcasts.Remove(packet.BroadcastText.Id, out var waiting))
                foreach (var npcText in waiting)
                    AddNpcText(in basePacket, npcText, text);
        }
        return base.Process(in basePacket, in packet);
    }

    // (of more texts to choose from the first one is enough)
    private void AddNpcText(ref readonly PacketBase basePacket, uint npcText, in SaidText said)
    {
        if ((string.IsNullOrEmpty(said.Male) ? said.Female : said.Male) is not { Length: > 0 } text || !reply.NpcTexts.TryAdd(npcText, text))
            return;
        npcTextEmotes[npcText] = said.Emotes;
        if (!awaitsNpcText || gossipMenu?.Text != npcText)
            return;
        awaitsNpcText = false;
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (isInReplay && time - gossipShownAt < SameGossipMs)
            AddWindowEmotes(basePacket.Number, time, gossipSource, said.Emotes);
    }

    private const uint VendorSellsCurrency = 2;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketVendorInventory packet)
    {
        var items = new SniffVendorItem[packet.Items.Count];
        for (int i = 0; i < items.Length; ++i)
            items[i] = new SniffVendorItem(new SniffLootItem(packet.Items[i].Item, packet.Items[i].Type == VendorSellsCurrency, 1), packet.Items[i].MaxCount);
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.VendorShown(basePacket.Number, new SniffVendorList(packet.Entry, items), FindVendor(packet.Entry)));
        return base.Process(in basePacket, in packet);
    }

    /// <summary>The packet tells only the entry.</summary>
    /// <returns>empty = it can be one of several</returns>
    private UniversalGuid FindVendor(uint entry)
    {
        if (gossipSource.Entry == entry)
            return gossipSource;
        UniversalGuid found = default;
        foreach (var guid in reply.AllObjects.Keys)
        {
            if (guid.Entry != entry || guid.Type is not (UniversalHighGuid.Creature or UniversalHighGuid.Vehicle))
                continue;
            if (!found.IsEmpty())
                return default;
            found = guid;
        }
        return found;
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipHello packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.GossipOpened(basePacket.Number, packet.GossipSource));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellClick packet)
    {
        actors.Add(packet.Target);
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.SpellClicked(basePacket.Number, packet.Target));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverStatus packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        foreach (ref readonly var status in packet.Statuses.AsSpan())
        {
            // the client asks for all of them again and again
            if (TryGetObject(status.Guid, out var obj) && (obj.QuestMark.Count == 0 || obj.QuestMark.LastValue != status.Mark))
                obj.QuestMark.Add(time, status.Mark);
        }
        return base.Process(in basePacket, in packet);
    }
}
