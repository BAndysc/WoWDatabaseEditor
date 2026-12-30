using System.Collections.Generic;
using WDE.Common.Database;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <content>Lines, emotes, sounds and scenes.</content>
public unsafe partial class SniffEventCollector
{
    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketChat packet)
    {
        if (packet.IsAddonMessage())
            return false;
        // the client knows many from before and doesn't ask: who speaks is named, too
        if (packet.Sender.Entry != 0 && packet.Sender.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle && packet.SenderName.ToString() is { Length: > 0 } speaker)
            CreatureNames.TryAdd(packet.Sender.Entry, speaker);
        var e = Add(basePacket, SniffEventType.Chat, packet.Sender);
        var text = chatProcessor.GetTextForChar(basePacket);
        var language = (SpokenLanguage)packet.Language;
        if (e.IsOfCreature && (!SpokenLanguages.IsUnderstood(language, RaceOfPlayer()) || text != null && SpokenLanguages.IsOfRandomWords(language, text)))
            e.UnclearText = text;
        else
            e.Text = text;
        e.ChatType = packet.Type;
        e.Language = packet.Language != 0 ? packet.Language : null;
        e.Emote = chatProcessor.GetEmoteForChat(basePacket);
        e.Sound = chatProcessor.GetSoundForChat(basePacket);
        e.Target = Guid(packet.Target);
        e.HealthPct = HealthOf(packet.Sender);
        return base.Process(in basePacket, in packet);
    }

    private CharacterRaces RaceOfPlayer() => PlayerGuid is { } player ? SpokenLanguages.RaceOf((byte)updateObjectFollower.GetIntOrDefault(player, UpdateFields.UnitBytes0, 0)) : CharacterRaces.None;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryCreatureResponse packet)
    {
        if (packet.HasData && packet.Name.ToString() is { Length: > 0 } name)
            CreatureNames[packet.Entry] = name;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryCreatureResponses packet)
    {
        foreach (ref readonly var response in packet.Responses.AsSpan())
            if (response.HasData && response.Name.ToString() is { Length: > 0 } name)
                CreatureNames[response.Entry] = name;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryGameObjectResponse packet)
    {
        if (packet.HasData && packet.Name.ToString() is { Length: > 0 } name)
            GameObjectNames[packet.Entry] = name;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketEmote packet)
    {
        if (chatProcessor.IsEmoteForChat(basePacket))
            return false;
        var e = Add(basePacket, SniffEventType.Emote, packet.Sender);
        e.Emote = packet.Emote;
        e.InCombat = IsInCombat(packet.Sender);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlaySound packet)
    {
        if (chatProcessor.IsSoundForChat(basePacket))
            return false;
        var e = Add(basePacket, SniffEventType.Sound, packet.Source);
        e.Sound = packet.Sound;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlayObjectSound packet)
    {
        // the voice of a line is in the line
        if (chatProcessor.IsSoundForChat(basePacket))
            return false;
        var e = Add(basePacket, SniffEventType.ObjectSound, packet.Source);
        e.Sound = packet.Sound;
        e.Target = Guid(packet.Target);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketOneShotAnimKit packet)
    {
        Add(basePacket, SniffEventType.AnimKitOneshot, packet.Unit).Id = packet.AnimKit;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSetAnimKit packet)
    {
        Add(basePacket, SniffEventType.AnimKitSet, packet.Unit).Id = packet.AnimKit;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlaySpellVisualKit packet)
    {
        var e = Add(basePacket, SniffEventType.SpellVisualKit, packet.Unit);
        e.Id = (uint)packet.KitRecId;
        e.DurationMs = packet.Duration;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlaySpellVisual packet)
    {
        var e = Add(basePacket, SniffEventType.SpellVisual, packet.Source);
        e.Id = packet.SpellVisual;
        if (!packet.Target.IsEmpty())
            e.Target = packet.Target.ToHexString();
        if (packet.TargetPosition.X != 0 || packet.TargetPosition.Y != 0)
            e.Position = Vec(packet.TargetPosition);
        return base.Process(in basePacket, in packet);
    }

    // the scenes which were played, only the first packet of a scene tells which one it is
    private readonly Dictionary<uint, uint> sceneInstances = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketScene packet)
    {
        var e = Add(basePacket, packet.Event switch
        {
            SceneEvent.ScenePlay => SniffEventType.ScenePlay,
            SceneEvent.SceneTrigger => SniffEventType.SceneTrigger,
            SceneEvent.SceneComplete => SniffEventType.SceneComplete,
            SceneEvent.SceneSkipped => SniffEventType.SceneSkipped,
            _ => SniffEventType.SceneCancel
        }, null);
        if (packet.Event == SceneEvent.ScenePlay)
        {
            sceneInstances[packet.InstanceId] = packet.SceneId;
            e.Position = Vec(packet.Position);
            e.Orientation = packet.Facing;
            e.Text = $"script package {packet.ScriptPackageId}, flags {packet.Flags}" + (packet.Movie != 0 ? $", movie {packet.Movie}" : "");
        }
        else if (packet.Event == SceneEvent.SceneTrigger)
            e.Text = packet.Trigger.ToString();
        if (sceneInstances.TryGetValue(packet.InstanceId, out var scene) && scene != 0)
            e.Id = scene;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketTriggerMovie packet)
    {
        Add(basePacket, packet.IsCinematic ? SniffEventType.Cinematic : SniffEventType.Movie, null).Id = packet.Id;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlayMusic packet)
    {
        Add(basePacket, SniffEventType.Music, packet.Target).Sound = packet.Music;
        return base.Process(in basePacket, in packet);
    }

}
