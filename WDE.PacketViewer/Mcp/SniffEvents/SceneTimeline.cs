using System.Text;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Mcp.SniffEvents;

internal static class SceneTimeline
{
    /// <summary>One line of the timeline.</summary>
    public static string Describe(this SceneStep step, bool hasNumber, IDbcSpellService spells)
    {
        var text = new StringBuilder($"{step.Time,7} ms  {step.Entry}");
        if (hasNumber)
            text.Append($" #{step.Number}");
        text.Append($": {step.Kind} ");
        if (step.Kind is SceneStepKind.Cast or SceneStepKind.PlayerCast or SceneStepKind.RemoveAura)
            text.Append($"{step.Id} {spells.GetName(step.Id)}");
        else if (step.Id != 0 && step.Kind != SceneStepKind.Teleport)
            text.Append(step.Kind == SceneStepKind.Talk ? $"with emote {step.Id}: " : step.Id.ToString());
        if (step.OtherEmotes.Count > 0)
            text.Append($" (or {string.Join(", ", step.OtherEmotes)})");
        if (step.Equipment is { } held)
            text.Append($"{held.MainHand}, {held.OffHand}, {held.Ranged}{(step.IsUsualEquipment ? " (its usual equipment)" : "")}");
        text.AppendJoin(" | ", step.Texts);
        if (ScenePosition.Of(step.Position) is { } position)
            text.Append($" to {(step.ToPlayer ? "the player at " : step.ToHome ? "its own place " : step.Goal is { } goal ? $"the {SceneGoal.Describe(goal.Target)}{(goal.IsUnseen ? " (never seen)" : goal.IsOnePlace ? " (always this one)" : "")} beside " : "")}{position}{(step.OnTransport ? " in the coordinates of its transport" : "")}");
        if (step.Orientation is { } orientation)
            text.Append($", facing {orientation:0.##}");
        if (step.Runs)
            text.Append(", runs");
        if (step.TargetsPlayer)
            text.Append(" on the player");
        else if (step.Kind != SceneStepKind.Move && step is { TargetEntry: { } target, TargetsSelf: false })
            text.Append($" on {target}");
        return text.ToString();
    }
}
