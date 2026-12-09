using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using PunchServer;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;
using PunchServerMVC.Services;
using System.Threading.Tasks;

namespace PunchServerMVC.Controllers
{
    public class VacationsController : Controller
    {
        private readonly IRepository _repo;
        private readonly IStringLocalizer<SharedResource> _localizer;
        private readonly UserAccessService _userAccessService;

        public VacationsController(
            IRepository repo,
            IStringLocalizer<SharedResource> localizer,
            UserAccessService userAccessService)
        {
            _repo = repo;
            _localizer = localizer;
            _userAccessService = userAccessService;
        }

        private void FillCalendarReturnViewBags(
            bool returnToCalendar = false,
            int? calendarMonth = null,
            int? calendarYear = null,
            int? calendarEmployeeId = null,
            int? calendarOrganisationId = null,
            int? calendarDepartmentId = null)
        {
            ViewBag.ReturnToCalendar = returnToCalendar;
            ViewBag.CalendarMonth = calendarMonth;
            ViewBag.CalendarYear = calendarYear;
            ViewBag.CalendarEmployeeId = calendarEmployeeId;
            ViewBag.CalendarOrganisationId = calendarOrganisationId;
            ViewBag.CalendarDepartmentId = calendarDepartmentId;
        }

        private IActionResult RedirectAfterVacationSave(
            bool returnToCalendar,
            int? calendarMonth,
            int? calendarYear,
            int? calendarEmployeeId,
            int? calendarOrganisationId,
            int? calendarDepartmentId)
        {
            if (returnToCalendar)
            {
                return RedirectToAction("Calendar", "Home", new
                {
                    employeeId = calendarEmployeeId,
                    organisationId = calendarOrganisationId,
                    departmentId = calendarDepartmentId,
                    month = calendarMonth,
                    year = calendarYear
                });
            }

            return RedirectToAction(nameof(Index));
        }

        private void FillVacationCalculationViewBags(IEnumerable<Employee> employees)
        {
            var departments = _repo.GetDepartments();
            ViewBag.VacationEmployeeData = employees.Select(e => new
            {
                id = e.Id,
                workingDays = VacationDayCalculator.GetEffectiveWorkingDays(e, departments)
                    .Select(d => d.ToString())
                    .ToArray()
            }).ToList();
            ViewBag.VacationHolidayDates = _repo.GetHolidays()
                .Select(h => h.Date.ToString("yyyy-MM-dd"))
                .ToList();
        }

        public async Task<IActionResult> Index(int? employeeId, int? departmentId, int? vacationTypeId, DateTime? fromDate, DateTime? toDate, string? activeTab = null)
        {
            var employees = await _userAccessService.GetAccessibleEmployeesAsync(User);
            var employeeIds = employees.Select(e => e.Id).ToHashSet();
            if (employeeId.HasValue && !employeeIds.Contains(employeeId.Value))
                return Forbid();

            var departments = (await _userAccessService.GetAccessibleDepartmentsAsync(User)).OrderBy(d => d.Name).ToList();
            var vacationTypes = _repo.GetVacationTypes().OrderBy(v => v.Name).ToList();
            var today = DateTime.Today;
            var filterFrom = (fromDate ?? new DateTime(today.Year, today.Month, 1)).Date;
            var filterTo = (toDate ?? new DateTime(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month))).Date;

            var vacations = _repo.GetVacations()
                .Where(v => employeeIds.Contains(v.EmployeeId))
                .Where(v => v.StartDate.Date <= filterTo && v.EndDate.Date >= filterFrom)
                .Where(v => !employeeId.HasValue || v.EmployeeId == employeeId.Value)
                .Where(v => !vacationTypeId.HasValue || v.VacationTypeId == vacationTypeId.Value)
                .Where(v =>
                    !departmentId.HasValue ||
                    employees.FirstOrDefault(e => e.Id == v.EmployeeId)?.DepartmentId == departmentId.Value)
                .OrderByDescending(v => v.StartDate)
                .ThenByDescending(v => v.EndDate)
                .Select(v => new VacationListItemViewModel
                {
                    Id = v.Id,
                    EmployeeId = v.EmployeeId,
                    EmployeeName = employees.FirstOrDefault(e => e.Id == v.EmployeeId)?.FullName ?? "Unknown",
                    DepartmentId = employees.FirstOrDefault(e => e.Id == v.EmployeeId)?.DepartmentId,
                    DepartmentName = departments.FirstOrDefault(d => d.Id == employees.FirstOrDefault(e => e.Id == v.EmployeeId)?.DepartmentId)?.Name ?? "",
                    VacationTypeId = v.VacationTypeId,
                    VacationTypeName = vacationTypes.FirstOrDefault(t => t.Id == v.VacationTypeId)?.Name ?? "Unknown",
                    VacationTypeAbbreviation = vacationTypes.FirstOrDefault(t => t.Id == v.VacationTypeId)?.Abbreviation ?? "",
                    StartDate = v.StartDate.Date,
                    EndDate = v.EndDate.Date,
                    Notes = v.Notes,
                    IsActive = v.IsActive
                })
                .ToList();

