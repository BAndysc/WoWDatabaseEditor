using System.Collections.Generic;
using WDE.Module.Attributes;

namespace WDE.Common.DBC
{
    [UniqueProvider]
    public interface IDatabaseClientFileOpener
    {
        IDBC Open(byte[] data);
        IDBC Open(string path);
        IWDC OpenWdc(string table, byte[] data);
        /// <summary>The same table read in place where that is possible: nothing is made for a row, so a big table
        /// costs neither the time nor the memory of an object for each. For who only goes through the rows once.</summary>
        IWDC OpenWdcInPlace(string table, byte[] data) => OpenWdc(table, data);
        IWDC OpenWdc(string path);
    }
}