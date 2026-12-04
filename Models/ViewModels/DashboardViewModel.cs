using System;
using System.Collections.Generic;

namespace PunchServerMVC.Models.ViewModels
{
    public class DashboardViewModel
    {
        public DateTime Today { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }
        public string CurrentMonthLabel { get; set; } = string.Empty;
        public bool CanGoNextMonth { get; set; }
        public TimeSpan? DailyBackupTimeCheck { get; set; }
        public DateTime? LastDatabaseBackupRunAt { get; set; }
        public TimeSpan? LastDatabaseBackupTimeCheck { get; set; }
        public bool ShowKioskStatus { get; set; }
        public int KioskOnlineCount { get; set; }
        public int KioskDelayedCount { get; set; }
        public int KioskOfflineCount { get; set; }
        public DashboardWebPunchStatusViewModel? WebPunchStatus { get; set; }
        public List<DashboardPieWidgetViewModel> PersonalWidgets { get; set; } = new();
        public List<DashboardWidgetViewModel> Widgets { get; set; } = new();
    }

    public class DashboardWebPunchStatusViewModel
    {
        public bool IsAvailable { get; set; }
        public string? UnavailableReason { get; set; }
        public int? EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public bool IsIn { get; set; }
        public DateTime? LastPunchAt { get; set; }
        public string LastPunchType { get; set; } = string.Empty;
        public DateTime? ShiftStart { get; set; }
        public DateTime? ShiftEnd { get; set; }
        public double ShiftProgressPercent { get; set; }
        public string NextPunchType { get; set; } = "In";
    }

    public class DashboardWidgetViewModel
    {
        public string Key { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string PeriodLabel { get; set; } = string.Empty;
        public int Count { get; set; }
        public bool IsError { get; set; }
        public bool IsPositive { get; set; }
        public string ActionUrl { get; set; } = string.Empty;
        public string? Subtitle { get; set; }
        public string? SecondaryInfo { get; set; }
        public int AlertCount { get; set; }
        public string? AlertLabel { get; set; }
    }

    public class DashboardPieWidgetViewModel
    {
        public string Key { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string PeriodLabel { get; set; } = string.Empty;
        public string ActionUrl { get; set; } = string.Empty;
        public string CenterText { get; set; } = string.Empty;
        public string CenterSubText { get; set; } = string.Empty;
        public string ConicGradient { get; set; } = string.Empty;
        public List<DashboardPieSegmentViewModel> Segments { get; set; } = new();
    }

    public class DashboardPieSegmentViewModel
    {
        public string Label { get; set; } = string.Empty;
        public double Value { get; set; }
        public string Color { get; set; } = string.Empty;
        public string? DisplayValue { get; set; }
    }

    public class DashboardDetailViewModel
    {
        public string WidgetKey { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Subtitle { get; set; } = string.Empty;
        public bool IsError { get; set; }
        public int Count { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }
        public DateTime? FilterFrom { get; set; }
        public DateTime? FilterTo { get; set; }
        public string? HeaderActionUrl { get; set; }
        public string HeaderActionText { get; set; } = "Open";
        public List<string> Columns { get; set; } = new();
        public List<DashboardDetailRowViewModel> Rows { get; set; } = new();
        public List<DashboardDetailTableViewModel> ExtraTables { get; set; } = new();
    }

    public class DashboardDetailTableViewModel
    {
        public string Title { get; set; } = string.Empty;
        public string Subtitle { get; set; } = string.Empty;
        public List<string> Columns { get; set; } = new();
        public List<DashboardDetailRowViewModel> Rows { get; set; } = new();
    }

    public class DashboardDetailRowViewModel
    {
        public string PrimaryText { get; set; } = string.Empty;
        public string SecondaryText { get; set; } = string.Empty;
        public string TertiaryText { get; set; } = string.Empty;
        public string QuaternaryText { get; set; } = string.Empty;
        public string? ActionUrl { get; set; }
        public string ActionText { get; set; } = "Open";
        public string? RequestKey { get; set; }
        public int? EmployeeId { get; set; }
        public int? PendingRequestId { get; set; }
        public string? RequestStatus { get; set; }
    }

    public class DashboardVacationRequestRowViewModel
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public int VacationTypeId { get; set; }
        public string VacationTypeName { get; set; } = string.Empty;
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public int VacationDays { get; set; }
        public string Notes { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string DecisionNotes { get; set; } = string.Empty;
    }

    public class DashboardMissingPunchRequestRowViewModel
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string PunchType { get; set; } = string.Empty;
        public DateTime RequestedTimestamp { get; set; }
        public string Reason { get; set; } = string.Empty;
        public string Notes { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string DecisionNotes { get; set; } = string.Empty;
        public bool CanDecide { get; set; }
    }
}
