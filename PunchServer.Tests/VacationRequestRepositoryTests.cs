using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Services;

namespace PunchServer.Tests;

[Collection(LiteDbRepositoryTestCollection.Name)]
public class VacationRequestRepositoryTests
{
    [Fact]
    public void AddVacationRequest_PersistsPendingRequestAndNormalizesDates()
    {
        using var repo = new PunchRepository();
        var request = NewRequest(
            employeeId: UniqueEmployeeId(),
            startDate: new DateTime(2026, 8, 7, 14, 0, 0),
            endDate: new DateTime(2026, 8, 9, 18, 0, 0));

        repo.AddVacationRequest(request);

        try
        {
            var stored = repo.GetVacationRequestById(request.Id);

            Assert.NotNull(stored);
            Assert.NotEqual(0, stored!.Id);
            Assert.Equal(request.EmployeeId, stored.EmployeeId);
            Assert.Equal(new DateTime(2026, 8, 7), stored.StartDate);
            Assert.Equal(new DateTime(2026, 8, 9), stored.EndDate);
            Assert.Equal(3, stored.VacationDays);
            Assert.Equal("Family trip", stored.Notes);
            Assert.Equal(VacationRequestStatuses.Pending, stored.Status);
        }
        finally
        {
            DeleteIfInserted(repo, request);
        }
    }

    [Fact]
    public void ApprovingVacationRequest_PersistsVacationAndApprovedVacationId()
    {
        using var repo = new PunchRepository();
        var employeeId = UniqueEmployeeId();
        var request = NewRequest(employeeId, new DateTime(2026, 8, 10), new DateTime(2026, 8, 12));
        repo.AddVacationRequest(request);
        var vacation = new Vacation
        {
            EmployeeId = employeeId,
            VacationTypeId = request.VacationTypeId,
            StartDate = request.StartDate,
            EndDate = request.EndDate,
            VacationDays = request.VacationDays,
            Notes = request.Notes,
            IsActive = true
        };

        try
        {
            repo.AddVacation(vacation);
            request.Status = VacationRequestStatuses.Approved;
            request.ApprovedVacationId = vacation.Id;
            request.DecisionNotes = "Approved by HR";
            request.DecidedAt = new DateTime(2026, 8, 7, 9, 0, 0, DateTimeKind.Utc);
            request.DecidedByUserId = "hr-user";
            repo.UpdateVacationRequest(request);

            var storedRequest = repo.GetVacationRequestById(request.Id);
            var storedVacation = repo.GetVacationById(vacation.Id);

            Assert.NotNull(storedRequest);
            Assert.NotNull(storedVacation);
            Assert.Equal(VacationRequestStatuses.Approved, storedRequest!.Status);
            Assert.Equal(vacation.Id, storedRequest.ApprovedVacationId);
            Assert.Equal(storedRequest.EmployeeId, storedVacation!.EmployeeId);
            Assert.Equal(storedRequest.StartDate, storedVacation.StartDate);
            Assert.Equal(storedRequest.EndDate, storedVacation.EndDate);
            Assert.Equal(storedRequest.VacationDays, storedVacation.VacationDays);
        }
        finally
        {
            if (vacation.Id != 0)
                repo.DeleteVacation(vacation.Id);
            DeleteIfInserted(repo, request);
        }
    }

    [Fact]
    public void DeletedApprovedVacationCleanup_RejectsRequestAndPersistsStatus()
    {
        using var repo = new PunchRepository();
        var request = NewRequest(UniqueEmployeeId(), new DateTime(2026, 8, 13), new DateTime(2026, 8, 13));
        request.Status = VacationRequestStatuses.Approved;
        request.ApprovedVacationId = 987654;
        repo.AddVacationRequest(request);
        var decidedAt = new DateTime(2026, 8, 7, 10, 0, 0, DateTimeKind.Utc);

        try
        {
            var changed = RequestWorkflowService.MarkRejectedIfApprovedVacationWasDeleted(
                request,
                vacationId => repo.GetVacationById(vacationId) != null,
                decidedAt);
            repo.UpdateVacationRequest(request);

            var stored = repo.GetVacationRequestById(request.Id);

            Assert.True(changed);
            Assert.NotNull(stored);
            Assert.Equal(VacationRequestStatuses.Rejected, stored!.Status);
            Assert.Equal("ApprovedVacationWasDeleted", stored.DecisionNotes);
            Assert.Equal(decidedAt, stored.DecidedAt?.ToUniversalTime());
        }
        finally
        {
            DeleteIfInserted(repo, request);
        }
    }

