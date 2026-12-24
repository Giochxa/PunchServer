using System;
using System.Collections.Generic;

namespace PunchServerMVC.Models
{
    // Outcome of the last 1C exchange run, shown on the Settings page (collection "oneCSyncStatus", single document).
    public class OneCSyncStatus
    {
        public DateTime? LastNightlyResyncDay { get; set; }
        public ClosedAttendanceSummary? AttendanceCheck { get; set; }
        public List<OneCResyncRun> ResyncHistory { get; set; } = new();
        public int Id { get; set; } = 1;
        public DateTime? LastRunStartedAt { get; set; }
        public DateTime? LastRunFinishedAt { get; set; }
        public DateTime? LastSuccessAt { get; set; }
        public bool? LastRunSucceeded { get; set; }
        public string? LastResult { get; set; }
        public string? LastError { get; set; }

        // Values 1C returned from GET /settings on the last run.
        public DateTime? StartDate { get; set; }
        public DateTime? LockDate { get; set; }
        public DateTime? SyncFrom { get; set; }
        public DateTime? SyncTo { get; set; }
        public bool LoadPhotos { get; set; }

        // Employees 1C could not send (GET /employees "problems").
        public List<OneCEmployeeProblem> EmployeeProblems { get; set; } = new();

        // What Punch could not apply on its side (unknown organisation, personal ID clash...).
        public List<string> PunchIssues { get; set; } = new();
    }

    public class ClosedAttendanceSummary
    {
        public DateTime From { get; set; }
        public DateTime Through { get; set; }
        public DateTime CheckedAt { get; set; }
        public bool Failed { get; set; }
        public Dictionary<string, int> MonthlyCounts { get; set; } = new();
    }

    public class OneCEmployeeProblem
    {
        public string Code { get; set; } = string.Empty;
        public string? FullName { get; set; }
        public string? PersonalId { get; set; }
        public string Reason { get; set; } = string.Empty;
    }

    // Last payload sent to 1C for a punch (collection "oneCPunchSync", _id = punch id).
    public class OneCPunchSyncState
    {
        public int Id { get; set; }
        public string Hash { get; set; } = string.Empty;
        public bool Accepted { get; set; }
        public string? Reason { get; set; }
        public string? Message { get; set; }
        public bool PhotoSent { get; set; }
        public bool ScheduleResendPending { get; set; }
        public DateTime SentAt { get; set; }

        // Last payload JSON sent (without the photo), shown next to a rejection.
        public string? SentPayload { get; set; }

        // Last payload JSON 1C accepted, replayed with deleted=true when the punch disappears.
        public string? AcceptedPayload { get; set; }
    }

    // Last payload sent to 1C for an hour adjustment (collection "oneCAdjustmentSync", _id = "employeeId|yyyy-MM-dd").
    public class OneCAdjustmentSyncState
    {
        public string Id { get; set; } = string.Empty;
        public int EmployeeId { get; set; }
        public DateTime Date { get; set; }
        public string Hash { get; set; } = string.Empty;
        public bool Accepted { get; set; }
        public string? Reason { get; set; }
        public string? Message { get; set; }
        public DateTime SentAt { get; set; }
        public string? SentPayload { get; set; }
        public string? AcceptedPayload { get; set; }
    }
}
