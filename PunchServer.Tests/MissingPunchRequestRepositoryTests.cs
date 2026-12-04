using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServer.Tests;

[Collection(LiteDbRepositoryTestCollection.Name)]
public class MissingPunchRequestRepositoryTests
{
    [Fact]
    public void AddMissingPunchRequest_PersistsPendingRequest()
    {
        using var repo = new PunchRepository();
        var request = NewRequest(UniqueEmployeeId(), new DateTime(2026, 8, 7, 9, 0, 0), "In");

        repo.AddMissingPunchRequest(request);

        try
        {
            var stored = repo.GetMissingPunchRequestById(request.Id);

            Assert.NotNull(stored);
            Assert.NotEqual(0, stored!.Id);
            Assert.Equal(request.EmployeeId, stored.EmployeeId);
            Assert.Equal("In", stored.PunchType);
            Assert.Equal(request.RequestedTimestamp, stored.RequestedTimestamp);
            Assert.Equal("Forgot to punch", stored.Notes);
            Assert.Equal(RequestStatuses.Pending, stored.Status);
        }
        finally
        {
            DeleteIfInserted(repo, request);
        }
    }

    [Fact]
    public void ApprovedMissingPunchRequest_PersistsApprovedPunchId()
    {
        using var repo = new PunchRepository();
        var employeeId = UniqueEmployeeId();
        var request = NewRequest(employeeId, new DateTime(2026, 8, 7, 18, 0, 0), "Out");
        var punch = new Punch { EmployeeId = employeeId, PunchType = "Out", Timestamp = request.RequestedTimestamp, IsManualCreated = true };
        repo.AddMissingPunchRequest(request);

        try
        {
            repo.AddPunch(punch);
            request.Status = RequestStatuses.Approved;
            request.ApprovedPunchId = punch.Id;
            request.DecisionNotes = "Approved";
            request.DecidedAt = new DateTime(2026, 8, 7, 11, 0, 0, DateTimeKind.Utc);
            request.DecidedByUserId = "manager-user";
            repo.UpdateMissingPunchRequest(request);

            var stored = repo.GetMissingPunchRequestById(request.Id);

            Assert.NotNull(stored);
            Assert.Equal(RequestStatuses.Approved, stored!.Status);
            Assert.Equal(punch.Id, stored.ApprovedPunchId);
            Assert.Equal("manager-user", stored.DecidedByUserId);
        }
        finally
        {
            if (punch.Id != 0)
                repo.DeletePunch(punch.Id);
            DeleteIfInserted(repo, request);
        }
    }

    [Fact]
    public void RejectedMissingPunchRequest_PersistsDecisionMetadata()
    {
        using var repo = new PunchRepository();
        var request = NewRequest(UniqueEmployeeId(), new DateTime(2026, 8, 8, 9, 0, 0), "In");
        repo.AddMissingPunchRequest(request);
        var decidedAt = new DateTime(2026, 8, 7, 12, 0, 0, DateTimeKind.Utc);

        try
        {
            request.Status = RequestStatuses.Rejected;
            request.DecisionNotes = "Not enough proof";
            request.DecidedAt = decidedAt;
            request.DecidedByUserId = "hr-user";
            repo.UpdateMissingPunchRequest(request);

            var stored = repo.GetMissingPunchRequestById(request.Id);

            Assert.NotNull(stored);
            Assert.Equal(RequestStatuses.Rejected, stored!.Status);
            Assert.Equal("Not enough proof", stored.DecisionNotes);
            Assert.Equal(decidedAt, stored.DecidedAt?.ToUniversalTime());
            Assert.Equal("hr-user", stored.DecidedByUserId);
            Assert.NotNull(stored.UpdatedAt);
        }
        finally
        {
            DeleteIfInserted(repo, request);
        }
    }

    [Fact]
    public void GetMissingPunchRequestsInRange_UsesRequestedTimestamp()
    {
        using var repo = new PunchRepository();
        var employeeId = UniqueEmployeeId();
        var before = NewRequest(employeeId, new DateTime(2026, 7, 31, 23, 59, 0), "In");
        var first = NewRequest(employeeId, new DateTime(2026, 8, 1, 0, 0, 0), "In");
        var last = NewRequest(employeeId, new DateTime(2026, 8, 31, 23, 59, 0), "Out");
        var after = NewRequest(employeeId, new DateTime(2026, 9, 1, 0, 0, 0), "Out");
        var inserted = new[] { before, first, last, after };

        foreach (var request in inserted)
            repo.AddMissingPunchRequest(request);

        try
        {
            var rows = repo.GetMissingPunchRequestsInRange(new DateTime(2026, 8, 1), new DateTime(2026, 8, 31))
                .Where(r => r.EmployeeId == employeeId)
                .OrderBy(r => r.RequestedTimestamp)
                .ToList();

            Assert.Equal(2, rows.Count);
            Assert.Equal(first.Id, rows[0].Id);
            Assert.Equal(last.Id, rows[1].Id);
        }
        finally
        {
            foreach (var request in inserted)
                DeleteIfInserted(repo, request);
        }
    }

    [Fact]
    public void DeleteMissingPunchRequest_RemovesPendingRequest()
    {
        using var repo = new PunchRepository();
        var request = NewRequest(UniqueEmployeeId(), new DateTime(2026, 8, 9, 9, 0, 0), "In");
        repo.AddMissingPunchRequest(request);

        repo.DeleteMissingPunchRequest(request.Id);

        Assert.Null(repo.GetMissingPunchRequestById(request.Id));
    }

    private static MissingPunchRequest NewRequest(int employeeId, DateTime timestamp, string punchType)
    {
        return new MissingPunchRequest
        {
            EmployeeId = employeeId,
            PunchType = punchType,
            RequestedTimestamp = timestamp,
            Notes = "Forgot to punch",
            Status = RequestStatuses.Pending,
            CreatedAt = DateTime.UtcNow
        };
    }

    private static int UniqueEmployeeId() => Random.Shared.Next(4_000_001, 5_000_000);

    private static void DeleteIfInserted(PunchRepository repo, MissingPunchRequest request)
    {
        if (request.Id != 0)
            repo.DeleteMissingPunchRequest(request.Id);
    }
}
