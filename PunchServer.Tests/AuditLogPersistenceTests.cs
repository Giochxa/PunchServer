using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Services;

namespace PunchServer.Tests;

public class AuditLogPersistenceTests
{
    [Fact]
    public async Task AuditLog_PersistsAndReadsBackSecurityFields()
    {
        await using var database = await CreateDatabaseAsync();
        var timestamp = new DateTime(2026, 8, 7, 10, 15, 0, DateTimeKind.Utc);

        database.Context.AuditLogs.Add(new AuditLog
        {
            TimestampUtc = timestamp,
            ActorUserId = "admin-user",
            ActorName = "Admin User",
            Action = "ChangeRole",
            TargetUserId = "employee-user",
            TargetName = "Employee User",
            Details = "Roles: Employee -> Manager",
            IpAddress = "192.168.221.58",
            HostName = "office-pc"
        });
        await database.Context.SaveChangesAsync();

        var stored = await database.Context.AuditLogs.AsNoTracking().SingleAsync();

        Assert.NotEqual(0, stored.Id);
        Assert.Equal(timestamp, stored.TimestampUtc);
        Assert.Equal("admin-user", stored.ActorUserId);
        Assert.Equal("Admin User", stored.ActorName);
        Assert.Equal("ChangeRole", stored.Action);
        Assert.Equal("employee-user", stored.TargetUserId);
        Assert.Equal("Employee User", stored.TargetName);
        Assert.Equal("Roles: Employee -> Manager", stored.Details);
        Assert.Equal("192.168.221.58", stored.IpAddress);
        Assert.Equal("office-pc", stored.HostName);
    }

    [Fact]
    public async Task AuditLogQuery_FiltersByActionAndDateRange()
    {
        await using var database = await CreateDatabaseAsync();
        await SeedLogsAsync(database.Context);

        var logs = await AuditLogQueryService.GetFilteredLogsAsync(
            database.Context.AuditLogs.AsNoTracking(),
            auditAction: "ResetPassword",
            search: null,
            from: new DateTime(2026, 8, 7),
            to: new DateTime(2026, 8, 7));

        var log = Assert.Single(logs);
        Assert.Equal("ResetPassword", log.Action);
        Assert.Equal(new DateTime(2026, 8, 7, 12, 0, 0, DateTimeKind.Utc), log.TimestampUtc);
    }

    [Fact]
    public async Task AuditLogQuery_SearchesActorTargetAndDetails()
    {
        await using var database = await CreateDatabaseAsync();
        await SeedLogsAsync(database.Context);

        var actorMatch = await AuditLogQueryService.GetFilteredLogsAsync(
            database.Context.AuditLogs.AsNoTracking(),
            auditAction: null,
            search: "Nino",
            from: new DateTime(2026, 8, 1),
            to: new DateTime(2026, 8, 31));
        var targetMatch = await AuditLogQueryService.GetFilteredLogsAsync(
            database.Context.AuditLogs.AsNoTracking(),
            auditAction: null,
            search: "Giorgi",
            from: new DateTime(2026, 8, 1),
            to: new DateTime(2026, 8, 31));
        var detailMatch = await AuditLogQueryService.GetFilteredLogsAsync(
            database.Context.AuditLogs.AsNoTracking(),
            auditAction: null,
            search: "temporary password",
            from: new DateTime(2026, 8, 1),
            to: new DateTime(2026, 8, 31));

        Assert.Contains(actorMatch, log => log.ActorName == "Nino HR");
        Assert.Contains(targetMatch, log => log.TargetName == "Giorgi Employee");
        Assert.Contains(detailMatch, log => log.Details.Contains("temporary password"));
    }

    [Fact]
    public async Task AuditLogQuery_OrdersNewestFirstAndLimitsResults()
    {
        await using var database = await CreateDatabaseAsync();
        await SeedLogsAsync(database.Context);

        var logs = await AuditLogQueryService.GetFilteredLogsAsync(
            database.Context.AuditLogs.AsNoTracking(),
            auditAction: null,
            search: null,
            from: new DateTime(2026, 8, 1),
            to: new DateTime(2026, 8, 31),
            take: 2);

        Assert.Equal(2, logs.Count);
        Assert.True(logs[0].TimestampUtc > logs[1].TimestampUtc);
        Assert.Equal("ChangeManagerDepartments", logs[0].Action);
        Assert.Equal("ResetPassword", logs[1].Action);
    }

    private static async Task SeedLogsAsync(AuthDbContext context)
    {
        context.AuditLogs.AddRange(
            new AuditLog
            {
                TimestampUtc = new DateTime(2026, 8, 6, 9, 0, 0, DateTimeKind.Utc),
                ActorUserId = "admin",
                ActorName = "Admin User",
                Action = "ChangeRole",
                TargetUserId = "giorgi",
                TargetName = "Giorgi Employee",
                Details = "Roles: Employee -> Manager",
                IpAddress = "10.0.0.10",
                HostName = "admin-pc"
            },
            new AuditLog
            {
                TimestampUtc = new DateTime(2026, 8, 7, 12, 0, 0, DateTimeKind.Utc),
                ActorUserId = "hr",
                ActorName = "Nino HR",
                Action = "ResetPassword",
                TargetUserId = "giorgi",
                TargetName = "Giorgi Employee",
                Details = "Reset temporary password",
                IpAddress = "10.0.0.11",
                HostName = "hr-pc"
            },
            new AuditLog
            {
                TimestampUtc = new DateTime(2026, 8, 8, 15, 30, 0, DateTimeKind.Utc),
                ActorUserId = "admin",
                ActorName = "Admin User",
                Action = "ChangeManagerDepartments",
                TargetUserId = "manager",
                TargetName = "Manager User",
                Details = "Departments: 1, 2",
                IpAddress = "10.0.0.12",
                HostName = "admin-pc"
            });

        await context.SaveChangesAsync();
    }

    private static async Task<TestDatabase> CreateDatabaseAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AuthDbContext>()
            .UseSqlite(connection)
            .Options;
        var context = new AuthDbContext(options);
        await context.Database.EnsureCreatedAsync();

        return new TestDatabase(connection, context);
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        public TestDatabase(SqliteConnection connection, AuthDbContext context)
        {
            _connection = connection;
            Context = context;
        }

        public AuthDbContext Context { get; }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
