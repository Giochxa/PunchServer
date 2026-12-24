using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using LiteDB;
using Microsoft.Data.Sqlite;

namespace PunchServerMVC.Services;

public static class DeploymentSafety
{
    private static readonly string[] Files = { "Punchdata.db", "Punchdata-log.db", "Auth.db", "Auth.db-wal", "Auth.db-shm" };

    // Runs before either database is opened by the application. Never run a recovery operation on live files.
    public static string? Prepare(string folder, string version)
    {
        var marker = Path.Combine(folder, ".verified-build");
        if (File.Exists(marker) && File.ReadAllText(marker) == version) return null;
        if (!Files.Any(f => File.Exists(Path.Combine(folder, f)))) return null;
        var backups = Directory.CreateDirectory(Path.Combine(folder, "Backup", "Upgrades"));
        var name = $"BeforeUpgrade_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}.zip";
        var target = Path.Combine(backups.FullName, name);
        using (var archive = ZipFile.Open(target, ZipArchiveMode.Create))
        {
            foreach (var file in Files)
            {
                var source = Path.Combine(folder, file);
                if (File.Exists(source)) archive.CreateEntryFromFile(source, file, CompressionLevel.Fastest);
            }
        }
        var scratch = Directory.CreateDirectory(Path.Combine(backups.FullName, Guid.NewGuid().ToString("N")));
        try
        {
            ZipFile.ExtractToDirectory(target, scratch.FullName);
            var auth = Path.Combine(scratch.FullName, "Auth.db");
            if (File.Exists(auth))
            {
                if (new FileInfo(auth).Length == 0) throw new InvalidDataException("Empty Auth.db");
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder {
                    DataSource = auth, Mode = SqliteOpenMode.ReadWrite, Pooling = false
                }.ToString());
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA integrity_check";
                if (command.ExecuteScalar() as string != "ok") throw new InvalidDataException("SQLite integrity check failed.");
            }
            var data = Path.Combine(scratch.FullName, "Punchdata.db");
            if (File.Exists(data))
            {
                if (new FileInfo(data).Length == 0) throw new InvalidDataException("Empty Punchdata.db");
                using var db = new LiteDatabase(data);
                foreach (var collection in db.GetCollectionNames().ToList())
                    foreach (var document in db.GetCollection(collection).FindAll())
                        if (!document.ContainsKey("_id")) throw new InvalidDataException($"Invalid document in {collection}.");
            }
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"Pre-upgrade database check failed. Inspect {target} before retrying.", ex);
        }
        finally { scratch.Delete(true); }
        return name;
    }

    public static void MarkStarted(string folder, string version)
    {
        var marker = Path.Combine(folder, ".verified-build");
        if (!File.Exists(marker) || File.ReadAllText(marker) != version)
            File.WriteAllText(marker, version);
    }
}
