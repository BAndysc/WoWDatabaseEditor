using Prism.Events;

namespace WDE.Common.Events
{
    /// <summary>Asks to show a spell (by its id) to the user in the page of spell details, from anywhere and from any thread.</summary>
    public class ShowSpellInfoEvent : PubSubEvent<uint>
    {
    }
}
