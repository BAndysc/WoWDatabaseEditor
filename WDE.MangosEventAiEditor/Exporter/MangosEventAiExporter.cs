using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Services.MessageBox;
using WDE.Common.Solution;
using WDE.Common.Utils;
using WDE.EventAiEditor.Data;
using WDE.EventAiEditor.Editor.UserControls;
using WDE.EventAiEditor.Models;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.MangosEventAiEditor.Exporter
{
    [AutoRegister]
    [SingleInstance]
    public class MangosEventAiExporter : IEventAiExporter
    {
        private readonly IEventAiFactory eventAiFactory;
        private readonly IEventAiDataManager eventAiDataManager;
        private readonly ICurrentCoreVersion currentCoreVersion;
        private readonly ISolutionItemNameRegistry nameRegistry;
        private readonly IDatabaseProvider databaseProvider;
        private readonly IMessageBoxService messageBoxService;
        private readonly Lazy<IMySqlExecutor> mySqlExecutor;

        public MangosEventAiExporter(IEventAiFactory eventAiFactory,
            IEventAiDataManager eventAiDataManager,
            ICurrentCoreVersion currentCoreVersion,
            ISolutionItemNameRegistry nameRegistry,
            IDatabaseProvider databaseProvider,
            IMessageBoxService messageBoxService,
            Lazy<IMySqlExecutor> mySqlExecutor)
        {
            this.mySqlExecutor = mySqlExecutor;
            this.eventAiFactory = eventAiFactory;
            this.eventAiDataManager = eventAiDataManager;
            this.currentCoreVersion = currentCoreVersion;
            this.nameRegistry = nameRegistry;
            this.databaseProvider = databaseProvider;
            this.messageBoxService = messageBoxService;
        }
        
        public IEventAiLine[] ToDatabaseCompatibleEventAi(EventAiScript script)
        {
            if (script.Events.Count == 0)
                return Array.Empty<IEventAiLine>();

            var lines = new List<IEventAiLine>();
            uint id = (uint)Math.Abs(script.EntryOrGuid) * 100 + 1;
            
            foreach (var ev in script.Events)
            {
                AbstractEventAiLine newLine(EventAiEvent ev)
                {
                    var line = new AbstractEventAiLine();
                    line.CreatureIdOrGuid = script.EntryOrGuid;
                    line.Id = id++;
                    line.EventType = (byte)ev.Id;
                    line.EventChance = (uint)ev.Chance.Value;
                    line.EventFlags = (uint)ev.Flags.Value;
                    line.EventInversePhaseMask = (int)ev.Phases.Value;
                    line.Comment = ev.Readable.RemoveTags() + " - ";
                    for (int i = 0; i < EventAiEvent.EventParamsCount; ++i)
                        line.SetEventParam(i, (int)ev.GetParameter(i).Value);
                    return line;
                }

                AbstractEventAiLine lastLine = newLine(ev);
                lines.Add(lastLine);
                int lastLineActions = 0;

                foreach (var action in ev.Actions)
                {
                    if (lastLineActions >= 3)
                    {
                        lastLine = newLine(ev);
                        lines.Add(lastLine);
                        lastLineActions = 0;
                    }

                    lastLine.SetActionType(lastLineActions, action.Id);
                    for (int i = 0; i < EventAiAction.ActionParametersCount; ++i)
                    {
                        lastLine.SetActionParam(lastLineActions, i, (int)action.GetParameter(i).Value);
                    }

                    if (action.Id != EventAiConstants.ActionDoNothing)
                        lastLine.Comment += action.Readable.RemoveTags() + ", ";

                    lastLineActions++;
                }
            }

            // the comment is built from the readable texts: an icon leaves a doubled space behind ("Cast  Fireball")
            // and a name that is still being resolved reads "(fetching)" - neither belongs in the database
            foreach (var line in lines)
            {
                if (line is AbstractEventAiLine abstractLine && abstractLine.Comment != null)
                {
                    var comment = abstractLine.Comment.Replace(" (fetching)", "").Replace("(fetching)", "");
                    while (comment.Contains("  "))
                        comment = comment.Replace("  ", " ");
                    comment = comment.TrimEnd(' ', ',', '-'); // the separator after the last action
                    // creature_ai_scripts.comment is varchar(255) on every cmangos core: a longer comment (an event
                    // with several long actions) failed the whole INSERT and the save
                    if (comment.Length > MaxCommentLength)
                        comment = comment[..(MaxCommentLength - 1)].TrimEnd() + "\u2026";
                    abstractLine.Comment = comment;
                }
            }

            return lines.ToArray();
        }

        private const int MaxCommentLength = 255;

        public Task<IEventAiLine[]> ToDatabaseLinesAsync(IEventAiSolutionItem item, EventAiScript script) =>
            new ExporterHelper(script, databaseProvider, item, this, currentCoreVersion, nameRegistry, mySqlExecutor.Value).GetLines();

        public async Task<IQuery> GenerateSql(IEventAiSolutionItem item, EventAiScript script)
        {
            return await new ExporterHelper(script, databaseProvider, item, this, currentCoreVersion, nameRegistry, mySqlExecutor.Value).GetSql();
        }
    }
}