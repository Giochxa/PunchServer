using System;
using System.Collections.Generic;

namespace PunchServerMVC.Models;

public class OneCResyncFilter
{
    public string Month { get; set; } = "";
    public int? OrganisationId { get; set; }
    public int? DepartmentId { get; set; }
    public int? EmployeeId { get; set; }
    public bool Punches { get; set; }
    public bool Adjustments { get; set; }
}

public class OneCResyncRun
{
    public OneCResyncFilter Filter { get; set; } = new();
    public string Actor { get; set; } = "";
    public bool Nightly { get; set; }
    public DateTime Started { get; set; }
    public DateTime? Finished { get; set; }
    public int Employees { get; set; }
    public int Punches { get; set; }
    public int Adjustments { get; set; }
    public int Locked { get; set; }
    public int Skipped { get; set; }
    public int Accepted { get; set; }
    public int Rejected { get; set; }
    public int Unconfirmed => Punches + Adjustments - Accepted - Rejected;
    public List<string> Issues { get; set; } = new();
    public string? Error { get; set; }

    public void Record(bool accepted, string key, string? reason)
    {
        if (accepted) Accepted++;
        else
        {
            Rejected++;
            if (Issues.Count < 20)
                Issues.Add($"{key}: {reason ?? "rejected"}");
        }
    }
}
