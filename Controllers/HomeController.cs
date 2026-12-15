using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using PunchServer.Models;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using System;
using PunchServerMVC.Models.ViewModels;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Microsoft.AspNetCore.Hosting;
using System.Threading.Tasks;
using PunchServerMVC.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;

namespace PunchServer.Controllers
{
    public class HomeController : Controller
    {
        private readonly ILogger<HomeController> _logger;
        private readonly IRepository _repo;
        private readonly IWebHostEnvironment _env;
        private readonly UserAccessService _userAccessService;
        private readonly AuditLogService _auditLogService;
        private readonly AuthDbContext _authDb;
        private readonly UserManager<ApplicationUser> _userManager;

        public HomeController(
            ILogger<HomeController> logger,
            IRepository repo,
            IWebHostEnvironment env,
            UserAccessService userAccessService,
            AuditLogService auditLogService,
            AuthDbContext authDb,
            UserManager<ApplicationUser> userManager)
        {
            _logger = logger;
            _repo = repo;
            _env = env;
            _userAccessService = userAccessService;
            _auditLogService = auditLogService;
            _authDb = authDb;
            _userManager = userManager;
        }

        private void DeletePunchImageFile(Punch punch)
        {
            if (string.IsNullOrWhiteSpace(punch.ImageUrl) || string.IsNullOrWhiteSpace(_env.WebRootPath))
                return;

            var fileName = Path.GetFileName(punch.ImageUrl);
            if (string.IsNullOrWhiteSpace(fileName))
                return;

            var imagePath = Path.Combine(_env.WebRootPath, "punch_images", fileName);
            if (System.IO.File.Exists(imagePath))
                System.IO.File.Delete(imagePath);
        }

        private async Task LogPunchAuditAsync(string action, Punch punch, string details)
        {
            var employeeName = _repo.GetEmployees().FirstOrDefault(e => e.Id == punch.EmployeeId)?.FullName
                ?? $"Employee #{punch.EmployeeId}";
            await _auditLogService.LogAsync(
                User,
                action,
                punch.EmployeeId.ToString(),
                employeeName,
                $"Punch #{punch.Id}: {details}");
        }

        private static string FormatPunch(Punch punch)
        {
            var note = string.IsNullOrWhiteSpace(punch.Note) ? "-" : punch.Note.Trim();
            return $"{punch.Timestamp:dd.MM.yyyy HH:mm} {punch.PunchType}, Note: {note}";
        }

        public IActionResult Index()
        {
            return RedirectToAction(nameof(Dashboard));
        }

        public IActionResult Privacy()
        {
            return View();
        }

        public async Task<IActionResult> Dashboard(int month = 0, int year = 0)
        {
            var today = DateTime.Today;
            if (month < 1 || month > 12)
                month = today.Month;

            if (year < 1 || year > 9999)
                year = today.Year;

            var selectedMonth = new DateTime(year, month, 1);
            var currentMonth = new DateTime(today.Year, today.Month, 1);
            if (selectedMonth > currentMonth)
                selectedMonth = currentMonth;

            month = selectedMonth.Month;
            year = selectedMonth.Year;

            var monthStart = selectedMonth;
            var monthEnd = new DateTime(year, month, DateTime.DaysInMonth(year, month));

            var accessibleEmployeeIds = (await _userAccessService.GetAccessibleEmployeeIdsAsync(User));
            var activeTodayEmployees = GetActiveEmployeesForRange(today, today, accessibleEmployeeIds).ToList();
            var operationalMonthEmployees = GetEmployeesForRange(monthStart, monthEnd, includeInactive: true, accessibleEmployeeIds).ToList();
            var operationalScheduledMonthEmployees = operationalMonthEmployees
                .Where(e => !e.DoesNotNeedSchedule)
                .ToList();

            var missingIn = BuildMissingPunchSuggestions(operationalScheduledMonthEmployees, monthStart, monthEnd, includeMissingIn: true, includeMissingOut: false);
            var missingOut = BuildMissingPunchSuggestions(operationalScheduledMonthEmployees, monthStart, monthEnd, includeMissingIn: false, includeMissingOut: true);
            var pendingMissingInRequestCount = CanApproveMissingPunchRequests()
                ? BuildMissingPunchRequestRows("In", accessibleEmployeeIds).Count
                : 0;
            var pendingMissingOutRequestCount = CanApproveMissingPunchRequests()
                ? BuildMissingPunchRequestRows("Out", accessibleEmployeeIds).Count
                : 0;
            var wrongType = BuildPunchTypeChangeSuggestions(operationalScheduledMonthEmployees, monthStart, monthEnd);
            var extraPunchRows = BuildExtraPunchRows(monthStart, monthEnd, operationalMonthEmployees.Select(e => e.Id).ToHashSet());
            var currentlyInRows = BuildCurrentlyInRows(activeTodayEmployees);
            var vacationRows = BuildInVacationRows(today, activeTodayEmployees.Select(e => e.Id).ToHashSet());
            var pendingVacationRequestCount = BuildVacationRequestRows(
                    VacationRequestStatuses.Pending,
                    accessibleEmployeeIds)
                .Count;
            var birthdayRows = BuildBirthdayRows(today, accessibleEmployeeIds);
            var upcomingBirthdayCount = CountUpcomingBirthdaysThisWeek(today, accessibleEmployeeIds);
            var activeEmployeeRows = BuildActiveEmployeeRows(activeTodayEmployees);
            var autoPunchOutRuns = GetDashboardAutoPunchOutRuns(today, accessibleEmployeeIds);
            var administrationSettings = _repo.GetAdministrationSettings();
            var showKioskStatus = User.IsInRole(AuthRoles.Admin) || User.IsInRole(AuthRoles.HR);
            var kioskStatusCounts = showKioskStatus
                ? BuildKioskStatusCounts()
                : (Online: 0, Delayed: 0, Offline: 0);
            var activeEmployeeGenderSummary = BuildGenderSummary(activeTodayEmployees);
            var currentlyInEmployeeIds = currentlyInRows
                .Where(r => r.EmployeeId.HasValue)
                .Select(r => r.EmployeeId!.Value)
                .ToHashSet();
            var currentlyInEmployees = activeTodayEmployees
                .Where(e => currentlyInEmployeeIds.Contains(e.Id))
                .ToList();
            var currentlyInGenderSummary = BuildGenderSummary(currentlyInEmployees);
            var webPunchStatus = await BuildWebPunchStatusAsync(today);
            var personalWidgets = await BuildPersonalDashboardWidgetsAsync(monthStart, monthEnd, year, today);

            var widgets = new List<DashboardWidgetViewModel>
            {
                new DashboardWidgetViewModel
                {
                    Key = "missing-in",
                    Title = "\u2B05\uFE0F Missing In",
                    PeriodLabel = "Selected month",
                    Count = missingIn.Count,
                    IsError = missingIn.Count > 0 || pendingMissingInRequestCount > 0,
                    AlertCount = pendingMissingInRequestCount,
                    AlertLabel = "MissingPunchRequests",
                    ActionUrl = Url.Action(nameof(DashboardDetails), new { widget = "missing-in", month, year }) ?? "#"
                },
                new DashboardWidgetViewModel
                {
                    Key = "missing-out",
                    Title = "\u27A1\uFE0F Missing Out",
                    PeriodLabel = "Selected month",
                    Count = missingOut.Count,
                    IsError = missingOut.Count > 0 || pendingMissingOutRequestCount > 0,
                    AlertCount = pendingMissingOutRequestCount,
                    AlertLabel = "MissingPunchRequests",
                    ActionUrl = Url.Action(nameof(DashboardDetails), new { widget = "missing-out", month, year }) ?? "#"
                },
                new DashboardWidgetViewModel
                {
                    Key = "extra-punches",
                    Title = "\U0001F47D Extra Punches",
                    PeriodLabel = "Selected month",
                    Count = extraPunchRows.Count,
                    IsError = extraPunchRows.Count > 0,
                    ActionUrl = Url.Action(nameof(DashboardDetails), new { widget = "extra-punches", month, year }) ?? "#"
                },
                new DashboardWidgetViewModel
                {
                    Key = "wrong-types",
                    Title = "\U0001F501 Wrong Punch Types",
                    PeriodLabel = "Selected month",
                    Count = wrongType.Count,
                    IsError = wrongType.Count > 0,
                    ActionUrl = Url.Action(nameof(DashboardDetails), new { widget = "wrong-types", month, year }) ?? "#"
                },
                new DashboardWidgetViewModel
                {
                    Key = "auto-punch-out",
                    Title = "\U0001F91C Auto Punch Out",
                    PeriodLabel = today.DayOfWeek == DayOfWeek.Monday ? "Fri-Sun" : "Last run",
                    Count = autoPunchOutRuns.Sum(r => r.AddedPunches.Count),
                    IsError = false,
                    Subtitle = BuildAutoPunchOutSubtitle(today, autoPunchOutRuns),
                    ActionUrl = Url.Action(nameof(DashboardDetails), new { widget = "auto-punch-out" }) ?? "#"
                },
                new DashboardWidgetViewModel
                {
                    Key = "birthdays-today",
                    Title = "\U0001F382 Birthdays Today",
                    PeriodLabel = today.DayOfWeek == DayOfWeek.Friday ? "Fri-Sun" : "Current day",
                    Count = birthdayRows.Count,
                    IsError = false,
                    IsPositive = birthdayRows.Count > 0,
                    SecondaryInfo = $"Upcoming this week: {upcomingBirthdayCount}",
                    ActionUrl = Url.Action(nameof(DashboardDetails), new { widget = "birthdays-today" }) ?? "#"
                },
                new DashboardWidgetViewModel
                {
                    Key = "active-employees",
                    Title = "\U0001F465 Active Employees",
                    PeriodLabel = "Current day",
                    Count = activeEmployeeRows.Count,
                    IsError = false,
                    Subtitle = $"(\u2642 {activeEmployeeGenderSummary.MaleCount} / \u2640 {activeEmployeeGenderSummary.FemaleCount})",
                    ActionUrl = Url.Action(nameof(DashboardDetails), new { widget = "active-employees" }) ?? "#"
                },
                new DashboardWidgetViewModel
                {
                    Key = "currently-in",
                    Title = "\u2705 Currently In",
                    PeriodLabel = "Current day",
                    Count = currentlyInRows.Count,
                    IsError = false,
                    Subtitle = $"(\u2642 {currentlyInGenderSummary.MaleCount} / \u2640 {currentlyInGenderSummary.FemaleCount})",
                    ActionUrl = Url.Action(nameof(DashboardDetails), new { widget = "currently-in" }) ?? "#"
                },
                new DashboardWidgetViewModel
                {
                    Key = "in-vacation",
                    Title = "\U0001F334 In Vacation",
                    PeriodLabel = "Current day",
                    Count = vacationRows.Count,
                    IsError = pendingVacationRequestCount > 0,
                    AlertCount = pendingVacationRequestCount,
                    AlertLabel = "Requested Vacations",
                    ActionUrl = Url.Action(nameof(DashboardDetails), new { widget = "in-vacation" }) ?? "#"
                }
            };

            return View(new DashboardViewModel
            {
                Today = today,
                Year = year,
                Month = month,
                CurrentMonthLabel = monthStart.ToString("MMMM yyyy"),
                CanGoNextMonth = monthStart < currentMonth,
                DailyBackupTimeCheck = administrationSettings.DailyBackupTimeCheck,
                LastDatabaseBackupRunAt = administrationSettings.LastDatabaseBackupRunAt,
                LastDatabaseBackupTimeCheck = administrationSettings.LastDatabaseBackupTimeCheck,
                ShowKioskStatus = showKioskStatus,
                KioskOnlineCount = kioskStatusCounts.Online,
                KioskDelayedCount = kioskStatusCounts.Delayed,
                KioskOfflineCount = kioskStatusCounts.Offline,
                WebPunchStatus = webPunchStatus,
                PersonalWidgets = personalWidgets,
                Widgets = widgets
            });
        }

        private (int Online, int Delayed, int Offline) BuildKioskStatusCounts()
        {
            var online = 0;
            var delayed = 0;
            var offline = 0;

            var settings = _repo.GetAdministrationSettings();
            var nowUtc = DateTime.UtcNow;

            foreach (var device in _repo.GetKioskDevices().Where(d => d.IsActive))
            {
                switch (NotificationDecisionService.GetKioskConnectionStatus(device, settings, nowUtc))
                {
                    case KioskConnectionStatus.Online:
                        online++;
                        break;
                    case KioskConnectionStatus.Delayed:
                        delayed++;
                        break;
                    case KioskConnectionStatus.Offline:
                        offline++;
                        break;
                }
            }

            return (online, delayed, offline);
        }

