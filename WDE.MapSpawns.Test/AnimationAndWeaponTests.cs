using System;
using System.Numerics;
using NUnit.Framework;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Entities;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Utils;
using WDE.SniffRenderer.Rendering;
using WowPacketParser.Proto;

namespace WDE.MapSpawns.Test;

public class AnimationAndWeaponTests
{
    [Test]
    public void ArmsActAloneOnlyWhileTheLegsAreBusy()
    {
        Assert.IsTrue(AnimationSplit.IsSplit((int)M2AnimationType.Run, (int)M2AnimationType.ReadySpellOmni));
        Assert.IsTrue(AnimationSplit.IsSplit((int)M2AnimationType.Mount, (int)M2AnimationType.Sheath));
        Assert.IsFalse(AnimationSplit.IsSplit((int)M2AnimationType.Stand, (int)M2AnimationType.ReadySpellOmni));
        Assert.IsFalse(AnimationSplit.IsSplit((int)M2AnimationType.Run, (int)M2AnimationType.Death));
    }

    [Test]
    public void FadeGoesFromTheOldAnimationToTheNew()
    {
        var fade = new AnimationFade();
        Assert.AreEqual(0, fade.Weight);
        fade.Start(3, 950, 1000, true, 200);
        Assert.AreEqual(1, fade.Weight, 0.001f);
        fade.Tick(100);
        Assert.AreEqual(0.5f, fade.Weight, 0.001f);
        Assert.AreEqual(50, fade.Time, 0.001f, "the old animation goes on and loops");
        fade.Tick(150);
        Assert.IsFalse(fade.IsActive);
        Assert.AreEqual(0, fade.Weight);
    }

    [Test]
    public void EarlySecondChangeKeepsTheOldestAnimation()
    {
        var fade = new AnimationFade();
        fade.Start(3, 0, 1000, true, 200);
        fade.Tick(10);
        fade.Start(5, 0, 1000, true, 200);
        Assert.AreEqual(3, fade.Index);
        fade.Tick(150);
        fade.Start(5, 0, 1000, true, 200);
        Assert.AreEqual(5, fade.Index);
    }

    [TestCase(2u, 7u, 13u, false, M2AnimationType.Attack1H)] // sword
    [TestCase(2u, 7u, 22u, true, M2AnimationType.AttackOff)]
    [TestCase(2u, 8u, 17u, false, M2AnimationType.Attack2H)] // two handed sword
    [TestCase(2u, 10u, 17u, false, M2AnimationType.Attack2HL)] // staff
    [TestCase(2u, 6u, 17u, false, M2AnimationType.Attack2HL)] // polearm
    [TestCase(2u, 15u, 13u, false, M2AnimationType.Attack1HPierce)] // dagger
    [TestCase(2u, 15u, 22u, true, M2AnimationType.AttackOffPierce)]
    [TestCase(4u, 6u, 14u, true, M2AnimationType.AttackOff)] // armor with the subclass of a polearm: a shield
    public void Weapon_IsSwungTheWayItIsHeld(uint itemClass, uint itemSubclass, uint inventoryType, bool offHand, M2AnimationType expected)
    {
        var grip = HeldItemPlacement.GetGrip(itemClass, itemSubclass, inventoryType);
        Assert.AreEqual(expected, HeldItemPlacement.GetAttackAnimation(grip, offHand));
    }

    [TestCase(HeldItemPlacement.MainHand, SheathState.Melee, 13u, 3u, M2AttachmentType.HandRight)]
    [TestCase(HeldItemPlacement.OffHand, SheathState.Melee, 13u, 3u, M2AttachmentType.HandLeft)]
    [TestCase(HeldItemPlacement.OffHand, SheathState.Melee, 14u, 4u, M2AttachmentType.Shield)]
    [TestCase(HeldItemPlacement.MainHand, SheathState.Unarmed, 13u, 3u, M2AttachmentType.HipWeaponLeft)]
    [TestCase(HeldItemPlacement.OffHand, SheathState.Unarmed, 14u, 4u, M2AttachmentType.SheathShield)]
    [TestCase(HeldItemPlacement.MainHand, SheathState.Ranged, 17u, 1u, M2AttachmentType.SheathMainHand)]
    [TestCase(HeldItemPlacement.Ranged, SheathState.Ranged, 15u, 0u, M2AttachmentType.HandLeft)]
    [TestCase(HeldItemPlacement.Ranged, SheathState.Ranged, 26u, 0u, M2AttachmentType.HandRight)]
    [TestCase(HeldItemPlacement.Ranged, SheathState.Melee, 15u, 0u, null)]
    [TestCase(HeldItemPlacement.MainHand, SheathState.Unarmed, 13u, 0u, null)]
    public void WeaponPlaces(int slot, SheathState state, uint inventoryType, uint sheatheType, M2AttachmentType? expected)
    {
        Assert.AreEqual(expected, HeldItemPlacement.Get(slot, state, inventoryType, sheatheType));
    }

    private static readonly VehicleSeatJump Jump = new(Delay: 1, Speed: 10, Gravity: 20, MinDuration: 0.5f, MaxDuration: 3, MinArcHeight: 0, MaxArcHeight: 100);

