using System;
using System.Reactive.Linq;
using System.Text;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using WDE.Common.Avalonia.Controls;
using WDE.EventAiEditor.Models;
using WDE.MVVM;
using WDE.MVVM.Observable;

namespace WDE.EventAiEditor.Avalonia.Editor.UserControls
{
    public class EventAiEventFlagsView : EventBadges
    {
        private IDisposable? flagsDisposable;
        private static readonly StringBuilder sb = new();

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            flagsDisposable?.Dispose();
            flagsDisposable = null;
            Bind();
        }

        protected override void OnAttachedToLogicalTree(LogicalTreeAttachmentEventArgs e)
        {
            base.OnAttachedToLogicalTree(e);
            if (flagsDisposable == null)
                Bind();
        }

        private void Bind()
        {
            if (DataContext is not EventAiEvent se)
            {
                Clear();
                return;
            }

            var flagsObservable = se.Flags.ToObservable(t => t.Value);
            var phasesObservable = se.Phases.ToObservable(t => t.Value);
            flagsDisposable = flagsObservable.CombineLatest(phasesObservable, (flags, phases) => (flags, phases))
                .SubscribeAction(tuple => Update(se, tuple.flags, tuple.phases));
        }

        private void Update(EventAiEvent se, long eventFlags, long inversePhases)
        {
            Clear();
            sb.Clear();

            if (eventFlags > 0 && se.Flags.Parameter.HasItems)
            {
                foreach (var item in se.Flags.Parameter.Items!)
                {
                    if (item.Key == 0 || (eventFlags & item.Key) == 0)
                        continue;
                    var flag = (EventAiFlag)item.Key;
                    Add(FlagLabel(flag), EventBadgeKind.Flag, FlagIcon(flag));
                    if (sb.Length > 0)
                        sb.Append('\n');
                    sb.Append(item.Value.Name);
                    if (item.Value.Description != null)
                        sb.Append(": ").Append(item.Value.Description);
                }
            }

            if (inversePhases > 0)
            {
                if (sb.Length > 0)
                    sb.Append('\n');
                sb.Append("Does NOT run in script phase ");
                AppendPhaseList(sb, inversePhases, 0, "-", ", ");
                var text = new StringBuilder("P≠");
                AppendPhaseList(text, inversePhases, 0, "-", ",");
                Add(text.ToString(), EventBadgeKind.Phase);
            }

            ToolTip.SetTip(this, sb.Length > 0 ? sb.ToString() : null);
        }

        /// <summary>Appends the set bits of the mask as phase numbers (bit 0 = phase firstPhase),
        /// consecutive runs of 3+ joined with rangeSeparator ("0-2, 5").</summary>
        internal static void AppendPhaseList(StringBuilder sb, long mask, int firstPhase, string rangeSeparator, string listSeparator)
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

        private static EventBadgeIcon FlagIcon(EventAiFlag flag)
        {
            switch (flag)
            {
                case EventAiFlag.Repeatable: return EventBadgeIcon.Repeat;
                case EventAiFlag.DebugOnly: return EventBadgeIcon.Bug;
                case EventAiFlag.CombatAction: return EventBadgeIcon.Swords;
                case EventAiFlag.RandomAction: return EventBadgeIcon.Dice;
                case EventAiFlag.MeleeModeOnly: return EventBadgeIcon.Sword;
                case EventAiFlag.RangedModeOnly: return EventBadgeIcon.Arrow;
                default: return EventBadgeIcon.None;
            }
        }

        private static string FlagLabel(EventAiFlag flag)
        {
            switch (flag)
            {
                case EventAiFlag.Difficulty0: return "D0";
                case EventAiFlag.Difficulty1: return "D1";
                case EventAiFlag.Difficulty2: return "D2";
                case EventAiFlag.Difficulty3: return "D3";
                default: return "?";
            }
        }

        protected override void OnDetachedFromLogicalTree(LogicalTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromLogicalTree(e);
            flagsDisposable?.Dispose();
            flagsDisposable = null;
        }
    }
}
