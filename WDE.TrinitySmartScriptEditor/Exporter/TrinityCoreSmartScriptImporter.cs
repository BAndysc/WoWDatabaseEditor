using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Services.MessageBox;
using WDE.Module.Attributes;
using WDE.SmartScriptEditor;
using WDE.SmartScriptEditor.Data;
using WDE.SmartScriptEditor.Editor;
using WDE.SmartScriptEditor.Models;
using WDE.SmartScriptEditor.Utils;

namespace WDE.TrinitySmartScriptEditor.Exporter
{
    [AutoRegister]
    [SingleInstance]
    public class TrinityCoreSmartScriptImporter : ISmartScriptImporter
    {
        private readonly ISmartFactory smartFactory;
        private readonly ISmartDataManager smartDataManager;
        private readonly IMessageBoxService messageBoxService;
        private readonly IDatabaseProvider databaseProvider;
        private readonly IEditorFeatures editorFeatures;
        private readonly ISimpleConditionsImporter simpleConditionsImporter;
        private readonly ICurrentCoreVersion currentCoreVersion;

        public TrinityCoreSmartScriptImporter(ISmartFactory smartFactory,
            ISmartDataManager smartDataManager,
            IMessageBoxService messageBoxService,
            IDatabaseProvider databaseProvider,
            IEditorFeatures editorFeatures,
            ISimpleConditionsImporter simpleConditionsImporter,
            ICurrentCoreVersion currentCoreVersion)
        {
            this.currentCoreVersion = currentCoreVersion;
            this.smartFactory = smartFactory;
            this.smartDataManager = smartDataManager;
            this.messageBoxService = messageBoxService;
            this.databaseProvider = databaseProvider;
            this.editorFeatures = editorFeatures;
            this.simpleConditionsImporter = simpleConditionsImporter;
        }

        private bool TryParseGlobalVariable(SmartScript script, ISmartScriptLine line)
        {
            if (line.EventType != SmartConstants.EventAiInitialize)
                return false;
            if (line.ActionType != SmartConstants.ActionNone)
                return false;
            if (line.Comment.TryParseGlobalVariable(out var variable))
            {
                script.GlobalVariables.Add(variable);
                return true;
            }

            return false;
        }

        /// <summary>The cores replace the event of every row of a list, so a "link" row runs after its time like the others.</summary>
        private SmartEvent RowOfList(ISmartScriptLine line)
        {
            var row = smartFactory.EventFactory(null, SmartConstants.EventUpdateInCombat);
            row.GetParameter(0).Value = line.EventParam1;
            row.GetParameter(1).Value = line.EventParam2;
            row.Chance.Value = line.EventChance;
            row.Phases.Value = line.EventPhaseMask;
            row.Flags.Value = line.EventFlags;
            return row;
        }

        public Dictionary<long, List<SmartCondition>> ImportConditions(SmartScriptBase script, IReadOnlyList<IConditionLine> lines)
        {
            return simpleConditionsImporter.ImportConditions(script, lines);
        }

        public List<SmartCondition> ImportConditions(SmartScriptBase script, IReadOnlyList<ICondition> lines)
        {
            return simpleConditionsImporter.ImportConditions(script, lines);
        }

