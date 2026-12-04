using Microsoft.Data.Sqlite;

namespace PunchServer.Tests;

public class SqliteSecurityTests
{
    [Fact]
    public void LoadedNativeSqlite_IsPatchedForCve20256965()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sqlite_version();";
        var version = Version.Parse((string)command.ExecuteScalar()!);
        Assert.True(version >= new Version(3, 50, 2), $"Loaded vulnerable SQLite {version}");
    }
}
