using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "TrinityMaster", "TrinityCata", "Azeroth")]
public class SmartScriptReader : ISniffScriptReader
{
    private const int Always = 100;

    private readonly IDatabaseProvider database;
    private readonly IMcpToolCaller tools;
    private readonly ISmartScriptDialect dialect;

    public SmartScriptReader(IDatabaseProvider database, IMcpToolCaller tools, ISmartScriptDialect dialect)
    {
        this.database = database;
        this.tools = tools;
        this.dialect = dialect;
    }

    private sealed record SmartScriptContent(IReadOnlyList<SmartEvent> Events, bool FromOpenDocument);

    public async Task<ScriptedCreature> ReadCreature(long entryOrGuid, uint entry, ScriptDrafts drafts)
    {
        var draft = drafts.Of<SmartScriptDraft>(ScriptTools.SmartScriptUpdate).FirstOrDefault(d => d.EntryOrGuid == entryOrGuid && d.ScriptType == SmartScriptType.Creature);
        var current = draft == null ? await tools.TryRead<SmartScriptContent>(ScriptTools.SmartScriptGet, new SmartScriptReference(entryOrGuid, SmartScriptType.Creature)) : null;
        var events = draft?.Script.Events ?? current?.Events ?? [];
        var creature = new ScriptedCreature
        {
            Events = events.Count,
            Origin = draft != null ? ScriptOrigin.Draft : events.Count == 0 ? ScriptOrigin.None : current!.FromOpenDocument ? ScriptOrigin.OpenDocument : ScriptOrigin.Database
        };
        var texts = await TextsOf(entry, drafts);
        for (int i = 0; i < events.Count; ++i)
            Read(creature, events[i], new ScriptPlace(ScriptPart.Event, i), texts);
        return creature;
    }

    /// <summary>The texts of the creature by their groups, with the ones which a draft adds.</summary>
    private async Task<ILookup<long, string>> TextsOf(uint entry, ScriptDrafts drafts)
    {
        var known = (await database.GetCreatureTextsByEntryAsync(entry)).Select(t => (group: (long)t.GroupId, text: t.Text));
        var added = drafts.Of<CreatureTextsDraft>(ScriptTools.TableChange).Where(d => d.Rows != null).SelectMany(d => d.Rows).Where(r => r.Entry == entry).Select(r => (group: r.Group, text: (string?)r.Text));
        return known.Concat(added).Where(t => !string.IsNullOrEmpty(t.text)).ToLookup(t => t.group, t => t.text!);
    }

    private void Read(ScriptedCreature creature, SmartEvent e, ScriptPlace place, ILookup<long, string> texts)
    {
        var chance = e.Chance ?? Always;
        var isInPhase = e.Phases is not (null or 0);
        var isInList = false;
        foreach (var action in e.Actions ?? [])
        {
            // what others do is not of this creature
            if (action.Source is not (null or { Id: SmartTargetType.None or SmartTargetType.Self }))
                continue;
            switch (action.Id)
            {
                case SmartActionType.BeginInlineActionList:
                    isInList = true;
                    creature.Notes.Add($"Event {place.Index} has a timed list: compare it with sniff_verify_scene");
                    break;
                case SmartActionType.Cast or SmartActionType.Emote or SmartActionType.RandomEmote when e.Id == SmartEventType.UpdateOutOfCombat:
                    if (!isInList && e.Flags?.HasFlag(SmartEventFlags.NotRepeatable) != true)
                        creature.Ambient.Add(new ScriptedAmbient(place, new AmbientAction
                        {
                            Spell = action.Id == SmartActionType.Cast ? (uint)action.Params[0] : 0,
                            Emotes = action.Id == SmartActionType.Cast ? [] : [.. action.Params.Where(p => p != 0).Select(p => (uint)p).Distinct()],
                            TargetEntry = action.Target is { Id: SmartTargetType.ClosestCreature } target ? (uint)target.Params[0] : null,
                            RepeatMin = (int)e.Params[2], RepeatMax = (int)e.Params[3]
                        }, !isInPhase && chance == Always));
                    break;
                case SmartActionType.Cast or SmartActionType.SelfCast or SmartActionType.InvokerCast:
                    var on = action.Id == SmartActionType.SelfCast ? SmartTargetType.Self : action.Target?.Id ?? SmartTargetType.None;
                    var how = isInPhase || isInList || action.Id == SmartActionType.InvokerCast ? null : e.Id == SmartEventType.Death
                        ? new CombatSpell { Spell = (uint)action.Params[0], Cast = CombatCast.Death }
                        : ScriptedSpells.Read(e.Id, e.Flags ?? SmartEventFlags.None, e.Params, action.Params, on, dialect);
                    creature.Casts.Add(new ScriptedCast(place, chance, (uint)action.Params[0], how,
                        on is SmartTargetType.Self or SmartTargetType.Victim or SmartTargetType.Random or SmartTargetType.RandomNotTop or SmartTargetType.Invoker));
                    break;
                case SmartActionType.Talk:
                    var lines = texts[action.Params[0]].ToList();
                    if (lines.Count == 0)
                        creature.Notes.Add($"Event {place.Index} says the group {action.Params[0]}, which is not in creature_text");
                    else
                        creature.Lines.Add(new ScriptedLine(place, chance, isInPhase || isInList ? null : e.Id switch
                        {
                            SmartEventType.Aggro => CombatCast.Aggro,
                            SmartEventType.Death => CombatCast.Death,
                            _ => null
                        }, lines));
                    break;
                case SmartActionType.FleeForAssist:
                    creature.Flights.Add(new ScriptedFlight(place, e.Id == SmartEventType.Health ? (int)e.Params[1] : 0));
                    break;
            }
        }
    }
}