        public async Task Import(SmartScript script, bool doNotTouchIfPossible, IReadOnlyList<ISmartScriptLine> lines, IReadOnlyList<IConditionLine> conditions, IReadOnlyList<IConditionLine>? targetConditions)
        {
            int? entry = null;
            SmartScriptType? source = null;
            bool? shouldMergeUserLastAnswer = doNotTouchIfPossible ? false : null;

            lines = LinkedRowRules.LinkedAfterParents(lines);
            var conds = ImportConditions(script, conditions);
            SortedDictionary<long, SmartEvent> startPathToActionParent = new();
            SortedDictionary<long, SmartEvent> triggerIdToActionParent = new();
            SortedDictionary<long, SmartEvent> triggerIdToEvent = new();
            Dictionary<int, SmartEvent> linkToSmartEventParent = new();

            // the cores follow a link only to a row of the "link" event, a row with any other event runs on its own
            var linkedRows = lines
                .Where(line => line.EventType == SmartConstants.EventLink && line.Id != 0) // 0 is no link
                .Select(line => line.Id)
                .ToHashSet();

            // find double links (multiple events linking to same event, this is not supported by design)
            var doubleLinks = lines
                .Where(line => linkedRows.Contains(line.Link))
                .GroupBy(link => link.Link)
                .Where(pair => pair.Count() > 1)
                .Select(pair => pair.Key)
                .ToHashSet();

            int nextFreeTriggerTimedEvent = FirstFreeTimedEvent(lines);
            var linkedRowRules = new LinkedRowRules();
            bool splitLinkedRows = false;

            Dictionary<int, int>? linkToTriggerTimedEventId = null;
            if (doubleLinks.Count > 0)
            {
                linkToTriggerTimedEventId = doubleLinks.Select(linkId => (linkId, nextFreeTriggerTimedEvent++))
                    .ToDictionary(pair => pair.linkId, pair => pair.Item2);
            }

            SmartEvent? lastEvent = null;
            List<int> onTimedEventToRemove = new(); // timed event ids that we want to remove, because they belong to REPEAT meta action
            foreach (var line in lines)
            {
                if (TryParseGlobalVariable(script, line))
                    continue;

                SmartEvent? currentEvent = null;

                if (!entry.HasValue)
                    entry = line.EntryOrGuid;
                else
                    Debug.Assert(entry.Value == line.EntryOrGuid);

                if (!source.HasValue)
                    source = (SmartScriptType)line.ScriptSourceType;
                else
                    Debug.Assert((int)source.Value == line.ScriptSourceType);

                if (source == SmartScriptType.TimedActionList && lastEvent != null && TimedListRows.Joins(line, lastEvent))
                    currentEvent = lastEvent;
                else if (line.EventType != SmartConstants.EventLink || !linkToSmartEventParent.TryGetValue(line.Id, out currentEvent))
                {
                    lastEvent = currentEvent = line.EventType == SmartConstants.EventLink && source == SmartScriptType.TimedActionList
                        ? RowOfList(line)
                        : script.SafeEventFactory(line);

                    if (currentEvent != null)
                    {
                        if (currentEvent.Id == SmartConstants.EventTriggerTimed)
                            triggerIdToEvent[currentEvent.GetParameter(0).Value] = currentEvent;
                        else if (currentEvent.Id == SmartConstants.EventLink && doubleLinks.Contains(line.Id))
                            MakeTimedEvent(currentEvent, linkToTriggerTimedEventId![line.Id]);

                        // the cores don't check conditions of a linked row
                        if (line.EventType != SmartConstants.EventLink && conds.TryGetValue(line.Id, out var conditionList))
                        {
                            foreach (var c in conditionList)
                                currentEvent.Conditions.Add(c);
                        }

                        currentEvent.Parent = script;
                        script.Events.Add(currentEvent);
                    }
                    else
                        continue;
                }
                else if (linkedRowRules.NeedsOwnEvent(line, currentEvent) &&
                         script.SafeEventFactory(line) is { } ownEvent)
                {
                    // an event of the editor has one set of flags and phases for all its actions
                    int timedEventId = nextFreeTriggerTimedEvent++;
                    var trigger = smartFactory.ActionFactory(SmartConstants.ActionTriggerTimed,
                        smartFactory.SourceFactory(SmartConstants.SourceNone),
                        smartFactory.TargetFactory(SmartConstants.TargetNone));
                    trigger.GetParameter(0).Value = timedEventId;
                    currentEvent.AddAction(trigger);

                    MakeTimedEvent(ownEvent, timedEventId);
                    ownEvent.Parent = script;
                    script.Events.Add(ownEvent);
                    lastEvent = currentEvent = ownEvent;
                    splitLinkedRows = true;
                }

                linkedRowRules.Ran(line, currentEvent);

                string comment = line.Comment.Contains(" // ")
                    ? line.Comment.Substring(line.Comment.IndexOf(" // ") + 4).Trim()
                    : "";

                if (!string.IsNullOrEmpty(comment) && line.ActionType == SmartConstants.ActionNone)
                {
                    line.ActionType = SmartConstants.ActionComment;
                }

                SmartAction? action = script.SafeActionFactory(line);

                if (action != null)
                {
                    var raw = smartDataManager.GetRawData(SmartType.SmartAction, line.ActionType);
                    if (raw.TargetIsSource && smartDataManager.IsPlace(action.Target.Id))
                    {
                        // a place can't do anything: the owner of the script does it there
                        var usesPlace = raw.TargetTypes.HasFlagFast(SmartSourceTargetType.Position);
                        script.SafeUpdateSource(action.Source, usesPlace ? SmartConstants.SourceSelf : SmartConstants.SourceNone);
                    }
                    else if (raw.TargetIsSource)
                    {
                        script.SafeUpdateSource(action.Source, action.Target.Id);
                        for (int i = 0; i < action.Source.ParametersCount; ++i)
                        {
                            action.Source.GetParameter(i).Copy(action.Target.GetParameter(i));
                            action.Target.GetParameter(i).Value = 0;
                        }
                        action.Source.StringParam = action.Target.StringParam;
                        action.Target.StringParam = null;

                        smartFactory.UpdateTarget(action.Target, 0);
                    }

                    if (comment != SmartConstants.CommentWait &&
                        comment != SmartConstants.CommentInlineActionList &&
                        comment != SmartConstants.CommentInlineMovementActionList)
                        action.Comment = comment;

                    bool mergeList = action.Id == SmartConstants.ActionCallTimedActionList &&
                                     (comment == SmartConstants.CommentInlineActionList ||
                                      comment == SmartConstants.CommentInlineMovementActionList);

                    if (action.Id == SmartConstants.ActionCallTimedActionList && line.Link == 0 && !mergeList)
                    {
                        var shouldMerge =
                            await TryMergeTimedActionList(action.GetParameter(0).Value, currentEvent, shouldMergeUserLastAnswer);
                        if (!shouldMerge.usedMultiple)
                        {
                            mergeList = shouldMerge.userAnswer ?? false;
                            shouldMergeUserLastAnswer = shouldMerge.userAnswer;
                        }
                    }

                    IReadOnlyList<ISmartScriptLine>? timedScript = null;
                    if (mergeList)
                    {
                        timedScript = await GetTimedActionList(action.GetParameter(0).Value);
                        mergeList = TimedListRows.CanBeInlined(timedScript, currentEvent);
                    }

                    if (mergeList)
                    {
                        var beginInlineAction = smartFactory.ActionFactory(SmartConstants.ActionBeginInlineActionList,
                            smartFactory.SourceFactory(SmartConstants.SourceSelf),
                            smartFactory.TargetFactory(SmartConstants.TargetSelf));
                        beginInlineAction.GetParameter(0).Value = action.GetParameter(1).Value;
                        beginInlineAction.GetParameter(1).Value = action.GetParameter(2).Value;
                        var pseudoScript = new SmartScript(
                            new SmartScriptSolutionItem((int)action.GetParameter(0).Value,
                                SmartScriptType.TimedActionList),
                            smartFactory, smartDataManager, messageBoxService, editorFeatures, this);
                        await Import(pseudoScript, doNotTouchIfPossible, timedScript!, new List<IConditionLine>(),
                            new List<IConditionLine>());
                        currentEvent.AddAction(beginInlineAction);
                        foreach (var e in pseudoScript.Events)
                        {
                            if (e.GetParameter(0).Value > 0 || e.GetParameter(1).Value > 0)
                            {
                                var afterAction = smartFactory.ActionFactory(SmartConstants.ActionAfter, null, null);
                                afterAction.GetParameter(0).Value = e.GetParameter(0).Value;
                                afterAction.GetParameter(1).Value = e.GetParameter(0).Value == e.GetParameter(1).Value
                                    ? 0
                                    : e.GetParameter(1).Value;
                                currentEvent.AddAction(afterAction);
                            }

                            foreach (var a in e.Actions)
                            {
                                if (a.Comment == SmartConstants.CommentInlineRepeatActionList)
                                {
                                    onTimedEventToRemove.Add((int)a.GetParameter(0).Value);
                                    var actualAction = smartFactory.ActionFactory(SmartConstants.ActionRepeatTimedActionList, null, null);
                                    currentEvent.AddAction(actualAction);
                                }
                                else
                                    currentEvent.AddAction(a);
                            }
                        }
                    }
                    else
                    {
                        if (action.Id == SmartConstants.ActionCreateTimed && comment == SmartConstants.CommentWait)
                            triggerIdToActionParent[action.GetParameter(0).Value] = currentEvent;
                        currentEvent.AddAction(action);
                    }
                }

                if (source == SmartScriptType.TimedActionList &&
                    (line.EventFlags & SmartConstants.EventFlagActionListWaits) ==
                    SmartConstants.EventFlagActionListWaits)
                {
                    var awaitAction = smartFactory.ActionFactory(SmartConstants.ActionAwaitTimedList,
                        smartFactory.SourceFactory(SmartConstants.SourceNone),
                        smartFactory.TargetFactory(SmartConstants.TargetNone));
                    currentEvent.AddAction(awaitAction);
                }

                if (doubleLinks.Contains(line.Link))
                {
                    var actionCallLinkedAsTrigger = smartFactory.ActionFactory(SmartConstants.ActionCreateTimed,
                        smartFactory.SourceFactory(SmartConstants.ActionNone),
                        smartFactory.TargetFactory(SmartConstants.TargetNone));
                    actionCallLinkedAsTrigger.GetParameter(0).Value = linkToTriggerTimedEventId![line.Link];
                    currentEvent.AddAction(actionCallLinkedAsTrigger);
                }
                else if (linkedRows.Contains(line.Link))
                    linkToSmartEventParent[line.Link] = currentEvent;
            }

            var sortedTriggers = triggerIdToEvent.Keys.ToList();
            sortedTriggers.Reverse();
            foreach (long triggerId in sortedTriggers)
            {
                SmartEvent @event = triggerIdToEvent[triggerId];
                if (!triggerIdToActionParent.ContainsKey(triggerId))
                    continue;

                SmartEvent caller = triggerIdToActionParent[triggerId];

                int indexOfAction = -1;
                for (int i = 0; i < caller.Actions.Count; ++i)
                {
                    if (caller.Actions[i].Id == SmartConstants.ActionCreateTimed &&
                        caller.Actions[i].GetParameter(1).Value == caller.Actions[i].GetParameter(2).Value &&
                        caller.Actions[i].GetParameter(0).Value == triggerId)
                    {
                        indexOfAction = i;
                        break;
                    }
                }

                if (indexOfAction == -1)
                    continue;

                long waitTime = caller.Actions[indexOfAction].GetParameter(1).Value;
                if (indexOfAction > 0 && caller.Actions[indexOfAction - 1].Id == SmartConstants.ActionCreateTimed)
                    waitTime -= caller.Actions[indexOfAction - 1].GetParameter(1).Value;
                SmartAction waitAction = smartFactory.ActionFactory(SmartConstants.ActionWait,
                    smartFactory.SourceFactory(SmartConstants.SourceNone),
                    smartFactory.TargetFactory(SmartConstants.TargetNone));
                waitAction.GetParameter(0).Value = waitTime;

                caller.Actions.RemoveAt(indexOfAction);
                caller.InsertAction(waitAction, indexOfAction++);
                script.Events.Remove(@event);
                foreach (SmartAction a in @event.Actions)
                    caller.InsertAction(a, indexOfAction++);
            }

            foreach (var e in script.Events)
            {
                if (e.Actions.Count > 0)
                {
                    var a = e.Actions[^1];
                    if (a.Id is SmartConstants.ActionStartWaypointsPath)
                        startPathToActionParent[a.GetParameter(1).Value] = e; // path id
                    else if (a.Id is SmartConstants.ActionMovePoint)
                        startPathToActionParent[a.GetParameter(0).Value] = e; // point id
                }
            }

            for (var index = script.Events.Count - 1; index >= 0; index--)
            {
                var e = script.Events[index];

                if (e.Actions.Count == 0 || e.Actions[0].Id != SmartConstants.ActionBeginInlineActionList)
                    continue;

                if (!startPathToActionParent.TryGetValue(e.GetParameter(1).Value, out var startPathEvent))
                    continue;

                if (!AfterMovementRows.CanBeMerged(startPathEvent, e))
                    continue;

                // (0 was written for all cores before: saved again, it is right)
                if ((e.Id == SmartConstants.EventWaypointsEnded && (e.GetParameter(0).Value == 0 || e.GetParameter(0).Value == currentCoreVersion.Current.SmartScriptFeatures.AnyPathPoint)) ||
                    (e.Id == SmartConstants.EventMovementInform &&
                     e.GetParameter(0).Value == SmartConstants.MovementTypePointMotionType &&
                     e.GetParameter(1).Value != 0))
                {
                    script.Events.Remove(e);
                    startPathEvent.AddAction(smartFactory.ActionFactory(SmartConstants.ActionAfterMovement, null, null));
                    for (int i = 1; i < e.Actions.Count; ++i)
                        startPathEvent.AddAction(e.Actions[i]);
                    // the next path is started there now
                    foreach (var (movement, parent) in startPathToActionParent.ToList())
                    {
                        if (parent == e)
                            startPathToActionParent[movement] = startPathEvent;
                    }
                }
            }

            if (onTimedEventToRemove.Count > 0)
            {
                for (var index = script.Events.Count - 1; index >= 0; index--)
                {
                    var e = script.Events[index];
                    if (e.Id != SmartConstants.EventTriggerTimed)
                        continue;

                    if (e.Actions.Count != 1)
                        continue;

                    if (e.Actions[0].Id != SmartConstants.ActionCallTimedActionList)
                        continue;

                    if (!onTimedEventToRemove.Contains((int)e.GetParameter(0).Value))
                        continue;

                    script.Events.RemoveAt(index);
                }
            }

            if (splitLinkedRows)
            {
                await script.MessageBoxService.ShowDialog(new MessageBoxFactory<bool>().SetTitle("Script modified")
                    .SetMainInstruction("Script with linked rows that have their own flags or phases")
                    .SetContent(
                        "This script contains linked rows which run only once or only in some phases, unlike the event they are linked to. In this editor all actions of an event share its flags and phases, therefore those rows have been moved to separate events, started with trigger_timed_event. The effect of the script should be the same")
                    .SetFooter("Nothing has been saved yet. This is just a note about the loaded script.")
                    .WithOkButton(false)
                    .SetIcon(MessageBoxIcon.Warning)
                    .Build());
            }

            if (doubleLinks.Count > 0)
            {
                await script.MessageBoxService.ShowDialog(new MessageBoxFactory<bool>().SetTitle("Script modified")
                    .SetMainInstruction("Script with multiple links")
                    .SetContent(
                        "This script contains multiple events pointing to the same event (at least two events have the same `link` field). This is not supported by design in this editor. Therefore those links has been replaced with trigger_timed_event for you. The effect of the script should be the same")
                    .SetFooter("Nothing has been saved nowhere yet. This is just an note about loaded script.")
                    .WithOkButton(false)
                    .SetIcon(MessageBoxIcon.Warning)
                    .Build());
            }
        }

