using System;
using WDE.Common.DBC;
using WDE.Common.MPQ;

namespace WDE.MpqReader.DBC;

[Flags]
public enum VehicleSeatFlags : uint
{
    HasEnterAnimation = 0x1,
    HasRideAnimation = 0x2,
    HasRideUpperAnimation = 0x4,
    HasExitAnimation = 0x8,
    EnterEaseIn = 0x20,
    EnterEaseOut = 0x40,
    ExitEaseIn = 0x80,
    ExitEaseOut = 0x100,
    HidePassenger = 0x200,
    HasVehicleRideAnimation = 0x20000,
    HasVehicleEnterAnimation = 0x400000
}

[Flags]
public enum VehicleSeatFlagsB : uint
{
    /// <summary>The passenger does what the vehicle does: it walks when the vehicle walks</summary>
    MirrorsVehicleAnimation = 0x10000
}

/// <summary>How a passenger gets to the seat or off it: a jump. Seconds and yards.</summary>
public readonly record struct VehicleSeatJump(float Delay, float Speed, float Gravity, float MinDuration, float MaxDuration,
    float MinArcHeight, float MaxArcHeight);

public ref struct VehicleSeat
{
    public readonly int Id;
    public readonly VehicleSeatFlags Flags;
    public readonly VehicleSeatFlagsB FlagsB;
    /// <summary>Index into the client's list of seat points, not an M2 attachment id (-1 = none)</summary>
    public readonly int AttachmentId;
    public readonly Vector3 AttachmentOffset;
    public readonly VehicleSeatJump Enter;
    public readonly VehicleSeatJump Exit;
    // animations, -1 = none
    public readonly int EnterAnimationStart;
    public readonly int EnterAnimationLoop;
    public readonly int RideAnimationStart;
    public readonly int RideAnimationLoop;
    public readonly int RideUpperAnimationLoop;
    public readonly int ExitAnimationStart;
    public readonly int ExitAnimationLoop;
    public readonly int ExitAnimationEnd;
    public readonly int VehicleEnterAnimation;
    public readonly int VehicleRideAnimationLoop;
    public readonly float PassengerYaw;
    public readonly float PassengerPitch;
    public readonly float PassengerRoll;
    /// <summary>M2 attachment id on the passenger's model which is put on the seat (-1 = its origin)</summary>
    public readonly int PassengerAttachmentId;

    public VehicleSeat(IDbcIterator dbcIterator, GameFilesVersion version)
    {
        Id = dbcIterator.GetInt(0);
        Flags = (VehicleSeatFlags)dbcIterator.GetUInt(1);
        AttachmentId = dbcIterator.GetInt(2);
        AttachmentOffset = new Vector3(dbcIterator.GetFloat(3), dbcIterator.GetFloat(4), dbcIterator.GetFloat(5));
        Enter = new VehicleSeatJump(dbcIterator.GetFloat(6), dbcIterator.GetFloat(7), dbcIterator.GetFloat(8),
            dbcIterator.GetFloat(9), dbcIterator.GetFloat(10), dbcIterator.GetFloat(11), dbcIterator.GetFloat(12));
        EnterAnimationStart = dbcIterator.GetInt(13);
        EnterAnimationLoop = dbcIterator.GetInt(14);
        RideAnimationStart = dbcIterator.GetInt(15);
        RideAnimationLoop = dbcIterator.GetInt(16);
        RideUpperAnimationLoop = dbcIterator.GetInt(18);
        Exit = new VehicleSeatJump(dbcIterator.GetFloat(19), dbcIterator.GetFloat(20), dbcIterator.GetFloat(21),
            dbcIterator.GetFloat(22), dbcIterator.GetFloat(23), dbcIterator.GetFloat(24), dbcIterator.GetFloat(25));
        ExitAnimationStart = dbcIterator.GetInt(26);
        ExitAnimationLoop = dbcIterator.GetInt(27);
        ExitAnimationEnd = dbcIterator.GetInt(28);
        VehicleEnterAnimation = dbcIterator.GetInt(33);
        VehicleRideAnimationLoop = dbcIterator.GetInt(35);
        PassengerYaw = dbcIterator.GetFloat(29);
        PassengerPitch = dbcIterator.GetFloat(30);
        PassengerRoll = dbcIterator.GetFloat(31);
        PassengerAttachmentId = dbcIterator.GetInt(32);
        FlagsB = (VehicleSeatFlagsB)dbcIterator.GetUInt(45);
    }

    public VehicleSeat(IWdcIterator dbcIterator, GameFilesVersion version)
    {
        Id = dbcIterator.Id;
        Flags = (VehicleSeatFlags)dbcIterator.GetUInt("Flags");
        FlagsB = (VehicleSeatFlagsB)dbcIterator.GetUInt("FlagsB");
        AttachmentId = dbcIterator.GetSByte("AttachmentID");
        AttachmentOffset = new Vector3(dbcIterator.GetFloat("AttachmentOffset", 0),
            dbcIterator.GetFloat("AttachmentOffset", 1),
            dbcIterator.GetFloat("AttachmentOffset", 2));
        Enter = new VehicleSeatJump(dbcIterator.GetFloat("EnterPreDelay"), dbcIterator.GetFloat("EnterSpeed"), dbcIterator.GetFloat("EnterGravity"),
            dbcIterator.GetFloat("EnterMinDuration"), dbcIterator.GetFloat("EnterMaxDuration"),
            dbcIterator.GetFloat("EnterMinArcHeight"), dbcIterator.GetFloat("EnterMaxArcHeight"));
        EnterAnimationStart = dbcIterator.GetShort("EnterAnimStart");
        EnterAnimationLoop = dbcIterator.GetShort("EnterAnimLoop");
        RideAnimationStart = dbcIterator.GetShort("RideAnimStart");
        RideAnimationLoop = dbcIterator.GetShort("RideAnimLoop");
        RideUpperAnimationLoop = dbcIterator.GetShort("RideUpperAnimLoop");
        Exit = new VehicleSeatJump(dbcIterator.GetFloat("ExitPreDelay"), dbcIterator.GetFloat("ExitSpeed"), dbcIterator.GetFloat("ExitGravity"),
            dbcIterator.GetFloat("ExitMinDuration"), dbcIterator.GetFloat("ExitMaxDuration"),
            dbcIterator.GetFloat("ExitMinArcHeight"), dbcIterator.GetFloat("ExitMaxArcHeight"));
        ExitAnimationStart = dbcIterator.GetShort("ExitAnimStart");
        ExitAnimationLoop = dbcIterator.GetShort("ExitAnimLoop");
        ExitAnimationEnd = dbcIterator.GetShort("ExitAnimEnd");
        VehicleEnterAnimation = dbcIterator.GetShort("VehicleEnterAnim");
        VehicleRideAnimationLoop = dbcIterator.GetShort("VehicleRideAnimLoop");
        PassengerYaw = dbcIterator.GetFloat("PassengerYaw");
        PassengerPitch = dbcIterator.GetFloat("PassengerPitch");
        PassengerRoll = dbcIterator.GetFloat("PassengerRoll");
        PassengerAttachmentId = dbcIterator.GetSByte("PassengerAttachmentID");
    }

    public VehicleSeat()
    {
        Id = -1;
        AttachmentId = -1;
        PassengerAttachmentId = -1;
        EnterAnimationStart = EnterAnimationLoop = -1;
        RideAnimationStart = RideAnimationLoop = RideUpperAnimationLoop = -1;
        ExitAnimationStart = ExitAnimationLoop = ExitAnimationEnd = -1;
        VehicleEnterAnimation = VehicleRideAnimationLoop = -1;
    }

    public static VehicleSeat Empty => new VehicleSeat();
}
