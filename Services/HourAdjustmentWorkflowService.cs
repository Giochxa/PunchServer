using System;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services
{
    public static class HourAdjustmentWorkflowService
    {
        public const string LateComing = "LateComing";
        public const string Overtime = "Overtime";

        public static string NormalizeType(string? adjustmentType)
        {
            return string.Equals(adjustmentType, LateComing, StringComparison.OrdinalIgnoreCase)
                ? LateComing
                : Overtime;
        }

        public static int ClampHours(int hours, string? adjustmentType)
        {
            return VarianceCalculator.ClampAdjustmentHours(hours, NormalizeType(adjustmentType));
        }

        public static void Apply(HourAdjustment adjustment, string? adjustmentType, int hours, string? note, DateTime nowUtc)
        {
            var normalizedType = NormalizeType(adjustmentType);
            var normalizedHours = ClampHours(hours, normalizedType);

            if (normalizedType == LateComing)
            {
                adjustment.LateComingHours = normalizedHours;
                adjustment.OvertimeHours = null;
            }
            else
            {
                adjustment.OvertimeHours = normalizedHours;
                adjustment.LateComingHours = null;
            }

            adjustment.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
            adjustment.UpdatedAt = adjustment.Id > 0 ? nowUtc : null;
        }
    }
}
