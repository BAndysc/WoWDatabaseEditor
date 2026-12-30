extern alias parser;
using System;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Utils;
using WDE.SniffRenderer.Rendering;
using Written = parser::WowPacketParser.Proto;

namespace WDE.MapSpawns.Test;

public class SniffReplayBuilderTests
{
    private static Written.PacketClientMove Moved(Written.UniversalGuid who, float x, float y, float z) =>
        new() { Mover = who, Position = SniffPackets.Place(x, y, z) };

    [Test]
    public void ThePlayerGoesSmoothlyBetweenWhatItsClientSays()
    {
        var player = SniffPackets.Player(1);
        var replay = new SniffPackets()
            .Add(0, p => p.ClientMove = Moved(player, 100, 100, 10))
            .Add(500, p => p.ClientMove = Moved(player, 110, 100, 10))
            .Add(1000, p => p.ClientMove = Moved(player, 120, 100, 10))
            .Build();

        var obj = replay.AllObjects[replay.PlayerGuid];
        Assert.That(obj.Position.GetValueAt(250).X, Is.EqualTo(105).Within(0.01f));
        Assert.That(obj.Position.GetValueAt(750).X, Is.EqualTo(115).Within(0.01f));
        Assert.That(obj.Transport.GetValueAt(750) == default);
    }

    private static Written.PacketUnitMove Seen(Written.UniversalGuid who, float x, float y, float z, float facing = 1) =>
        new() { Mover = who, Position = SniffPackets.Place(x, y, z, facing) };

    [Test]
    public void AnotherPlayerGoesAsTheServerTellsOfThem()
    {
        var player = SniffPackets.Player(1);
        var other = SniffPackets.Player(2);
        var replay = new SniffPackets()
            .Add(0, p => p.ClientMove = Moved(player, 0, 50, 10))
            .Create(0, other, 100, 100, 10)
            .Add(1000, p => p.UnitMove = Seen(other, 100, 100, 10, 2))
            .Add(1500, p => p.UnitMove = Seen(other, 100, 110, 10, 2))
            .Build();

        var obj = replay.AllObjects.Single(o => o.Value != replay.AllObjects[replay.PlayerGuid]).Value;
        Assert.That(obj.Position.GetValueAt(1250).Y, Is.EqualTo(105).Within(0.01f));
        Assert.That(obj.Orientation.GetValueAt(1500), Is.EqualTo(2).Within(0.01f));
    }

    [Test]
    public void AfterALongSilenceAnotherPlayerIsNotDraggedToWhereTheyAreSeenAgain()
    {
        var other = SniffPackets.Player(2);
        var replay = new SniffPackets()
            .Create(0, other, 100, 100, 10)
            .Add(1000, p => p.UnitMove = Seen(other, 100, 100, 10))
            .Add(61000, p => p.UnitMove = Seen(other, 300, 100, 10))
            .Build();

        var obj = replay.AllObjects.Single().Value;
        Assert.That(obj.Position.GetValueAt(31000).X, Is.EqualTo(100).Within(0.01f));
        Assert.That(obj.Position.GetValueAt(61000).X, Is.EqualTo(300).Within(0.01f));
    }

    [Test]
    public void WhatTheServerSaysOfThePlayerItselfIsLeftToItsClient()
    {
        var player = SniffPackets.Player(1);
        var replay = new SniffPackets()
            .Add(0, p => p.ClientMove = Moved(player, 100, 100, 10))
            .Add(500, p => p.UnitMove = Seen(player, 500, 500, 10))
            .Add(1000, p => p.ClientMove = Moved(player, 110, 100, 10))
            .Build();

        Assert.That(replay.AllObjects[replay.PlayerGuid].Position.GetValueAt(500).X, Is.EqualTo(105).Within(0.01f));
    }

    [Test]
    public void OnAShipThePlaceOfThePlayerIsToldFromIt()
    {
        var player = SniffPackets.Player(1);
        var ship = SniffPackets.Transport(7);
        var onShip = Moved(player, 2000, 3000, 20);
        onShip.TransportGuid = ship;
        onShip.TransportPosition = SniffPackets.Place(1, 2, 3, 0.5f);
        var replay = new SniffPackets()
            .Add(0, p => p.ClientMove = Moved(player, 100, 100, 10))
            .Add(1000, p => p.ClientMove = onShip)
            .Build();

        var obj = replay.AllObjects[replay.PlayerGuid];
        Assert.That(obj.Transport.GetValueAt(1000).Type, Is.EqualTo(WowPacketParser.Proto.UniversalHighGuid.Transport));
        Assert.That(obj.Position.GetValueAt(1000), Is.EqualTo(new Vector3(1, 2, 3)));
        // on the ground until then, not on the way to a place which is told from the ship
        Assert.That(obj.Position.GetValueAt(900), Is.EqualTo(new Vector3(100, 100, 10)));
    }

    [Test]
    public void ThePlayerFliesAndSwimsWhenItsClientSaysSo()
    {
        var player = SniffPackets.Player(1);
        var flying = Moved(player, 100, 100, 50);
        flying.Flying = true;
        var swimming = Moved(player, 100, 100, 0);
        swimming.Flying = false;
        swimming.Swimming = true;
        // a client whose flags are not read says nothing of them: what was known stays
        var unknown = Moved(player, 100, 110, 0);
        var replay = new SniffPackets()
            .Add(0, p => p.ClientMove = Moved(player, 100, 100, 10))
            .Add(1000, p => p.ClientMove = flying)
            .Add(2000, p => p.ClientMove = swimming)
            .Add(3000, p => p.ClientMove = unknown)
            .Build();

        var obj = replay.AllObjects[replay.PlayerGuid];
        Assert.That(obj.IsFlying.GetValueAt(500), Is.False);
        Assert.That(obj.IsFlying.GetValueAt(1500), Is.True);
        Assert.That(obj.IsFlying.GetValueAt(2500), Is.False);
        Assert.That(obj.IsSwimming.GetValueAt(2500), Is.True);
        Assert.That(obj.IsSwimming.GetValueAt(3500), Is.True);
    }

    [Test]
    public void ACreatureWalksItsWayInTheTimeTheServerGaveIt()
    {
        var wolf = SniffPackets.Creature(299, 5);
        var move = new Written.PacketMonsterMove { Mover = wolf, Position = SniffPackets.Point(100, 100, 10), MoveTime = 2000 };
        move.Points.Add(SniffPackets.Point(110, 100, 10));
        move.Points.Add(SniffPackets.Point(110, 110, 10));
        var replay = new SniffPackets()
            .Create(0, wolf, 100, 100, 10)
            .Add(1000, p => p.MonsterMove = move)
            .Build();

        var obj = replay.AllObjects.Single().Value;
        Assert.That(obj.Position.GetValueAt(1500).X, Is.EqualTo(105).Within(0.01f));
        Assert.That(obj.Position.GetValueAt(2000), Is.EqualTo(new Vector3(110, 100, 10)));
        Assert.That(obj.Position.GetValueAt(2500).Y, Is.EqualTo(105).Within(0.01f));
        Assert.That(obj.Position.GetValueAt(9000), Is.EqualTo(new Vector3(110, 110, 10)));
        Assert.That(obj.MoveSpeed.GetValueAt(1500), Is.EqualTo(10).Within(0.01f));
        Assert.That(obj.MoveSpeed.GetValueAt(3500), Is.EqualTo(0));
    }

