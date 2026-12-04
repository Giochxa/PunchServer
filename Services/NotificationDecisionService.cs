using PunchServerMVC.Models;
using System;

namespace PunchServerMVC.Services
{
    public enum KioskConnectionStatus
    {
        Inactive,
        Online,
        Delayed,
        Offline
    }

    public static class NotificationDecisionService
    {
        public static readonly TimeSpan BackupOverdueGracePeriod = TimeSpan.FromMinutes(5);

        public static KioskConnectionStatus GetKioskConnectionStatus(
            KioskDevice device,
            AdministrationSettings settings,
            DateTime nowUtc)
        {
            if (!device.IsActive)
                return KioskConnectionStatus.Inactive;

            var offlineThresholdMinutes = Math.Max(1, settings.KioskOfflineThresholdMinutes);
            var delayedThresholdMinutes = Math.Min(2, offlineThresholdMinutes);
            var age = nowUtc - KioskMailSender.GetLastSeenUtc(device.LastSeenAtUtc);

            if (age.TotalMinutes <= delayedThresholdMinutes)
                return KioskConnectionStatus.Online;

            return age.TotalMinutes <= offlineThresholdMinutes
                ? KioskConnectionStatus.Delayed
                : KioskConnectionStatus.Offline;
        }

        public static bool ShouldSendKioskOfflineNotification(
            KioskDevice device,
            AdministrationSettings settings,
            DateTime nowUtc)
        {
            return GetKioskConnectionStatus(device, settings, nowUtc) == KioskConnectionStatus.Offline &&
                   !device.OfflineNotificationActive;
        }

        public static bool ShouldSendKioskBackOnlineNotification(
            KioskDevice device,
            AdministrationSettings settings,
            DateTime nowUtc)
        {
            return device.OfflineNotificationActive &&
                   GetKioskConnectionStatus(device, settings, nowUtc) != KioskConnectionStatus.Offline;
        }

        public static bool BackupIsOverdue(AdministrationSettings settings, DateTime nowLocal)
        {
            if (!settings.DailyBackupTimeCheck.HasValue)
                return false;

            var overdueAfter = settings.DailyBackupTimeCheck.Value + BackupOverdueGracePeriod;
            if (nowLocal.TimeOfDay < overdueAfter)
                return false;

            if (!settings.LastDatabaseBackupRunAt.HasValue)
                return true;

            return settings.LastDatabaseBackupRunAt.Value.Date != nowLocal.Date ||
                   !settings.LastDatabaseBackupTimeCheck.HasValue ||
                   settings.LastDatabaseBackupTimeCheck.Value < settings.DailyBackupTimeCheck.Value;
        }

        public static bool CanSendRepeatedAlert(DateTime? lastAlertAt, AdministrationSettings settings, DateTime nowLocal)
        {
            if (!lastAlertAt.HasValue)
                return true;

            var repeatHours = Math.Max(1, settings.SystemAlertRepeatHours);
            return nowLocal - lastAlertAt.Value >= TimeSpan.FromHours(repeatHours);
        }
    }
}
