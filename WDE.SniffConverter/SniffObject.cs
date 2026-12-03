using WDE.Common.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

public class SniffObject
{
    public TimedValue<bool> Exists { get; } = new();
    public TimedValue<Vector3> Position { get; } = new(Vector3.Lerp);
    public TimedValue<float> Orientation { get; } = new(LerpAngle, 200);

    /// <summary>Shortest-arc angle lerp: a naive linear blend swings the long way around whenever
    /// the yaw crosses the 0/2π seam (units visibly spinning backwards mid-path).</summary>
    private static float LerpAngle(float a, float b, float t)
    {
        float diff = (b - a) % MathF.Tau;
        if (diff > MathF.PI)
            diff -= MathF.Tau;
        else if (diff < -MathF.PI)
            diff += MathF.Tau;
        return a + diff * t;
    }
    public TimedValue<int> Model { get; } = new();
    public TimedValue<bool> IsDead { get; } = new();
    public TimedValue<bool> IsInCombat { get; } = new();
    public TimedValue<bool> IsCastingSpell { get; } = new();
    public TimedValue<int> EmoteState { get; } = new();
    public TimedValue<OneShotEmote> OneShotEmotes { get; } = new();
    public TimedValue<int> StandState { get; } = new();
    public TimedValue<bool> IsRunning { get; } = new();
    public TimedValue<ChatMessage> Chats { get; } = new();
    public TimedValue<SmallList<uint>> Auras { get; } = new();
    public TimedValue<(uint Creature, uint DisplayId)> Mount { get; } = new();
    public TimedValue<(UniversalGuid Vehicle, int Seat, Vector4 offset)> Vehicle { get; } = new();
    public TimedValue<uint> VehicleId { get; } = new();

    public SniffObject()
    {
        Chats.Add(0, default); // Add an empty chat message at the start to avoid issues with empty messages
        IsDead.Add(0, false);
        IsInCombat.Add(0, false);
        IsCastingSpell.Add(0, false);
        EmoteState.Add(0, 0);
        IsRunning.Add(0, false);
        StandState.Add(0, 0);
        OneShotEmotes.Add(0, default);
        Auras.Add(0, default);
        Mount.Add(0, default);
        Vehicle.Add(0, default);
        VehicleId.Add(0, 0);
    }
}