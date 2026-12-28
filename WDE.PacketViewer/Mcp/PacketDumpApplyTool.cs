using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Processing;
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
        private const string SqlExtension = "sql";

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

        protected override async Task<PacketDumpApplyOutput> Execute(PacketDumpApplyInput input, CancellationToken token)
        {
            if (!input.All && input.Ids is not { Count: > 0 })
                throw new McpToolException("Give the ids whose blocks to apply (or all=true).");

            var document = PacketMcpHelpers.GetPacketDocument(documentManager, input.DocumentIndex);
            await PacketMcpHelpers.WaitUntilIdle(document, token);
            var dumper = FindDumper(input.Dumper.Trim());
            var blocks = SqlDumpBlock.Split(await Run(dumper, document, input.Execute, token));
            var ids = input.Ids?.ToHashSet() ?? [];
            var selected = input.All ? blocks : blocks.Select(b => b.Of(ids)).OfType<SqlDumpBlock>().ToList();
            var withoutBlock = input.All ? [] : ids.Where(id => !selected.Exists(b => b.Ids.Contains(id))).ToList();

            return new PacketDumpApplyOutput
            {
                TotalBlocks = blocks.Count,
                Blocks = input.Execute ? await Apply(dumper.Name, selected) : selected.Select(b => new AppliedDumpBlock { Title = b.Title, Sql = b.Sql }).ToList(),
                Executed = input.Execute,
                IdsWithoutBlock = withoutBlock.Count > 0 ? withoutBlock : null
            };
        }

        private ITextPacketDumperProvider FindDumper(string name)
        {
            var dumpers = dumperProviders.OfType<ITextPacketDumperProvider>().Where(p => string.Equals(p.Extension, SqlExtension, StringComparison.OrdinalIgnoreCase)).ToList();
            return dumpers.Find(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                   ?? throw new McpToolException($"'{name}' is not a SQL dumper. SQL dumpers: {string.Join(", ", dumpers.Select(p => p.Name))}");
        }

        private static async Task<string> Run(ITextPacketDumperProvider dumper, PacketDocumentViewModel document, bool execute, CancellationToken token)
        {
            var processor = document.Processors.FirstOrDefault(p => string.Equals(p.Name, dumper.Name, StringComparison.OrdinalIgnoreCase))
                            ?? throw new McpToolException($"The dumper '{dumper.Name}' is not available for this document");
            if (dumper.RequiresSplitUpdateObject && !document.SplitUpdate)
            {
                document.SplitUpdate = true;
                await PacketMcpHelpers.WaitUntilIdle(document, token);
            }
            using (execute ? null : DumperDryRun.Begin())
                return await document.RunProcessorsThreaded(new List<ProcessorViewModel> { processor }, token) ?? throw new McpToolException("The dumper run was cancelled");
        }

        private async Task<List<AppliedDumpBlock>> Apply(string dumper, List<SqlDumpBlock> blocks)
        {
            var applied = new List<AppliedDumpBlock>();
            foreach (var block in blocks)
            {
                var query = Queries.Raw(DataDatabaseType.World, block.Sql);
                try
                {
                    var warnings = await writeRecorder.Value.ExecuteAndRecord($"{dumper}: {block.Title}", query, () => executor.Value.ExecuteSql(query));
                    applied.Add(new AppliedDumpBlock { Title = block.Title, Sql = block.Sql, SessionWarnings = warnings.Count > 0 ? warnings.ToList() : null });
                }
                catch (IMySqlExecutor.DatabaseExecutorException e)
                {
                    throw new McpToolException($"Block '{block.Title}' failed: {e.InnerException?.Message ?? e.Message}" +
                                               (applied.Count > 0 ? $" ({applied.Count} block(s) before it were applied)" : ""));
                }
            }
            return applied;
        }
    }
}
