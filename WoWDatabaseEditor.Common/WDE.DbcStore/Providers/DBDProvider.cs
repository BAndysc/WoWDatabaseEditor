using DBCD.Providers;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.IO;
using System.Net.Http;
using System.Text;
using WDE.Common.Services;
using WDE.Module.Attributes;

namespace WDE.DbcStore.Providers
{
    [AutoRegister]
    public class DBDProvider : IDBDProvider
    {
        private static Uri BaseURI = new Uri("https://raw.githubusercontent.com/wowdev/WoWDBDefs/master/definitions/");
        private static string CachePath = "~/dbdCache/";
        private HttpClient client;
        readonly IFileSystem fileSystem;

        public DBDProvider(HttpClient client, IFileSystem fileSystem)
        {
            this.client = client;
            this.fileSystem = fileSystem;

            this.client.BaseAddress = BaseURI;
        }

        public Stream? StreamForTableName(string tableName, string? build = null)
        {
            string dbdName = Path.ChangeExtension(Path.GetFileName(tableName), ".dbd");
            string path = $"{CachePath}/{dbdName}";

            lock (files)
            {
                if (fileSystem.Exists(path) && LooksLikeDefinition(path))
                {
                    // an old definition is still good for the tables it knows: who waits for a table doesn't wait for
                    // a newer one, that is for the next time
                    if ((DateTime.Now - fileSystem.GetLastWriteTime(path)).TotalHours > 24 && refreshed.Add(dbdName))
                        Task.Run(() => Download(dbdName, path));
                    return new MemoryStream(fileSystem.ReadAllBytes(path));
                }
            }

            var bytes = Download(dbdName, path);
            return bytes == null ? null : new MemoryStream(bytes);
        }

        // An older version kept the page which says that there is no such definition ("404: Not Found") as if it
        // were one: such a file is not used, it is asked for again.
        private bool LooksLikeDefinition(string path)
        {
            try
            {
                return fileSystem.ResolvePhysicalPath(path).Length > 64;
            }
            catch (IOException)
            {
                return false;
            }
        }

        private byte[]? Download(string dbdName, string path)
        {
            try
            {
                var webRequest = new HttpRequestMessage(HttpMethod.Get, BaseURI + dbdName);
                var response = client.Send(webRequest);
                // the page which says that there is no such definition is not a definition
                if (!response.IsSuccessStatusCode)
                    return null;

                using var reader = new StreamReader(response.Content.ReadAsStream());
                var bytes = Encoding.UTF8.GetBytes(reader.ReadToEnd());

                lock (files)
                {
                    using var f = fileSystem.OpenWrite(path);
                    f.Write(bytes);
                }
                return bytes;
            }
            catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException)
            {
                return null;
            }
        }

        // one file is read and written by one thread at a time
        private readonly object files = new();
        private readonly HashSet<string> refreshed = new();
    }
}
