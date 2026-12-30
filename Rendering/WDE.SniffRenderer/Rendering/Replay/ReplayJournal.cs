using System.Text;
using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.MapRenderer.Managers.Entities;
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
    Cast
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
    // what the text is made of: a text, an update of the player, or a cast, by the kind
    internal int Source { get; init; }
}

/// <summary>Everything that was said, what the player did and which spells creatures cast, of the whole sniff in the order
/// of time. The texts are made when somebody asks for them: a long sniff has many thousand casts.</summary>
public sealed class ReplayJournal
{
    private static readonly Vector4 CastColor = new(0.55f, 0.75f, 1, 1);
    private static readonly Vector4 QuestColor = new(1, 0.85f, 0.3f, 1);
    private static readonly Vector4 LootColor = new(0.6f, 0.9f, 0.55f, 1);
    private static readonly Vector4 ExperienceColor = new(0.72f, 0.6f, 1, 1);
    private static readonly Vector4 PlayerColor = new(0.85f, 0.85f, 0.88f, 1);

    private readonly SniffReplay replay;
    private readonly ReplayNames names;
    private readonly List<JournalLine> lines = new();
    private readonly string?[] texts;

    public ReplayJournal(SniffReplay replay, ReplayNames names)
    {
        this.replay = replay;
        this.names = names;
        foreach (var (guid, obj) in replay.AllObjects)
        {
            for (int i = 0; i < obj.Chats.Count; ++i)
            {
                var (time, message) = obj.Chats.GetEntry(i);
                if (!message.IsEmpty)
                    lines.Add(new JournalLine(time, message.PacketId, JournalLineKind.Speech, guid, 0, message.TextType.GetTextColor()) { Source = i });
            }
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

    public int Count => lines.Count;

    public JournalLine this[int index] => lines[index];

    /// <summary>The last line of what has happened until a time, -1 when nothing has</summary>
    public int LastUntil(long time) => lines.LastUntil(time, static line => line.Time);

    public string GetText(int index) => texts[index] ??= Describe(lines[index]);

    /// <summary>What was said, with the names in it</summary>
    public string Fill(in ChatMessage message, UniversalGuid speaker, long time)
    {
        var player = replay.AllObjects.GetValueOrDefault(replay.PlayerGuid)?.Appearance.GetValueAt(time);
        return ChatText.Fill(message.Text, names.Of(speaker), names.Of(replay.PlayerGuid), player?.Sex == 1, player?.Race ?? 0, player?.Class ?? 0);
    }

    private string Describe(in JournalLine line)
    {
        switch (line.Kind)
        {
            case JournalLineKind.Speech:
                var message = replay.AllObjects[line.Actor].Chats.GetEntry(line.Source).Value;
                var text = Fill(in message, line.Actor, line.Time);
                // the text of an emote has the name in it
                return message.TextType is CreatureTextType.Emote or CreatureTextType.BossEmote ? text : $"{names.WithEntry(line.Actor)}: {text}";
            case JournalLineKind.Cast:
                return $"{names.WithEntry(line.Actor)} casts {names.OfSpell(line.Spell)} ({line.Spell})";
            default:
                return Describe(line.Time, replay.PlayerUpdates.GetEntry(line.Source).Value);
        }
    }

    private static bool IsTold(in PlayerUpdate update) => update.UpdateKind != PlayerUpdateKind.None && update.UpdateKind switch
    {
        PlayerUpdateKind.Looted => update.Loot != null,
        PlayerUpdateKind.ItemGained => update.Gain is { FromLoot: false }, // the line of the loot has it
        _ => true
    };

    private static Vector4 ColorOf(PlayerUpdateKind kind) => kind switch
    {
        PlayerUpdateKind.QuestAccepted or PlayerUpdateKind.QuestCompleted or PlayerUpdateKind.QuestRewarded or PlayerUpdateKind.QuestFailed or PlayerUpdateKind.QuestCredit => QuestColor,
        PlayerUpdateKind.Looted or PlayerUpdateKind.ItemGained => LootColor,
        PlayerUpdateKind.ExperienceGained or PlayerUpdateKind.LevelGained => ExperienceColor,
        _ => PlayerColor
    };

    private string Describe(long time, in PlayerUpdate update) => update.UpdateKind switch
    {
        PlayerUpdateKind.QuestAccepted => $"Quest {names.OfQuest(update.QuestId)} ({update.QuestId}) accepted",
        PlayerUpdateKind.QuestFailed => $"Quest {names.OfQuest(update.QuestId)} ({update.QuestId}) failed",
        PlayerUpdateKind.QuestCompleted => $"Quest {names.OfQuest(update.QuestId)} ({update.QuestId}) completed",
        PlayerUpdateKind.QuestRewarded => $"Quest {names.OfQuest(update.QuestId)} ({update.QuestId}) rewarded",
        PlayerUpdateKind.GossipSelected => $"Selected gossip: {update.Text}",
        PlayerUpdateKind.UseItem => $"Used item and cast spell: {names.OfSpell(update.SpellId)} ({update.SpellId})",
        PlayerUpdateKind.UseGameObject => $"Used game object: {names.WithEntry(update.GameObject)}{names.OutcomeOf(time, update.GameObject)}",
        PlayerUpdateKind.SpellClicked => $"Clicked {names.WithEntry(update.GameObject)}{names.OutcomeOf(time, update.GameObject)}",
        PlayerUpdateKind.GossipOpened => $"Talked to {names.WithEntry(update.GameObject)}",
        PlayerUpdateKind.Looted => DescribeLoot(update.Loot!),
        PlayerUpdateKind.QuestCredit => $"{names.OfCredit(update.QuestId, update.Credit!)} ({names.OfQuest(update.QuestId)}, {update.QuestId})",
        PlayerUpdateKind.ItemGained => $"Got {names.OfLoot(update.Gain!.Item)} ({update.Gain.Item.Item}){(update.Gain.Item.Count > 1 ? " x" + update.Gain.Item.Count : "")}",
        PlayerUpdateKind.ExperienceGained => update.GameObject.IsEmpty() ? $"{update.Amount} experience" : $"{update.Amount} experience for {names.WithEntry(update.GameObject)}",
        PlayerUpdateKind.LevelGained => $"Reached level {update.Amount}",
        PlayerUpdateKind.TextEmote => update.GameObject.IsEmpty() ? $"Emote: {names.OfTextEmote(update.TextEmoteId)}" : $"Emote: {names.OfTextEmote(update.TextEmoteId)} at {names.WithEntry(update.GameObject)}",
        _ => ""
    };

    private string DescribeLoot(SniffLoot loot)
    {
        var text = new StringBuilder(loot.Owner.Entry == 0 ? "Loot: " : $"Loot of {names.WithEntry(loot.Owner)}: ");
        var isFirst = true;
        foreach (var item in loot.Items)
        {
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