    [Test]
    public void WhoSteersSomethingIsStillThePlayer()
    {
        var player = SniffPackets.Player(1);
        var engine = SniffPackets.Creature(33060, 9);
        var replay = new SniffPackets()
            .Add(0, p => p.ClientMove = Moved(player, 100, 100, 10))
            .Create(100, engine, 105, 100, 10)
            .Add(1000, p => p.ClientMove = Moved(engine, 110, 100, 10))
            .Add(2000, p => p.ClientMove = Moved(engine, 130, 100, 10))
            .Build();

        Assert.That(replay.PlayerGuid.Type, Is.EqualTo(WowPacketParser.Proto.UniversalHighGuid.Player));
        // what it steers goes where its client says, the player itself was not told to be anywhere else
        var steered = replay.AllObjects.Single(o => o.Key != replay.PlayerGuid).Value;
        Assert.That(steered.Position.GetValueAt(1500).X, Is.EqualTo(120).Within(0.01f));
        Assert.That(replay.AllObjects[replay.PlayerGuid].Position.GetValueAt(2000).X, Is.EqualTo(100).Within(0.01f));
    }

    [Test]
    public void OnAnotherMapNothingOfTheOldOneIsLeft()
    {
        var player = SniffPackets.Player(1);
        var wolf = SniffPackets.Creature(299, 5);
        var replay = new SniffPackets()
            .Add(0, p => p.InitWorldStates = new Written.PacketInitWorldStates { MapId = 0 })
            .Create(0, player, 100, 100, 10)
            .Create(1000, wolf, 110, 100, 10)
            .Create(60000, player, 500, 500, 10)
            .Add(60500, p => p.InitWorldStates = new Written.PacketInitWorldStates { MapId = 1 })
            .Build();

        var obj = replay.AllObjects.Single(o => o.Key.Type == WowPacketParser.Proto.UniversalHighGuid.Creature).Value;
        Assert.That(obj.ExistsAt(30000), Is.True);
        Assert.That(obj.ExistsAt(61000), Is.False);
        Assert.That(replay.MapId.GetValueAt(30000), Is.EqualTo(0));
        Assert.That(replay.MapId.GetValueAt(61000), Is.EqualTo(1));
        var self = replay.AllObjects.Single(o => o.Key.Type == WowPacketParser.Proto.UniversalHighGuid.Player).Value;
        Assert.That(self.ExistsAt(61000), Is.True);
    }

    [Test]
    public void WhoIsDestroyedIsGoneAndWhoIsNotSeenYetIsNotThere()
    {
        var wolf = SniffPackets.Creature(299, 5);
        var gone = new Written.PacketUpdateObject();
        gone.Destroyed.Add(new Written.DestroyedObject { Guid = wolf });
        var replay = new SniffPackets()
            .Add(0, p => p.InitWorldStates = new Written.PacketInitWorldStates { MapId = 0 })
            .Create(1000, wolf, 110, 100, 10)
            .Add(5000, p => p.UpdateObject = gone)
            .Build();

        var obj = replay.AllObjects.Single().Value;
        Assert.That(obj.ExistsAt(500), Is.False);
        Assert.That(obj.ExistsAt(3000), Is.True);
        Assert.That(obj.ExistsAt(6000), Is.False);
    }

    [Test]
    public void WhoJumpsGoesInAnArc()
    {
        var wolf = SniffPackets.Creature(299, 5);
        var move = new Written.PacketMonsterMove
        {
            Mover = wolf, Position = SniffPackets.Point(100, 100, 10), MoveTime = 2000,
            Flags = Written.UniversalSplineFlag.Parabolic, Jump = new Written.SplineJump { Gravity = 20 }
        };
        move.Points.Add(SniffPackets.Point(120, 100, 10));
        var replay = new SniffPackets()
            .Create(0, wolf, 100, 100, 10)
            .Add(1000, p => p.MonsterMove = move)
            .Build();

        var obj = replay.AllObjects.Single().Value;
        // two seconds in the air: at the top after one, 0.5 * 20 * 1 * 1 above the straight line
        var top = obj.Position.GetValueAt(2000);
        Assert.That(top.X, Is.EqualTo(110).Within(0.01f));
        Assert.That(top.Z, Is.EqualTo(20).Within(0.01f));
        Assert.That(obj.Position.GetValueAt(3000), Is.EqualTo(new Vector3(120, 100, 10)));
        var jump = obj.Jumps.Single();
        Assert.That((jump.Start, jump.End, jump.Distance), Is.EqualTo((1000L, 3000L, 20f)));
        Assert.That(jump.Height, Is.EqualTo(10).Within(0.01f));
    }

    [Test]
    public void AJumpCanGoStraightAtFirst()
    {
        var jump = SniffJump.WithGravity(0, Vector3.Zero, new Vector3(30, 0, 0), 3000, 1000, -20);
        Assert.That(jump.PlaceAt(1 / 3f).Z, Is.EqualTo(0).Within(0.01f));
        Assert.That(jump.PlaceAt(2 / 3f).Z, Is.EqualTo(10).Within(0.01f));
        Assert.That(jump.PlaceAt(1), Is.EqualTo(jump.To));
    }

    [Test]
    public void WhoIsThrownOffAVehicleFliesFromItToWhereItLands()
    {
        var kodo = SniffPackets.Vehicle(41744, 9);
        var rider = SniffPackets.Creature(35334, 5);
        var off = new Written.PacketMonsterMove
        {
            Mover = rider, Position = SniffPackets.Point(105, 100, 12), Flags = Written.UniversalSplineFlag.TransportExit
        };
        off.Points.Add(SniffPackets.Point(145, 100, 12));
        var replay = new SniffPackets()
            .Create(0, kodo, 105, 100, 10)
            .Create(0, rider, 100, 100, 10)
            .Add(1000, p => p.MonsterMove = GetsOn(rider, kodo, 3))
            .Add(5000, p => p.MonsterMove = off)
            .Build();

        var jump = replay.AllObjects.Single(o => o.Key.Entry == 35334).Value.Jumps.Single();
        Assert.That((jump.Start, jump.Vehicle.Entry, jump.Seat), Is.EqualTo((5000L, 41744u, 3)));
        Assert.That((jump.From, jump.To), Is.EqualTo((new Vector3(105, 100, 12), new Vector3(145, 100, 12))));
    }

