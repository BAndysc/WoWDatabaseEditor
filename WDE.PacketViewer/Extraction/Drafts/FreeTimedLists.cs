using System.Threading.Tasks;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Numbers for new timed action lists.</summary>
internal static class FreeTimedLists
{
    /// <summary>The numbers of the timed lists of a creature begin with its entry.</summary>
    private const int ListsOfEntry = 100;

    /// <param name="database">tells which ones are taken</param>
    /// <param name="entry">of the creature</param>
    /// <param name="skip">so many free ones are taken by the lists of the draft</param>
    public static async Task<uint> FindFreeList(this IDatabaseProvider database, uint entry, int skip)
    {
        var id = entry * ListsOfEntry;
        while ((await database.GetScriptForAsync(0, (int)id, SmartScriptType.TimedActionList)).Count > 0 || skip-- > 0)
            id++;
        return (uint)id;
    }
}
