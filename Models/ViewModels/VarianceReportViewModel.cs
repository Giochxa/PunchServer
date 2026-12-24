using System;
using System.Collections.Generic;

namespace PunchServerMVC.Models.ViewModels
{
    public class VarianceReportViewModel
    {
        public string MonthValue { get; set; } = string.Empty;
        public int ThresholdMinutes { get; set; } = 30;
        public string DisplayMode { get; set; } = "threshold";
        public string ResolutionFilter { get; set; } = "all";
        public string? PayType { get; set; }
        public int? OrganisationId { get; set; }
        public int[] DepartmentIds { get; set; } = Array.Empty<int>();
        public int[] SubDepartmentIds { get; set; } = Array.Empty<int>();
        public int? EmployeeId { get; set; }
        public List<Organisation> Organisations { get; set; } = new();
        public List<Department> Departments { get; set; } = new();
        public List<SubDepartment> SubDepartments { get; set; } = new();
        public List<Employee> Employees { get; set; } = new();
        public List<DateTime> Days { get; set; } = new();
        public List<VarianceReportRow> Rows { get; set; } = new();
    }

    public class VarianceReportRow
    {
        public int RowNumber { get; set; }
        public int EmployeeId { get; set; }
        public string DepartmentName { get; set; } = string.Empty;
        public string EmployeeName { get; set; } = string.Empty;
        public List<VarianceReportDay> Days { get; set; } = new();
    }

    public class VarianceReportDay
    {
        public bool HasDayAdjustment { get; set; }
        public DateTime Date { get; set; }
        public VarianceReportCell PunchIn { get; set; } = new();
        public VarianceReportCell PunchOut { get; set; } = new();
    }

    public class VarianceReportCell
    {
        public int EmployeeId { get; set; }
        public DateTime Date { get; set; }
        public string PunchType { get; set; } = string.Empty;
        public DateTime? PunchTime { get; set; }
        public int? DifferenceMinutes { get; set; }
        public int? RawDifferenceMinutes { get; set; }
        public int? AppliedAdjustmentHours { get; set; }
        public DateTime? AppliedAdjustmentDate { get; set; }
        public string? AppliedAdjustmentType { get; set; }
        public string? AppliedAdjustmentNote { get; set; }
        public string SuggestedAdjustmentType { get; set; } = "Overtime";
        public int? SuggestedAdjustmentHours { get; set; }
        public bool ExceedsThreshold { get; set; }
        public string ResolutionStatus { get; set; } = string.Empty;
        public string ResolutionNote { get; set; } = string.Empty;
        public bool IsOk => string.Equals(ResolutionStatus, "Ok", StringComparison.OrdinalIgnoreCase);
        public bool HasResolution => !string.IsNullOrWhiteSpace(ResolutionStatus);
    }
}