    [Test]
    public void ALineSentToSeveralChannelsIsSaidOnce()
    {
        var other = SniffPackets.Player(2);
        var replay = new SniffPackets()
            .Create(0, other, 100, 100, 10)
            .Add(1000, p => p.Chat = new Written.PacketChat { Sender = other, Text = "%s has earned the achievement $a!" })
            .Add(1050, p => p.Chat = new Written.PacketChat { Sender = other, Text = "%s has earned the achievement $a!" })
            .Add(1060, p => p.Chat = new Written.PacketChat { Sender = other, Text = "Hello" })
            .Add(3000, p => p.Chat = new Written.PacketChat { Sender = other, Text = "Hello" })
            .Build();

        var chats = replay.AllObjects.Single().Value.Chats;
        var said = Enumerable.Range(0, chats.Count).Select(i => chats.GetEntry(i).Value).Where(c => !c.IsEmpty).Select(c => c.Text);
        Assert.That(said, Is.EqualTo(new[] { "%s has earned an achievement!", "Hello", "Hello" }));
    }

    [Test]
    public void WhatIsSaidIsKeptWithTheNameOfWhoSaysIt()
    {
        var other = SniffPackets.Player(2);
        var replay = new SniffPackets()
            .Create(0, other, 100, 100, 10)
            .Add(1000, p => p.Chat = new Written.PacketChat { Sender = other, Text = "Hello", SenderName = "Aggara" })
            .Add(1200, p => p.Chat = new Written.PacketChat { Sender = other, Text = "V?17315", Language = 183 })
            .Add(1300, p => p.Chat = new Written.PacketChat { Sender = other, Text = "V?17315", Language = -1 })
            .Build();

        var obj = replay.AllObjects.Single().Value;
        Assert.That(obj.Chats.GetValueAt(1500).Text, Is.EqualTo("Hello"));
        Assert.That(replay.PlayerNames.Values, Does.Contain("Aggara"));
    }

    [Test]
    public void WhoGetsOnAVehicleSitsOnItsSeatUntilTheyGetOff()
    {
        var rider = SniffPackets.Player(2);
        var kodo = SniffPackets.Vehicle(41744, 9);
        var on = new Written.PacketMonsterMove
        {
            Mover = rider, Position = SniffPackets.Point(100, 100, 10), MoveTime = 500,
            Flags = Written.UniversalSplineFlag.TransportEnter, TransportGuid = kodo, VehicleSeat = 1
        };
        on.Points.Add(SniffPackets.Point(0, 1, 2));
        var off = new Written.PacketMonsterMove
        {
            Mover = rider, Position = SniffPackets.Point(150, 100, 10), MoveTime = 500,
            Flags = Written.UniversalSplineFlag.TransportExit
        };
        off.Points.Add(SniffPackets.Point(152, 100, 10));
        var replay = new SniffPackets()
            .Create(0, kodo, 105, 100, 10)
            .Create(0, rider, 100, 100, 10)
            .Add(1000, p => p.MonsterMove = on)
            .Add(9000, p => p.MonsterMove = off)
            .Build();

        var obj = replay.AllObjects.Single(o => o.Key.Type == WowPacketParser.Proto.UniversalHighGuid.Player).Value;
        Assert.That(obj.Vehicle.GetValueAt(500).Vehicle.IsEmpty(), Is.True);
        var ride = obj.Vehicle.GetValueAt(5000);
        Assert.That(ride.Vehicle.Type, Is.EqualTo(WowPacketParser.Proto.UniversalHighGuid.Vehicle));
        Assert.That(ride.Seat, Is.EqualTo(1));
        Assert.That(new Vector3(ride.offset.X, ride.offset.Y, ride.offset.Z), Is.EqualTo(new Vector3(0, 1, 2)));
        Assert.That(obj.Vehicle.GetValueAt(9500).Vehicle.IsEmpty(), Is.True);
        Assert.That(obj.Position.GetValueAt(9500), Is.EqualTo(new Vector3(152, 100, 10)));
    }

    private static Written.PacketMonsterMove GetsOn(Written.UniversalGuid rider, Written.UniversalGuid vehicle, int seat)
    {
        var move = new Written.PacketMonsterMove
        {
            Mover = rider, Position = SniffPackets.Point(0, 1, 2), MoveTime = 500,
            Flags = Written.UniversalSplineFlag.TransportEnter, TransportGuid = vehicle, VehicleSeat = seat
        };
        move.Points.Add(SniffPackets.Point(0, 1, 2));
        return move;
    }

    [Test]
    public void WhoWasNeverShownGetsOnTheVehicleToo()
    {
        var kodo = SniffPackets.Vehicle(41744, 9);
        var replay = new SniffPackets()
            .Create(0, kodo, 105, 100, 10)
            .Add(1000, p => p.MonsterMove = GetsOn(SniffPackets.Player(2), kodo, 1))
            .Build();

        var rider = replay.AllObjects.Single(o => o.Key.Type == WowPacketParser.Proto.UniversalHighGuid.Player).Value;
        Assert.That(rider.Vehicle.GetValueAt(2000).Seat, Is.EqualTo(1));
        // where it gets on is told from the vehicle: that is no place of the world
        Assert.That(rider.Position.GetValueAt(2000), Is.EqualTo(new Vector3(105, 100, 10)));
    }

    [Test]
    public void APartOfTheSniffKnowsWhatWasBeforeIt()
    {
        var rider = SniffPackets.Player(2);
        var bystander = SniffPackets.Creature(100, 5);
        var wagon = SniffPackets.Vehicle(41737, 9);
        var kodo = SniffPackets.Vehicle(41736, 9);
        var infantry = SniffPackets.Creature(41741, 7);
        Written.PacketChat Says(Written.UniversalGuid who, string text) => new() { Sender = who, Text = text };
        var replay = new SniffPackets()
            .Create(0, rider, 100, 100, 10) // 0
            .Create(0, bystander, 90, 100, 10)
            .Create(0, kodo, 105, 100, 10)
            .Create(0, wagon, 105, 100, 10)
            .Create(0, infantry, 105, 100, 10)
            .Add(100, p => p.UpdateObject = Told(rider, new() { Legacy = new() { Ints = { ["UNIT_FIELD_DISPLAYID"] = 1234 } } })) // 5
            .Add(200, p => p.MonsterMove = GetsOn(wagon, kodo, 1))
            .Add(300, p => p.MonsterMove = GetsOn(infantry, wagon, 2))
            .Add(400, p => p.Chat = Says(rider, "before"))
            .Add(5000, p => p.MonsterMove = GetsOn(rider, wagon, 1)) // 9
            .Add(6000, p => p.Chat = Says(bystander, "not in the part"))
            .Add(7000, p => p.Chat = Says(rider, "in the part")) // 11
            .Build(number => number is 9 or 11);

        Assert.That((replay.BeginMilliseconds, replay.MaxMilliseconds), Is.EqualTo((5000L, 12000L))); // until the line at 7000 is read
        // the bystander has nothing to do with it; what the player rides has, with all who are on it
        Assert.That(replay.AllObjects.Keys.Select(guid => guid.Entry), Is.EquivalentTo(new uint[] { 0, 41736, 41737, 41741 }));
        var obj = replay.AllObjects.Single(o => o.Key.Entry == 0).Value;
        Assert.That(obj.Model.GetValueAt(5000), Is.EqualTo(1234));
        Assert.That(obj.Vehicle.GetValueAt(5500).Seat, Is.EqualTo(1));
        Assert.That(obj.Chats.GetValueAt(1000).IsEmpty, Is.True);
        Assert.That(obj.Chats.GetValueAt(7000).Text, Is.EqualTo("in the part"));
    }

