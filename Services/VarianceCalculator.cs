using System;
using System.Collections.Generic;
using System.Linq;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;

namespace PunchServerMVC.Services
{
    public static class VarianceCalculator
    {
        public static bool ShouldIncludeCell(VarianceReportCell cell, string resolutionFilter, string displayMode = "threshold")
        {
            if (!cell.PunchTime.HasValue)
                return false;

            var isAdjusted = string.Equals(cell.ResolutionStatus, "HourAdjustment", StringComparison.OrdinalIgnoreCase) ||
                             cell.AppliedAdjustmentHours.HasValue;
            // Keep resolved punches in their original category after an adjustment cancels the difference.
            var difference = cell.RawDifferenceMinutes ?? cell.DifferenceMinutes;
            var shortfall = cell.PunchType == "Out" ? -difference : difference;
            var matchesThreshold = cell.ExceedsThreshold || cell.HasResolution || isAdjusted;
            var matchesDisplay = displayMode switch
            {
                "all" => true,
                "latecoming" => matchesThreshold && shortfall > 0,
                "overtime" => matchesThreshold && shortfall < 0,
                _ => matchesThreshold
            };
            var matchesResolution = resolutionFilter switch
            {
                "ok" => cell.IsOk,
                "adjusted" => isAdjusted,
                "unresolved" => cell.ExceedsThreshold && !cell.HasResolution && !isAdjusted,
                _ => true
            };

            return matchesDisplay && matchesResolution;
        }

        public static bool CanSelectAll(VarianceReportCell cell, string filter, string mode, bool hasDayAdjustment)
        {
            if (!ShouldIncludeCell(cell, filter, mode)) return false;
            if (cell.HasResolution)
                return cell.IsOk || (cell.ResolutionStatus == "HourAdjustment" && cell.AppliedAdjustmentDate.HasValue);
            return !hasDayAdjustment && cell.ExceedsThreshold && !cell.AppliedAdjustmentHours.HasValue;
        }

        public static bool CanMarkOk(HourAdjustment? existingAdjustment, VarianceResolution? currentResolution)
        {
            return existingAdjustment == null &&
                   !string.Equals(currentResolution?.Status, "HourAdjustment", StringComparison.OrdinalIgnoreCase);
        }

        public static bool CanSaveHourAdjustment(VarianceResolution? currentResolution)
        {
            return !string.Equals(currentResolution?.Status, "Ok", StringComparison.OrdinalIgnoreCase);
        }

        public static int ClampAdjustmentHours(int hours, string adjustmentType)
        {
            return Math.Clamp(hours, 1, GetMaxAdjustmentHours(adjustmentType));
        }

