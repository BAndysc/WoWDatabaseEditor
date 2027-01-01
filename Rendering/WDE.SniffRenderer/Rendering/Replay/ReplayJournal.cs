using System.Globalization;
using System.Text;
using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.MapRenderer.Managers.Entities;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

public enum JournalLineKind
{
    /// <summary>Somebody says something</summary>
    Speech,
    /// <summary>What the player did, or got</summary>
    Player,
    /// <summary>A creature starts to cast</summary>
    Cast,
    /// <summary>A creature becomes another one</summary>
    EntryChange,
    /// <summary>A sound, a scene, an area trigger of the player</summary>
    World,
    /// <summary>A world state changes: there can be very many of them, e.g. the clock of a battle</summary>
    WorldState
}

/// <summary>A thing which happened in the sniff, told in one line.</summary>
/// <param name="Time">of the replay</param>
/// <param name="Packet">which tells it, 0 = not known</param>
/// <param name="Kind">what it is about</param>
/// <param name="Actor">who did it, empty = nobody but the player can have done it</param>
/// <param name="Spell">which it is about, 0 = none</param>
/// <param name="Color">of the text</param>
public readonly record struct JournalLine(long Time, int Packet, JournalLineKind Kind, UniversalGuid Actor, uint Spell, Vector4 Color)
{
    // what the text is made of: a text, an update of the player, a cast, or an event of the world, by the kind
    internal int Source { get; init; }
    /// <summary>The actor was never shown: only what they said is known</summary>
    public bool IsUnseen { get; init; }
    // of what is said, 0 = no voice
    internal uint Voice { get; init; }
}

/// <summary>Everything that was said, what the player did and which spells creatures cast, of the whole sniff in the order
/// of time. The texts are made when somebody asks for them: a long sniff has many thousand casts.</summary>
public sealed class ReplayJournal
{
    private static readonly Vector4 CastColor = new(0.55f, 0.75f, 1, 1);
    private static readonly Vector4 QuestColor = new(1, 0.85f, 0.3f, 1);
    private static readonly Vector4 LootColor = new(0.6f, 0.9f, 0.55f, 1);
    private static readonly Vector4 ExperienceColor = new(0.72f, 0.6f, 1, 1);
    private static readonly Vector4 WorldColor = new(0.55f, 0.85f, 0.8f, 1);
    private static readonly Vector4 PlayerColor = new(0.85f, 0.85f, 0.88f, 1);

    private readonly SniffReplay replay;
    private readonly ReplayNames names;
    private readonly List<JournalLine> lines = new();
    private readonly string?[] texts;

    // the server sends the voice of a line right after or before the line
    private const long VoiceMs = 250;

    public ReplayJournal(SniffReplay replay, ReplayNames names)
    {
        this.replay = replay;
        this.names = names;
        var voices = AddWorldEvents();
        foreach (var (guid, obj) in replay.AllObjects)
        {
            for (int i = 0; i < obj.Chats.Count; ++i)
            {
                var (time, message) = obj.Chats.GetEntry(i);
                if (!message.IsEmpty)
                    lines.Add(new JournalLine(time, message.PacketId, JournalLineKind.Speech, guid, 0, message.TextType.GetTextColor())
                        { Source = i, Voice = voices.GetValueOrDefault((guid, i)) });
            }
            for (int i = 0; i < obj.EntryChanges.Count; ++i)
                if (obj.EntryChanges.GetEntry(i) is var (changed, change))
                    lines.Add(new JournalLine(changed, change.Packet, JournalLineKind.EntryChange, guid, 0, WorldColor) { Source = i });
        }
        for (int i = 0; i < replay.UnseenChats.Count; ++i)
        {
            var chat = replay.UnseenChats[i];
            if (!chat.Message.IsEmpty)
                lines.Add(new JournalLine(chat.Time, chat.Message.PacketId, JournalLineKind.Speech, chat.Speaker, 0, chat.Message.TextType.GetTextColor())
                    { Source = i, IsUnseen = true });
        }
        for (int i = 0; i < replay.PlayerUpdates.Count; ++i)
        {
            var (time, update) = replay.PlayerUpdates.GetEntry(i);
            if (IsTold(in update))
                lines.Add(new JournalLine(time, update.PacketId, JournalLineKind.Player, update.Loot?.Owner ?? update.GameObject, 
                    update.UpdateKind == PlayerUpdateKind.UseItem ? update.SpellId : 0, ColorOf(update.UpdateKind)) { Source = i });
        }
        for (int i = 0; i < replay.SpellCasts.Count; ++i)
        {
            var cast = replay.SpellCasts[i];
            if (cast.Caster.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle or UniversalHighGuid.Pet)
                lines.Add(new JournalLine(cast.StartTime, cast.Packet, JournalLineKind.Cast, cast.Caster, cast.Spell, CastColor) { Source = i });
        }
        lines.Sort(static (a, b) => a.Time != b.Time ? a.Time.CompareTo(b.Time) : a.Packet.CompareTo(b.Packet));
        texts = new string?[lines.Count];
    }

