using System;
using System.Collections.Generic;
using PunchServerMVC.Models;

namespace PunchServerMVC.Models.ViewModels
{
    public class SettingsIndexViewModel
    {
        public string ActiveTab { get; set; } = "holidays";
        public int SelectedYear { get; set; } = DateTime.Today.Year;
        public List<int> AvailableHolidayYears { get; set; } = new();
        public List<Holiday> Holidays { get; set; } = new();
        public List<VacationType> VacationTypes { get; set; } = new();
        public List<Organisation> Organisations { get; set; } = new();
        public List<Department> Departments { get; set; } = new();
        public List<SubDepartment> SubDepartments { get; set; } = new();
        public List<ScheduleTemplate> Templates { get; set; } = new();
        public List<Employee> NoteAllEmployees { get; set; } = new();
        public List<Employee> NoteEmployees { get; set; } = new();
        public string NoteSearch { get; set; } = string.Empty;
        public string NoteStatus { get; set; } = "all";
        public AdministrationSettings AdministrationSettings { get; set; } = new();
        public AutoPunchOutRunLog? LastAutoPunchOutRun { get; set; }
        public List<string> CertificateFiles { get; set; } = new();
        public List<KioskDevice> KioskDevices { get; set; } = new();
        public List<KioskDeviceNameInput> KioskDeviceNames { get; set; } = new();
        public List<KioskNotificationLog> KioskNotificationLogs { get; set; } = new();
        public List<int> KioskOfflineNotificationRecipientEmployeeIds { get; set; } = new();
        public List<TelegramChatRequest> TelegramChatRequests { get; set; } = new();
        public SystemHealthViewModel SystemHealth { get; set; } = new();
        public OneCSyncStatus OneCSyncStatus { get; set; } = new();
        public SmartSettings Smart { get; set; } = new();
        public bool OneCSyncRunning { get; set; }
        public List<OneCRejectionRow> OneCRejectedPunches { get; set; } = new();
        public List<OneCRejectionRow> OneCRejectedAdjustments { get; set; } = new();
    }

    public class OneCRejectionRow
    {
        public string Reference { get; set; } = string.Empty;
        public string EmployeeName { get; set; } = string.Empty;
        public string Details { get; set; } = string.Empty;
        public bool Deleted { get; set; }
        public string Reason { get; set; } = string.Empty;
        public string? Message { get; set; }
        public DateTime SentAt { get; set; }
    }

    public class KioskDeviceNameInput
    {
        public string DeviceId { get; set; } = string.Empty;
        public string? DisplayName { get; set; }
        public bool IsActive { get; set; } = true;
    }

    public class SystemHealthViewModel
    {
        public DateTime AppStartedAt { get; set; }
        public TimeSpan Uptime { get; set; }
        public DateTime? PreviousAppStartedAt { get; set; }
        public int AppRestartCount { get; set; }
        public List<AppStartupLog> RecentAppStartups { get; set; } = new();
        public List<AppStartupLog> Releases { get; set; } = new();
        public DateTime ServerStartedAt { get; set; }
        public TimeSpan ServerUptime { get; set; }
        public string EnvironmentName { get; set; } = string.Empty;
        public string ContentRootPath { get; set; } = string.Empty;
        public string BaseDirectory { get; set; } = string.Empty;
        public bool CurrentRequestIsHttps { get; set; }
        public bool MailConfigured { get; set; }
        public int MailRecipientCount { get; set; }
        public string MailHost { get; set; } = string.Empty;
        public int KioskOnlineCount { get; set; }
        public int KioskDelayedCount { get; set; }
        public int KioskOfflineCount { get; set; }
        public int KioskInactiveCount { get; set; }
        public DateTime? LatestKioskHeartbeatAt { get; set; }
        public DateTime? LastBackupAt { get; set; }
        public string LastBackupStatus { get; set; } = string.Empty;
        public string? LatestBackupFileName { get; set; }
        public List<SystemHealthFileItem> Files { get; set; } = new();
        public List<SystemHealthDiskItem> Disks { get; set; } = new();
    }

    public class SystemHealthFileItem
    {
        public string Name { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public bool Exists { get; set; }
        public long SizeBytes { get; set; }
        public DateTime? LastWriteTime { get; set; }
    }

    public class SystemHealthDiskItem
    {
        public string Name { get; set; } = string.Empty;
        public long TotalBytes { get; set; }
        public long FreeBytes { get; set; }
    }
}
