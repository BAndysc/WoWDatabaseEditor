using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Test.Extraction;

public class ScriptedPathsTests
{
    private const uint Entry = 41023, Guid = 333523;
    private const int List = 4102300, NextList = 4102301;

    private static ISmartScriptLine Line(SmartActionType action, long param = 0)
    {
        var line = Substitute.For<ISmartScriptLine>();
        line.ActionType.Returns((int)action);
        line.ActionParam1.Returns(param);
        return line;
    }

    [TestCase(SmartActionType.WaypointStart, true)]
    [TestCase(SmartActionType.Talk, false)]
    public async Task ATimedListCanStartThePath(SmartActionType last, bool isTold)
    {
        var database = Substitute.For<IDatabaseProvider>();
        database.GetScriptForAsync(Entry, -(int)Guid, SmartScriptType.Creature).Returns([]);
        var starts = Line(SmartActionType.CallTimedActionList, List);
        // (the lists start each other for ever)
        var goesOn = Line(SmartActionType.CallTimedActionList, NextList);
        var again = Line(SmartActionType.CallTimedActionList, List);
        var walks = Line(last);
        database.GetScriptForAsync(Entry, (int)Entry, SmartScriptType.Creature).Returns([starts]);
        database.GetScriptForAsync(Entry, List, SmartScriptType.TimedActionList).Returns([goesOn]);
        database.GetScriptForAsync(Entry, NextList, SmartScriptType.TimedActionList).Returns([again, walks]);
        var spawn = Substitute.For<ICreature>();
        spawn.Entry.Returns(Entry);
        spawn.Guid.Returns(Guid);
        spawn.MovementType.Returns(MovementType.Waypoint);
        Assert.That(await new ScriptedPaths(database).WhyWithout(spawn) != null, Is.EqualTo(isTold));
    }

    [TestCase(MovementType.Idle, SmartActionType.Emote, 10_000, true)]
    [TestCase(MovementType.Waypoint, SmartActionType.Emote, 10_000, false, Description = "it has a path already")]
    [TestCase(MovementType.Idle, SmartActionType.PauseMovement, 10_000, false, Description = "the list stops it")]
    [TestCase(MovementType.Idle, SmartActionType.SetRoot, 10_000, false, Description = "it can't walk")]
    [TestCase(MovementType.Idle, SmartActionType.Emote, 1000, false, Description = "over at once")]
    public async Task ATalkOfWhoStandsNeedsAPauseOnAPath(MovementType movement, SmartActionType first, int waitMs, bool isTold)
    {
        var database = Substitute.For<IDatabaseProvider>();
        ISmartScriptLine[] list = [Line(first), Line(SmartActionType.Talk)];
        foreach (var line in list)
        {
            line.EntryOrGuid.Returns(List);
            line.ScriptSourceType.Returns((int)SmartScriptType.TimedActionList);
        }
        list[1].EventParam1.Returns(waitMs);
        var starts = Line(SmartActionType.CallTimedActionList, List);
        database.GetScriptForAsync(Entry, -(int)Guid, SmartScriptType.Creature).Returns([]);
        database.GetScriptForAsync(Entry, (int)Entry, SmartScriptType.Creature).Returns([starts]);
        database.GetScriptForAsync(Entry, List, SmartScriptType.TimedActionList).Returns(list);
        var spawn = Substitute.For<ICreature>();
        spawn.Entry.Returns(Entry);
        spawn.Guid.Returns(Guid);
        spawn.MovementType.Returns(movement);
        Assert.That(await new ScriptedPaths(database).WhatNeedsPause(spawn) != null, Is.EqualTo(isTold));
    }
}