    /// <summary>Lines for all but the voices, which belong to what is said: by who says it and which of their texts it is</summary>
    private Dictionary<(UniversalGuid Speaker, int Text), uint> AddWorldEvents()
    {
        var voices = new Dictionary<(UniversalGuid, int), uint>();
        for (int i = 0; i < replay.WorldEvents.Count; ++i)
        {
            var (time, worldEvent) = replay.WorldEvents.GetEntry(i);
            if (worldEvent.Kind == SniffWorldEventKind.Sound && replay.AllObjects.TryGetValue(worldEvent.Source, out var speaker) &&
                FindText(worldEvent.Source, speaker, time, voices) is var text and >= 0)
                voices[(worldEvent.Source, text)] = worldEvent.Id;
            else
                lines.Add(new JournalLine(time, worldEvent.Packet, worldEvent.Kind == SniffWorldEventKind.WorldState ? JournalLineKind.WorldState : JournalLineKind.World,
                    worldEvent.Source, 0, WorldColor) { Source = i });
        }
        return voices;
    }

    // the line of a voice, -1 = none: the one before it, unless that has its voice already, else the one after it
    private static int FindText(UniversalGuid guid, SniffObject speaker, long time, Dictionary<(UniversalGuid, int), uint> voices)
    {
        int before = speaker.Chats.GetIndexAt(time);
        if (IsSaidAt(before) && !voices.ContainsKey((guid, before)))
            return before;
        return IsSaidAt(before + 1) ? before + 1 : -1;

        bool IsSaidAt(int text) => text >= 0 && text < speaker.Chats.Count && speaker.Chats.GetEntry(text) is var (said, message) &&
                                   !message.IsEmpty && Math.Abs(time - said) <= VoiceMs;
    }

    public int Count => lines.Count;

    public JournalLine this[int index] => lines[index];

    /// <summary>The last line of what has happened until a time, -1 when nothing has</summary>
    public int LastUntil(long time) => lines.LastUntil(time, static line => line.Time);

    public string GetText(int index) => texts[index] ??= Describe(lines[index]);

    private const int LongestNpcText = 200;

    private string DescribeMenu(long time, UniversalGuid npc, SniffGossipMenu menu)
    {
        var text = new StringBuilder($"Menu {menu.Menu}, text {menu.Text}");
        if (replay.NpcTexts.TryGetValue(menu.Text, out var says))
            text.Append(DescribeSaid(time, npc, says));
        foreach (var option in menu.Options)
            text.Append($"\n   {option.Index}: {option.Text}");
        foreach (var quest in menu.Quests)
            text.Append($"\n   Quest {names.OfQuest(quest)} ({quest})");
        return text.ToString();
    }

    /// <summary>The beginning of a long text, for the end of a line</summary>
    private string DescribeSaid(long time, UniversalGuid npc, string? says)
    {
        if (string.IsNullOrEmpty(says))
            return "";
        says = Fill(says, npc, time).ReplaceLineEndings(" ");
        return says.Length > LongestNpcText ? $": {says.AsSpan(0, LongestNpcText)}..." : $": {says}";
    }

    /// <summary>What was said, with the names in it</summary>
    public string Fill(in ChatMessage message, UniversalGuid speaker, long time) => Fill(message.Text, speaker, time);

    private string Fill(string text, UniversalGuid speaker, long time)
    {
        var player = replay.AllObjects.GetValueOrDefault(replay.PlayerGuid)?.Appearance.GetValueAt(time);
        return ChatText.Fill(text, names.Of(speaker, time), names.Of(replay.PlayerGuid), player?.Sex == 1, player?.Race ?? 0, player?.Class ?? 0);
    }

