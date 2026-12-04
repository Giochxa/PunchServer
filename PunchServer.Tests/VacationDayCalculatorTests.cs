using PunchServerMVC.Models;
using PunchServerMVC.Services;

namespace PunchServer.Tests;

public class VacationDayCalculatorTests
{
    [Fact]
    public void CalculateVacationDays_OneDayVacationAlwaysCountsAsOne_EvenOnNonWorkingDayOrHoliday()
    {
        var employee = EmployeeWithDepartment(1);
        var departments = new[] { Department(1, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday) };
        var holidays = new[] { new Holiday { Date = new DateTime(2026, 8, 2), Name = "Holiday" } };

        var days = VacationDayCalculator.CalculateVacationDays(
            employee,
            departments,
            holidays,
            new DateTime(2026, 8, 2),
            new DateTime(2026, 8, 2));

        Assert.Equal(1, days);
    }

    [Fact]
    public void CalculateVacationDays_UsesEmployeeWorkingDaysOverrideBeforeDepartment()
    {
        var employee = EmployeeWithDepartment(1);
        employee.WorkingDaysOverride = VacationDayCalculator.SerializeWorkingDays(new[] { DayOfWeek.Tuesday, DayOfWeek.Wednesday });
        var departments = new[] { Department(1, DayOfWeek.Monday, DayOfWeek.Friday) };

        var days = VacationDayCalculator.CalculateVacationDays(
            employee,
            departments,
            Array.Empty<Holiday>(),
            new DateTime(2026, 6, 1),
            new DateTime(2026, 6, 7));

        Assert.Equal(2, days);
    }

    [Fact]
    public void CalculateVacationDays_UsesDepartmentWorkingDays_WhenEmployeeHasNoOverride()
    {
        var employee = EmployeeWithDepartment(1);
        var departments = new[] { Department(1, DayOfWeek.Tuesday, DayOfWeek.Saturday) };

        var days = VacationDayCalculator.CalculateVacationDays(
            employee,
            departments,
            Array.Empty<Holiday>(),
            new DateTime(2026, 6, 1),
            new DateTime(2026, 6, 7));

        Assert.Equal(2, days);
    }

    [Fact]
    public void CalculateVacationDays_ExcludesHolidaysInsideMultiDayRange()
    {
        var employee = EmployeeWithDepartment(1);
        var departments = new[] { Department(1, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday) };
        var holidays = new[] { new Holiday { Date = new DateTime(2026, 6, 3), Name = "Holiday" } };

        var days = VacationDayCalculator.CalculateVacationDays(
            employee,
            departments,
            holidays,
            new DateTime(2026, 6, 1),
            new DateTime(2026, 6, 5));

        Assert.Equal(4, days);
    }

    [Fact]
    public void GetVacationExportDates_ReturnsCountedWorkingDaysFirstLimitedByVacationDays()
    {
        var employee = EmployeeWithDepartment(1);
        var departments = new[] { Department(1, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday) };

        var dates = VacationDayCalculator.GetVacationExportDates(
            employee,
            departments,
            Array.Empty<Holiday>(),
            new DateTime(2026, 6, 1),
            new DateTime(2026, 6, 6),
            vacationDays: 5);

        Assert.Equal(new[]
        {
            new DateTime(2026, 6, 2),
            new DateTime(2026, 6, 3),
            new DateTime(2026, 6, 4),
            new DateTime(2026, 6, 5),
            new DateTime(2026, 6, 6)
        }, dates);
    }

    private static Employee EmployeeWithDepartment(int departmentId)
    {
        return new Employee { Id = 1, DepartmentId = departmentId, FullName = "Employee" };
    }

    private static Department Department(int id, params DayOfWeek[] workingDays)
    {
        return new Department
        {
            Id = id,
            Name = $"Department {id}",
            WorkingDays = VacationDayCalculator.SerializeWorkingDays(workingDays)
        };
    }
}
