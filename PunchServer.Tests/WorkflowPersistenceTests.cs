using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServer.Tests;

[Collection(LiteDbRepositoryTestCollection.Name)]
public class WorkflowPersistenceTests
{
    [Fact]
    public async Task VacationApprovalWorkflow_PersistsVacationRequestVacationAndAuditLog()
    {
        using var repo = new PunchRepository();
        await using var audit = await CreateAuditDatabaseAsync();
        var employeeId = UniqueEmployeeId();
        var request = NewVacationRequest(employeeId);
        var vacation = new Vacation
        {
            EmployeeId = employeeId,
            VacationTypeId = request.VacationTypeId,
            StartDate = request.StartDate,
            EndDate = request.EndDate,
            VacationDays = request.VacationDays,
            Notes = request.Notes,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };

        repo.AddVacationRequest(request);

        try
        {
            repo.AddVacation(vacation);
            request.Status = VacationRequestStatuses.Approved;
            request.ApprovedVacationId = vacation.Id;
            request.DecisionNotes = "Approved";
            request.DecidedAt = new DateTime(2026, 8, 7, 12, 0, 0, DateTimeKind.Utc);
            request.DecidedByUserId = "hr-user";
            repo.UpdateVacationRequest(request);

            audit.Context.AuditLogs.Add(NewAuditLog("ApproveVacationRequest", employeeId.ToString(), $"Vacation request #{request.Id} approved"));
            await audit.Context.SaveChangesAsync();

            var storedRequest = repo.GetVacationRequestById(request.Id);
            var storedVacation = repo.GetVacationById(vacation.Id);
            var storedAudit = await audit.Context.AuditLogs.AsNoTracking().SingleAsync();

            Assert.Equal(VacationRequestStatuses.Approved, storedRequest!.Status);
            Assert.Equal(storedVacation!.Id, storedRequest.ApprovedVacationId);
            Assert.Equal("ApproveVacationRequest", storedAudit.Action);
            Assert.Equal(employeeId.ToString(), storedAudit.TargetUserId);
        }
        finally
        {
            if (vacation.Id > 0)
                repo.DeleteVacation(vacation.Id);
            if (request.Id > 0)
                repo.DeleteVacationRequest(request.Id);
        }
    }

    [Fact]
    public async Task MissingPunchApprovalWorkflow_PersistsPunchRequestAndAuditLog()
    {
        using var repo = new PunchRepository();
        await using var audit = await CreateAuditDatabaseAsync();
        var employeeId = UniqueEmployeeId();
        var request = new MissingPunchRequest
        {
            EmployeeId = employeeId,
            PunchType = "In",
            RequestedTimestamp = new DateTime(2026, 8, 7, 9, 0, 0),
            Notes = "Forgot to punch",
            Status = RequestStatuses.Pending,
            CreatedAt = DateTime.UtcNow
        };
        var punch = new Punch
        {
            EmployeeId = employeeId,
            PunchType = request.PunchType,
            Timestamp = request.RequestedTimestamp,
            IsManualCreated = true,
            Note = "Approved request"
        };

        repo.AddMissingPunchRequest(request);

        try
        {
            repo.AddPunch(punch);
            request.Status = RequestStatuses.Approved;
            request.ApprovedPunchId = punch.Id;
            request.DecisionNotes = "Approved";
            request.DecidedAt = new DateTime(2026, 8, 7, 12, 30, 0, DateTimeKind.Utc);
            request.DecidedByUserId = "manager-user";
            repo.UpdateMissingPunchRequest(request);

            audit.Context.AuditLogs.Add(NewAuditLog("ApproveMissingPunchRequest", employeeId.ToString(), $"Missing punch request #{request.Id} approved"));
            await audit.Context.SaveChangesAsync();

            var storedRequest = repo.GetMissingPunchRequestById(request.Id);
            var storedPunch = repo.GetPunchById(punch.Id);
            var storedAudit = await audit.Context.AuditLogs.AsNoTracking().SingleAsync();

            Assert.Equal(RequestStatuses.Approved, storedRequest!.Status);
            Assert.Equal(storedPunch!.Id, storedRequest.ApprovedPunchId);
            Assert.Equal("ApproveMissingPunchRequest", storedAudit.Action);
            Assert.Equal(employeeId.ToString(), storedAudit.TargetUserId);
        }
        finally
        {
            if (punch.Id > 0)
                repo.DeletePunch(punch.Id);
            if (request.Id > 0)
                repo.DeleteMissingPunchRequest(request.Id);
        }
    }

    private static VacationRequest NewVacationRequest(int employeeId)
    {
        return new VacationRequest
        {
            EmployeeId = employeeId,
            VacationTypeId = 1,
            StartDate = new DateTime(2026, 8, 10),
            EndDate = new DateTime(2026, 8, 12),
            VacationDays = 3,
            Notes = "Family trip",
            Status = VacationRequestStatuses.Pending,
            CreatedAt = DateTime.UtcNow
        };
    }

    private static AuditLog NewAuditLog(string action, string targetUserId, string details)
    {
        return new AuditLog
        {
            TimestampUtc = new DateTime(2026, 8, 7, 8, 0, 0, DateTimeKind.Utc),
            ActorUserId = "approver",
            ActorName = "Approver",
            Action = action,
            TargetUserId = targetUserId,
            TargetName = $"Employee #{targetUserId}",
            Details = details,
            IpAddress = "127.0.0.1",
            HostName = "localhost"
        };
    }

    private static int UniqueEmployeeId() => Random.Shared.Next(5_000_001, 6_000_000);

    private static async Task<TestAuditDatabase> CreateAuditDatabaseAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<AuthDbContext>()
            .UseSqlite(connection)
            .Options;
        var context = new AuthDbContext(options);
        await context.Database.EnsureCreatedAsync();

        return new TestAuditDatabase(connection, context);
    }

    private sealed class TestAuditDatabase : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        public TestAuditDatabase(SqliteConnection connection, AuthDbContext context)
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
