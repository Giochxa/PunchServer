using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Services;

namespace PunchServer.Tests;

[Collection(LiteDbRepositoryTestCollection.Name)]
public sealed class OneCExchangeServiceTests : IDisposable
{
    private const string BaseUrl = "http://onec.test/base/hs/punch";
    private readonly string _databasePath;
    private readonly string _imagesFolder;
    private readonly PunchRepository _repo;
    private readonly FakeOneC _oneC = new();

    public OneCExchangeServiceTests()
    {
        var folder = Path.Combine(Path.GetTempPath(), "punch-onec-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        _databasePath = Path.Combine(folder, "Punchdata.db");
        _imagesFolder = Path.Combine(folder, "punch_images");
        Directory.CreateDirectory(_imagesFolder);
        _repo = new PunchRepository(_databasePath);

        var settings = _repo.GetAdministrationSettings();
        settings.OneCExchangeEnabled = true;
        settings.OneCBaseUrl = BaseUrl + "/";
        settings.OneCPhotoBaseUrl = "http://punch-host:5067";
        _repo.SaveAdministrationSettings(settings);
    }

    public void Dispose()
    {
        _repo.Dispose();
        try
        {
            Directory.Delete(Path.GetDirectoryName(_databasePath)!, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private OneCExchangeService CreateService() =>
        new(_repo, new HttpClient(_oneC), new OneCExchangeOptions { PunchImagesFolder = _imagesFolder, BatchSize = 2 },
            NullLogger.Instance);

    private Task<OneCSyncRunResult> RunAsync() => CreateService().RunAsync(CancellationToken.None);

    [Fact]
    public async Task Resync_ReplaysAcceptedRecordsOnlyInScope_AndKeepsNormalSyncIncremental()
    {
        var employee = AddSyncedEmployee("000000123", "01001000001");
        var other = AddSyncedEmployee("000000456", "01001000002");
        var last = new DateTime(2027, 1, 31);
        var punches = new[] {
            new Punch { EmployeeId = employee.Id, Timestamp = last.AddHours(18), PunchType = "In" },
            new Punch { EmployeeId = employee.Id, Timestamp = last.AddHours(33), PunchType = "Out" },
            new Punch { EmployeeId = employee.Id, Timestamp = last.AddHours(42), PunchType = "In" },
            new Punch { EmployeeId = employee.Id, Timestamp = last.AddHours(44), PunchType = "Out" },
            new Punch { EmployeeId = other.Id, Timestamp = last.AddHours(18), PunchType = "In" }
        };
        foreach (var p in punches) _repo.AddPunch(p);
        foreach (var id in new[] { employee.Id, other.Id })
            _repo.AddHourAdjustment(new HourAdjustment { EmployeeId = id, Date = last, OvertimeHours = 2 });
        Assert.True((await RunAsync()).Succeeded);
        _repo.AddSchedule(NewSchedule(employee.Id, last, last, 18, 9));
        _oneC.ClearPosts();
        var service = CreateService();
        var filter = new OneCResyncFilter { Month = "2027-01", EmployeeId = employee.Id, Punches = true, Adjustments = true };
        var preview = await service.PreviewResyncAsync(filter, default);
        Assert.Equal(2, preview.Counts.Punches);
        Assert.Equal(1, preview.Counts.Adjustments);
        Assert.Empty(_oneC.SentPunches());
        Assert.Empty(_oneC.SentAdjustments());
        var run = await service.ResyncAsync(filter, "tester", preview.Fingerprint, false, default);
        Assert.Null(run.Error);
        Assert.Equal(3, run.Accepted);
        Assert.Equal(punches.Take(2).Select(p => p.Id.ToString()).Order(), _oneC.SentPunches().Select(p => p.Id).Order());
        Assert.All(_oneC.SentPunches(), p => Assert.False(p.Deleted));
        var adjustment = Assert.Single(_oneC.SentAdjustments());
        Assert.False(adjustment.Deleted);
        Assert.Equal(2, adjustment.OvertimeHours);
        Assert.Equal("tester", Assert.Single(_repo.GetOneCSyncStatus().ResyncHistory).Actor);
        Assert.Equal(5, _repo.GetOneCPunchSyncStates().Count());
        Assert.Equal(2, _repo.GetOneCAdjustmentSyncStates().Count());
        _oneC.ClearPosts();
        Assert.True((await RunAsync()).Succeeded);
        Assert.Empty(_oneC.SentPunches());
        Assert.Empty(_oneC.SentAdjustments());
    }

    [Fact]
    public async Task Resync_RechecksPayrollLock_AndRecordsRejectionWithoutSendingPunches()
    {
        var employee = AddSyncedEmployee("000000123", "01001000001");
        var day = new DateTime(2027, 1, 4);
        _repo.AddPunch(new Punch { EmployeeId = employee.Id, Timestamp = day, PunchType = "In" });
        foreach (var date in new[] { day, day.AddDays(1) })
            _repo.AddHourAdjustment(new HourAdjustment { EmployeeId = employee.Id, Date = date, LateComingHours = 2 });
        var service = CreateService();
        var filter = new OneCResyncFilter { Month = "2027-01", Adjustments = true };
        var preview = await service.PreviewResyncAsync(filter, default);
        _oneC.LockDate = "2027-01-04";
        var stale = await service.ResyncAsync(filter, "tester", preview.Fingerprint, false, default);
        Assert.Equal("OneCResyncChanged", stale.Error);
        Assert.Empty(_oneC.SentAdjustments());
        _oneC.RejectAdjustment = _ => "no_schedule";
        preview = await service.PreviewResyncAsync(filter, default);
        Assert.Equal(1, preview.Counts.Locked);
        var run = await service.ResyncAsync(filter, "tester", preview.Fingerprint, false, default);
        Assert.Equal(1, run.Rejected);
        Assert.Contains("no_schedule", Assert.Single(run.Issues));
        Assert.Equal("2027-01-05", Assert.Single(_oneC.SentAdjustments()).Date);
        Assert.Empty(_oneC.SentPunches());
    }

    [Fact]
    public void KioskAttendance_SplitsAtYearBoundaryAndUsesCompletedSchedulesIncludingBreaks()
    {
        var e = AddSyncedEmployee("1101", "00000001101");
        var jan = new DateTime(2027, 1, 1);
        _repo.AddSchedule(NewSchedule(e.Id, jan.AddDays(-1), jan.AddDays(-1), 18, 9));
        _repo.AddPunch(new Punch { EmployeeId = e.Id, Timestamp = jan.AddHours(9), PunchType = "Out" });
        _repo.AddHourAdjustment(new HourAdjustment { EmployeeId = e.Id, Date = jan, LateComingHours = 2 });
        _repo.AddSchedule(NewSchedule(e.Id, jan.AddDays(1), jan.AddDays(5), 9, 18));
        _repo.AddHourAdjustment(new HourAdjustment { EmployeeId = e.Id, Date = jan.AddDays(1), OvertimeHours = 1 });
        foreach (var (name, offset) in new[] { ("Annual", 2), ("გაცდენა", 3) })
        {
            var type = new VacationType { Name = name, Abbreviation = name };
            _repo.AddVacationType(type);
            _repo.AddVacation(new Vacation { EmployeeId = e.Id, VacationTypeId = type.Id,
                StartDate = jan.AddDays(offset), EndDate = jan.AddDays(offset) });
        }
        var calculator = new KioskAttendanceCalculator(_repo, jan.AddDays(5).AddHours(12));
        var (previous, current) = calculator.Calculate(e);
        Assert.Equal(new KioskAttendanceMonth("2026-12", new(0, 13), 0, 0), previous);
        Assert.Equal(new KioskAttendanceMonth("2027-01", new(19, 0), 1, 3), current);
    }

    [Fact]
    public void EmployeesApi_UsesVacationReportBalanceWhenExchangeIsOff()
    {
        var settings = _repo.GetAdministrationSettings();
        settings.OneCExchangeEnabled = false;
        _repo.SaveAdministrationSettings(settings);
        var employee = new Employee { FullName = "Test", UniqueId = "1001", PersonalId = "00000001001",
            VacationsPerYear = 20, OneCVacationLeft = 3.5m };
        _repo.AddEmployee(employee);
        var date = new DateTime(DateTime.Today.Year, 12, 20);
        foreach (var excluded in new[] { false, true })
        {
            var type = new VacationType { Name = excluded ? "Sick" : "Annual", Abbreviation = excluded ? "S" : "A",
                DoesNotCountAsUsedVacations = excluded };
            _repo.AddVacationType(type);
            _repo.AddVacation(new Vacation { EmployeeId = employee.Id, VacationTypeId = type.Id,
                StartDate = date, EndDate = date.AddDays(3), VacationDays = 3 });
            date = date.AddDays(5);
        }
        var controller = new PunchServerMVC.Controllers.EmployeesController(_repo, null!, null!, null!, null!, null!);
        var result = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(controller.GetEmployees());
        var json = JsonSerializer.SerializeToElement(result.Value, JsonSerializerOptions.Web);
        Assert.Equal(17m, json[0].GetProperty("leaveBalance").GetDecimal());
    }

    [Fact]
    public void EmployeesApi_ReturnsFractionalZeroAndMissingLeaveBalances()
    {
        var controller = new PunchServerMVC.Controllers.EmployeesController(_repo, null!, null!, null!, null!, null!);
        foreach (var (code, balance) in new (string, decimal?)[] { ("1001", 3.5m), ("1002", 0m), ("1003", null) })
            _repo.AddEmployee(new Employee { FullName = "Test", UniqueId = code, PersonalId = code.PadLeft(11, '0'), OneCVacationLeft = balance });

        var result = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(controller.GetEmployees());
        var json = JsonSerializer.SerializeToElement(result.Value, JsonSerializerOptions.Web);
        var balances = json.EnumerateArray().ToDictionary(e => e.GetProperty("uniqueId").GetString()!,
            e => e.GetProperty("leaveBalance").Deserialize<decimal?>());
        foreach (var key in new[] { "previousMonth", "currentMonth" })
        {
            var month = json[0].GetProperty(key);
            Assert.Equal(0, month.GetProperty("workedHours").GetProperty("total").GetDecimal());
            Assert.Equal(0, month.GetProperty("usedVacationDays").GetInt32());
            Assert.Equal(0, month.GetProperty("absentDays").GetInt32());
        }
        Assert.Equal(3.5m, balances["1001"]);
        Assert.Equal(0m, balances["1002"]);
        Assert.Null(balances["1003"]);
    }

    [Fact]
    public void ClosedPayroll_UsesInclusiveDates_AndRefreshesAfterResolution()
    {
        var employee = AddSyncedEmployee("000000123", "01001000001");
        var day = new DateTime(2026, 11, 30);
        var now = day.AddDays(4);
        _repo.AddSchedule(NewSchedule(employee.Id, day.AddDays(-1), day.AddDays(1), 9, 18));
        _repo.AddPunch(new Punch { EmployeeId = employee.Id, Timestamp = day.AddHours(10), PunchType = "In" });
        var status = new OneCSyncStatus { StartDate = day, LockDate = day.AddDays(-1) };
        var review = new ClosedAttendanceReview(_repo);
        review.Refresh(status, now, default);
        Assert.Null(status.AttendanceCheck);
        status.LockDate = day;
        review.Refresh(status, now, default);
        _repo.SaveOneCSyncStatus(status);
        status = _repo.GetOneCSyncStatus();
        Assert.Equal(2, status.AttendanceCheck!.MonthlyCounts["2026-11"]);
        var findings = review.ReadMonth(status.AttendanceCheck, day, now).Findings;
        Assert.Contains(findings, f => f.Category == "Missing Out");
        Assert.Contains(findings, f => f.Category == "Variance");
        _repo.AddVarianceResolution(new VarianceResolution { EmployeeId = employee.Id, Date = day, PunchType = "In", Status = "Ok" });
        review.Refresh(status, now.AddDays(1), default);
        Assert.Equal(1, status.AttendanceCheck.MonthlyCounts["2026-11"]);
        status.LockDate = day.AddDays(1);
        review.Refresh(status, now.AddDays(1), default);
        Assert.Equal(2, status.AttendanceCheck.MonthlyCounts["2026-12"]);
    }

    [Fact]
    public void ReleaseHistory_IgnoresLegacyStartsAndRestarts_ButRetainsRollback()
    {
        var starts = new[] { null, "A", "A", "B", "B", "A" }
            .Select((version, i) => new AppStartupLog { Id = i, AppVersion = version, StartedAt = DateTime.UnixEpoch.AddDays(i) });
        Assert.Equal(new[] { 5, 3, 1 }, AppRelease.History(starts.Reverse()).Select(s => s.Id));
        Assert.NotEmpty(AppRelease.Version);
        Assert.Equal(DateTimeKind.Utc, AppRelease.BuiltUtc.Kind);
    }

    [Fact]
    public async Task NightlyResync_IsOptIn_AndPersistsOncePerNight()
    {
        var settings = _repo.GetAdministrationSettings();
        var status = _repo.GetOneCSyncStatus();
        var now = OneCExchangeService.TbilisiNow.Date.AddHours(2);
        Assert.False(OneCExchangeService.NightlyDue(settings, status, now));
        settings.OneCNightlyResync = true;
        _repo.SaveAdministrationSettings(settings);
        Assert.True(OneCExchangeService.NightlyDue(settings, status, now));
        Assert.False(OneCExchangeService.NightlyDue(settings, status, now.AddHours(1)));
        await CreateService().ResyncAsync(new OneCResyncFilter { Month = "2027-01", Punches = true }, "System", null, true, default);
        status = _repo.GetOneCSyncStatus();
        Assert.False(OneCExchangeService.NightlyDue(settings, status, now));
        Assert.True(OneCExchangeService.NightlyDue(settings, status, now.AddDays(1)));
        settings.OneCExchangeEnabled = false;
        Assert.False(OneCExchangeService.NightlyDue(settings, status, now.AddDays(1)));
    }

    [Fact]
    public async Task Employees_AreUpsertedByTimesheetNumber_AndMissingOnesDeactivated()
    {
        var existing = new Employee
        {
            FullName = "Old Name",
            PersonalId = "01001000001",
            TimesheetNumber = "000000123",
            UniqueId = "1111",
            PayType = "HourlyPay",
            PhotoUrl = "employee_1.jpg",
            KioskNote = "Hello",
            DepartmentId = 7,
            SubDepartmentId = 8,
            IsActive = false,
            TelephoneNumber = "+995 555 000000"
        };
        var leaver = new Employee { FullName = "Leaver", PersonalId = "01001000002", TimesheetNumber = "000000200", UniqueId = "2222" };
        var withProblem = new Employee { FullName = "Problem", PersonalId = "01001000003", TimesheetNumber = "000000300", UniqueId = "3333" };
        var notFrom1C = new Employee { FullName = "Local only", PersonalId = "01001000004", UniqueId = "4444" };
        foreach (var employee in new[] { existing, leaver, withProblem, notFrom1C })
            _repo.AddEmployee(employee);
        _repo.AddOrganisation(new Organisation { Name = "NRG LLC", OrganisationNumber = "123456789" });

        _oneC.Employees = new
        {
            employees = new object[]
            {
                new
                {
                    code = "000000123", personalId = "01001000001", fullName = "Giorgi Beridze", birthDate = "1990-05-26",
                    gender = "male", phone = "+995 599 111111", email = "g@example.com", organizationCode = "000000001",
                    position = "Storekeeper", hireDate = "2021-03-01", dismissalDate = (string?)null, vacationLeft = 12
                },
                new
                {
                    code = "000000500", personalId = "01001000005", fullName = "New One", birthDate = (string?)null,
                    gender = (string?)null, phone = "", email = "", organizationCode = "000000001",
                    position = "Driver", hireDate = "2027-01-02", dismissalDate = (string?)null, vacationLeft = (decimal?)null
                },
                new
                {
                    code = "000000600", personalId = "01001000006", fullName = "New Two", birthDate = (string?)null,
                    gender = (string?)null, phone = "", email = "", organizationCode = "",
                    position = "", hireDate = "2027-01-03", dismissalDate = (string?)null, vacationLeft = 3.5m
                }
            },
            problems = new[] { new { code = "000000300", fullName = "Problem", personalId = "01001000003", reason = "duplicate_personal_id" } }
        };

        var result = await RunAsync();

        Assert.True(result.Succeeded, result.Error);
        var employees = _repo.GetEmployees().ToList();

        var updated = employees.Single(e => e.Id == existing.Id);
        Assert.Equal("Beridze Giorgi", updated.FullName);
        Assert.Equal(new DateTime(1990, 5, 26), updated.BirthDate);
        Assert.Equal("+995 599 111111", updated.TelephoneNumber);
        Assert.Equal("g@example.com", updated.Email);
        Assert.Equal("Storekeeper", updated.Position);
        Assert.Equal(new DateTime(2021, 3, 1), updated.EmploymentStartDate);
        Assert.Null(updated.EmploymentEndDate);
        Assert.Equal(12m, updated.OneCVacationLeft);
        Assert.True(updated.IsActive);
        var organisation = _repo.GetOrganisations().Single();
        Assert.Equal("000000001", organisation.OneCCode);
        Assert.Equal(organisation.Id, updated.OrganisationId);
        // Punch's own fields are kept.
        Assert.Equal("1111", updated.UniqueId);
        Assert.Equal("HourlyPay", updated.PayType);
        Assert.Equal("employee_1.jpg", updated.PhotoUrl);
        Assert.Equal("Hello", updated.KioskNote);
        Assert.Equal(7, updated.DepartmentId);
        Assert.Equal(8, updated.SubDepartmentId);

        Assert.False(employees.Single(e => e.Id == leaver.Id).IsActive);
        Assert.True(employees.Single(e => e.Id == withProblem.Id).IsActive);
        Assert.True(employees.Single(e => e.Id == notFrom1C.Id).IsActive);

        var newOne = employees.Single(e => e.TimesheetNumber == "000000500");
        var newTwo = employees.Single(e => e.TimesheetNumber == "000000600");
        Assert.Equal("0005", newOne.UniqueId);
        Assert.Equal("0006", newTwo.UniqueId);
        Assert.True(newOne.IsActive);
        Assert.Equal("FixedSalary", newOne.PayType);
        Assert.Null(newOne.TelephoneNumber);
        Assert.Equal(organisation.Id, newOne.OrganisationId);
        Assert.Null(newTwo.OrganisationId);
        Assert.Equal(3.5m, newTwo.OneCVacationLeft);

        Assert.Contains(existing.Id, result.ChangedEmployeeIds);
        Assert.Contains(leaver.Id, result.ChangedEmployeeIds);
        Assert.DoesNotContain(withProblem.Id, result.ChangedEmployeeIds);

        var status = _repo.GetOneCSyncStatus();
        Assert.True(status.LastRunSucceeded);
        Assert.Equal("duplicate_personal_id", Assert.Single(status.EmployeeProblems).Reason);

        // A kiosk code still has to be unique once it is set.
        newOne.UniqueId = "1111";
        Assert.Throws<InvalidOperationException>(() => _repo.UpdateEmployee(newOne));
    }

    [Fact]
    public async Task EmployeeWithSamePersonalIdButNoTimesheetNumber_IsLinkedInsteadOfDuplicated()
    {
        var local = new Employee { FullName = "Giorgi", PersonalId = "01001000001", UniqueId = "1111" };
        _repo.AddEmployee(local);
        _oneC.Employees = new
        {
            employees = new[] { NewEmployee("000000123", "01001000001", "Beridze Giorgi") },
            problems = Array.Empty<object>()
        };

        var result = await RunAsync();

        Assert.True(result.Succeeded, result.Error);
        var employee = Assert.Single(_repo.GetEmployees());
        Assert.Equal(local.Id, employee.Id);
        Assert.Equal("000000123", employee.TimesheetNumber);
        Assert.Equal("1111", employee.UniqueId);
    }

    [Fact]
    public async Task TemplatesAndAbsenceTypes_AreMatchedByNameThenCode_AndMissingOnesCreated()
    {
        _repo.AddTemplate(new ScheduleTemplate { Name = "Day 9-18", Type = "დღე" });
        _repo.AddTemplate(new ScheduleTemplate { Name = "Old template", Type = "Regular" });
        _repo.AddVacationType(new VacationType { Name = "Annual leave", Abbreviation = "AL" });
        _repo.AddVacationType(new VacationType { Name = "Sick", Abbreviation = "S", IntegrationValue = "-3" });

        _oneC.Templates = new
        {
            templates = new[]
            {
                new { code = "000000005", name = "  day 9-18 ", type = "day", supplementary = false },
                new { code = "000000006", name = "Night 20-08", type = "night", supplementary = false }
            }
        };
        _oneC.AbsenceTypes = new
        {
            types = new[]
            {
                new { code = "-1", name = "ANNUAL LEAVE", abbreviation = "შ", kind = "vacation", paid = true, reducesVacationBalance = true },
                new { code = "-3", name = "Bulletin", abbreviation = "ბ", kind = "sick", paid = true, reducesVacationBalance = false },
                new { code = "7", name = "Absence", abbreviation = "გ", kind = "absence", paid = false, reducesVacationBalance = false }
            }
        };

        var result = await RunAsync();

        Assert.True(result.Succeeded, result.Error);
        var templates = _repo.GetTemplates().ToList();
        Assert.Equal(3, templates.Count);
        var matched = templates.Single(t => t.OneCCode == "000000005");
        Assert.Equal("დღე", matched.Type);
        var created = templates.Single(t => t.OneCCode == "000000006");
        Assert.Equal("Night 20-08", created.Name);
        Assert.Equal("Night", created.Type);
        Assert.Null(templates.Single(t => t.Name == "Old template").OneCCode);

        var types = _repo.GetVacationTypes().ToList();
        Assert.Equal(3, types.Count);
        var annual = types.Single(t => t.Name == "Annual leave");
        Assert.Equal("-1", annual.OneCCode);
        Assert.Equal("-1", annual.IntegrationValue);
        Assert.Equal("-3", types.Single(t => t.Name == "Sick").OneCCode);
        var absence = types.Single(t => t.OneCCode == "7");
        Assert.Equal("Absence", absence.Name);
        Assert.Equal("გ", absence.Abbreviation);
        Assert.Equal("7", absence.IntegrationValue);
        Assert.True(absence.DoesNotCountAsUsedVacations);

        // The second run finds everything by code and creates nothing.
        result = await RunAsync();
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(3, _repo.GetTemplates().Count());
        Assert.Equal(3, _repo.GetVacationTypes().Count());
    }

    [Fact]
    public async Task Schedules_AreReplacedInsideTheWindowOnly()
    {
        var employee = AddSyncedEmployee("000000123", "01001000001");
        var other = new Employee { FullName = "Not in 1C", PersonalId = "01001000009", UniqueId = "9" };
        _repo.AddEmployee(other);
        _repo.AddTemplate(new ScheduleTemplate { Name = "Day", Type = "Day shift" });
        _oneC.Templates = new { templates = new[] { new { code = "T1", name = "Day", type = "day", supplementary = false } } };

        // Weekly schedule crossing the window start: keeps the days before it.
        var crossing = NewSchedule(employee.Id, new DateTime(2026, 12, 28), new DateTime(2027, 1, 10), 9, 18);
        // Fully inside, not in 1C any more: deleted.
        var stale = NewSchedule(employee.Id, new DateTime(2027, 1, 20), new DateTime(2027, 1, 20), 10, 19);
        // Outside the window: untouched.
        var after = NewSchedule(employee.Id, new DateTime(2027, 3, 1), new DateTime(2027, 3, 7), 9, 18);
        // Employee that 1C does not send: untouched.
        var foreign = NewSchedule(other.Id, new DateTime(2027, 1, 5), new DateTime(2027, 1, 5), 9, 18);
        foreach (var schedule in new[] { crossing, stale, after, foreign })
            _repo.AddSchedule(schedule);

        _oneC.Schedules = new
        {
            from = "2027-01-01",
            to = "2027-02-28",
            schedules = new object[]
            {
                new { employeeCode = "000000123", date = "2027-01-04", templateCode = "T1", type = "day", start = "2027-01-04T09:00:00", end = "2027-01-04T18:00:00", breakMinutes = 60 },
                new { employeeCode = "000000123", date = "2027-01-05", templateCode = "", type = "night", start = "2027-01-05T20:00:00", end = "2027-01-06T08:00:00", breakMinutes = 30 },
                new { employeeCode = "000000999", date = "2027-01-05", templateCode = "T1", type = "day", start = "2027-01-05T09:00:00", end = "2027-01-05T18:00:00", breakMinutes = 60 }
            }
        };

        var result = await RunAsync();

        Assert.True(result.Succeeded, result.Error);
        var schedules = _repo.GetSchedules().ToList();
        var mine = schedules.Where(s => s.EmployeeId == employee.Id).OrderBy(s => s.StartDate).ToList();
        Assert.Equal(4, mine.Count);

        Assert.Equal(crossing.Id, mine[0].Id);
        Assert.Equal(new DateTime(2026, 12, 28), mine[0].StartDate.Date);
        Assert.Equal(new DateTime(2026, 12, 31), mine[0].EndDate.Date);

        var day = mine[1];
        Assert.Equal(new DateTime(2027, 1, 4), day.StartDate.Date);
        Assert.Equal(day.StartDate.Date, day.EndDate.Date);
        Assert.Equal(new[] { DayOfWeek.Monday }, day.Days);
        Assert.Equal(new TimeSpan(9, 0, 0), day.ShiftStart);
        Assert.Equal(new TimeSpan(18, 0, 0), day.ShiftEnd);
        Assert.Equal(60, day.BreakMinutes);
        Assert.Equal("Day shift", day.ScheduleType);
        Assert.Equal(_repo.GetTemplates().Single(t => t.OneCCode == "T1").Id, day.ScheduleTemplateId);

        var night = mine[2];
        Assert.Equal(new DateTime(2027, 1, 5), night.StartDate.Date);
        Assert.Equal(new TimeSpan(20, 0, 0), night.ShiftStart);
        Assert.Equal(new TimeSpan(8, 0, 0), night.ShiftEnd);
        Assert.True(night.ShiftEnd < night.ShiftStart);
        Assert.Equal("Night", night.ScheduleType);
        Assert.Null(night.ScheduleTemplateId);

        Assert.Equal(after.Id, mine[3].Id);
        Assert.DoesNotContain(schedules, s => s.Id == stale.Id);
        Assert.Contains(schedules, s => s.Id == foreign.Id);

        // Unchanged 1C data keeps the same records on the next run.
        var idsBefore = mine.Select(s => s.Id).ToList();
        result = await RunAsync();
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(idsBefore, _repo.GetSchedules().Where(s => s.EmployeeId == employee.Id).OrderBy(s => s.StartDate).Select(s => s.Id).ToList());
    }

    [Fact]
    public async Task Absences_AreReplacedInsideTheWindowOnly()
    {
        var employee = AddSyncedEmployee("000000123", "01001000001");
        var annual = new VacationType { Name = "Annual", Abbreviation = "A" };
        _repo.AddVacationType(annual);
        _oneC.AbsenceTypes = new { types = new[] { new { code = "-1", name = "Annual", abbreviation = "A", kind = "vacation", paid = true, reducesVacationBalance = true } } };

        var crossing = new Vacation { EmployeeId = employee.Id, VacationTypeId = annual.Id, StartDate = new DateTime(2026, 12, 28), EndDate = new DateTime(2027, 1, 3), VacationDays = 5, IsActive = true };
        var stale = new Vacation { EmployeeId = employee.Id, VacationTypeId = annual.Id, StartDate = new DateTime(2027, 2, 1), EndDate = new DateTime(2027, 2, 3), VacationDays = 3, IsActive = true };
        var before = new Vacation { EmployeeId = employee.Id, VacationTypeId = annual.Id, StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 2), VacationDays = 2, IsActive = true };
        foreach (var vacation in new[] { crossing, stale, before })
            _repo.AddVacation(vacation);

        _oneC.Absences = new
        {
            from = "2027-01-01",
            to = "2027-02-28",
            absences = new object[]
            {
                new { employeeCode = "000000123", typeCode = "-1", startDate = "2027-01-10", endDate = "2027-01-14", days = 5 }
            }
        };

        var result = await RunAsync();

        Assert.True(result.Succeeded, result.Error);
        var vacations = _repo.GetVacations().Where(v => v.EmployeeId == employee.Id).OrderBy(v => v.StartDate).ToList();
        Assert.Equal(3, vacations.Count);
        Assert.Equal(before.Id, vacations[0].Id);
        Assert.Equal(crossing.Id, vacations[1].Id);
        Assert.Equal(new DateTime(2026, 12, 31), vacations[1].EndDate.Date);
        Assert.Equal(4, vacations[1].VacationDays);
        Assert.Equal(new DateTime(2027, 1, 10), vacations[2].StartDate.Date);
        Assert.Equal(new DateTime(2027, 1, 14), vacations[2].EndDate.Date);
        Assert.Equal(5, vacations[2].VacationDays);
        Assert.Equal(annual.Id, vacations[2].VacationTypeId);
    }

    [Fact]
    public async Task Holidays_AreCreatedKeptAndDeletedWithinTheRange()
    {
        _repo.AddHoliday(new Holiday { Date = new DateTime(2027, 1, 1), Name = "New Year", KioskIdleNote = "Happy new year", KioskNoteActive = true });
        _repo.AddHoliday(new Holiday { Date = new DateTime(2027, 5, 5), Name = "Removed in 1C" });
        _repo.AddHoliday(new Holiday { Date = new DateTime(2025, 1, 1), Name = "Out of range" });

        _oneC.Holidays = new { from = "2027-01-01", to = "2028-12-31", holidays = new[] { "2027-01-01", "2027-01-07" } };

        var result = await RunAsync();

        Assert.True(result.Succeeded, result.Error);
        var holidays = _repo.GetHolidays().OrderBy(h => h.Date).ToList();
        Assert.Equal(3, holidays.Count);
        Assert.Equal("Out of range", holidays[0].Name);
        Assert.Equal("New Year", holidays[1].Name);
        Assert.Equal("Happy new year", holidays[1].KioskIdleNote);
        Assert.True(holidays[1].KioskNoteActive);
        Assert.Equal(new DateTime(2027, 1, 7), holidays[2].Date.Date);
        Assert.Equal("უქმე დღე", holidays[2].Name);
    }

    [Fact]
    public async Task NewHoliday_CopiesPreviousDesignAndKeepsEditsOnLaterSyncs()
    {
        var previous = new Holiday
        {
            Date = new DateTime(2026, 1, 7), Name = "Previous holiday",
            KioskNoteActive = true, KioskIdleNote = "Main", KioskIdleSubText = "Footer",
            KioskIdleNoteFontFamily = "Arial", KioskIdleNoteFontSize = 50, KioskIdleNoteTextStyle = "Italic",
            KioskIdleSubTextFontFamily = "Tahoma", KioskIdleSubTextFontSize = 22, KioskIdleSubTextTextStyle = "Bold",
            KioskIdleNoteImageUrl = "/kiosk_images/design.png", KioskBackgroundColor = "#123456"
        };
        _repo.AddHoliday(previous);
        _oneC.Holidays = new { from = "2027-01-01", to = "2028-12-31", holidays = new[] { "2027-01-07" } };

        Assert.True((await RunAsync()).Succeeded);
        var current = Assert.Single(_repo.GetHolidays(), h => h.Date.Year == 2027);
        Assert.NotEqual(previous.Id, current.Id);
        Assert.Equal(previous.Name, current.Name);
        Assert.Equal(previous.Id, current.KioskDesignSourceId);
        Assert.Equal(previous.KioskNoteActive, current.KioskNoteActive);
        Assert.Equal(previous.KioskIdleNote, current.KioskIdleNote);
        Assert.Equal(previous.KioskIdleSubText, current.KioskIdleSubText);
        Assert.Equal(previous.KioskIdleNoteFontFamily, current.KioskIdleNoteFontFamily);
        Assert.Equal(previous.KioskIdleNoteFontSize, current.KioskIdleNoteFontSize);
        Assert.Equal(previous.KioskIdleNoteTextStyle, current.KioskIdleNoteTextStyle);
        Assert.Equal(previous.KioskIdleSubTextFontFamily, current.KioskIdleSubTextFontFamily);
        Assert.Equal(previous.KioskIdleSubTextFontSize, current.KioskIdleSubTextFontSize);
        Assert.Equal(previous.KioskIdleSubTextTextStyle, current.KioskIdleSubTextTextStyle);
        Assert.Equal(previous.KioskIdleNoteImageUrl, current.KioskIdleNoteImageUrl);
        Assert.Equal(previous.KioskBackgroundColor, current.KioskBackgroundColor);

        current.KioskIdleNote = "Edited";
        _repo.UpdateHoliday(current);
        Assert.True((await RunAsync()).Succeeded);
        Assert.Equal("Edited", _repo.GetHolidayById(current.Id)!.KioskIdleNote);
        Assert.Equal("Main", _repo.GetHolidayById(previous.Id)!.KioskIdleNote);
    }

    [Fact]
    public async Task Punches_AreSentOnceUntilChanged_AndDeletionsAreReplayed()
    {
        var employee = AddSyncedEmployee("000000123", "01001000001");
        var noCode = new Employee { FullName = "No code", PersonalId = "01001000008", UniqueId = "8" };
        _repo.AddEmployee(noCode);
        File.WriteAllBytes(Path.Combine(_imagesFolder, "1_20270104_085712.jpg"), new byte[] { 1, 2, 3 });

        var first = new Punch { EmployeeId = employee.Id, Timestamp = new DateTime(2027, 1, 4, 8, 57, 12), PunchType = "In", ImageUrl = "1_20270104_085712.jpg", CreatedAt = new DateTime(2027, 1, 4, 8, 57, 13) };
        var second = new Punch { EmployeeId = employee.Id, Timestamp = new DateTime(2027, 1, 4, 18, 2, 0), PunchType = "Out", IsManualCreated = true, Note = "Forgot" };
        var beforeStart = new Punch { EmployeeId = employee.Id, Timestamp = new DateTime(2026, 12, 31, 9, 0, 0), PunchType = "In" };
        var foreign = new Punch { EmployeeId = noCode.Id, Timestamp = new DateTime(2027, 1, 4, 9, 0, 0), PunchType = "In" };
        foreach (var punch in new[] { first, second, beforeStart, foreign })
            _repo.AddPunch(punch);
        _oneC.LoadPhotos = true;

        var result = await RunAsync();

        Assert.True(result.Succeeded, result.Error);
        var sent = _oneC.SentPunches();
        Assert.Equal(new[] { first.Id.ToString(), second.Id.ToString() }, sent.Select(p => p.Id).OrderBy(id => int.Parse(id)).ToArray());
        Assert.Single(_oneC.PunchRequests); // batch size 2: both punches in one request
        var firstSent = sent.Single(p => p.Id == first.Id.ToString());
        Assert.Equal("000000123", firstSent.EmployeeCode);
        Assert.Equal("in", firstSent.Type);
        Assert.Equal(OneCTime.FormatDateTime(_repo.GetPunchById(first.Id)!.Timestamp), firstSent.Time);
        Assert.Equal("http://punch-host:5067/punch_images/1_20270104_085712.jpg", firstSent.PhotoUrl);
        Assert.Equal(Convert.ToBase64String(new byte[] { 1, 2, 3 }), firstSent.Photo);
        Assert.False(firstSent.Deleted);
        var secondSent = sent.Single(p => p.Id == second.Id.ToString());
        Assert.True(secondSent.Manual);
        Assert.Equal("Forgot", secondSent.Comment);
        Assert.Null(secondSent.Photo);

        // Nothing changed: nothing is sent.
        _oneC.ClearPosts();
        result = await RunAsync();
        Assert.True(result.Succeeded, result.Error);
        Assert.Empty(_oneC.SentPunches());

        // An edited punch is sent again, without the photo 1C already has.
        var stored = _repo.GetPunchById(first.Id)!;
        stored.Timestamp = stored.Timestamp.AddMinutes(-2);
        stored.IsManualEdited = true;
        _repo.UpdatePunch(stored);
        _repo.DeletePunch(second.Id);
        _oneC.ClearPosts();
        result = await RunAsync();
        Assert.True(result.Succeeded, result.Error);
        sent = _oneC.SentPunches();
        Assert.Equal(2, sent.Count);
        var edited = sent.Single(p => p.Id == first.Id.ToString());
        Assert.True(edited.Edited);
        Assert.False(edited.Deleted);
        Assert.Null(edited.Photo);
        var deleted = sent.Single(p => p.Id == second.Id.ToString());
        Assert.True(deleted.Deleted);
        Assert.Equal(secondSent.Time, deleted.Time);
        Assert.Equal("out", deleted.Type);
        Assert.Equal("000000123", deleted.EmployeeCode);
        Assert.DoesNotContain(_repo.GetOneCPunchSyncStates(), s => s.Id == second.Id);

        // A deletion that went through is not sent again.
        _oneC.ClearPosts();
        result = await RunAsync();
        Assert.True(result.Succeeded, result.Error);
        Assert.Empty(_oneC.SentPunches());
    }

    [Fact]
    public async Task FirstSyncPreview_ShowsChangesWithoutWritingOrPosting()
    {
        var employee = AddSyncedEmployee("000000123", "01001000001");
        var date = new DateTime(2027, 1, 4);
        var schedule = NewSchedule(employee.Id, date, date, 9, 18);
        _repo.AddSchedule(schedule);
        _repo.AddPunch(new Punch { EmployeeId = employee.Id, Timestamp = date.AddHours(9), PunchType = "In" });
        _repo.AddEmployee(new Employee { FullName = "Missing in 1C", PersonalId = "01001000002", TimesheetNumber = "OLD" });
        _oneC.Employees = new
        {
            employees = new[] { NewEmployee("000000123", "01001000001", "Giorgi Beridze") }
        };
        var settings = _repo.GetAdministrationSettings();
        settings.OneCExchangeEnabled = false;
        _repo.SaveAdministrationSettings(settings);

        using var client = new HttpClient(_oneC);
        var preview = await OneCExchangePreview.RunAsync(_repo, client, NullLogger.Instance, CancellationToken.None);

        Assert.True(preview.Run.Succeeded, preview.Run.Error);
        Assert.Contains(preview.Changes, c => c.Category == "Schedule" && c.Action == "Deleted");
        Assert.Contains(preview.Changes, c => c.Category == "Employee" && c.Action == "Deactivated");
        var updated = Assert.Single(preview.Changes, c => c.Category == "Employee" && c.Action == "Updated");
        Assert.Contains(updated.Fields, f => f.Name == "FullName" && f.Changed &&
            f.Before == employee.FullName && f.After == "Beridze Giorgi");
        Assert.Contains(updated.Fields, f => f.Name == "TimesheetNumber" && !f.Changed);
        Assert.Contains(updated.Fields, f => f.Name == "PersonalId" && f.Before == "Hidden" && f.After == "Hidden");
        Assert.Equal(schedule.Id, Assert.Single(_repo.GetSchedules()).Id);
        Assert.All(_repo.GetEmployees(), e => Assert.True(e.IsActive));
        Assert.Equal(employee.FullName, _repo.GetEmployees().Single(e => e.Id == employee.Id).FullName);
        Assert.Empty(_oneC.SentPunches());
        Assert.Empty(_oneC.SentAdjustments());
        Assert.Null(_repo.GetOneCSyncStatus().LastRunStartedAt);
        Assert.False(_repo.GetAdministrationSettings().OneCExchangeEnabled);
    }

    [Fact]
    public async Task Calendar_ShowsPreviousNightAfterSyncTrimsScheduleAtDecemberBoundary()
    {
        var employee = AddSyncedEmployee("000000123", "01001000001");
        var first = new DateTime(2026, 12, 1);
        var night = NewSchedule(employee.Id, first.AddDays(-1), first.AddDays(2), 18, 9);
        night.ScheduleType = "Night";
        _repo.AddSchedule(night);
        _oneC.StartDate = "2026-12-01";
        _oneC.LockDate = "2026-11-30";
        _oneC.Schedules = new { from = "2026-12-01", to = "2026-12-31", schedules = Array.Empty<object>() };

        var run = await RunAsync();
        Assert.True(run.Succeeded, run.Error);
        Assert.Equal(first.AddDays(-1), Assert.Single(_repo.GetSchedules()).EndDate);
        var calendar = _repo.GetCalendarEntriesForMonth(2026, 12, employee.Id, null, null);
        var entry = Assert.Single(calendar[first]);
        Assert.True(entry.IsScheduleContinuation);
        Assert.Equal(TimeSpan.Zero, entry.ScheduleStart);
        Assert.Equal(TimeSpan.FromHours(9), entry.ScheduleEnd);
        Assert.Equal(night.Id, entry.ScheduleId);
        Assert.False(calendar.ContainsKey(first.AddDays(-1)));
    }

    [Fact]
    public async Task Preview_ComparesDailyShiftsInsteadOfReportingNovemberCutoff()
    {
        var employee = AddSyncedEmployee("000000123", "01001000001");
        var end = new DateTime(2026, 12, 31);
        _repo.AddSchedule(NewSchedule(employee.Id, new DateTime(2026, 11, 1), end, 9, 18));
        _oneC.Schedules = new
        {
            from = "2026-12-01", to = "2026-12-03",
            schedules = new[]
            {
                new { employeeCode = "000000123", date = "2026-12-01", type = "day", start = "2026-12-01T09:00:00", end = "2026-12-01T18:00:00" },
                new { employeeCode = "000000123", date = "2026-12-02", type = "day", start = "2026-12-02T09:00:00", end = "2026-12-02T17:00:00" }
            }
        };
        using var client = new HttpClient(_oneC);
        var preview = await OneCExchangePreview.RunAsync(_repo, client, NullLogger.Instance, default);
        Assert.True(preview.Run.Succeeded, preview.Run.Error);
        var changes = preview.Changes.Where(c => c.Category == "Schedule").ToList();
        Assert.Equal(2, changes.Count);
        var updated = Assert.Single(changes, c => c.Action == "Updated");
        Assert.Contains("2026-12-02", updated.Record);
        Assert.Equal("ShiftEnd", Assert.Single(updated.Fields, f => f.Changed).Name);
        Assert.Contains("2026-12-03", Assert.Single(changes, c => c.Action == "Deleted").Record);
        Assert.Equal(end, Assert.Single(_repo.GetSchedules()).EndDate);
    }

    [Fact]
    public async Task Preview_SkipsOnlyScheduleDeletionsCoveredByLocalOrIncomingAbsence()
    {
        var employee = AddSyncedEmployee("000000123", "01001000001");
        var start = new DateTime(2027, 1, 4);
        _repo.AddSchedule(NewSchedule(employee.Id, start, start.AddDays(2), 9, 18));
        var type = new VacationType { Name = "Absence", Abbreviation = "ABS", OneCCode = "-1" };
        _repo.AddVacationType(type);
        _repo.AddVacation(new Vacation { EmployeeId = employee.Id, VacationTypeId = type.Id,
            StartDate = start, EndDate = start, VacationDays = 1 });
        _oneC.AbsenceTypes = new { types = new[] { new { code = "-1", name = "Absence", abbreviation = "ABS" } } };
        _oneC.Absences = new
        {
            from = "2027-01-01", to = "2027-02-28",
            absences = new[] { new { employeeCode = "000000123", typeCode = "-1",
                startDate = "2027-01-05", endDate = "2027-01-05", days = 1 } }
        };
        using var client = new HttpClient(_oneC);
        var preview = await OneCExchangePreview.RunAsync(_repo, client, NullLogger.Instance, default);
        Assert.True(preview.Run.Succeeded, preview.Run.Error);
        var deletion = Assert.Single(preview.Changes, c => c.Category == "Schedule");
        Assert.Equal("Deleted", deletion.Action);
        Assert.Contains("2027-01-06", deletion.Record);
        Assert.Contains(preview.Changes, c => c.Category == "Absence");
    }

    [Fact]
    public async Task Preview_ComparesVacationCoverageAcrossRangeAndDailyRecords()
    {
        var employee = AddSyncedEmployee("000000123", "01001000001");
        var type = new VacationType { Name = "Annual", Abbreviation = "A", OneCCode = "-1" };
        _repo.AddVacationType(type);
        _repo.AddVacation(new Vacation
        {
            EmployeeId = employee.Id, VacationTypeId = type.Id,
            StartDate = new DateTime(2027, 1, 8), EndDate = new DateTime(2027, 1, 13),
            VacationDays = 3, IsActive = true
        });
        _repo.AddHoliday(new Holiday { Date = new DateTime(2027, 1, 11), Name = "Holiday", IsActive = true });
        _oneC.Holidays = new { from = "2027-01-01", to = "2028-12-31", holidays = new[] { "2027-01-11" } };
        _oneC.AbsenceTypes = new { types = new[] { new { code = "-1", name = "Annual", abbreviation = "A" } } };

        object Absences(params string[] dates) => new
        {
            from = "2027-01-01", to = "2027-02-28",
            absences = dates.Select(date => new
            {
                employeeCode = "000000123", typeCode = "-1", startDate = date, endDate = date, days = 1
            })
        };

        using var client = new HttpClient(_oneC);
        _oneC.Absences = Absences("2027-01-08", "2027-01-12", "2027-01-13");
        var preview = await OneCExchangePreview.RunAsync(_repo, client, NullLogger.Instance, CancellationToken.None);
        Assert.True(preview.Run.Succeeded, preview.Run.Error);
        Assert.DoesNotContain(preview.Changes, change => change.Category == "Absence");

        _oneC.Absences = Absences("2027-01-08", "2027-01-12");
        preview = await OneCExchangePreview.RunAsync(_repo, client, NullLogger.Instance, CancellationToken.None);
        Assert.True(preview.Run.Succeeded, preview.Run.Error);
        var difference = Assert.Single(preview.Changes, change => change.Category == "Absence");
        Assert.Equal("Deleted", difference.Action);
        Assert.Equal("2027-01-13 | Annual | 1 day(s)", Assert.Single(difference.Fields).Before);
    }

    [Fact]
    public async Task ScheduleAddedOrChanged_ResendsSamePunchIdsUntilAccepted()
    {
        var employee = AddSyncedEmployee("000000123", "01001000001");
        var arrival = new Punch { EmployeeId = employee.Id, Timestamp = new DateTime(2027, 1, 4, 18, 0, 0), PunchType = "In" };
        var departure = new Punch { EmployeeId = employee.Id, Timestamp = new DateTime(2027, 1, 5, 9, 0, 0), PunchType = "Out" };
        var laterDeparture = new Punch { EmployeeId = employee.Id, Timestamp = new DateTime(2027, 1, 5, 19, 0, 0), PunchType = "Out" };
        foreach (var punch in new[] { arrival, departure, laterDeparture })
            _repo.AddPunch(punch);

        Assert.True((await RunAsync()).Succeeded);
        Assert.Equal(3, _oneC.SentPunches().Count);

        object NightSchedule(int breakMinutes) => new
        {
            from = "2027-01-01", to = "2027-02-28",
            schedules = new[]
            {
                new { employeeCode = "000000123", date = "2027-01-04", type = "night", start = "2027-01-04T18:00:00", end = "2027-01-05T09:00:00", breakMinutes }
            }
        };
        var expectedIds = new[] { arrival.Id.ToString(), departure.Id.ToString() }.OrderBy(id => id);

        _oneC.Schedules = NightSchedule(60);
        _oneC.ClearPosts();
        Assert.True((await RunAsync()).Succeeded);
        Assert.Equal(expectedIds, _oneC.SentPunches().Select(p => p.Id).OrderBy(id => id));

        _oneC.Schedules = NightSchedule(90);
        _oneC.RejectPunch = p => p.Id == departure.Id.ToString() ? "write_failed" : null;
        _oneC.ClearPosts();
        Assert.True((await RunAsync()).Succeeded);
        Assert.Equal(expectedIds, _oneC.SentPunches().Select(p => p.Id).OrderBy(id => id));

        _oneC.RejectPunch = _ => null;
        _oneC.ClearPosts();
        Assert.True((await RunAsync()).Succeeded);
        Assert.Equal(departure.Id.ToString(), Assert.Single(_oneC.SentPunches()).Id);

        _oneC.ClearPosts();
        Assert.True((await RunAsync()).Succeeded);
        Assert.Empty(_oneC.SentPunches());
    }

    [Fact]
    public async Task RejectedPunch_IsRecorded_AndRetriedOnlyAfterItChanges()
    {
        var employee = AddSyncedEmployee("000000123", "01001000001");
        var punch = new Punch { EmployeeId = employee.Id, Timestamp = new DateTime(2027, 1, 4, 8, 0, 0), PunchType = "Unknown" };
        _repo.AddPunch(punch);
        _oneC.RejectPunch = p => p.Type is "in" or "out" ? null : "bad_type";

        var result = await RunAsync();

        Assert.True(result.Succeeded, result.Error);
        var state = Assert.Single(_repo.GetOneCPunchSyncStates());
        Assert.False(state.Accepted);
        Assert.Equal("bad_type", state.Reason);
        Assert.Contains("\"type\":\"unknown\"", state.SentPayload);

        _oneC.ClearPosts();
        await RunAsync();
        Assert.Empty(_oneC.SentPunches());

        var stored = _repo.GetPunchById(punch.Id)!;
        stored.PunchType = "In";
        _repo.UpdatePunch(stored);
        _oneC.ClearPosts();
        await RunAsync();
        Assert.Single(_oneC.SentPunches());
        state = Assert.Single(_repo.GetOneCPunchSyncStates());
        Assert.True(state.Accepted);
        Assert.Null(state.Reason);
    }

    [Fact]
    public async Task Adjustments_AreSentPerEmployeeAndDay_SkippingLockedDays_AndDeletionsAreSent()
    {
        var employee = AddSyncedEmployee("000000123", "01001000001");
        _oneC.LockDate = "2027-01-03";
        var locked = new HourAdjustment { EmployeeId = employee.Id, Date = new DateTime(2027, 1, 3), OvertimeHours = 4, CreatedAt = DateTime.UtcNow };
        var overtime = new HourAdjustment { EmployeeId = employee.Id, Date = new DateTime(2027, 1, 4), OvertimeHours = 2, CreatedAt = DateTime.UtcNow };
        var late = new HourAdjustment { EmployeeId = employee.Id, Date = new DateTime(2027, 1, 5), LateComingHours = 1, CreatedAt = DateTime.UtcNow };
        foreach (var adjustment in new[] { locked, overtime, late })
            _repo.AddHourAdjustment(adjustment);

        var result = await RunAsync();

        Assert.True(result.Succeeded, result.Error);
        var sent = _oneC.SentAdjustments().OrderBy(a => a.Date).ToList();
        Assert.Equal(2, sent.Count);
        Assert.Equal("2027-01-04", sent[0].Date);
        Assert.Equal("000000123", sent[0].EmployeeCode);
        Assert.Equal(2, sent[0].OvertimeHours);
        Assert.Equal(0, sent[0].LateHours);
        Assert.Equal("2027-01-05", sent[1].Date);
        Assert.Equal(0, sent[1].OvertimeHours);
        Assert.Equal(1, sent[1].LateHours);

        _oneC.ClearPosts();
        await RunAsync();
        Assert.Empty(_oneC.SentAdjustments());

        _repo.DeleteHourAdjustment(late.Id);
        var storedOvertime = _repo.GetHourAdjustmentById(overtime.Id)!;
        storedOvertime.OvertimeHours = 3;
        _repo.UpdateHourAdjustment(storedOvertime);
        _oneC.ClearPosts();
        await RunAsync();
        sent = _oneC.SentAdjustments().OrderBy(a => a.Date).ToList();
        Assert.Equal(2, sent.Count);
        Assert.Equal(3, sent[0].OvertimeHours);
        Assert.False(sent[0].Deleted);
        Assert.Equal("2027-01-05", sent[1].Date);
        Assert.True(sent[1].Deleted);
        Assert.Single(_repo.GetOneCAdjustmentSyncStates());
    }

    [Fact]
    public async Task DisabledIn1C_StopsAfterSettings()
    {
        AddSyncedEmployee("000000123", "01001000001");
        _oneC.Enabled = false;

        var result = await RunAsync();

        Assert.True(result.Succeeded);
        Assert.Equal(new[] { "settings" }, _oneC.Requests.Distinct().ToArray());
    }

    [Fact]
    public void OneCTime_WritesTheLocalWallClockWithoutOffset()
    {
        var utc = new DateTime(2027, 1, 4, 4, 57, 12, DateTimeKind.Utc);
        var local = utc.ToLocalTime();
        var expected = local.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

        // What LiteDB returns (Kind=Local) and a UTC stamp of the same instant give the same text.
        Assert.Equal(expected, OneCTime.FormatDateTime(utc));
        Assert.Equal(expected, OneCTime.FormatDateTime(local));
        Assert.Equal("2027-01-04T08:57:12", OneCTime.FormatDateTime(new DateTime(2027, 1, 4, 8, 57, 12, DateTimeKind.Unspecified)));
        if (OneCTime.ServerUsesTbilisiTime)
            Assert.Equal("2027-01-04T08:57:12", OneCTime.FormatDateTime(utc));
        Assert.Equal(new DateTime(2027, 1, 6, 8, 0, 0), OneCTime.ParseDateTime("2027-01-06T08:00:00"));
        Assert.Equal(new DateTime(2027, 1, 6), OneCTime.ParseDate("2027-01-06"));
        Assert.Null(OneCTime.ParseDate(""));
    }

    private Employee AddSyncedEmployee(string code, string personalId)
    {
        var employee = new Employee { FullName = "Employee " + code, PersonalId = personalId, TimesheetNumber = code, UniqueId = code };
        _repo.AddEmployee(employee);
        _oneC.Employees = new
        {
            employees = new[] { NewEmployee(code, personalId, employee.FullName) },
            problems = Array.Empty<object>()
        };
        return employee;
    }

    [Fact]
    public async Task NewEmployees_ExtendTakenKioskCodesAndPreserveManualChanges()
    {
        _repo.AddEmployee(new Employee { FullName = "Local employee", PersonalId = "01001000001", UniqueId = "0123", IsActive = false });
        _oneC.Employees = new
        {
            employees = new[]
            {
                NewEmployee("A", "01001450123", "First"),
                NewEmployee("B", "02001450123", "Second")
            }
        };

        Assert.True((await RunAsync()).Succeeded);
        var first = _repo.GetEmployees().Single(e => e.TimesheetNumber == "A");
        Assert.Equal("50123", first.UniqueId);
        Assert.Equal("450123", _repo.GetEmployees().Single(e => e.TimesheetNumber == "B").UniqueId);

        first.UniqueId = "9999";
        _repo.UpdateEmployee(first);
        Assert.True((await RunAsync()).Succeeded);
        Assert.Equal("9999", _repo.GetEmployees().Single(e => e.Id == first.Id).UniqueId);
    }

    [Theory]
    [InlineData(null, "+995", null)]
    [InlineData("+995", "", "+995")]
    [InlineData("+995 555 010101", "+995", null)]
    [InlineData("+995", "+995 555 010101", "+995 555 010101")]
    [InlineData("+995 577 52 51 39", "577525139", "+995 577 52 51 39")]
    [InlineData("577525139", "+995 577 52 51 39", "577525139")]
    [InlineData("577525139", "+995 577 52 51 40", "+995 577 52 51 40")]
    public async Task EmployeePhone_PreservesStoredValueWhenNumbersMatch(
        string? storedPhone, string incomingPhone, string? expectedPhone)
    {
        var employee = AddSyncedEmployee("000000123", "01001000001");
        employee.TelephoneNumber = storedPhone;
        _repo.UpdateEmployee(employee);
        _oneC.Employees = new
        {
            employees = new[] { NewEmployee("000000123", "01001000001", "Giorgi Beridze", incomingPhone) }
        };

        Assert.True((await RunAsync()).Succeeded);
        Assert.Equal(expectedPhone, _repo.GetEmployees().Single(e => e.Id == employee.Id).TelephoneNumber);
    }

    private static object NewEmployee(string code, string personalId, string fullName, string phone = "")
    {
        return new
        {
            code, personalId, fullName, birthDate = (string?)null, gender = (string?)null, phone, email = "",
            organizationCode = "", position = "", hireDate = "2020-01-01", dismissalDate = (string?)null, vacationLeft = (decimal?)null
        };
    }

    [Fact]
    public async Task InvalidReplacementRows_PreserveLocalSchedulesAbsencesAndHolidays()
    {
        var employee = AddSyncedEmployee("000000123", "01001012345");
        var date = new DateTime(2027, 1, 4);
        _repo.AddSchedule(NewSchedule(employee.Id, date, date, 9, 18));
        var type = new VacationType { Name = "Leave", Abbreviation = "L" };
        _repo.AddVacationType(type);
        _repo.AddVacation(new Vacation { EmployeeId = employee.Id, VacationTypeId = type.Id, StartDate = date, EndDate = date, IsActive = true });
        _repo.AddHoliday(new Holiday { Date = date, Name = "Local holiday", IsActive = true });

        _oneC.Schedules = new { from = "2027-01-01", to = "2027-02-28", schedules = new[]
        {
            new { employeeCode = "000000123", date = "2027-01-04", start = "invalid", end = "2027-01-04T18:00:00" }
        } };
        _oneC.Absences = new { from = "2027-01-01", to = "2027-02-28", absences = new[]
        {
            new { employeeCode = "000000123", typeCode = "unmapped", startDate = "2027-01-04", endDate = "2027-01-04" }
        } };
        _oneC.Holidays = new { from = "2027-01-01", to = "2028-12-31", holidays = new[] { "invalid" } };

        await RunAsync();

        Assert.Single(_repo.GetSchedules());
        Assert.Single(_repo.GetVacations());
        Assert.Equal("Local holiday", Assert.Single(_repo.GetHolidays()).Name);
        Assert.Contains(_repo.GetOneCSyncStatus().PunchIssues, i => i.Contains("unmapped"));
    }

    [Fact]
    public async Task AdjustmentRejectedForMissingSchedule_IsRetriedUnchanged()
    {
        var employee = AddSyncedEmployee("000000123", "01001012345");
        _repo.AddHourAdjustment(new HourAdjustment { EmployeeId = employee.Id, Date = new DateTime(2027, 1, 4), OvertimeHours = 2 });
        _oneC.RejectAdjustment = _ => "no_schedule";
        Assert.True((await RunAsync()).Succeeded);
        Assert.False(Assert.Single(_repo.GetOneCAdjustmentSyncStates()).Accepted);

        _oneC.RejectAdjustment = _ => null;
        _oneC.ClearPosts();
        Assert.True((await RunAsync()).Succeeded);
        Assert.Equal(2, Assert.Single(_oneC.SentAdjustments()).OvertimeHours);
        Assert.True(Assert.Single(_repo.GetOneCAdjustmentSyncStates()).Accepted);

        _oneC.ClearPosts();
        Assert.True((await RunAsync()).Succeeded);
        Assert.Empty(_oneC.SentAdjustments());
    }

    [Fact]
    public void PayrollLock_IsInclusiveAndOnlyAppliesWhenExchangeIsEnabled()
    {
        var cutoff = new DateTime(2027, 1, 4);
        _repo.SaveOneCSyncStatus(new OneCSyncStatus { LockDate = cutoff });
        Assert.True(OneCExchangeState.IsAdjustmentDateLocked(_repo, cutoff.AddDays(-1)));
        Assert.True(OneCExchangeState.IsAdjustmentDateLocked(_repo, cutoff.AddHours(21)));
        Assert.False(OneCExchangeState.IsAdjustmentDateLocked(_repo, cutoff.AddDays(1)));

        var settings = _repo.GetAdministrationSettings();
        settings.OneCExchangeEnabled = false;
        _repo.SaveAdministrationSettings(settings);
        Assert.False(OneCExchangeState.IsAdjustmentDateLocked(_repo, cutoff));
    }

    private static Schedule NewSchedule(int employeeId, DateTime start, DateTime end, int fromHour, int toHour)
    {
        return new Schedule
        {
            EmployeeId = employeeId,
            StartDate = start,
            EndDate = end,
            ShiftStart = TimeSpan.FromHours(fromHour),
            ShiftEnd = TimeSpan.FromHours(toHour),
            ScheduleType = "Day",
            Days = new List<DayOfWeek>()
        };
    }

    // Stands in for the 1C HTTP service: answers GETs from the configured objects and records POST bodies.
    private sealed class FakeOneC : HttpMessageHandler
    {
        public bool Enabled { get; set; } = true;
        public string StartDate { get; set; } = "2027-01-01";
        public bool LoadPhotos { get; set; }
        public string? LockDate { get; set; } = "2026-12-31";
        public object Organizations { get; set; } = new { organizations = new[] { new { code = "000000001", taxId = "123456789", name = "NRG LLC" } } };
        public object Employees { get; set; } = new { employees = Array.Empty<object>(), problems = Array.Empty<object>() };
        public object Templates { get; set; } = new { templates = Array.Empty<object>() };
        public object Schedules { get; set; } = new { from = "2027-01-01", to = "2027-02-28", schedules = Array.Empty<object>() };
        public object AbsenceTypes { get; set; } = new { types = Array.Empty<object>() };
        public object Absences { get; set; } = new { from = "2027-01-01", to = "2027-02-28", absences = Array.Empty<object>() };
        public object Holidays { get; set; } = new { from = "2027-01-01", to = "2028-12-31", holidays = Array.Empty<string>() };
        public Func<OneCPunchPayload, string?> RejectPunch { get; set; } = _ => null;
        public Func<OneCAdjustmentPayload, string?> RejectAdjustment { get; set; } = _ => null;

        public List<string> Requests { get; } = new();
        public List<OneCPunchesRequest> PunchRequests { get; } = new();
        public List<OneCAdjustmentsRequest> AdjustmentRequests { get; } = new();

        public List<OneCPunchPayload> SentPunches() => PunchRequests.SelectMany(r => r.Punches).ToList();
        public List<OneCAdjustmentPayload> SentAdjustments() => AdjustmentRequests.SelectMany(r => r.Adjustments).ToList();

        public void ClearPosts()
        {
            PunchRequests.Clear();
            AdjustmentRequests.Clear();
            Requests.Clear();
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Assert.StartsWith(BaseUrl + "/", url);
            var path = url.Substring(BaseUrl.Length + 1).Split('?')[0];
            Requests.Add(path);

            if (request.Method == HttpMethod.Post)
            {
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                if (path == "punches")
                {
                    var punches = JsonSerializer.Deserialize<OneCPunchesRequest>(body, OneCJson.Options)!;
                    PunchRequests.Add(punches);
                    return Json(new
                    {
                        results = punches.Punches.Select(p =>
                        {
                            var reason = RejectPunch(p);
                            return reason == null
                                ? (object)new { id = p.Id, accepted = true }
                                : new { id = p.Id, accepted = false, reason };
                        })
                    });
                }

                if (path == "adjustments")
                {
                    var adjustments = JsonSerializer.Deserialize<OneCAdjustmentsRequest>(body, OneCJson.Options)!;
                    AdjustmentRequests.Add(adjustments);
                    return Json(new
                    {
                        results = adjustments.Adjustments.Select(a =>
                        {
                            var reason = RejectAdjustment(a);
                            return new { employeeCode = a.EmployeeCode, date = a.Date, accepted = reason == null, reason };
                        })
                    });
                }
            }

            return path switch
            {
                "settings" => Json(new
                {
                    enabled = Enabled,
                    startDate = Enabled ? StartDate : null,
                    lockDate = LockDate,
                    syncFrom = "2027-01-01",
                    syncTo = "2027-02-28",
                    loadPhotos = LoadPhotos,
                    serverTime = "2027-01-10T09:15:00"
                }),
                "organizations" => Json(Organizations),
                "employees" => Json(Employees),
                "schedule-templates" => Json(Templates),
                "schedules" => Json(Schedules),
                "absence-types" => Json(AbsenceTypes),
                "absences" => Json(Absences),
                "holidays" => Json(Holidays),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        }

        private static HttpResponseMessage Json(object value)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
            };
        }
    }
}
