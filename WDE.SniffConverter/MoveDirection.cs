namespace WDE.SniffRenderer.Rendering;

/// <summary>Where somebody goes, as they look: each next one is 45 degrees further to the left.</summary>
public enum MoveDirection : byte
{
    Forward = 0,
    ForwardLeft = 1,
    Left = 2,
    BackwardLeft = 3,
    Backward = 4,
    BackwardRight = 5,
    Right = 6,
    ForwardRight = 7
}

public static class MoveDirections
{
    private const float Step = MathF.PI / 4;
    // a shorter way doesn't tell where it goes
    private const float MinDistance = 0.1f;

    /// <summary>The shortest way from one angle to another, to the left when positive.</summary>
    public static float AngleBetween(float from, float to) => MathF.IEEERemainder(to - from, MathF.Tau);

    /// <summary>How somebody went from one place to another, when they looked one way at the start and another at the
    /// end. null when they (almost) stayed where they were.</summary>
    public static MoveDirection? Find(Vector3 from, Vector3 to, float facingBefore, float facingAfter)
    {
        float x = to.X - from.X, y = to.Y - from.Y;
        if (x * x + y * y < MinDistance * MinDistance)
            return null;
        // who runs along a bend goes, on the whole, where they look in the middle of it
        float halfTurn = AngleBetween(facingBefore, facingAfter) / 2;
        float aside = AngleBetween(facingBefore + halfTurn, MathF.Atan2(y, x));
        // between where they looked at first and in the end: they went ahead and only turned sooner or later
        if (MathF.Abs(aside) <= MathF.Abs(halfTurn))
            return MoveDirection.Forward;
        return (MoveDirection)(((int)MathF.Round(aside / Step) + 8) % 8);
    }

    public static bool IsBackward(this MoveDirection direction) =>
        direction is MoveDirection.Backward or MoveDirection.BackwardLeft or MoveDirection.BackwardRight;

    /// <summary>1 = to the left, -1 = to the right, 0 = neither</summary>
    public static int GetSide(this MoveDirection direction) => direction switch
    {
        MoveDirection.ForwardLeft or MoveDirection.Left or MoveDirection.BackwardLeft => 1,
        MoveDirection.ForwardRight or MoveDirection.Right or MoveDirection.BackwardRight => -1,
        _ => 0
    };

    /// <summary>How far the body turns from where its owner looks, so that the legs go the right way (backwards when
    /// it goes backwards).</summary>
    public static float GetBodyTurn(this MoveDirection direction) => direction switch
    {
        MoveDirection.Left => 2 * Step,
        MoveDirection.Right => -2 * Step,
        MoveDirection.ForwardLeft or MoveDirection.BackwardRight => Step,
        MoveDirection.ForwardRight or MoveDirection.BackwardLeft => -Step,
        _ => 0
    };
}
