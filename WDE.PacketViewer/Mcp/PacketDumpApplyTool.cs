using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Processing.ProcessorProviders;
using WDE.PacketViewer.ViewModels;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Mcp
{
    public sealed class PacketDumpApplyInput
    {
        [Description("Packet viewer document index (packet_documents)")]
        public required int DocumentIndex { get; init; }

        [Description("A dumper producing SQL (packet_dumpers with extension 'sql'), e.g. 'Creature text (diff)', 'Gossip menus', 'Quest request items'")]
        public required string Dumper { get; init; }

        [Description("Apply only the blocks of these ids (creature entry of a creature_text block, gossip menu id, quest id...): a block is selected when one of its WHERE conditions or the first value of one of its rows is one of the ids. Required unless 'all' is true.")]
        public List<long>? Ids { get; init; }

        [Description("Apply every block of the dumper output (use with care - prefer ids)")]
        public bool All { get; init; }

        [Description("True = execute the selected blocks (recorded in the active editor session as the editors' items, like executing the dumper's SQL document); false (default) = only return them for review")]
        public bool Execute { get; init; }
    }

    public sealed class AppliedDumpBlock
    {
        public required string Title { get; init; }
        public required string Sql { get; init; }
        public List<string>? SessionWarnings { get; init; }
    }

    public sealed class PacketDumpApplyOutput
    {
        public required int TotalBlocks { get; init; }
        public required List<AppliedDumpBlock> Blocks { get; init; }
        public required bool Executed { get; init; }
        public List<long>? IdsWithoutBlock { get; init; }
    }

    /// <summary>
    /// Runs a SQL dumper (the same one the user runs from the packet viewer) and applies chosen blocks of its output -
    /// e.g. the creature_text of a few creatures - through the editor: each block is executed and recorded in the
    /// session as the editors' solution items (the query parser maps it to the creature text / gossip / quest item),
    /// so one dumper run can be split over several sessions (a quest per session).
    /// </summary>
    [AutoRegister]
    [SingleInstance]
    public class PacketDumpApplyTool : McpTool<PacketDumpApplyInput, PacketDumpApplyOutput>
    {
        /// <summary>Characters of the title of a block.</summary>
        private const int MaxTitle = 80;

        private readonly IDocumentManager documentManager;
        private readonly IEnumerable<IPacketDumperProvider> dumperProviders;
        private readonly Lazy<IMySqlExecutor> executor;
        private readonly Lazy<IMcpWriteRecorder> writeRecorder;

        public PacketDumpApplyTool(IDocumentManager documentManager,
            IEnumerable<IPacketDumperProvider> dumperProviders,
            Lazy<IMySqlExecutor> executor,
            Lazy<IMcpWriteRecorder> writeRecorder)
        {
            this.documentManager = documentManager;
            this.dumperProviders = dumperProviders;
            this.executor = executor;
            this.writeRecorder = writeRecorder;
        }

        public override string Name => "packet_dump_apply";
        public override string Description => "Runs a SQL-producing packet dumper ('Creature text (diff)', 'Gossip menus', 'Quest request items', 'Spell targets', ...) over the open sniff and applies the blocks of its output for the given ids (creature entries, gossip menu ids, quest ids, spell ids) - like executing the dumper's SQL document in the editor: with execute=true each block runs and is recorded in the active editor session as the editors' items. Preview first (execute=false). Use this instead of writing creature_text/gossip/... rows by hand.";
        public override bool Mutating => true;

        private static readonly Regex WhereRegex = new(@"\bWHERE\b(?<cond>[^;]*)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex NumberRegex = new(@"(?<![\w.@])-?\d+(?![\w.])", RegexOptions.Compiled);
        private static readonly Regex RowStartRegex = new(@"^\s*\(\s*(?<id>-?\d+)\s*,", RegexOptions.Compiled);

        protected override async Task<PacketDumpApplyOutput> Execute(PacketDumpApplyInput input, CancellationToken token)
        {
            if (!input.All && input.Ids is not { Count: > 0 })
                throw new McpToolException("Give the ids whose blocks to apply (or all=true).");

            var document = PacketMcpHelpers.GetPacketDocument(documentManager, input.DocumentIndex);
            await PacketMcpHelpers.WaitUntilIdle(document, token);

            var dumperName = input.Dumper.Trim();
            var provider = dumperProviders.OfType<ITextPacketDumperProvider>()
                .FirstOrDefault(p => string.Equals(p.Name, dumperName, StringComparison.OrdinalIgnoreCase));
            if (provider == null || !string.Equals(provider.Extension, "sql", StringComparison.OrdinalIgnoreCase))
                throw new McpToolException($"'{input.Dumper}' is not a SQL dumper. SQL dumpers: " +
                                           string.Join(", ", dumperProviders.OfType<ITextPacketDumperProvider>().Where(p => p.Extension == "sql").Select(p => p.Name)));
            var processor = document.Processors.FirstOrDefault(p => string.Equals(p.Name, provider.Name, StringComparison.OrdinalIgnoreCase))
                            ?? throw new McpToolException($"The dumper '{provider.Name}' is not available for this document");
            if (provider.RequiresSplitUpdateObject && !document.SplitUpdate)
            {
                document.SplitUpdate = true;
                await PacketMcpHelpers.WaitUntilIdle(document, token);
            }

            string text;
            using (input.Execute ? null : WDE.PacketViewer.Processing.DumperDryRun.Begin())
            {
                text = await document.RunProcessorsThreaded(new List<ProcessorViewModel> { processor }, token)
                       ?? throw new McpToolException("The dumper run was cancelled");
            }

            var blocks = SplitBlocks(text);
            var ids = input.Ids?.ToHashSet() ?? new HashSet<long>();
            // a block can hold many objects (the gossip dumper writes all menus in one DELETE... + INSERT section):
            // keep only the statements / INSERT rows of the requested ids
            var selected = input.All
                ? blocks
                : blocks.Where(b => b.Ids.Overlaps(ids))
                    .Select(b => new DumpBlock { Title = b.Title, Sql = FilterSql(b.Sql, ids), Ids = b.Ids })
                    .Where(b => b.Sql.Split('\n').Any(l => l.Length > 0 && !l.TrimStart().StartsWith("--")))
                    .ToList();
            var withoutBlock = input.All ? null : ids.Where(id => !selected.Any(b => b.Ids.Contains(id))).ToList();

            var result = new List<AppliedDumpBlock>();
            foreach (var block in selected)
            {
                IReadOnlyList<string>? warnings = null;
                if (input.Execute)
                {
                    var query = Queries.Raw(DataDatabaseType.World, block.Sql);
                    try
                    {
                        warnings = await writeRecorder.Value.ExecuteAndRecord($"{provider.Name}: {block.Title}", query,
                            () => executor.Value.ExecuteSql(query));
                    }
                    catch (IMySqlExecutor.DatabaseExecutorException e)
                    {
                        throw new McpToolException($"Block '{block.Title}' failed: {e.InnerException?.Message ?? e.Message}" +
                                                   (result.Count > 0 ? $" ({result.Count} block(s) before it were applied)" : ""));
                    }
                }
                result.Add(new AppliedDumpBlock
                {
                    Title = block.Title,
                    Sql = block.Sql,
                    SessionWarnings = warnings is { Count: > 0 } ? warnings.ToList() : null
                });
            }

            return new PacketDumpApplyOutput
            {
                TotalBlocks = blocks.Count,
                Blocks = result,
                Executed = input.Execute,
                IdsWithoutBlock = withoutBlock is { Count: > 0 } ? withoutBlock : null
            };
        }

        private static readonly Regex RowLineRegex = new(@"^(?<row>\s*\(.*\))\s*(?<end>[,;])\s*(?<comment>--.*)?$", RegexOptions.Compiled);

        private static readonly Regex InlineRowRegex = new(@"\bVALUES\s*\(\s*(?<id>-?\d+)\s*,", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex TableRegex = new(@"^\s*(?:DELETE\s+FROM|INSERT\s+(?:IGNORE\s+)?INTO|UPDATE)\s+`?(?<table>\w+)`?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // statement-level filter:
        //  - a DELETE directly followed by an INSERT into the same table is one unit (creature_template_gossip writes
        //    "DELETE WHERE CreatureID = c AND MenuID = m; INSERT (c, m);" - its row starts with the creature, so filtering
        //    the INSERT by its first value alone kept the DELETE and dropped the INSERT: a pure delete of the link):
        //    kept or dropped together (only when the INSERT has a single row)
        //  - other DELETE/UPDATE: kept when their WHERE names one of the ids
        //  - other INSERTs: the rows whose first value is one of the ids (one row per line, as the dumpers write them)
        private static string FilterSql(string sql, HashSet<long> ids)
        {
            // 1. statements (with the comment lines in between)
            var items = new List<(bool isComment, List<string> lines)>();
            var statement = new List<string>();
            foreach (var line in sql.Split('\n'))
            {
                var trimmed = line.Trim();
                if (statement.Count == 0 && (trimmed.Length == 0 || trimmed.StartsWith("--")))
                {
                    items.Add((true, new List<string> { line }));
                    continue;
                }
                statement.Add(line);
                var code = trimmed.Contains("--") && !trimmed.StartsWith("(") ? trimmed[..trimmed.IndexOf("--", StringComparison.Ordinal)].TrimEnd() : trimmed;
                if (code.EndsWith(";") || RowLineRegex.Match(line) is { Success: true } m && m.Groups["end"].Value == ";")
                {
                    items.Add((false, statement));
                    statement = new List<string>();
                }
            }
            if (statement.Count > 0)
                items.Add((false, statement));

            bool WhereMatches(List<string> lines)
            {
                foreach (Match where in WhereRegex.Matches(string.Join("\n", lines)))
                foreach (Match number in NumberRegex.Matches(where.Groups["cond"].Value))
                    if (ids.Contains(long.Parse(number.Value)))
                        return true;
                return false;
            }
            string? TableOf(List<string> lines) => TableRegex.Match(lines[0]) is { Success: true } t ? t.Groups["table"].Value : null;
            bool IsKind(List<string> lines, string kind) => lines[0].TrimStart().StartsWith(kind, StringComparison.OrdinalIgnoreCase);
            // "INSERT ... VALUES (963, 1631);" - the row on the INSERT line itself
            long? InlineRowId(List<string> lines) => InlineRowRegex.Match(string.Join(" ", lines)) is { Success: true } m ? long.Parse(m.Groups["id"].Value) : null;
            int RowCount(List<string> lines) => lines.Count(l => RowLineRegex.IsMatch(l)) is var n and > 0 ? n : (InlineRowId(lines) != null ? 1 : 0);

            // the INSERT with only the rows passing the predicate, or null
            List<string>? FilterRows(List<string> insert, Func<long, bool> keep)
            {
                var head = insert.TakeWhile(l => !RowLineRegex.IsMatch(l)).ToList();
                var rows = insert.Skip(head.Count)
                    .Select(l => RowLineRegex.Match(l))
                    .Where(m => m.Success && RowStartRegex.Match(m.Groups["row"].Value) is { Success: true } r && keep(long.Parse(r.Groups["id"].Value)))
                    .ToList();
                if (rows.Count == 0)
                    return null;
                var result = new List<string>(head);
                for (int i = 0; i < rows.Count; ++i)
                {
                    var comment = rows[i].Groups["comment"].Success ? " " + rows[i].Groups["comment"].Value : "";
                    result.Add(rows[i].Groups["row"].Value + (i == rows.Count - 1 ? ";" : ",") + comment);
                }
                return result;
            }

            // 2. filter
            var output = new List<string>();
            for (int i = 0; i < items.Count; ++i)
            {
                var (isComment, lines) = items[i];
                if (isComment)
                {
                    output.AddRange(lines);
                    continue;
                }
                // a unit only with a single-row INSERT: the gossip_menu section writes one DELETE per menu and then
                // ONE INSERT of all their rows - pairing its last DELETE with that INSERT deleted another menu
                if (IsKind(lines, "DELETE") && i + 1 < items.Count && !items[i + 1].isComment &&
                    IsKind(items[i + 1].lines, "INSERT") && TableOf(items[i + 1].lines) == TableOf(lines) &&
                    // conditions: always DELETE + INSERT of one source, and the rows start with the source type
                    (RowCount(items[i + 1].lines) == 1 || TableOf(lines) == "conditions"))
                {
                    var insert = items[i + 1].lines;
                    if (WhereMatches(lines) || FilterRows(insert, ids.Contains) != null || InlineRowId(insert) is { } inline && ids.Contains(inline))
                    {
                        output.AddRange(lines);
                        output.AddRange(insert);
                    }
                    ++i;
                    continue;
                }
                if (IsKind(lines, "INSERT"))
                {
                    if (FilterRows(lines, ids.Contains) is { } rows)
                        output.AddRange(rows);
                    else if (InlineRowId(lines) is { } inline && ids.Contains(inline))
                        output.AddRange(lines);
                }
                else if (WhereMatches(lines))
                    output.AddRange(lines);
            }
            return string.Join("\n", output);
        }

        private sealed class DumpBlock
        {
            public required string Title { get; init; }
            public required string Sql { get; init; }
            public required HashSet<long> Ids { get; init; }
        }

        // the dumpers separate the statements of one object (one creature's texts, one menu) by blank lines; a
        // comment-only block (" -- Old MacDonald") is the header of the next one
        private static List<DumpBlock> SplitBlocks(string text)
        {
            var blocks = new List<DumpBlock>();
            var current = new List<string>();
            var header = new List<string>();

            void Flush()
            {
                if (current.Count == 0)
                    return;
                if (current.All(l => l.TrimStart().StartsWith("--")))
                {
                    header.AddRange(current);
                    current.Clear();
                    return;
                }
                var lines = header.Concat(current).ToList();
                var sql = string.Join("\n", lines);
                var ids = new HashSet<long>();
                foreach (Match where in WhereRegex.Matches(sql))
                foreach (Match number in NumberRegex.Matches(where.Groups["cond"].Value))
                    ids.Add(long.Parse(number.Value));
                foreach (var line in current)
                {
                    var row = RowStartRegex.Match(line);
                    if (row.Success)
                        ids.Add(long.Parse(row.Groups["id"].Value));
                    foreach (Match inline in InlineRowRegex.Matches(line))
                        ids.Add(long.Parse(inline.Groups["id"].Value));
                }
                var title = header.Select(h => h.Trim().TrimStart('-').Trim()).FirstOrDefault(h => h.Length > 0)
                            ?? current.First().Trim();
                if (title.Length > MaxTitle)
                    title = title[..MaxTitle];
                blocks.Add(new DumpBlock { Title = title, Sql = sql, Ids = ids });
                header.Clear();
                current.Clear();
            }

            foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(raw))
                    Flush();
                else
                    current.Add(raw);
            }
            Flush();
            return blocks;
        }
    }
}
