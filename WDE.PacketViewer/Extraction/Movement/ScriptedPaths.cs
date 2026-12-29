using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>Tells which creatures walk on a path because of their script, and not because of their spawn.</summary>
internal sealed class ScriptedPaths(IDatabaseProvider database)
{
    public async Task<bool> WalksByScript(ICreature spawn)
    {
        // a script of the spawn replaces the one of the entry
        var lines = await database.GetScriptForAsync(spawn.Entry, -(int)spawn.Guid, SmartScriptType.Creature);
        if (lines.Count == 0)
            lines = await database.GetScriptForAsync(spawn.Entry, (int)spawn.Entry, SmartScriptType.Creature);
        return lines.Any(l => (SmartActionType)l.ActionType is SmartActionType.WaypointStart or SmartActionType.MovementPathStart);
    }
}
