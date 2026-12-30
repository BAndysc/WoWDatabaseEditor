using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>How all creatures of an entry move.</summary>
/// <param name="Entry">of the creature</param>
/// <param name="Flies">it doesn't fall and stays above the ground</param>
/// <param name="IsRooted">it never leaves its place, not even in a fight</param>
public readonly record struct CreatureMoveState(uint Entry, bool Flies, bool IsRooted);

/// <summary>Creatures which fly or never move: every core keeps that somewhere else.</summary>
[NonUniqueProvider]
public interface ICreatureMoveProvider
{
    /// <summary>What the database has, without the entries which it doesn't know.</summary>
    Task<IReadOnlyList<CreatureMoveState>> GetStates(IReadOnlyCollection<uint> entries);

    /// <summary>Lets it fly or stay in its place. What is false in the state is left as it is.</summary>
    IQuery Add(CreatureMoveState state, string comment);
}
