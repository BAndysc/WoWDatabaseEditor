using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

// spell_area per core family: 3.3.5 Trinity/AzerothCore have `autocast`, newer Trinity `flags` (1 = autocast), both with
// quest status masks; CMaNGOS has `autocast` and a `quest_start_active` switch
internal static class TrinityQuestStatusMask
{
    // 1 << QuestStatus: complete = 1, incomplete = 3, rewarded = 6
    private const int Complete = 1 << 1;
    private const int Incomplete = 1 << 3;
    private const int Failed = 1 << 5;
    private const int Rewarded = 1 << 6;
    private const int None = 1;
    public const int AnyGender = 2;

    /// <summary>The states of the end quest in which the aura stays.</summary>
    public static int End => None | Complete | Incomplete;

    public static int Of(PhaseQuestStates states) =>
        (states.HasFlag(PhaseQuestStates.Taken) ? Incomplete : 0) | (states.HasFlag(PhaseQuestStates.Complete) ? Complete : 0) |
        (states.HasFlag(PhaseQuestStates.Rewarded) ? Rewarded : 0);

    /// <summary>1 &lt;&lt; <see cref="PlayerQuestState"/></summary>
    public static int ToStates(long mask) =>
        ((mask & None) != 0 ? 1 << (int)PlayerQuestState.NotTaken : 0) |
        ((mask & Complete) != 0 ? 1 << (int)PlayerQuestState.Complete : 0) |
        ((mask & Incomplete) != 0 ? 1 << (int)PlayerQuestState.InProgress : 0) |
        ((mask & Failed) != 0 ? 1 << (int)PlayerQuestState.Failed : 0) |
        ((mask & Rewarded) != 0 ? 1 << (int)PlayerQuestState.Rewarded : 0);
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "Azeroth")]
internal class TrinityWrathSpellAreaQueryProvider : BaseInsertQueryProvider<SpellAreaUpdate>
{
    // the whole key: a row of the spell with other conditions stays
    protected override string[] RowKey => ["spell", "quest_start", "area", "aura_spell", "racemask", "gender"];

    protected override object Convert(SpellAreaUpdate area) => new
    {
        spell = area.Spell,
        area = area.Area,
        quest_start = area.QuestStart,
        quest_end = area.QuestEnd,
        aura_spell = 0,
        racemask = 0,
        gender = TrinityQuestStatusMask.AnyGender,
        autocast = 1,
        quest_start_status = TrinityQuestStatusMask.Of(area.QuestStartStates),
        quest_end_status = TrinityQuestStatusMask.End,
        __comment = area.Comment
    };

    public override DatabaseTable TableName => DatabaseTable.WorldTable("spell_area");
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata", "TrinityMaster")]
internal class TrinityCataSpellAreaQueryProvider : BaseInsertQueryProvider<SpellAreaUpdate>
{
    // the whole key: a row of the spell with other conditions stays
    protected override string[] RowKey => ["spell", "quest_start", "area", "aura_spell", "racemask", "gender"];

    protected override object Convert(SpellAreaUpdate area) => new
    {
        spell = area.Spell,
        area = area.Area,
        quest_start = area.QuestStart,
        quest_end = area.QuestEnd,
        aura_spell = 0,
        racemask = 0,
        gender = TrinityQuestStatusMask.AnyGender,
        flags = 1,
        quest_start_status = TrinityQuestStatusMask.Of(area.QuestStartStates),
        quest_end_status = TrinityQuestStatusMask.End,
        __comment = area.Comment
    };

    public override DatabaseTable TableName => DatabaseTable.WorldTable("spell_area");
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosSpellAreaQueryProvider : BaseInsertQueryProvider<SpellAreaUpdate>
{
    // the whole key: a row of the spell with other conditions stays
    protected override string[] RowKey => ["spell", "quest_start", "quest_start_active", "area", "aura_spell", "racemask", "gender"];

    protected override object Convert(SpellAreaUpdate area) => new
    {
        spell = area.Spell,
        area = area.Area,
        quest_start = area.QuestStart,
        quest_start_active = area.QuestStartStates.HasFlag(PhaseQuestStates.Taken) ? 1 : 0,
        // (it can't end with the objectives, the reward is the next thing which ends it)
        quest_end = area.QuestEnd == 0 && !area.QuestStartStates.HasFlag(PhaseQuestStates.Rewarded) ? area.QuestStart : area.QuestEnd,
        aura_spell = 0,
        racemask = 0,
        gender = TrinityQuestStatusMask.AnyGender,
        autocast = 1,
        __comment = area.Comment
    };

    public override DatabaseTable TableName => DatabaseTable.WorldTable("spell_area");
}