        public static VarianceReportDay BuildDay(
            int employeeId,
            DateTime day,
            List<Schedule> schedules,
            Dictionary<int, List<Punch>> punchesByEmployee,
            Dictionary<(int EmployeeId, DateTime Date), HourAdjustment> adjustmentsByEmployeeDate,
            Dictionary<(int EmployeeId, DateTime Date, string PunchType), VarianceResolution> resolutionsByCell,
            int thresholdMinutes)
        {
            var result = new VarianceReportDay { Date = day };
            var schedule = schedules
                .Where(s => s.EmployeeId == employeeId)
                .Where(s => ScheduleAppliesOn(s, day))
                .OrderByDescending(s => s.StartDate)
                .ThenByDescending(s => s.Id)
                .FirstOrDefault();

            if (schedule == null || !punchesByEmployee.TryGetValue(employeeId, out var punches))
                return result;

            var expectedIn = day.Date + schedule.ShiftStart;
            var expectedOut = day.Date + schedule.ShiftEnd;
            if (schedule.ShiftEnd <= schedule.ShiftStart)
                expectedOut = expectedOut.AddDays(1);

            var scheduledWorkMinutes = (int)Math.Round((expectedOut - expectedIn).TotalMinutes);
            var windowStart = expectedIn.AddHours(-6);
            var windowEnd = expectedOut.AddHours(6);
            var dayPunches = punches
                .Where(p => p.Timestamp >= windowStart && p.Timestamp <= windowEnd)
                .ToList();

            var shiftEndDate = expectedOut.Date;
            var isNightShift = shiftEndDate != day.Date;
            adjustmentsByEmployeeDate.TryGetValue((employeeId, day.Date), out var dayAdjustment);
            result.HasDayAdjustment = dayAdjustment != null;
            adjustmentsByEmployeeDate.TryGetValue((employeeId, shiftEndDate), out var shiftEndAdjustment);
            var inAdjustment = dayAdjustment;
            var outAdjustment = isNightShift ? shiftEndAdjustment ?? dayAdjustment : dayAdjustment;
            resolutionsByCell.TryGetValue((employeeId, day.Date, "In"), out var inResolution);
            resolutionsByCell.TryGetValue((employeeId, day.Date, "Out"), out var outResolution);
            var inHasVarianceHourAdjustment = IsVarianceHourAdjustmentResolution(inResolution);
            var outHasVarianceHourAdjustment = IsVarianceHourAdjustmentResolution(outResolution);
            var hasVarianceHourAdjustmentResolution = inHasVarianceHourAdjustment || outHasVarianceHourAdjustment;

            var adjustedExpectedIn = expectedIn;
            var adjustedExpectedOut = expectedOut;
            int? appliedInAdjustmentHours = null;
            int? appliedOutAdjustmentHours = null;
            DateTime? appliedInAdjustmentDate = null;
            DateTime? appliedOutAdjustmentDate = null;
            string? appliedInAdjustmentType = null;
            string? appliedOutAdjustmentType = null;
            string? appliedInAdjustmentNote = null;
            string? appliedOutAdjustmentNote = null;
            var manualInTarget = !hasVarianceHourAdjustmentResolution
                ? DetermineManualAdjustmentTarget(inAdjustment, dayPunches, expectedIn, expectedOut)
                : null;
            var manualOutTarget = !hasVarianceHourAdjustmentResolution && outAdjustment != inAdjustment
                ? DetermineManualAdjustmentTarget(outAdjustment, dayPunches, expectedIn, expectedOut)
                : manualInTarget;
            var shouldApplyInAdjustment = inAdjustment != null &&
                (inHasVarianceHourAdjustment || (!hasVarianceHourAdjustmentResolution && manualInTarget == "In"));
            var shouldApplyOutAdjustment = outAdjustment != null &&
                (outHasVarianceHourAdjustment || (!hasVarianceHourAdjustmentResolution && manualOutTarget == "Out"));

            if (shouldApplyInAdjustment && inAdjustment != null)
            {
                adjustedExpectedIn = ApplyAdjustmentToExpectedIn(expectedIn, inAdjustment);
                appliedInAdjustmentHours = inAdjustment.LateComingHours ?? inAdjustment.OvertimeHours;
                appliedInAdjustmentDate = inAdjustment.Date.Date;
                appliedInAdjustmentType = GetAdjustmentType(inAdjustment);
                appliedInAdjustmentNote = inAdjustment.Note;
            }

            if (shouldApplyOutAdjustment && outAdjustment != null)
            {
                adjustedExpectedOut = ApplyAdjustmentToExpectedOut(expectedOut, outAdjustment);
                appliedOutAdjustmentHours = outAdjustment.OvertimeHours ?? outAdjustment.LateComingHours;
                appliedOutAdjustmentDate = outAdjustment.Date.Date;
                appliedOutAdjustmentType = GetAdjustmentType(outAdjustment);
                appliedOutAdjustmentNote = outAdjustment.Note;
            }

            result.PunchIn = BuildCell(
                employeeId,
                day,
                "In",
                dayPunches.Where(p => string.Equals(p.PunchType, "In", StringComparison.OrdinalIgnoreCase)),
                expectedIn,
                adjustedExpectedIn,
                appliedInAdjustmentHours,
                appliedInAdjustmentDate,
                appliedInAdjustmentType,
                appliedInAdjustmentNote,
                inResolution,
                thresholdMinutes);

            result.PunchOut = BuildCell(
                employeeId,
                day,
                "Out",
                dayPunches.Where(p => string.Equals(p.PunchType, "Out", StringComparison.OrdinalIgnoreCase)),
                expectedOut,
                adjustedExpectedOut,
                appliedOutAdjustmentHours,
                appliedOutAdjustmentDate,
                appliedOutAdjustmentType,
                appliedOutAdjustmentNote,
                outResolution,
                thresholdMinutes);

            return result;
        }

        public static int? SuggestLateComingHours(string punchType, double differenceMinutes)
        {
            var shortfall = punchType.Equals("In", StringComparison.OrdinalIgnoreCase) ? differenceMinutes
                : punchType.Equals("Out", StringComparison.OrdinalIgnoreCase) ? -differenceMinutes : 0;
            return shortfall >= 30
                ? (int)Math.Min(Math.Round(shortfall / 60.0, MidpointRounding.AwayFromZero), GetMaxAdjustmentHours("LateComing"))
                : null;
        }

        public static int GetMaxAdjustmentHours(string adjustmentType)
        {
            return string.Equals(adjustmentType, "LateComing", StringComparison.OrdinalIgnoreCase) ? 15 : 9;
        }

        private static bool IsVarianceHourAdjustmentResolution(VarianceResolution? resolution)
        {
            return string.Equals(resolution?.Status, "HourAdjustment", StringComparison.OrdinalIgnoreCase);
        }

        private static DateTime ApplyAdjustmentToExpectedIn(DateTime expectedIn, HourAdjustment adjustment)
        {
            return expectedIn
                .AddHours(adjustment.LateComingHours ?? 0)
                .AddHours(-(adjustment.OvertimeHours ?? 0));
        }

