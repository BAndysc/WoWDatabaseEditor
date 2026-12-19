using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using AvaloniaStyles;
using System.Text;
using WDE.Common.Avalonia.Controls;
using WDE.Common.Avalonia.Utils;
using WDE.Common.Parameters;
using WDE.MVVM;
using WDE.MVVM.Observable;
using WDE.SmartScriptEditor.Editor;
using WDE.SmartScriptEditor.Models;

namespace WDE.SmartScriptEditor.Avalonia.Editor.UserControls
{
    public class SmartEventFlagMapping
    {
        public long NonRepeatable { get; }
        public long DebugOnly { get; }
        public long WhileCharmed { get; }
        public long DontReset { get; }
        public long Difficulty0 { get; }
        public long Difficulty1 { get; }
        public long Difficulty2 { get; }
        public long Difficulty3 { get; }
        public long DifficultyLfr { get; }
        public long DifficultyFlex { get; }
        public long Template { get; }
        public long ConditionFailedTime { get; }
        public long ConditionFailedOnce { get; }
        public long UpdateTimer { get; }
        public long NonBreakableLink { get; }
        
        public bool HasValues { get; }
        
        public SmartEventFlagMapping(IEditorFeatures editorFeatures)
        {
            var param = editorFeatures.EventFlagsParameter;
            if (param.Items == null)
                return;

            HasValues = true;
            NonRepeatable = GetValue(param.Items.FirstOrDefault(x => x.Value.Name == "Not repeatable"));
            DebugOnly = GetValue(param.Items.FirstOrDefault(x => x.Value.Name == "Debug only"));
            WhileCharmed = GetValue(param.Items.FirstOrDefault(x => x.Value.Name == "While charmed"));
            DontReset = GetValue(param.Items.FirstOrDefault(x => x.Value.Name == "Don't reset"));
            Difficulty0 = GetValue(param.Items.FirstOrDefault(x => x.Value.Name == "Difficulty 0"));
            Difficulty1 = GetValue(param.Items.FirstOrDefault(x => x.Value.Name == "Difficulty 1"));
            Difficulty2 = GetValue(param.Items.FirstOrDefault(x => x.Value.Name == "Difficulty 2"));
            Difficulty3 = GetValue(param.Items.FirstOrDefault(x => x.Value.Name == "Difficulty 3"));
            DifficultyLfr = GetValue(param.Items.FirstOrDefault(x => x.Value.Name == "LFR difficulty"));
            DifficultyFlex = GetValue(param.Items.FirstOrDefault(x => x.Value.Name == "Flex difficulty"));
            Template = GetValue(param.Items.FirstOrDefault(x => x.Value.Name.Contains("tpl")));
            ConditionFailedTime = GetValue(param.Items.FirstOrDefault(x => x.Value.Name.Contains("condition")&& x.Value.Name.Contains("time")));
            ConditionFailedOnce = GetValue(param.Items.FirstOrDefault(x => x.Value.Name.Contains("Condition")&& x.Value.Name.Contains("1×")));
            UpdateTimer = GetValue(param.Items.FirstOrDefault(x => x.Value.Name.Contains("tmr")));
            NonBreakableLink = GetValue(param.Items.FirstOrDefault(x => x.Value.Name.Contains("breakable")));
        }

        private long GetValue(KeyValuePair<long,SelectOption> pair)
        {
            if (pair.Key == 0)
                return -1;
            return pair.Key;
        }
    }
    
    public class SmartEventFlagsView : EventBadges
    {
        private IDisposable? flagsDisposable;
        private readonly SmartEventFlagMapping flagsMapping;
        private static readonly StringBuilder sb = new();

        public SmartEventFlagsView()
        {
            flagsMapping = ViewBind.ResolveViewModel<SmartEventFlagMapping>();
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            flagsDisposable?.Dispose();
            flagsDisposable = null;
            BindToDataContext();
        }

        protected override void OnAttachedToLogicalTree(LogicalTreeAttachmentEventArgs e)
        {
            base.OnAttachedToLogicalTree(e);
            if (flagsDisposable == null)
                BindToDataContext();
        }

