using System;

namespace PunchServerMVC.Models
{
    public class TelegramChatRequest
    {
        public int Id { get; set; }
        public string ChatId { get; set; } = string.Empty;
        public string ChatType { get; set; } = string.Empty;
        public string? Username { get; set; }
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public string? Title { get; set; }
        public string? LastMessage { get; set; }
        public DateTime FirstSeenAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime LastSeenAtUtc { get; set; } = DateTime.UtcNow;
        public bool IsApproved { get; set; }
        public DateTime? ApprovedAtUtc { get; set; }
    }
}
