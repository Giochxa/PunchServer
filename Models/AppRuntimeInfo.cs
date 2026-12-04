using System;

namespace PunchServerMVC.Models
{
    public class AppRuntimeInfo
    {
        public DateTime AppStartedAt { get; init; }
        public DateTime ServerStartedAt { get; init; }
        public TimeSpan ServerUptimeAtAppStart { get; init; }
    }
}
