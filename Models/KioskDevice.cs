using System;

namespace PunchServerMVC.Models
{
    public class KioskDevice
    {
        public int Id { get; set; }
        public string DeviceId { get; set; } = string.Empty;
        public string DeviceName { get; set; } = string.Empty;
        public string? DisplayNameOverride { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime LastSeenAtUtc { get; set; }
        public string LastIpAddress { get; set; } = string.Empty;
        public string UserAgent { get; set; } = string.Empty;
        public string AppVersion { get; set; } = string.Empty;
        public string CurrentPage { get; set; } = string.Empty;
        public string LastError { get; set; } = string.Empty;
        public bool OfflineNotificationActive { get; set; }
        public DateTime? LastOfflineNotificationSentAtUtc { get; set; }
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAtUtc { get; set; }
    }
}
