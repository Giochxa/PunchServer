using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services;

public partial class OneCExchangeService
{
    public static DateTime TbilisiNow => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, OneCTime.Tbilisi);

    public static bool NightlyDue(AdministrationSettings settings, OneCSyncStatus status, DateTime now) =>
        settings.OneCExchangeEnabled && settings.OneCNightlyResync && now.Hour == 2 &&
        status.LastNightlyResyncDay?.Date != now.Date;

    private sealed record ReplayPlan(string BaseUrl, bool LoadPhotos, List<OutgoingPunch> Punches,
        List<OutgoingAdjustment> Adjustments, string Fingerprint);

    public async Task<(OneCResyncRun Counts, string Fingerprint)> PreviewResyncAsync(
        OneCResyncFilter filter, CancellationToken token)
    {
        var counts = new OneCResyncRun { Filter = filter };
        var plan = await PrepareResyncAsync(counts, token);
        return (counts, plan.Fingerprint);
    }

    private async Task<ReplayPlan> PrepareResyncAsync(OneCResyncRun run, CancellationToken token)
    {
        var filter = run.Filter;
        if (!DateTime.TryParseExact(filter.Month, "yyyy-MM", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var month) || month.Year >= 9999 || (!filter.Punches && !filter.Adjustments))
            throw new OneCExchangeException("Invalid ReSync selection.");

        var settings = _repo.GetAdministrationSettings();
        if (!settings.OneCExchangeEnabled || string.IsNullOrWhiteSpace(settings.OneCBaseUrl))
            throw new OneCExchangeException("1C exchange is disabled.");
        var url = settings.OneCBaseUrl.Trim().TrimEnd('/') + "/";
        var remote = await GetAsync<OneCRemoteSettings>(url, "settings", token);
        var start = OneCTime.ParseDate(remote.StartDate);
        var locked = OneCTime.ParseDate(remote.LockDate);
        if (remote.Enabled != true || !start.HasValue || (!string.IsNullOrWhiteSpace(remote.LockDate) && !locked.HasValue))
            throw new OneCExchangeException("1C is disabled or returned invalid payroll dates.");

        var end = month.AddMonths(1);
        var employees = _repo.GetEmployees()
            .Where(e => (!filter.EmployeeId.HasValue || filter.EmployeeId == e.Id) &&
                        (!filter.OrganisationId.HasValue || filter.OrganisationId == e.OrganisationId) &&
                        (!filter.DepartmentId.HasValue || filter.DepartmentId == e.DepartmentId))
            .ToDictionary(e => e.Id, e => Clean(e.TimesheetNumber));
        var included = new HashSet<int>();
        string? Code(int id, DateTime date)
        {
            if (!employees.TryGetValue(id, out var code)) return null;
            if (locked.HasValue && date <= locked.Value.Date) { run.Locked++; return null; }
            if (date < start.Value.Date || code == null) { run.Skipped++; return null; }
            included.Add(id);
            return code;
        }

        // Build only current upserts. Never infer deletions from a filtered snapshot.
        var punches = new List<OutgoingPunch>();
        var adjustments = new List<OutgoingAdjustment>();
        if (filter.Punches)
        {
            var last = end.AddDays(-1);
            var cutoffs = _repo.GetSchedules().Where(s => s.StartDate.Date <= last && s.EndDate.Date >= last &&
                    s.ShiftEnd < s.ShiftStart && (s.Days == null || s.Days.Count == 0 || s.Days.Contains(last.DayOfWeek)))
                .GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key, g => g.Max(OvernightCutoff));
            var photoBase = (Clean(settings.OneCPhotoBaseUrl) ?? Clean(_options.DefaultPhotoBaseUrl))?.TrimEnd('/');
            foreach (var punch in _repo.GetAllPunches())
            {
                var time = OneCTime.ToLocalWallClock(punch.Timestamp);
                if (time < month || time.Date > end) continue;
                if (time.Date == end && (!string.Equals(punch.PunchType?.Trim(), "Out", StringComparison.OrdinalIgnoreCase)
                    || !cutoffs.TryGetValue(punch.EmployeeId, out var cutoff) || time.TimeOfDay >= cutoff)) continue;
                var code = Code(punch.EmployeeId, time.Date == end ? last : time.Date);
                if (code == null) continue;
                var payload = BuildPunchPayload(punch, code, photoBase);
                var json = Serialize(payload);
                punches.Add(new OutgoingPunch(punch.Id, payload, json, Hash(json), false, punch.ImageUrl));
            }
        }
        if (filter.Adjustments)
        {
            var latest = _repo.GetHourAdjustments().Where(a => a.Date >= month && a.Date < end)
                .GroupBy(a => (a.EmployeeId, a.Date.Date)).Select(g => g.MaxBy(a => a.Id)!);
            foreach (var adjustment in latest)
            {
                var code = Code(adjustment.EmployeeId, adjustment.Date.Date);
                if (code != null) adjustments.Add(BuildAdjustment(adjustment, code));
            }
        }
        run.Employees = included.Count;
        run.Punches = punches.Count;
        run.Adjustments = adjustments.Count;
        var fingerprint = Hash(Serialize(new {
            url, start, locked, remote.LoadPhotos, filter,
            punches = punches.OrderBy(p => p.Id).Select(p => p.Hash),
            adjustments = adjustments.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => a.Hash)
        }));
        return new ReplayPlan(url, remote.LoadPhotos == true, punches, adjustments, fingerprint);
    }

    public async Task<OneCResyncRun> ResyncAsync(OneCResyncFilter filter, string actor,
        string? confirmation, bool nightly, CancellationToken token)
    {
        var status = _repo.GetOneCSyncStatus();
        var run = new OneCResyncRun { Started = TbilisiNow, Actor = actor, Nightly = nightly, Filter = filter };
        if (nightly) status.LastNightlyResyncDay = run.Started.Date;
        status.ResyncHistory.Insert(0, run);
        status.ResyncHistory = status.ResyncHistory.Take(30).ToList();
        _repo.SaveOneCSyncStatus(status);
        try
        {
            var plan = await PrepareResyncAsync(run, token);
            if (!nightly && confirmation != plan.Fingerprint)
            {
                run.Error = "OneCResyncChanged";
                return run;
            }
            var summary = new List<string>();
            if (plan.Punches.Count > 0)
            {
                var states = _repo.GetOneCPunchSyncStates().ToDictionary(s => s.Id);
                await SendPunchesAsync(plan.BaseUrl, plan.LoadPhotos, plan.Punches, states, summary, token, run);
            }
            if (plan.Adjustments.Count > 0)
                await SendAdjustmentsAsync(plan.BaseUrl, plan.Adjustments,
                    _repo.GetOneCAdjustmentSyncStates().ToDictionary(s => s.Id), summary, token, run);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "1C ReSync failed for {Month}", filter.Month);
            run.Error = "OneCResyncFailed";
            if (ex is OperationCanceledException && token.IsCancellationRequested) throw;
        }
        finally
        {
            run.Finished = TbilisiNow;
            _repo.SaveOneCSyncStatus(status);
        }
        return run;
    }

    private static TimeSpan OvernightCutoff(Schedule shift) =>
        shift.ShiftEnd + TimeSpan.FromTicks((shift.ShiftStart - shift.ShiftEnd).Ticks / 2);
}
