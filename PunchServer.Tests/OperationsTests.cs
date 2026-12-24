using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Services;

namespace PunchServer.Tests;

[Collection(LiteDbRepositoryTestCollection.Name)]
public sealed class OperationsTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("punch-ops-");
    private readonly PunchRepository repo;
    private readonly Employee employee = new() { FullName = "Test", PersonalId = "00000000001", UniqueId = "0001", Email = "test@example.invalid", IsActive = true };
    private readonly DateTime day = new(2026, 12, 14);

    public OperationsTests()
    {
        repo = new PunchRepository(Path.Combine(folder.FullName, "Punchdata.db"));
        repo.AddEmployee(employee);
        repo.AddSchedule(new Schedule { EmployeeId = employee.Id, StartDate = day, EndDate = day,
            ShiftStart = TimeSpan.FromHours(9), ShiftEnd = TimeSpan.FromHours(18), Days = new() });
        repo.AddPunch(new Punch { EmployeeId = employee.Id, Timestamp = day.AddHours(10), PunchType = "In" });
        repo.AddPunch(new Punch { EmployeeId = employee.Id, Timestamp = day.AddHours(17), PunchType = "Out" });
    }

    public void Dispose()
    {
        repo.Dispose();
        folder.Delete(true);
    }

    private SmartRule Rule(string kind) => new() { Kind = kind, Enabled = true, EmployeeIds = new() { employee.Id, employee.Id } };

    [Fact]
    public async Task Alert_SurvivesRestart_RetriesOnlyFailedRecipient_RecoversOnce()
    {
        var settings = repo.GetAdministrationSettings();
        settings.OneCExchangeEnabled = true;
        settings.TelegramChatIds = "100";
        repo.SaveAdministrationSettings(settings);
        var rule = Rule("SyncAlert");
        rule.ChatIds.Add("100");
        repo.SaveSmartSettings(new SmartSettings { Rules = new() { rule } });
        var events = new List<string>();
        bool fail = true;
        Task Send(AdministrationSettings _, string address, string message)
        {
            if (fail && address == "tg:100") throw new IOException();
            events.Add(address + message);
            return Task.CompletedTask;
        }
        var now = day.AddHours(12);
        repo.SaveOneCSyncStatus(new OneCSyncStatus { LastRunSucceeded = false });
        await new SmartNotifications(repo, Send).CheckAsync(now);
        Assert.Single(events);
        fail = false;
        await new SmartNotifications(repo, Send).CheckAsync(now.AddMinutes(1));
        Assert.Single(events);
        await new SmartNotifications(repo, Send).CheckAsync(now.AddMinutes(6));
        await new SmartNotifications(repo, Send).CheckAsync(now.AddMinutes(7));
        Assert.Equal(2, events.Count);
        repo.SaveOneCSyncStatus(new OneCSyncStatus { LastRunSucceeded = true });
        await new SmartNotifications(repo, Send).CheckAsync(now.AddMinutes(8));
        await new SmartNotifications(repo, Send).CheckAsync(now.AddMinutes(9));
        Assert.Equal(2, events.Count(e => e.Contains("recovered")));
        Assert.Equal(4, events.Count);
    }

    [Fact]
    public async Task ScheduledAlerts_AreOptIn_AndRespectCadence()
    {
        var messages = new List<string>();
        var sender = new SmartNotifications(repo, (_, _, message) => { messages.Add(message); return Task.CompletedTask; });
        var now = day.AddDays(1).AddHours(9);
        await sender.CheckAsync(now);
        Assert.Empty(messages);
        repo.SaveSmartSettings(new SmartSettings { ReminderDay = 15, SendHour = 9,
            Rules = new() { Rule("AttendanceDigest"), Rule("PayrollAlert"), Rule("BackupAlert") } });
        await sender.CheckAsync(now.AddHours(-1));
        Assert.Empty(messages);
        await sender.CheckAsync(now);
        await sender.CheckAsync(now.AddMinutes(10));
        Assert.Equal(2, messages.Count);
        repo.SaveSmartState(new SmartState { Id = "BackupResult", Event = "Failed" });
        await sender.CheckAsync(now.AddMinutes(11));
        await sender.CheckAsync(now.AddMinutes(12));
        repo.SaveSmartState(new SmartState { Id = "BackupResult", Event = "Success" });
        await sender.CheckAsync(now.AddMinutes(13));
        await sender.CheckAsync(now.AddDays(1));
        Assert.Equal(5, messages.Count);
    }

    [Theory]
    [InlineData("HourlyPay", 2, 0)]
    [InlineData("Fixed", 0, 1)]
    [InlineData("FixedWithOvertime", 0, 1)]
    [InlineData(null, 0, 1)]
    public void DashboardReadiness_OnlyHourlyVariancesBlockReadiness(string? payType, int findings, int ready)
    {
        employee.PayType = payType;
        var report = PayrollReview.Read(repo, new[] { employee }, day, day, day.AddDays(1), hourlyVariancesOnly: true);
        Assert.Equal(findings, report.Findings.Count);
        Assert.Equal(ready, report.Ready);
    }

    [Fact]
    public void Readiness_IsEmployeeBasedAndScoped()
    {
        var report = PayrollReview.Read(repo, new[] { employee }, day, day, day.AddDays(1));
        Assert.Equal(2, report.Findings.Count);
        Assert.Equal(0m, report.Percent);
        Assert.Empty(PayrollReview.Read(repo, Array.Empty<Employee>(), day, day, day.AddDays(1)).Findings);
    }

    private BulkPlan Bulk(BulkVarianceRequest request)
    {
        BulkPlan result = null!;
        repo.InTransaction(() => result = new BulkVariance(repo).Process(request, new() { [employee.Id] = employee.FullName }));
        return result;
    }

    [Fact]
    public void Bulk_PreviewDoesNotWrite_ApplyAndUndo()
    {
        var request = new BulkVarianceRequest(new() { new(employee.Id, day, "In"), new(employee.Id, day, "Out") },
            "Ok", 0, "Reviewed", 30, null);
        var preview = Bulk(request);
        Assert.Empty(repo.GetVarianceResolutionsInRange(day, day));
        Bulk(request with { Confirmation = preview.Fingerprint });
        Assert.Equal(2, repo.GetVarianceResolutionsInRange(day, day).Count());
        var undo = request with { Operation = "Undo" };
        Bulk(undo with { Confirmation = Bulk(undo).Fingerprint });
        Assert.Empty(repo.GetVarianceResolutionsInRange(day, day));
        Assert.Throws<BulkConflict>(() => Bulk(request with { Operation = "LateComing", Hours = 1 }));
        var adjust = request with { Cells = new() { request.Cells[0] }, Operation = "LateComing", Hours = 1 };
        Bulk(adjust with { Confirmation = Bulk(adjust).Fingerprint });
        Assert.Equal(1, repo.GetHourAdjustment(employee.Id, day)!.LateComingHours);
        var remove = adjust with { Operation = "Undo" };
        Bulk(remove with { Confirmation = Bulk(remove).Fingerprint });
        Assert.Null(repo.GetHourAdjustment(employee.Id, day));
    }

    [Fact]
    public void Bulk_RejectsStaleAndLockedSelections()
    {
        var request = new BulkVarianceRequest(new() { new(employee.Id, day, "In") }, "Ok", 0, null, 30, null);
        var confirmed = request with { Confirmation = Bulk(request).Fingerprint };
        Assert.Throws<BulkConflict>(() => Bulk(confirmed with { Note = "changed" }));
        var settings = repo.GetAdministrationSettings();
        settings.OneCExchangeEnabled = true;
        repo.SaveAdministrationSettings(settings);
        repo.SaveOneCSyncStatus(new OneCSyncStatus { LockDate = day });
        Assert.Throws<BulkConflict>(() => Bulk(confirmed));
        Assert.Empty(repo.GetVarianceResolutionsInRange(day, day));
    }

    [Fact]
    public async Task Nightly_OnlyNotifiesItsOwnRecipients_AndRecoversAfterCleanRun()
    {
        var settings = repo.GetAdministrationSettings();
        settings.OneCExchangeEnabled = settings.OneCNightlyResync = true;
        settings.TelegramChatIds = "42";
        repo.SaveAdministrationSettings(settings);
        repo.SaveSmartSettings(new SmartSettings { Rules = new() {
            Rule("SyncAlert"), new SmartRule { Kind = "NightlyAlert", Enabled = true, ChatIds = new() { "42" } }
        } });
        var recipients = new List<string>();
        var sender = new SmartNotifications(repo, (_, address, _) => { recipients.Add(address); return Task.CompletedTask; });
        var status = new OneCSyncStatus { LastRunSucceeded = true };
        status.ResyncHistory.Add(new OneCResyncRun { Nightly = true, Finished = day, Punches = 1, Rejected = 1 });
        repo.SaveOneCSyncStatus(status);
        await sender.CheckAsync(day);
        await sender.CheckAsync(day.AddHours(1));
        status.ResyncHistory.Insert(0, new OneCResyncRun { Nightly = true, Finished = day.AddDays(1), Punches = 1, Accepted = 1 });
        repo.SaveOneCSyncStatus(status);
        await sender.CheckAsync(day.AddDays(1));
        Assert.Equal(new[] { "tg:42", "tg:42" }, recipients);
    }

    [Fact]
    public void Transaction_RollsBackAfterIntermediateFailure()
    {
        Assert.Throws<InvalidOperationException>(() => repo.InTransaction(() =>
        {
            repo.AddVarianceResolution(new VarianceResolution { EmployeeId = employee.Id, Date = day, PunchType = "In" });
            throw new InvalidOperationException();
        }));
        Assert.Empty(repo.GetVarianceResolutionsInRange(day, day));
    }

    [Fact]
    public void Deployment_VerifiesBackup_SkipsRestartsAndRejectsCorruption()
    {
        var data = Directory.CreateDirectory(Path.Combine(folder.FullName, "deploy"));
        using (var db = new LiteDB.LiteDatabase(Path.Combine(data.FullName, "Punchdata.db")))
            db.GetCollection<Employee>("employees").Insert(employee);
        var name = DeploymentSafety.Prepare(data.FullName, "v1");
        Assert.True(File.Exists(Path.Combine(data.FullName, "Backup", "Upgrades", name!)));
        DeploymentSafety.MarkStarted(data.FullName, "v1");
        Assert.Null(DeploymentSafety.Prepare(data.FullName, "v1"));
        File.WriteAllText(Path.Combine(data.FullName, "Auth.db"), "not a database");
        Assert.Throws<InvalidDataException>(() => DeploymentSafety.Prepare(data.FullName, "v2"));
    }
}
