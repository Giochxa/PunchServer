using System;
using System.Collections.Generic;

namespace PunchServerMVC.Models;

public class SmartRule
{
    public string Kind { get; set; } = "";
    public bool Enabled { get; set; }
    public List<int> EmployeeIds { get; set; } = new();
    public List<string> ChatIds { get; set; } = new();
}

public class SmartSettings
{
    public int Id { get; set; } = 1;
    public static readonly string[] Kinds = { "SyncAlert", "NightlyAlert", "PayrollAlert", "AttendanceDigest", "BackupAlert" };
    public int ReminderDay { get; set; } = 27;
    public int SendHour { get; set; } = 9;
    public List<SmartRule> Rules { get; set; } = new();
}

public class SmartState
{
    public string Id { get; set; } = "";
    public string Event { get; set; } = "";
    public string Message { get; set; } = "";
    public DateTime? RetryAfter { get; set; }
    public List<string> Delivered { get; set; } = new();
    public List<string> RecoveryRecipients { get; set; } = new();
}
