using System.IO.Compression;
using LiteDB;
using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServer.Tests;

[Collection(LiteDbRepositoryTestCollection.Name)]
public class BackupRepositoryTests
{
    [Fact]
    public void CreateDatabaseBackupZip_IncludesPunchdataAndAuthFiles()
    {
        using var repo = new PunchRepository();
        repo.AddKioskNotificationLog(new KioskNotificationLog
        {
            TimestampUtc = DateTime.UtcNow,
            DeviceId = "backup-test",
            DeviceName = "Backup Test",
            EventType = "Test",
            Recipients = "",
            Success = true
        });
        var punchDataFolder = Path.Combine(AppContext.BaseDirectory, "Punchdata");
        Directory.CreateDirectory(punchDataFolder);
        var authDb = Path.Combine(punchDataFolder, "Auth.db");
        var authWal = Path.Combine(punchDataFolder, "Auth.db-wal");
        var authShm = Path.Combine(punchDataFolder, "Auth.db-shm");
        EnsureSqliteAuthDatabase(authDb);
        File.WriteAllText(authWal, "wal");
        File.WriteAllText(authShm, "shm");

        var backupPath = repo.CreateDatabaseBackupZip(new DateTime(2026, 8, 7, 13, 0, 0));

        try
        {
            using var archive = ZipFile.OpenRead(backupPath);
            var entryNames = archive.Entries.Select(e => e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);

            Assert.Contains("Punchdata.db", entryNames);
            Assert.Contains("Auth.db", entryNames);
            Assert.Contains("Auth.db-wal", entryNames);
            Assert.Contains("Auth.db-shm", entryNames);
        }
        finally
        {
            if (File.Exists(backupPath))
                File.Delete(backupPath);
        }
    }

    [Fact]
    public void CreateDatabaseBackupZip_CanBeExtractedAndOpenedAsRestoreCandidate()
    {
        using var repo = new PunchRepository();
        repo.AddKioskNotificationLog(new KioskNotificationLog
        {
            TimestampUtc = DateTime.UtcNow,
            DeviceId = "backup-restore-test",
            DeviceName = "Backup Restore Test",
            EventType = "Test",
            Recipients = "",
            Success = true
        });
        var punchDataFolder = Path.Combine(AppContext.BaseDirectory, "Punchdata");
        Directory.CreateDirectory(punchDataFolder);
        EnsureSqliteAuthDatabase(Path.Combine(punchDataFolder, "Auth.db"));

        var backupPath = repo.CreateDatabaseBackupZip(new DateTime(2026, 8, 7, 14, 0, 0));
        var extractFolder = Path.Combine(Path.GetTempPath(), $"PunchServerBackupRestore_{Guid.NewGuid():N}");

        try
        {
            ZipFile.ExtractToDirectory(backupPath, extractFolder);
            var restoredPunchDb = Path.Combine(extractFolder, "Punchdata.db");
            var restoredAuthDb = Path.Combine(extractFolder, "Auth.db");

            Assert.True(File.Exists(restoredPunchDb));
            Assert.True(File.Exists(restoredAuthDb));

            using (var liteDb = new LiteDatabase(restoredPunchDb))
            {
                Assert.Contains("kioskNotificationLogs", liteDb.GetCollectionNames());
            }

            using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={restoredAuthDb}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM sqlite_master;";
                var objectCount = Convert.ToInt32(command.ExecuteScalar());
                Assert.True(objectCount > 0);
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(backupPath))
                File.Delete(backupPath);
            if (Directory.Exists(extractFolder))
                Directory.Delete(extractFolder, recursive: true);
        }
    }

    private static void EnsureSqliteAuthDatabase(string path)
    {
        if (File.Exists(path))
            return;

        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE IF NOT EXISTS BackupTest (Id INTEGER PRIMARY KEY);";
        command.ExecuteNonQuery();
    }
}
