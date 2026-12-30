extern alias parser;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Google.Protobuf;
using NSubstitute;
using ProtoZeroSharp;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.SniffRenderer.Rendering;
using WowPacketParser.Proto;
using Written = parser::WowPacketParser.Proto;

namespace WDE.MapSpawns.Test;

/// <summary>Makes a sniff of packets as the parser writes them and builds the replay of it, the way the editor does.</summary>
internal sealed unsafe class SniffPackets
{
    private static readonly DateTime Start = new(2020, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly Written.Packets packets = new();

    /// <summary>Of the client, 0 = an old one</summary>
    public ulong GameBuild { get; init; }

    public static Written.UniversalGuid Player(ulong low) => new()
    {
        Type = Written.UniversalHighGuid.Player, Guid128 = new Written.UniversalGuid128 { Low = low, High = 0x0800000000000000 }
    };

    public static Written.UniversalGuid Transport(ulong low) => new()
    {
        Type = Written.UniversalHighGuid.Transport, Guid128 = new Written.UniversalGuid128 { Low = low, High = 0x2000000000000000 }
    };

    public static Written.UniversalGuid Creature(uint entry, ulong low) => new()
    {
        Type = Written.UniversalHighGuid.Creature, Entry = entry, Guid128 = new Written.UniversalGuid128 { Low = low, High = 0x2000000000000000UL | entry }
    };

    public static Written.UniversalGuid Vehicle(uint entry, ulong low) => new()
    {
        Type = Written.UniversalHighGuid.Vehicle, Entry = entry, Guid128 = new Written.UniversalGuid128 { Low = low, High = 0x3000000000000000UL | entry }
    };

    public static Written.Vec3 Point(float x, float y, float z) => new() { X = x, Y = y, Z = z };

    /// <summary>The server shows a unit at a place</summary>
    public SniffPackets Create(long time, Written.UniversalGuid who, float x, float y, float z, float facing = 0, bool comesIntoRange = false) => Add(time, p =>
    {
        var update = new Written.PacketUpdateObject();
        update.Created.Add(new Written.CreateObject
        {
            Guid = who,
            CreateType = comesIntoRange ? Written.CreateObjectType.InRange : Written.CreateObjectType.Spawn,
            Values = new Written.UpdateValues { Legacy = new Written.UpdateValuesLegacy() },
            Movement = new Written.MovementUpdate { Mover = who, Position = Point(x, y, z), Orientation = facing }
        });
        p.UpdateObject = update;
    });

    /// <summary>One packet with several who are created</summary>
    public SniffPackets CreateTogether(long time, params Written.UniversalGuid[] who) => Add(time, p =>
    {
        p.UpdateObject = new Written.PacketUpdateObject();
        foreach (var guid in who)
            p.UpdateObject.Created.Add(new Written.CreateObject
            {
                Guid = guid, CreateType = Written.CreateObjectType.InRange,
                Values = new Written.UpdateValues { Legacy = new Written.UpdateValuesLegacy() },
                Movement = new Written.MovementUpdate { Mover = guid, Position = Point(1, 2, 3) }
            });
    });

    public static Written.Vec4 Place(float x, float y, float z, float o = 0) => new() { X = x, Y = y, Z = z, O = o };

    /// <summary>A packet at the time, in milliseconds since the sniff began</summary>
    public SniffPackets Add(long time, Action<Written.PacketHolder> fill)
    {
        var holder = new Written.PacketHolder
        {
            BaseData = new Written.PacketBase
            {
                Number = packets.Packets_.Count,
                Time = new() { Seconds = new DateTimeOffset(Start).ToUnixTimeSeconds() + time / 1000, Nanos = (int)(time % 1000) * 1_000_000 }
            }
        };
        fill(holder);
        packets.Packets_.Add(holder);
        return this;
    }

    /// <summary>The packets, read the way the editor reads them, given to something which processes packets</summary>
    public void Feed(WowPacketParser.Proto.Processing.IPacketProcessor<bool> processor)
    {
        var read = Read();
        foreach (ref var packet in read.Packets_.AsSpan())
            processor.Process(in packet);
    }

    private Packets Read()
    {
        var bytes = packets.ToByteArray();
        // what is read points into what it was read from: left alone for as long as the test runs
        var memory = (byte*)NativeMemory.Alloc((nuint)Math.Max(bytes.Length, 1));
        bytes.CopyTo(new Span<byte>(memory, bytes.Length));
        var arena = new ArenaAllocator();
        var read = new Packets();
        var reader = new ProtoReader(memory, bytes.Length);
        read.Read(ref reader, ref arena);
        return read;
    }

    /// <summary>The replay of all packets</summary>
    public SniffReplay Build() => Build(static _ => true);

    /// <summary>The replay of the packets of these numbers, as when the others are filtered out</summary>
    public SniffReplay Build(Func<int, bool> isInReplay, Func<UniversalGuid, bool>? isHidden = null, Func<UniversalGuid, bool>? isNamed = null)
    {
        var read = Read();
        var paths = Substitute.For<IWaypointProcessor>();
        paths.State.Returns(new Dictionary<UniversalGuid, IWaypointProcessor.UnitMovementState>());
        var builder = new SniffReplayBuilder(Substitute.For<IAuraSlotTracker>(), Substitute.For<IDbcSpellService>(),
            Substitute.For<ICachedDatabaseProvider>(), paths);
        builder.Initialize(GameBuild);
        var all = read.Packets_.AsSpan();
        int last = all.Length - 1;
        while (last >= 0 && !isInReplay(all[last].BaseData.Number))
            --last;
        for (int i = 0; i < all.Length; ++i)
        {
            if (isInReplay(all[i].BaseData.Number))
                builder.Process(in all[i]);
            else if (i < last || builder.WantsOther(in all[i]))
                builder.ProcessOther(in all[i]);
            else
                break;
        }
        return builder.BuildReplay(isHidden, isNamed);
    }
}
