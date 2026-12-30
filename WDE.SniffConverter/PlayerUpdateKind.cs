namespace WDE.SniffRenderer.Rendering;

public enum PlayerUpdateKind
{
    None,
    QuestAccepted,
    QuestFailed,
    QuestCompleted,
    QuestRewarded,
    GossipSelected,
    UseItem,
    UseGameObject,
    Looted,
    QuestCredit,
    ItemGained,
    ExperienceGained,
    LevelGained,
    /// <summary>For the first time</summary>
    AreaExplored,
    SpellLearned,
    TextEmote,
    SpellClicked,
    GossipOpened,
    GossipShown,
    /// <summary>A vendor shows what they sell</summary>
    VendorShown,
    /// <summary>The player can accept it</summary>
    QuestOffered,
    /// <summary>The npc asks whether it is done</summary>
    QuestAskedFor,
    /// <summary>The player can take the reward</summary>
    QuestRewardOffered,
    /// <summary>The server sets the player somewhere else</summary>
    Teleported,
    /// <summary>The npc puts a mark on the map</summary>
    PlaceShown
}