using System;
using System.Collections.Generic;

namespace WDE.Mcp.Settings;

/// <summary>How to connect one AI client to the editor's MCP server: where to put the snippet and the snippet itself.</summary>
public sealed class McpClientSetup
{
    private readonly Func<string, string, string> snippet;

    public string Name { get; }
    public string Instructions { get; }

    private McpClientSetup(string name, string instructions, Func<string, string, string> snippet)
    {
        Name = name;
        Instructions = instructions;
        this.snippet = snippet;
    }

    /// <param name="serverName">the name the client lists the server under</param>
    /// <param name="url">the server URL, e.g. http://127.0.0.1:3900/</param>
    public string Snippet(string serverName, string url) => snippet(serverName, url);

    public override string ToString() => Name;

    public const string ServerName = "wow-database-editor";

    public static IReadOnlyList<McpClientSetup> All { get; } = new[]
    {
        new McpClientSetup("Claude Code",
            "Run in a terminal:",
            (name, url) => $"claude mcp add --transport http {name} {url}"),

        new McpClientSetup("Codex (OpenAI)",
            "Run in a terminal (or add the section to ~/.codex/config.toml):",
            (name, url) => $"codex mcp add {name} --url {url}"),

        new McpClientSetup("Gemini CLI",
            "Run in a terminal:",
            (name, url) => $"gemini mcp add --transport http --scope user {name} {url}"),

        new McpClientSetup("GitHub Copilot CLI",
            "Add to ~/.copilot/mcp-config.json:",
            (name, url) => $$"""
                {
                  "mcpServers": {
                    "{{name}}": {
                      "type": "http",
                      "url": "{{url}}",
                      "tools": ["*"]
                    }
                  }
                }
                """),

        new McpClientSetup("VS Code (Copilot)",
            "Add to .vscode/mcp.json, or run \"MCP: Open User Configuration\":",
            (name, url) => $$"""
                {
                  "servers": {
                    "{{name}}": {
                      "type": "http",
                      "url": "{{url}}"
                    }
                  }
                }
                """),

        new McpClientSetup("Cursor",
            "Add to ~/.cursor/mcp.json (or .cursor/mcp.json in a project):",
            (name, url) => $$"""
                {
                  "mcpServers": {
                    "{{name}}": {
                      "url": "{{url}}"
                    }
                  }
                }
                """),

        new McpClientSetup("Windsurf",
            "Add to ~/.codeium/windsurf/mcp_config.json:",
            (name, url) => $$"""
                {
                  "mcpServers": {
                    "{{name}}": {
                      "serverUrl": "{{url}}"
                    }
                  }
                }
                """),

        new McpClientSetup("Claude Desktop",
            "Claude Desktop only starts local servers, so it connects through mcp-remote (needs Node.js). Add to claude_desktop_config.json (Settings → Developer → Edit Config) and restart Claude Desktop:",
            (name, url) => $$"""
                {
                  "mcpServers": {
                    "{{name}}": {
                      "command": "npx",
                      "args": ["-y", "mcp-remote", "{{url}}", "--allow-http"]
                    }
                  }
                }
                """),
    };
}