            var vm = new VacationIndexViewModel
            {
                Employees = employees,
                Departments = departments,
                VacationTypes = vacationTypes,
                Vacations = vacations,
                SelectedEmployeeId = employeeId,
                SelectedDepartmentId = departmentId,
                SelectedVacationTypeId = vacationTypeId,
                FilterFrom = filterFrom,
                FilterTo = filterTo,
                ActiveTab = "vacations"
            };

            return View(vm);
        }

        [BlockedWhileOneCExchangeOn(FallbackController = "Settings", FallbackAction = "Index", FallbackActiveTab = "vacationTypes")]
        public IActionResult CreateType()
        {
            if (!CanManageVacations())
                return Forbid();

            return View(new VacationType { IsActive = true });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [BlockedWhileOneCExchangeOn(FallbackController = "Settings", FallbackAction = "Index", FallbackActiveTab = "vacationTypes")]
        public IActionResult CreateType(VacationType model)
        {
            if (!CanManageVacations())
                return Forbid();

            model.Name = (model.Name ?? string.Empty).Trim();
            model.Abbreviation = (model.Abbreviation ?? string.Empty).Trim().ToUpperInvariant();
            model.IntegrationValue = string.IsNullOrWhiteSpace(model.IntegrationValue)
                ? null
                : model.IntegrationValue.Trim();

            if (_repo.GetVacationTypes().Any(v => v.Name.Equals(model.Name, StringComparison.OrdinalIgnoreCase)))
                ModelState.AddModelError(nameof(VacationType.Name), "A vacation type with this name already exists.");

            if (!ModelState.IsValid)
                return View(model);

            _repo.AddVacationType(model);
            TempData["Success"] = "Vacation type added successfully.";
            return RedirectToAction("Index", "Settings", new { activeTab = "vacationTypes" });
        }

        [BlockedWhileOneCExchangeOn(FallbackController = "Settings", FallbackAction = "Index", FallbackActiveTab = "vacationTypes")]
        public IActionResult EditType(int id)
        {
            if (!CanManageVacations())
                return Forbid();

            var type = _repo.GetVacationTypeById(id);
            return type == null ? NotFound() : View(type);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [BlockedWhileOneCExchangeOn(FallbackController = "Settings", FallbackAction = "Index", FallbackActiveTab = "vacationTypes")]
        public IActionResult EditType(VacationType model)
        {
            if (!CanManageVacations())
                return Forbid();

            model.Name = (model.Name ?? string.Empty).Trim();
            model.Abbreviation = (model.Abbreviation ?? string.Empty).Trim().ToUpperInvariant();
            model.IntegrationValue = string.IsNullOrWhiteSpace(model.IntegrationValue)
                ? null
                : model.IntegrationValue.Trim();

            if (_repo.GetVacationTypes().Any(v => v.Id != model.Id && v.Name.Equals(model.Name, StringComparison.OrdinalIgnoreCase)))
                ModelState.AddModelError(nameof(VacationType.Name), "A vacation type with this name already exists.");

            if (!ModelState.IsValid)
                return View(model);

            model.OneCCode = _repo.GetVacationTypeById(model.Id)?.OneCCode;
            model.UpdatedAt = DateTime.UtcNow;
            _repo.UpdateVacationType(model);
            TempData["Success"] = "Vacation type updated successfully.";
            return RedirectToAction("Index", "Settings", new { activeTab = "vacationTypes" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [BlockedWhileOneCExchangeOn(FallbackController = "Settings", FallbackAction = "Index", FallbackActiveTab = "vacationTypes")]
        public IActionResult DeleteType(int id)
        {
            if (!CanManageVacations())
                return Forbid();

            var hasVacations = _repo.GetVacations().Any(v => v.VacationTypeId == id);
            if (hasVacations)
            {
                TempData["Error"] = _localizer["CannotDeleteVacationTypeInUse"].Value;
                return RedirectToAction("Index", "Settings", new { activeTab = "vacationTypes" });
            }

            _repo.DeleteVacationType(id);
            TempData["Success"] = _localizer["VacationTypeDeletedSuccessfully"].Value;
            return RedirectToAction("Index", "Settings", new { activeTab = "vacationTypes" });
        }

        [BlockedWhileOneCExchangeOn(FallbackController = "Vacations", FallbackAction = "Index")]
        public async Task<IActionResult> Create()
        {
            if (!CanManageVacations())
                return Forbid();

            var employees = (await _userAccessService.GetAccessibleEmployeesAsync(User)).OrderBy(e => e.FullName).ToList();
            FillVacationCalculationViewBags(employees);
            return View(new VacationFormViewModel
            {
                Vacation = new Vacation
                {
                    StartDate = DateTime.Today,
                    EndDate = DateTime.Today,
                    IsActive = true
                },
                Employees = employees,
                VacationTypes = _repo.GetVacationTypes().Where(v => v.IsActive).OrderBy(v => v.Name).ToList()
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [BlockedWhileOneCExchangeOn(FallbackController = "Vacations", FallbackAction = "Index")]
        public async Task<IActionResult> Create(VacationFormViewModel model)
        {
            if (!CanManageVacations())
                return Forbid();

            if (!await _userAccessService.CanAccessEmployeeAsync(User, model.Vacation.EmployeeId))
                return Forbid();

            NormalizeVacation(model.Vacation);
            NormalizeVacationDays(model.Vacation);
            ValidateVacation(model.Vacation);

            if (!ModelState.IsValid)
            {
                model.Employees = (await _userAccessService.GetAccessibleEmployeesAsync(User)).OrderBy(e => e.FullName).ToList();
                model.VacationTypes = _repo.GetVacationTypes().Where(v => v.IsActive).OrderBy(v => v.Name).ToList();
                FillVacationCalculationViewBags(model.Employees);
                return View(model);
            }

            _repo.AddVacation(model.Vacation);
            TempData["Success"] = "Vacation added successfully.";
            return RedirectToAction(nameof(Index));
        }

        [BlockedWhileOneCExchangeOn(FallbackController = "Vacations", FallbackAction = "Index")]
        public async Task<IActionResult> Edit(
            int id,
            bool returnToCalendar = false,
            int? calendarMonth = null,
            int? calendarYear = null,
            int? calendarEmployeeId = null,
            int? calendarOrganisationId = null,
            int? calendarDepartmentId = null)
        {
            if (!CanManageVacations())
                return Forbid();

            var vacation = _repo.GetVacationById(id);
            if (vacation == null) return NotFound();
            if (!await _userAccessService.CanAccessEmployeeAsync(User, vacation.EmployeeId))
                return Forbid();

            var employees = (await _userAccessService.GetAccessibleEmployeesAsync(User)).OrderBy(e => e.FullName).ToList();
            FillVacationCalculationViewBags(employees);
            FillCalendarReturnViewBags(
                returnToCalendar,
                calendarMonth,
                calendarYear,
                calendarEmployeeId ?? vacation.EmployeeId,
                calendarOrganisationId,
                calendarDepartmentId);
            return View(new VacationFormViewModel
            {
                Vacation = vacation,
                Employees = employees,
                VacationTypes = _repo.GetVacationTypes().Where(v => v.IsActive || v.Id == vacation.VacationTypeId).OrderBy(v => v.Name).ToList()
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [BlockedWhileOneCExchangeOn(FallbackController = "Vacations", FallbackAction = "Index")]
        public async Task<IActionResult> Edit(
            VacationFormViewModel model,
            bool returnToCalendar = false,
            int? calendarMonth = null,
            int? calendarYear = null,
            int? calendarEmployeeId = null,
            int? calendarOrganisationId = null,
            int? calendarDepartmentId = null)
        {
            if (!CanManageVacations())
                return Forbid();

            if (!await _userAccessService.CanAccessEmployeeAsync(User, model.Vacation.EmployeeId))
                return Forbid();

            NormalizeVacation(model.Vacation);
            NormalizeVacationDays(model.Vacation);
            ValidateVacation(model.Vacation, model.Vacation.Id);

            if (!ModelState.IsValid)
            {
                model.Employees = (await _userAccessService.GetAccessibleEmployeesAsync(User)).OrderBy(e => e.FullName).ToList();
                model.VacationTypes = _repo.GetVacationTypes().Where(v => v.IsActive || v.Id == model.Vacation.VacationTypeId).OrderBy(v => v.Name).ToList();
                FillVacationCalculationViewBags(model.Employees);
                FillCalendarReturnViewBags(
                    returnToCalendar,
                    calendarMonth,
                    calendarYear,
                    calendarEmployeeId ?? model.Vacation.EmployeeId,
                    calendarOrganisationId,
                    calendarDepartmentId);
                return View(model);
            }

            model.Vacation.UpdatedAt = DateTime.UtcNow;
            _repo.UpdateVacation(model.Vacation);
            TempData["Success"] = "Vacation updated successfully.";
            return RedirectAfterVacationSave(
                returnToCalendar,
                calendarMonth,
                calendarYear,
                calendarEmployeeId ?? model.Vacation.EmployeeId,
                calendarOrganisationId,
                calendarDepartmentId);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [BlockedWhileOneCExchangeOn(FallbackController = "Vacations", FallbackAction = "Index")]
        public async Task<IActionResult> Delete(int id, int? employeeId = null, int? departmentId = null,
            int? vacationTypeId = null, DateTime? fromDate = null, DateTime? toDate = null)
        {
            if (!CanManageVacations())
                return Forbid();

            var vacation = _repo.GetVacationById(id);
            if (vacation == null) return NotFound();
            if (!await _userAccessService.CanAccessEmployeeAsync(User, vacation.EmployeeId))
                return Forbid();

            _repo.DeleteVacation(id);
            TempData["Success"] = "Vacation deleted successfully.";
            return RedirectToAction(nameof(Index), new
            {
                employeeId,
                departmentId,
                vacationTypeId,
                fromDate = fromDate?.ToString("yyyy-MM-dd"),
                toDate = toDate?.ToString("yyyy-MM-dd")
            });
        }

        private void NormalizeVacation(Vacation vacation)
        {
            vacation.StartDate = vacation.StartDate.Date;
            vacation.EndDate = vacation.EndDate.Date;
            vacation.Notes = string.IsNullOrWhiteSpace(vacation.Notes) ? null : vacation.Notes.Trim();
        }

        private void NormalizeVacationDays(Vacation vacation)
        {
            if (vacation.VacationDays.HasValue)
                return;

            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == vacation.EmployeeId);
            if (employee == null)
                return;

            vacation.VacationDays = VacationDayCalculator.CalculateVacationDays(
                employee,
                _repo.GetDepartments(),
                _repo.GetHolidaysInRange(vacation.StartDate, vacation.EndDate),
                vacation.StartDate,
                vacation.EndDate);
        }

        private void ValidateVacation(Vacation vacation, int? vacationId = null)
        {
            if (vacation.EndDate.Date < vacation.StartDate.Date)
                ModelState.AddModelError("Vacation.EndDate", "End date must be on or after start date.");

            var calendarDays = VacationDayCalculator.CountCalendarDays(vacation.StartDate, vacation.EndDate);
            if (!vacation.VacationDays.HasValue || vacation.VacationDays.Value < 1 || vacation.VacationDays.Value > calendarDays)
                ModelState.AddModelError("Vacation.VacationDays", $"Vacation days must be between 1 and {calendarDays}.");

            if (!_repo.GetEmployees().Any(e => e.Id == vacation.EmployeeId))
                ModelState.AddModelError("Vacation.EmployeeId", "Selected employee was not found.");

            if (!_repo.GetVacationTypes().Any(v => v.Id == vacation.VacationTypeId))
                ModelState.AddModelError("Vacation.VacationTypeId", "Selected vacation type was not found.");

            var overlaps = _repo.GetVacations()
                .Any(v => v.Id != (vacationId ?? 0) &&
                          v.EmployeeId == vacation.EmployeeId &&
                          v.IsActive &&
                          v.StartDate.Date <= vacation.EndDate.Date &&
                          v.EndDate.Date >= vacation.StartDate.Date);

            if (overlaps)
                ModelState.AddModelError("Vacation.StartDate", "This employee already has a vacation overlapping this period.");
        }

        private bool CanManageVacations()
        {
            return User.IsInRole(AuthRoles.Admin) || User.IsInRole(AuthRoles.HR);
        }
    }
}
