using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

public partial class DbScriptSceneReader
{
    /// <summary>Entry 0 = it is no creature, or not known. IsAnother = not the one with the script, but another one of its entry, null = not known.</summary>
    private readonly record struct Actor(uint Entry, long? Guid = null, bool IsGameObject = false, bool? IsAnother = false)
    {
        public static readonly Actor GameObject = new(0, null, true);

        public bool CanBePlayer => Entry == 0 && !IsGameObject;
    }

    /// <summary>AreSame = the source is the target. Two creatures of one entry are not.</summary>
    private readonly record struct Actors(Actor Source, Actor Target, bool AreSame)
    {
        public static Actors Alone(Actor actor) => new(actor, actor, true);

        /// <summary>The source of a relay is the target of the action which starts it, and the creature with the action is its target.</summary>
        /// <param name="target">of the action</param>
        /// <param name="self">the creature with the action</param>
        /// <param name="other">who made the event happen, or who summoned the creature</param>
        /// <param name="sender">of the AI event which made it happen</param>
        public static Actors OfRelay(EventAiTarget target, Actor self, Actor other, Actor sender = default) => target switch
        {
            EventAiTarget.EventSender => new Actors(sender, self, false),
            EventAiTarget.Self => Alone(self),
            EventAiTarget.Invoker or EventAiTarget.EventTarget or EventAiTarget.Spawner => new Actors(other, self, false),
            _ => new Actors(default, self, false)
        };
    }
}
