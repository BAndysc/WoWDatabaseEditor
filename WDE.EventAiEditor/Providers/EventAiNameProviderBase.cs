using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.Solution;
using WDE.EventAiEditor.Models;

namespace WDE.EventAiEditor.Providers
{
    public class EventAiNameProviderBase<T> : ISolutionNameProvider<T>, ISolutionNameProviderAsync<T> where T : IEventAiSolutionItem
    {
        private readonly ICachedDatabaseProvider database;

        public EventAiNameProviderBase(ICachedDatabaseProvider database)
        {
            this.database = database;
        }
        
        private string? TryGetName(int entryOrGuid)
        {
            uint? entry = 0;
            if (entryOrGuid < 0)
                entry = database.GetCachedCreatureByGuid(0, (uint)-entryOrGuid)?.Entry;
            else
                entry = (uint)entryOrGuid;
                    
            if (entry.HasValue)
                return database.GetCachedCreatureTemplate(entry.Value)?.Name;

            return null;
        }

        // right after the editor starts the creature cache is still loading: the tab said "Creature 448 ai script"
        // instead of "Hogger ai script". The editor asks for this name once the document opens.
        public virtual async Task<string> GetNameAsync(T item)
        {
            uint? entry = item.EntryOrGuid >= 0
                ? (uint)item.EntryOrGuid
                : (await database.GetCreatureByGuidAsync(0, (uint)-item.EntryOrGuid))?.Entry;
            var name = entry.HasValue ? (await database.GetCreatureTemplate(entry.Value))?.Name : null;
            return Format(item, name);
        }

        public virtual string GetName(T item) => Format(item, TryGetName(item.EntryOrGuid));

        private static string Format(T item, string? name)
        {
            if (!string.IsNullOrEmpty(name))
            {
                if (item.EntryOrGuid < 0)
                    return name + " with guid " + -item.EntryOrGuid;
                return name;
            }
            
            int entry = item.EntryOrGuid;

            if (entry > 0)
                return "Creature " + entry;

            return "Creature with guid " + -entry;
        }
    }
}