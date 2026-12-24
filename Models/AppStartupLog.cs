using System;

namespace PunchServerMVC.Models
{
    public class AppStartupLog
    {
        public int Id { get; set; }
        public string? AppVersion { get; set; }
        public string? UpgradeBackup { get; set; }
        public DateTime? BuiltUtc { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime ServerStartedAt { get; set; }
        public string MachineName { get; set; } = string.Empty;
        public string EnvironmentName { get; set; } = string.Empty;
        public string BaseDirectory { get; set; } = string.Empty;
    }
}
