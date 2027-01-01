using WDE.Module.Attributes;

namespace WDE.Common.DBC;

[UniqueProvider]
public interface ILockStore
{
    /// <summary>Only a herbalist or a miner opens it. False also when the client data is not loaded.</summary>
    bool IsForGathering(uint lockId);
}
