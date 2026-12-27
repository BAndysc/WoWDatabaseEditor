using System.IO;
using WDE.Module.Attributes;

namespace WDE.MPQ.ViewModels
{
    [UniqueProvider]
    [AutoRegister]
    internal class WoWFilesVerifier : IWoWFilesVerifier
    {
        private string[] wrathMpqs => new string[]{"common.MPQ", "common-2.MPQ", "expansion.MPQ", "lichking.MPQ"};
        private string[] mopMpqs => new string[]
            { "art.MPQ", "expansion1.MPQ", "expansion2.MPQ", "expansion3.MPQ", "expansion4.MPQ", "world.MPQ", "world2.MPQ" };
        private string[] cataMpqs => new string[]
            { "art.MPQ", "expansion1.MPQ", "expansion2.MPQ", "expansion3.MPQ", "world.MPQ", "world2.MPQ" };
        
        public WoWFilesType VerifyFolder(string? wowFolder)
        {
            if (wowFolder == null)
                return WoWFilesType.Invalid;
            
            if (!Directory.Exists(wowFolder))
                return WoWFilesType.Invalid;

            // a client which the launcher installed: the game itself is in a folder of its own (_retail_), the data
            // and what says which version it is are beside it
            if (Casc.CascBuildInfo.GetMajorVersion(wowFolder) >= 8 && CaseInsensitivePath.Find(wowFolder, "Data") is { } data && Directory.Exists(data))
                return WoWFilesType.Retail;

            // names are matched ignoring case: on Linux the files keep their Windows names (Wow.exe, Common.MPQ)
            if (!CaseInsensitivePath.FileExists(wowFolder, "wow.exe") &&
                !CaseInsensitivePath.DirectoryExists(wowFolder, "World of Warcraft.app"))
                return WoWFilesType.Invalid;

            var dataPath = CaseInsensitivePath.Find(wowFolder, "Data");
            if (dataPath == null || !Directory.Exists(dataPath))
                return WoWFilesType.Invalid;

            if (CaseInsensitivePath.FileExists(dataPath, "config", "3b", "05", "3b0517b51edbe0b96f6ac5ea7eaaed38"))
                return WoWFilesType.Legion;
            
            if (ContainsAllFiles(dataPath, wrathMpqs))
                return WoWFilesType.Wrath;
            
            if (ContainsAllFiles(dataPath, mopMpqs))
                return WoWFilesType.Mop;
            
            if (ContainsAllFiles(dataPath, cataMpqs))
                return WoWFilesType.Cata;

            return WoWFilesType.Invalid;
        }

        private bool ContainsAllFiles(string dataPath, string[] files)
        {
            foreach (var mpq in files)
            {
                if (!CaseInsensitivePath.FileExists(dataPath, mpq))
                    return false;
            }

            return true;
        }
    }
}