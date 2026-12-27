using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

public readonly record struct PlayerUpdate
{
    private PlayerUpdate(int packetId, PlayerUpdateKind updateKind, uint questId = 0, string? text = null, UniversalGuid? guid = null)
    {
        this.PacketId = packetId;
        UpdateKind = updateKind;
        number = questId;
        Text = text;
        GameObject = guid ?? default;
    }

    public static PlayerUpdate QuestAccepted(int packetId, uint questId) => new(packetId, PlayerUpdateKind.QuestAccepted, questId, null);
    public static PlayerUpdate QuestFailed(int packetId, uint questId) => new(packetId, PlayerUpdateKind.QuestFailed, questId, null);
    public static PlayerUpdate QuestCompleted(int packetId, uint questId) => new(packetId, PlayerUpdateKind.QuestCompleted, questId, null);
    public static PlayerUpdate QuestRewarded(int packetId, uint questId) => new(packetId, PlayerUpdateKind.QuestRewarded, questId, null);
    public static PlayerUpdate GossipSelected(int packetId, string? text) => new(packetId, PlayerUpdateKind.GossipSelected, 0, text);
    public static PlayerUpdate UseItem(int packetId, uint spellId) => new(packetId, PlayerUpdateKind.UseItem, spellId);
    public static PlayerUpdate UseGameObject(int packetId, UniversalGuid gameObject) => new(packetId, PlayerUpdateKind.UseGameObject, 0, null, gameObject);

    public static PlayerUpdate Looted(int packetId, SniffLoot loot) => new(packetId, PlayerUpdateKind.Looted) { Loot = loot };

    private readonly uint number;

    public int PacketId { get; }
    public PlayerUpdateKind UpdateKind { get; }
    public uint QuestId => number;
    public uint SpellId => number;
    public string? Text { get; }
    public UniversalGuid GameObject { get; init; }
    public SniffLoot? Loot { get; private init; }
}