        private static DateTime ApplyAdjustmentToExpectedOut(DateTime expectedOut, HourAdjustment adjustment)
        {
            return expectedOut
                .AddHours(adjustment.OvertimeHours ?? 0)
                .AddHours(-(adjustment.LateComingHours ?? 0));
        }

        private static string? GetAdjustmentType(HourAdjustment adjustment)
        {
            if (adjustment.LateComingHours.HasValue)
                return "LateComing";

            return adjustment.OvertimeHours.HasValue ? "Overtime" : null;
        }

        private static string? DetermineManualAdjustmentTarget(
            HourAdjustment? adjustment,
            List<Punch> punches,
            DateTime expectedIn,
            DateTime expectedOut)
        {
            if (adjustment == null)
                return null;

            var adjustmentType = GetAdjustmentType(adjustment);
            if (string.IsNullOrWhiteSpace(adjustmentType))
                return null;

            var candidates = new List<(string PunchType, int Weight)>();
            var inDifference = GetNearestPunchDifferenceMinutes(punches, "In", expectedIn);
            var outDifference = GetNearestPunchDifferenceMinutes(punches, "Out", expectedOut);

            if (string.Equals(adjustmentType, "Overtime", StringComparison.OrdinalIgnoreCase))
            {
                if (inDifference.HasValue && inDifference.Value < 0)
                    candidates.Add(("In", Math.Abs(inDifference.Value)));
                if (outDifference.HasValue && outDifference.Value > 0)
                    candidates.Add(("Out", Math.Abs(outDifference.Value)));
            }
            else
            {
                if (inDifference.HasValue && inDifference.Value > 0)
                    candidates.Add(("In", Math.Abs(inDifference.Value)));
                if (outDifference.HasValue && outDifference.Value < 0)
                    candidates.Add(("Out", Math.Abs(outDifference.Value)));
            }

            return candidates
                .OrderByDescending(c => c.Weight)
                .Select(c => c.PunchType)
                .FirstOrDefault();
        }

        private static int? GetNearestPunchDifferenceMinutes(List<Punch> punches, string punchType, DateTime expectedTime)
        {
            var punch = punches
                .Where(p => string.Equals(p.PunchType, punchType, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => Math.Abs((p.Timestamp - expectedTime).Ticks))
                .FirstOrDefault();

            return punch == null
                ? null
                : (int)Math.Round((punch.Timestamp - expectedTime).TotalMinutes);
        }

        private static VarianceReportCell BuildCell(
            int employeeId,
            DateTime date,
            string punchType,
            IEnumerable<Punch> punches,
            DateTime originalExpectedTime,
            DateTime adjustedExpectedTime,
            int? appliedAdjustmentHours,
            DateTime? appliedAdjustmentDate,
            string? appliedAdjustmentType,
            string? appliedAdjustmentNote,
            VarianceResolution? resolution,
            int thresholdMinutes)
        {
            var punch = punches
                .OrderBy(p => Math.Abs((p.Timestamp - originalExpectedTime).Ticks))
                .FirstOrDefault();

            if (punch == null)
                return new VarianceReportCell
                {
                    EmployeeId = employeeId,
                    Date = date.Date,
                    PunchType = punchType,
                    ResolutionStatus = resolution?.Status ?? string.Empty,
                    ResolutionNote = resolution?.Note ?? string.Empty
                };

            var actualDifference = (punch.Timestamp - originalExpectedTime).TotalMinutes;
            var rawDifferenceMinutes = (int)Math.Round(actualDifference);
            var differenceMinutes = (int)Math.Round((punch.Timestamp - adjustedExpectedTime).TotalMinutes);
            var suggestedHours = SuggestLateComingHours(punchType, actualDifference);
            return new VarianceReportCell
            {
                EmployeeId = employeeId,
                Date = date.Date,
                PunchType = punchType,
                PunchTime = punch.Timestamp,
                DifferenceMinutes = differenceMinutes,
                RawDifferenceMinutes = rawDifferenceMinutes,
                AppliedAdjustmentHours = appliedAdjustmentHours,
                AppliedAdjustmentDate = appliedAdjustmentDate,
                AppliedAdjustmentType = appliedAdjustmentType,
                AppliedAdjustmentNote = appliedAdjustmentNote,
                SuggestedAdjustmentType = suggestedHours.HasValue ? "LateComing" : "Overtime",
                SuggestedAdjustmentHours = suggestedHours,
                ExceedsThreshold = Math.Abs(differenceMinutes) > thresholdMinutes,
                ResolutionStatus = resolution?.Status ?? string.Empty,
                ResolutionNote = resolution?.Note ?? string.Empty
            };
        }

        private static bool ScheduleAppliesOn(Schedule schedule, DateTime date)
        {
            if (schedule.StartDate.Date > date.Date || schedule.EndDate.Date < date.Date)
                return false;

            return schedule.Days == null ||
                   schedule.Days.Count == 0 ||
                   schedule.Days.Contains(date.DayOfWeek);
        }
    }
}
