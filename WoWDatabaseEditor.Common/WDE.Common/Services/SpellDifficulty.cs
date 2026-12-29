namespace WDE.Common.Services;

/// <summary>The spells which stand for the same one in the difficulties of dungeons and raids: a core which is told to cast one of them casts the one of the difficulty. 0 = none.</summary>
/// <param name="Normal">of dungeons, or of raids with 10 players</param>
/// <param name="Heroic">of dungeons, or the normal one of raids with 25 players</param>
/// <param name="HeroicOf10">of raids</param>
/// <param name="HeroicOf25">of raids</param>
public readonly record struct SpellDifficulty(uint Normal, uint Heroic, uint HeroicOf10, uint HeroicOf25);