    [Test]
    public void WhoIsFilteredOutStaysOutWhenAnotherDealsWithThem()
    {
        var caster = SniffPackets.Creature(100, 5);
        var hidden = SniffPackets.Creature(200, 6);
        var cast = new Written.PacketSpellGo { Data = new Written.PacketSpellData { Caster = caster, Spell = 133, TargetUnit = hidden } };
        SniffPackets Sniff() => new SniffPackets().Create(0, caster, 1, 1, 1).Create(0, hidden, 2, 2, 2).Add(1000, p => p.SpellGo = cast);

        Assert.That(Sniff().Build(number => number == 2).AllObjects, Has.Count.EqualTo(2));
        Assert.That(Sniff().Build(number => number == 2, guid => guid.Entry == 200).AllObjects.Keys.Single().Entry, Is.EqualTo(100));
    }

    [Test]
    public void WhoFeignsDeathLooksDeadUntilTheFlagIsGone()
    {
        var unit = SniffPackets.Creature(34843, 5);
        Written.PacketUpdateObject Flags(int flags) => Told(unit, new() { Legacy = new() { Ints = { ["UNIT_FIELD_FLAGS_2"] = flags } } });
        var replay = new SniffPackets()
            .Create(0, unit, 100, 100, 10)
            .Add(1000, p => p.UpdateObject = Flags(2049))
            .Add(2000, p => p.UpdateObject = Flags(2050)) // and only what it holds is seen
            .Build();

        var obj = replay.AllObjects.Single().Value;
        Assert.That((obj.LooksDeadAt(500), obj.LooksDeadAt(1500), obj.LooksDeadAt(2500)), Is.EqualTo((false, true, false)));
        Assert.That(obj.IsDead.GetValueAt(1500), Is.False);
        Assert.That((obj.HidesBody.GetValueAt(1500), obj.HidesBody.GetValueAt(2500)), Is.EqualTo((false, true)));
    }

    [Test]
    public void AMirrorImageLooksLikeThePlayerWhoCreatedIt()
    {
        var (mage, image, pet) = (SniffPackets.Player(7), SniffPackets.Creature(31216, 5), SniffPackets.Creature(510, 6));
        Written.PacketUpdateObject OfMage(Written.UniversalGuid who, int flags) =>
            Told(who, new() { Legacy = new() { Ints = { ["UNIT_FIELD_FLAGS_2"] = flags }, Guids = { ["UNIT_FIELD_CREATEDBY"] = mage } } });
        var replay = new SniffPackets()
            .Create(0, mage, 100, 100, 10)
            .Add(100, p => p.UpdateObject = Told(mage, new() { Legacy = new() { Ints = { ["UNIT_FIELD_BYTES_0"] = 7 | 8 << 8 } } }))
            .Create(1000, image, 101, 100, 10)
            .Create(1000, pet, 102, 100, 10)
            .Add(1000, p => p.UpdateObject = OfMage(image, 0x810))
            .Add(1000, p => p.UpdateObject = OfMage(pet, 0x800))
            .Add(2000, p => p.UpdateObject = OfMage(image, 0x800))
            .Build();

        var ofImage = replay.AllObjects.Single(o => o.Key.Entry == 31216).Value.Appearance;
        Assert.That(ofImage.GetValueAt(1500)?.Race, Is.EqualTo(7));
        Assert.That(ofImage.GetValueAt(2500), Is.Null, "not any more");
        Assert.That(replay.AllObjects.Single(o => o.Key.Entry == 510).Value.Appearance.GetValueAt(1500), Is.Null);
    }

    private static Written.PacketUpdateObject CreatedOn(Written.UniversalGuid who, Written.UniversalGuid ship, float x, float y, float z)
    {
        var update = new Written.PacketUpdateObject();
        update.Created.Add(new Written.CreateObject
        {
            Guid = who,
            Values = new Written.UpdateValues { Legacy = new Written.UpdateValuesLegacy() },
            Movement = new Written.MovementUpdate
            {
                Mover = who, Position = SniffPackets.Point(2000 + x, 3000 + y, 20 + z),
                Transport = new Written.MovementUpdateTransport { TransportGuid = ship, Position = SniffPackets.Place(x, y, z, 1) }
            }
        });
        return update;
    }

    [Test]
    public void TheCrewOfAShipStaysOnItWhileItWalksAndLeavesItWhenItGoesFar()
    {
        var ship = SniffPackets.Transport(7);
        var sailor = SniffPackets.Creature(25075, 5);
        // told with the ship: a walk on the deck
        var onDeck = new Written.PacketMonsterMove { Mover = sailor, Position = SniffPackets.Point(1, 2, 3), MoveTime = 1000, TransportGuid = ship };
        onDeck.Points.Add(SniffPackets.Point(5, 2, 3));
        // told without it (some clients are read so), but from where it stands on the deck: still on it
        var stillOnDeck = new Written.PacketMonsterMove { Mover = sailor, Position = SniffPackets.Point(5, 2, 3), MoveTime = 1000 };
        stillOnDeck.Points.Add(SniffPackets.Point(5, 6, 3));
        // from a place which is nowhere near the deck: a place of the world
        var ashore = new Written.PacketMonsterMove { Mover = sailor, Position = SniffPackets.Point(2100, 3100, 20), MoveTime = 1000 };
        ashore.Points.Add(SniffPackets.Point(2110, 3100, 20));
        var replay = new SniffPackets()
            .Add(0, p => p.UpdateObject = CreatedOn(sailor, ship, 1, 2, 3))
            .Add(1000, p => p.MonsterMove = onDeck)
            .Add(5000, p => p.MonsterMove = stillOnDeck)
            .Add(9000, p => p.MonsterMove = ashore)
            .Build();

        var obj = replay.AllObjects.Single(o => o.Key.Type == WowPacketParser.Proto.UniversalHighGuid.Creature).Value;
        Assert.That(obj.Transport.GetValueAt(500).Type, Is.EqualTo(WowPacketParser.Proto.UniversalHighGuid.Transport));
        Assert.That(obj.Position.GetValueAt(500), Is.EqualTo(new Vector3(1, 2, 3)));
        Assert.That(obj.Position.GetValueAt(1500).X, Is.EqualTo(3).Within(0.01f));
        Assert.That(obj.Transport.GetValueAt(5500).Type, Is.EqualTo(WowPacketParser.Proto.UniversalHighGuid.Transport));
        Assert.That(obj.Position.GetValueAt(5500).Y, Is.EqualTo(4).Within(0.01f));
        Assert.That(obj.Transport.GetValueAt(9500).IsEmpty(), Is.True);
        Assert.That(obj.Position.GetValueAt(9500).X, Is.EqualTo(2105).Within(0.01f));
        // not on the way from the deck to the shore in between: the two places are told from different things
        Assert.That(obj.Position.GetValueAt(8000), Is.EqualTo(new Vector3(5, 6, 3)));
    }

