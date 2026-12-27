using System.Text;
using TheEngine.ECS;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.MapRenderer.Managers.Entities;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

public struct ReplaySpeech : IComponentData
{
    /// <summary>Which of the recorded texts is shown, -1 = none was looked at yet</summary>
    public int Shown;

    public static ReplaySpeech Create() => new() { Shown = -1 };
}

/// <summary>Shows what the units say, above them and in the chat window, and writes there what the player did.</summary>
public sealed class ReplaySpeechSystem
{
    private const string UnknownName = "unknown";

    private readonly ReplayScene scene;
    private readonly ReplayChatWindow chat;
    private readonly ICachedDatabaseProvider databaseProvider;
    private readonly ISpellService spellService;
    private int shownPlayerUpdate = -1;

    public ReplaySpeechSystem(ReplayScene scene, ReplayChatWindow chat, ICachedDatabaseProvider databaseProvider, ISpellService spellService)
    {
        this.scene = scene;
        this.chat = chat;
        this.databaseProvider = databaseProvider;
        this.spellService = spellService;
    }

    public void Update(in ReplayClock clock)
    {
        // a jump back in time (the slider, a new start): the chat log must not keep lines from the "future";
        // reverse playback keeps its log
        if (clock.Time < clock.ShownTime && !(clock.Playing && clock.Speed < 0))
            chat.Clear();

        UpdatePlayer(in clock);
        foreach (var index in scene.Units)
        {
            var chats = scene.GetObject(index).Chats;
            ref var speech = ref scene.Get<ReplaySpeech>(index);
            int current = Math.Max(0, chats.GetIndexAt(clock.Time));
            if (current == speech.Shown && !clock.Jumped)
                continue;
            speech.Shown = current;
            var message = chats.GetEntry(current).Value;
            if (message.IsEmpty)
                scene.GetUnit(index).StopSaying();
            else
                Say(index, in message, clock.Time);
        }
    }

    private void Say(int index, in ChatMessage message, long time)
    {
        var replay = scene.Replay;
        var guid = scene.GetGuid(index);
        var speaker = guid.Type is UniversalHighGuid.Player ? null : databaseProvider.GetCachedCreatureTemplate(replay.GetEntry(guid));
        var speakerName = speaker?.Name ?? (guid.Type is UniversalHighGuid.Player
            ? replay.PlayerNames.GetValueOrDefault(guid) ?? "Player"
            : replay.CreatureNames.GetValueOrDefault(replay.GetEntry(guid)) ?? "Creature");
        var player = replay.AllObjects.GetValueOrDefault(replay.PlayerGuid)?.Appearance.GetValueAt(time);
        var text = ChatText.Fill(message.Text, speakerName, replay.PlayerNames.GetValueOrDefault(replay.PlayerGuid) ?? "Player",
            player?.Sex == 1, player?.Race ?? 0, player?.Class ?? 0);
        scene.GetUnit(index).Say(message.TextType, text);
        // the text of an emote has the name in it
        if (message.TextType is CreatureTextType.Emote or CreatureTextType.BossEmote)
            chat.AddMessage(message.TextType, text);
        else if (speaker != null)
            chat.AddMessage(message.TextType, $"{speakerName} ({speaker.Entry}): {text}");
        else
            chat.AddMessage(message.TextType, $"{speakerName}: {text}");
    }

    private void UpdatePlayer(in ReplayClock clock)
    {
        var updates = scene.Replay.PlayerUpdates;
        int current = Math.Max(0, updates.GetIndexAt(clock.Time));
        if (current == shownPlayerUpdate && !clock.Jumped)
            return;
        // a step can have more than one
        int first = clock.Steady && !clock.Jumped && shownPlayerUpdate >= 0 && shownPlayerUpdate < current ? shownPlayerUpdate + 1 : current;
        shownPlayerUpdate = current;
        for (int i = first; i <= current; ++i)
        {
            if (Describe(updates.GetEntry(i).Value) is { } text)
                chat.AddMessage(0, text);
        }
    }

    private string? Describe(in PlayerUpdate update)
    {
        switch (update.UpdateKind)
        {
            case PlayerUpdateKind.QuestAccepted:
                return $"Quest {QuestName(update.QuestId)} ({update.QuestId}) accepted";
            case PlayerUpdateKind.QuestFailed:
                return $"Quest {QuestName(update.QuestId)} ({update.QuestId}) failed";
            case PlayerUpdateKind.QuestCompleted:
                return $"Quest {QuestName(update.QuestId)} ({update.QuestId}) completed";
            case PlayerUpdateKind.QuestRewarded:
                return $"Quest {QuestName(update.QuestId)} ({update.QuestId}) rewarded";
            case PlayerUpdateKind.GossipSelected:
                return $"Selected gossip: {update.Text}";
            case PlayerUpdateKind.UseItem:
                return spellService.Exists(update.SpellId) && spellService.GetName(update.SpellId) is { } spellName
                    ? $"Used item and cast spell: {spellName} ({update.SpellId})"
                    : $"Used item and cast spell: {update.SpellId}";
            case PlayerUpdateKind.UseGameObject:
                return $"Used game object: {databaseProvider.GetCachedGameObjectTemplate(update.GameObject.Entry)?.Name ?? scene.Replay.GameObjectNames.GetValueOrDefault(update.GameObject.Entry) ?? UnknownName} ({update.GameObject.Entry})";
            case PlayerUpdateKind.Looted:
                return update.Loot == null ? null : DescribeLoot(update.Loot);
            default:
                return null;
        }
    }

    private string DescribeLoot(SniffLoot loot)
    {
        var replay = scene.Replay;
        var entry = loot.Owner.Entry;
        var owner = loot.Owner.Type is UniversalHighGuid.GameObject
            ? databaseProvider.GetCachedGameObjectTemplate(entry)?.Name ?? replay.GameObjectNames.GetValueOrDefault(entry)
            : databaseProvider.GetCachedCreatureTemplate(entry)?.Name ?? replay.CreatureNames.GetValueOrDefault(entry);
        var text = new StringBuilder(entry == 0 ? "Loot: " : $"Loot of {owner ?? UnknownName} ({entry}): ");
        var isFirst = true;
        foreach (var item in loot.Items)
        {
            text.Append(isFirst ? "" : ", ").Append(replay.LootNames.GetValueOrDefault((item.Item, item.IsCurrency)) ?? (item.IsCurrency ? "currency" : "item"))
                .Append(" (").Append(item.Item).Append(')');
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

    private string QuestName(uint quest) => databaseProvider.GetCachedQuestTemplate(quest)?.Name ?? scene.Replay.QuestNames.GetValueOrDefault(quest) ?? UnknownName;
}
