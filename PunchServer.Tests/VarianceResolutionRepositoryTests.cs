using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Services;

namespace PunchServer.Tests;

[Collection(LiteDbRepositoryTestCollection.Name)]
public class VarianceResolutionRepositoryTests
{
    [Fact]
    public void HourAdjustmentResolution_CanPersistAdjustmentAndResolutionTogether()
    {
        using var repo = new PunchRepository();
        var employeeId = UniqueEmployeeId();
        var date = new DateTime(2026, 8, 7);
        var adjustment = NewAdjustment(employeeId, date);
        var resolution = NewResolution(employeeId, date, "Out", "HourAdjustment");

        repo.AddHourAdjustment(adjustment);
        repo.AddVarianceResolution(resolution);

        try
        {
            var storedAdjustment = repo.GetHourAdjustment(employeeId, date);
            var storedResolution = repo.GetVarianceResolution(employeeId, date, "Out");

            Assert.NotNull(storedAdjustment);
            Assert.NotNull(storedResolution);
            Assert.Equal(3, storedAdjustment!.LateComingHours);
            Assert.Equal("HourAdjustment", storedResolution!.Status);
        }
        finally
        {
            DeleteIfInserted(repo, adjustment, resolution);
        }
    }

    [Fact]
    public void DeleteHourAdjustmentWorkflow_RemovesAdjustmentAndHourAdjustmentResolution()
    {
        using var repo = new PunchRepository();
        var employeeId = UniqueEmployeeId();
        var date = new DateTime(2026, 8, 7);
        var adjustment = NewAdjustment(employeeId, date);
        var resolution = NewResolution(employeeId, date, "Out", "HourAdjustment");
        repo.AddHourAdjustment(adjustment);
        repo.AddVarianceResolution(resolution);

        repo.DeleteHourAdjustment(adjustment.Id);
        var existingResolution = repo.GetVarianceResolution(employeeId, date, "Out");
        if (existingResolution != null &&
            string.Equals(existingResolution.Status, "HourAdjustment", StringComparison.OrdinalIgnoreCase))
        {
            repo.DeleteVarianceResolution(existingResolution.Id);
        }

        Assert.Null(repo.GetHourAdjustment(employeeId, date));
        Assert.Null(repo.GetVarianceResolution(employeeId, date, "Out"));
    }

    [Fact]
    public void MarkOkResolution_PersistsWithoutCreatingHourAdjustment()
    {
        using var repo = new PunchRepository();
        var employeeId = UniqueEmployeeId();
        var date = new DateTime(2026, 8, 8);
        var resolution = NewResolution(employeeId, date, "In", "Ok");
        resolution.Note = "Manager reviewed";

        repo.AddVarianceResolution(resolution);

        try
        {
            var storedResolution = repo.GetVarianceResolution(employeeId, date, "In");

            Assert.NotNull(storedResolution);
            Assert.Equal("Ok", storedResolution!.Status);
            Assert.Equal("Manager reviewed", storedResolution.Note);
            Assert.Null(repo.GetHourAdjustment(employeeId, date));
        }
        finally
        {
            DeleteIfInserted(repo, null, resolution);
        }
    }

    [Fact]
    public void VarianceRules_PreventOkAndHourAdjustmentOnSameCell()
    {
        var date = new DateTime(2026, 8, 8);
        var adjustment = NewAdjustment(10, date);
        var okResolution = NewResolution(10, date, "Out", "Ok");
        var adjustedResolution = NewResolution(10, date, "Out", "HourAdjustment");

        Assert.False(VarianceCalculator.CanMarkOk(adjustment, null));
        Assert.False(VarianceCalculator.CanMarkOk(null, adjustedResolution));
        Assert.False(VarianceCalculator.CanSaveHourAdjustment(okResolution));
    }

    private static HourAdjustment NewAdjustment(int employeeId, DateTime date)
    {
        return new HourAdjustment
        {
            EmployeeId = employeeId,
            Date = date,
            LateComingHours = 3,
            CreatedAt = DateTime.UtcNow
        };
    }

    private static VarianceResolution NewResolution(int employeeId, DateTime date, string punchType, string status)
    {
        return new VarianceResolution
        {
            EmployeeId = employeeId,
            Date = date,
            PunchType = punchType,
            Status = status,
            CreatedAt = DateTime.UtcNow
        };
    }

    private static int UniqueEmployeeId()
    {
        return Random.Shared.Next(2_000_001, 3_000_000);
    }

    private static void DeleteIfInserted(PunchRepository repo, HourAdjustment? adjustment, VarianceResolution? resolution)
    {
        if (adjustment?.Id > 0)
            repo.DeleteHourAdjustment(adjustment.Id);
        if (resolution?.Id > 0)
            repo.DeleteVarianceResolution(resolution.Id);
    }
}