    [Test]
    public void ALiftGoesUpWithWhoRidesIt()
    {
        var player = SniffPackets.Player(1);
        var lift = SniffPackets.Transport(9);
        var made = new Written.PacketUpdateObject();
        made.Created.Add(new Written.CreateObject
        {
            Guid = lift, Values = new Written.UpdateValues { Legacy = new Written.UpdateValuesLegacy() },
            // turned a quarter: what is one yard ahead on it is one yard to the left in the world
            Stationary = new Written.StationaryPositionData { Position = SniffPackets.Point(1757, -4397, 60), Orientation = MathF.PI / 2 }
        });
        // (the rider looks another way than the lift is turned, and says so: that is not how the lift is turned)
        Written.PacketClientMove Riding(float height) => new()
        {
            Mover = player, Position = SniffPackets.Place(1756, -4396, height + 0.4f, 2.5f),
            TransportGuid = lift, TransportPosition = SniffPackets.Place(1, 1, 0.4f, 0.3f)
        };
        var replay = new SniffPackets()
            .Add(0, p => p.UpdateObject = made)
            .Add(100000, p => p.ClientMove = Riding(79))
            .Add(101000, p => p.ClientMove = Riding(85))
            .Build();

        var obj = replay.AllObjects.Single(o => o.Key.Type == WowPacketParser.Proto.UniversalHighGuid.Transport).Value;
        Assert.That(obj.FollowsPath, Is.False);
        // where it was made until somebody tells where it is, then where they tell
        Assert.That(obj.Position.GetValueAt(50000).Z, Is.EqualTo(60).Within(0.01f));
        var at = obj.Position.GetValueAt(100000);
        Assert.That(Vector3.Distance(at, new Vector3(1757, -4397, 79)), Is.LessThan(0.001f));
        // not on its way up from where it was made all the time before somebody got on
        Assert.That(obj.Position.GetValueAt(99000).Z, Is.EqualTo(60).Within(0.01f));
        Assert.That(obj.Position.GetValueAt(100500).Z, Is.EqualTo(82).Within(0.01f));
        var rider = replay.AllObjects[replay.PlayerGuid];
        Assert.That(rider.Position.GetValueAt(100500), Is.EqualTo(new Vector3(1, 1, 0.4f)));
    }

    private static Written.PacketUpdateObject Told(Written.UniversalGuid who, Written.UpdateValues values) =>
        new() { Updated = { new Written.UpdateObject { Guid = who, Values = values } } };

    [Test]
    public void AnUpdateOfAUnitLeavesInItsHandsWhatItDoesNotTell()
    {
        var unit = SniffPackets.Creature(448, 2);
        Written.UpdateValues Holds(params int?[] items) => new() { Fields = new() { Unit = new() { VirtualItems = { items.Select(i => new Written.VisibleItemFields { ItemID = i }) } } } };
        var replay = new SniffPackets()
            .Create(0, unit, 100, 100, 10)
            .Add(1000, p => p.UpdateObject = Told(unit, Holds(1903, 2081, 0)))
            .Add(2000, p => p.UpdateObject = Told(unit, Holds(null, null, null)))
            .Add(3000, p => p.UpdateObject = Told(unit, Holds(0, null, null)))
            .Build();

        var held = replay.AllObjects.Single().Value.VirtualItems;
        Assert.That(held.GetValueAt(2500), Is.EqualTo((1903u, 2081u, 0u)));
        Assert.That(held.GetValueAt(3500), Is.EqualTo((0u, 2081u, 0u)));
    }

    [Test]
    public void ChannelIsAtTheTargetsWhichTheFieldsTell()
    {
        var caster = SniffPackets.Player(2);
        var first = SniffPackets.Player(3);
        var second = SniffPackets.Player(4);
        const string objects = "UNIT_DYNAMIC_FIELD_CHANNEL_OBJECTS";
        var replay = new SniffPackets()
            .Create(0, caster, 100, 100, 10)
            .Add(1000, p => p.UpdateObject = Told(caster, new() { Legacy = new() { Ints = { ["UNIT_FIELD_CHANNEL_DATA"] = 234153 }, Guids = { [objects] = first } } }))
            .Add(2000, p => p.UpdateObject = Told(caster, new() { Legacy = new() { Guids = { [objects + " + 1"] = second } } }))
            .Add(3000, p => p.UpdateObject = Told(caster, new() { Legacy = new() { Ints = { ["UNIT_FIELD_CHANNEL_DATA"] = 0 } } }))
            .Build();

        Assert.That(replay.Channels.Select(c => (c.Spell, c.From, c.To, c.Targets.Length)),
            Is.EqualTo(new[] { (234153u, 1000L, 2000L, 1), (234153u, 2000L, 3000L, 2) }));
        Assert.That(replay.Channels[0].Targets[0] == replay.Channels[1].Targets[0]);
        Assert.That(replay.AllObjects.Single().Value.ChannelSpell.GetValueAt(2500), Is.EqualTo(234153u));
    }

    [Test]
    public void SizeIsTheOneOfTheObjectTimesTheOneOfItsModel()
    {
        var unit = SniffPackets.Creature(1, 2);
        var replay = new SniffPackets()
            .Create(0, unit, 100, 100, 10)
            .Add(1000, p => p.UpdateObject = Told(unit, new() { Fields = new() { Scale = 2, Unit = new() { DisplayScale = 1.5f } } }))
            .Add(2000, p => p.UpdateObject = Told(unit, new() { Fields = new() { Scale = 4 } }))
            .Add(3000, p => p.UpdateObject = Told(unit, new() { Fields = new() { Unit = new() { DisplayScale = 1 } } }))
            .Build();

        var scale = replay.AllObjects.Single().Value.Scale;
        Assert.That(new[] { 500, 1500, 2500, 3500 }.Select(t => scale.GetValueAt(t)), Is.EqualTo(new[] { 0f, 3f, 6f, 4f }));
    }

    [Test]
    public void ChannelOfNewerClientsIsKnownToo()
    {
        var caster = SniffPackets.Player(2);
        var replay = new SniffPackets()
            .Create(0, caster, 100, 100, 10)
            .Add(1000, p => p.UpdateObject = Told(caster, new() { Fields = new() { Unit = new() { ChannelSpell = 19231, ChannelObjects = { SniffPackets.Player(3) } } } }))
            .Add(2000, p => p.UpdateObject = Told(caster, new() { Fields = new() { Unit = new() { ChannelSpell = 0 } } }))
            .Build();

        var channel = replay.Channels.Single();
        Assert.That((channel.Spell, channel.From, channel.To, channel.Targets.Length), Is.EqualTo((19231u, 1000L, 2000L, 1)));
    }

