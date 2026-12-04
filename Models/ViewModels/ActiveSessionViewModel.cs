using System;

namespace PunchServerMVC.Models.ViewModels
{
    public class ActiveSessionViewModel
    {
        public string SessionId { get; set; } = string.Empty;
        public string UserId { get; set; } = string.Empty;
        public string UserName { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public DateTime LoginTime { get; set; }
        public DateTime LastSeen { get; set; }
        public string Status { get; set; } = string.Empty;
        public string? IpAddress { get; set; }
        public string? UserAgent { get; set; }
        public string? DeviceDisplay { get; set; }
        public bool IsCurrentSession { get; set; }
    }
}
