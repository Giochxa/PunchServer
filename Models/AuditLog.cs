using System;

namespace PunchServerMVC.Models
{
    public class AuditLog
    {
        public int Id { get; set; }
        public DateTime TimestampUtc { get; set; }
        public string ActorUserId { get; set; } = string.Empty;
        public string ActorName { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty;
        public string TargetUserId { get; set; } = string.Empty;
        public string TargetName { get; set; } = string.Empty;
        public string Details { get; set; } = string.Empty;
        public string? IpAddress { get; set; }
        public string? HostName { get; set; }
    }
}
