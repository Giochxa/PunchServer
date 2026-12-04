using System;
using System.Collections.Generic;

namespace PunchServerMVC.Models.ViewModels
{
    public class ChartsViewModel
    {
        public string MonthValue { get; set; } = string.Empty;
        public int? OrganisationId { get; set; }
        public int? DepartmentId { get; set; }
        public int? SubDepartmentId { get; set; }
        public int? EmployeeId { get; set; }
        public List<Organisation> Organisations { get; set; } = new();
        public List<Department> Departments { get; set; } = new();
        public List<SubDepartment> SubDepartments { get; set; } = new();
        public List<Employee> Employees { get; set; } = new();
        public List<string> DayLabels { get; set; } = new();
        public List<int> CurrentlyInByDay { get; set; } = new();
        public List<int> CompletedByDay { get; set; } = new();
        public List<int> AbsentByDay { get; set; } = new();
        public List<int> VacationByDay { get; set; } = new();
        public List<int> OvertimeHoursByDay { get; set; } = new();
        public List<int> LateComingHoursByDay { get; set; } = new();
        public List<int> EarlyInMinutesByDay { get; set; } = new();
        public List<int> LateInMinutesByDay { get; set; } = new();
        public List<int> EarlyOutMinutesByDay { get; set; } = new();
        public List<int> LateOutMinutesByDay { get; set; } = new();
        public List<int> VacationAbsenceDaysByDay { get; set; } = new();
        public List<int> SickLeaveAbsenceDaysByDay { get; set; } = new();
        public List<int> OtherAbsenceDaysByDay { get; set; } = new();
        public List<double> AverageArrivalVarianceByDay { get; set; } = new();
        public List<double> AverageDepartureVarianceByDay { get; set; } = new();
        public List<string> UnresolvedVarianceEmployeeLabels { get; set; } = new();
        public List<int> UnresolvedVarianceCounts { get; set; } = new();
        public List<int> AutoPunchOutRunsByDay { get; set; } = new();
        public List<int> AutoPunchOutAddedPunchesByDay { get; set; } = new();
        public List<int> ManualAddedPunchesByDay { get; set; } = new();
        public List<int> ManualEditedPunchesByDay { get; set; } = new();
        public List<string> DepartmentLabels { get; set; } = new();
        public List<double> ScheduledHoursByDepartment { get; set; } = new();
        public List<double> WorkedHoursByDepartment { get; set; } = new();
        public int TodayCurrentlyIn { get; set; }
        public int TodayCompleted { get; set; }
        public int TodayAbsent { get; set; }
        public int TodayVacation { get; set; }
        public int TodayDayOff { get; set; }
        public int UsedVacationDays { get; set; }
        public int PlannedVacationDays { get; set; }
        public int RemainingVacationDays { get; set; }
    }

    public class ScheduledWorkedDetailsViewModel
    {
        public string MonthValue { get; set; } = string.Empty;
        public int? OrganisationId { get; set; }
        public int? DepartmentId { get; set; }
        public int? SubDepartmentId { get; set; }
        public int? EmployeeId { get; set; }
        public List<ScheduledWorkedDetailRow> Rows { get; set; } = new();
    }

    public class ScheduledWorkedDetailRow
    {
        public DateTime Date { get; set; }
        public string DepartmentName { get; set; } = string.Empty;
        public string EmployeeName { get; set; } = string.Empty;
        public double ScheduledHours { get; set; }
        public DateTime? PunchIn { get; set; }
        public DateTime? PunchOut { get; set; }
        public double WorkedHours { get; set; }
        public double Difference => WorkedHours - ScheduledHours;
    }

    public class ChartDetailsViewModel
    {
        public string ChartKey { get; set; } = string.Empty;
        public string TitleKey { get; set; } = string.Empty;
        public string MonthValue { get; set; } = string.Empty;
        public int? OrganisationId { get; set; }
        public int? DepartmentId { get; set; }
        public int? SubDepartmentId { get; set; }
        public int? EmployeeId { get; set; }
        public List<string> ColumnKeys { get; set; } = new();
        public List<ChartDetailRow> Rows { get; set; } = new();
    }

    public class ChartDetailRow
    {
        public List<ChartDetailCell> Cells { get; set; } = new();
    }

    public class ChartDetailCell
    {
        public string Value { get; set; } = string.Empty;
        public bool Localize { get; set; }
        public string CssClass { get; set; } = string.Empty;
    }
}