    [Fact]
    public void RejectedVacationRequest_PersistsDecisionMetadata()
    {
        using var repo = new PunchRepository();
        var request = NewRequest(UniqueEmployeeId(), new DateTime(2026, 8, 14), new DateTime(2026, 8, 15));
        repo.AddVacationRequest(request);
        var decidedAt = new DateTime(2026, 8, 7, 11, 30, 0, DateTimeKind.Utc);

        try
        {
            request.Status = VacationRequestStatuses.Rejected;
            request.DecisionNotes = "Overlaps with staffing plan";
            request.DecidedAt = decidedAt;
            request.DecidedByUserId = "manager-user";
            repo.UpdateVacationRequest(request);

            var stored = repo.GetVacationRequestById(request.Id);

            Assert.NotNull(stored);
            Assert.Equal(VacationRequestStatuses.Rejected, stored!.Status);
            Assert.Equal("Overlaps with staffing plan", stored.DecisionNotes);
            Assert.Equal(decidedAt, stored.DecidedAt?.ToUniversalTime());
            Assert.Equal("manager-user", stored.DecidedByUserId);
            Assert.NotNull(stored.UpdatedAt);
        }
        finally
        {
            DeleteIfInserted(repo, request);
        }
    }

    [Fact]
    public void GetVacationRequestsInRange_ReturnsRequestsOverlappingRange()
    {
        using var repo = new PunchRepository();
        var employeeId = UniqueEmployeeId();
        var before = NewRequest(employeeId, new DateTime(2026, 7, 1), new DateTime(2026, 7, 5));
        var overlapsStart = NewRequest(employeeId, new DateTime(2026, 7, 30), new DateTime(2026, 8, 2));
        var inside = NewRequest(employeeId, new DateTime(2026, 8, 10), new DateTime(2026, 8, 12));
        var overlapsEnd = NewRequest(employeeId, new DateTime(2026, 8, 31), new DateTime(2026, 9, 2));
        var after = NewRequest(employeeId, new DateTime(2026, 9, 3), new DateTime(2026, 9, 5));
        var inserted = new[] { before, overlapsStart, inside, overlapsEnd, after };

        foreach (var request in inserted)
            repo.AddVacationRequest(request);

        try
        {
            var rows = repo.GetVacationRequestsInRange(new DateTime(2026, 8, 1), new DateTime(2026, 8, 31))
                .Where(r => r.EmployeeId == employeeId)
                .OrderBy(r => r.StartDate)
                .ToList();

            Assert.Equal(3, rows.Count);
            Assert.Equal(overlapsStart.Id, rows[0].Id);
            Assert.Equal(inside.Id, rows[1].Id);
            Assert.Equal(overlapsEnd.Id, rows[2].Id);
        }
        finally
        {
            foreach (var request in inserted)
                DeleteIfInserted(repo, request);
        }
    }

    private static VacationRequest NewRequest(int employeeId, DateTime startDate, DateTime endDate)
    {
        return new VacationRequest
        {
            EmployeeId = employeeId,
            VacationTypeId = 1,
            StartDate = startDate,
            EndDate = endDate,
            VacationDays = 3,
            Notes = "Family trip",
            Status = VacationRequestStatuses.Pending,
            CreatedAt = DateTime.UtcNow
        };
    }

    private static int UniqueEmployeeId()
    {
        return Random.Shared.Next(2_000_001, 3_000_000);
    }

    private static void DeleteIfInserted(PunchRepository repo, VacationRequest request)
    {
        if (request.Id != 0)
            repo.DeleteVacationRequest(request.Id);
    }
}
