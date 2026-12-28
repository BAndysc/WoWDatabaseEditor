namespace WDE.Common.Database;

/// <summary>How long a spawn is away before it comes back, in seconds. Cores without a range have the same in both.</summary>
public readonly record struct RespawnTime(int Min, int Max)
{
    public RespawnTime(int seconds) : this(seconds, seconds) { }

    /// <summary>False = the provider does not tell it, or a script brings the spawn back.</summary>
    public bool IsKnown => Min > 0;

    public override string ToString() => Min == Max ? $"{Min} s" : $"{Min} - {Max} s";
}