        /// <summary>turns an event made of a linked row into a timed event, which other events can start</summary>
        private void MakeTimedEvent(SmartEvent linked, int timedEventId)
        {
            smartFactory.UpdateEvent(linked, SmartConstants.EventTriggerTimed);
            linked.GetParameter(0).Value = timedEventId;
            linked.Chance.Value = 100; // the cores don't roll the chance of a linked row
        }

        private static int FirstFreeTimedEvent(IReadOnlyList<ISmartScriptLine> lines)
        {
            long last = 0;
            foreach (var line in lines)
            {
                if (line.EventType == SmartConstants.EventTriggerTimed)
                    last = Math.Max(last, line.EventParam1);

                if (line.ActionType is SmartConstants.ActionCreateTimed or SmartConstants.ActionTriggerTimed or SmartConstants.ActionRemoveTimed)
                    last = Math.Max(last, line.ActionParam1);
                else if (line.ActionType == SmartConstants.ActionTriggerRandomTimed)
                    last = Math.Max(last, line.ActionParam2);
            }
            return (int)last + 1;
        }

        private async Task<IReadOnlyList<ISmartScriptLine>> GetTimedActionList(long id) =>
            (await databaseProvider.GetScriptForAsync(0, (int)id, SmartScriptType.TimedActionList)).ToList();

        private async Task<(bool usedMultiple, bool? userAnswer)> TryMergeTimedActionList(long timedActionList, SmartEvent caller, bool? mergeIfPossible)
        {
            if (mergeIfPossible is false)
                return (true, mergeIfPossible);

            var lines = await databaseProvider.GetLinesCallingSmartTimedActionList((int)timedActionList);
            if (lines.Count > 1)
                return (true, mergeIfPossible);

            if (!TimedListRows.CanBeInlined(await GetTimedActionList(timedActionList), caller))
                return (true, mergeIfPossible);

            if (mergeIfPossible is true)
                return (false, mergeIfPossible);

            return (false, await messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
                .SetTitle("Merge timed action list")
                .SetMainInstruction("Do you want to merge timed action list into main script?")
                .SetContent(
                    "The editor has detected calling timed action list, that is called only once in whole database.\n\nThat means this timed action list can be merged into the main script.\nThe generated query will be the same as now.\n\nDo you want to merge it?")
                .WithYesButton(true)
                .WithNoButton(false)
                .SetIcon(MessageBoxIcon.Information)
                .Build()));
        }
    }
}