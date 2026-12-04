using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServer.Tests;

[Collection(LiteDbRepositoryTestCollection.Name)]
public class HourAdjustmentRepositoryTests
{
    [Fact]
    public void AddHourAdjustment_PersistsAndNormalizesDate()
    {
        using var repo = new PunchRepository();
        var employeeId = UniqueEmployeeId();
        var date = new DateTime(2026, 8, 7, 14, 30, 0);
        var adjustment = new HourAdjustment
        {
            EmployeeId = employeeId,
            Date = date,
            OvertimeHours = 2,
            Note = "Approved overtime",
            CreatedAt = DateTime.UtcNow
        };

        repo.AddHourAdjustment(adjustment);

        try
        {
            var stored = repo.GetHourAdjustment(employeeId, date.AddHours(3));

            Assert.NotNull(stored);
            Assert.NotEqual(0, stored!.Id);
            Assert.Equal(employeeId, stored.EmployeeId);
            Assert.Equal(date.Date, stored.Date);
            Assert.Equal(2, stored.OvertimeHours);
            Assert.Null(stored.LateComingHours);
            Assert.Equal("Approved overtime", stored.Note);
        }
        finally
        {
            DeleteIfInserted(repo, adjustment);
        }
    }

    [Fact]
    public void UpdateHourAdjustment_CanChangeFromOvertimeToLateComingAndPersistNote()
    {
        using var repo = new PunchRepository();
        var employeeId = UniqueEmployeeId();
        var adjustment = new HourAdjustment
        {
            EmployeeId = employeeId,
            Date = new DateTime(2026, 8, 8),
            OvertimeHours = 1,
            Note = "Initial note",
            CreatedAt = DateTime.UtcNow
        };
        repo.AddHourAdjustment(adjustment);

        try
        {
            adjustment.OvertimeHours = null;
            adjustment.LateComingHours = 4;
            adjustment.Note = "Changed to late coming";
            adjustment.UpdatedAt = DateTime.UtcNow;
            repo.UpdateHourAdjustment(adjustment);

            var stored = repo.GetHourAdjustmentById(adjustment.Id);

            Assert.NotNull(stored);
            Assert.Null(stored!.OvertimeHours);
            Assert.Equal(4, stored.LateComingHours);
            Assert.Equal("Changed to late coming", stored.Note);
            Assert.NotNull(stored.UpdatedAt);
        }
        finally
        {
            DeleteIfInserted(repo, adjustment);
        }
    }

    [Fact]
    public void DeleteHourAdjustment_RemovesAdjustment()
    {
        using var repo = new PunchRepository();
        var employeeId = UniqueEmployeeId();
        var adjustment = new HourAdjustment
        {
            EmployeeId = employeeId,
            Date = new DateTime(2026, 8, 9),
            LateComingHours = 3,
            CreatedAt = DateTime.UtcNow
        };
        repo.AddHourAdjustment(adjustment);

        repo.DeleteHourAdjustment(adjustment.Id);

        Assert.Null(repo.GetHourAdjustmentById(adjustment.Id));
        Assert.Null(repo.GetHourAdjustment(employeeId, adjustment.Date));
    }

    [Fact]
    public void GetHourAdjustmentsInRange_ReturnsOnlyAdjustmentsInsideInclusiveDateRange()
    {
        using var repo = new PunchRepository();
        var employeeId = UniqueEmployeeId();
        var before = NewAdjustment(employeeId, new DateTime(2026, 7, 31), overtime: 1);
        var firstDay = NewAdjustment(employeeId, new DateTime(2026, 8, 1), overtime: 2);
        var lastDay = NewAdjustment(employeeId, new DateTime(2026, 8, 31), lateComing: 3);
        var after = NewAdjustment(employeeId, new DateTime(2026, 9, 1), overtime: 4);
        var inserted = new[] { before, firstDay, lastDay, after };

        foreach (var adjustment in inserted)
            repo.AddHourAdjustment(adjustment);

        try
        {
            var rows = repo.GetHourAdjustmentsInRange(new DateTime(2026, 8, 1), new DateTime(2026, 8, 31))
                .Where(a => a.EmployeeId == employeeId)
                .OrderBy(a => a.Date)
                .ToList();

            Assert.Equal(2, rows.Count);
            Assert.Equal(new DateTime(2026, 8, 1), rows[0].Date);
            Assert.Equal(new DateTime(2026, 8, 31), rows[1].Date);
        }
        finally
        {
            foreach (var adjustment in inserted)
                DeleteIfInserted(repo, adjustment);
        }
    }

    [Fact]
    public void GetHourAdjustments_ReturnsPersistedNoteChanges()
    {
        using var repo = new PunchRepository();
        var employeeId = UniqueEmployeeId();
        var adjustment = new HourAdjustment
        {
            EmployeeId = employeeId,
            Date = new DateTime(2026, 8, 10),
            OvertimeHours = 1,
            Note = "Original",
            CreatedAt = DateTime.UtcNow
        };
        repo.AddHourAdjustment(adjustment);

        try
        {
            adjustment.Note = "Updated from Hour Adjustments";
            repo.UpdateHourAdjustment(adjustment);

            var stored = repo.GetHourAdjustments().Single(a => a.Id == adjustment.Id);

            Assert.Equal("Updated from Hour Adjustments", stored.Note);
        }
        finally
        {
            DeleteIfInserted(repo, adjustment);
        }
    }

    private static HourAdjustment NewAdjustment(int employeeId, DateTime date, int? overtime = null, int? lateComing = null)
    {
        return new HourAdjustment
        {
            EmployeeId = employeeId,
            Date = date,
            OvertimeHours = overtime,
            LateComingHours = lateComing,
            CreatedAt = DateTime.UtcNow
        };
    }

    private static int UniqueEmployeeId()
    {
        return Random.Shared.Next(1_000_000, 2_000_000);
    }

    private static void DeleteIfInserted(PunchRepository repo, HourAdjustment adjustment)
    {
        if (adjustment.Id != 0)
            repo.DeleteHourAdjustment(adjustment.Id);
    }
}
