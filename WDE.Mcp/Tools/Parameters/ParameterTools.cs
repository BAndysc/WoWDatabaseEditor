using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Parameters;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;

namespace WDE.Mcp.Tools.Parameters;

public sealed class ParameterListInput
{
    [Description("Optional case-insensitive substring filter over parameter keys (i.e. 'spell', 'faction')")]
    public string? Filter { get; init; }
}

[AutoRegister]
[SingleInstance]
public class ParameterListTool : McpTool<ParameterListInput, List<string>>
{
    private readonly IParameterFactory parameterFactory;

    public ParameterListTool(IParameterFactory parameterFactory)
    {
        this.parameterFactory = parameterFactory;
    }

    public override string Name => "parameter_list";
    public override string Description => "Lists registered parameter keys (named value spaces like SpellParameter, FactionParameter, flags and enums used across the editor). Use parameter_search to look up values by name.";

    protected override Task<List<string>> Execute(ParameterListInput input, CancellationToken token)
    {
        var keys = parameterFactory.GetKeys();
        if (!string.IsNullOrEmpty(input.Filter))
            keys = keys.Where(k => k.Contains(input.Filter, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(keys.OrderBy(x => x).ToList());
    }
}

public sealed class ParameterSearchInput
{
    [Description("Parameter key, i.e. 'SpellParameter' (see parameter_list)")]
    public required string Key { get; init; }

    [Description("Case-insensitive regex matched against the item names (also matched literally against values)")]
    public required string Regex { get; init; }

    [Description("Maximum number of matches to return (default 50)")]
    public int Limit { get; init; } = 50;
}

public sealed class ParameterItem
{
    public required long Value { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
}

[AutoRegister]
[SingleInstance]
public class ParameterSearchTool : McpTool<ParameterSearchInput, List<ParameterItem>>
{
    private readonly IParameterFactory parameterFactory;
    private readonly Lazy<WDE.Common.Services.IDbcSpellService> spellService;

    public ParameterSearchTool(IParameterFactory parameterFactory, Lazy<WDE.Common.Services.IDbcSpellService> spellService)
    {
        this.parameterFactory = parameterFactory;
        this.spellService = spellService;
    }

    public override string Name => "parameter_search";
    public override string Description => "Searches a parameter's known values by regex over their names (i.e. find a spell id by spell name). Returns value + name pairs; spells also get their tooltip description, which tells apart spells sharing a name.";

    protected override async Task<List<ParameterItem>> Execute(ParameterSearchInput input, CancellationToken token)
    {
        await ParameterKeySuggestions.EnsureRegistered(parameterFactory, input.Key, token);

        var parameter = parameterFactory.Factory(input.Key);
        if (parameter.Items == null || parameter.Items.Count == 0)
            return new List<ParameterItem>();

        Regex regex;
        try
        {
            regex = new Regex(input.Regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        }
        catch (ArgumentException e)
        {
            throw new McpToolException($"Invalid regex: {e.Message}");
        }

        var limit = Math.Max(1, input.Limit);
        var results = new List<ParameterItem>();
        foreach (var (value, option) in parameter.Items)
        {
            if (results.Count >= limit)
                break;
            if (regex.IsMatch(option.Name) || value.ToString() == input.Regex)
                results.Add(new ParameterItem { Value = value, Name = option.Name, Description = option.Description ?? SpellDescription(parameter, value) });
        }
        return results;
    }

    // many spells share a name (several "Strike"s): the tooltip text is what tells them apart
    private string? SpellDescription(IParameter<long> parameter, long value)
    {
        if (parameter is not ISpellParameter || value <= 0 || value > uint.MaxValue)
            return null;
        var description = spellService.Value.GetDescription((uint)value);
        if (string.IsNullOrWhiteSpace(description))
            return null;
        description = Regex.Replace(description, @"\s+", " ").Trim();
        return description.Length > 200 ? description[..200] + "..." : description;
    }
}

public sealed class ParameterValueNameInput
{
    [Description("Parameter key, i.e. 'SpellParameter'")]
    public required string Key { get; init; }

    [Description("The numeric value to resolve to a readable name")]
    public required long Value { get; init; }
}

[AutoRegister]
[SingleInstance]
public class ParameterValueNameTool : McpTool<ParameterValueNameInput, ParameterItem>
{
    private readonly IParameterFactory parameterFactory;

    public ParameterValueNameTool(IParameterFactory parameterFactory)
    {
        this.parameterFactory = parameterFactory;
    }

    public override string Name => "parameter_value_name";
    public override string Description => "Resolves a numeric value of a parameter to its readable name (i.e. spell id -> spell name, flags -> flag names).";

    protected override async Task<ParameterItem> Execute(ParameterValueNameInput input, CancellationToken token)
    {
        await ParameterKeySuggestions.EnsureRegistered(parameterFactory, input.Key, token);

        var parameter = parameterFactory.Factory(input.Key);
        string? description = null;
        if (parameter.Items != null && parameter.Items.TryGetValue(input.Value, out var option))
            description = option.Description;

        return new ParameterItem
        {
            Value = input.Value,
            Name = parameter.ToString(input.Value),
            Description = description
        };
    }
}

internal static class ParameterKeySuggestions
{
    private static readonly DateTime ProcessStart = System.Diagnostics.Process.GetCurrentProcess().StartTime;

    /// <summary>Throws the "unknown key" error unless the key is registered. Right after the editor starts, data
    /// parameters (spells, creatures...) are still being registered: SpellParameter was "unknown" for a few seconds,
    /// so in the first minute the call waits up to 15 s for the key to appear.</summary>
    public static async Task EnsureRegistered(IParameterFactory factory, string key, CancellationToken token)
    {
        if (factory.IsRegisteredLong(key))
            return;
        if (DateTime.Now - ProcessStart < TimeSpan.FromMinutes(1))
        {
            var registered = new TaskCompletionSource();
            using (factory.OnRegisterLong(key).Subscribe(new RegisteredObserver(registered)))
                await Task.WhenAny(registered.Task, Task.Delay(TimeSpan.FromSeconds(15), token));
            if (factory.IsRegisteredLong(key))
                return;
        }
        throw new McpToolException(UnknownKeyMessage(factory, key));
    }

    private sealed class RegisteredObserver(TaskCompletionSource tcs) : IObserver<IParameter<long>>
    {
        public void OnNext(IParameter<long> value) => tcs.TrySetResult();
        public void OnCompleted() { }
        public void OnError(Exception error) { }
    }

    /// <summary>"Unknown parameter key: X" plus the closest registered keys - an agent guessing "UnitFlagsParameter"
    /// (the key is UnitFlagParameter) otherwise had to page through parameter_list.</summary>
    public static string UnknownKeyMessage(IParameterFactory factory, string key)
    {
        string Normalize(string k) => k.Replace("Parameter", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();
        var wanted = Normalize(key);
        var suggestions = factory.GetKeys()
            .Where(factory.IsRegisteredLong)
            .Select(k => (key: k, distance: Distance(Normalize(k), wanted)))
            .Where(x => x.distance <= Math.Max(2, wanted.Length / 4) || Normalize(x.key).Contains(wanted) && wanted.Length >= 4)
            .OrderBy(x => x.distance)
            .ThenBy(x => x.key.Length)
            .Take(5)
            .Select(x => x.key)
            .ToList();
        return suggestions.Count == 0
            ? $"Unknown parameter key: {key} (see parameter_list)"
            : $"Unknown parameter key: {key}. Did you mean: {string.Join(", ", suggestions)}? (see parameter_list)";
    }

    private static int Distance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; ++j)
            previous[j] = j;
        for (int i = 1; i <= a.Length; ++i)
        {
            current[0] = i;
            for (int j = 1; j <= b.Length; ++j)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }
}
