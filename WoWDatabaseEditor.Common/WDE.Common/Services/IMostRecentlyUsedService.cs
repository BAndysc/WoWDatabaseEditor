using System.Collections.Generic;
using WDE.Module.Attributes;

namespace WDE.Common.Services
{
    [UniqueProvider]
    public interface IMostRecentlyUsedService
    {
        IEnumerable<ISolutionItem> MostRecentlyUsed { get; }

        /// <summary>Removes the item from the list (it couldn't be opened, i.e. an entry of another core).</summary>
        void Forget(ISolutionItem item);

        event System.Action? Changed;
    }
}