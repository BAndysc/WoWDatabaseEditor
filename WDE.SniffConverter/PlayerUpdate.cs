using WDE.PacketViewer.Utils;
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
    /// <param name="packetId">which tells it</param>
    /// <param name="option">the number of the option in its menu</param>
    /// <param name="text">of the option, null when the sniff doesn't have it</param>
    /// <param name="source">whose menu it is</param>
    public static PlayerUpdate GossipSelected(int packetId, uint option, string? text, UniversalGuid source) => new(packetId, PlayerUpdateKind.GossipSelected, option, text, source);
    public static PlayerUpdate GossipShown(int packetId, SniffGossipMenu menu, UniversalGuid source) => new(packetId, PlayerUpdateKind.GossipShown, guid: source) { Menu = menu };
    public static PlayerUpdate VendorShown(int packetId, SniffVendorList list, UniversalGuid source) => new(packetId, PlayerUpdateKind.VendorShown, guid: source) { VendorList = list };
    /// <param name="packetId">which tells it</param>
    /// <param name="window">the kind of the window</param>
    /// <param name="questId">which it is about</param>
    /// <param name="text">what the npc says there, null when the sniff doesn't have it</param>
    /// <param name="source">who has the quest</param>
    public static PlayerUpdate QuestWindow(int packetId, PlayerUpdateKind window, uint questId, string? text, UniversalGuid source) => new(packetId, window, questId, text, source);
    public static PlayerUpdate PlaceShown(int packetId, string name) => new(packetId, PlayerUpdateKind.PlaceShown, text: name);
    /// <param name="packetId">which tells it</param>
    /// <param name="place">where the player is from then on</param>
    /// <param name="map">another one, null = the player stays on the map</param>
    public static PlayerUpdate Teleported(int packetId, Vector3 place, uint? map) => new(packetId, PlayerUpdateKind.Teleported) { Place = place, OtherMap = map };
    public static PlayerUpdate UseItem(int packetId, uint spellId) => new(packetId, PlayerUpdateKind.UseItem, spellId);
    public static PlayerUpdate UseGameObject(int packetId, UniversalGuid gameObject) => new(packetId, PlayerUpdateKind.UseGameObject, 0, null, gameObject);

    public static PlayerUpdate Looted(int packetId, SniffLoot loot) => new(packetId, PlayerUpdateKind.Looted) { Loot = loot };

    public static PlayerUpdate QuestCredit(int packetId, uint questId, SniffQuestCredit credit) => new(packetId, PlayerUpdateKind.QuestCredit, questId, guid: credit.Victim) { Credit = credit };
    public static PlayerUpdate ItemGained(int packetId, SniffItemGain gain) => new(packetId, PlayerUpdateKind.ItemGained) { Gain = gain };
    public static PlayerUpdate ExperienceGained(int packetId, uint amount, UniversalGuid victim) => new(packetId, PlayerUpdateKind.ExperienceGained, amount, guid: victim);
    public static PlayerUpdate LevelGained(int packetId, uint level) => new(packetId, PlayerUpdateKind.LevelGained, level);
    public static PlayerUpdate AreaExplored(int packetId, uint area) => new(packetId, PlayerUpdateKind.AreaExplored, area);
    public static PlayerUpdate SpellLearned(int packetId, uint spell) => new(packetId, PlayerUpdateKind.SpellLearned, spell);
    public static PlayerUpdate TextEmote(int packetId, uint textEmote, UniversalGuid target) => new(packetId, PlayerUpdateKind.TextEmote, textEmote, guid: target);

    public static PlayerUpdate SpellClicked(int packetId, UniversalGuid creature) => new(packetId, PlayerUpdateKind.SpellClicked, guid: creature);
    public static PlayerUpdate GossipOpened(int packetId, UniversalGuid source) => new(packetId, PlayerUpdateKind.GossipOpened, guid: source);

    private readonly uint number;

    public int PacketId { get; }
    public PlayerUpdateKind UpdateKind { get; }
    public uint QuestId => number;
    public uint SpellId => number;
    public uint AreaId => number;
    /// <summary>How much experience, or which level</summary>
    public uint Amount => number;
    /// <summary>Which of the options of a menu was chosen</summary>
    public uint OptionId => number;
    /// <summary>A row of EmotesText.dbc</summary>
    public uint TextEmoteId => number;
    public string? Text { get; }
    /// <summary>What was used, killed or waved at</summary>
    public UniversalGuid GameObject { get; init; }
    /// <summary>Did the player click on something in the world?</summary>
    public bool IsClick => UpdateKind is PlayerUpdateKind.SpellClicked or PlayerUpdateKind.GossipOpened or PlayerUpdateKind.GossipSelected or
        PlayerUpdateKind.UseGameObject or PlayerUpdateKind.TextEmote && !GameObject.IsEmpty();
    /// <summary>Where the player was teleported to</summary>
    public Vector3 Place { get; private init; }
    public uint? OtherMap { get; private init; }
    public SniffLoot? Loot { get; private init; }
    public SniffQuestCredit? Credit { get; private init; }
    public SniffGossipMenu? Menu { get; private init; }
    public SniffVendorList? VendorList { get; private init; }
    public SniffItemGain? Gain { get; private init; }
}