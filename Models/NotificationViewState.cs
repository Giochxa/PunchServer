using System;

namespace PunchServerMVC.Models
{
    public class NotificationViewState
    {
        public int Id { get; set; }
        public string UserId { get; set; } = string.Empty;
        public string Scope { get; set; } = string.Empty;
        public string Signature { get; set; } = string.Empty;
        public DateTime ViewedAtUtc { get; set; } = DateTime.UtcNow;
    }
}