    [Test]
    public void JumpToASeat()
    {
        var from = Matrix4x4.CreateTranslation(0, 0, 0);
        var to = Matrix4x4.CreateRotationZ(MathF.PI / 2) * Matrix4x4.CreateTranslation(20, 0, 0);
        Vector3 At(float time) => VehicleSeatTransition.Compute(in Jump, false, false, in from, in to, time).Translation;

        Assert.AreEqual(Vector3.Zero, At(0.9f), "waits first");
        // 20 yards at 10 yd/s: 2 s, 20 * 2² / 8 = 10 high
        Assert.Less((At(2) - new Vector3(10, 0, 10)).Length(), 0.001f);
        Assert.AreEqual(new Vector3(20, 0, 0), At(3.1f));
        Assert.AreEqual(VehicleSeatTransition.Phase.Moving, VehicleSeatTransition.GetPhase(in Jump, 20, 2.9f));
        Assert.AreEqual(VehicleSeatTransition.Phase.Done, VehicleSeatTransition.GetPhase(in Jump, 20, 3.1f));
    }

    [Test]
    public void JumpDurationHasLimits()
    {
        Assert.AreEqual(0.5f, VehicleSeatTransition.GetDuration(in Jump, 1), 0.001f);
        Assert.AreEqual(3, VehicleSeatTransition.GetDuration(in Jump, 90), 0.001f);
        Assert.AreEqual(1.5f, VehicleSeatTransition.GetDuration(default, 5), 0.001f);
    }

    [TestCase(false, false, 0.25f)]
    [TestCase(true, false, 0.0625f)]
    [TestCase(false, true, 0.4375f)]
    [TestCase(true, true, 0.14645f)]
    public void Easing(bool easeIn, bool easeOut, float expected)
    {
        Assert.AreEqual(expected, VehicleSeatTransition.Ease(0.25f, easeIn, easeOut), 0.001f);
    }

    private static UniversalGuid Vehicle(ulong low)
    {
        var guid = new UniversalGuid { Type = UniversalHighGuid.Vehicle, Entry = 1 };
        guid.KindCase = UniversalGuid.KindOneofCase.Guid128;
        guid.Guid128.Low = low;
        return guid;
    }

    [Test]
    public void RideChangeIsFoundForItsTimeOnly()
    {
        var obj = new SniffObject();
        obj.Exists.Add(100, true);
        obj.Vehicle.Add(5000, (Vehicle(1), 0, default));
        obj.Vehicle.Add(6000, (Vehicle(1), 0, Vector4.One)); // only the offset
        obj.Vehicle.Add(9000, default);

        Assert.IsNull(VehicleRideChange.Find(obj, 4999, 20000));
        Assert.AreEqual(5000, VehicleRideChange.Find(obj, 7000, 20000)!.Value.Time);
        Assert.IsNull(VehicleRideChange.Find(obj, 7000, 1000));
        var off = VehicleRideChange.Find(obj, 9500, 20000)!.Value;
        Assert.AreEqual(9000, off.Time);
        Assert.IsTrue(Vehicle(1) == off.From.Vehicle);
        Assert.IsTrue(off.To.Vehicle.IsEmpty());
    }

    [Test]
    public void PassengerWhichShowsUpSittingDoesNotJump()
    {
        var obj = new SniffObject();
        obj.Exists.Add(5000, true);
        obj.Vehicle.Add(5000, (Vehicle(1), 0, default));
        Assert.IsNull(VehicleRideChange.Find(obj, 5100, 20000));
    }

    [Test]
    public void HiddenHelmAndCloak()
    {
        var both = PlayerAppearanceDecoder.ApplyFlags(null, 0xC00)!;
        Assert.IsTrue(both.HideHelm && both.HideCloak);
        Assert.AreSame(both, PlayerAppearanceDecoder.ApplyFlags(both, 0xC01));
        Assert.AreSame(both, PlayerAppearanceDecoder.ApplyFlags(both, null));
        var none = PlayerAppearanceDecoder.ApplyFlags(both, 0)!;
        Assert.IsFalse(none.HideHelm || none.HideCloak);
        Assert.AreNotEqual(both, none);
        Assert.IsNull(PlayerAppearanceDecoder.ApplyFlags(null, 0));
        Assert.IsTrue(both.WithItem(PlayerAppearance.SlotHead, 5, 0).HideHelm);
        Assert.IsFalse(PlayerFieldLayout.HasHideFlags(26124));
    }

    [TestCase(5f, 1f)]
    [TestCase(15f, 0.5f)]
    [TestCase(20f, 0f)]
    public void LightFadesAtTheEdgeOfItsArea(float distance, float expected)
    {
        Assert.AreEqual(expected, BlendedLight.GetAreaWeight(distance, 10, 20), 0.001f);
    }

    [Test]
    public void AVariationPlaysAsOftenAsTheModelSays()
    {
        Assert.That(AnimationSystem.GetRepeats(0, 0, 0.9f), Is.EqualTo(1), "most models have no range");
        Assert.That(AnimationSystem.GetRepeats(5, 15, 0), Is.EqualTo(5));
        Assert.That(AnimationSystem.GetRepeats(5, 15, 0.99f), Is.EqualTo(14));
        Assert.That(AnimationSystem.GetRepeats(2, 2, 0.5f), Is.EqualTo(2));
    }
}
