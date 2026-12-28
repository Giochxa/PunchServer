using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using PunchServer;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;
using PunchServerMVC.Services;
using System;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace PunchServerMVC.Controllers
{
    public class EmployeesController : Controller
    {
        private readonly IRepository _repo;
        private readonly IWebHostEnvironment _env;
        private readonly IStringLocalizer<SharedResource> _localizer;
        private readonly EmployeeUserSyncService _employeeUserSyncService;
        private readonly UserAccessService _userAccessService;
        private readonly EmployeePersonalIdVerificationService _employeePersonalIdVerificationService;

        public EmployeesController(
            IRepository repo,
            IWebHostEnvironment env,
            IStringLocalizer<SharedResource> localizer,
            EmployeeUserSyncService employeeUserSyncService,
            UserAccessService userAccessService,
            EmployeePersonalIdVerificationService employeePersonalIdVerificationService)
        {
            _repo = repo;
            _env = env;
            _localizer = localizer;
            _employeeUserSyncService = employeeUserSyncService;
            _userAccessService = userAccessService;
            _employeePersonalIdVerificationService = employeePersonalIdVerificationService;
        }

        private string ProfileImagesFolder => Path.Combine(_env.WebRootPath, "profile_images");
        private string PunchImagesFolder => Path.Combine(_env.WebRootPath, "punch_images");

        private string? GetFallbackPunchImage(Employee employee)
        {
            return _repo.GetAllPunches()
                .Where(p => p.EmployeeId == employee.Id && !string.IsNullOrWhiteSpace(p.ImageUrl))
                .OrderBy(p => p.Timestamp)
                .Select(p => p.ImageUrl)
                .FirstOrDefault(imageUrl => System.IO.File.Exists(Path.Combine(PunchImagesFolder, imageUrl!)));
        }

        private void EnsureAllEmployeeProfileImages()
        {
            foreach (var employee in _repo.GetEmployees().ToList())
            {
                EnsureEmployeeProfileImage(employee);
            }
        }

        private string? EnsureExistingPhotoPath(Employee employee)
        {
            if (string.IsNullOrWhiteSpace(employee.PhotoUrl))
                return null;

            Directory.CreateDirectory(ProfileImagesFolder);

            var currentProfilePath = Path.Combine(ProfileImagesFolder, employee.PhotoUrl);
            if (System.IO.File.Exists(currentProfilePath))
                return employee.PhotoUrl;

            var oldPunchPath = Path.Combine(PunchImagesFolder, employee.PhotoUrl);
            if (!System.IO.File.Exists(oldPunchPath))
                return null;

            var bytes = System.IO.File.ReadAllBytes(oldPunchPath);
            employee.PhotoUrl = SaveProfileImage(employee, bytes, Path.GetExtension(oldPunchPath));
            _repo.UpdateEmployee(employee);
            return employee.PhotoUrl;
        }

        private string? EnsureEmployeeProfileImage(Employee employee)
        {
            var existingPhoto = EnsureExistingPhotoPath(employee);
            if (!string.IsNullOrWhiteSpace(existingPhoto))
                return existingPhoto;

            var fallbackImage = GetFallbackPunchImage(employee);
            if (string.IsNullOrWhiteSpace(fallbackImage))
                return null;

            var sourcePath = Path.Combine(PunchImagesFolder, fallbackImage);
            if (!System.IO.File.Exists(sourcePath))
                return null;

            var bytes = System.IO.File.ReadAllBytes(sourcePath);
            employee.PhotoUrl = SaveProfileImage(employee, bytes, Path.GetExtension(sourcePath));
            _repo.UpdateEmployee(employee);
            return employee.PhotoUrl;
        }

        private string? ResolveEmployeePhotoUrl(Employee employee)
        {
            return EnsureEmployeeProfileImage(employee);
        }

        private string? ResolveEmployeePhotoPath(Employee employee)
        {
            if (string.IsNullOrWhiteSpace(employee.PhotoUrl) ||
                !employee.PhotoUrl.StartsWith("employee_", StringComparison.OrdinalIgnoreCase))
                return null;

            var profilePath = Path.Combine(ProfileImagesFolder, employee.PhotoUrl);
            if (System.IO.File.Exists(profilePath))
                return profilePath;

            return null;
        }

        private void DeleteExistingProfileImage(Employee employee)
        {
            if (string.IsNullOrWhiteSpace(employee.PhotoUrl))
                return;

            var existingPath = Path.Combine(ProfileImagesFolder, employee.PhotoUrl);
            if (System.IO.File.Exists(existingPath))
                System.IO.File.Delete(existingPath);
        }

        private string? SaveProfileImage(Employee employee, byte[] bytes, string extension)
        {
            Directory.CreateDirectory(ProfileImagesFolder);
            DeleteExistingProfileImage(employee);

            var safeExtension = string.IsNullOrWhiteSpace(extension) ? ".jpg" : extension;
            var fileName = $"employee_{employee.Id}{safeExtension}";
            var filePath = Path.Combine(ProfileImagesFolder, fileName);
            System.IO.File.WriteAllBytes(filePath, bytes);
            return fileName;
        }

        private PunchLogViewModel BuildEmployeePunchLog(int employeeId, DateTime? from = null, DateTime? to = null, string? punchType = null)
        {
            var now = DateTime.Now;
            var defaultFrom = new DateTime(now.Year, now.Month, 1);
            var defaultTo = new DateTime(now.Year, now.Month, DateTime.DaysInMonth(now.Year, now.Month));

            var vm = new PunchLogViewModel
            {
                From = from ?? defaultFrom,
                To = to ?? defaultTo,
                PunchType = string.IsNullOrWhiteSpace(punchType) ? null : punchType,
                EmployeeId = employeeId,
                Employees = _repo.GetEmployees().OrderBy(e => e.FullName).ToList()
            };

            var fromDt = vm.From.Date;
            var toExclusive = vm.To.Date.AddDays(1);

            var punches = _repo.GetAllPunches()
                .Where(p => p.EmployeeId == employeeId)
                .Where(p => p.Timestamp >= fromDt && p.Timestamp < toExclusive);

            if (!string.IsNullOrWhiteSpace(vm.PunchType))
                punches = punches.Where(p => p.PunchType.Equals(vm.PunchType, StringComparison.OrdinalIgnoreCase));

            vm.Punches = punches
                .OrderByDescending(p => p.Timestamp)
                .ToList();

            return vm;
        }

        private void ValidateBirthDate(Employee employee)
        {
            if (!employee.BirthDate.HasValue)
                return;

            var today = DateTime.Today;
            var birthDate = employee.BirthDate.Value.Date;

            if (birthDate > today.AddYears(-1))
            {
                ModelState.AddModelError("Employee.BirthDate", _localizer["BirthDateMustBeAtLeastOneYearAgo"].Value);
            }
            else if (birthDate < today.AddYears(-130))
            {
                ModelState.AddModelError("Employee.BirthDate", _localizer["BirthDateCannotBeMoreThan130YearsAgo"].Value);
            }
        }

        private string LocalizeEmployeeError(string message)
        {
            return message switch
            {
                "Another employee already has this UniqueId." => _localizer["AnotherEmployeeAlreadyHasThisUniqueId"].Value,
                "Another employee already has this PersonalId." => _localizer["AnotherEmployeeAlreadyHasThisPersonalId"].Value,
                "Duplicate UniqueId detected." => _localizer["AnotherEmployeeAlreadyHasThisUniqueId"].Value,
                "Duplicate PersonalId detected." => _localizer["AnotherEmployeeAlreadyHasThisPersonalId"].Value,
                "A record with the same PersonalId or UniqueId already exists." => _localizer["EmployeePersonalIdOrUniqueIdAlreadyExists"].Value,
                _ => message
            };
        }

        public async Task<IActionResult> Index(string? fullName, string? personalId, int? organisationId, int? departmentId, bool? isActive, string? validIdStatus)
        {
            var hideProfilePictures = _repo.GetAdministrationSettings().HideProfilePictures;

            var employees = await _userAccessService.GetAccessibleEmployeesAsync(User);
            var hasIsActiveFilter = Request.Query.ContainsKey("isActive");
            var effectiveIsActive = hasIsActiveFilter ? isActive : true;

            var filteredEmployees = employees.AsEnumerable();

            if (!string.IsNullOrWhiteSpace(fullName))
                filteredEmployees = filteredEmployees.Where(e => e.FullName.Contains(fullName, StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrWhiteSpace(personalId))
                filteredEmployees = filteredEmployees.Where(e => e.PersonalId.Contains(personalId));

            if (organisationId.HasValue)
                filteredEmployees = filteredEmployees.Where(e => e.OrganisationId == organisationId.Value);

            if (departmentId.HasValue)
                filteredEmployees = filteredEmployees.Where(e => e.DepartmentId == departmentId.Value);

            if (effectiveIsActive.HasValue)
                filteredEmployees = filteredEmployees.Where(e => e.IsActive == effectiveIsActive.Value);

            if (!string.IsNullOrWhiteSpace(validIdStatus))
            {
                filteredEmployees = validIdStatus switch
                {
                    "valid" => filteredEmployees.Where(e => string.Equals(e.PersonalIdVerificationStatus, "match", StringComparison.OrdinalIgnoreCase)),
                    "invalid" => filteredEmployees.Where(e => !string.IsNullOrWhiteSpace(e.PersonalIdVerificationStatus) &&
                        !string.Equals(e.PersonalIdVerificationStatus, "match", StringComparison.OrdinalIgnoreCase)),
                    "unchecked" => filteredEmployees.Where(e => string.IsNullOrWhiteSpace(e.PersonalIdVerificationStatus)),
                    _ => filteredEmployees
                };
            }

            var vm = new EmployeeFilterViewModel
            {
                FullName = fullName,
                PersonalId = personalId,
                OrganisationId = organisationId,
                DepartmentId = departmentId,
                IsActive = effectiveIsActive,
                ValidIdStatus = validIdStatus,
                Organisations = _repo.GetOrganisations(),
                Departments = await _userAccessService.GetAccessibleDepartmentsAsync(User),
                Employees = filteredEmployees.ToList()
            };

            ViewBag.HideProfilePictures = hideProfilePictures;
            return View(vm);
        }

        [HttpGet]
        public async Task<IActionResult> ProfileImage(int id)
        {
            if (_repo.GetAdministrationSettings().HideProfilePictures)
                return NotFound();

            if (!await _userAccessService.CanAccessEmployeeAsync(User, id))
                return Forbid();

            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == id);
            if (employee == null)
                return NotFound();

            var imagePath = ResolveEmployeePhotoPath(employee);
            if (string.IsNullOrWhiteSpace(imagePath))
                return NotFound();

            Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate, max-age=0";
            Response.Headers["Pragma"] = "no-cache";
            Response.Headers["Expires"] = "0";

            var contentType = Path.GetExtension(imagePath).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                _ => "image/jpeg"
            };

            return PhysicalFile(imagePath, contentType);
        }

        [BlockedWhileOneCExchangeOn(FallbackController = "Employees", FallbackAction = "Index")]
        public IActionResult Create()
        {
            if (!CanManageEmployees())
                return Forbid();

            ViewBag.HideProfilePictures = _repo.GetAdministrationSettings().HideProfilePictures;
            var organisations = _repo.GetOrganisations();
            var activeOrganisations = organisations.Where(o => o.IsActive).ToList();
            var defaultOrganisationId = activeOrganisations.Count == 1 ? activeOrganisations[0].Id : (int?)null;
            var vm = new EmployeeFormViewModel
            {
                Employee = new Employee
                {
                    OrganisationId = defaultOrganisationId,
                    EmploymentStartDate = DateTime.Today,
                    KioskNoteValidFrom = DateTime.Today,
                    KioskNoteValidTo = DateTime.Today
                },
                Organisations = organisations,
                Departments = _repo.GetDepartments(),
                SubDepartments = _repo.GetSubDepartments()
            };
            return View(vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> VerifyPersonalId([FromBody] PersonalIdVerificationRequest request)
        {
            if (!CanManageEmployees())
                return Forbid();

            try
            {
                var result = await _employeePersonalIdVerificationService.VerifyAsync(
                    request.PersonalId ?? string.Empty,
                    request.FullName ?? string.Empty,
                    HttpContext.RequestAborted);

                return Json(new
                {
                    success = result.Success,
                    status = result.Status,
                    message = LocalizePersonalIdVerificationMessage(result.Status, result.Message),
                    apiFullName = result.ApiFullName
                });
            }
            catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
            {
                return Json(new
                {
                    success = false,
                    status = "error",
                    message = _localizer["PersonalIdVerificationUnavailable"].Value
                });
            }
            catch
            {
                return Json(new
                {
                    success = false,
                    status = "error",
                    message = _localizer["PersonalIdVerificationUnavailable"].Value
                });
            }
        }

        private string LocalizePersonalIdVerificationMessage(string status, string fallback)
        {
            return status switch
            {
                "match" => _localizer["PersonalIdVerified"].Value,
                "found" => _localizer["PersonalIdFullNameFound"].Value,
                "mismatch" => _localizer["PersonalIdNameMismatch"].Value,
                "notFound" => _localizer["PersonalIdNotFound"].Value,
                "invalid" => _localizer["PersonalIdVerificationInvalid"].Value,
                "error" => _localizer["PersonalIdVerificationUnavailable"].Value,
                _ => fallback
            };
        }

        private async Task VerifyEmployeePersonalIdForSaveAsync(Employee employee)
        {
            try
            {
                await _employeePersonalIdVerificationService.VerifyAndApplyAsync(employee, HttpContext.RequestAborted);
            }
            catch
            {
                EmployeePersonalIdVerificationService.Apply(employee, TaxPayerVerificationResult.Error("Personal ID verification is unavailable."));
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [BlockedWhileOneCExchangeOn(FallbackController = "Employees", FallbackAction = "Index")]
        public async Task<IActionResult> Create(EmployeeFormViewModel model, IFormFile? profileImage, bool useWorkingDaysOverride, List<DayOfWeek> workingDaysOverride)
        {
            if (!CanManageEmployees())
                return Forbid();

            model.Employee.WorkingDaysOverride = useWorkingDaysOverride
                ? VacationDayCalculator.SerializeWorkingDays(workingDaysOverride)
                : null;
            ValidateBirthDate(model.Employee);

            if (!ModelState.IsValid)
            {
                ViewBag.HideProfilePictures = _repo.GetAdministrationSettings().HideProfilePictures;
                model.Organisations = _repo.GetOrganisations();
                model.Departments = _repo.GetDepartments();
                model.SubDepartments = _repo.GetSubDepartments();
                return View(model);
            }

            try
            {
                _repo.AddEmployee(model.Employee);
                await VerifyEmployeePersonalIdForSaveAsync(model.Employee);
                _repo.UpdateEmployee(model.Employee);
                if (profileImage != null && profileImage.Length > 0)
                {
                    using var ms = new MemoryStream();
                    profileImage.CopyTo(ms);
                    model.Employee.PhotoUrl = SaveProfileImage(model.Employee, ms.ToArray(), Path.GetExtension(profileImage.FileName));
                    _repo.UpdateEmployee(model.Employee);
                }
                await _employeeUserSyncService.SyncEmployeeAsync(model.Employee);
                return RedirectToAction(nameof(Index));
            }
            catch (InvalidOperationException ex)
            {
                // ✅ Show friendly error message for duplicates
                ModelState.AddModelError(string.Empty, LocalizeEmployeeError(ex.Message));
                ViewBag.HideProfilePictures = _repo.GetAdministrationSettings().HideProfilePictures;
                model.Organisations = _repo.GetOrganisations();
                model.Departments = _repo.GetDepartments();
                model.SubDepartments = _repo.GetSubDepartments();
                return View(model);
            }
            catch (Exception ex)
            {
                // Fallback for unexpected issues
                ModelState.AddModelError(string.Empty, "An unexpected error occurred: " + ex.Message);
                ViewBag.HideProfilePictures = _repo.GetAdministrationSettings().HideProfilePictures;
                model.Organisations = _repo.GetOrganisations();
                model.Departments = _repo.GetDepartments();
                model.SubDepartments = _repo.GetSubDepartments();
                return View(model);
            }
        }

        public async Task<IActionResult> Edit(int id, DateTime? from, DateTime? to, string? punchType, string? activeTab)
        {
            if (!CanManageEmployees())
                return Forbid();

            if (!await _userAccessService.CanAccessEmployeeAsync(User, id))
                return Forbid();

            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == id);
            if (employee == null) return NotFound();

            var settings = _repo.GetAdministrationSettings();
            var hideProfilePictures = settings.HideProfilePictures;
            var hidePunchImages = settings.HidePunchImages;
            if (!hideProfilePictures)
                EnsureEmployeeProfileImage(employee);

            ViewBag.ActiveTab = activeTab?.ToLowerInvariant() switch
            {
                "punchlog" => "punchlog",
                "notes" => "notes",
                _ => "details"
            };
            ViewBag.HideProfilePictures = hideProfilePictures;
            ViewBag.HidePunchImages = hidePunchImages;

            var vm = new EmployeeFormViewModel
            {
                Employee = employee,
                Organisations = _repo.GetOrganisations(),
                Departments = _repo.GetDepartments(),
                SubDepartments = _repo.GetSubDepartments(),
                PunchLog = BuildEmployeePunchLog(id, from, to, punchType),
                EffectivePhotoUrl = hideProfilePictures ? null : ResolveEmployeePhotoUrl(employee)
            };

            return View(vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(EmployeeFormViewModel model, IFormFile? profileImage, bool useWorkingDaysOverride, List<DayOfWeek> workingDaysOverride, bool verifyPersonalIdOnSave)
        {
            if (!CanManageEmployees())
                return Forbid();

            var storedEmployee = _repo.GetEmployees().FirstOrDefault(e => e.Id == model.Employee.Id);
            if (storedEmployee != null)
            {
                model.Employee.OneCVacationLeft = storedEmployee.OneCVacationLeft;
                if (_repo.GetAdministrationSettings().OneCExchangeEnabled)
                    KeepOneCEmployeeFields(model.Employee, storedEmployee);
            }

            model.Employee.WorkingDaysOverride = useWorkingDaysOverride
                ? VacationDayCalculator.SerializeWorkingDays(workingDaysOverride)
                : null;
            ValidateBirthDate(model.Employee);

            if (!ModelState.IsValid)
            {
                var settings = _repo.GetAdministrationSettings();
                ViewBag.HideProfilePictures = settings.HideProfilePictures;
                ViewBag.HidePunchImages = settings.HidePunchImages;
                model.Organisations = _repo.GetOrganisations();
                model.Departments = _repo.GetDepartments();
                model.SubDepartments = _repo.GetSubDepartments();
                model.PunchLog = BuildEmployeePunchLog(model.Employee.Id);
                model.EffectivePhotoUrl = settings.HideProfilePictures ? null : ResolveEmployeePhotoUrl(model.Employee);
                return View(model);
            }

            try
            {
                var existingEmployee = _repo.GetEmployees().FirstOrDefault(e => e.Id == model.Employee.Id);
                var shouldVerifyPersonalId = verifyPersonalIdOnSave ||
                    existingEmployee == null ||
                    EmployeePersonalIdVerificationService.IdentityChanged(existingEmployee, model.Employee);
                if (existingEmployee != null)
                {
                    model.Employee.KioskNote = existingEmployee.KioskNote;
                    model.Employee.KioskNoteValidFrom = existingEmployee.KioskNoteValidFrom;
                    model.Employee.KioskNoteValidTo = existingEmployee.KioskNoteValidTo;
                    model.Employee.PersonalIdVerificationStatus = existingEmployee.PersonalIdVerificationStatus;
                    model.Employee.PersonalIdVerificationApiFullName = existingEmployee.PersonalIdVerificationApiFullName;
                    model.Employee.PersonalIdVerifiedAt = existingEmployee.PersonalIdVerifiedAt;
                }

                if (shouldVerifyPersonalId)
                    await VerifyEmployeePersonalIdForSaveAsync(model.Employee);

                if (profileImage != null && profileImage.Length > 0)
                {
                    using var ms = new MemoryStream();
                    profileImage.CopyTo(ms);
                    model.Employee.PhotoUrl = SaveProfileImage(model.Employee, ms.ToArray(), Path.GetExtension(profileImage.FileName));
                }

                _repo.UpdateEmployee(model.Employee);
                await _employeeUserSyncService.SyncEmployeeAsync(model.Employee);
                return RedirectToAction(nameof(Index));
            }
            catch (InvalidOperationException ex)
            {
                // ✅ Friendly message when updating duplicates
                ModelState.AddModelError(string.Empty, LocalizeEmployeeError(ex.Message));
                var settings = _repo.GetAdministrationSettings();
                ViewBag.HideProfilePictures = settings.HideProfilePictures;
                ViewBag.HidePunchImages = settings.HidePunchImages;
                model.Organisations = _repo.GetOrganisations();
                model.Departments = _repo.GetDepartments();
                model.SubDepartments = _repo.GetSubDepartments();
                model.PunchLog = BuildEmployeePunchLog(model.Employee.Id);
                model.EffectivePhotoUrl = settings.HideProfilePictures ? null : ResolveEmployeePhotoUrl(model.Employee);
                return View(model);
            }
            catch (Exception ex)
            {
                ModelState.AddModelError(string.Empty, "An unexpected error occurred: " + ex.Message);
                var settings = _repo.GetAdministrationSettings();
                ViewBag.HideProfilePictures = settings.HideProfilePictures;
                ViewBag.HidePunchImages = settings.HidePunchImages;
                model.Organisations = _repo.GetOrganisations();
                model.Departments = _repo.GetDepartments();
                model.SubDepartments = _repo.GetSubDepartments();
                model.PunchLog = BuildEmployeePunchLog(model.Employee.Id);
                model.EffectivePhotoUrl = settings.HideProfilePictures ? null : ResolveEmployeePhotoUrl(model.Employee);
                return View(model);
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveNote(int id, string? kioskNote, DateTime? kioskNoteValidFrom, DateTime? kioskNoteValidTo)
        {
            if (!CanManageEmployees())
                return Forbid();

            if (!await _userAccessService.CanAccessEmployeeAsync(User, id))
                return Forbid();

            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == id);
            if (employee == null)
                return NotFound();

            if (string.IsNullOrWhiteSpace(kioskNote))
            {
                TempData["Error"] = _localizer["EmployeeNoteRequired"].Value;
                return RedirectToAction(nameof(Edit), new { id, activeTab = "notes" });
            }

            if (!kioskNoteValidFrom.HasValue || !kioskNoteValidTo.HasValue)
            {
                TempData["Error"] = _localizer["NoteValidDatesRequired"].Value;
                return RedirectToAction(nameof(Edit), new { id, activeTab = "notes" });
            }

            employee.KioskNote = kioskNote;
            employee.KioskNoteValidFrom = kioskNoteValidFrom;
            employee.KioskNoteValidTo = kioskNoteValidTo;
            _repo.UpdateEmployee(employee);

            TempData["Success"] = _localizer["EmployeeNoteSavedSuccessfully"].Value;
            return RedirectToAction(nameof(Edit), new { id, activeTab = "notes" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ClearNote(int id)
        {
            if (!CanManageEmployees())
                return Forbid();

            if (!await _userAccessService.CanAccessEmployeeAsync(User, id))
                return Forbid();

            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == id);
            if (employee == null)
                return NotFound();

            employee.KioskNote = null;
            employee.KioskNoteValidFrom = null;
            employee.KioskNoteValidTo = null;
            _repo.UpdateEmployee(employee);

            TempData["Success"] = _localizer["EmployeeNoteClearedSuccessfully"].Value;
            return RedirectToAction(nameof(Edit), new { id, activeTab = "notes" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult SetProfileImageFromPunch(int employeeId, int punchId, DateTime? from, DateTime? to, string? punchType, string? activeTab)
        {
            if (!CanManageEmployees())
                return Forbid();

            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == employeeId);
            var punch = _repo.GetPunches().FirstOrDefault(p => p.Id == punchId && p.EmployeeId == employeeId);

            if (employee == null || punch == null || string.IsNullOrWhiteSpace(punch.ImageUrl))
            {
                TempData["Error"] = "Punch image not found.";
                return RedirectToAction(nameof(Edit), new { id = employeeId, from, to, punchType, activeTab });
            }

            var sourcePath = Path.Combine(PunchImagesFolder, punch.ImageUrl);
            if (!System.IO.File.Exists(sourcePath))
            {
                TempData["Error"] = "Punch image file not found.";
                return RedirectToAction(nameof(Edit), new { id = employeeId, from, to, punchType, activeTab });
            }

            var bytes = System.IO.File.ReadAllBytes(sourcePath);
            employee.PhotoUrl = SaveProfileImage(employee, bytes, Path.GetExtension(sourcePath));
            _repo.UpdateEmployee(employee);

            TempData["Success"] = "Profile picture updated from punch image.";
            return RedirectToAction(nameof(Edit), new { id = employeeId, from, to, punchType, activeTab });
        }

        [BlockedWhileOneCExchangeOn(FallbackController = "Employees", FallbackAction = "Index")]
        public async Task<IActionResult> Delete(int id)
        {
            if (!CanManageEmployees())
                return Forbid();

            if (!await _userAccessService.CanAccessEmployeeAsync(User, id))
                return Forbid();

            var emp = _repo.GetEmployees().FirstOrDefault(e => e.Id == id);
            if (emp == null) return NotFound();
            return View(emp);
        }

        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        [BlockedWhileOneCExchangeOn(FallbackController = "Employees", FallbackAction = "Index")]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            if (!CanManageEmployees())
                return Forbid();

            if (!await _userAccessService.CanAccessEmployeeAsync(User, id))
                return Forbid();

            _repo.DeleteEmployee(id);
            await _employeeUserSyncService.DeleteUserForEmployeeAsync(id);
            return RedirectToAction(nameof(Index));
        }

        // ✅ API endpoint for kiosk sync
        [AllowAnonymous]
        [HttpGet("api/employees")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult GetEmployees()
        {
            // An employee without a kiosk code cannot punch, and the
            // kiosk keys its local employee table by this code: one null or empty key breaks its sync.
            var now = DateTime.Now;
            var attendance = new KioskAttendanceCalculator(_repo, now);
            var localBalance = _repo.GetAdministrationSettings().OneCExchangeEnabled
                ? null
                : new VacationReportCalculator(_repo, _repo.GetDepartments(),
                    new DateTime(now.Year, 1, 1), new DateTime(now.Year, 12, 31));
            var employees = _repo.GetEmployees()
                .Where(e => !string.IsNullOrWhiteSpace(e.UniqueId))
                .Select(e => (Employee: e, Months: attendance.Calculate(e)))
                .Select(row => new
                {
                    row.Employee.Id,
                    row.Employee.FullName,
                    row.Employee.UniqueId,
                    row.Employee.PersonalId,
                    BirthDate = row.Employee.BirthDate?.ToString("yyyy-MM-dd"),
                    LeaveBalance = localBalance == null
                        ? row.Employee.OneCVacationLeft
                        : localBalance.Calculate(row.Employee).Remaining,
                    row.Months.PreviousMonth,
                    row.Months.CurrentMonth,
                    row.Employee.KioskNote,
                    KioskNoteValidFrom = row.Employee.KioskNoteValidFrom?.ToString("yyyy-MM-dd"),
                    KioskNoteValidTo = row.Employee.KioskNoteValidTo?.ToString("yyyy-MM-dd"),
                    row.Employee.IsActive
                })
                .ToList();

            return Ok(employees);
        }

        // While the 1C exchange is on, these fields come from 1C and the posted values are ignored.
        private void KeepOneCEmployeeFields(Employee posted, Employee stored)
        {
            posted.FullName = stored.FullName;
            posted.PersonalId = stored.PersonalId;
            posted.TimesheetNumber = stored.TimesheetNumber;
            posted.BirthDate = stored.BirthDate;
            posted.TelephoneNumber = stored.TelephoneNumber;
            posted.Email = stored.Email;
            posted.OrganisationId = stored.OrganisationId;
            posted.Position = stored.Position;
            posted.EmploymentStartDate = stored.EmploymentStartDate;
            posted.EmploymentEndDate = stored.EmploymentEndDate;
            if (!string.IsNullOrWhiteSpace(stored.TimesheetNumber))
            {
                posted.IsActive = stored.IsActive;
                ModelState.Remove($"{nameof(EmployeeFormViewModel.Employee)}.{nameof(Employee.IsActive)}");
            }

            foreach (var field in new[]
                     {
                         nameof(Employee.FullName), nameof(Employee.PersonalId), nameof(Employee.TimesheetNumber),
                         nameof(Employee.BirthDate), nameof(Employee.TelephoneNumber), nameof(Employee.Email),
                         nameof(Employee.OrganisationId), nameof(Employee.Position), nameof(Employee.EmploymentStartDate),
                         nameof(Employee.EmploymentEndDate)
                     })
            {
                ModelState.Remove($"{nameof(EmployeeFormViewModel.Employee)}.{field}");
            }
        }

        private bool CanManageEmployees()
        {
            return User.IsInRole(AuthRoles.Admin) || User.IsInRole(AuthRoles.HR);
        }
    }
}