    private string Describe(in JournalLine line)
    {
        switch (line.Kind)
        {
            case JournalLineKind.Speech:
                var message = line.IsUnseen ? replay.UnseenChats[line.Source].Message : replay.AllObjects[line.Actor].Chats.GetEntry(line.Source).Value;
                var text = Fill(in message, line.Actor, line.Time);
                // the text of an emote has the name in it
                if (line.Voice != 0)
                    text += $" [sound {names.OfSound(line.Voice)}]";
                return message.TextType is CreatureTextType.Emote or CreatureTextType.BossEmote ? text : $"{names.WithEntry(line.Actor, line.Time)}: {text}";
            case JournalLineKind.Cast:
                return $"{names.WithEntry(line.Actor, line.Time)} casts {names.OfSpell(line.Spell)} ({line.Spell})";
            case JournalLineKind.EntryChange:
                return $"{names.WithEntry(line.Actor, line.Time - 1)} becomes {names.WithEntry(line.Actor, line.Time)}";
            case JournalLineKind.World or JournalLineKind.WorldState:
                return Describe(line.Time, replay.WorldEvents.GetEntry(line.Source).Value);
            default:
                return Describe(line.Time, replay.PlayerUpdates.GetEntry(line.Source).Value);
        }
    }

    private static bool IsTold(in PlayerUpdate update) => update.UpdateKind != PlayerUpdateKind.None && update.UpdateKind switch
    {
        PlayerUpdateKind.Looted => update.Loot != null,
        PlayerUpdateKind.ItemGained => update.Gain is { FromLoot: false }, // the line of the loot has it
        PlayerUpdateKind.TextEmote => !TextEmotes.IsByClient(update.TextEmoteId),
        _ => true
    };

    private static Vector4 ColorOf(PlayerUpdateKind kind) => kind switch
    {
        PlayerUpdateKind.QuestAccepted or PlayerUpdateKind.QuestCompleted or PlayerUpdateKind.QuestRewarded or PlayerUpdateKind.QuestFailed or PlayerUpdateKind.QuestCredit => QuestColor,
        PlayerUpdateKind.Looted or PlayerUpdateKind.ItemGained => LootColor,
        PlayerUpdateKind.ExperienceGained or PlayerUpdateKind.LevelGained or PlayerUpdateKind.AreaExplored or PlayerUpdateKind.SpellLearned => ExperienceColor,
        _ => PlayerColor
    };

    private string Describe(long time, in PlayerUpdate update) => update.UpdateKind switch
    {
        PlayerUpdateKind.QuestAccepted => $"Quest {names.OfQuest(update.QuestId)} ({update.QuestId}) accepted",
        PlayerUpdateKind.QuestFailed => $"Quest {names.OfQuest(update.QuestId)} ({update.QuestId}) failed",
        PlayerUpdateKind.QuestCompleted => $"Quest {names.OfQuest(update.QuestId)} ({update.QuestId}) completed",
        PlayerUpdateKind.QuestRewarded => $"Quest {names.OfQuest(update.QuestId)} ({update.QuestId}) rewarded",
        PlayerUpdateKind.GossipSelected => $"Selected gossip: {update.Text ?? $"option {update.OptionId}"}",
        PlayerUpdateKind.GossipShown => DescribeMenu(time, update.GameObject, update.Menu!),
        PlayerUpdateKind.VendorShown => DescribeVendor(update.VendorList!),
        PlayerUpdateKind.QuestOffered => $"Offered quest {names.OfQuest(update.QuestId)} ({update.QuestId})",
        PlayerUpdateKind.QuestAskedFor => $"Asked for quest {names.OfQuest(update.QuestId)} ({update.QuestId}){DescribeSaid(time, update.GameObject, update.Text)}",
        PlayerUpdateKind.QuestRewardOffered => $"Reward of quest {names.OfQuest(update.QuestId)} ({update.QuestId}){DescribeSaid(time, update.GameObject, update.Text)}",
        PlayerUpdateKind.PlaceShown => $"Shown on the map: {update.Text}",
        PlayerUpdateKind.Teleported => string.Create(CultureInfo.InvariantCulture, $"Teleported to {update.Place.X:0.#} {update.Place.Y:0.#} {update.Place.Z:0.#}{(update.OtherMap is { } map ? $" on map {map}" : "")}"),
        PlayerUpdateKind.UseItem => $"Used item and cast spell: {names.OfSpell(update.SpellId)} ({update.SpellId})",
        PlayerUpdateKind.UseGameObject => $"Used game object: {names.WithEntry(update.GameObject, time)}{names.OutcomeOf(time, update.GameObject)}",
        PlayerUpdateKind.SpellClicked => $"Clicked {names.WithEntry(update.GameObject, time)}{names.OutcomeOf(time, update.GameObject)}",
        PlayerUpdateKind.GossipOpened => $"Talked to {names.WithEntry(update.GameObject, time)}",
        PlayerUpdateKind.Looted => DescribeLoot(time, update.Loot!),
        PlayerUpdateKind.QuestCredit => $"{names.OfCredit(update.QuestId, update.Credit!)} ({names.OfQuest(update.QuestId)}, {update.QuestId})",
        PlayerUpdateKind.ItemGained => $"Got {names.OfLoot(update.Gain!.Item)} ({update.Gain.Item.Item}){(update.Gain.Item.Count > 1 ? " x" + update.Gain.Item.Count : "")}",
        PlayerUpdateKind.ExperienceGained => update.GameObject.IsEmpty() ? $"{update.Amount} experience" : $"{update.Amount} experience for {names.WithEntry(update.GameObject, time)}",
        PlayerUpdateKind.LevelGained => $"Reached level {update.Amount}",
        PlayerUpdateKind.AreaExplored => $"Discovered {names.OfArea(update.AreaId)} ({update.AreaId})",
        PlayerUpdateKind.SpellLearned => $"Learned {names.OfSpell(update.SpellId)} ({update.SpellId})",
        PlayerUpdateKind.TextEmote => update.GameObject.IsEmpty() ? $"Emote: {names.OfTextEmote(update.TextEmoteId)}" : $"Emote: {names.OfTextEmote(update.TextEmoteId)} at {names.WithEntry(update.GameObject, time)}",
        _ => ""
    };