    [Test]
    public void StandingAnimationsOfAUnitAreTakenFromItsFields()
    {
        var unit = SniffPackets.Player(2);
        var replay = new SniffPackets()
            .Create(0, unit, 100, 100, 10)
            .Add(1000, p => p.UpdateObject = Told(unit, new() { Legacy = new() { Ints = { ["UNIT_FIELD_STATE_ANIM_ID"] = 153, ["UNIT_FIELD_STATE_ANIM_KIT_ID"] = 3503, ["UNIT_FIELD_STATE_SPELL_VISUAL_ID"] = 8743 } } }))
            .Add(2000, p => p.UpdateObject = Told(unit, new() { Fields = new() { Unit = new() { StateAnimID = 1498 } } })) // none in the newer clients
            .Build();

        var obj = replay.AllObjects.Single().Value;
        Assert.That((obj.StateAnimation.GetValueAt(1500), obj.StateAnimKit.GetValueAt(1500), obj.StateVisual.GetValueAt(1500)), Is.EqualTo((153u, 3503u, 8743u)));
        Assert.That(obj.StateAnimation.GetValueAt(2500), Is.Zero);
    }

    [Test]
    public void CreatedUnitPlaysTheAnimKitItIsToldWith()
    {
        var unit = SniffPackets.Player(2);
        var created = new Written.PacketUpdateObject { Created = { new Written.CreateObject { Guid = unit, AnimKit = 1320, Values = new() { Legacy = new() }, Movement = new() { Position = new() { X = 1, Y = 2, Z = 3 } } } } };
        var replay = new SniffPackets()
            .Add(0, p => p.UpdateObject = created)
            .Create(5000, unit, 1, 2, 3)
            .Build();

        var obj = replay.AllObjects.Single().Value;
        Assert.That((obj.AiAnimKit.GetValueAt(100), obj.AiAnimKit.GetValueAt(5000)), Is.EqualTo((1320u, 0u)));
    }

    [Test]
    public void HitsOfTheSameMomentAreAllKept()
    {
        var unit = SniffPackets.Player(2);
        Written.PacketSpellCombatLog Log(int amount, bool heal) => new() { Target = unit, Caster = SniffPackets.Player(3), Spell = 133, Entries = { new Written.SpellCombatLogEntry { Amount = amount, Heal = heal } } };
        var replay = new SniffPackets()
            .Create(0, unit, 100, 100, 10)
            .Add(1000, p => p.SpellCombatLog = Log(50, false))
            .Add(1000, p => p.SpellCombatLog = Log(70, true))
            .Add(1000, p => p.SpellCombatLog = Log(0, false)) // nothing taken and nothing absorbed: nothing to show
            .Add(1000, p => p.AttackerStateUpdate = new() { Attacker = SniffPackets.Player(3), Victim = unit, Damage = 5 })
            .Add(1000, p => p.AttackerStateUpdate = new() { Attacker = SniffPackets.Player(4), Victim = unit, Damage = 6 })
            .Build();

        var obj = replay.AllObjects.Single().Value;
        int spells = obj.SpellHitsTaken.GetIndexAt(1500), swings = obj.HitsTaken.GetIndexAt(1500);
        Assert.That((obj.SpellHitsTaken.GetEntry(spells - 1).Item2.Amount, obj.SpellHitsTaken.GetEntry(spells).Item2.Amount, obj.SpellHitsTaken.GetEntry(spells).Item2.Heal), Is.EqualTo((50, 70, true)));
        Assert.That((obj.HitsTaken.GetEntry(swings - 1).Item2.Damage, obj.HitsTaken.GetEntry(swings).Item2.Damage), Is.EqualTo((5, 6)));
    }

    [Test]
    public void VisualsWithoutACastAreKeptInTheOrderOfTheirStart()
    {
        var caster = SniffPackets.Creature(448, 1);
        var visuals = new SniffPackets()
            .Create(0, caster, 100, 100, 10)
            .Add(1000, p => p.PlaySpellVisual = new Written.PacketPlaySpellVisual
            {
                SpellVisual = 5, SourcePosition = SniffPackets.Point(1, 2, 3), TargetPosition = SniffPackets.Point(1, 2, 4), TravelSpeed = 1.5f, SpeedAsTime = true, LaunchDelay = 2
            })
            .Add(2000, p => p.PlaySpellVisual = new Written.PacketPlaySpellVisual { SpellVisual = 6, Source = caster, TravelSpeed = 20 })
            .Build().SpellVisuals;

        Assert.That(visuals.Select(v => (v.Visual, v.Time)), Is.EqualTo(new[] { (6u, 2000L), (5u, 3000L) }));
        Assert.That((visuals[0].Speed, visuals[0].TravelMs, visuals[0].Source.Entry), Is.EqualTo((20f, 0u, 448u)));
        Assert.That((visuals[1].Speed, visuals[1].TravelMs, visuals[1].From), Is.EqualTo((0f, 1500u, new Vector3(1, 2, 3))));
        Assert.That(visuals[1].Source.IsEmpty());
    }

    [Test]
    public void AGameObjectIsToldToGoAndToPlayAnAnimKit()
    {
        var plant = SniffPackets.Creature(171938, 1);
        var replay = new SniffPackets()
            .Create(0, plant, 100, 100, 10)
            .Add(1000, p => p.GameObjectAnimKit = new Written.PacketGameObjectAnimKit { GameObject = plant, AnimKit = 77, Maintain = true })
            .Add(5000, p => p.GameObjectDespawn = new Written.PacketGameObjectDespawn { GameObject = plant })
            .Build();

        var played = replay.AllObjects.Values.Single().GameObjectAnimations;
        Assert.That(played.GetValueAt(500).IsEmpty);
        Assert.That(played.GetValueAt(2000), Is.EqualTo(new GameObjectAnimation(played.GetValueAt(2000).PacketId, 0, 77, true)));
        Assert.That(played.GetValueAt(2000).IsDespawn, Is.False);
        Assert.That(played.GetValueAt(5000).IsDespawn);
    }

    [TestCase(15595, "GAMEOBJECT_DYNAMIC", 0x9, true)]
    [TestCase(15595, "GAMEOBJECT_DYNAMIC", 0x1, false, Description = "it can be used without a quest")]
    [TestCase(20574, "OBJECT_DYNAMIC_FLAGS", 0xFFFF0012, true)]
    [TestCase(20574, "OBJECT_DYNAMIC_FLAGS", 0xFFFF0000, false)]
    [TestCase(24742, "OBJECT_DYNAMIC_FLAGS", 0xFFFF0024, true)]
    [TestCase(24742, "OBJECT_DYNAMIC_FLAGS", 0xFFFF0012, false)]
    public void AnObjectForAQuestSparkles(int build, string field, long flags, bool sparkles) =>
        AssertSparkles(build, Written.UniversalHighGuid.GameObject, field, flags, sparkles);

