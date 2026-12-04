using PunchServerMVC.Models;
using PunchServerMVC.Services;

namespace PunchServer.Tests;

public class NotificationDecisionServiceTests
{
    [Fact]
    public void GetKioskConnectionStatus_ReturnsInactive_WhenDeviceIsInactive()
    {
        var now = new DateTime(2026, 8, 5, 12, 0, 0, DateTimeKind.Utc);
        var device = new KioskDevice
        {
            IsActive = false,
            LastSeenAtUtc = now.AddHours(-1)
        };

        var status = NotificationDecisionService.GetKioskConnectionStatus(device, Settings(thresholdMinutes: 5), now);

        Assert.Equal(KioskConnectionStatus.Inactive, status);
    }

    [Theory]
    [InlineData(1, KioskConnectionStatus.Online)]
    [InlineData(2, KioskConnectionStatus.Online)]
    [InlineData(3, KioskConnectionStatus.Delayed)]
    [InlineData(5, KioskConnectionStatus.Delayed)]
    [InlineData(6, KioskConnectionStatus.Offline)]
    public void GetKioskConnectionStatus_UsesOnlineDelayedAndOfflineThresholds(
        int minutesSinceLastSeen,
        KioskConnectionStatus expected)
    {
        var now = new DateTime(2026, 8, 5, 12, 0, 0, DateTimeKind.Utc);
        var device = new KioskDevice
        {
            IsActive = true,
            LastSeenAtUtc = now.AddMinutes(-minutesSinceLastSeen)
        };

        var status = NotificationDecisionService.GetKioskConnectionStatus(device, Settings(thresholdMinutes: 5), now);

        Assert.Equal(expected, status);
    }

    [Fact]
    public void ShouldSendKioskOfflineNotification_SendsOnlyWhenOfflineAndNotAlreadyActive()
    {
        var now = new DateTime(2026, 8, 5, 12, 0, 0, DateTimeKind.Utc);
        var settings = Settings(thresholdMinutes: 5);
        var device = new KioskDevice
        {
            IsActive = true,
            LastSeenAtUtc = now.AddMinutes(-6)
        };

        Assert.True(NotificationDecisionService.ShouldSendKioskOfflineNotification(device, settings, now));

        device.OfflineNotificationActive = true;

        Assert.False(NotificationDecisionService.ShouldSendKioskOfflineNotification(device, settings, now));
    }

    [Fact]
    public void ShouldSendKioskBackOnlineNotification_SendsWhenPreviouslyOfflineAndNowDelayedOrOnline()
    {
        var now = new DateTime(2026, 8, 5, 12, 0, 0, DateTimeKind.Utc);
        var settings = Settings(thresholdMinutes: 5);
        var device = new KioskDevice
        {
            IsActive = true,
            OfflineNotificationActive = true,
            LastSeenAtUtc = now.AddMinutes(-4)
        };

        Assert.True(NotificationDecisionService.ShouldSendKioskBackOnlineNotification(device, settings, now));

        device.LastSeenAtUtc = now.AddMinutes(-6);

        Assert.False(NotificationDecisionService.ShouldSendKioskBackOnlineNotification(device, settings, now));
    }

    [Fact]
    public void BackupIsOverdue_WaitsForConfiguredTimePlusFiveMinuteGrace()
    {
        var settings = new AdministrationSettings
        {
            DailyBackupTimeCheck = new TimeSpan(23, 45, 0),
            LastDatabaseBackupRunAt = new DateTime(2026, 8, 4, 23, 45, 0),
            LastDatabaseBackupTimeCheck = new TimeSpan(23, 45, 0)
        };

        Assert.False(NotificationDecisionService.BackupIsOverdue(settings, new DateTime(2026, 8, 5, 23, 49, 59)));
        Assert.True(NotificationDecisionService.BackupIsOverdue(settings, new DateTime(2026, 8, 5, 23, 50, 0)));
    }

    [Fact]
    public void BackupIsOverdue_ReturnsFalse_WhenBackupRanTodayAtOrAfterConfiguredTime()
    {
        var settings = new AdministrationSettings
        {
            DailyBackupTimeCheck = new TimeSpan(23, 45, 0),
            LastDatabaseBackupRunAt = new DateTime(2026, 8, 5, 23, 51, 0),
            LastDatabaseBackupTimeCheck = new TimeSpan(23, 51, 0)
        };

        var overdue = NotificationDecisionService.BackupIsOverdue(settings, new DateTime(2026, 8, 5, 23, 55, 0));

        Assert.False(overdue);
    }

    [Fact]
    public void BackupIsOverdue_ReturnsFalse_WhenBackupCheckTimeIsNotConfigured()
    {
        var settings = new AdministrationSettings
        {
            LastDatabaseBackupRunAt = new DateTime(2026, 8, 5, 23, 51, 0)
        };

        var overdue = NotificationDecisionService.BackupIsOverdue(settings, new DateTime(2026, 8, 5, 23, 55, 0));

        Assert.False(overdue);
    }

    [Fact]
    public void BackupIsOverdue_ReturnsTrueAfterGrace_WhenBackupNeverRan()
    {
        var settings = new AdministrationSettings
        {
            DailyBackupTimeCheck = new TimeSpan(23, 45, 0)
        };

        var overdue = NotificationDecisionService.BackupIsOverdue(settings, new DateTime(2026, 8, 5, 23, 50, 0));

        Assert.True(overdue);
    }

    [Fact]
    public void BackupIsOverdue_ReturnsTrue_WhenLastBackupTimeIsBeforeConfiguredTimeToday()
    {
        var settings = new AdministrationSettings
        {
            DailyBackupTimeCheck = new TimeSpan(23, 45, 0),
            LastDatabaseBackupRunAt = new DateTime(2026, 8, 5, 23, 30, 0),
            LastDatabaseBackupTimeCheck = new TimeSpan(23, 30, 0)
        };

        var overdue = NotificationDecisionService.BackupIsOverdue(settings, new DateTime(2026, 8, 5, 23, 50, 0));

        Assert.True(overdue);
    }

    [Fact]
    public void CanSendRepeatedAlert_UsesConfiguredRepeatHours()
    {
        var settings = new AdministrationSettings { SystemAlertRepeatHours = 6 };
        var now = new DateTime(2026, 8, 5, 12, 0, 0);

        Assert.False(NotificationDecisionService.CanSendRepeatedAlert(now.AddHours(-5).AddMinutes(-59), settings, now));
        Assert.True(NotificationDecisionService.CanSendRepeatedAlert(now.AddHours(-6), settings, now));
    }

    [Fact]
    public void CanSendRepeatedAlert_ReturnsTrue_WhenAlertWasNeverSent()
    {
        var settings = new AdministrationSettings { SystemAlertRepeatHours = 6 };
        var now = new DateTime(2026, 8, 5, 12, 0, 0);

        Assert.True(NotificationDecisionService.CanSendRepeatedAlert(null, settings, now));
    }

    private static AdministrationSettings Settings(int thresholdMinutes)
    {
        return new AdministrationSettings
        {
            KioskOfflineThresholdMinutes = thresholdMinutes
        };
    }
}
