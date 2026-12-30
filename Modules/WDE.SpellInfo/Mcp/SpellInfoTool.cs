using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SpellInfo.Model;
using WDE.SpellInfo.Services;

namespace WDE.SpellInfo.Mcp;

public sealed class SpellInfoInput
{
    [Description("Spell id")]
    public uint SpellId { get; init; }
}

public sealed class SpellConditionDto
{
    public long SourceType { get; init; }
    public long SourceGroup { get; init; }
    public long ElseGroup { get; init; }
    public long ConditionType { get; init; }
    public long Target { get; init; }
    public long Value1 { get; init; }
    public long Value2 { get; init; }
    public bool Negative { get; init; }
    public string? Comment { get; init; }
}

public sealed class SpellInfoOutput
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public string? Subtext { get; init; }
    public string? Description { get; init; }
    public string? AuraDescription { get; init; }
    [Description("The description with its $ tokens substituted by the spell's values; conditions on talents/auras kept as ‹if ...› ‹else› ‹end›, run time values as [x% of Spell Power]")]
    public string? DescriptionText { get; init; }
    public string? AuraDescriptionText { get; init; }
    [Description("Sections of the spell's client data (only the values the spell uses), decoded: enum/flag names, times, ranges, linked spells/items/creatures")]
    public required List<SpellInfoSection> Sections { get; init; }
    [Description("Effects of the base difficulty: effect and aura type, then the effect's values (base points, targets A/B, misc values - e.g. summoned creature / kill credit -, radius, period, trigger spell...)")]
    public required List<SpellInfoEffect> Effects { get; init; }
    public List<SpellInfoEffect>? DifficultyEffects { get; init; }
    [Description("What the spell needs from the database and the database doesn't have. Omitted = nothing is missing")]
    public IReadOnlyList<string>? MissingInDatabase { get; init; }
    [Description("C++ spell scripts bound to the spell (spell_script_names) - a scripted spell is already handled in the core")]
    public List<string>? ScriptNames { get; init; }
    [Description("Conditions of the spell: source type 13 = implicit target conditions (sourceGroup = effect mask), 17 = cast conditions")]
    public List<SpellConditionDto>? Conditions { get; init; }
    [Description("SmartScripts that cast the spell (entryorguid/source_type and the action)")]
    public List<string>? CastBySmartScripts { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SpellInfoTool : McpTool<SpellInfoInput, SpellInfoOutput>
{
    private readonly ISpellInfoService spellInfoService;
    private readonly IMySqlExecutor worldExecutor;
    private readonly SpellDatabaseGaps gaps;

    public SpellInfoTool(ISpellInfoService spellInfoService, IMySqlExecutor worldExecutor, SpellDatabaseGaps gaps)
    {
        this.gaps = gaps;
        this.spellInfoService = spellInfoService;
        this.worldExecutor = worldExecutor;
    }

    public override string Name => "spell_info";
    public override string Description => "Returns what a spell does, from the client data (any client version the editor is configured for): name, description, then sections like SpellWork's spell info - family, school, attributes (named), targets, aura restrictions, requirements, cast time, duration, range, cooldowns, power, interrupts, procs - and every effect (effect and aura type, base points, implicit targets A/B, misc values with what they reference - e.g. summoned or kill credit creature -, radius, period, trigger spell). Plus the database side: C++ scripts bound to it (spell_script_names), its conditions (implicit targets/cast) and the SmartScripts that cast it. Use it to understand the spells seen in a sniff before scripting them.";

    // the database side, each part optional (a core without the table just leaves it out)
    private async Task<IDatabaseSelectResult?> TrySelect(string sql)
    {
        if (!worldExecutor.IsConnected)
            return null;
        try
        {
            return await worldExecutor.ExecuteSelectSql(sql);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static long L(IDatabaseSelectResult r, int row, int column) => r.IsNull(row, column) ? 0 : Convert.ToInt64(r.Value(row, column));

    protected override async Task<SpellInfoOutput> Execute(SpellInfoInput input, CancellationToken token)
    {
        var id = input.SpellId;
        // off the main thread: the first call opens the client data (and may fetch definitions)
        var schema = await Task.Run(() => spellInfoService.Schema, token);
        if (schema == null)
            throw new McpToolException("No client data: the DBC folder isn't configured (or doesn't exist) in the editor's DBC settings");
        var document = await Task.Run(() => spellInfoService.Get((int)id), token);
        if (document == null)
            throw new McpToolException($"Spell {id} doesn't exist in the client data");

        List<string>? scriptNames = null;
        if (await TrySelect($"SELECT `spell_id`, `ScriptName` FROM `spell_script_names` WHERE `spell_id` IN ({id}, -{id})") is { } names)
            scriptNames = names.Select(row => Convert.ToString(names.Value(row, 1)) + (L(names, row, 0) < 0 ? " (all ranks)" : "")).ToList();
        List<SpellConditionDto>? conditions = null;
        if (await TrySelect($"SELECT `SourceTypeOrReferenceId`, `SourceGroup`, `ElseGroup`, `ConditionTypeOrReference`, `ConditionTarget`, `ConditionValue1`, `ConditionValue2`, `NegativeCondition`, `Comment` FROM `conditions` WHERE `SourceTypeOrReferenceId` IN (13, 17) AND `SourceEntry` = {id}") is { } conds)
            conditions = conds.Select(row => new SpellConditionDto
            {
                SourceType = L(conds, row, 0), SourceGroup = L(conds, row, 1), ElseGroup = L(conds, row, 2),
                ConditionType = L(conds, row, 3), Target = L(conds, row, 4), Value1 = L(conds, row, 5), Value2 = L(conds, row, 6),
                Negative = L(conds, row, 7) != 0, Comment = conds.IsNull(row, 8) ? null : Convert.ToString(conds.Value(row, 8))
            }).ToList();
        List<string>? castBy = null;
        if (await TrySelect($"SELECT `entryorguid`, `source_type`, `action_type`, `comment` FROM `smart_scripts` WHERE `action_type` IN (11, 85, 86, 134) AND `action_param1` = {id} LIMIT 50") is { } casts)
            castBy = casts.Select(row => $"{L(casts, row, 0)}/{L(casts, row, 1)} action {L(casts, row, 2)}: {Convert.ToString(casts.Value(row, 3))}").ToList();

        var missing = worldExecutor.IsConnected ? await gaps.Find(id) : [];

        return new SpellInfoOutput
        {
            Id = document.Id,
            Name = document.Name,
            Subtext = document.Subtext,
            Description = document.Description,
            AuraDescription = document.AuraDescription,
            DescriptionText = document.DescriptionText,
            AuraDescriptionText = document.AuraDescriptionText,
            Sections = document.Sections,
            Effects = document.Effects,
            DifficultyEffects = document.DifficultyEffects,
            MissingInDatabase = missing.Count > 0 ? missing : null,
            ScriptNames = scriptNames is { Count: > 0 } ? scriptNames : null,
            Conditions = conditions is { Count: > 0 } ? conditions : null,
            CastBySmartScripts = castBy is { Count: > 0 } ? castBy : null
        };
    }
}

public sealed class SpellInfoOpenInput
{
    [Description("Spell id to show (optional: just opens the page)")]
    public uint? SpellId { get; init; }
}

public sealed class SpellInfoOpenOutput
{
    public bool Opened { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SpellInfoOpenTool : McpTool<SpellInfoOpenInput, SpellInfoOpenOutput>
{
    private readonly ISpellInfoPageService pageService;

    public SpellInfoOpenTool(ISpellInfoPageService pageService)
    {
        this.pageService = pageService;
    }

    public override string Name => "spell_info_open";
    public override string Description => "Shows a spell to the user in a spell info tab of the editor (SpellWork-like spell details + spell search): the tab already showing that spell, else a new one; no spell id opens an empty tab. Use spell_info to read a spell yourself.";

    protected override Task<SpellInfoOpenOutput> Execute(SpellInfoOpenInput input, CancellationToken token)
    {
        if (input.SpellId is { } id)
            pageService.Open((int)id);
        else
            pageService.OpenNew();
        return Task.FromResult(new SpellInfoOpenOutput { Opened = true });
    }
}
