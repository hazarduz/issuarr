using System.IO.Compression;
using Issuarr.Core.Configuration;
using Issuarr.Core.Datastore;
using Microsoft.Data.Sqlite;

namespace Issuarr.Core.Diagnostics;

public record BackupArchive(byte[] Data, string FileName);

public interface IBackupService
{
    /// <summary>
    /// Creates a consistent zip archive containing an online SQLite snapshot of issuarr.db
    /// and config.xml (when present). Safe to run while Issuarr is serving requests.
    /// </summary>
    BackupArchive CreateBackup();
}

public class BackupService(AppFolders folders, IDatabase db, IClock clock) : IBackupService
{
    public BackupArchive CreateBackup()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"issuarr-backup-{Guid.NewGuid():N}.db");
        try
        {
            using (var source = new SqliteConnection(db.ConnectionString))
            using (var dest = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = tempDb, Pooling = false }.ToString()))
            {
                source.Open();
                dest.Open();
                source.BackupDatabase(dest);
            }

            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                zip.CreateEntryFromFile(tempDb, "issuarr.db", CompressionLevel.Optimal);
                if (File.Exists(folders.ConfigFile))
                {
                    zip.CreateEntryFromFile(folders.ConfigFile, "config.xml", CompressionLevel.Optimal);
                }
            }

            var stamp = clock.UtcNow.ToString("yyyy-MM-dd_HH-mm-ss");
            return new BackupArchive(ms.ToArray(), $"issuarr-backup-{stamp}.zip");
        }
        finally
        {
            if (File.Exists(tempDb))
            {
                File.Delete(tempDb);
            }
        }
    }
}
