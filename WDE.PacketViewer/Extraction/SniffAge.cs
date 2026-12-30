namespace WDE.PacketViewer.Extraction;

/// <summary>The major versions of the client which made a sniff and of the core (0 = not known): players sniff with the
/// clients of today, the content of older expansions was changed in the meantime.</summary>
public readonly record struct SniffAge(uint Client, uint Core)
{
    private const uint Cataclysm = 4;
    private const int EasternKingdoms = 0, Kalimdor = 1;

    public bool IsNewer => Core != 0 && Client > Core;

    /// <summary>What the database was told of its own client is newer than the sniff.</summary>
    public bool IsOlder => Client != 0 && Client < Core;

    /// <summary>Cataclysm made the old continents again: what is there is not what was there.</summary>
    public bool IsOtherWorld(int map) =>
        Client != 0 && Core != 0 && map is EasternKingdoms or Kalimdor && Client >= Cataclysm != Core >= Cataclysm;

    /// <summary>What to know before anything of the sniff is used. null = the client is not newer than the core.</summary>
    public string? Warning => IsNewer
        ? $"The sniff is of a {Client}.x client, the core is {Core}.x: loot, vendors, quest texts and stats can have been changed in between" +
          (IsOtherWorld(EasternKingdoms) ? ". Cataclysm rebuilt the old continents, so what was seen there is rarely right" : "")
        : null;

    /// <summary>Why it can be wrong for the core.</summary>
    public string OtherWorldNote => $"The sniff is of a {Client}.x client and Cataclysm changed the old world: check that it was the same in {Core}.x";
}