    [TestCase(15595, "UNIT_DYNAMIC_FLAGS", 0xD, true)]
    [TestCase(15595, "UNIT_DYNAMIC_FLAGS", 0xC, false, Description = "somebody else killed it")]
    [TestCase(20574, "OBJECT_DYNAMIC_FLAGS", 0x1A, true)]
    [TestCase(24742, "OBJECT_DYNAMIC_FLAGS", 0x4, true)]
    [TestCase(24742, "OBJECT_DYNAMIC_FLAGS", 0x40, false)]
    public void ACorpseWithLootSparkles(int build, string field, long flags, bool sparkles) =>
        AssertSparkles(build, Written.UniversalHighGuid.Creature, field, flags, sparkles);

    private static void AssertSparkles(int build, Written.UniversalHighGuid type, string field, long flags, bool sparkles)
    {
        var guid = SniffPackets.Creature(448, 1);
        guid.Type = type;
        var replay = new SniffPackets { GameBuild = (ulong)build }
            .Create(0, guid, 100, 100, 10)
            .Add(1000, p => p.UpdateObject = Told(guid, new() { Legacy = new() { Ints = { [field] = flags } } }))
            .Build();

        var seen = replay.AllObjects.Values.Single().Sparkles;
        Assert.That((seen.GetValueAt(500), seen.GetValueAt(2000)), Is.EqualTo((false, sparkles)));
    }

    [Test]
    public void QuestMarksAreKeptWhenTheyChange()
    {
        var giver = SniffPackets.Creature(448, 1);
        var replay = new SniffPackets()
            .Create(0, giver, 100, 100, 10)
            .Add(1000, p => p.QuestGiverStatus = Told(giver, Written.QuestGiverMark.QuestMarkAvailable))
            .Add(2000, p => p.QuestGiverStatus = Told(giver, Written.QuestGiverMark.QuestMarkAvailable))
            .Add(5000, p => p.QuestGiverStatus = Told(giver, Written.QuestGiverMark.QuestMarkUnfinished))
            .Build();

        var marks = replay.AllObjects.Values.Single().QuestMark;
        Assert.That(marks.Count, Is.EqualTo(2));
        Assert.That(marks.GetIndexAt(500), Is.EqualTo(-1));
        Assert.That(marks.GetValueAt(4000), Is.EqualTo(WowPacketParser.Proto.QuestGiverMark.QuestMarkAvailable));
        Assert.That(marks.GetValueAt(6000), Is.EqualTo(WowPacketParser.Proto.QuestGiverMark.QuestMarkUnfinished));

        static Written.PacketQuestGiverStatus Told(Written.UniversalGuid guid, Written.QuestGiverMark mark)
        {
            var status = new Written.PacketQuestGiverStatus();
            status.Statuses.Add(new Written.QuestGiverStatusEntry { Guid = guid, Mark = mark });
            return status;
        }
    }

    [Test]
    public void WeatherStaysOnTheMapItWasToldOn()
    {
        var player = SniffPackets.Player(2);
        var replay = new SniffPackets()
            .Create(0, player, 100, 100, 10)
            .Add(1000, p => p.InitWorldStates = new() { MapId = 1 })
            .Add(1500, p => p.Weather = new() { State = 5, Intensity = 1 })
            .Add(60_000, p => p.InitWorldStates = new() { MapId = 2 })
            .Add(120_000, p => p.Weather = new() { State = 8, Intensity = 0.5f, Abrupt = true })
            .Add(121_000, p => p.InitWorldStates = new() { MapId = 3 }) // told just before the client got there
            .Build();

        Assert.That(replay.Weather.GetValueAt(30_000), Is.EqualTo((5u, 1f, false)));
        Assert.That(replay.Weather.GetValueAt(70_000), Is.EqualTo((0u, 0f, false)));
        Assert.That(replay.Weather.GetValueAt(130_000), Is.EqualTo((8u, 0.5f, true)));
    }

    private static Written.PacketMonsterMove Walks(Written.UniversalGuid who, float fromX, float toX)
    {
        var move = new Written.PacketMonsterMove { Mover = who, Position = SniffPackets.Point(fromX, 100, 10), MoveTime = 1000 };
        move.Points.Add(SniffPackets.Point(toX, 100, 10));
        return move;
    }

    private static Written.PacketUpdateObject Shown(Written.UniversalGuid who, long displayId, float x)
    {
        var values = new Written.UpdateValuesLegacy();
        values.Ints["UNIT_FIELD_DISPLAYID"] = displayId;
        var update = new Written.PacketUpdateObject();
        update.Created.Add(new Written.CreateObject
        {
            Guid = who, CreateType = Written.CreateObjectType.Spawn, Values = new Written.UpdateValues { Legacy = values },
            Movement = new Written.MovementUpdate { Mover = who, Position = SniffPackets.Point(x, 100, 10) }
        });
        return update;
    }

    [Test]
    public void WhoWasInSightBeforeTheSniffBeganIsThereFromItsStart()
    {
        var wolf = SniffPackets.Creature(299, 5);
        var anotherWolf = SniffPackets.Creature(299, 6);
        var replay = new SniffPackets()
            .Add(0, p => p.ClientMove = Moved(SniffPackets.Player(1), 0, 50, 10))
            .Add(5000, p => p.MonsterMove = Walks(wolf, 100, 110))
            .Add(9000, p => p.UpdateObject = Shown(anotherWolf, 903, 200))
            .Build();

        var obj = replay.AllObjects.Single(o => o.Key.Entry == 299 && o.Value.Position.GetValueAt(0).X < 150).Value;
        Assert.That(obj.ExistsAt(0));
        Assert.That(obj.Position.GetValueAt(4000).X, Is.EqualTo(100).Within(0.01f));
        Assert.That(obj.Position.GetValueAt(5500).X, Is.EqualTo(105).Within(0.01f));
        // like the other one of the same kind, which the server did show
        Assert.That(obj.Model.GetValueAt(0), Is.EqualTo(903));
    }

    [Test]
    public void ThePlayerIsThereFromTheStartAndLooksAsTheServerShowsThemLater()
    {
        var player = SniffPackets.Player(1);
        var replay = new SniffPackets()
            .Add(0, p => p.UnitMove = Seen(SniffPackets.Player(2), 100, 100, 10))
            .Add(3000, p => p.ClientMove = Moved(player, 100, 100, 10))
            .Add(20000, p => p.UpdateObject = Shown(player, 20578, 500))
            .Build();

        var obj = replay.AllObjects[replay.PlayerGuid];
        Assert.That(obj.ExistsAt(0));
        Assert.That(obj.Model.GetValueAt(0), Is.EqualTo(20578));
        Assert.That(obj.Position.GetValueAt(0).X, Is.EqualTo(100));
    }

