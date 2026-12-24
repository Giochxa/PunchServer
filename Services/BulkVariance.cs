using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services;

public record VarianceKey(int EmployeeId, DateTime Date, string PunchType);
public record BulkVarianceRequest(List<VarianceKey> Cells, string Operation, int Hours, string? Note,
    int Threshold, string? Confirmation);
public record VarianceChange(VarianceKey Cell, string Employee, DateTime AdjustmentDate,
    VarianceResolution? Resolution, HourAdjustment? Existing, DateTime PunchTime, int? Difference);
public record BulkPlan(List<VarianceChange> Changes, string Fingerprint);
public class BulkConflict(string key) : Exception(key);

public sealed class BulkVariance(IRepository repo)
{
    public BulkPlan Process(BulkVarianceRequest request, Dictionary<int, string> allowed)
    {
        if (request.Cells is not { Count: > 0 and <= 100 } || request.Cells.Any(c => c == null ||
            !allowed.ContainsKey(c.EmployeeId) || c.Date.Year is < 1901 or > 9998 || c.Date.TimeOfDay != TimeSpan.Zero ||
            c.PunchType is not ("In" or "Out")) || request.Cells.Distinct().Count() != request.Cells.Count ||
            request.Cells.Select(c => (c.Date.Year,c.Date.Month)).Distinct().Count() != 1 ||
            request.Operation is not ("Ok" or "Undo" or "LateComing" or "Overtime") ||
            request.Note?.Length > 300 || request.Threshold < 1)
            throw new BulkConflict("BulkInvalid");

        bool adjust = request.Operation is "LateComing" or "Overtime";
        if (adjust && (request.Hours < 1 || request.Hours > VarianceCalculator.GetMaxAdjustmentHours(request.Operation)))
            throw new BulkConflict("BulkInvalid");
        var from = request.Cells.Min(c => c.Date);
        var to = request.Cells.Max(c => c.Date);
        var ids = request.Cells.Select(c => c.EmployeeId).ToHashSet();
        var shifts = repo.GetSchedules().Where(s => ids.Contains(s.EmployeeId) && s.StartDate <= to && s.EndDate.Date >= from).ToList();
        var punches = repo.GetPunches().Where(p => ids.Contains(p.EmployeeId) &&
                p.Timestamp >= from.AddDays(-1) && p.Timestamp < to.AddDays(2))
            .GroupBy(p => p.EmployeeId).ToDictionary(g => g.Key, g => g.OrderBy(p => p.Timestamp).ToList());
        var adjustments = repo.GetHourAdjustmentsInRange(from, to.AddDays(1)).Where(a => ids.Contains(a.EmployeeId))
            .GroupBy(a => (a.EmployeeId, a.Date.Date)).ToDictionary(g => g.Key, g => g.First());
        var resolutions = repo.GetVarianceResolutionsInRange(from, to).Where(r => ids.Contains(r.EmployeeId))
            .GroupBy(r => (r.EmployeeId, r.Date.Date, r.PunchType)).ToDictionary(g => g.Key, g => g.First());
        var changes = new List<VarianceChange>();
        var usedDates = new HashSet<(int,DateTime)>();
        var locked = repo.GetAdministrationSettings().OneCExchangeEnabled ? repo.GetOneCSyncStatus().LockDate : null;
        foreach (var key in request.Cells)
        {
            var day = VarianceCalculator.BuildDay(key.EmployeeId, key.Date, shifts, punches, adjustments, resolutions, request.Threshold);
            var cell = key.PunchType == "In" ? day.PunchIn : day.PunchOut;
            var target = cell.AppliedAdjustmentDate ?? key.Date;
            if (key.Date <= locked || target <= locked) throw new BulkConflict("BulkLocked");
            if (!cell.PunchTime.HasValue || (!cell.ExceedsThreshold && !cell.HasResolution))
                throw new BulkConflict("BulkInvalid");
            var resolution = resolutions.GetValueOrDefault((key.EmployeeId, key.Date, key.PunchType));
            var existing = adjustments.GetValueOrDefault((key.EmployeeId, target));
            if (request.Operation == "Undo")
            {
                if (resolution == null || (resolution.Status == "HourAdjustment" &&
                    (existing == null || !cell.AppliedAdjustmentDate.HasValue || !usedDates.Add((key.EmployeeId, target)))))
                    throw new BulkConflict("BulkUndoOnly");
            }
            else if (existing != null || resolution != null || (adjust && !usedDates.Add((key.EmployeeId, target))))
                throw new BulkConflict("BulkConflict");
            changes.Add(new(key, allowed[key.EmployeeId], target, resolution, existing, cell.PunchTime.Value, cell.DifferenceMinutes));
        }
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { changes, request.Operation, request.Hours, request.Note, request.Threshold })));
        if (request.Confirmation != null)
        {
            if (request.Confirmation != fingerprint) throw new BulkConflict("BulkInvalid");
            foreach (var change in changes)
            {
                if (request.Operation == "Undo")
                {
                    if (change.Resolution!.Status == "HourAdjustment") repo.DeleteHourAdjustment(change.Existing!.Id);
                    repo.DeleteVarianceResolution(change.Resolution.Id);
                    continue;
                }
                var key = change.Cell;
                var note = request.Note?.Trim();
                if (adjust)
                {
                    var adjustment = new HourAdjustment { EmployeeId = key.EmployeeId, Date = change.AdjustmentDate, CreatedAt = DateTime.UtcNow };
                    HourAdjustmentWorkflowService.Apply(adjustment, request.Operation, request.Hours, note, DateTime.UtcNow);
                    repo.AddHourAdjustment(adjustment);
                }
                repo.AddVarianceResolution(new VarianceResolution { EmployeeId = key.EmployeeId, Date = key.Date,
                    PunchType = key.PunchType, Status = adjust ? "HourAdjustment" : "Ok", Note = note, CreatedAt = DateTime.UtcNow });
            }
        }
        return new(changes, fingerprint);
    }
}
