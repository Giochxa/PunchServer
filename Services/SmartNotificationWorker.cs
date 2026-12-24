using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PunchServerMVC.Services;

public sealed class SmartNotificationWorker(IRepository repo, ILogger<SmartNotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await new SmartNotifications(repo, Send).CheckAsync(OneCExchangeService.TbilisiNow, stoppingToken); }
            catch (Exception ex) { logger.LogError(ex, "Smart notification check failed"); }
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }

    private static async Task Send(AdministrationSettings settings, string address, string message)
    {
        if (address.StartsWith("tg:"))
            await KioskTelegramSender.SendMessageToChatAsync(settings, address[3..], message);
        else
            KioskMailSender.SendCustomEmail(settings, new[] { address[5..] }, message.Split('\n')[0], message);
    }
}

public sealed class SmartNotifications(IRepository repo, Func<AdministrationSettings, string, string, Task> send)
{
    public async Task CheckAsync(DateTime now, CancellationToken token = default)
    {
        var config = repo.GetSmartSettings();
        if (!config.Rules.Any(r => r.Enabled)) return;
        var settings = repo.GetAdministrationSettings();
        var sync = repo.GetOneCSyncStatus();
        var chats = KioskTelegramSender.GetChatIds(settings).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var emails = repo.GetEmployees().Where(e => e.IsActive && !string.IsNullOrWhiteSpace(e.Email))
            .ToDictionary(e => e.Id, e => "mail:" + e.Email!.Trim().ToLowerInvariant());
        foreach (var rule in config.Rules.Where(r => r.Enabled))
        {
            token.ThrowIfCancellationRequested();
            var targets = rule.EmployeeIds.Where(emails.ContainsKey).Select(id => emails[id])
                .Concat(rule.ChatIds.Where(chats.Contains).Select(id => "tg:" + id))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (targets.Length == 0) continue;
            var state = repo.GetSmartState(rule.Kind);
            var signal = Signal(rule.Kind, now, config, settings, sync, state);
            if (signal == null) continue;
            if (state.Event != signal.Value.Key)
            {
                var recovery = signal.Value.Key == "Recovered";
                if (recovery && state.Event != "Failed") continue;
                state = new SmartState {
                    Id = rule.Kind, Event = signal.Value.Key,
                    Message = $"Clockit: {signal.Value.Message}\n{now:dd.MM.yyyy HH:mm} (Tbilisi)",
                    RecoveryRecipients = recovery ? state.Delivered : new()
                };
                repo.SaveSmartState(state);
            }
            if (state.RetryAfter > now) continue;
            foreach (var target in targets)
            {
                if (state.Delivered.Contains(target) ||
                    (state.Event == "Recovered" && !state.RecoveryRecipients.Contains(target))) continue;
                token.ThrowIfCancellationRequested();
                var telegram = target.StartsWith("tg:");
                var log = new KioskNotificationLog {
                    TimestampUtc = DateTime.UtcNow, DeviceName = "Smart notifications",
                    EventType = rule.Kind + (state.Event == "Recovered" ? " recovery" : "") + (telegram ? " Telegram" : " Email"),
                    Recipients = target[(target.IndexOf(':') + 1)..]
                };
                try
                {
                    await send(settings, target, state.Message);
                    log.Success = true;
                    state.Delivered.Add(target);
                }
                catch (Exception ex)
                {
                    log.Error = ex.GetType().Name;
                    state.RetryAfter = now.AddMinutes(5);
                }
                repo.SaveSmartState(state);
                repo.AddKioskNotificationLog(log);
            }
        }
    }

    private (string Key, string Message)? Signal(string kind, DateTime now, SmartSettings config,
        AdministrationSettings settings, OneCSyncStatus sync, SmartState state)
    {
        switch (kind)
        {
            case "SyncAlert":
                if (!settings.OneCExchangeEnabled || !sync.LastRunSucceeded.HasValue) return null;
                return sync.LastRunSucceeded.Value
                    ? ("Recovered", "1C synchronization recovered.")
                    : ("Failed", "1C synchronization failed. Check Settings > 1C exchange.");
            case "NightlyAlert":
                if (!settings.OneCExchangeEnabled || !settings.OneCNightlyResync) return null;
                var run = sync.ResyncHistory.FirstOrDefault(r => r.Nightly && r.Finished.HasValue);
                if (run == null) return null;
                return run.Error != null || run.Rejected + run.Unconfirmed > 0
                    ? ("Failed", $"Nightly 1C ReSync failed.\nMonth: {run.Filter.Month}. Rejected: {run.Rejected}. Unconfirmed: {run.Unconfirmed}.")
                    : ("Recovered", "Nightly 1C ReSync recovered.");
            case "BackupAlert":
                var backup = repo.GetSmartState("BackupResult");
                if (backup.Event == "Failed") return ("Failed", "Database backup failed. Check System Health.");
                if (backup.Event == "Success") return ("Recovered", "Database backup recovered.");
                return null;
            case "AttendanceDigest":
            case "PayrollAlert":
                var daily = kind == "AttendanceDigest";
                if (now.Hour < config.SendHour || (!daily && now.Day < Math.Min(config.ReminderDay, DateTime.DaysInMonth(now.Year, now.Month))))
                    return null;
                var key = daily ? now.ToString("yyyy-MM-dd") : now.ToString("yyyy-MM");
                if (state.Event == key) return (key, state.Message);
                if (state.RetryAfter > now) return null;
                var through = daily ? now.Date.AddDays(-1) : now.Date;
                var from = daily ? through : new DateTime(now.Year, now.Month, 1);
                if (!daily && settings.OneCExchangeEnabled)
                {
                    if (sync.LockDate >= through) return null;
                    if (sync.LockDate >= from) from = sync.LockDate.Value.Date.AddDays(1);
                    if (sync.StartDate > from) from = sync.StartDate.Value.Date;
                    if (from > through) return null;
                }
                var report = PayrollReview.Read(repo, repo.GetEmployees(), from, through, now);
                if (!daily && report.Findings.Count == 0)
                {
                    state.RetryAfter = now.AddHours(1);
                    repo.SaveSmartState(state);
                    return null;
                }
                var title = daily ? "Daily attendance summary" : "Unresolved payroll issues";
                var counts = string.Join("\n", report.Findings.GroupBy(f => f.Category).Select(g => $"{g.Key}: {g.Count()}"));
                var attendance = "";
                if (daily)
                {
                    var leave = repo.GetVacationsInRange(from, through).Where(v => v.IsActive)
                        .Select(v => v.EmployeeId).ToHashSet();
                    var scheduled = repo.GetSchedules().Where(s => s.StartDate.Date <= from && s.EndDate.Date >= from &&
                        (s.Days == null || s.Days.Count == 0 || s.Days.Contains(from.DayOfWeek)) && !leave.Contains(s.EmployeeId))
                        .Select(s => s.EmployeeId).Distinct().Count();
                    var arrived = repo.GetAllPunches().Where(p => p.Timestamp.Date == from &&
                        string.Equals(p.PunchType, "In", StringComparison.OrdinalIgnoreCase))
                        .Select(p => p.EmployeeId).Distinct().Count();
                    attendance = $"Scheduled: {scheduled}. Punched in: {arrived}. On leave: {leave.Count}.\n";
                }
                return (key, $"{title} {from:dd.MM.yyyy} - {through:dd.MM.yyyy}\n{attendance}Employees without issues: {report.Ready}/{report.Employees}\n{counts}");
            default: return null;
        }
    }
}
