using System;

namespace PunchServerMVC.Models
{
    public class AdministrationSettings
    {
        public int Id { get; set; } = 1;
        public bool AutoPunchOutEnabled { get; set; }
        public TimeSpan? AutoPunchOutTimeCheck { get; set; }
        public DateTime? LastAutoPunchOutRunAt { get; set; }
        public TimeSpan? LastAutoPunchOutRunTimeCheck { get; set; }
        public TimeSpan? DailyBackupTimeCheck { get; set; }
        public DateTime? LastDatabaseBackupRunAt { get; set; }
        public TimeSpan? LastDatabaseBackupTimeCheck { get; set; }
        public int CalendarPunchGraceMinutes { get; set; } = 15;
        public int MissingInLookbackMinutes { get; set; } = 120;
        public bool HidePunchImages { get; set; }
        public bool HideProfilePictures { get; set; }
        public bool EmployeeValidationTaxPayerPublicInfoEnabled { get; set; } = true;
        public bool EmployeeValidationWaybillEnabled { get; set; }
        public string? EmployeeValidationWaybillServiceUser { get; set; }
        public string? EmployeeValidationWaybillServicePassword { get; set; }
        public string? KioskIdleNote { get; set; }
        public string? KioskIdleSubText { get; set; }
        public string? KioskIdleNoteImageUrl { get; set; }
        public string KioskBackgroundColor { get; set; } = "#1c1c1c";
        public string KioskTextColor { get; set; } = "#ffffff";
        public string KioskSubTextColor { get; set; } = "#c1c1c1";
        public string KioskIdleNoteFontFamily { get; set; } = "Default";
        public int KioskIdleNoteFontSize { get; set; } = 34;
        public string KioskIdleNoteTextStyle { get; set; } = "Bold";
        public string KioskIdleSubTextFontFamily { get; set; } = "Default";
        public int KioskIdleSubTextFontSize { get; set; } = 14;
        public string KioskIdleSubTextTextStyle { get; set; } = "None";
        public bool KioskOfflineMailNotificationEnabled { get; set; }
        public int KioskOfflineThresholdMinutes { get; set; } = 5;
        public string? KioskOfflineNotificationRecipientEmployeeIds { get; set; }
        public string? SmtpHost { get; set; }
        public int SmtpPort { get; set; } = 587;
        public bool SmtpEnableSsl { get; set; } = true;
        public string? SmtpUsername { get; set; }
        public string? SmtpPassword { get; set; }
        public string? SmtpFromEmail { get; set; }
        public string? SmtpFromName { get; set; }
        public bool KioskOfflineTelegramNotificationEnabled { get; set; }
        public bool SystemAlertEmailNotificationEnabled { get; set; }
        public bool SystemAlertTelegramNotificationEnabled { get; set; }
        public bool BackupOverdueNotificationEnabled { get; set; }
        public bool DiskLowNotificationEnabled { get; set; }
        public int DiskLowThresholdGb { get; set; } = 10;
        public int SystemAlertRepeatHours { get; set; } = 6;
        public DateTime? LastBackupOverdueAlertAt { get; set; }
        public DateTime? LastDiskLowAlertAt { get; set; }
        public bool TelegramBotCommandsEnabled { get; set; }
        public long TelegramLastUpdateId { get; set; }
        public string? TelegramBotToken { get; set; }
        public string? TelegramChatIds { get; set; }
        public bool OneCExchangeEnabled { get; set; }
        public bool OneCNightlyResync { get; set; }
        public string? OneCBaseUrl { get; set; }
        public int OneCSyncIntervalMinutes { get; set; } = 15;
        public string? OneCPhotoBaseUrl { get; set; }
    }
}
