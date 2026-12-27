namespace WDE.Common.Services.Mcp;

/// <summary>What the tools tell about the parameters of scripts.</summary>
public static class McpParameterDescription
{
    /// <summary>The editor shows such values divided by a thousand, the tools take them as they are in the database.</summary>
    private const string Thousandths = "FloatParameter";
    private const string Milliseconds = "In milliseconds, also where the descriptions talk about seconds";

    /// <param name="type">of the parameter</param>
    /// <param name="description">of the definition</param>
    /// <returns>null = nothing to tell</returns>
    public static string? Of(string type, string? description) => (type == Thousandths, string.IsNullOrEmpty(description)) switch
    {
        (true, true) => Milliseconds,
        (true, false) => $"{description}. {Milliseconds}",
        (false, true) => null,
        _ => description
    };
}