    [Test]
    public void ThePetOfThePlayerIsShownAndGoesItsOwnWay()
    {
        var player = SniffPackets.Player(1);
        var pet = SniffPackets.Creature(416, 5);
        pet.Type = Written.UniversalHighGuid.Pet;
        var values = new Written.UpdateValuesLegacy();
        values.Guids["UNIT_FIELD_CREATEDBY"] = player;
        var owned = new Written.PacketUpdateObject();
        owned.Updated.Add(new Written.UpdateObject { Guid = pet, Values = new Written.UpdateValues { Legacy = values } });
        var replay = new SniffPackets()
            .Add(0, p => p.ClientMove = Moved(player, 100, 100, 10))
            .Create(0, pet, 105, 100, 10)
            .Add(100, p => p.UpdateObject = owned)
            .Add(1000, p => p.ClientMove = Moved(player, 150, 100, 10))
            .Build();

        var obj = replay.AllObjects.Single(o => o.Key.Entry == 416).Value;
        Assert.That(obj.Position.GetValueAt(1000).X, Is.EqualTo(105));
    }

    [Test]
    public void OnlyWhoIsWantedStaysOfAPacketWithMany()
    {
        SniffPackets Sniff() => new SniffPackets()
            .CreateTogether(0, SniffPackets.Creature(100, 1), SniffPackets.Creature(200, 2))
            .Create(100, SniffPackets.Creature(300, 3), 0, 0, 0)
            .Create(200, SniffPackets.Creature(400, 4), 0, 0, 0);

        // the third one isn't named, but its packet is there because of it alone
        Assert.That(Sniff().Build(number => number < 2, isNamed: guid => guid.Entry == 100).AllObjects.Keys.Select(guid => guid.Entry), Is.EquivalentTo(new[] { 100u, 300u }));
        Assert.That(Sniff().Build(number => number == 0).AllObjects.Keys.Select(guid => guid.Entry), Is.SupersetOf(new[] { 100u, 200u }));
    }

    [Test]
    public void APartGoesOnUntilItsLastWayIsWalked()
    {
        var player = SniffPackets.Player(7);
        var wolf = SniffPackets.Creature(299, 1);
        var replay = new SniffPackets()
            .Create(0, wolf, 100, 100, 10)
            .Add(1000, p => p.MonsterMove = new() { Mover = wolf, Position = SniffPackets.Point(100, 100, 10), MoveTime = 8000, Points = { SniffPackets.Point(140, 100, 10) } })
            // after the only packet of the part: where the player was all the time
            .Add(5000, p => p.ClientMove = new() { Mover = player, Position = SniffPackets.Place(105, 100, 10) })
            .Add(30_000, p => p.ClientMove = new() { Mover = player, Position = SniffPackets.Place(900, 100, 10) })
            .Build(number => number == 1);
        Assert.That(replay.MaxMilliseconds, Is.EqualTo(9000));
        Assert.That(replay.AllObjects[replay.PlayerGuid].Position.LastValue.X, Is.EqualTo(105), "what comes later is not read");
    }

    [TestCase(12340u, false)]
    [TestCase(15595u, true)]
    public void MapZeroIsAMapOnceTheClientTellsIt(uint build, bool isKnown)
    {
        var replay = new SniffPackets { GameBuild = build }.Create(0, SniffPackets.Creature(299, 1), 100, 100, 10).Build();
        Assert.That(replay.HasMapInfo, Is.EqualTo(isKnown));
    }

    private static Written.PacketUpdateObject UnitUpdate(Written.UniversalGuid guid, params (string Field, long Value)[] values)
    {
        var legacy = new Written.UpdateValuesLegacy();
        foreach (var (field, value) in values)
            legacy.Ints[field] = value;
        return Told(guid, new() { Legacy = legacy });
    }

    private static long UnitBytes(int unitClass, int power) => (long)unitClass << 8 | (long)power << 24;

    [Test]
    public void OldClientsHaveAFieldForEachKindOfPower()
    {
        var druid = SniffPackets.Player(7);
        var unit = new SniffPackets { GameBuild = 12340 }
            .Create(0, druid, 100, 100, 10)
            .Add(100, p => p.UpdateObject = UnitUpdate(druid, ("UNIT_FIELD_BYTES_0", UnitBytes(11, 0)), ("UNIT_FIELD_POWER1", 3000), ("UNIT_FIELD_MAXPOWER1", 4000), ("UNIT_FIELD_MAXPOWER4", 100)))
            .Add(200, p => p.UpdateObject = UnitUpdate(druid, ("UNIT_FIELD_BYTES_0", UnitBytes(11, 3))))
            .Add(300, p => p.PowerUpdate = new() { Unit = druid, Powers = { new Written.PowerAmount { Type = 3, Amount = 60 } } })
            .Add(400, p => p.PowerUpdate = new() { Unit = druid, Powers = { new Written.PowerAmount { Type = 0, Amount = 3500 } } })
            .Build().AllObjects.Values.Single(o => o.MaxPower.GetValueAt(150) > 0);
        Assert.That((unit.PowerKind.GetValueAt(150), unit.Power.GetValueAt(150), unit.MaxPower.GetValueAt(150)), Is.EqualTo((UnitPowerKind.Mana, 3000, 4000)));
        Assert.That((unit.PowerKind.GetValueAt(450), unit.Power.GetValueAt(450), unit.MaxPower.GetValueAt(450)), Is.EqualTo((UnitPowerKind.Energy, 60, 100)));
    }

    [Test]
    public void NewClientsHaveThePowerOfTheClassFirst()
    {
        var warrior = SniffPackets.Creature(299, 1);
        var unit = new SniffPackets { GameBuild = 26972 }
            .Create(0, warrior, 100, 100, 10)
            .Add(100, p => p.UpdateObject = UnitUpdate(warrior, ("UNIT_FIELD_BYTES_0", UnitBytes(1, 0)), ("UNIT_FIELD_DISPLAY_POWER", 1), ("UNIT_FIELD_POWER", 200), ("UNIT_FIELD_MAXPOWER", 1000)))
            .Add(200, p => p.PowerUpdate = new() { Unit = warrior, Powers = { new Written.PowerAmount { Type = 1, Amount = 350 }, new Written.PowerAmount { Type = 4, Amount = 2 } } })
            .Build().AllObjects.Values.Single(o => o.MaxPower.GetValueAt(150) > 0);
        Assert.That((unit.PowerKind.GetValueAt(150), unit.Power.GetValueAt(150)), Is.EqualTo((UnitPowerKind.Rage, 200)));
        Assert.That(unit.Power.GetValueAt(250), Is.EqualTo(350));
    }

    [Test]
    public void HealthWhichIsToldAloneCounts()
    {
        var wolf = SniffPackets.Creature(299, 1);
        var unit = new SniffPackets()
            .Create(0, wolf, 100, 100, 10)
            .Add(100, p => p.HealthUpdate = new() { Unit = wolf, Health = 40 })
            .Add(200, p => p.HealthUpdate = new() { Unit = wolf, Health = 0 })
            .Build().AllObjects.Values.First(o => o.Health.GetValueAt(150) > 0);
        Assert.That((unit.Health.GetValueAt(150), unit.IsDead.GetValueAt(150), unit.IsDead.GetValueAt(250)), Is.EqualTo((40, false, true)));
    }
}