        private async Task<DashboardWebPunchStatusViewModel> BuildWebPunchStatusAsync(DateTime today)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null || user.EmployeeId <= 0)
            {
                return new DashboardWebPunchStatusViewModel
                {
                    IsAvailable = false,
                    UnavailableReason = "NoEmployeeLinked"
                };
            }

            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == user.EmployeeId);
            if (employee == null || !employee.IsActive)
            {
                return new DashboardWebPunchStatusViewModel
                {
                    IsAvailable = false,
                    UnavailableReason = "EmployeeInactive"
                };
            }

            var now = DateTime.Now;
            var latestPunch = _repo.GetPunches()
                .Where(p => p.EmployeeId == employee.Id)
                .OrderByDescending(p => p.Timestamp)
                .ThenByDescending(p => p.CreatedAt)
                .FirstOrDefault();
            var isIn = latestPunch != null && string.Equals(latestPunch.PunchType, "In", StringComparison.OrdinalIgnoreCase);
            var schedule = FindScheduleForTimestamp(employee.Id, now);
            DateTime? shiftStart = null;
            DateTime? shiftEnd = null;
            if (schedule != null)
            {
                var shiftWindow = GetShiftWindow(GetEffectiveWorkDate(schedule, now), schedule);
                shiftStart = shiftWindow.shiftStart;
                shiftEnd = shiftWindow.shiftEnd;
            }

            var progressPercent = CalculateShiftProgressPercent(now, shiftStart, shiftEnd);

            return new DashboardWebPunchStatusViewModel
            {
                IsAvailable = true,
                EmployeeId = employee.Id,
                EmployeeName = employee.FullName,
                IsIn = isIn,
                LastPunchAt = latestPunch?.Timestamp,
                LastPunchType = latestPunch?.PunchType ?? string.Empty,
                ShiftStart = shiftStart,
                ShiftEnd = shiftEnd,
                ShiftProgressPercent = progressPercent,
                NextPunchType = DecideWebPunchType(employee.Id, now)
            };
        }

        private async Task<List<DashboardPieWidgetViewModel>> BuildPersonalDashboardWidgetsAsync(
            DateTime monthStart,
            DateTime monthEnd,
            int year,
            DateTime today)
        {
            var employee = await GetCurrentUserEmployeeAsync();
            if (employee == null)
                return new List<DashboardPieWidgetViewModel>();

            var hours = BuildPersonalHoursSummary(employee, monthStart, monthEnd);
            var vacations = BuildPersonalVacationSummary(employee, year, today);

            return new List<DashboardPieWidgetViewModel>
            {
                new DashboardPieWidgetViewModel
                {
                    Key = "my-hours",
                    Title = "My scheduled vs worked hours",
                    PeriodLabel = "Selected month",
                    ActionUrl = Url.Action(nameof(DashboardDetails), new { widget = "my-hours", month = monthStart.Month, year = monthStart.Year }) ?? "#",
                    CenterText = FormatDashboardNumber(hours.WorkedHours),
                    CenterSubText = $"/ {FormatDashboardNumber(hours.ScheduledHours)} h",
                    ConicGradient = BuildConicGradient(new[]
                    {
                        ("#198754", hours.WorkedHours),
                        ("#0d6efd", hours.RemainingScheduledHours)
                    }),
                    Segments = new List<DashboardPieSegmentViewModel>
                    {
                        new() { Label = "Worked Hours", Value = hours.WorkedHours, DisplayValue = FormatHoursWithShiftBreakdown(hours.WorkedHours, hours.DayWorkedHours, hours.NightWorkedHours, hours.DayScheduledHours > 0, hours.NightScheduledHours > 0), Color = "#198754" },
                        new()
                        {
                            Label = "Remaining Scheduled Hours",
                            Value = hours.RemainingScheduledHours,
                            DisplayValue = FormatHoursWithShiftBreakdown(
                                hours.RemainingScheduledHours,
                                hours.DayRemainingScheduledHours,
                                hours.NightRemainingScheduledHours,
                                hours.DayScheduledHours > 0,
                                hours.NightScheduledHours > 0),
                            Color = "#0d6efd"
                        },
                        new()
                        {
                            Label = "NotAccumulatedHours",
                            Value = hours.NotAccumulatedHours,
                            DisplayValue = FormatHoursWithShiftBreakdown(
                                hours.NotAccumulatedHours,
                                hours.DayNotAccumulatedHours,
                                hours.NightNotAccumulatedHours,
                                hours.DayScheduledHours > 0,
                                hours.NightScheduledHours > 0),
                            Color = "#dc3545"
                        }
                    }
                },
                new DashboardPieWidgetViewModel
                {
                    Key = "my-vacations",
                    Title = "My vacations",
                    PeriodLabel = year.ToString(),
                    ActionUrl = Url.Action(nameof(DashboardDetails), new { widget = "my-vacations", month = monthStart.Month, year }) ?? "#",
                    CenterText = vacations.RemainingDays.ToString(),
                    CenterSubText = "Remaining",
                    ConicGradient = BuildConicGradient(new[]
                    {
                        ("#dc3545", (double)vacations.UsedDays),
                        ("#ffc107", (double)vacations.PlannedDays),
                        ("#198754", (double)vacations.RemainingDays)
                    }),
                    Segments = new List<DashboardPieSegmentViewModel>
                    {
                        new() { Label = "Used Vacations", Value = vacations.UsedDays, Color = "#dc3545" },
                        new() { Label = "Planned Vacations", Value = vacations.PlannedDays, Color = "#ffc107" },
                        new() { Label = "Remaining Vacations", Value = vacations.RemainingDays, Color = "#198754" }
                    }
                }
            };
        }

        private async Task<Employee?> GetCurrentUserEmployeeAsync()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null || user.EmployeeId <= 0)
                return null;

            return _repo.GetEmployees().FirstOrDefault(e => e.Id == user.EmployeeId && e.IsActive);
        }

        private sealed class PersonalHoursSummary
        {
            public double ScheduledHours { get; set; }
            public double WorkedHours { get; set; }
            public double DayScheduledHours { get; set; }
            public double NightScheduledHours { get; set; }
            public double DayWorkedHours { get; set; }
            public double NightWorkedHours { get; set; }
            public double RemainingScheduledHours { get; set; }
            public double DayRemainingScheduledHours { get; set; }
            public double NightRemainingScheduledHours { get; set; }
            public double NotAccumulatedHours { get; set; }
            public double DayNotAccumulatedHours { get; set; }
            public double NightNotAccumulatedHours { get; set; }
        }

        private sealed class PersonalVacationSummary
        {
            public int UsedDays { get; set; }
            public int PlannedDays { get; set; }
            public int RemainingDays { get; set; }
            public int AnnualLimit { get; set; }
        }

        private sealed class PersonalHoursRow
        {
            public DateTime Date { get; set; }
            public double ScheduledHours { get; set; }
            public double WorkedHours { get; set; }
            public double DayScheduledHours { get; set; }
            public double NightScheduledHours { get; set; }
            public double DayWorkedHours { get; set; }
            public double NightWorkedHours { get; set; }
        }

        private PersonalHoursSummary BuildPersonalHoursSummary(Employee employee, DateTime monthStart, DateTime monthEnd)
        {
            var rows = BuildPersonalHoursRows(employee, monthStart, monthEnd);
            var today = DateTime.Today;
            var remainingRows = rows.Where(r => r.Date.Date >= today).ToList();
            var notAccumulatedRows = rows.Where(r => r.Date.Date < today).ToList();
            return new PersonalHoursSummary
            {
                ScheduledHours = Math.Round(rows.Sum(r => r.ScheduledHours), 1),
                WorkedHours = Math.Round(rows.Sum(r => r.WorkedHours), 1),
                DayScheduledHours = Math.Round(rows.Sum(r => r.DayScheduledHours), 1),
                NightScheduledHours = Math.Round(rows.Sum(r => r.NightScheduledHours), 1),
                DayWorkedHours = Math.Round(rows.Sum(r => r.DayWorkedHours), 1),
                NightWorkedHours = Math.Round(rows.Sum(r => r.NightWorkedHours), 1),
                RemainingScheduledHours = Math.Round(remainingRows.Sum(r => Math.Max(r.ScheduledHours - r.WorkedHours, 0)), 1),
                DayRemainingScheduledHours = Math.Round(remainingRows.Sum(r => Math.Max(r.DayScheduledHours - r.DayWorkedHours, 0)), 1),
                NightRemainingScheduledHours = Math.Round(remainingRows.Sum(r => Math.Max(r.NightScheduledHours - r.NightWorkedHours, 0)), 1),
                NotAccumulatedHours = Math.Round(notAccumulatedRows.Sum(r => r.ScheduledHours - r.WorkedHours), 1),
                DayNotAccumulatedHours = Math.Round(notAccumulatedRows.Sum(r => r.DayScheduledHours - r.DayWorkedHours), 1),
                NightNotAccumulatedHours = Math.Round(notAccumulatedRows.Sum(r => r.NightScheduledHours - r.NightWorkedHours), 1)
            };
        }

        private List<PersonalHoursRow> BuildPersonalHoursRows(Employee employee, DateTime monthStart, DateTime monthEnd)
        {
            var schedules = _repo.GetSchedules()
                .Where(s => s.EmployeeId == employee.Id)
                .Where(s => s.StartDate.Date <= monthEnd.Date && s.EndDate.Date >= monthStart.Date)
                .ToList();
            var punches = _repo.GetPunches()
                .Where(p => p.EmployeeId == employee.Id)
                .Where(p => p.Timestamp >= monthStart.AddDays(-1) && p.Timestamp < monthEnd.AddDays(2))
                .OrderBy(p => p.Timestamp)
                .ToList();
            var vacations = _repo.GetVacationsInRange(monthStart, monthEnd)
                .Where(v => v.IsActive && v.EmployeeId == employee.Id)
                .ToList();
            var holidayDates = _repo.GetHolidaysInRange(monthStart, monthEnd)
                .Select(h => h.Date.Date)
                .ToHashSet();
            var rows = new List<PersonalHoursRow>();

            foreach (var day in EachDate(monthStart, monthEnd).Where(d => IsEmployeeActiveOnDate(employee, d)))
            {
                var schedule = GetDashboardScheduleForDay(employee.Id, day, schedules);
                if (schedule == null)
                    continue;

                var (shiftStart, shiftEnd) = GetShiftWindow(day, schedule);
                var shiftPunches = punches
                    .Where(p => p.Timestamp >= shiftStart.AddHours(-6) && p.Timestamp <= shiftEnd.AddHours(6))
                    .ToList();
                var shouldCountScheduledHours = !IsEmployeeOnVacation(employee.Id, day, vacations) &&
                    (!holidayDates.Contains(day.Date) || shiftPunches.Count > 0);
                var scheduledHours = shouldCountScheduledHours
                    ? Math.Max(0, (shiftEnd - shiftStart).TotalHours)
                    : 0;
                var punchIn = shiftPunches
                    .Where(p => NormType(p.PunchType).Equals("In", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(p => Math.Abs((p.Timestamp - shiftStart).Ticks))
                    .FirstOrDefault();
                var punchOut = shiftPunches
                    .Where(p => NormType(p.PunchType).Equals("Out", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(p => Math.Abs((p.Timestamp - shiftEnd).Ticks))
                    .FirstOrDefault();
                var workedHours = punchIn != null && punchOut != null && punchOut.Timestamp > punchIn.Timestamp
                    ? Math.Max(0, (punchOut.Timestamp - punchIn.Timestamp).TotalHours)
                    : 0;

                rows.Add(new PersonalHoursRow
                {
                    Date = day,
                    ScheduledHours = Math.Round(scheduledHours, 1),
                    WorkedHours = Math.Round(workedHours, 1),
                    DayScheduledHours = schedule.ShiftEnd < schedule.ShiftStart ? 0 : Math.Round(scheduledHours, 1),
                    NightScheduledHours = schedule.ShiftEnd < schedule.ShiftStart ? Math.Round(scheduledHours, 1) : 0,
                    DayWorkedHours = schedule.ShiftEnd < schedule.ShiftStart ? 0 : Math.Round(workedHours, 1),
                    NightWorkedHours = schedule.ShiftEnd < schedule.ShiftStart ? Math.Round(workedHours, 1) : 0
                });
            }

            return rows;
        }

        private PersonalVacationSummary BuildPersonalVacationSummary(Employee employee, int year, DateTime today)
        {
            var yearStart = new DateTime(year, 1, 1);
            var yearEnd = new DateTime(year, 12, 31);
            var departments = _repo.GetDepartments().ToList();
            var departmentById = departments.ToDictionary(d => d.Id);
            var holidays = _repo.GetHolidaysInRange(yearStart, yearEnd).ToList();
            var countedVacationTypeIds = _repo.GetVacationTypes()
                .Where(type => !type.DoesNotCountAsUsedVacations)
                .Select(type => type.Id)
                .ToHashSet();
            var vacations = _repo.GetVacationsInRange(yearStart, yearEnd)
                .Where(v => v.IsActive && v.EmployeeId == employee.Id && countedVacationTypeIds.Contains(v.VacationTypeId))
                .ToList();
            var used = vacations
                .Where(v => v.StartDate.Date <= today.Date)
                .Sum(v => CalculateVacationDaysForDashboard(v, employee, departments, holidays, yearStart, yearEnd));
            var planned = vacations
                .Where(v => v.StartDate.Date > today.Date)
                .Sum(v => CalculateVacationDaysForDashboard(v, employee, departments, holidays, yearStart, yearEnd));
            var annualLimit = CalculateAnnualVacationLimitForDashboard(employee, departmentById, year);

            return new PersonalVacationSummary
            {
                UsedDays = used,
                PlannedDays = planned,
                AnnualLimit = annualLimit,
                RemainingDays = OneCLeaveBalance.RemainingDays(employee, year, _repo.GetAdministrationSettings().OneCExchangeEnabled)
                    ?? Math.Max(annualLimit - used - planned, 0)
            };
        }

        private List<DashboardDetailRowViewModel> BuildPersonalVacationRows(Employee employee, int year, DateTime today)
        {
            var yearStart = new DateTime(year, 1, 1);
            var yearEnd = new DateTime(year, 12, 31);
            var departments = _repo.GetDepartments().ToList();
            var holidays = _repo.GetHolidaysInRange(yearStart, yearEnd).ToList();
            var vacationTypesById = _repo.GetVacationTypes().ToDictionary(type => type.Id);
            var countedVacationTypeIds = vacationTypesById.Values
                .Where(type => !type.DoesNotCountAsUsedVacations)
                .Select(type => type.Id)
                .ToHashSet();

            return _repo.GetVacationsInRange(yearStart, yearEnd)
                .Where(v => v.IsActive && v.EmployeeId == employee.Id && countedVacationTypeIds.Contains(v.VacationTypeId))
                .OrderBy(v => v.StartDate)
                .ThenBy(v => v.EndDate)
                .Select(v =>
                {
                    var days = CalculateVacationDaysForDashboard(v, employee, departments, holidays, yearStart, yearEnd);
                    var name = vacationTypesById.TryGetValue(v.VacationTypeId, out var type)
                        ? type.Name
                        : "Vacation";
                    return new DashboardDetailRowViewModel
                    {
                        PrimaryText = name,
                        SecondaryText = $"{v.StartDate:dd.MM.yyyy} - {v.EndDate:dd.MM.yyyy}",
                        TertiaryText = days.ToString(),
                        QuaternaryText = v.StartDate.Date <= today.Date ? "Used" : "Scheduled"
                    };
                })
                .ToList();
        }

        private static Schedule? GetDashboardScheduleForDay(int employeeId, DateTime day, List<Schedule> schedules)
        {
            return schedules
                .Where(s => s.EmployeeId == employeeId)
                .Where(s => s.StartDate.Date <= day.Date && s.EndDate.Date >= day.Date)
                .Where(s => s.Days == null || s.Days.Count == 0 || s.Days.Contains(day.DayOfWeek))
                .OrderByDescending(s => s.StartDate)
                .ThenByDescending(s => s.Id)
                .FirstOrDefault();
        }

        private static bool IsEmployeeActiveOnDate(Employee employee, DateTime day)
        {
            return (!employee.EmploymentStartDate.HasValue || employee.EmploymentStartDate.Value.Date <= day.Date) &&
                   (!employee.EmploymentEndDate.HasValue || employee.EmploymentEndDate.Value.Date >= day.Date);
        }

        private static bool IsEmployeeOnVacation(int employeeId, DateTime day, IEnumerable<Vacation> vacations)
        {
            return vacations.Any(v => v.EmployeeId == employeeId && v.StartDate.Date <= day.Date && v.EndDate.Date >= day.Date);
        }

        private static int CalculateVacationDaysForDashboard(
            Vacation vacation,
            Employee employee,
            IEnumerable<Department> departments,
            IEnumerable<Holiday> holidays,
            DateTime reportFrom,
            DateTime reportTo)
        {
            var overlapStart = vacation.StartDate.Date < reportFrom.Date ? reportFrom.Date : vacation.StartDate.Date;
            var overlapEnd = vacation.EndDate.Date > reportTo.Date ? reportTo.Date : vacation.EndDate.Date;
            if (overlapEnd < overlapStart)
                return 0;

            if (vacation.VacationDays.HasValue &&
                overlapStart == vacation.StartDate.Date &&
                overlapEnd == vacation.EndDate.Date)
            {
                return vacation.VacationDays.Value;
            }

            return VacationDayCalculator.CalculateVacationDays(employee, departments, holidays, overlapStart, overlapEnd);
        }

        private static int CalculateAnnualVacationLimitForDashboard(Employee employee, Dictionary<int, Department> departmentById, int reportYear)
        {
            var employmentStartYear = employee.EmploymentStartDate?.Year;
            var remainingVacationsFromYear = employee.RemainingVacationsFrom?.Year;
            var baseAnnualLimit =
                employee.VacationsPerYear ??
                (employee.DepartmentId.HasValue && departmentById.TryGetValue(employee.DepartmentId.Value, out var department)
                    ? department.VacationsPerYear
                    : null) ??
                24;

            if (remainingVacationsFromYear.HasValue &&
                remainingVacationsFromYear.Value == reportYear &&
                employee.RemainingVacations.HasValue)
            {
                return employee.RemainingVacations.Value;
            }

            if (employmentStartYear.HasValue &&
                employmentStartYear.Value == reportYear &&
                employee.RemainingVacations.HasValue)
            {
                return employee.RemainingVacations.Value;
            }

            return baseAnnualLimit;
        }

        private static string FormatDashboardNumber(double value)
        {
            return Math.Round(value, 1).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string FormatHoursWithShiftBreakdown(
            double totalHours,
            double dayHours,
            double nightHours,
            bool hasDayShift,
            bool hasNightShift)
        {
            var parts = new List<string>();
            if (hasDayShift)
                parts.Add($"\u2600\uFE0F {FormatDashboardNumber(dayHours)}");
            if (hasNightShift)
                parts.Add($"\U0001F311 {FormatDashboardNumber(nightHours)}");

            var total = FormatDashboardNumber(totalHours);
            if (parts.Count == 1)
                return parts[0];

            return parts.Count == 0
                ? total
                : $"{total} ({string.Join(" / ", parts)})";
        }

        private static string BuildConicGradient(IEnumerable<(string Color, double Value)> segments)
        {
            var positiveSegments = segments.Where(s => s.Value > 0).ToList();
            var total = positiveSegments.Sum(s => s.Value);
            if (total <= 0)
                return "conic-gradient(#64748b 0 100%)";

            var current = 0d;
            var parts = new List<string>();
            foreach (var segment in positiveSegments)
            {
                var start = current;
                current += segment.Value / total * 100;
                parts.Add($"{segment.Color} {start.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}% {current.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}%");
            }

            return $"conic-gradient({string.Join(", ", parts)})";
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> WebPunch([FromBody] WebPunchRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.ImageBase64))
                return BadRequest(new { message = "ImageRequired" });

            var user = await _userManager.GetUserAsync(User);
            if (user == null || user.EmployeeId <= 0)
                return BadRequest(new { message = "NoEmployeeLinked" });

            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == user.EmployeeId);
            if (employee == null || !employee.IsActive)
                return BadRequest(new { message = "EmployeeInactive" });

            if (!await _userAccessService.CanAccessEmployeeAsync(User, employee.Id))
                return Forbid();

            var timestamp = DateTime.Now;
            var duplicate = _repo.GetPunches()
                .Where(p => p.EmployeeId == employee.Id)
                .Where(p => Math.Abs((p.Timestamp - timestamp).TotalSeconds) <= 60)
                .OrderByDescending(p => p.Timestamp)
                .FirstOrDefault();
            if (duplicate != null)
                return BadRequest(new { message = "DuplicatePunch" });

            var punchType = DecideWebPunchType(employee.Id, timestamp);
            var imageFile = SaveWebPunchImage(employee.Id, timestamp, request.ImageBase64);
            if (string.IsNullOrWhiteSpace(imageFile))
                return BadRequest(new { message = "ImageRequired" });

            var punch = new Punch
            {
                EmployeeId = employee.Id,
                PunchType = punchType,
                Timestamp = timestamp,
                CreatedAt = DateTime.UtcNow,
                ImageUrl = imageFile,
                IsWebPunch = true,
                IsManualCreated = false,
                IsManualEdited = false,
                IsAutoPunchOut = false,
                Note = null
            };

            _repo.AddPunch(punch);
            await LogPunchAuditAsync("AddPunch", punch, $"Auto â“Œ {FormatPunch(punch)}");

            return Ok(new
            {
                message = "PunchRecorded",
                punchType,
                timestamp = timestamp.ToString("dd.MM.yyyy HH:mm"),
                isIn = string.Equals(punchType, "In", StringComparison.OrdinalIgnoreCase)
            });
        }

        public sealed class WebPunchRequest
        {
            public string? ImageBase64 { get; set; }
        }

        private string? SaveWebPunchImage(int employeeId, DateTime timestamp, string imageBase64)
        {
            try
            {
                var base64 = imageBase64.Contains(',')
                    ? imageBase64.Split(',').Last()
                    : imageBase64;

                var bytes = Convert.FromBase64String(base64);
                var fileName = $"{employeeId}_{timestamp:yyyyMMdd_HHmmss}_web.jpg";
                var webRoot = _env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot");
                var imageFolder = Path.Combine(webRoot, "punch_images");
                Directory.CreateDirectory(imageFolder);
                System.IO.File.WriteAllBytes(Path.Combine(imageFolder, fileName), bytes);
                return fileName;
            }
            catch
            {
                return null;
            }
        }

        private string DecideWebPunchType(int employeeId, DateTime timestamp)
        {
            var lastPunch = _repo.GetPunches()
                .Where(p => p.EmployeeId == employeeId)
                .OrderByDescending(p => p.Timestamp)
                .ThenByDescending(p => p.CreatedAt)
                .FirstOrDefault();

            if (lastPunch != null)
            {
                if (string.Equals(lastPunch.PunchType, "In", StringComparison.OrdinalIgnoreCase) &&
                    (timestamp - lastPunch.Timestamp).TotalHours > 16)
                    return "In";

                return string.Equals(lastPunch.PunchType, "In", StringComparison.OrdinalIgnoreCase) ? "Out" : "In";
            }

            var schedule = FindScheduleForTimestamp(employeeId, timestamp);
            if (schedule != null)
                return DecidePunchTypeFromSchedule(schedule, timestamp);

            return "In";
        }

        private Schedule? FindScheduleForTimestamp(int employeeId, DateTime timestamp)
        {
            return _repo.GetSchedules()
                .Where(s => s.EmployeeId == employeeId)
                .Where(s => IsScheduleMatchForTimestamp(s, timestamp))
                .OrderByDescending(s => s.StartDate)
                .ThenByDescending(s => s.EndDate)
                .FirstOrDefault();
        }

        private static string DecidePunchTypeFromSchedule(Schedule schedule, DateTime timestamp)
        {
            if (schedule.ShiftEnd >= schedule.ShiftStart)
            {
                var shiftLength = schedule.ShiftEnd - schedule.ShiftStart;
                var midpoint = schedule.ShiftStart.Add(TimeSpan.FromTicks(shiftLength.Ticks / 2));
                return timestamp.TimeOfDay < midpoint ? "In" : "Out";
            }

            var gap = schedule.ShiftStart - schedule.ShiftEnd;
            if (gap < TimeSpan.Zero)
                gap = gap.Add(TimeSpan.FromDays(1));

            var cutoff = schedule.ShiftEnd + TimeSpan.FromTicks(gap.Ticks / 2);
            return timestamp.TimeOfDay < cutoff ? "Out" : "In";
        }

        private static double CalculateShiftProgressPercent(DateTime now, DateTime? shiftStart, DateTime? shiftEnd)
        {
            if (!shiftStart.HasValue || !shiftEnd.HasValue || shiftEnd <= shiftStart)
                return 0;

            if (now <= shiftStart.Value)
                return 0;

            if (now >= shiftEnd.Value)
                return 100;

            return Math.Round((now - shiftStart.Value).TotalMinutes / (shiftEnd.Value - shiftStart.Value).TotalMinutes * 100, 1);
        }

        public async Task<IActionResult> DashboardDetails(string widget, int month = 0, int year = 0)
        {
            var today = DateTime.Today;
            if (month < 1 || month > 12)
                month = today.Month;

            if (year < 1 || year > 9999)
                year = today.Year;

            var selectedMonth = new DateTime(year, month, 1);
            var currentMonth = new DateTime(today.Year, today.Month, 1);
            if (selectedMonth > currentMonth)
                selectedMonth = currentMonth;

            month = selectedMonth.Month;
            year = selectedMonth.Year;

            var monthStart = selectedMonth;
            var monthEnd = new DateTime(year, month, DateTime.DaysInMonth(year, month));

            var accessibleEmployeeIds = await _userAccessService.GetAccessibleEmployeeIdsAsync(User);
            var activeTodayEmployees = GetActiveEmployeesForRange(today, today, accessibleEmployeeIds).ToList();
            var operationalMonthEmployees = GetEmployeesForRange(monthStart, monthEnd, includeInactive: true, accessibleEmployeeIds).ToList();
            var operationalScheduledMonthEmployees = operationalMonthEmployees
                .Where(e => !e.DoesNotNeedSchedule)
                .ToList();
            var currentUserEmployee = await GetCurrentUserEmployeeAsync();
            var pendingMissingPunchRequests = _repo.GetMissingPunchRequests()
                .Where(r => string.Equals(r.Status, RequestStatuses.Pending, StringComparison.OrdinalIgnoreCase))
                .ToList();

            DashboardDetailViewModel vm = widget switch
            {
                "my-hours" when currentUserEmployee != null => new DashboardDetailViewModel
                {
                    WidgetKey = widget,
                    Title = "My scheduled vs worked hours",
                    Subtitle = monthStart.ToString("MMMM yyyy"),
                    IsError = false,
                    HeaderActionText = "Calendar",
                    HeaderActionUrl = Url.Action(nameof(Calendar), new
                    {
                        employeeId = currentUserEmployee.Id,
                        month,
                        year
                    }),
                    Columns = new List<string> { "Date", "Scheduled Hours", "Worked Hours", "Difference" },
                    Rows = BuildPersonalHoursRows(currentUserEmployee, monthStart, monthEnd)
                        .Select(r => new DashboardDetailRowViewModel
                        {
                            PrimaryText = r.Date.ToString("dd.MM.yyyy"),
                            SecondaryText = FormatDashboardNumber(r.ScheduledHours),
                            TertiaryText = FormatHoursWithShiftBreakdown(r.WorkedHours, r.DayWorkedHours, r.NightWorkedHours, r.DayScheduledHours > 0, r.NightScheduledHours > 0),
                            QuaternaryText = FormatDashboardNumber(r.ScheduledHours - r.WorkedHours)
                        })
                        .ToList()
                },
                "my-vacations" when currentUserEmployee != null => new DashboardDetailViewModel
                {
                    WidgetKey = widget,
                    Title = "My vacations",
                    Subtitle = year.ToString(),
                    IsError = false,
                    Columns = new List<string> { "Vacation", "Range", "Days", "Status" },
                    Rows = BuildPersonalVacationRows(currentUserEmployee, year, today)
                },
                "missing-in" => new DashboardDetailViewModel
                {
                    WidgetKey = widget,
                    Title = "Missing In",
                    Subtitle = monthStart.ToString("MMMM yyyy"),
                    IsError = true,
                    Columns = new List<string> { "Employee", "Timestamp", "Schedule", "Reason" },
                    Rows = BuildMissingPunchSuggestions(operationalScheduledMonthEmployees, monthStart, monthEnd, true, false)
                        .Select(s => new DashboardDetailRowViewModel
                        {
                            PrimaryText = s.EmployeeName,
                            SecondaryText = s.SuggestedTimestamp.ToString("dd.MM.yyyy HH:mm"),
                            TertiaryText = $"{s.ScheduleType ?? ""} ({FormatShiftRange(s.ShiftStart, s.ShiftEnd)})".Trim(),
                            QuaternaryText = s.Reason,
                            RequestKey = s.Key,
                            EmployeeId = s.EmployeeId,
                            ActionText = "Calendar",
                            ActionUrl = User.IsInRole(AuthRoles.Employee) && !User.IsInRole(AuthRoles.Admin) && !User.IsInRole(AuthRoles.HR) && !User.IsInRole(AuthRoles.Manager)
                                ? null
                                : Url.Action(nameof(Calendar), new
                            {
                                employeeId = s.EmployeeId,
                                month = s.SuggestedTimestamp.Month,
                                year = s.SuggestedTimestamp.Year,
                                showMissing = true,
                                missingFrom = s.SuggestedTimestamp.Date,
                                missingTo = s.SuggestedTimestamp.Date,
                                includeMissingIn = true,
                                includeMissingOut = false
                            }),
                            PendingRequestId = FindPendingMissingPunchRequestId(pendingMissingPunchRequests, s.EmployeeId, s.MissingType, s.SuggestedTimestamp),
                            RequestStatus = FindPendingMissingPunchRequestId(pendingMissingPunchRequests, s.EmployeeId, s.MissingType, s.SuggestedTimestamp).HasValue ? RequestStatuses.Pending : null
                        })
                        .ToList()
                },
                "missing-out" => new DashboardDetailViewModel
                {
                    WidgetKey = widget,
                    Title = "Missing Out",
                    Subtitle = monthStart.ToString("MMMM yyyy"),
                    IsError = true,
                    Columns = new List<string> { "Employee", "Timestamp", "Schedule", "Reason" },
                    Rows = BuildMissingPunchSuggestions(operationalScheduledMonthEmployees, monthStart, monthEnd, false, true)
                        .Select(s => new DashboardDetailRowViewModel
                        {
                            PrimaryText = s.EmployeeName,
                            SecondaryText = s.SuggestedTimestamp.ToString("dd.MM.yyyy HH:mm"),
                            TertiaryText = $"{s.ScheduleType ?? ""} ({FormatShiftRange(s.ShiftStart, s.ShiftEnd)})".Trim(),
                            QuaternaryText = s.Reason,
                            RequestKey = s.Key,
                            EmployeeId = s.EmployeeId,
                            ActionText = "Calendar",
                            ActionUrl = User.IsInRole(AuthRoles.Employee) && !User.IsInRole(AuthRoles.Admin) && !User.IsInRole(AuthRoles.HR) && !User.IsInRole(AuthRoles.Manager)
                                ? null
                                : Url.Action(nameof(Calendar), new
                            {
                                employeeId = s.EmployeeId,
                                month = s.SuggestedTimestamp.Month,
                                year = s.SuggestedTimestamp.Year,
                                showMissing = true,
                                missingFrom = s.SuggestedTimestamp.Date,
                                missingTo = s.SuggestedTimestamp.Date,
                                includeMissingIn = false,
                                includeMissingOut = true
                            }),
                            PendingRequestId = FindPendingMissingPunchRequestId(pendingMissingPunchRequests, s.EmployeeId, s.MissingType, s.SuggestedTimestamp),
                            RequestStatus = FindPendingMissingPunchRequestId(pendingMissingPunchRequests, s.EmployeeId, s.MissingType, s.SuggestedTimestamp).HasValue ? RequestStatuses.Pending : null
                        })
                        .ToList()
                },
                "extra-punches" => new DashboardDetailViewModel
                {
                    WidgetKey = widget,
                    Title = "Extra Punches",
                    Subtitle = monthStart.ToString("MMMM yyyy"),
                    IsError = true,
                    Columns = new List<string> { "Employee", "Timestamp", "Type", "Note" },
                    Rows = BuildExtraPunchRows(monthStart, monthEnd, operationalMonthEmployees.Select(e => e.Id).ToHashSet())
                },
                "wrong-types" => new DashboardDetailViewModel
                {
                    WidgetKey = widget,
                    Title = "Wrong Punch Types",
                    Subtitle = monthStart.ToString("MMMM yyyy"),
                    IsError = true,
                    Columns = new List<string> { "Employee", "Timestamp", "Change", "Reason" },
                    Rows = BuildPunchTypeChangeSuggestions(operationalScheduledMonthEmployees, monthStart, monthEnd)
                        .Select(s => new DashboardDetailRowViewModel
                        {
                            PrimaryText = s.EmployeeName,
                            SecondaryText = s.Timestamp.ToString("dd.MM.yyyy HH:mm"),
                            TertiaryText = $"{s.CurrentType} -> {s.ProposedType}",
                            QuaternaryText = s.Reason,
                            ActionText = "Calendar",
                            ActionUrl = Url.Action(nameof(Calendar), new
                            {
                                employeeId = s.EmployeeId,
                                month = s.Timestamp.Month,
                                year = s.Timestamp.Year,
                                showPunchTypeSuggestions = true,
                                missingFrom = s.Timestamp.Date,
                                missingTo = s.Timestamp.Date
                            })
                        })
                        .ToList()
                },
                "currently-in" => new DashboardDetailViewModel
                {
                    WidgetKey = widget,
                    Title = "Currently In",
                    Subtitle = today.ToString("dd.MM.yyyy"),
                    IsError = false,
                    Columns = new List<string> { "Employee", "Last Punch", "Type", "Department" },
                    Rows = BuildCurrentlyInRows(activeTodayEmployees)
                },
                "in-vacation" => new DashboardDetailViewModel
                {
                    WidgetKey = widget,
                    Title = "In Vacation",
                    Subtitle = today.ToString("dd.MM.yyyy"),
                    IsError = false,
                    FilterFrom = today.Date,
                    FilterTo = today.Date,
                    Columns = new List<string> { "Employee", "Vacation", "Range", "Notes" },
                    Rows = BuildInVacationRows(today, activeTodayEmployees.Select(e => e.Id).ToHashSet())
                },
                "active-employees" => new DashboardDetailViewModel
                {
                    WidgetKey = widget,
                    Title = "Active Employees",
                    Subtitle = today.ToString("dd.MM.yyyy"),
                    IsError = false,
                    Columns = new List<string> { "Employee", "Department", "Organisation", "Employment" },
                    Rows = BuildActiveEmployeeRows(activeTodayEmployees)
                },
                "birthdays-today" => BuildBirthdayDetailViewModel(widget, today, accessibleEmployeeIds),
                "auto-punch-out" => BuildAutoPunchOutDetailViewModel(today, accessibleEmployeeIds),
                _ => new DashboardDetailViewModel
                {
                    WidgetKey = widget,
                    Title = "Dashboard Detail",
                    Subtitle = "Unknown widget",
                    IsError = false
                }
            };

            vm.Count = vm.Rows.Count;
            vm.Year = year;
            vm.Month = month;
            ViewBag.CurrentEmployeeId = currentUserEmployee?.Id;
            if (string.Equals(widget, "my-vacations", StringComparison.OrdinalIgnoreCase) && currentUserEmployee != null)
            {
                ViewBag.VacationTypes = _repo.GetVacationTypes().Where(v => v.IsActive).OrderBy(v => v.Name).ToList();
                ViewBag.MyVacationRequests = BuildVacationRequestRows(null, new HashSet<int> { currentUserEmployee.Id })
                    .Where(r => r.StartDate.Date <= new DateTime(year, 12, 31) && r.EndDate.Date >= new DateTime(year, 1, 1))
                    .ToList();
                ViewBag.MyVacationEmployeeData = new
                {
                    id = currentUserEmployee.Id,
                    workingDays = VacationDayCalculator.GetEffectiveWorkingDays(currentUserEmployee, _repo.GetDepartments())
                        .Select(d => d.ToString())
                        .ToArray()
                };
                ViewBag.VacationHolidayDates = _repo.GetHolidays()
                    .Select(h => h.Date.ToString("yyyy-MM-dd"))
                    .ToList();
            }
            else if (string.Equals(widget, "in-vacation", StringComparison.OrdinalIgnoreCase))
            {
                ViewBag.VacationTypes = _repo.GetVacationTypes().Where(v => v.IsActive).OrderBy(v => v.Name).ToList();
                ViewBag.PendingVacationRequests = BuildVacationRequestRows(
                    VacationRequestStatuses.Pending,
                    accessibleEmployeeIds);
                ViewBag.CanApproveVacationRequests = CanApproveVacationRequests();
            }
            else if (string.Equals(widget, "missing-in", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(widget, "missing-out", StringComparison.OrdinalIgnoreCase))
            {
                ViewBag.PendingMissingPunchRequests = BuildMissingPunchRequestRows(
                    widget.EndsWith("-in", StringComparison.OrdinalIgnoreCase) ? "In" : "Out",
                    accessibleEmployeeIds);
                ViewBag.CanApproveMissingPunchRequests = CanApproveMissingPunchRequests();
            }
            return View(vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RequestVacation(int vacationTypeId, DateTime startDate, DateTime endDate, int? vacationDays, string? notes, int month, int year)
        {
            var employee = await GetCurrentUserEmployeeAsync();
            if (employee == null)
                return Forbid();

            var result = CreateVacationRequest(employee, vacationTypeId, startDate, endDate, vacationDays, notes);
            if (!result.Success)
            {
                if (IsAjaxRequest())
                    return Json(new { success = false, message = result.Message });

                TempData["VacationRequestModalError"] = result.Message;
                TempData["VacationRequestTypeId"] = vacationTypeId.ToString();
                TempData["VacationRequestStartDate"] = startDate.ToString("yyyy-MM-dd");
                TempData["VacationRequestEndDate"] = endDate.ToString("yyyy-MM-dd");
                TempData["VacationRequestDays"] = vacationDays?.ToString() ?? string.Empty;
                TempData["VacationRequestNotes"] = notes ?? string.Empty;
                return RedirectToAction(nameof(DashboardDetails), new { widget = "my-vacations", month, year });
            }

            if (IsAjaxRequest())
            {
                TempData["Success"] = "Vacation request submitted successfully.";
                return Json(new
                {
                    success = true,
                    redirectUrl = Url.Action(nameof(DashboardDetails), new { widget = "my-vacations", month, year })
                });
            }

            TempData["Success"] = "Vacation request submitted successfully.";
            return RedirectToAction(nameof(DashboardDetails), new { widget = "my-vacations", month, year });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditVacationRequest(int id, int vacationTypeId, DateTime startDate, DateTime endDate, int? vacationDays, string? notes, int month, int year)
        {
            var employee = await GetCurrentUserEmployeeAsync();
            if (employee == null)
                return Forbid();

            var request = _repo.GetVacationRequestById(id);
            if (request == null)
                return NotFound();

            if (request.EmployeeId != employee.Id)
                return Forbid();

            if (!string.Equals(request.Status, VacationRequestStatuses.Pending, StringComparison.OrdinalIgnoreCase))
            {
                TempData["Error"] = "Only pending vacation requests can be edited.";
                return RedirectToAction(nameof(DashboardDetails), new { widget = "my-vacations", month, year });
            }

            var validation = ValidateVacationRequest(employee, vacationTypeId, startDate, endDate, vacationDays, request.Id);
            if (!validation.Success)
            {
                TempData["Error"] = validation.Message;
                return RedirectToAction(nameof(DashboardDetails), new { widget = "my-vacations", month, year });
            }

            request.VacationTypeId = vacationTypeId;
            request.StartDate = startDate.Date;
            request.EndDate = endDate.Date;
            request.VacationDays = validation.VacationDays;
            request.Notes = notes;
            _repo.UpdateVacationRequest(request);

            TempData["Success"] = "Vacation request updated successfully.";
            return RedirectToAction(nameof(DashboardDetails), new { widget = "my-vacations", month, year });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteVacationRequest(int id, int month, int year)
        {
            var employee = await GetCurrentUserEmployeeAsync();
            if (employee == null)
                return Forbid();

            var request = _repo.GetVacationRequestById(id);
            if (request == null)
                return NotFound();

            if (request.EmployeeId != employee.Id)
                return Forbid();

            if (!string.Equals(request.Status, VacationRequestStatuses.Pending, StringComparison.OrdinalIgnoreCase))
            {
                TempData["Error"] = "Only pending vacation requests can be deleted.";
                return RedirectToAction(nameof(DashboardDetails), new { widget = "my-vacations", month, year });
            }

            _repo.DeleteVacationRequest(request.Id);

            TempData["Success"] = "Vacation request deleted successfully.";
            return RedirectToAction(nameof(DashboardDetails), new { widget = "my-vacations", month, year });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [BlockedWhileOneCExchangeOn(FallbackController = "Home", FallbackAction = "Dashboard")]
        public async Task<IActionResult> ApproveVacationRequest(int id, int vacationTypeId, DateTime startDate, DateTime endDate, int? vacationDays, string? decisionNotes, int month, int year)
        {
            if (!CanApproveVacationRequests())
                return Forbid();

            var request = _repo.GetVacationRequestById(id);
            if (request == null)
                return NotFound();

            if (!await _userAccessService.CanAccessEmployeeAsync(User, request.EmployeeId))
                return Forbid();

            if (await IsManagerDecidingOwnRequestAsync(request.EmployeeId))
                return Forbid();

            if (!string.Equals(request.Status, VacationRequestStatuses.Pending, StringComparison.OrdinalIgnoreCase))
            {
                TempData["Error"] = "Vacation request is not pending.";
                return RedirectToAction(nameof(DashboardDetails), new { widget = "in-vacation", month, year });
            }

            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == request.EmployeeId);
            if (employee == null)
                return NotFound();

            var validation = ValidateVacationRequest(employee, vacationTypeId, startDate, endDate, vacationDays, request.Id);
            if (!validation.Success)
            {
                TempData["Error"] = validation.Message;
                return RedirectToAction(nameof(DashboardDetails), new { widget = "in-vacation", month, year });
            }

            var vacation = new Vacation
            {
                EmployeeId = request.EmployeeId,
                VacationTypeId = vacationTypeId,
                StartDate = startDate.Date,
                EndDate = endDate.Date,
                VacationDays = validation.VacationDays,
                Notes = request.Notes,
                IsActive = true
            };
            _repo.AddVacation(vacation);

            request.VacationTypeId = vacationTypeId;
            request.StartDate = startDate.Date;
            request.EndDate = endDate.Date;
            request.VacationDays = validation.VacationDays;
            request.Status = VacationRequestStatuses.Approved;
            request.DecisionNotes = decisionNotes;
            request.ApprovedVacationId = vacation.Id;
            request.DecidedAt = DateTime.UtcNow;
            request.DecidedByUserId = _userManager.GetUserId(User);
            _repo.UpdateVacationRequest(request);

            await _auditLogService.LogAsync(User, "ApproveVacationRequest", request.EmployeeId.ToString(), employee.FullName, $"Vacation request #{request.Id} approved");
            TempData["Success"] = "Vacation request approved successfully.";
            return RedirectToAction(nameof(DashboardDetails), new { widget = "in-vacation", month, year });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RejectVacationRequest(int id, string? decisionNotes, int month, int year)
        {
            if (!CanApproveVacationRequests())
                return Forbid();

            var request = _repo.GetVacationRequestById(id);
            if (request == null)
                return NotFound();

            if (!await _userAccessService.CanAccessEmployeeAsync(User, request.EmployeeId))
                return Forbid();

            if (await IsManagerDecidingOwnRequestAsync(request.EmployeeId))
                return Forbid();

            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == request.EmployeeId);
            request.Status = VacationRequestStatuses.Rejected;
            request.DecisionNotes = decisionNotes;
            request.DecidedAt = DateTime.UtcNow;
            request.DecidedByUserId = _userManager.GetUserId(User);
            _repo.UpdateVacationRequest(request);

            await _auditLogService.LogAsync(User, "RejectVacationRequest", request.EmployeeId.ToString(), employee?.FullName ?? $"Employee #{request.EmployeeId}", $"Vacation request #{request.Id} rejected");
            TempData["Success"] = "Vacation request rejected successfully.";
            return RedirectToAction(nameof(DashboardDetails), new { widget = "in-vacation", month, year });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RequestMissingPunch(string selectedKey, string returnWidget, int month, int year, string? notes = null)
        {
            var employee = await GetCurrentUserEmployeeAsync();
            if (employee == null)
                return Forbid();

            if (string.IsNullOrWhiteSpace(selectedKey) || !TryParseMissingSuggestionKey(selectedKey, out var empId, out var punchType, out var timestamp))
            {
                TempData["Error"] = "Invalid missing punch request.";
                return RedirectToAction(nameof(DashboardDetails), new { widget = returnWidget, month, year });
            }

            if (employee.Id != empId)
                return Forbid();

            if (HasExistingOrPendingMissingPunchRequest(empId, punchType, timestamp))
            {
                TempData["Error"] = "Missing punch request already exists.";
                return RedirectToAction(nameof(DashboardDetails), new { widget = returnWidget, month, year });
            }

            _repo.AddMissingPunchRequest(new MissingPunchRequest
            {
                EmployeeId = empId,
                PunchType = punchType,
                RequestedTimestamp = timestamp,
                Notes = notes,
                Status = RequestStatuses.Pending
            });

            TempData["Success"] = "Missing punch request submitted successfully.";
            return RedirectToAction(nameof(DashboardDetails), new { widget = returnWidget, month, year });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelMissingPunchRequest(int id, string returnWidget, int month, int year)
        {
            var employee = await GetCurrentUserEmployeeAsync();
            if (employee == null)
                return Forbid();

            var request = _repo.GetMissingPunchRequestById(id);
            if (request == null)
                return NotFound();

            if (request.EmployeeId != employee.Id)
                return Forbid();

            if (!string.Equals(request.Status, RequestStatuses.Pending, StringComparison.OrdinalIgnoreCase))
            {
                TempData["Error"] = "Only pending requests can be canceled.";
                return RedirectToAction(nameof(DashboardDetails), new { widget = returnWidget, month, year });
            }

            _repo.DeleteMissingPunchRequest(request.Id);
            TempData["Success"] = "Missing punch request canceled successfully.";
            return RedirectToAction(nameof(DashboardDetails), new { widget = returnWidget, month, year });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ApproveMissingPunchRequest(int id, string? decisionNotes, int month, int year, string returnWidget)
        {
            if (!CanApproveMissingPunchRequests())
                return Forbid();

            var request = _repo.GetMissingPunchRequestById(id);
            if (request == null)
                return NotFound();

            if (!await _userAccessService.CanAccessEmployeeAsync(User, request.EmployeeId))
                return Forbid();

            if (await IsManagerDecidingOwnRequestAsync(request.EmployeeId))
                return Forbid();

            if (!string.Equals(request.Status, RequestStatuses.Pending, StringComparison.OrdinalIgnoreCase))
            {
                TempData["Error"] = "Missing punch request is not pending.";
                return RedirectToAction(nameof(DashboardDetails), new { widget = returnWidget, month, year });
            }

            var duplicateTolerance = TimeSpan.FromMinutes(5);
            var exists = _repo.GetPunches().Any(p =>
                p.EmployeeId == request.EmployeeId &&
                NormType(p.PunchType).Equals(request.PunchType, StringComparison.OrdinalIgnoreCase) &&
                Math.Abs((p.Timestamp - request.RequestedTimestamp).TotalMinutes) <= duplicateTolerance.TotalMinutes);

            if (exists)
            {
                TempData["Error"] = "Punch already exists.";
                return RedirectToAction(nameof(DashboardDetails), new { widget = returnWidget, month, year });
            }

            var punch = new Punch
            {
                EmployeeId = request.EmployeeId,
                PunchType = request.PunchType,
                Timestamp = request.RequestedTimestamp,
                CreatedAt = DateTime.Now,
                IsManualCreated = true,
                IsManualEdited = false,
                Note = request.Notes,
                UpdatedAt = null
            };

            _repo.AddPunch(punch);

            request.Status = RequestStatuses.Approved;
            request.DecisionNotes = decisionNotes;
            request.ApprovedPunchId = punch.Id;
            request.DecidedAt = DateTime.UtcNow;
            request.DecidedByUserId = _userManager.GetUserId(User);
            _repo.UpdateMissingPunchRequest(request);

            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == request.EmployeeId);
            await LogPunchAuditAsync("ApproveMissingPunchRequest", punch, $"Missing punch request #{request.Id} approved: {FormatPunch(punch)}");
            await _auditLogService.LogAsync(User, "ApproveMissingPunchRequest", request.EmployeeId.ToString(), employee?.FullName ?? $"Employee #{request.EmployeeId}", $"Missing punch request #{request.Id} approved");

            TempData["Success"] = "Missing punch request approved successfully.";
            return RedirectToAction(nameof(DashboardDetails), new { widget = returnWidget, month, year });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RejectMissingPunchRequest(int id, string? decisionNotes, int month, int year, string returnWidget)
        {
            if (!CanApproveMissingPunchRequests())
                return Forbid();

            var request = _repo.GetMissingPunchRequestById(id);
            if (request == null)
                return NotFound();

            if (!await _userAccessService.CanAccessEmployeeAsync(User, request.EmployeeId))
                return Forbid();

            if (await IsManagerDecidingOwnRequestAsync(request.EmployeeId))
                return Forbid();

            request.Status = RequestStatuses.Rejected;
            request.DecisionNotes = decisionNotes;
            request.DecidedAt = DateTime.UtcNow;
            request.DecidedByUserId = _userManager.GetUserId(User);
            _repo.UpdateMissingPunchRequest(request);

            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == request.EmployeeId);
            await _auditLogService.LogAsync(User, "RejectMissingPunchRequest", request.EmployeeId.ToString(), employee?.FullName ?? $"Employee #{request.EmployeeId}", $"Missing punch request #{request.Id} rejected");

            TempData["Success"] = "Missing punch request rejected successfully.";
            return RedirectToAction(nameof(DashboardDetails), new { widget = returnWidget, month, year });
        }

        private IEnumerable<Employee> GetActiveEmployeesForRange(DateTime fromDate, DateTime toDate, HashSet<int>? employeeIds = null)
        {
            return GetEmployeesForRange(fromDate, toDate, includeInactive: false, employeeIds);
        }

        private bool CanApproveVacationRequests()
        {
            return User.IsInRole(AuthRoles.Admin) || User.IsInRole(AuthRoles.HR) || User.IsInRole(AuthRoles.Manager);
        }

        private bool CanApproveMissingPunchRequests()
        {
            return User.IsInRole(AuthRoles.Admin) || User.IsInRole(AuthRoles.HR) || User.IsInRole(AuthRoles.Manager);
        }

        private bool IsAjaxRequest()
        {
            return string.Equals(Request.Headers["X-Requested-With"].ToString(), "XMLHttpRequest", StringComparison.OrdinalIgnoreCase);
        }

        private async Task<bool> IsManagerDecidingOwnRequestAsync(int employeeId)
        {
            if (!User.IsInRole(AuthRoles.Manager))
                return false;

            var employee = await GetCurrentUserEmployeeAsync();
            return employee?.Id == employeeId;
        }

        private (bool Success, string Message, int VacationDays) CreateVacationRequest(
            Employee employee,
            int vacationTypeId,
            DateTime startDate,
            DateTime endDate,
            int? vacationDays,
            string? notes)
        {
            var validation = ValidateVacationRequest(employee, vacationTypeId, startDate, endDate, vacationDays, null);
            if (!validation.Success)
                return validation;

            _repo.AddVacationRequest(new VacationRequest
            {
                EmployeeId = employee.Id,
                VacationTypeId = vacationTypeId,
                StartDate = startDate.Date,
                EndDate = endDate.Date,
                VacationDays = validation.VacationDays,
                Notes = notes,
                Status = VacationRequestStatuses.Pending
            });

            return validation;
        }

        private (bool Success, string Message, int VacationDays) ValidateVacationRequest(
            Employee employee,
            int vacationTypeId,
            DateTime startDate,
            DateTime endDate,
            int? vacationDays,
            int? currentRequestId)
        {
            var result = RequestWorkflowService.ValidateVacationRequest(
                employee,
                vacationTypeId,
                startDate,
                endDate,
                vacationDays,
                currentRequestId,
                _repo.GetDepartments(),
                _repo.GetHolidays(),
                _repo.GetVacationTypes(),
                _repo.GetVacations(),
                _repo.GetVacationRequests());

            return (result.Success, result.Message, result.VacationDays);
        }

        private List<DashboardVacationRequestRowViewModel> BuildVacationRequestRows(string? status, HashSet<int> employeeIds)
        {
            var employees = _repo.GetEmployees()
                .Where(e => employeeIds.Contains(e.Id))
                .ToDictionary(e => e.Id);
            var vacationTypes = _repo.GetVacationTypes().ToDictionary(t => t.Id);
            var requests = _repo.GetVacationRequests()
                .Where(r => employeeIds.Contains(r.EmployeeId))
                .ToList();

            foreach (var request in requests.Where(r =>
                         RequestWorkflowService.MarkRejectedIfApprovedVacationWasDeleted(
                             r,
                             vacationId => _repo.GetVacationById(vacationId) != null,
                             DateTime.UtcNow)))
            {
                _repo.UpdateVacationRequest(request);
            }

            return requests
                .Where(r => string.IsNullOrWhiteSpace(status) || string.Equals(r.Status, status, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => string.Equals(r.Status, VacationRequestStatuses.Pending, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(r => r.CreatedAt)
                .Select(r => new DashboardVacationRequestRowViewModel
                {
                    Id = r.Id,
                    EmployeeId = r.EmployeeId,
                    EmployeeName = employees.TryGetValue(r.EmployeeId, out var employee) ? employee.FullName : $"Employee #{r.EmployeeId}",
                    VacationTypeId = r.VacationTypeId,
                    VacationTypeName = vacationTypes.TryGetValue(r.VacationTypeId, out var vacationType) ? vacationType.Name : "Vacation",
                    StartDate = r.StartDate.Date,
                    EndDate = r.EndDate.Date,
                    VacationDays = r.VacationDays ?? 0,
                    Notes = r.Notes ?? string.Empty,
                    Status = r.Status,
                    DecisionNotes = r.DecisionNotes ?? string.Empty
                })
                .ToList();
        }

        private List<DashboardMissingPunchRequestRowViewModel> BuildMissingPunchRequestRows(string punchType, HashSet<int> employeeIds)
        {
            var employees = _repo.GetEmployees().ToDictionary(e => e.Id);

            return _repo.GetMissingPunchRequests()
                .Where(r => employeeIds.Contains(r.EmployeeId))
                .Where(r => string.Equals(r.PunchType, punchType, StringComparison.OrdinalIgnoreCase))
                .Where(r => string.Equals(r.Status, RequestStatuses.Pending, StringComparison.OrdinalIgnoreCase))
                .OrderBy(r => r.RequestedTimestamp)
                .Select(r =>
                {
                    employees.TryGetValue(r.EmployeeId, out var employee);
                    return new DashboardMissingPunchRequestRowViewModel
                    {
                        Id = r.Id,
                        EmployeeId = r.EmployeeId,
                        EmployeeName = employee?.FullName ?? $"Employee #{r.EmployeeId}",
                        PunchType = r.PunchType,
                        RequestedTimestamp = r.RequestedTimestamp,
                        Reason = r.Reason ?? string.Empty,
                        Notes = r.Notes ?? string.Empty,
                        Status = r.Status,
                        DecisionNotes = r.DecisionNotes ?? string.Empty,
                        CanDecide = !(User.IsInRole(AuthRoles.Manager) && IsCurrentUserEmployee(r.EmployeeId))
                    };
                })
                .ToList();
        }

        private bool IsCurrentUserEmployee(int employeeId)
        {
            var currentPersonalId = User.Identity?.Name;
            if (string.IsNullOrWhiteSpace(currentPersonalId))
                return false;

            return _repo.GetEmployees().Any(e =>
                e.Id == employeeId &&
                string.Equals(e.PersonalId, currentPersonalId, StringComparison.OrdinalIgnoreCase));
        }

        private bool HasExistingOrPendingMissingPunchRequest(int employeeId, string punchType, DateTime timestamp)
        {
            return RequestWorkflowService.HasExistingOrPendingMissingPunchRequest(
                _repo.GetPunches(),
                _repo.GetMissingPunchRequests(),
                employeeId,
                punchType,
                timestamp);
        }

        private static int? FindPendingMissingPunchRequestId(
            IEnumerable<MissingPunchRequest> requests,
            int employeeId,
            string punchType,
            DateTime timestamp)
        {
            return RequestWorkflowService.FindPendingMissingPunchRequestId(requests, employeeId, punchType, timestamp);
        }

        private IEnumerable<Employee> GetEmployeesForRange(DateTime fromDate, DateTime toDate, bool includeInactive, HashSet<int>? employeeIds = null)
        {
            return _repo.GetEmployees()
                .Where(e => employeeIds == null || employeeIds.Contains(e.Id))
                .Where(e => includeInactive || e.IsActive)
                .Where(e => !e.EmploymentStartDate.HasValue || e.EmploymentStartDate.Value.Date <= toDate.Date)
                .Where(e => !e.EmploymentEndDate.HasValue || e.EmploymentEndDate.Value.Date >= fromDate.Date)
                .OrderBy(e => e.FullName);
        }

        private static string FormatShiftRange(TimeSpan? start, TimeSpan? end)
        {
            if (!start.HasValue && !end.HasValue)
                return string.Empty;

            var startText = start?.ToString() ?? string.Empty;
            var endText = end?.ToString() ?? string.Empty;
            return $"{startText} - {endText}".Trim();
        }

        private List<DashboardDetailRowViewModel> BuildExtraPunchRows(DateTime monthStart, DateTime monthEnd, HashSet<int> employeeIds)
        {
            var calendarEntries = _repo.GetCalendarEntriesForMonth(monthStart.Year, monthStart.Month, null, null, null);
            var extraEntries = FilterToExtraPunches(calendarEntries)
                .SelectMany(kvp => kvp.Value)
                .Where(e => e.IsPunch && e.PunchId.HasValue && e.EmployeeId.HasValue && employeeIds.Contains(e.EmployeeId.Value))
                .GroupBy(e => e.PunchId!.Value)
                .Select(g => g.First())
                .OrderBy(e => e.EmployeeName)
                .ThenBy(e => e.PunchTime)
                .ToList();

            return extraEntries
                .Select(e => new DashboardDetailRowViewModel
                {
                    PrimaryText = e.EmployeeName,
                    SecondaryText = e.PunchTime.ToString("dd.MM.yyyy HH:mm"),
                    TertiaryText = e.PunchType,
                    QuaternaryText = e.Note ?? string.Empty
                })
                .ToList();
        }

        private List<DashboardDetailRowViewModel> BuildCurrentlyInRows(IEnumerable<Employee> employees)
        {
            var employeeList = employees.ToList();
            var employeeIds = employeeList.Select(e => e.Id).ToHashSet();
            var employeeById = employeeList.ToDictionary(e => e.Id);
            var departmentById = _repo.GetDepartments().ToDictionary(d => d.Id, d => d.Name);

            var latestPunches = _repo.GetPunches()
                .Where(p => employeeIds.Contains(p.EmployeeId))
                .Where(p => p.Timestamp >= DateTime.Today.AddDays(-1))
                .GroupBy(p => p.EmployeeId)
                .Select(g => g.OrderByDescending(p => p.Timestamp).First())
                .Where(p => string.Equals(p.PunchType, "In", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => employeeById[p.EmployeeId].FullName)
                .ToList();

            return latestPunches
                .Select(p => new DashboardDetailRowViewModel
                {
                    PrimaryText = employeeById[p.EmployeeId].FullName,
                    SecondaryText = p.Timestamp.ToString("dd.MM.yyyy HH:mm"),
                    TertiaryText = p.PunchType ?? string.Empty,
                    QuaternaryText = employeeById[p.EmployeeId].DepartmentId.HasValue &&
                                     departmentById.TryGetValue(employeeById[p.EmployeeId].DepartmentId!.Value, out var departmentName)
                        ? departmentName
                        : string.Empty,
                    EmployeeId = p.EmployeeId
                })
                .ToList();
        }

        private List<DashboardDetailRowViewModel> BuildInVacationRows(DateTime date, HashSet<int> employeeIds)
        {
            var employeesById = _repo.GetEmployees()
                .Where(e => employeeIds.Contains(e.Id))
                .ToDictionary(e => e.Id);
            var vacationTypesById = _repo.GetVacationTypes().ToDictionary(v => v.Id, v => v);

            return _repo.GetVacationsInRange(date, date)
                .Where(v => employeeIds.Contains(v.EmployeeId) && v.IsActive)
                .OrderBy(v => employeesById.ContainsKey(v.EmployeeId) ? employeesById[v.EmployeeId].FullName : string.Empty)
                .Select(v => new DashboardDetailRowViewModel
                {
                    PrimaryText = employeesById.TryGetValue(v.EmployeeId, out var employee) ? employee.FullName : $"Employee #{v.EmployeeId}",
                    SecondaryText = vacationTypesById.TryGetValue(v.VacationTypeId, out var vacationType)
                        ? $"{vacationType.Name} ({vacationType.Abbreviation})"
                        : "Vacation",
                    TertiaryText = $"{v.StartDate:dd.MM.yyyy} - {v.EndDate:dd.MM.yyyy}",
                    QuaternaryText = v.Notes ?? string.Empty
                })
                .ToList();
        }

        private List<DashboardDetailRowViewModel> BuildActiveEmployeeRows(IEnumerable<Employee> employees)
        {
            var departmentsById = _repo.GetDepartments().ToDictionary(d => d.Id, d => d.Name);
            var organisationsById = _repo.GetOrganisations().ToDictionary(o => o.Id, o => o.Name);

            return employees
                .OrderBy(e => e.FullName)
                .Select(e => new DashboardDetailRowViewModel
                {
                    PrimaryText = e.FullName,
                    SecondaryText = e.DepartmentId.HasValue && departmentsById.TryGetValue(e.DepartmentId.Value, out var deptName) ? deptName : string.Empty,
                    TertiaryText = e.OrganisationId.HasValue && organisationsById.TryGetValue(e.OrganisationId.Value, out var orgName) ? orgName : string.Empty,
                    QuaternaryText = $"{(e.EmploymentStartDate?.ToString("dd.MM.yyyy") ?? "-")} - {(e.EmploymentEndDate?.ToString("dd.MM.yyyy") ?? "")}".TrimEnd(' ', '-')
                })
                .ToList();
        }

        private DashboardDetailViewModel BuildBirthdayDetailViewModel(string widget, DateTime today, HashSet<int>? employeeIds = null)
        {
            var columns = new List<string> { "Employee", "Birthday", "Department", "Age" };
            var upcomingFrom = today.Date.AddDays(1);
            var upcomingTo = today.Date.AddDays(((int)DayOfWeek.Sunday - (int)today.DayOfWeek + 7) % 7);
            var upcomingRows = upcomingTo >= upcomingFrom
                ? BuildBirthdayRows(upcomingFrom, upcomingTo, employeeIds)
                : new List<DashboardDetailRowViewModel>();

            var vm = new DashboardDetailViewModel
            {
                WidgetKey = widget,
                Title = "Birthdays Today",
                Subtitle = today.ToString("dd.MM.yyyy"),
                IsError = false,
                Columns = columns,
                Rows = BuildBirthdayRows(today, employeeIds)
            };

            if (upcomingRows.Any())
            {
                vm.ExtraTables.Add(new DashboardDetailTableViewModel
                {
                    Title = "UpcomingThisWeek",
                    Subtitle = $"{upcomingFrom:dd.MM.yyyy} - {upcomingTo:dd.MM.yyyy}",
                    Columns = columns,
                    Rows = upcomingRows
                });
            }

            return vm;
        }

        private List<DashboardDetailRowViewModel> BuildBirthdayRows(DateTime today, HashSet<int>? employeeIds = null)
        {
            return BuildBirthdayRows(today.Date, today.Date, employeeIds);
        }

        private List<DashboardDetailRowViewModel> BuildBirthdayRows(DateTime fromDate, DateTime toDate, HashSet<int>? employeeIds = null)
        {
            var birthdayDateByMonthDay = EachDate(fromDate.Date, toDate.Date)
                .ToDictionary(d => (d.Month, d.Day), d => d);
            var birthdayDates = birthdayDateByMonthDay.Keys.ToHashSet();
            var departmentsById = _repo.GetDepartments().ToDictionary(d => d.Id, d => d.Name);

            return GetActiveEmployeesForRange(fromDate, toDate, employeeIds)
                .Where(e => e.BirthDate.HasValue && birthdayDates.Contains((e.BirthDate.Value.Month, e.BirthDate.Value.Day)))
                .OrderBy(e => birthdayDateByMonthDay[(e.BirthDate!.Value.Month, e.BirthDate.Value.Day)])
                .ThenBy(e => e.FullName)
                .Select(e =>
                {
                    var birthDate = e.BirthDate!.Value;
                    birthdayDateByMonthDay.TryGetValue((birthDate.Month, birthDate.Day), out var birthdayDate);

                    return new DashboardDetailRowViewModel
                    {
                        PrimaryText = e.FullName,
                        SecondaryText = birthDate.ToString("dd.MM"),
                        TertiaryText = e.DepartmentId.HasValue && departmentsById.TryGetValue(e.DepartmentId.Value, out var deptName) ? deptName : string.Empty,
                        QuaternaryText = CalculateAgeOnBirthday(birthDate, birthdayDate == default ? fromDate.Year : birthdayDate.Year).ToString()
                    };
                })
                .ToList();
        }

        private static int CalculateAgeOnBirthday(DateTime birthDate, int year)
        {
            return Math.Max(0, year - birthDate.Year);
        }

        private int CountUpcomingBirthdaysThisWeek(DateTime today, HashSet<int>? employeeIds = null)
        {
            var daysUntilSunday = ((int)DayOfWeek.Sunday - (int)today.DayOfWeek + 7) % 7;
            if (daysUntilSunday == 0)
                return 0;

            var fromDate = today.Date.AddDays(1);
            var toDate = today.Date.AddDays(daysUntilSunday);
            var birthdayDates = EachDate(fromDate, toDate)
                .Select(d => (d.Month, d.Day))
                .ToHashSet();

            return GetActiveEmployeesForRange(fromDate, toDate, employeeIds)
                .Count(e => e.BirthDate.HasValue && birthdayDates.Contains((e.BirthDate.Value.Month, e.BirthDate.Value.Day)));
        }

        private List<AutoPunchOutRunLog> GetDashboardAutoPunchOutRuns(DateTime today, HashSet<int>? employeeIds = null)
        {
            List<AutoPunchOutRunLog> FilterRunLogs(IEnumerable<AutoPunchOutRunLog> logs)
            {
                if (employeeIds == null)
                    return logs.ToList();

                return logs
                    .Select(r => new AutoPunchOutRunLog
                    {
                        Id = r.Id,
                        StartedAt = r.StartedAt,
                        FinishedAt = r.FinishedAt,
                        Status = r.Status,
                        Message = r.Message,
                        AddedPunches = r.AddedPunches
                            .Where(p => employeeIds.Contains(p.EmployeeId))
                            .ToList()
                    })
                    .ToList();
            }

            if (today.DayOfWeek != DayOfWeek.Monday)
            {
                return FilterRunLogs(_repo.GetAutoPunchOutRunLogs(1));
            }

            var fromDate = today.Date.AddDays(-3);
            var toDate = today.Date.AddDays(-1);

            return FilterRunLogs(_repo.GetAutoPunchOutRunLogs(50)
                .Where(r => r.FinishedAt.Date >= fromDate && r.FinishedAt.Date <= toDate)
                .OrderByDescending(r => r.FinishedAt));
        }

        private static string BuildAutoPunchOutSubtitle(DateTime today, List<AutoPunchOutRunLog> runLogs)
        {
            if (runLogs.Count == 0)
                return today.DayOfWeek == DayOfWeek.Monday ? "No runs for Fri-Sun" : "Never ran";

            if (today.DayOfWeek != DayOfWeek.Monday)
            {
                var lastRun = runLogs.First();
                return $"{lastRun.Status} at {lastRun.FinishedAt:dd.MM.yyyy HH:mm}";
            }

            var friday = today.Date.AddDays(-3);
            var saturday = today.Date.AddDays(-2);
            var sunday = today.Date.AddDays(-1);

            int CountFor(DateTime date) => runLogs
                .Where(r => r.FinishedAt.Date == date.Date)
                .Sum(r => r.AddedPunches.Count);

            return $"Fri {CountFor(friday)} / Sat {CountFor(saturday)} / Sun {CountFor(sunday)}";
        }

        private DashboardDetailViewModel BuildAutoPunchOutDetailViewModel(DateTime today, HashSet<int>? employeeIds = null)
        {
            var runLogs = GetDashboardAutoPunchOutRuns(today, employeeIds);
            var filterFrom = today.DayOfWeek == DayOfWeek.Monday ? today.Date.AddDays(-3) : today.Date;
            var filterTo = today.DayOfWeek == DayOfWeek.Monday ? today.Date.AddDays(-1) : today.Date;

            if (runLogs.Count == 0)
            {
                return new DashboardDetailViewModel
                {
                    WidgetKey = "auto-punch-out",
                    Title = "Auto Punch Out",
                    Subtitle = today.DayOfWeek == DayOfWeek.Monday ? "No runs for Fri-Sun" : "No runs yet",
                    IsError = false,
                    FilterFrom = filterFrom,
                    FilterTo = filterTo,
                    Columns = new List<string> { "Employee", "Punch Out", "Work Date", "Schedule" },
                    Rows = new List<DashboardDetailRowViewModel>()
                };
            }

            if (today.DayOfWeek != DayOfWeek.Monday)
            {
                var punchDates = runLogs
                    .SelectMany(r => r.AddedPunches)
                    .Select(p => p.PunchTimestamp.Date)
                    .ToList();

                var fallbackDate = runLogs.First().FinishedAt.Date;
                filterFrom = punchDates.Count > 0 ? punchDates.Min() : fallbackDate;
                filterTo = punchDates.Count > 0 ? punchDates.Max() : fallbackDate;
            }

            var subtitle = today.DayOfWeek == DayOfWeek.Monday
                ? $"{today.AddDays(-3):dd.MM.yyyy} - {today.AddDays(-1):dd.MM.yyyy} | {BuildAutoPunchOutSubtitle(today, runLogs)}"
                : $"{runLogs.First().Status} | Finished {runLogs.First().FinishedAt:dd.MM.yyyy HH:mm} | {runLogs.First().Message ?? string.Empty}".Trim().TrimEnd('|').Trim();

            return new DashboardDetailViewModel
            {
                WidgetKey = "auto-punch-out",
                Title = "Auto Punch Out",
                Subtitle = subtitle,
                IsError = false,
                FilterFrom = filterFrom,
                FilterTo = filterTo,
                Columns = new List<string> { "Employee", "Punch Out", "Work Date", "Schedule" },
                Rows = runLogs
                    .SelectMany(r => r.AddedPunches)
                    .OrderBy(p => p.EmployeeName)
                    .ThenBy(p => p.PunchTimestamp)
                    .Select(p => new DashboardDetailRowViewModel
                    {
                        PrimaryText = p.EmployeeName,
                        SecondaryText = p.PunchTimestamp.ToString("dd.MM.yyyy HH:mm"),
                        TertiaryText = p.WorkDate.ToString("dd.MM.yyyy"),
                        QuaternaryText = p.ScheduleText
                    })
                    .ToList()
            };
        }

        private static (int MaleCount, int FemaleCount) BuildGenderSummary(IEnumerable<Employee> employees)
        {
            int male = 0;
            int female = 0;

            foreach (var employee in employees)
            {
                var gender = employee.Gender?.Trim();
                if (string.IsNullOrWhiteSpace(gender))
                    continue;

                if (gender.Contains("\u10DB\u10D0\u10DB\u10E0", StringComparison.OrdinalIgnoreCase) ||
                    gender.Equals("male", StringComparison.OrdinalIgnoreCase) ||
                    gender.Equals("m", StringComparison.OrdinalIgnoreCase))
                {
                    male++;
                }
                else if (gender.Contains("\u10DB\u10D3\u10D4\u10D3", StringComparison.OrdinalIgnoreCase) ||
                         gender.Equals("female", StringComparison.OrdinalIgnoreCase) ||
                         gender.Equals("f", StringComparison.OrdinalIgnoreCase))
                {
                    female++;
                }
            }

            return (male, female);
        }

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error()
        {
            return View(new ErrorViewModel
            {
                RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier
            });
        }

        // Simple manual punch endpoint used by Index view (separate from kiosk API)
        [HttpPost]
        public IActionResult Punch(int employeeId, string punchType, string? note = null)
        {
            _repo.AddPunch(new Punch
            {
                EmployeeId = employeeId,
                PunchType = punchType,
                Timestamp = DateTime.Now,
                CreatedAt = DateTime.Now,
                IsManualCreated = true,
                IsManualEdited = false,
                UpdatedAt = null,
                Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()
            });

            ViewBag.Message = "Punch recorded!";
            return View("Index");
        }

        // -----------------------------
        // Missing punch suggestions (shown on Calendar page)
        // -----------------------------
        public sealed class PunchTypeChangeSuggestion
        {
            public int PunchId { get; set; }
            public int EmployeeId { get; set; }
            public string EmployeeName { get; set; } = "";
            public DateTime Timestamp { get; set; }
            public string CurrentType { get; set; } = "";
            public string ProposedType { get; set; } = "";
            public string Reason { get; set; } = "";
            public string? ScheduleType { get; set; }
            public TimeSpan? ShiftStart { get; set; }
            public TimeSpan? ShiftEnd { get; set; }
        }

        private static IEnumerable<DateTime> EachDate(DateTime from, DateTime toInclusive)
        {
            for (var d = from.Date; d <= toInclusive.Date; d = d.AddDays(1))
                yield return d;
        }

        private static string NormType(string? t) => (t ?? "").Trim();

        private static (DateTime shiftStart, DateTime shiftEnd) GetShiftWindow(DateTime date, Schedule s)
        {
            var start = date.Date + s.ShiftStart;
            var isNight = s.ShiftEnd < s.ShiftStart;
            var end = isNight ? date.Date.AddDays(1) + s.ShiftEnd : date.Date + s.ShiftEnd;
            return (start, end);
        }

        private static bool HasPunchOfTypeInRange(IEnumerable<Punch> punches, string punchType, DateTime from, DateTime to)
        {
            return punches.Any(p =>
                NormType(p.PunchType).Equals(punchType, StringComparison.OrdinalIgnoreCase) &&
                p.Timestamp >= from && p.Timestamp <= to);
        }

        private static bool HasPunchNear(IEnumerable<Punch> punches, string punchType, DateTime ts, TimeSpan tolerance)
        {
            var from = ts - tolerance;
            var to = ts + tolerance;
            return HasPunchOfTypeInRange(punches, punchType, from, to);
        }

        private static bool IsAutoPunch(Punch p)
        {
            return p.IsManualCreated == false && p.IsManualEdited == false;
        }

        private static DateTime GetEffectiveWorkDate(Schedule s, DateTime ts)
        {
            bool isNightShift = s.ShiftEnd < s.ShiftStart;

            if (!isNightShift)
                return ts.Date;

            var gap = s.ShiftStart - s.ShiftEnd;
            if (gap < TimeSpan.Zero)
                gap = gap.Add(TimeSpan.FromDays(1));

            var cutoff = s.ShiftEnd + TimeSpan.FromTicks(gap.Ticks / 2);

            if (ts.TimeOfDay < cutoff)
                return ts.AddDays(-1).Date;

            return ts.Date;
        }

        private static bool IsScheduleMatchForTimestamp(Schedule s, DateTime ts)
        {
            var effectiveDate = GetEffectiveWorkDate(s, ts);
            var effectiveDay = effectiveDate.DayOfWeek;

            if (s.Days != null && s.Days.Count > 0 && !s.Days.Contains(effectiveDay))
                return false;

            if (s.StartDate.Date > effectiveDate) return false;
            if (s.EndDate.Date < effectiveDate) return false;

            return true;
        }

        private static Dictionary<int, (string proposedType, string reason)> BuildProposedTypeMap(
            Schedule schedule,
            List<Punch> punches,
            Dictionary<(int EmployeeId, DateTime Date), HourAdjustment>? hourAdjustmentsByEmployeeDate = null)
        {
            var map = new Dictionary<int, (string proposedType, string reason)>();
            bool isNightShift = schedule.ShiftEnd < schedule.ShiftStart;

            foreach (var p in punches.OrderBy(x => x.Timestamp))
            {
                string proposedType;
                string reason;

                if (!isNightShift)
                {
                    // A late arrival is still an In, even after the shift midpoint.
                    if (string.Equals(p.PunchType, "In", StringComparison.OrdinalIgnoreCase) &&
                        p.Timestamp.TimeOfDay >= schedule.ShiftStart &&
                        p.Timestamp.TimeOfDay < schedule.ShiftEnd &&
                        !string.Equals(punches.Where(previous => previous.Timestamp.Date == p.Timestamp.Date &&
                                previous.Timestamp < p.Timestamp)
                            .OrderByDescending(previous => previous.Timestamp).FirstOrDefault()?.PunchType,
                            "In", StringComparison.OrdinalIgnoreCase))
                    {
                        map[p.Id] = ("In", "Day shift: arrival during scheduled hours");
                        continue;
                    }

                    var shiftLength = schedule.ShiftEnd - schedule.ShiftStart;
                    var midpoint = schedule.ShiftStart.Add(TimeSpan.FromTicks(shiftLength.Ticks / 2));

                    if (p.Timestamp.TimeOfDay < midpoint)
                    {
                        proposedType = "In";
                        reason = $"Day shift: before midpoint {midpoint:hh\\:mm}";
                    }
                    else
                    {
                        proposedType = "Out";
                        reason = $"Day shift: from midpoint {midpoint:hh\\:mm}";
                    }
                }
                else
                {
                    var effectiveDate = GetEffectiveWorkDate(schedule, p.Timestamp).Date;
                    var shiftStart = effectiveDate + schedule.ShiftStart;
                    var shiftEnd = effectiveDate.AddDays(1) + schedule.ShiftEnd;
                    var lateAdjustment = GetLateComingAdjustmentForShift(
                        schedule.EmployeeId,
                        effectiveDate,
                        shiftEnd.Date,
                        hourAdjustmentsByEmployeeDate);

                    if (lateAdjustment > 0)
                    {
                        var adjustedShiftEnd = shiftEnd.AddHours(-lateAdjustment);
                        if (adjustedShiftEnd > shiftStart)
                        {
                            var adjustedMidpoint = shiftStart.AddTicks((adjustedShiftEnd - shiftStart).Ticks / 2);
                            if (p.Timestamp < adjustedMidpoint)
                            {
                                proposedType = "In";
                                reason = $"Night shift with late adjustment: before adjusted midpoint {adjustedMidpoint:dd.MM HH:mm}";
                            }
                            else
                            {
                                proposedType = "Out";
                                reason = $"Night shift with late adjustment: from adjusted midpoint {adjustedMidpoint:dd.MM HH:mm}";
                            }

                            map[p.Id] = (proposedType, reason);
                            continue;
                        }
                    }

                    var gap = schedule.ShiftStart - schedule.ShiftEnd;
                    if (gap < TimeSpan.Zero)
                        gap = gap.Add(TimeSpan.FromDays(1));

                    var cutoff = schedule.ShiftEnd + TimeSpan.FromTicks(gap.Ticks / 2);

                    if (p.Timestamp.TimeOfDay < cutoff)
                    {
                        proposedType = "Out";
                        reason = $"Night shift: morning side (< {cutoff:hh\\:mm})";
                    }
                    else
                    {
                        proposedType = "In";
                        reason = $"Night shift: evening side (>= {cutoff:hh\\:mm})";
                    }
                }

                map[p.Id] = (proposedType, reason);
            }

            return map;
        }

        private static int GetLateComingAdjustmentForShift(
            int employeeId,
            DateTime shiftStartDate,
            DateTime shiftEndDate,
            Dictionary<(int EmployeeId, DateTime Date), HourAdjustment>? hourAdjustmentsByEmployeeDate)
        {
            if (hourAdjustmentsByEmployeeDate == null)
                return 0;

            var lateHours = 0;
            if (hourAdjustmentsByEmployeeDate.TryGetValue((employeeId, shiftStartDate.Date), out var startAdjustment) &&
                startAdjustment.LateComingHours.HasValue)
            {
                lateHours = Math.Max(lateHours, startAdjustment.LateComingHours.Value);
            }

            if (shiftEndDate.Date != shiftStartDate.Date &&
                hourAdjustmentsByEmployeeDate.TryGetValue((employeeId, shiftEndDate.Date), out var endAdjustment) &&
                endAdjustment.LateComingHours.HasValue)
            {
                lateHours = Math.Max(lateHours, endAdjustment.LateComingHours.Value);
            }

            return lateHours;
        }

        private HashSet<DateTime> GetHolidayDateSet(DateTime fromDate, DateTime toDate)
        {
            return _repo.GetHolidaysInRange(fromDate, toDate)
                .Select(h => h.Date.Date)
                .ToHashSet();
        }

        private Dictionary<int, HashSet<DateTime>> GetVacationDatesByEmployee(HashSet<int> employeeIds, DateTime fromDate, DateTime toDate)
        {
            var result = new Dictionary<int, HashSet<DateTime>>();

            var vacations = _repo.GetVacationsInRange(fromDate, toDate)
                .Where(v => employeeIds.Contains(v.EmployeeId))
                .ToList();

            foreach (var vacation in vacations)
            {
                var start = vacation.StartDate.Date < fromDate.Date ? fromDate.Date : vacation.StartDate.Date;
                var end = vacation.EndDate.Date > toDate.Date ? toDate.Date : vacation.EndDate.Date;

                if (!result.TryGetValue(vacation.EmployeeId, out var dates))
                {
                    dates = new HashSet<DateTime>();
                    result[vacation.EmployeeId] = dates;
                }

                foreach (var day in EachDate(start, end))
                    dates.Add(day.Date);
            }

            return result;
        }

        private static bool TryParseMissingSuggestionKey(string key, out int employeeId, out string type, out DateTime timestamp)
        {
            return RequestWorkflowService.TryParseMissingSuggestionKey(key, out employeeId, out type, out timestamp);
        }

        private List<(DateTime startDate, DateTime endDate)> BuildDateRanges(IEnumerable<DateTime> dates)
        {
            var orderedDates = dates
                .Select(d => d.Date)
                .Distinct()
                .OrderBy(d => d)
                .ToList();

            var ranges = new List<(DateTime startDate, DateTime endDate)>();
            if (orderedDates.Count == 0)
                return ranges;

            var rangeStart = orderedDates[0];
            var rangeEnd = orderedDates[0];

            for (var i = 1; i < orderedDates.Count; i++)
            {
                var current = orderedDates[i];
                if (current == rangeEnd.AddDays(1))
                {
                    rangeEnd = current;
                    continue;
                }

                ranges.Add((rangeStart, rangeEnd));
                rangeStart = current;
                rangeEnd = current;
            }

            ranges.Add((rangeStart, rangeEnd));
            return ranges;
        }

        private List<Employee> GetEmployeesWithEffectivePhoto(
            IEnumerable<int>? relevantEmployeeIds = null,
            IEnumerable<Employee>? employeeSource = null)
        {
            var employees = (employeeSource ?? _repo.GetEmployees()).ToList();
            var employeeIdsToResolve = (relevantEmployeeIds ?? employees.Select(e => e.Id))
                .Distinct()
                .ToHashSet();

            var employeesMissingPhotos = employees
                .Where(e => employeeIdsToResolve.Contains(e.Id) && string.IsNullOrWhiteSpace(e.PhotoUrl))
                .Select(e => e.Id)
                .ToList();

            var firstPunchImages = _repo.GetFirstPunchImagesForEmployees(employeesMissingPhotos);

            foreach (var employee in employees)
            {
                if (string.IsNullOrWhiteSpace(employee.PhotoUrl) &&
                    firstPunchImages.TryGetValue(employee.Id, out var imageUrl) &&
                    !string.IsNullOrWhiteSpace(imageUrl))
                {
                    employee.PhotoUrl = imageUrl;
                }
            }

            return employees;
        }

private List<MissingPunchSuggestion> BuildMissingPunchSuggestions(
    IEnumerable<Employee> employees,
    DateTime fromDate,
    DateTime toDate,
    bool includeMissingIn,
    bool includeMissingOut)
{
    var employeeList = employees.ToList();
    var employeeIds = employeeList.Select(e => e.Id).ToHashSet();
    var punchWindowFrom = fromDate.Date.AddDays(-1);
    var punchWindowToExclusive = toDate.Date.AddDays(2);
    var administrationSettings = _repo.GetAdministrationSettings();
    var missingInLookbackMinutes = administrationSettings.MissingInLookbackMinutes > 0
        ? administrationSettings.MissingInLookbackMinutes
        : 120;

    return AttendanceDetectionService.BuildMissingPunchSuggestions(
        employeeList,
        _repo.GetSchedules().Where(s => employeeIds.Contains(s.EmployeeId)),
        _repo.GetPunches()
            .Where(p => employeeIds.Contains(p.EmployeeId))
            .Where(p => p.Timestamp >= punchWindowFrom && p.Timestamp < punchWindowToExclusive),
        _repo.GetVacationsInRange(fromDate, toDate),
        _repo.GetHolidaysInRange(fromDate, toDate),
        fromDate,
        toDate,
        includeMissingIn,
        includeMissingOut,
        DateTime.Now,
        missingInLookbackMinutes);
}

        private List<PunchTypeChangeSuggestion> BuildPunchTypeChangeSuggestions(
            IEnumerable<Employee> employees,
            DateTime fromDate,
            DateTime toDate)
        {
            var employeeIds = employees.Select(e => e.Id).ToHashSet();
            var holidayDates = GetHolidayDateSet(fromDate, toDate);
            var vacationDatesByEmployee = GetVacationDatesByEmployee(employeeIds, fromDate, toDate);
            var employeesById = employees.ToDictionary(e => e.Id);

            var punchWindowFrom = fromDate.Date.AddDays(-1);
            var punchWindowToExclusive = toDate.Date.AddDays(2);

            var punches = _repo.GetPunches()
                .Where(p => employeeIds.Contains(p.EmployeeId))
                .Where(p => p.Timestamp >= punchWindowFrom && p.Timestamp < punchWindowToExclusive)
                .ToList();

            var hourAdjustmentsByEmployeeDate = _repo.GetHourAdjustmentsInRange(punchWindowFrom, punchWindowToExclusive)
                .Where(a => employeeIds.Contains(a.EmployeeId))
                .GroupBy(a => (a.EmployeeId, Date: a.Date.Date))
                .ToDictionary(g => g.Key, g => g.First());

            var schedules = _repo.GetSchedules()
                .Where(s => employeeIds.Contains(s.EmployeeId))
                .Where(s => s.StartDate.Date <= toDate.Date && s.EndDate.Date >= fromDate.Date)
                .ToList();

            var suggestions = new List<PunchTypeChangeSuggestion>();
            var acceptedCells = _repo.GetVarianceResolutionsInRange(fromDate.Date, toDate.Date)
                .Where(r => string.Equals(r.Status, "Ok", StringComparison.OrdinalIgnoreCase))
                .Select(r => (r.EmployeeId, r.Date.Date, Type: r.PunchType.ToUpperInvariant()))
                .ToHashSet();

            foreach (var schedule in schedules)
            {
                if (!employeesById.TryGetValue(schedule.EmployeeId, out var employee))
                    continue;

                vacationDatesByEmployee.TryGetValue(schedule.EmployeeId, out var empVacationDates);

                var schedulePunches = punches
                    .Where(p => p.EmployeeId == schedule.EmployeeId)
                    .Where(IsAutoPunch)
                    .Where(p => IsScheduleMatchForTimestamp(schedule, p.Timestamp))
                    .Where(p =>
                    {
                        var effectiveDate = GetEffectiveWorkDate(schedule, p.Timestamp).Date;
                        if (effectiveDate < fromDate.Date || effectiveDate > toDate.Date)
                            return false;
                        if (holidayDates.Contains(effectiveDate))
                            return false;
                        if (empVacationDates != null && empVacationDates.Contains(effectiveDate))
                            return false;
                        return true;
                    })
                    .ToList();

                if (schedulePunches.Count == 0)
                    continue;

                var proposedMap = BuildProposedTypeMap(schedule, schedulePunches, hourAdjustmentsByEmployeeDate);

                foreach (var punch in schedulePunches.OrderBy(p => p.Timestamp))
                {
                    var currentType = punch.PunchType ?? string.Empty;
                    if (acceptedCells.Contains((punch.EmployeeId,
                        GetEffectiveWorkDate(schedule, punch.Timestamp).Date, currentType.ToUpperInvariant())))
                        continue;
                    if (!proposedMap.TryGetValue(punch.Id, out var proposed))
                        continue;

                    if (string.Equals(currentType, proposed.proposedType, StringComparison.OrdinalIgnoreCase))
                        continue;

                    suggestions.Add(new PunchTypeChangeSuggestion
                    {
                        PunchId = punch.Id,
                        EmployeeId = punch.EmployeeId,
                        EmployeeName = employee.FullName,
                        Timestamp = punch.Timestamp,
                        CurrentType = currentType,
                        ProposedType = proposed.proposedType,
                        Reason = proposed.reason,
                        ScheduleType = schedule.ScheduleType,
                        ShiftStart = schedule.ShiftStart,
                        ShiftEnd = schedule.ShiftEnd
                    });
                }
            }

            return suggestions
                .OrderBy(s => s.EmployeeName)
                .ThenBy(s => s.Timestamp)
                .ToList();
        }

        private static Dictionary<DateTime, List<CalendarEntry>> FilterToExtraPunches(
            Dictionary<DateTime, List<CalendarEntry>> calendarEntries)
        {
            return AttendanceDetectionService.FilterToExtraPunches(calendarEntries);
        }

        private static int GetMaxAdjustmentHours(string adjustmentType)
        {
            return string.Equals(adjustmentType, "LateComing", StringComparison.OrdinalIgnoreCase) ? 15 : 9;
        }

        private static bool NightShiftLateAdjustmentEndsOnSameDay(
            CalendarEntry schedule,
            IGrouping<int, CalendarEntry> employeeGroup,
            DateTime date,
            Dictionary<DateTime, List<CalendarEntry>> calendarEntries)
        {
            var lateHours = employeeGroup
                .Where(e => e.IsHourAdjustment && e.LateComingHours.HasValue && e.Date.Date == date.Date)
                .Select(e => e.LateComingHours!.Value)
                .DefaultIfEmpty(0)
                .Max();

            if (lateHours <= 0)
                return false;

            var realShiftEnd = schedule.ScheduleEnd;
            if (schedule.ScheduleId.HasValue &&
                calendarEntries.TryGetValue(date.Date.AddDays(1), out var nextDayEntries))
            {
                var continuation = nextDayEntries.FirstOrDefault(e =>
                    e.EmployeeId == schedule.EmployeeId &&
                    e.ScheduleId == schedule.ScheduleId &&
                    e.IsNightShift &&
                    e.IsScheduleContinuation);
                if (continuation != null)
                    realShiftEnd = continuation.ScheduleEnd;
            }

            var originalShiftEnd = date.Date.AddDays(1) + realShiftEnd;
            var adjustedShiftEnd = originalShiftEnd.AddHours(-lateHours);
            return adjustedShiftEnd.Date == date.Date;
        }
        // -----------------------------
        // âœ… PunchLog (filters + default current month)
        // NOTE: This now returns a ViewModel (PunchLogViewModel), not List<Punch>.
        // You must update PunchLog.cshtml to accept PunchLogViewModel.
        // -----------------------------
        public async Task<IActionResult> PunchLog(DateTime? from, DateTime? to, string? punchType, string? punchCondition, int? employeeId)
        {
            var now = DateTime.Now;
            var defaultFrom = new DateTime(now.Year, now.Month, now.Day);
            var defaultTo = defaultFrom;
            var accessibleEmployees = await _userAccessService.GetAccessibleEmployeesAsync(User);
            var accessibleEmployeeIds = accessibleEmployees.Select(e => e.Id).ToHashSet();

            var vm = new PunchLogViewModel
            {
                From = from ?? defaultFrom,
                To = to ?? defaultTo,
                PunchType = string.IsNullOrWhiteSpace(punchType) ? null : punchType,
                PunchCondition = string.IsNullOrWhiteSpace(punchCondition) ? null : punchCondition,
                EmployeeId = employeeId,
                Employees = accessibleEmployees
            };

            // Use repo data
            var q = _repo.GetAllPunches()
                .Where(p => accessibleEmployeeIds.Contains(p.EmployeeId))
                .AsQueryable();

            // âœ… Inclusive day range: [From 00:00, To+1day 00:00)
            var fromDt = vm.From.Date;
            var toExclusive = vm.To.Date.AddDays(1);

            q = q.Where(p => p.Timestamp >= fromDt && p.Timestamp < toExclusive);

            if (vm.EmployeeId.HasValue)
                q = q.Where(p => p.EmployeeId == vm.EmployeeId.Value);

            if (!string.IsNullOrWhiteSpace(vm.PunchType))
                q = q.Where(p => p.PunchType.Equals(vm.PunchType, StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrWhiteSpace(vm.PunchCondition))
            {
                q = vm.PunchCondition switch
                {
                    "auto" => q.Where(p => !p.IsManualCreated && !p.IsManualEdited && !p.IsAutoPunchOut),
                    "autoB" => q.Where(p => p.IsAutoPunchOut),
                    "edited" => q.Where(p => p.IsManualEdited),
                    "added" => q.Where(p => p.IsManualCreated),
                    _ => q
                };
            }

            vm.Punches = q
                .OrderBy(p => p.Timestamp)
                .ToList();

            var punchIds = vm.Punches.Select(p => p.Id).ToList();
            if (punchIds.Any())
            {
                var punchPrefixes = punchIds
                    .Select(id => new { Id = id, Prefix = $"Punch #{id}:" })
                    .ToList();
                var histories = await _authDb.AuditLogs
                    .AsNoTracking()
                    .Where(a => a.Action == "AddPunch" || a.Action == "EditPunch" || a.Action == "DeletePunch")
                    .OrderByDescending(a => a.TimestampUtc)
                    .Take(2000)
                    .ToListAsync();

                vm.PunchHistory = punchPrefixes.ToDictionary(
                    p => p.Id,
                    p => histories
                        .Where(h => h.Details.StartsWith(p.Prefix, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(h => h.TimestampUtc)
                        .ToList());
            }

            ViewBag.HidePunchImages = _repo.GetAdministrationSettings().HidePunchImages;

            return View(vm);
        }

        // âœ… ADD punch from PunchLog
        [HttpPost]
        public async Task<IActionResult> AddPunchFromPunchLog(
            int employeeId,
            DateTime punchDate,
            string punchTime,
            string punchType,
            string? note,
            DateTime from,
            DateTime to,
            string? filterPunchType,
            string? filterPunchCondition,
            int? filterEmployeeId)
        {
            if (!CanManageCalendarActions())
                return Forbid();

            if (!await _userAccessService.CanAccessEmployeeAsync(User, employeeId))
                return Forbid();

            if (!TimeSpan.TryParse(punchTime, out var time))
            {
                TempData["Error"] = "Invalid time format";
                return RedirectToAction("PunchLog");
            }

            var timestamp = punchDate.Date + time;

            var punch = new Punch
            {
                EmployeeId = employeeId,
                PunchType = punchType,
                Timestamp = timestamp,
                CreatedAt = DateTime.Now,
                Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()
            };

            // âœ… Manual flag fields (only if you added them to Punch model)
            punch.IsManualCreated = true;
            punch.IsManualEdited = false;
            punch.UpdatedAt = null;

            _repo.AddPunch(punch);
            await LogPunchAuditAsync("AddPunch", punch, FormatPunch(punch));

            TempData["Success"] = "Punch added successfully";

            return RedirectToAction("PunchLog", new
            {
                from,
                to,
                punchType = filterPunchType,
                punchCondition = filterPunchCondition,
                employeeId = filterEmployeeId
            });
        }

        // âœ… EDIT punch from PunchLog
        [HttpPost]
        public async Task<IActionResult> EditPunchFromPunchLog(
            int punchId,
            DateTime punchDate,
            string punchTime,
            string punchType,
            string? note,
            DateTime from,
            DateTime to,
            string? filterPunchType,
            string? filterPunchCondition,
            int? filterEmployeeId)
        {
            if (!CanManageCalendarActions())
                return Forbid();

            var punch = _repo.GetPunches().FirstOrDefault(p => p.Id == punchId);
            if (punch == null)
            {
                TempData["Error"] = "Punch not found";
                return RedirectToAction("PunchLog");
            }

            if (!await _userAccessService.CanAccessEmployeeAsync(User, punch.EmployeeId))
                return Forbid();

            if (!TimeSpan.TryParse(punchTime, out var time))
            {
                TempData["Error"] = "Invalid time format";
                return RedirectToAction("PunchLog");
            }

            var before = new Punch
            {
                Id = punch.Id,
                EmployeeId = punch.EmployeeId,
                Timestamp = punch.Timestamp,
                PunchType = punch.PunchType,
                Note = punch.Note
            };

            punch.Timestamp = punchDate.Date + time;
            punch.PunchType = punchType;
            punch.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();

            // âœ… Manual flag fields (only if you added them to Punch model)
            punch.IsManualEdited = true;
            punch.UpdatedAt = DateTime.Now;

            _repo.UpdatePunch(punch);
            await LogPunchAuditAsync("EditPunch", punch, $"{FormatPunch(before)} -> {FormatPunch(punch)}");

            TempData["Success"] = "Punch updated successfully";

            return RedirectToAction("PunchLog", new
            {
                from,
                to,
                punchType = filterPunchType,
                punchCondition = filterPunchCondition,
                employeeId = filterEmployeeId
            });
        }

        // âœ… DELETE punch from PunchLog
        [HttpPost]
        public async Task<IActionResult> DeletePunchFromPunchLog(
            int punchId,
            DateTime from,
            DateTime to,
            string? filterPunchType,
            string? filterPunchCondition,
            int? filterEmployeeId)
        {
            if (!CanManageCalendarActions())
                return Forbid();

            var punch = _repo.GetPunches().FirstOrDefault(p => p.Id == punchId);
            if (punch == null)
            {
                TempData["Error"] = "Punch not found";
                return RedirectToAction("PunchLog");
            }

            if (!await _userAccessService.CanAccessEmployeeAsync(User, punch.EmployeeId))
                return Forbid();

            DeletePunchImageFile(punch);
            _repo.DeletePunch(punchId);
            await LogPunchAuditAsync("DeletePunch", punch, FormatPunch(punch));

            TempData["Success"] = "Punch deleted successfully";

            return RedirectToAction("PunchLog", new
            {
                from,
                to,
                punchType = filterPunchType,
                punchCondition = filterPunchCondition,
                employeeId = filterEmployeeId
            });
        }

        // -----------------------------
        // Calendar (unchanged)
        // -----------------------------
        public async Task<IActionResult> Calendar(
            int? employeeId,
            int? organisationId,
            int? departmentId,
            bool showExtraPunchesOnly = false,
            bool showMissing = false,
            bool showPunchTypeSuggestions = false,
            DateTime? missingFrom = null,
            DateTime? missingTo = null,
            bool includeMissingIn = false,
            bool includeMissingOut = false,
            int month = 0,
            int year = 0)
        {
            var now = DateTime.Now;
            if (month == 0) month = now.Month;
            if (year == 0) year = now.Year;
            if (year >= 10000) year = 9999;
            var accessibleEmployees = await _userAccessService.GetAccessibleEmployeesAsync(User);
            var accessibleEmployeeIds = accessibleEmployees.Select(e => e.Id).ToHashSet();
            var accessibleDepartments = await _userAccessService.GetAccessibleDepartmentsAsync(User);
            var accessibleDepartmentIds = accessibleDepartments.Select(d => d.Id).ToHashSet();

            if (employeeId.HasValue && !accessibleEmployeeIds.Contains(employeeId.Value))
                return Forbid();
            if (departmentId.HasValue && !accessibleDepartmentIds.Contains(departmentId.Value))
                return Forbid();

            var calendarEntries =
                _repo.GetCalendarEntriesForMonth(
                    year, month, employeeId, organisationId, departmentId);
            calendarEntries = calendarEntries
                .Select(kvp => new
                {
                    kvp.Key,
                    Entries = kvp.Value
                        .Where(e => !e.EmployeeId.HasValue || accessibleEmployeeIds.Contains(e.EmployeeId.Value))
                        .ToList()
                })
                .Where(x => x.Entries.Any())
                .ToDictionary(x => x.Key, x => x.Entries);
            var administrationSettings = _repo.GetAdministrationSettings();
            ViewBag.CalendarPunchGraceMinutes = administrationSettings.CalendarPunchGraceMinutes > 0
                ? administrationSettings.CalendarPunchGraceMinutes
                : 15;

            var displayedEmployeeIds = calendarEntries.Values
                .SelectMany(entries => entries)
                .Where(entry => entry.EmployeeId.HasValue)
                .Select(entry => entry.EmployeeId!.Value)
                .Distinct()
                .ToList();

            var calendarFilterEmployees = accessibleEmployees.AsEnumerable();
            if (organisationId.HasValue)
                calendarFilterEmployees = calendarFilterEmployees.Where(e => e.OrganisationId == organisationId.Value);
            if (departmentId.HasValue)
                calendarFilterEmployees = calendarFilterEmployees.Where(e => e.DepartmentId == departmentId.Value);
            var calendarFilterEmployeeList = calendarFilterEmployees
                .OrderBy(e => e.FullName)
                .ToList();

            if (showExtraPunchesOnly)
                calendarEntries = FilterToExtraPunches(calendarEntries);

            var groupedCalendarEntries = calendarEntries.ToDictionary(
                kvp => kvp.Key,
                kvp => kvp.Value
                    .GroupBy(e => e.EmployeeName)
                    .Select(g => new CalendarEmployeeGroup
                    {
                        EmployeeName = g.Key,
                        EmployeeId = g.First().EmployeeId,
                        Punches = g.Where(e => e.IsPunch)
                            .OrderBy(e => e.PunchTime)
                            .ToList(),
                        Schedules = g.Where(e => !e.IsPunch && !e.IsVacation && !e.IsHourAdjustment)
                            .OrderBy(e => e.ScheduleStart)
                            .ThenBy(e => e.ScheduleEnd)
                            .ToList(),
                        Vacations = g.Where(e => e.IsVacation)
                            .OrderBy(e => e.VacationStartDate)
                            .ThenBy(e => e.VacationEndDate)
                            .ToList(),
                        HourAdjustments = g.Where(e => e.IsHourAdjustment)
                            .OrderBy(e => e.HourAdjustmentId)
                            .ToList()
                    })
                    .ToList());

            var hidePunchImages = administrationSettings.HidePunchImages;
            var hideProfilePictures = administrationSettings.HideProfilePictures;

            var viewModel = new CalendarViewModel
            {
                Year = year,
                Month = month,
                SelectedEmployeeId = employeeId,
                SelectedOrganisationId = organisationId,
                SelectedDepartmentId = departmentId,
                Employees = hideProfilePictures
                    ? calendarFilterEmployeeList
                    : GetEmployeesWithEffectivePhoto(
                        calendarFilterEmployeeList.Select(e => e.Id),
                        calendarFilterEmployeeList),
                Organisations = _repo.GetOrganisations().ToList(),
                Departments = organisationId.HasValue
                    ? accessibleDepartments
                        .Where(d => d.OrganisationId == organisationId.Value)
                        .ToList()
                    : accessibleDepartments.ToList(),
                Holidays = _repo.GetHolidaysInRange(
                        new DateTime(year, month, 1),
                        new DateTime(year, month, DateTime.DaysInMonth(year, month)))
                    .OrderBy(h => h.Date)
                    .ToList(),
                VacationTypes = _repo.GetVacationTypes()
                    .Where(v => v.IsActive)
                    .OrderBy(v => v.Name)
                    .ToList(),
                CalendarEntries = calendarEntries,
                GroupedCalendarEntries = groupedCalendarEntries
            };

            ViewBag.ShowExtraPunchesOnly = showExtraPunchesOnly;
            ViewBag.HidePunchImages = hidePunchImages;
            ViewBag.HideProfilePictures = hideProfilePictures;
            ViewBag.CurrentEmployeeId = (await GetCurrentUserEmployeeAsync())?.Id;
            ViewBag.CanRequestMissingPunches = true;
            ViewBag.VacationHolidayDates = _repo.GetHolidays()
                .Select(h => h.Date.ToString("yyyy-MM-dd"))
                .ToList();

            // -----------------------------
            // Missing punches preview (schedule-based) - shown on Calendar view
            // -----------------------------
            if (showMissing || showPunchTypeSuggestions)
            {
                var periodFrom = (missingFrom ?? new DateTime(year, month, 1)).Date;
                var periodTo = (missingTo ?? new DateTime(year, month, DateTime.DaysInMonth(year, month))).Date;

                // Use current filters to decide which employees to scan
                var emps = accessibleEmployees.AsEnumerable();

                if (organisationId.HasValue)
                    emps = emps.Where(e => e.OrganisationId == organisationId.Value);

                if (departmentId.HasValue)
                    emps = emps.Where(e => e.DepartmentId == departmentId.Value);

                if (employeeId.HasValue)
                    emps = emps.Where(e => e.Id == employeeId.Value);

                var selectedEmployees = emps.ToList();

                ViewBag.ShowMissing = showMissing;
                ViewBag.ShowPunchTypeSuggestions = showPunchTypeSuggestions;
                ViewBag.MissingFrom = periodFrom;
                ViewBag.MissingTo = periodTo;
                ViewBag.IncludeMissingIn = includeMissingIn;
                ViewBag.IncludeMissingOut = includeMissingOut;

                if (showMissing)
                {
                    var suggestions = BuildMissingPunchSuggestions(
                        selectedEmployees,
                        periodFrom,
                        periodTo,
                        includeMissingIn,
                        includeMissingOut);

                    ViewBag.MissingPunchSuggestions = suggestions;
                }

                if (showPunchTypeSuggestions)
                {
                    ViewBag.PunchTypeSuggestions = BuildPunchTypeChangeSuggestions(
                        selectedEmployees,
                        periodFrom,
                        periodTo);
                }
            }
            else
            {
                ViewBag.IncludeMissingIn = true;
                ViewBag.IncludeMissingOut = true;
                ViewBag.ShowPunchTypeSuggestions = false;
            }

            return View(viewModel);
        }

        // APPLY: add selected missing punches (from Calendar page)
        [HttpPost]
        public async Task<IActionResult> AddMissingPunches(
            string[] selectedKeys,
            int? employeeId,
            int? organisationId,
            int? departmentId,
            bool showExtraPunchesOnly,
            DateTime missingFrom,
            DateTime missingTo,
            bool includeMissingIn,
            bool includeMissingOut,
            int month,
            int year)
        {
            if (!CanManageCalendarActions())
                return Forbid();

            if (selectedKeys == null || selectedKeys.Length == 0)
            {
                TempData["Error"] = "No rows selected.";
                return RedirectToAction("Calendar", new
                {
                    employeeId,
                    organisationId,
                    departmentId,
                    showExtraPunchesOnly,
                    month,
                    year,
                    showMissing = true,
                    missingFrom,
                    missingTo,
                    includeMissingIn,
                    includeMissingOut
                });
            }

            // Small duplicate guard: don't insert same type for same employee within Â±5 minutes
            var dupTol = TimeSpan.FromMinutes(5);

            var allPunches = _repo.GetPunches().ToList();

            int inserted = 0;
            int skipped = 0;

            foreach (var key in selectedKeys)
            {
                if (!TryParseMissingSuggestionKey(key, out var empId, out var type, out var ts))
                {
                    skipped++;
                    continue;
                }

                // Duplicate check
                var exists = allPunches.Any(p =>
                    p.EmployeeId == empId &&
                    NormType(p.PunchType).Equals(type, StringComparison.OrdinalIgnoreCase) &&
                    Math.Abs((p.Timestamp - ts).TotalMinutes) <= dupTol.TotalMinutes);

                if (exists)
                {
                    skipped++;
                    continue;
                }

                var punch = new Punch
                {
                    EmployeeId = empId,
                    PunchType = type,
                    Timestamp = ts,
                    CreatedAt = DateTime.Now,
                    IsManualCreated = true,
                    IsManualEdited = false,
                    UpdatedAt = null
                };

                _repo.AddPunch(punch);
                await LogPunchAuditAsync("AddPunch", punch, $"Missing punch added from Calendar: {FormatPunch(punch)}");
                inserted++;
            }

            TempData["Success"] = $"Inserted {inserted} missing punches. Skipped {skipped}.";
            return RedirectToAction("Calendar", new
            {
                employeeId,
                organisationId,
                departmentId,
                showExtraPunchesOnly,
                month,
                year,
                showMissing = true,
                missingFrom,
                missingTo,
                includeMissingIn,
                includeMissingOut
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RequestMissingPunchesFromCalendar(
            string[] selectedKeys,
            int? employeeId,
            int? organisationId,
            int? departmentId,
            bool showExtraPunchesOnly,
            DateTime missingFrom,
            DateTime missingTo,
            bool includeMissingIn,
            bool includeMissingOut,
            int month,
            int year)
        {
            var employee = await GetCurrentUserEmployeeAsync();
            if (employee == null)
                return Forbid();

            int requested = 0;
            int skipped = 0;

            foreach (var key in selectedKeys ?? Array.Empty<string>())
            {
                if (!TryParseMissingSuggestionKey(key, out var empId, out var type, out var ts) || empId != employee.Id)
                {
                    skipped++;
                    continue;
                }

                if (HasExistingOrPendingMissingPunchRequest(empId, type, ts))
                {
                    skipped++;
                    continue;
                }

                _repo.AddMissingPunchRequest(new MissingPunchRequest
                {
                    EmployeeId = empId,
                    PunchType = type,
                    RequestedTimestamp = ts,
                    Status = RequestStatuses.Pending
                });
                requested++;
            }

            TempData["Success"] = $"Requested {requested} missing punches. Skipped {skipped}.";
            return RedirectToAction("Calendar", new
            {
                employeeId,
                organisationId,
                departmentId,
                showExtraPunchesOnly,
                month,
                year,
                showMissing = true,
                missingFrom,
                missingTo,
                includeMissingIn,
                includeMissingOut
            });
        }

        [HttpPost]
        [BlockedWhileOneCExchangeOn(FallbackController = "Home", FallbackAction = "Calendar")]
        public IActionResult AddVacationsFromMissingSuggestions(
            string[] selectedKeys,
            int vacationTypeId,
            int? employeeId,
            int? organisationId,
            int? departmentId,
            bool showExtraPunchesOnly,
            DateTime missingFrom,
            DateTime missingTo,
            bool includeMissingIn,
            bool includeMissingOut,
            int month,
            int year)
        {
            if (!CanManageCalendarActions())
                return Forbid();

            if (selectedKeys == null || selectedKeys.Length == 0)
            {
                TempData["Error"] = "No rows selected.";
                return RedirectToAction("Calendar", new
                {
                    employeeId,
                    organisationId,
                    departmentId,
                    showExtraPunchesOnly,
                    month,
                    year,
                    showMissing = true,
                    missingFrom,
                    missingTo,
                    includeMissingIn,
                    includeMissingOut
                });
            }

            var vacationType = _repo.GetVacationTypeById(vacationTypeId);
            if (vacationType == null || !vacationType.IsActive)
            {
                TempData["Error"] = "Selected vacation type was not found.";
                return RedirectToAction("Calendar", new
                {
                    employeeId,
                    organisationId,
                    departmentId,
                    showExtraPunchesOnly,
                    month,
                    year,
                    showMissing = true,
                    missingFrom,
                    missingTo,
                    includeMissingIn,
                    includeMissingOut
                });
            }

            var selectedDatesByEmployee = new Dictionary<int, HashSet<DateTime>>();
            var skippedRows = 0;

            foreach (var key in selectedKeys)
            {
                if (!TryParseMissingSuggestionKey(key, out var selectedEmployeeId, out _, out var timestamp))
                {
                    skippedRows++;
                    continue;
                }

                if (!selectedDatesByEmployee.TryGetValue(selectedEmployeeId, out var employeeDates))
                {
                    employeeDates = new HashSet<DateTime>();
                    selectedDatesByEmployee[selectedEmployeeId] = employeeDates;
                }

                employeeDates.Add(timestamp.Date);
            }

            if (selectedDatesByEmployee.Count == 0)
            {
                TempData["Error"] = "No valid selected rows were found.";
                return RedirectToAction("Calendar", new
                {
                    employeeId,
                    organisationId,
                    departmentId,
                    showExtraPunchesOnly,
                    month,
                    year,
                    showMissing = true,
                    missingFrom,
                    missingTo,
                    includeMissingIn,
                    includeMissingOut
                });
            }

            var allSelectedDates = selectedDatesByEmployee.Values.SelectMany(d => d).ToList();
            var selectedEmployeeIds = selectedDatesByEmployee.Keys.ToHashSet();
            var selectedEmployees = _repo.GetEmployees()
                .Where(e => selectedEmployeeIds.Contains(e.Id))
                .ToDictionary(e => e.Id);

            var existingVacationDatesByEmployee = GetVacationDatesByEmployee(
                selectedEmployeeIds,
                allSelectedDates.Min(),
                allSelectedDates.Max());

            var insertedRanges = 0;
            var insertedDays = 0;
            var skippedDays = skippedRows;

            foreach (var pair in selectedDatesByEmployee)
            {
                if (!selectedEmployees.ContainsKey(pair.Key))
                {
                    skippedDays += pair.Value.Count;
                    continue;
                }

                existingVacationDatesByEmployee.TryGetValue(pair.Key, out var existingDates);
                existingDates ??= new HashSet<DateTime>();

                var availableDates = pair.Value
                    .Where(d => !existingDates.Contains(d.Date))
                    .OrderBy(d => d)
                    .ToList();

                skippedDays += pair.Value.Count - availableDates.Count;

                foreach (var range in BuildDateRanges(availableDates))
                {
                    _repo.AddVacation(new Vacation
                    {
                        EmployeeId = pair.Key,
                        VacationTypeId = vacationTypeId,
                        StartDate = range.startDate,
                        EndDate = range.endDate,
                        VacationDays = VacationDayCalculator.CalculateVacationDays(
                            selectedEmployees[pair.Key],
                            _repo.GetDepartments(),
                            _repo.GetHolidaysInRange(range.startDate, range.endDate),
                            range.startDate,
                            range.endDate),
                        IsActive = true,
                        CreatedAt = DateTime.UtcNow
                    });

                    insertedRanges++;
                    insertedDays += (range.endDate.Date - range.startDate.Date).Days + 1;
                }
            }

            TempData["Success"] = $"Added {insertedRanges} vacation range(s) covering {insertedDays} day(s). Skipped {skippedDays} row/day selection(s).";
            return RedirectToAction("Calendar", new
            {
                employeeId,
                organisationId,
                departmentId,
                showExtraPunchesOnly,
                month,
                year,
                showMissing = true,
                missingFrom,
                missingTo,
                includeMissingIn,
                includeMissingOut
            });
        }

        [HttpPost]
        public IActionResult ApplyPunchTypeSuggestions(
            int[] selectedPunchIds,
            int? employeeId,
            int? organisationId,
            int? departmentId,
            bool showExtraPunchesOnly,
            int month,
            int year,
            DateTime missingFrom,
            DateTime missingTo)
        {
            if (!CanManageCalendarActions())
                return Forbid();

            if (selectedPunchIds == null || selectedPunchIds.Length == 0)
            {
                TempData["Error"] = "No punches selected.";
                return RedirectToAction("Calendar", new
                {
                    employeeId,
                    organisationId,
                    departmentId,
                    showExtraPunchesOnly,
                    month,
                    year,
                    showPunchTypeSuggestions = true,
                    missingFrom,
                    missingTo
                });
            }

            var emps = _repo.GetEmployees().AsEnumerable();

            if (organisationId.HasValue)
                emps = emps.Where(e => e.OrganisationId == organisationId.Value);

            if (departmentId.HasValue)
                emps = emps.Where(e => e.DepartmentId == departmentId.Value);

            if (employeeId.HasValue)
                emps = emps.Where(e => e.Id == employeeId.Value);

            var suggestions = BuildPunchTypeChangeSuggestions(
                    emps.ToList(),
                    missingFrom.Date,
                    missingTo.Date)
                .Where(s => selectedPunchIds.Contains(s.PunchId))
                .ToList();

            var punchIds = suggestions.Select(s => s.PunchId).ToHashSet();
            var punches = _repo.GetPunches()
                .Where(p => punchIds.Contains(p.Id))
                .ToDictionary(p => p.Id);

            int updated = 0;
            foreach (var suggestion in suggestions)
            {
                if (!punches.TryGetValue(suggestion.PunchId, out var punch))
                    continue;

                if (!IsAutoPunch(punch))
                    continue;

                if (string.Equals(punch.PunchType ?? string.Empty, suggestion.ProposedType, StringComparison.OrdinalIgnoreCase))
                    continue;

                punch.PunchType = suggestion.ProposedType;
                _repo.UpdatePunch(punch);
                updated++;
            }

            TempData["Success"] = $"Updated PunchType for {updated} punches.";
            return RedirectToAction("Calendar", new
            {
                employeeId,
                organisationId,
                departmentId,
                showExtraPunchesOnly,
                month,
                year,
                showPunchTypeSuggestions = true,
                missingFrom,
                missingTo
            });
        }

        // ADD PUNCH from Calendar
        [HttpPost]
        public async Task<IActionResult> AddPunchFromCalendar(int employeeId, DateTime punchDate, string punchTime, string punchType, string? note)
        {
            if (!CanManageCalendarActions())
                return Forbid();

            if (!TimeSpan.TryParse(punchTime, out var time))
            {
                TempData["Error"] = "Invalid time format";
                return RedirectToAction("Calendar");
            }

            var timestamp = punchDate.Date + time;

            var punch = new Punch
            {
                EmployeeId = employeeId,
                PunchType = punchType,
                Timestamp = timestamp,
                CreatedAt = DateTime.Now,
                Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()
            };

            // âœ… Manual flag fields (only if you added them to Punch model)
            punch.IsManualCreated = true;
            punch.IsManualEdited = false;
            punch.UpdatedAt = null;

            _repo.AddPunch(punch);
            await LogPunchAuditAsync("AddPunch", punch, FormatPunch(punch));

            TempData["Success"] = "Punch added successfully";
            return RedirectToAction("Calendar", new
            {
                employeeId,
                month = punchDate.Month,
                year = punchDate.Year
            });
        }

        [HttpPost]
        [BlockedWhileOneCExchangeOn(FallbackController = "Home", FallbackAction = "Calendar")]
        public IActionResult AddVacationFromCalendar(int employeeId, int vacationTypeId, DateTime startDate, DateTime endDate, int? vacationDays, string? notes)
        {
            if (!CanManageCalendarActions())
                return Forbid();

            if (endDate.Date < startDate.Date)
            {
                TempData["Error"] = "Vacation end date must be on or after start date.";
                return RedirectToAction("Calendar", new
                {
                    employeeId,
                    month = startDate.Month,
                    year = startDate.Year
                });
            }

            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == employeeId);
            if (employee == null)
            {
                TempData["Error"] = "Employee not found.";
                return RedirectToAction("Calendar");
            }

            var vacationType = _repo.GetVacationTypeById(vacationTypeId);
            if (vacationType == null)
            {
                TempData["Error"] = "Vacation type not found.";
                return RedirectToAction("Calendar", new
                {
                    employeeId,
                    month = startDate.Month,
                    year = startDate.Year
                });
            }

            var overlaps = _repo.GetVacations()
                .Any(v => v.EmployeeId == employeeId &&
                          v.IsActive &&
                          v.StartDate.Date <= endDate.Date &&
                          v.EndDate.Date >= startDate.Date);

            if (overlaps)
            {
                TempData["Error"] = "This employee already has a vacation overlapping this period.";
                return RedirectToAction("Calendar", new
                {
                    employeeId,
                    month = startDate.Month,
                    year = startDate.Year
                });
            }

            var calendarDays = VacationDayCalculator.CountCalendarDays(startDate, endDate);
            if (vacationDays.HasValue && (vacationDays.Value < 1 || vacationDays.Value > calendarDays))
            {
                TempData["Error"] = $"Vacation days must be between 1 and {calendarDays}.";
                return RedirectToAction("Calendar", new
                {
                    employeeId,
                    month = startDate.Month,
                    year = startDate.Year
                });
            }

            _repo.AddVacation(new Vacation
            {
                EmployeeId = employeeId,
                VacationTypeId = vacationTypeId,
                StartDate = startDate.Date,
                EndDate = endDate.Date,
                VacationDays = vacationDays ?? VacationDayCalculator.CalculateVacationDays(
                    employee,
                    _repo.GetDepartments(),
                    _repo.GetHolidaysInRange(startDate, endDate),
                    startDate,
                    endDate),
                Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            });

            TempData["Success"] = "Vacation added successfully.";
            return RedirectToAction("Calendar", new
            {
                employeeId,
                month = startDate.Month,
                year = startDate.Year
            });
        }

        [HttpGet]
        public async Task<IActionResult> CalendarResolutionState(List<int> employeeIds, DateTime date, string punchType)
        {
            if (!User.IsInRole(AuthRoles.Admin) && !User.IsInRole(AuthRoles.HR))
                return Forbid();
            var ids = employeeIds.Distinct().ToList();
            if (ids.Count == 0 || date == default)
                return BadRequest();
            var type = string.Equals(punchType, "Out", StringComparison.OrdinalIgnoreCase) ? "Out" : "In";
            var anyOk = false;
            var allOk = true;
            var canMarkOk = true;
            var canAdjust = !OneCExchangeState.IsAdjustmentDateLocked(_repo, date);
            foreach (var id in ids)
            {
                if (!await _userAccessService.CanAccessEmployeeAsync(User, id))
                    return Forbid();
                var resolution = _repo.GetVarianceResolution(id, date, type);
                var isOk = string.Equals(resolution?.Status, "Ok", StringComparison.OrdinalIgnoreCase);
                anyOk |= isOk;
                allOk &= isOk;
                canMarkOk &= VarianceCalculator.CanMarkOk(_repo.GetHourAdjustment(id, date), resolution);
                canAdjust &= new[] { "In", "Out" }.All(t =>
                    VarianceCalculator.CanSaveHourAdjustment(_repo.GetVarianceResolution(id, date, t)));
            }
            return Json(new { anyOk, allOk, canMarkOk, canAdjust });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveHourAdjustmentFromCalendar(
            int? adjustmentId,
            int? employeeId,
            List<int> employeeIds,
            DateTime date,
            string adjustmentType,
            int hours,
            string? note,
            string? resolutionAction = null,
            string punchType = "In")
        {
            if (!User.IsInRole(AuthRoles.Admin) && !User.IsInRole(AuthRoles.HR))
                return Forbid();

            var selectedEmployeeIds = (employeeIds != null && employeeIds.Count > 0)
                ? employeeIds.Distinct().ToList()
                : employeeId.HasValue
                    ? new List<int> { employeeId.Value }
                    : new List<int>();

            var normalizedType = HourAdjustmentWorkflowService.NormalizeType(adjustmentType);
            var maxHours = VarianceCalculator.GetMaxAdjustmentHours(normalizedType);
            var markOk = string.Equals(resolutionAction, "Ok", StringComparison.OrdinalIgnoreCase);
            var undoOk = string.Equals(resolutionAction, "UndoOk", StringComparison.OrdinalIgnoreCase);
            var normalizedPunchType = string.Equals(punchType, "Out", StringComparison.OrdinalIgnoreCase) ? "Out" : "In";
            if ((!markOk && !undoOk && (hours < 1 || hours > maxHours)) || selectedEmployeeIds.Count == 0 || date == default)
            {
                TempData["Error"] = $"Hours must be between 1 and {maxHours}.";
                return RedirectToAction("Calendar", new { employeeId, month = date.Month, year = date.Year });
            }

            // Validate the whole selection before writing any changes.
            if (!markOk && !undoOk &&
                (OneCExchangeState.IsAdjustmentDateLocked(_repo, date) ||
                 (adjustmentId.HasValue && _repo.GetHourAdjustmentById(adjustmentId.Value) is HourAdjustment existingAdjustment &&
                  OneCExchangeState.IsAdjustmentDateLocked(_repo, existingAdjustment.Date))))
                return OneCExchangeState.ShowPayrollLockedPopup(this,
                    RedirectToAction("Calendar", new { employeeId, month = date.Month, year = date.Year }));

            foreach (var selectedEmployeeId in selectedEmployeeIds)
            {
                if (!await _userAccessService.CanAccessEmployeeAsync(User, selectedEmployeeId))
                    return Forbid();
                var resolution = _repo.GetVarianceResolution(selectedEmployeeId, date, normalizedPunchType);
                var adjustment = _repo.GetHourAdjustment(selectedEmployeeId, date);
                var conflicts = markOk
                    ? !VarianceCalculator.CanMarkOk(adjustment, resolution)
                    : !undoOk && new[] { "In", "Out" }.Any(type =>
                        !VarianceCalculator.CanSaveHourAdjustment(_repo.GetVarianceResolution(selectedEmployeeId, date, type)));
                if (conflicts)
                {
                    TempData["Error"] = "Undo Mark as OK or delete the hour adjustment before changing resolution type.";
                    return RedirectToAction("Calendar", new { employeeId, month = date.Month, year = date.Year });
                }
            }

            foreach (var selectedEmployeeId in selectedEmployeeIds)
            {
                if (!await _userAccessService.CanAccessEmployeeAsync(User, selectedEmployeeId))
                    return Forbid();

                var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == selectedEmployeeId);
                if (employee == null)
                    continue;

                if (markOk || undoOk)
                {
                    var resolution = _repo.GetVarianceResolution(selectedEmployeeId, date, normalizedPunchType);
                    if (undoOk)
                    {
                        if (string.Equals(resolution?.Status, "Ok", StringComparison.OrdinalIgnoreCase))
                            _repo.DeleteVarianceResolution(resolution!.Id);
                    }
                    else
                    {
                        var isNew = resolution == null;
                        resolution ??= new VarianceResolution
                        {
                            EmployeeId = selectedEmployeeId, Date = date.Date,
                            PunchType = normalizedPunchType, CreatedAt = DateTime.UtcNow
                        };
                        resolution.Status = "Ok";
                        resolution.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
                        if (isNew) _repo.AddVarianceResolution(resolution);
                        else
                        {
                            resolution.UpdatedAt = DateTime.UtcNow;
                            _repo.UpdateVarianceResolution(resolution);
                        }
                    }
                    await _auditLogService.LogAsync(User, undoOk ? "UndoOk" : "MarkOk",
                        selectedEmployeeId.ToString(), employee.FullName,
                        $"Calendar: {normalizedPunchType} on {date:dd.MM.yyyy}.");
                    continue;
                }

                var existing = adjustmentId.HasValue
                    ? _repo.GetHourAdjustmentById(adjustmentId.Value)
                    : _repo.GetHourAdjustment(selectedEmployeeId, date);

                if (existing != null && existing.EmployeeId != selectedEmployeeId)
                    return BadRequest();

                var isNewAdjustment = existing == null;
                if (existing == null)
                {
                    existing = new HourAdjustment
                    {
                        EmployeeId = selectedEmployeeId,
                        Date = date.Date,
                        CreatedAt = DateTime.UtcNow
                    };
                }

                HourAdjustmentWorkflowService.Apply(existing, normalizedType, hours, note, DateTime.UtcNow);

                if (existing.Id > 0)
                    _repo.UpdateHourAdjustment(existing);
                else
                    _repo.AddHourAdjustment(existing);

                await _auditLogService.LogAsync(
                    User,
                    isNewAdjustment ? "AddHourAdjustment" : "UpdateHourAdjustment",
                    selectedEmployeeId.ToString(),
                    employee.FullName,
                    $"{normalizedType}: {hours} hour(s) on {date:dd.MM.yyyy}. Note: {existing.Note ?? "-"}");
            }

            TempData["Success"] = markOk || undoOk ? "Variance resolution saved successfully." : "Hour adjustment saved successfully.";
            return RedirectToAction("Calendar", new { employeeId, month = date.Month, year = date.Year });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteHourAdjustmentFromCalendar(int adjustmentId, int employeeId, DateTime date)
        {
            if (!User.IsInRole(AuthRoles.Admin) && !User.IsInRole(AuthRoles.HR))
                return Forbid();

            var adjustment = _repo.GetHourAdjustmentById(adjustmentId);
            if (adjustment == null)
                return NotFound();

            if (!await _userAccessService.CanAccessEmployeeAsync(User, adjustment.EmployeeId))
                return Forbid();

            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == adjustment.EmployeeId);
            if (OneCExchangeState.IsAdjustmentDateLocked(_repo, adjustment.Date))
                return OneCExchangeState.ShowPayrollLockedPopup(this,
                    RedirectToAction("Calendar", new { employeeId, month = date.Month, year = date.Year }));

            _repo.DeleteHourAdjustment(adjustmentId);

            await _auditLogService.LogAsync(
                User,
                "DeleteHourAdjustment",
                adjustment.EmployeeId.ToString(),
                employee?.FullName ?? $"Employee #{adjustment.EmployeeId}",
                $"Deleted hour adjustment on {adjustment.Date:dd.MM.yyyy}.");

            TempData["Success"] = "Hour adjustment deleted successfully.";
            return RedirectToAction("Calendar", new { employeeId, month = date.Month, year = date.Year });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [BlockedWhileOneCExchangeOn(FallbackController = "Home", FallbackAction = "Calendar")]
        public async Task<IActionResult> DeleteVacationDayFromCalendar(
            int vacationId,
            DateTime selectedDate,
            int? calendarMonth,
            int? calendarYear,
            int? calendarEmployeeId,
            int? calendarOrganisationId,
            int? calendarDepartmentId)
        {
            if (!CanManageCalendarActions())
                return Forbid();

            var vacation = _repo.GetVacationById(vacationId);
            if (vacation == null)
            {
                TempData["Error"] = "Vacation not found.";
                return RedirectToAction("Calendar", new
                {
                    employeeId = calendarEmployeeId,
                    organisationId = calendarOrganisationId,
                    departmentId = calendarDepartmentId,
                    month = calendarMonth,
                    year = calendarYear
                });
            }

            if (!await _userAccessService.CanAccessEmployeeAsync(User, vacation.EmployeeId))
                return Forbid();

            var day = selectedDate.Date;
            if (day < vacation.StartDate.Date || day > vacation.EndDate.Date)
            {
                TempData["Error"] = "Selected day is outside the vacation range.";
                return RedirectToAction("Calendar", new
                {
                    employeeId = calendarEmployeeId ?? vacation.EmployeeId,
                    organisationId = calendarOrganisationId,
                    departmentId = calendarDepartmentId,
                    month = calendarMonth,
                    year = calendarYear
                });
            }

            var deletePlan = VacationCalendarWorkflowService.BuildDeleteDayPlan(vacation.StartDate, vacation.EndDate, day);
            if (deletePlan.DeleteOriginal)
            {
                _repo.DeleteVacation(vacation.Id);
            }
            else
            {
                vacation.StartDate = deletePlan.OriginalStartDate!.Value;
                vacation.EndDate = deletePlan.OriginalEndDate!.Value;
                vacation.VacationDays = CalculateVacationDaysForVacation(vacation);
                vacation.UpdatedAt = DateTime.UtcNow;
                _repo.UpdateVacation(vacation);

                if (deletePlan.TrailingStartDate.HasValue && deletePlan.TrailingEndDate.HasValue)
                {
                    var trailingPart = new Vacation
                    {
                        EmployeeId = vacation.EmployeeId,
                        VacationTypeId = vacation.VacationTypeId,
                        StartDate = deletePlan.TrailingStartDate.Value,
                        EndDate = deletePlan.TrailingEndDate.Value,
                        Notes = vacation.Notes,
                        IsActive = vacation.IsActive,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    };

                    trailingPart.VacationDays = CalculateVacationDaysForVacation(trailingPart);
                    _repo.AddVacation(trailingPart);
                }
            }

            TempData["Success"] = $"Vacation removed for {day:dd.MM.yyyy}.";
            return RedirectToAction("Calendar", new
            {
                employeeId = calendarEmployeeId ?? vacation.EmployeeId,
                organisationId = calendarOrganisationId,
                departmentId = calendarDepartmentId,
                month = calendarMonth ?? day.Month,
                year = calendarYear ?? day.Year
            });
        }

        private int CalculateVacationDaysForVacation(Vacation vacation)
        {
            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == vacation.EmployeeId);
            if (employee == null)
                return VacationDayCalculator.CountCalendarDays(vacation.StartDate, vacation.EndDate);

            return VacationDayCalculator.CalculateVacationDays(
                employee,
                _repo.GetDepartments(),
                _repo.GetHolidaysInRange(vacation.StartDate, vacation.EndDate),
                vacation.StartDate,
                vacation.EndDate);
        }

        // EDIT PUNCH from Calendar
        [HttpPost]
        public async Task<IActionResult> EditPunchFromCalendar(int punchId, DateTime punchDate, string punchTime, string punchType, string? note)
        {
            if (!CanManageCalendarActions())
                return Forbid();

            var punch = _repo.GetPunches().FirstOrDefault(p => p.Id == punchId);
            if (punch == null)
            {
                TempData["Error"] = "Punch not found";
                return RedirectToAction("Calendar");
            }

            if (!TimeSpan.TryParse(punchTime, out var time))
            {
                TempData["Error"] = "Invalid time format";
                return RedirectToAction("Calendar");
            }

            var timestamp = punchDate.Date + time;
            var before = new Punch
            {
                Id = punch.Id,
                EmployeeId = punch.EmployeeId,
                Timestamp = punch.Timestamp,
                PunchType = punch.PunchType,
                Note = punch.Note
            };

            punch.Timestamp = timestamp;
            punch.PunchType = punchType;
            punch.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();

            // âœ… Manual flag fields (only if you added them to Punch model)
            punch.IsManualEdited = true;
            punch.UpdatedAt = DateTime.Now;

            _repo.UpdatePunch(punch);
            await LogPunchAuditAsync("EditPunch", punch, $"{FormatPunch(before)} -> {FormatPunch(punch)}");

            TempData["Success"] = "Punch updated successfully";
            return RedirectToAction("Calendar", new
            {
                employeeId = punch.EmployeeId,
                month = punchDate.Month,
                year = punchDate.Year
            });
        }

        // DELETE PUNCH from Calendar
        [HttpPost]
        public async Task<IActionResult> DeletePunchFromCalendar(int punchId)
        {
            if (!CanManageCalendarActions())
                return Forbid();

            var punch = _repo.GetPunches().FirstOrDefault(p => p.Id == punchId);
            if (punch == null)
            {
                TempData["Error"] = "Punch not found";
                return RedirectToAction("Calendar");
            }

            var employeeId = punch.EmployeeId;
            var punchDate = punch.Timestamp;

            DeletePunchImageFile(punch);
            _repo.DeletePunch(punchId);
            await LogPunchAuditAsync("DeletePunch", punch, FormatPunch(punch));

            TempData["Success"] = "Punch deleted successfully";
            return RedirectToAction("Calendar", new
            {
                employeeId,
                month = punchDate.Month,
                year = punchDate.Year
            });
        }

        private bool CanManageCalendarActions()
        {
            return User.IsInRole(AuthRoles.Admin) || User.IsInRole(AuthRoles.HR);
        }

public IActionResult WorkSheet(
    int? organisationId,
    int? departmentId,
    int year = 0,
    int month = 0,
    string? monthValue = null,
    bool embedded = false)
{
    if (!User.IsInRole(AuthRoles.Admin) && !User.IsInRole(AuthRoles.HR))
        return Forbid();

    var now = DateTime.Now;

    // Month from <input type="month">
    if (!string.IsNullOrWhiteSpace(monthValue) && monthValue.Length >= 7)
    {
        year = int.Parse(monthValue.Substring(0, 4));
        month = int.Parse(monthValue.Substring(5, 2));
    }

    if (year == 0) year = now.Year;
    if (month == 0) month = now.Month;

    // Load organisations / pick default
    var orgs = _repo.GetOrganisations().ToList();
    var selectedOrg = organisationId.HasValue
        ? orgs.FirstOrDefault(o => o.Id == organisationId.Value)
        : orgs.FirstOrDefault();

    if (selectedOrg != null)
        organisationId = selectedOrg.Id;

    // Departments for selected organisation
    var depts = organisationId.HasValue
        ? _repo.GetDepartments().Where(d => d.OrganisationId == organisationId.Value).ToList()
        : _repo.GetDepartments().ToList();
    var selectedDepartment = departmentId.HasValue
        ? depts.FirstOrDefault(d => d.Id == departmentId.Value)
        : null;
    var allDepartments = _repo.GetDepartments().ToList();

    // Employees
    var employees = _repo.GetEmployees().AsEnumerable();

    if (organisationId.HasValue)
        employees = employees.Where(e => e.OrganisationId == organisationId.Value);

    if (departmentId.HasValue)
        employees = employees.Where(e => e.DepartmentId == departmentId.Value);

    var monthStart = new DateTime(year, month, 1);
    var monthEnd = new DateTime(year, month, DateTime.DaysInMonth(year, month));

    employees = employees.Where(e =>
        (!e.EmploymentStartDate.HasValue || e.EmploymentStartDate.Value.Date <= monthEnd) &&
        (!e.EmploymentEndDate.HasValue || e.EmploymentEndDate.Value.Date >= monthStart));

    var employeesList = employees.ToList();

    // Punches for the month (only for selected employees)
    var empIds = employeesList.Select(e => e.Id).ToHashSet();

    var punches = _repo.GetPunches()
        .Where(p => p.Timestamp.Year == year &&
                    p.Timestamp.Month == month &&
                    empIds.Contains(p.EmployeeId))
        .ToList();

    var schedules = _repo.GetSchedules()
        .Where(s => empIds.Contains(s.EmployeeId) &&
                    s.StartDate.Date <= monthEnd &&
                    s.EndDate.Date >= monthStart.AddDays(-1))
        .ToList();

    var vacationTypes = _repo.GetVacationTypes()
        .ToDictionary(v => v.Id);

    var vacations = _repo.GetVacationsInRange(monthStart, monthEnd)
        .Where(v => v.IsActive && empIds.Contains(v.EmployeeId))
        .ToList();

    var hourAdjustments = _repo.GetHourAdjustmentsInRange(monthStart, monthEnd.AddDays(1))
        .Where(a => empIds.Contains(a.EmployeeId))
        .ToList();

    var holidays = _repo.GetHolidaysInRange(monthStart, monthEnd)
        .Where(h => h.IsActive)
        .ToList();
    var holidayDates = holidays
        .Select(h => h.Date.Date)
        .ToHashSet();
    var holidayCountInMonth = holidayDates.Count;

    double RoundHours(double value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    static bool IsOvernightSchedule(Schedule schedule)
    {
        return WorkSheetHourCalculator.IsOvernightSchedule(schedule.ShiftStart, schedule.ShiftEnd);
    }

    static bool IsNightSchedule(Schedule schedule)
    {
        return WorkSheetHourCalculator.IsNightSchedule(schedule.ShiftStart, schedule.ShiftEnd, schedule.ScheduleType);
    }

    bool ScheduleAppliesOn(Schedule schedule, DateTime date)
    {
        if (schedule.StartDate.Date > date.Date || schedule.EndDate.Date < date.Date)
            return false;

        return schedule.Days == null ||
               !schedule.Days.Any() ||
               schedule.Days.Contains(date.DayOfWeek);
    }

    List<Schedule> GetNightShiftContinuationsOnDate(List<Schedule> employeeSchedules, DateTime date)
    {
        var previousDate = date.Date.AddDays(-1);
        return employeeSchedules
            .Where(s => IsOvernightSchedule(s) && ScheduleAppliesOn(s, previousDate))
            .ToList();
    }

    double GetActualWorkedHours(List<Punch> dailyPunches)
    {
        if (dailyPunches.Count < 2)
            return 0;

        var ordered = dailyPunches.OrderBy(p => p.Timestamp).ToList();
        return Math.Max(0, (ordered.Last().Timestamp - ordered.First().Timestamp).TotalHours);
    }

    double GetScheduleRawHours(Schedule schedule)
    {
        var end = schedule.ShiftEnd <= schedule.ShiftStart
            ? schedule.ShiftEnd.Add(TimeSpan.FromDays(1))
            : schedule.ShiftEnd;

        return Math.Max(0, (end - schedule.ShiftStart).TotalHours);
    }

    DateTime GetScheduleShiftEndDate(DateTime date, Schedule schedule)
    {
        return IsOvernightSchedule(schedule)
            ? date.Date.AddDays(1)
            : date.Date;
    }

    int CountConfiguredWorkingDays(Employee employee)
    {
        var workingDays = VacationDayCalculator.GetEffectiveWorkingDays(employee, allDepartments);
        return WorkSheetHourCalculator.CountConfiguredWorkingDays(
            workingDays,
            holidayDates,
            monthStart,
            monthEnd,
            employee.EmploymentStartDate,
            employee.EmploymentEndDate);
    }

    static bool ContainsAnyVacationTerm(string value, params string[] terms)
    {
        return terms.Any(term => value.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    static string GetVacationText(VacationType type, string? abbreviation)
    {
        return $"{type.Name ?? string.Empty} {type.Abbreviation ?? string.Empty} {abbreviation ?? string.Empty} {type.IntegrationValue ?? string.Empty}";
    }

    static bool IsSickVacationForWorkSheet(VacationType type, string? abbreviation)
    {
        var text = GetVacationText(type, abbreviation);
        return string.Equals(abbreviation, "\u10E1/\u10E4", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(abbreviation, "Ã¡Æ’Â¡/Ã¡Æ’Â¤", StringComparison.OrdinalIgnoreCase) ||
               ContainsAnyVacationTerm(text,
                   "\u10E1\u10D0\u10D0\u10D5\u10D0\u10D3",
                   "\u10D1\u10D8\u10E3\u10DA\u10D4\u10E2",
                   "sick",
                   "bulletin",
                   "Ã¡Æ’Â¡Ã¡Æ’ÂÃ¡Æ’ÂÃ¡Æ’â€¢Ã¡Æ’ÂÃ¡Æ’â€œ",
                   "Ã¡Æ’â€˜Ã¡Æ’ËœÃ¡Æ’Â£Ã¡Æ’Å¡Ã¡Æ’â€Ã¡Æ’Â¢");
    }

    static bool IsUnpaidVacationForWorkSheet(VacationType type, string? abbreviation)
    {
        var text = GetVacationText(type, abbreviation);
        return ContainsAnyVacationTerm(text,
            "\u10E3\u10EE",
            "\u10D0\u10DC\u10D0\u10D6\u10E6\u10D0\u10E3\u10E0\u10D4\u10D1\u10D8\u10E1 \u10D2\u10D0\u10E0\u10D4\u10E8\u10D4",
            "unpaid",
            "without pay",
            "Ã¡Æ’Â£Ã¡Æ’Â®",
            "Ã¡Æ’â€™Ã¡Æ’ÂÃ¡Æ’Â Ã¡Æ’â€Ã¡Æ’Â¨Ã¡Æ’â€");
    }

    static bool IsAbsenceVacationForWorkSheet(VacationType type, string? abbreviation)
    {
        var text = GetVacationText(type, abbreviation);
        return string.Equals(abbreviation, "\u10D2", StringComparison.OrdinalIgnoreCase) ||
               ContainsAnyVacationTerm(text,
                   "\u10D2\u10D0\u10EA\u10D3\u10D4\u10DC",
                   "absence",
                   "abs");
    }

    static bool IsPaidVacationForWorkSheet(VacationType type, string? abbreviation)
    {
        if (IsUnpaidVacationForWorkSheet(type, abbreviation) || IsSickVacationForWorkSheet(type, abbreviation))
            return false;

        var text = GetVacationText(type, abbreviation);
        return ContainsAnyVacationTerm(text,
            "\u10E8\u10D5\u10D4\u10D1\u10E3\u10DA",
            "\u10E8",
            "vacation",
            "paid",
            "leave",
            "Ã¡Æ’Â¨Ã¡Æ’â€¢Ã¡Æ’â€Ã¡Æ’â€˜Ã¡Æ’Â£Ã¡Æ’Å¡",
            "Ã¡Æ’ÂÃ¡Æ’Å“Ã¡Æ’ÂÃ¡Æ’â€“Ã¡Æ’Â¦Ã¡Æ’ÂÃ¡Æ’Â£Ã¡Æ’Â ");
    }

    const int MaxDays = 31;
    var daysInMonth = DateTime.DaysInMonth(year, month);

    var model = new WorkSheetViewModel
    {
        Year = year,
        Month = month,
        OrganisationName = selectedOrg?.Name ?? "",
        Department = selectedDepartment?.Name ?? "",
        IdentificationCode = selectedOrg?.OrganisationNumber ?? "",
        FormDate = DateTime.Now,
 
        EmployeeSheets = new List<EmployeeWorkSheet>()
    };

    foreach (var emp in employeesList)
    {
        var empPunches = punches.Where(p => p.EmployeeId == emp.Id).ToList();
        var empSchedules = schedules.Where(s => s.EmployeeId == emp.Id).ToList();
        var empVacations = vacations.Where(v => v.EmployeeId == emp.Id).ToList();
        var empHourAdjustments = hourAdjustments.Where(a => a.EmployeeId == emp.Id).ToList();
        var vacationByDate = new Dictionary<DateTime, Vacation>();
        foreach (var vacation in empVacations.OrderBy(v => v.StartDate))
        {
            var overlapStart = vacation.StartDate.Date < monthStart ? monthStart : vacation.StartDate.Date;
            var overlapEnd = vacation.EndDate.Date > monthEnd ? monthEnd : vacation.EndDate.Date;
            if (overlapEnd < overlapStart)
                continue;

            var vacationDays = vacation.VacationDays.HasValue &&
                overlapStart == vacation.StartDate.Date &&
                overlapEnd == vacation.EndDate.Date
                    ? vacation.VacationDays.Value
                    : VacationDayCalculator.CalculateVacationDays(emp, allDepartments, holidays, overlapStart, overlapEnd);
            var vacationDates = VacationDayCalculator.GetVacationExportDates(
                    emp,
                    allDepartments,
                    holidays,
                    overlapStart,
                    overlapEnd,
                    vacationDays);

            foreach (var vacationDate in vacationDates)
                vacationByDate.TryAdd(vacationDate.Date, vacation);
        }

        bool HasVacationOnDate(DateTime date)
        {
            var day = date.Date;
            return vacationByDate.ContainsKey(day) ||
                   empVacations.Any(v => v.StartDate.Date <= day && v.EndDate.Date >= day);
        }

        var entries = new List<WorkSheetDayEntry>();
        double totalHours = 0;

        double workedHoursFirstHalf = 0;
        double workedHoursSecondHalf = 0;
        int workedDaysFirstHalf = 0;
        int workedDaysSecondHalf = 0;

        int weekendDays = 0;
        int absenceDays = 0;
        double holidayWorkedHours = 0;
        double nightHours = 0;
        var configuredWorkDaysInMonth = CountConfiguredWorkingDays(emp);
        double sfVacationDays = 0;
        double paidVacationDays = 0;
        double unpaidVacationDays = 0;
        double otherVacationDays = 0;

        for (int day = 1; day <= MaxDays; day++)
        {
            if (day > daysInMonth)
            {
                entries.Add(new WorkSheetDayEntry { Day = day, Status = "" });
                continue;
            }

            var date = new DateTime(year, month, day);
            var dayAdjustment = empHourAdjustments.FirstOrDefault(a => a.Date.Date == date.Date);

            if (date.Date > now.Date)
            {
                entries.Add(new WorkSheetDayEntry { Day = day, Status = "" });
                continue;
            }

            var dailyPunches = empPunches.Where(p => p.Timestamp.Date == date.Date).ToList();
            var daySchedules = empSchedules.Where(s => ScheduleAppliesOn(s, date)).ToList();
            var nightShiftContinuations = GetNightShiftContinuationsOnDate(empSchedules, date);
            var isNightShiftDay = daySchedules.Any(IsNightSchedule);
            var shiftEndAdjustment = daySchedules
                .Where(IsOvernightSchedule)
                .Select(schedule => GetScheduleShiftEndDate(date, schedule))
                .Where(shiftEndDate => shiftEndDate != date.Date)
                .Select(shiftEndDate => empHourAdjustments.FirstOrDefault(a => a.Date.Date == shiftEndDate))
                .FirstOrDefault(a => a?.LateComingHours.HasValue == true || a?.OvertimeHours.HasValue == true);
            var effectiveDayAdjustment = shiftEndAdjustment ?? dayAdjustment;
            var scheduledRawHours = daySchedules.Sum(GetScheduleRawHours);
            var isNoScheduleWorkingDay = emp.DoesNotNeedSchedule &&
                date.DayOfWeek != DayOfWeek.Saturday &&
                date.DayOfWeek != DayOfWeek.Sunday &&
                !holidayDates.Contains(date.Date);
            vacationByDate.TryGetValue(date.Date, out var vacation);

            if (vacation != null && vacationTypes.TryGetValue(vacation.VacationTypeId, out var vacationType))
            {
                var abbreviation = string.IsNullOrWhiteSpace(vacationType.Abbreviation)
                    ? vacationType.Name
                    : vacationType.Abbreviation;

                if (IsSickVacationForWorkSheet(vacationType, abbreviation))
                    sfVacationDays++;
                else if (IsAbsenceVacationForWorkSheet(vacationType, abbreviation))
                {
                    otherVacationDays++;
                }
                else if (IsPaidVacationForWorkSheet(vacationType, abbreviation))
                    paidVacationDays++;
                else if (IsUnpaidVacationForWorkSheet(vacationType, abbreviation))
                    unpaidVacationDays++;
                else
                    otherVacationDays++;

                entries.Add(new WorkSheetDayEntry
                {
                    Day = day,
                    Status = abbreviation,
                    IsVacation = true,
                    VacationAbbreviation = abbreviation
                });
                continue;
            }

            if (emp.DoesNotNeedSchedule)
            {
                var isWorkingDay = date.DayOfWeek != DayOfWeek.Saturday &&
                    date.DayOfWeek != DayOfWeek.Sunday &&
                    !holidayDates.Contains(date.Date);

                if (!isWorkingDay)
                {
                    entries.Add(new WorkSheetDayEntry
                    {
                        Day = day,
                        Status = "X"
                    });
                    continue;
                }

                var noScheduleWorkedHours = 8;
                var noScheduleStatus = "8";

                if (day <= 15) { workedHoursFirstHalf += noScheduleWorkedHours; workedDaysFirstHalf++; }
                else { workedHoursSecondHalf += noScheduleWorkedHours; workedDaysSecondHalf++; }

                entries.Add(new WorkSheetDayEntry
                {
                    Day = day,
                    Status = noScheduleStatus,
                    WorkedHours = noScheduleWorkedHours,
                    IsWorked = true
                });
                continue;
            }

            var actualRawHours = GetActualWorkedHours(dailyPunches);
            var workedHours = WorkSheetHourCalculator.CalculateDisplayedHours(
                scheduledRawHours,
                actualRawHours,
                effectiveDayAdjustment?.LateComingHours,
                null,
                isNightShiftDay);

            string status;

            if (dailyPunches.Any())
            {
                status = "âœ”";
                if (effectiveDayAdjustment?.OvertimeHours.HasValue == true)
                    workedHours = WorkSheetHourCalculator.CalculateDisplayedHours(
                        scheduledRawHours,
                        actualRawHours,
                        effectiveDayAdjustment?.LateComingHours,
                        effectiveDayAdjustment?.OvertimeHours,
                        isNightShiftDay);

                status = WorkSheetHourCalculator.FormatDayStatus(workedHours);
                totalHours += workedHours;

                if (day <= 15)
                {
                    workedHoursFirstHalf += workedHours;
                    if (workedHours > 0)
                        workedDaysFirstHalf++;
                }
                else
                {
                    workedHoursSecondHalf += workedHours;
                    if (workedHours > 0)
                        workedDaysSecondHalf++;
                }

                if (date.DayOfWeek == DayOfWeek.Saturday ||
                    date.DayOfWeek == DayOfWeek.Sunday ||
                    holidayDates.Contains(date.Date))
                {
                    holidayWorkedHours += workedHours;
                }

                var hasVacationOnDate = HasVacationOnDate(date);
                nightHours += WorkSheetHourCalculator.CalculateNightHoursContribution(workedHours, isNightShiftDay, hasVacationOnDate);
            }
            else if (date.DayOfWeek == DayOfWeek.Saturday ||
                     date.DayOfWeek == DayOfWeek.Sunday ||
                     holidayDates.Contains(date.Date))
            {
                status = "X";
                weekendDays++;
            }
            else
            {
                status = "X";
                absenceDays++;
            }

            entries.Add(new WorkSheetDayEntry
            {
                Day = day,
                Status = status,
                WorkedHours = workedHours,
                IsWorked = dailyPunches.Any()
            });
        }

        const double normalDailyWorkHours = 8;
        var standardMonthlyHours = Math.Max(0, configuredWorkDaysInMonth - paidVacationDays - sfVacationDays) * normalDailyWorkHours;
        var overtimeHours = Math.Max(0, totalHours - standardMonthlyHours);

        model.EmployeeSheets.Add(new EmployeeWorkSheet
        {
            FullName = emp.FullName,        // âœ… no job title here
            TabNumber = emp.PersonalId,
            DailyEntries = entries,
            Position = emp.Position,        // âœ… job title from Employee.Position

            WorkedDaysFirstHalf = workedDaysFirstHalf,
            WorkedHoursFirstHalf = RoundHours(workedHoursFirstHalf),
            WorkedDaysSecondHalf = workedDaysSecondHalf,
            WorkedHoursSecondHalf = RoundHours(workedHoursSecondHalf),

            TotalWorkedHours = RoundHours(workedHoursFirstHalf + workedHoursSecondHalf),
            WeekendDays = weekendDays,
            AbsenceDays = absenceDays,
            AbsenceHours = absenceDays * 8,

            BusinessTripHours = sfVacationDays,
            PaidLeaveHours = paidVacationDays,
            UnpaidLeaveHours = unpaidVacationDays,
            OtherAbsenceHours = otherVacationDays,
            OvertimeHours = RoundHours(overtimeHours),
            NightHours = RoundHours(nightHours),
            WeekendWorkedHours = holidayCountInMonth,
            OtherHours = 0
        });
    }

    // For filters UI
    ViewBag.Organisations = orgs.Select(o => new { o.Id, o.Name });
    ViewBag.Departments = depts.Select(d => new { d.Id, d.Name });
    ViewBag.SelectedOrganisationId = organisationId;
    ViewBag.SelectedDepartmentId = departmentId;
    ViewBag.IsEmbedded = embedded;

    return View(model);
}

    }
}
