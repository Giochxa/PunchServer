using System;
using System.Collections.Generic;
using System.Linq;
using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services;

internal sealed class VacationReportCalculator
{
    private readonly DateTime from, to;
    private readonly List<Department> departments;
    private readonly Dictionary<int, Department> departmentsById;
    private readonly Dictionary<int, VacationType> vacationTypesById;
    private readonly List<Holiday> holidays;
    private readonly ILookup<int, Vacation> vacations;

    public VacationReportCalculator(IRepository repo, IEnumerable<Department> departments, DateTime start, DateTime end)
    {
        from = start.Date;
        to = end.Date;
        this.departments = departments.ToList();
        departmentsById = this.departments.ToDictionary(d => d.Id);
        vacationTypesById = repo.GetVacationTypes().ToDictionary(v => v.Id);
        holidays = repo.GetHolidaysInRange(from, to).ToList();
        vacations = repo.GetVacations().Where(v => v.IsActive && v.StartDate.Date <= to && v.EndDate.Date >= from)
            .ToLookup(v => v.EmployeeId);
    }

    public (int Used, int Limit, int Remaining) Calculate(Employee employee)
    {
        var usedDays = vacations[employee.Id]
            .Where(v => !vacationTypesById.TryGetValue(v.VacationTypeId, out var type) || !type.DoesNotCountAsUsedVacations)
            .Select(v =>
            {
                var overlapStart = v.StartDate.Date < from ? from : v.StartDate.Date;
                var overlapEnd = v.EndDate.Date > to ? to : v.EndDate.Date;
                if (overlapEnd < overlapStart)
                    return 0;

                if (v.VacationDays.HasValue && overlapStart == v.StartDate.Date && overlapEnd == v.EndDate.Date)
                    return v.VacationDays.Value;

                return VacationDayCalculator.CalculateVacationDays(
                    employee,
                    departments,
                    holidays,
                    overlapStart,
                    overlapEnd);
            })
            .Sum();

        var employmentStartYear = employee.EmploymentStartDate?.Year;
        var remainingVacationsFromYear = employee.RemainingVacationsFrom?.Year;
        var baseAnnualLimit =
            employee.VacationsPerYear ??
            (employee.DepartmentId.HasValue && departmentsById.TryGetValue(employee.DepartmentId.Value, out var department)
                ? department.VacationsPerYear
                : null) ??
            24;

        var useOpeningBalance = remainingVacationsFromYear == from.Year || employmentStartYear == from.Year;
        var annualLimit = useOpeningBalance ? employee.RemainingVacations ?? baseAnnualLimit : baseAnnualLimit;
        return (usedDays, annualLimit, Math.Max(annualLimit - usedDays, 0));
    }
}