        private void BindToDataContext()
        {
            if (DataContext is not SmartEvent se)
            {
                Clear();
                return;
            }

            var flagsObservable = se.Flags.ToObservable(t => t.Value);
            var phasesObservable = se.Phases.ToObservable(t => t.Value);
            flagsDisposable = flagsObservable.CombineLatest(phasesObservable, (flags, phases) => (flags, phases))
                .SubscribeAction(tuple => Update(se, tuple.flags, tuple.phases));
        }

        private void Update(SmartEvent e, long eventFlags, long phases)
        {
            Clear();
            sb.Clear();

            if (eventFlags > 0 && e.Flags.Parameter.HasItems)
            {
                foreach (var item in e.Flags.Parameter.Items!)
                {
                    if (item.Key == 0 || (eventFlags & item.Key) == 0)
                        continue;
                    Add(FlagLabel(item.Key), EventBadgeKind.Flag, FlagIcon(item.Key));
                    if (sb.Length > 0)
                        sb.Append('\n');
                    sb.Append(item.Value.Name);
                    if (!string.IsNullOrEmpty(item.Value.Description))
                        sb.Append(": ").Append(item.Value.Description);
                }
            }

            if (phases > 0)
            {
                if (sb.Length > 0)
                    sb.Append('\n');
                sb.Append("Runs only in script phase ");
                AppendPhaseList(sb, phases, 1, "-", ", ");
                var text = new StringBuilder("P");
                AppendPhaseList(text, phases, 1, "-", ",");
                Add(text.ToString(), EventBadgeKind.Phase);
            }

            ToolTip.SetTip(this, sb.Length > 0 ? sb.ToString() : null);
        }

        /// <summary>Appends the set bits of the mask as phase numbers (bit 0 = phase firstPhase),
        /// consecutive runs of 3+ joined with rangeSeparator ("1-3, 5").</summary>
        private static void AppendPhaseList(StringBuilder sb, long mask, int firstPhase, string rangeSeparator, string listSeparator)
        {
            bool first = true;
            for (int i = 0; i < 64; ++i)
            {
                if ((mask & (1L << i)) == 0)
                    continue;
                int start = i;
                while (i + 1 < 64 && (mask & (1L << (i + 1))) != 0)
                    ++i;
                if (!first)
                    sb.Append(listSeparator);
                first = false;
                sb.Append(start + firstPhase);
                if (i == start + 1)
                    sb.Append(listSeparator).Append(i + firstPhase);
                else if (i > start + 1)
                    sb.Append(rangeSeparator).Append(i + firstPhase);
            }
        }

        private EventBadgeIcon FlagIcon(long flag)
        {
            if (flag == flagsMapping.NonRepeatable)
                return EventBadgeIcon.Once;
            if (flag == flagsMapping.DebugOnly)
                return EventBadgeIcon.Bug;
            if (flag == flagsMapping.WhileCharmed)
                return EventBadgeIcon.Heart;
            if (flag == flagsMapping.DontReset)
                return EventBadgeIcon.Lock;
            if (flag == flagsMapping.Template)
                return EventBadgeIcon.Template;
            if (flag == flagsMapping.ConditionFailedOnce)
                return EventBadgeIcon.Alert;
            if (flag == flagsMapping.ConditionFailedTime)
                return EventBadgeIcon.Hourglass;
            if (flag == flagsMapping.UpdateTimer)
                return EventBadgeIcon.Clock;
            if (flag == flagsMapping.NonBreakableLink)
                return EventBadgeIcon.Link;
            return EventBadgeIcon.None;
        }

        private string FlagLabel(long flag)
        {
            if (flag == flagsMapping.Difficulty0)
                return "D0";
            if (flag == flagsMapping.Difficulty1)
                return "D1";
            if (flag == flagsMapping.Difficulty2)
                return "D2";
            if (flag == flagsMapping.Difficulty3)
                return "D3";
            if (flag == flagsMapping.DifficultyLfr)
                return "LFR";
            if (flag == flagsMapping.DifficultyFlex)
                return "flx";
            return "?";
        }

        protected override void OnDetachedFromLogicalTree(LogicalTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromLogicalTree(e);
            flagsDisposable?.Dispose();
            flagsDisposable = null;
        }
    }
}