    private string Describe(long time, in SniffWorldEvent worldEvent) => worldEvent.Kind switch
    {
        SniffWorldEventKind.Sound when !worldEvent.Source.IsEmpty() => $"Sound {names.OfSound(worldEvent.Id)} of {names.WithEntry(worldEvent.Source, time)}",
        SniffWorldEventKind.Sound => $"Sound {names.OfSound(worldEvent.Id)}",
        SniffWorldEventKind.Music => $"Music {names.OfSound(worldEvent.Id)}",
        SniffWorldEventKind.WorldState => $"World state {worldEvent.Id} = {worldEvent.Value}",
        SniffWorldEventKind.AreaTriggerEntered => $"Entered area trigger {worldEvent.Id}",
        SniffWorldEventKind.AreaTriggerLeft => $"Left area trigger {worldEvent.Id}",
        SniffWorldEventKind.SceneStarted => worldEvent.Id != 0 ? $"Scene {worldEvent.Id} starts" : $"Scene of the package {worldEvent.Value} starts",
        SniffWorldEventKind.SceneTrigger => $"Scene {worldEvent.Id} tells: {worldEvent.Text}",
        SniffWorldEventKind.SceneEnded => $"Scene {worldEvent.Id} ends",
        SniffWorldEventKind.Movie => $"Movie {worldEvent.Id}",
        SniffWorldEventKind.Cinematic => $"Cinematic {worldEvent.Id}",
        _ => ""
    };

    // a vendor can have more than a hundred
    private const int MostVendorItems = 15;

    private string DescribeVendor(SniffVendorList list)
    {
        if (list.Items.Count == 0)
            return $"{names.OfCreature(list.Entry)} ({list.Entry}) sells nothing to the player";
        var text = new StringBuilder($"{names.OfCreature(list.Entry)} ({list.Entry}) sells: ");
        for (int i = 0; i < Math.Min(list.Items.Count, MostVendorItems); ++i)
        {
            var (item, limit) = list.Items[i];
            text.Append(i == 0 ? "" : ", ").Append(names.OfLoot(item)).Append(" (").Append(item.Item).Append(')');
            if (limit > 0)
                text.Append(item.IsCurrency ? " x" : ", only ").Append(limit);
        }
        if (list.Items.Count > MostVendorItems)
            text.Append(" and ").Append(list.Items.Count - MostVendorItems).Append(" more");
        return text.ToString();
    }

    private string DescribeLoot(long time, SniffLoot loot)
    {
        var text = new StringBuilder(loot.Owner.Entry == 0 ? "Loot: " : $"Loot of {names.WithEntry(loot.Owner, time)}: ");
        var isFirst = true;
        // (the same can lie there in several parts)
        foreach (var parts in loot.Items.GroupBy(item => (item.Item, item.IsCurrency)))
        {
            var item = parts.First() with { Count = (uint)parts.Sum(part => part.Count) };
            text.Append(isFirst ? "" : ", ").Append(names.OfLoot(item)).Append(" (").Append(item.Item).Append(')');
            if (item.Count > 1)
                text.Append(" x").Append(item.Count);
            isFirst = false;
        }
        if (loot.Coins > 0)
        {
            text.Append(isFirst ? "" : ", ");
            uint gold = loot.Coins / 10000, silver = loot.Coins / 100 % 100, copper = loot.Coins % 100;
            if (gold > 0)
                text.Append(gold).Append("g ");
            if (silver > 0)
                text.Append(silver).Append("s ");
            if (copper > 0)
                text.Append(copper).Append('c');
        }
        return text.ToString().TrimEnd();
    }
}
