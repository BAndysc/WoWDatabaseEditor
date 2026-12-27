using System;
using System.Collections.Generic;

namespace WDE.Common.Services.Mcp;

/// <summary>Collects the mistakes in a big input, so that the client gets all of them at once and not one per call.</summary>
public sealed class McpErrors
{
    private const int MaxShown = 20;
    private readonly List<string> messages = new();

    /// <summary>A part of the input: its mistake doesn't stop the check of the other parts.</summary>
    public void Try(Action part)
    {
        try
        {
            part();
        }
        catch (McpToolException e)
        {
            messages.Add(e.Message);
        }
    }

    public void ThrowIfAny()
    {
        if (messages.Count == 0)
            return;
        if (messages.Count == 1)
            throw new McpToolException(messages[0]);
        var shown = messages.Count > MaxShown ? [.. messages[..MaxShown], $"... and {messages.Count - MaxShown} more"] : messages;
        throw new McpToolException($"{messages.Count} mistakes:\n- {string.Join("\n- ", shown)}");
    }
}
