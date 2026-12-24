using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using PunchServer;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;
using PunchServerMVC.Services;

namespace PunchServerMVC.Controllers
{
    [Authorize]
    public class SettingsController : Controller
    {
        private static readonly HashSet<string> DownloadableCertificateExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".cer",
            ".crt",
            ".pem"
        };

        private readonly IRepository _repo;
        private readonly IStringLocalizer<SharedResource> _localizer;
        private readonly IWebHostEnvironment _env;
        private readonly AppRuntimeInfo _runtimeInfo;
        private readonly OneCExchangeCoordinator _oneCExchangeCoordinator;

        public SettingsController(
            IRepository repo,
            IStringLocalizer<SharedResource> localizer,
            IWebHostEnvironment env,
            AppRuntimeInfo runtimeInfo,
            OneCExchangeCoordinator oneCExchangeCoordinator)
        {
            _repo = repo;
            _localizer = localizer;
            _env = env;
            _runtimeInfo = runtimeInfo;
            _oneCExchangeCoordinator = oneCExchangeCoordinator;
        }

        public IActionResult Index(string? activeTab, int? year, string? noteSearch, string? noteStatus)
        {
            var canManageSettings = User.IsInRole(AuthRoles.Admin) || User.IsInRole(AuthRoles.HR);
            if (!canManageSettings)
            {
                activeTab = "certificate";
            }

            if (string.Equals(activeTab, "administration", StringComparison.OrdinalIgnoreCase)
                && !User.IsInRole(AuthRoles.Admin))
            {
                activeTab = "holidays";
            }

            if (string.Equals(activeTab, "systemhealth", StringComparison.OrdinalIgnoreCase)
                && !User.IsInRole(AuthRoles.Admin))
            {
                activeTab = "holidays";
            }

            if (string.Equals(activeTab, "communications", StringComparison.OrdinalIgnoreCase)
                && !User.IsInRole(AuthRoles.Admin))
            {
                activeTab = "holidays";
            }

            if (string.Equals(activeTab, "onec", StringComparison.OrdinalIgnoreCase)
                && !User.IsInRole(AuthRoles.Admin))
            {
                activeTab = "holidays";
            }

            var selectedYear = year ?? DateTime.Today.Year;
            var lastAutoPunchOutRun = _repo.GetAutoPunchOutRunLogs(1).FirstOrDefault();
            var normalizedNoteStatus = NormalizeNoteStatus(noteStatus);
            var noteEmployees = BuildNoteEmployees(noteSearch, normalizedNoteStatus);
            var administrationSettings = _repo.GetAdministrationSettings();
            var kioskDevices = _repo.GetKioskDevices().ToList();
            var telegramChatRequests = SyncTelegramChatRequestApprovalState(administrationSettings);

            var vm = new SettingsIndexViewModel
            {
                ActiveTab = string.IsNullOrWhiteSpace(activeTab) ? "holidays" : activeTab,
                Smart = activeTab == "communications" ? _repo.GetSmartSettings() : new(),
                SelectedYear = selectedYear,
                AvailableHolidayYears = _repo.GetHolidays()
                    .Select(h => h.Date.Year)
                    .Append(selectedYear)
                    .Distinct()
                    .OrderByDescending(y => y)
                    .ToList(),
                Holidays = _repo.GetHolidays()
                    .Where(h => h.Date.Year == selectedYear)
                    .OrderBy(h => h.Date)
                    .ToList(),
                VacationTypes = _repo.GetVacationTypes()
                    .OrderBy(v => v.Name)
                    .ToList(),
                Organisations = _repo.GetOrganisations()
                    .OrderBy(o => o.Name)
                    .ToList(),
                Departments = _repo.GetDepartments()
                    .OrderBy(d => d.Name)
                    .ToList(),
                SubDepartments = _repo.GetSubDepartments()
                    .OrderBy(s => s.Name)
                    .ToList(),
                Templates = _repo.GetTemplates()
                    .OrderBy(t => t.Name)
                    .ToList(),
                NoteAllEmployees = _repo.GetEmployees()
                    .OrderBy(e => e.FullName)
                    .ToList(),
                NoteEmployees = noteEmployees,
                NoteSearch = noteSearch ?? string.Empty,
                NoteStatus = normalizedNoteStatus,
                AdministrationSettings = administrationSettings,
                LastAutoPunchOutRun = lastAutoPunchOutRun,
                CertificateFiles = GetCertificateFiles(),
                KioskDevices = kioskDevices,
                KioskNotificationLogs = _repo.GetKioskNotificationLogs(100).ToList(),
                KioskDeviceNames = kioskDevices
                    .Select(d => new KioskDeviceNameInput
                    {
                        DeviceId = d.DeviceId,
                        DisplayName = string.IsNullOrWhiteSpace(d.DisplayNameOverride) ? d.DeviceName : d.DisplayNameOverride,
                        IsActive = d.IsActive
                    })
                    .ToList(),
                TelegramChatRequests = telegramChatRequests,
                KioskOfflineNotificationRecipientEmployeeIds = ParseIdList(administrationSettings.KioskOfflineNotificationRecipientEmployeeIds),
                SystemHealth = BuildSystemHealth(administrationSettings, kioskDevices)
            };

            if (string.Equals(vm.ActiveTab, "onec", StringComparison.OrdinalIgnoreCase))
                FillOneCExchange(vm);

            return View(vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AuthRoles.Admin)]
        public IActionResult SaveOneCExchange(SettingsIndexViewModel model)
        {
            var settings = _repo.GetAdministrationSettings();
            var input = model.AdministrationSettings;
            var baseUrl = input.OneCBaseUrl?.Trim();
            var photoBaseUrl = input.OneCPhotoBaseUrl?.Trim();

            if (input.OneCExchangeEnabled && !IsHttpUrl(baseUrl))
            {
                TempData["Error"] = _localizer["OneCBaseUrlRequired"].Value;
                return RedirectToAction(nameof(Index), new { activeTab = "onec" });
            }

            if (!string.IsNullOrEmpty(photoBaseUrl) && !IsHttpUrl(photoBaseUrl))
            {
                TempData["Error"] = _localizer["OneCPhotoBaseUrlInvalid"].Value;
                return RedirectToAction(nameof(Index), new { activeTab = "onec" });
            }

            var switchedOn = input.OneCExchangeEnabled && !settings.OneCExchangeEnabled;
            settings.OneCExchangeEnabled = input.OneCExchangeEnabled;
            settings.OneCNightlyResync = input.OneCNightlyResync;
            settings.OneCBaseUrl = string.IsNullOrEmpty(baseUrl) ? null : baseUrl;
            settings.OneCSyncIntervalMinutes = input.OneCSyncIntervalMinutes >= 1 ? input.OneCSyncIntervalMinutes : 15;
            settings.OneCPhotoBaseUrl = string.IsNullOrEmpty(photoBaseUrl) ? null : photoBaseUrl;
            _repo.SaveAdministrationSettings(settings);

            if (switchedOn)
                _oneCExchangeCoordinator.RequestRun();

            TempData["Success"] = _localizer["OneCExchangeSettingsSaved"].Value;
            return RedirectToAction(nameof(Index), new { activeTab = "onec" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AuthRoles.Admin)]
        public IActionResult SyncOneCNow()
        {
            if (!_repo.GetAdministrationSettings().OneCExchangeEnabled)
            {
                TempData["Error"] = _localizer["OneCExchangeDisabledCannotSync"].Value;
            }
            else if (_oneCExchangeCoordinator.IsRunning)
            {
                TempData["Success"] = _localizer["OneCSyncAlreadyRunning"].Value;
            }
            else
            {
                _oneCExchangeCoordinator.RequestRun();
                TempData["Success"] = _localizer["OneCSyncStarted"].Value;
            }

            return RedirectToAction(nameof(Index), new { activeTab = "onec" });
        }

        [HttpGet]
        [Authorize(Roles = AuthRoles.Admin)]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async System.Threading.Tasks.Task<IActionResult> PreviewOneCExchange(
            [FromServices] System.Net.Http.IHttpClientFactory clientFactory,
            [FromServices] Microsoft.Extensions.Logging.ILogger<SettingsController> logger)
        {
            var settings = _repo.GetAdministrationSettings();
            if (settings.OneCExchangeEnabled || _oneCExchangeCoordinator.IsRunning)
                return Conflict("Turn off 1C Exchange and wait for the current sync to finish before previewing.");

            if (!IsHttpUrl(settings.OneCBaseUrl))
            {
                TempData["Error"] = _localizer["OneCBaseUrlRequired"].Value;
                return RedirectToAction(nameof(Index), new { activeTab = "onec" });
            }

            using var client = clientFactory.CreateClient(OneCExchangeWorker.HttpClientName);
            var preview = await OneCExchangePreview.RunAsync(_repo, client, logger, HttpContext.RequestAborted);
            return View(preview);
        }

        [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AuthRoles.Admin)]
        public async System.Threading.Tasks.Task<IActionResult> PreviewOneCResync(
            OneCResyncFilter filter,
            [FromServices] System.Net.Http.IHttpClientFactory clients,
            [FromServices] Microsoft.Extensions.Configuration.IConfiguration configuration,
            [FromServices] Microsoft.Extensions.Logging.ILogger<SettingsController> logger)
        {
            if (!ModelState.IsValid || (!filter.Punches && !filter.Adjustments))
                return BadRequest(_localizer["OneCResyncSelect"].Value);
            if (_oneCExchangeCoordinator.IsRunning)
                return Conflict(_localizer["OneCSyncAlreadyRunning"].Value);
            using var client = clients.CreateClient(OneCExchangeWorker.HttpClientName);
            var service = new OneCExchangeService(_repo, client, OneCExchangeWorker.BuildOptions(_env, configuration), logger);
            try
            {
                var (counts, fingerprint) = await service.PreviewResyncAsync(filter, HttpContext.RequestAborted);
                return Json(new { counts.Employees, counts.Punches, counts.Adjustments, counts.Locked, counts.Skipped, fingerprint });
            }
            catch (Exception ex) when (!HttpContext.RequestAborted.IsCancellationRequested)
            {
                Microsoft.Extensions.Logging.LoggerExtensions.LogError(logger, ex, "1C ReSync preview failed");
                return BadRequest(_localizer["OneCResyncFailed"].Value);
            }
        }

        [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AuthRoles.Admin)]
        public IActionResult ConfirmOneCResync(OneCResyncFilter filter, string confirmation)
        {
            if (!_repo.GetAdministrationSettings().OneCExchangeEnabled)
                TempData["Error"] = _localizer["OneCExchangeDisabledCannotSync"].Value;
            else if (!ModelState.IsValid || string.IsNullOrWhiteSpace(confirmation) || (!filter.Punches && !filter.Adjustments))
                TempData["Error"] = _localizer["OneCResyncSelect"].Value;
            else if (!_oneCExchangeCoordinator.QueueResync(filter, User.Identity?.Name ?? "Admin", confirmation))
                TempData["Error"] = _localizer["OneCSyncAlreadyRunning"].Value;
            else
                TempData["Success"] = _localizer["OneCResyncQueued"].Value;
            return RedirectToAction(nameof(Index), new { activeTab = "onec" });
        }

        [HttpGet, Authorize(Roles = AuthRoles.Admin)]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult ClosedAttendance(string month)
        {
            var status = _repo.GetOneCSyncStatus();
            var check = status.AttendanceCheck;
            if (check == null || check.Failed || check.From != status.StartDate?.Date ||
                check.Through > status.LockDate?.Date || !status.LockDate.HasValue ||
                !DateTime.TryParseExact(month, "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var first) || !check.MonthlyCounts.ContainsKey(month))
                return NotFound();
            return View(new ClosedAttendanceReview(_repo).ReadMonth(check, first, OneCExchangeService.TbilisiNow));
        }

        [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AuthRoles.Admin)]
        public IActionResult SaveSmartNotifications(SmartSettings input)
        {
            var target = RedirectToAction(nameof(Index), new { activeTab = "communications" });
            var settings = _repo.GetAdministrationSettings();
            var allowedChats = KioskTelegramSender.GetChatIds(settings).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var allowedPeople = _repo.GetEmployees().Where(e => e.IsActive && !string.IsNullOrWhiteSpace(e.Email))
                .Select(e => e.Id).ToHashSet();
            if (!ModelState.IsValid || input.SendHour is < 0 or > 23 || input.ReminderDay is < 1 or > 31 ||
                !input.Rules.Select(r => r.Kind).SequenceEqual(SmartSettings.Kinds))
                return BadRequest();
            foreach (var rule in input.Rules)
            {
                rule.EmployeeIds = rule.EmployeeIds.Where(allowedPeople.Contains).Distinct().ToList();
                rule.ChatIds = rule.ChatIds.Where(allowedChats.Contains).Distinct().ToList();
                if (rule.Enabled && ((rule.EmployeeIds.Count == 0 && rule.ChatIds.Count == 0) ||
                    (rule.EmployeeIds.Count > 0 && !KioskMailSender.MailSettingsAreUsable(settings)) ||
                    (rule.ChatIds.Count > 0 && !KioskTelegramSender.TelegramSettingsAreUsable(settings))))
                {
                    TempData["Error"] = _localizer["SmartMissing"].Value + " " + _localizer[rule.Kind].Value;
                    return target;
                }
            }
            input.Id = 1;
            _repo.SaveSmartSettings(input);
            TempData["Success"] = _localizer["CommunicationsSettingsSavedSuccessfully"].Value;
            return target;
        }

        private void FillOneCExchange(SettingsIndexViewModel vm)
        {
            vm.OneCSyncStatus = _repo.GetOneCSyncStatus();
            vm.OneCSyncRunning = _oneCExchangeCoordinator.IsRunning;

            var employees = _repo.GetEmployees().ToList();
            var namesById = employees.ToDictionary(e => e.Id, e => e.FullName);
            var namesByCode = employees
                .Where(e => !string.IsNullOrWhiteSpace(e.TimesheetNumber))
                .GroupBy(e => e.TimesheetNumber!.Trim())
                .ToDictionary(g => g.Key, g => g.First().FullName);

            vm.OneCRejectedPunches = _repo.GetOneCPunchSyncStates()
                .Where(s => !s.Accepted && !string.IsNullOrEmpty(s.Reason))
                .Select(s =>
                {
                    var payload = ReadPayload<OneCPunchPayload>(s.SentPayload);
                    return new OneCRejectionRow
                    {
                        Reference = s.Id.ToString(),
                        EmployeeName = payload != null && namesByCode.TryGetValue(payload.EmployeeCode, out var name) ? name : payload?.EmployeeCode ?? string.Empty,
                        Details = payload == null ? string.Empty : $"{payload.Time.Replace('T', ' ')} {payload.Type}",
                        Deleted = payload?.Deleted == true,
                        Reason = s.Reason!,
                        Message = s.Message,
                        SentAt = s.SentAt
                    };
                })
                .OrderByDescending(r => r.SentAt)
                .ToList();

            vm.OneCRejectedAdjustments = _repo.GetOneCAdjustmentSyncStates()
                .Where(s => !s.Accepted && !string.IsNullOrEmpty(s.Reason))
                .Select(s =>
                {
                    var payload = ReadPayload<OneCAdjustmentPayload>(s.SentPayload);
                    return new OneCRejectionRow
                    {
                        Reference = s.Date.ToString("dd.MM.yyyy"),
                        EmployeeName = namesById.TryGetValue(s.EmployeeId, out var name) ? name : payload?.EmployeeCode ?? string.Empty,
                        Details = payload == null ? string.Empty : $"+{payload.OvertimeHours} / -{payload.LateHours}",
                        Deleted = payload?.Deleted == true,
                        Reason = s.Reason!,
                        Message = s.Message,
                        SentAt = s.SentAt
                    };
                })
                .OrderByDescending(r => r.SentAt)
                .ToList();
        }

        private static T? ReadPayload<T>(string? json)
            where T : class
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;

            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<T>(json, OneCJson.Options);
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }

        private static bool IsHttpUrl(string? value)
        {
            return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
                   (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        [Authorize(Roles = AuthRoles.Admin + "," + AuthRoles.HR)]
        public IActionResult KioskNotificationHistory(int take = 200)
        {
            var safeTake = Math.Clamp(take, 50, 1000);
            var logs = _repo.GetKioskNotificationLogs(safeTake).ToList();
            ViewBag.Take = safeTake;
            return View(logs);
        }

        public IActionResult DownloadCertificate(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return NotFound();

            var safeFileName = Path.GetFileName(fileName);
            var extension = Path.GetExtension(safeFileName);
            if (!DownloadableCertificateExtensions.Contains(extension))
                return NotFound();

            var certificatePath = Path.Combine(GetCertificateFolder(), safeFileName);
            if (!System.IO.File.Exists(certificatePath))
                return NotFound();

            return PhysicalFile(certificatePath, "application/x-x509-ca-cert", safeFileName);
        }

        [Authorize(Roles = AuthRoles.Admin)]
        public IActionResult DownloadLatestBackup()
        {
            var backupFolder = Path.Combine(AppContext.BaseDirectory, "Punchdata", "Backup");
            if (!Directory.Exists(backupFolder))
                return NotFound();

            var latestBackup = Directory.GetFiles(backupFolder, "*.zip")
                .Select(path => new FileInfo(path))
                .OrderByDescending(file => file.LastWriteTime)
                .FirstOrDefault();

            if (latestBackup == null || !latestBackup.Exists)
                return NotFound();

            return PhysicalFile(latestBackup.FullName, "application/zip", latestBackup.Name);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AuthRoles.Admin)]
        public IActionResult BackupNow()
        {
            try
            {
                var now = DateTime.Now;
                _repo.CreateDatabaseBackupZip(now);
                var settings = _repo.GetAdministrationSettings();
                settings.LastDatabaseBackupRunAt = now;
                settings.LastDatabaseBackupTimeCheck = settings.DailyBackupTimeCheck;
                _repo.SaveAdministrationSettings(settings);
                TempData["Success"] = _localizer["BackupCreatedSuccessfully"].Value;
            }
            catch (Exception ex)
            {
                TempData["Error"] = $"{_localizer["BackupFailed"].Value} {ex.Message}";
            }

            return RedirectToAction(nameof(Index), new { activeTab = "systemhealth" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AuthRoles.Admin)]
        public IActionResult SaveAdministration(SettingsIndexViewModel model)
        {
            var settings = _repo.GetAdministrationSettings();
            ApplyAdministrationSettings(settings, model);

            _repo.SaveAdministrationSettings(settings);
            TempData["Success"] = _localizer["AdministrationSettingsSavedSuccessfully"].Value;
            return RedirectToAction(nameof(Index), new { activeTab = "administration" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AuthRoles.Admin)]
        public IActionResult SendTestKioskEmail(SettingsIndexViewModel model)
        {
            var settings = _repo.GetAdministrationSettings();
            ApplyCommunicationSettings(settings, model);
            _repo.SaveAdministrationSettings(settings);

            var recipients = KioskMailSender.GetRecipientEmails(_repo, settings);
            if (!KioskMailSender.MailSettingsAreUsable(settings) || recipients.Length == 0)
            {
                var message = _localizer["MailSettingsIncomplete"].Value;
                AddKioskTestMailLog(settings, recipients, false, message);
                TempData["Error"] = message;
                return RedirectToAction(nameof(Index), new { activeTab = "communications" });
            }

            try
            {
                KioskMailSender.SendTestEmail(settings, recipients);
                AddKioskTestMailLog(settings, recipients, true, string.Empty);
                TempData["Success"] = _localizer["TestEmailSentSuccessfully"].Value;
            }
            catch (Exception ex)
            {
                AddKioskTestMailLog(settings, recipients, false, ex.Message);
                TempData["Error"] = $"{_localizer["TestEmailFailed"].Value} {ex.Message}";
            }

            return RedirectToAction(nameof(Index), new { activeTab = "communications" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AuthRoles.Admin)]
        public IActionResult SendTestKioskEmailToEmployee(SettingsIndexViewModel model, int employeeId)
        {
            var settings = _repo.GetAdministrationSettings();
            ApplyCommunicationSettings(settings, model);
            _repo.SaveAdministrationSettings(settings);

            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == employeeId);
            var recipient = employee?.Email?.Trim();
            if (employee == null || string.IsNullOrWhiteSpace(recipient) || !KioskMailSender.MailSettingsAreUsable(settings))
            {
                var message = _localizer["MailSettingsIncomplete"].Value;
                AddKioskTestNotificationLog(employee?.FullName ?? "Mail settings", "TestEmail", string.IsNullOrWhiteSpace(recipient) ? Array.Empty<string>() : new[] { recipient }, false, message);
                TempData["Error"] = message;
                return RedirectToAction(nameof(Index), new { activeTab = "communications" });
            }

            try
            {
                KioskMailSender.SendTestEmail(settings, new[] { recipient });
                AddKioskTestNotificationLog(employee.FullName, "TestEmail", new[] { recipient }, true, string.Empty);
                TempData["Success"] = _localizer["TestEmailSentSuccessfully"].Value;
            }
            catch (Exception ex)
            {
                AddKioskTestNotificationLog(employee.FullName, "TestEmail", new[] { recipient }, false, ex.Message);
                TempData["Error"] = $"{_localizer["TestEmailFailed"].Value} {ex.Message}";
            }

            return RedirectToAction(nameof(Index), new { activeTab = "communications" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AuthRoles.Admin)]
        public IActionResult SaveCommunications(SettingsIndexViewModel model)
        {
            var settings = _repo.GetAdministrationSettings();
            ApplyCommunicationSettings(settings, model);

            _repo.SaveAdministrationSettings(settings);
            TempData["Success"] = _localizer["CommunicationsSettingsSavedSuccessfully"].Value;
            return RedirectToAction(nameof(Index), new { activeTab = "communications" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AuthRoles.Admin)]
        public async System.Threading.Tasks.Task<IActionResult> SendTestTelegram(SettingsIndexViewModel model)
        {
            var settings = _repo.GetAdministrationSettings();
            ApplyCommunicationSettings(settings, model);
            _repo.SaveAdministrationSettings(settings);

            var chatIds = KioskTelegramSender.GetChatIds(settings);
            if (!KioskTelegramSender.TelegramSettingsAreUsable(settings))
            {
                var message = _localizer["TelegramSettingsIncomplete"].Value;
                AddKioskTestNotificationLog("Telegram settings", "TestTelegram", chatIds, false, message);
                TempData["Error"] = message;
                return RedirectToAction(nameof(Index), new { activeTab = "communications" });
            }

            try
            {
                await KioskTelegramSender.SendTestMessageAsync(settings);
                AddKioskTestNotificationLog("Telegram settings", "TestTelegram", chatIds, true, string.Empty);
                TempData["Success"] = _localizer["TestTelegramSentSuccessfully"].Value;
            }
            catch (Exception ex)
            {
                AddKioskTestNotificationLog("Telegram settings", "TestTelegram", chatIds, false, ex.Message);
                TempData["Error"] = $"{_localizer["TestTelegramFailed"].Value} {ex.Message}";
            }

            return RedirectToAction(nameof(Index), new { activeTab = "communications" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AuthRoles.Admin)]
        public async System.Threading.Tasks.Task<IActionResult> SendTestTelegramToChat(SettingsIndexViewModel model, string telegramChatId)
        {
            var settings = _repo.GetAdministrationSettings();
            ApplyCommunicationSettings(settings, model);
            _repo.SaveAdministrationSettings(settings);

            var chatId = telegramChatId?.Trim();
            if (string.IsNullOrWhiteSpace(chatId) || string.IsNullOrWhiteSpace(settings.TelegramBotToken))
            {
                var message = _localizer["TelegramSettingsIncomplete"].Value;
                AddKioskTestNotificationLog("Telegram settings", "TestTelegram", string.IsNullOrWhiteSpace(chatId) ? Array.Empty<string>() : new[] { chatId }, false, message);
                TempData["Error"] = message;
                return RedirectToAction(nameof(Index), new { activeTab = "communications" });
            }

            try
            {
                await KioskTelegramSender.SendMessageToChatAsync(settings, chatId, "This is a test Telegram notification from PunchServer.");
                AddKioskTestNotificationLog("Telegram settings", "TestTelegram", new[] { chatId }, true, string.Empty);
                TempData["Success"] = _localizer["TestTelegramSentSuccessfully"].Value;
            }
            catch (Exception ex)
            {
                AddKioskTestNotificationLog("Telegram settings", "TestTelegram", new[] { chatId }, false, ex.Message);
                TempData["Error"] = $"{_localizer["TestTelegramFailed"].Value} {ex.Message}";
            }

            return RedirectToAction(nameof(Index), new { activeTab = "communications" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AuthRoles.Admin)]
        public IActionResult RemoveTelegramChat(SettingsIndexViewModel model, string telegramChatId)
        {
            var settings = _repo.GetAdministrationSettings();
            ApplyCommunicationSettings(settings, model);
            var chatId = telegramChatId?.Trim();
            if (!string.IsNullOrWhiteSpace(chatId))
            {
                settings.TelegramChatIds = string.Join(Environment.NewLine,
                    KioskTelegramSender.GetChatIds(settings)
                        .Where(id => !string.Equals(id, chatId, StringComparison.OrdinalIgnoreCase)));
                _repo.SaveAdministrationSettings(settings);
            }

            TempData["Success"] = _localizer["CommunicationsSettingsSavedSuccessfully"].Value;
            return RedirectToAction(nameof(Index), new { activeTab = "communications" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AuthRoles.Admin)]
        public IActionResult ApproveTelegramChats(SettingsIndexViewModel model, string[] telegramChatIdsToApprove)
        {
            var settings = _repo.GetAdministrationSettings();
            ApplyCommunicationSettings(settings, model);

            var selectedChatIds = (telegramChatIdsToApprove ?? Array.Empty<string>())
                .Select(id => id?.Trim())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (selectedChatIds.Count == 0)
            {
                TempData["Error"] = _localizer["SelectTelegramChatRequests"].Value;
                return RedirectToAction(nameof(Index), new { activeTab = "communications" });
            }

            var chatIds = KioskTelegramSender.GetChatIds(settings).ToList();
            foreach (var chatId in selectedChatIds)
            {
                if (!chatIds.Contains(chatId, StringComparer.OrdinalIgnoreCase))
                    chatIds.Add(chatId);

                var request = _repo.GetTelegramChatRequestByChatId(chatId);
                if (request != null)
                {
                    request.IsApproved = true;
                    request.ApprovedAtUtc ??= DateTime.UtcNow;
                    _repo.UpsertTelegramChatRequest(request);
                }
            }

            settings.TelegramChatIds = string.Join(Environment.NewLine, chatIds);
            _repo.SaveAdministrationSettings(settings);
            TempData["Success"] = string.Format(_localizer["TelegramChatRequestsApproved"].Value, selectedChatIds.Count);
            return RedirectToAction(nameof(Index), new { activeTab = "communications" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AuthRoles.Admin + "," + AuthRoles.HR)]
        public IActionResult SaveKiosk(SettingsIndexViewModel model, IFormFile? kioskIdleNoteImage)
        {
            var settings = _repo.GetAdministrationSettings();
            SaveKioskDeviceNames(model.KioskDeviceNames);

            settings.KioskIdleNote = model.AdministrationSettings.KioskIdleNote;
            settings.KioskIdleSubText = model.AdministrationSettings.KioskIdleSubText;
            settings.KioskBackgroundColor = NormalizeColor(model.AdministrationSettings.KioskBackgroundColor, "#1c1c1c");
            settings.KioskTextColor = NormalizeColor(model.AdministrationSettings.KioskTextColor, "#ffffff");
            settings.KioskSubTextColor = NormalizeColor(model.AdministrationSettings.KioskSubTextColor, "#c1c1c1");
            settings.KioskIdleNoteFontFamily = NormalizeFontFamily(model.AdministrationSettings.KioskIdleNoteFontFamily);
            settings.KioskIdleNoteFontSize = NormalizeFontSize(model.AdministrationSettings.KioskIdleNoteFontSize, 34);
            settings.KioskIdleNoteTextStyle = NormalizeTextStyle(model.AdministrationSettings.KioskIdleNoteTextStyle);
            settings.KioskIdleSubTextFontFamily = NormalizeFontFamily(model.AdministrationSettings.KioskIdleSubTextFontFamily);
            settings.KioskIdleSubTextFontSize = NormalizeFontSize(model.AdministrationSettings.KioskIdleSubTextFontSize, 14);
            settings.KioskIdleSubTextTextStyle = NormalizeTextStyle(model.AdministrationSettings.KioskIdleSubTextTextStyle);

            if (kioskIdleNoteImage != null && kioskIdleNoteImage.Length > 0)
                settings.KioskIdleNoteImageUrl = SaveKioskImage(kioskIdleNoteImage);

            _repo.SaveAdministrationSettings(settings);
            CleanupKioskImages();
            TempData["Success"] = _localizer["KioskSettingsSavedSuccessfully"].Value;
            return RedirectToAction(nameof(Index), new { activeTab = "kiosk" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AuthRoles.Admin + "," + AuthRoles.HR)]
        public IActionResult SaveEmployeeNote(int employeeId, string? kioskNote, DateTime? kioskNoteValidFrom, DateTime? kioskNoteValidTo, string? noteSearch, string? noteStatus)
        {
            var employee = _repo.GetEmployees().FirstOrDefault(e => e.Id == employeeId);
            if (employee == null)
                return NotFound();

            if (string.IsNullOrWhiteSpace(kioskNote))
            {
                TempData["Error"] = _localizer["EmployeeNoteRequired"].Value;
                return RedirectToAction(nameof(Index), new { activeTab = "note", noteSearch, noteStatus });
            }

            if (!kioskNoteValidFrom.HasValue || !kioskNoteValidTo.HasValue)
            {
                TempData["Error"] = _localizer["NoteValidDatesRequired"].Value;
                return RedirectToAction(nameof(Index), new { activeTab = "note", noteSearch, noteStatus });
            }

            employee.KioskNote = kioskNote;
            employee.KioskNoteValidFrom = kioskNoteValidFrom;
            employee.KioskNoteValidTo = kioskNoteValidTo;
            _repo.UpdateEmployee(employee);

            TempData["Success"] = _localizer["EmployeeNoteSavedSuccessfully"].Value;
            return RedirectToAction(nameof(Index), new { activeTab = "note", noteSearch, noteStatus });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AuthRoles.Admin + "," + AuthRoles.HR)]
        public IActionResult SaveEmployeeNotes(int[] employeeIds, string? kioskNote, DateTime? kioskNoteValidFrom, DateTime? kioskNoteValidTo, string? noteSearch, string? noteStatus)
        {
            if (employeeIds == null || employeeIds.Length == 0)
            {
                TempData["Error"] = _localizer["SelectEmployees"].Value;
                return RedirectToAction(nameof(Index), new { activeTab = "note", noteSearch, noteStatus });
            }

            if (string.IsNullOrWhiteSpace(kioskNote))
            {
                TempData["Error"] = _localizer["EmployeeNoteRequired"].Value;
                return RedirectToAction(nameof(Index), new { activeTab = "note", noteSearch, noteStatus });
            }

            if (!kioskNoteValidFrom.HasValue || !kioskNoteValidTo.HasValue)
            {
                TempData["Error"] = _localizer["NoteValidDatesRequired"].Value;
                return RedirectToAction(nameof(Index), new { activeTab = "note", noteSearch, noteStatus });
            }

            var selectedIds = employeeIds.Distinct().ToHashSet();
            var employees = _repo.GetEmployees()
                .Where(e => selectedIds.Contains(e.Id))
                .ToList();

            foreach (var employee in employees)
            {
                employee.KioskNote = kioskNote;
                employee.KioskNoteValidFrom = kioskNoteValidFrom;
                employee.KioskNoteValidTo = kioskNoteValidTo;
                _repo.UpdateEmployee(employee);
            }

            TempData["Success"] = string.Format(_localizer["EmployeeNotesSavedSuccessfully"].Value, employees.Count);
            return RedirectToAction(nameof(Index), new { activeTab = "note", noteSearch, noteStatus });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = AuthRoles.Admin + "," + AuthRoles.HR)]
        public IActionResult RemoveKioskImage()
        {
            var settings = _repo.GetAdministrationSettings();
            settings.KioskIdleNoteImageUrl = null;
            _repo.SaveAdministrationSettings(settings);
            CleanupKioskImages();

            TempData["Success"] = _localizer["KioskImageRemovedSuccessfully"].Value;
            return RedirectToAction(nameof(Index), new { activeTab = "kiosk" });
        }

        private List<Employee> BuildNoteEmployees(string? noteSearch, string noteStatus)
        {
            var today = DateTime.Today;
            var employees = _repo.GetEmployees().AsEnumerable();

            if (!string.IsNullOrWhiteSpace(noteSearch))
            {
                employees = employees.Where(e =>
                    e.FullName.Contains(noteSearch, StringComparison.OrdinalIgnoreCase) ||
                    e.PersonalId.Contains(noteSearch, StringComparison.OrdinalIgnoreCase));
            }

            employees = noteStatus switch
            {
                "active" => employees.Where(e => HasNote(e) &&
                    (!e.KioskNoteValidFrom.HasValue || e.KioskNoteValidFrom.Value.Date <= today) &&
                    (!e.KioskNoteValidTo.HasValue || e.KioskNoteValidTo.Value.Date >= today)),
                "future" => employees.Where(e => HasNote(e) && e.KioskNoteValidFrom.HasValue && e.KioskNoteValidFrom.Value.Date > today),
                "expired" => employees.Where(e => HasNote(e) && e.KioskNoteValidTo.HasValue && e.KioskNoteValidTo.Value.Date < today),
                "empty" => employees.Where(e => !HasNote(e)),
                _ => employees
            };

            return employees.OrderBy(e => e.FullName).ToList();
        }

        private void ApplyAdministrationSettings(AdministrationSettings settings, SettingsIndexViewModel model)
        {
            settings.AutoPunchOutEnabled = model.AdministrationSettings.AutoPunchOutEnabled;
            settings.AutoPunchOutTimeCheck = model.AdministrationSettings.AutoPunchOutEnabled
                ? model.AdministrationSettings.AutoPunchOutTimeCheck
                : null;
            settings.DailyBackupTimeCheck = model.AdministrationSettings.DailyBackupTimeCheck;
            settings.CalendarPunchGraceMinutes = model.AdministrationSettings.CalendarPunchGraceMinutes > 0
                ? model.AdministrationSettings.CalendarPunchGraceMinutes
                : 15;
            settings.MissingInLookbackMinutes = model.AdministrationSettings.MissingInLookbackMinutes > 0
                ? model.AdministrationSettings.MissingInLookbackMinutes
                : 120;
            settings.HidePunchImages = model.AdministrationSettings.HidePunchImages;
            settings.HideProfilePictures = model.AdministrationSettings.HideProfilePictures;
            settings.EmployeeValidationTaxPayerPublicInfoEnabled = model.AdministrationSettings.EmployeeValidationTaxPayerPublicInfoEnabled;
            settings.EmployeeValidationWaybillEnabled = model.AdministrationSettings.EmployeeValidationWaybillEnabled;
            settings.EmployeeValidationWaybillServiceUser = model.AdministrationSettings.EmployeeValidationWaybillServiceUser;
            if (!string.IsNullOrWhiteSpace(model.AdministrationSettings.EmployeeValidationWaybillServicePassword))
                settings.EmployeeValidationWaybillServicePassword = model.AdministrationSettings.EmployeeValidationWaybillServicePassword;
        }

        private void ApplyCommunicationSettings(AdministrationSettings settings, SettingsIndexViewModel model)
        {
            settings.KioskOfflineMailNotificationEnabled = model.AdministrationSettings.KioskOfflineMailNotificationEnabled;
            settings.KioskOfflineThresholdMinutes = model.AdministrationSettings.KioskOfflineThresholdMinutes > 0
                ? model.AdministrationSettings.KioskOfflineThresholdMinutes
                : 5;
            settings.SystemAlertEmailNotificationEnabled = model.AdministrationSettings.SystemAlertEmailNotificationEnabled;
            settings.SystemAlertTelegramNotificationEnabled = model.AdministrationSettings.SystemAlertTelegramNotificationEnabled;
            settings.BackupOverdueNotificationEnabled = model.AdministrationSettings.BackupOverdueNotificationEnabled;
            settings.DiskLowNotificationEnabled = model.AdministrationSettings.DiskLowNotificationEnabled;
            settings.DiskLowThresholdGb = model.AdministrationSettings.DiskLowThresholdGb > 0
                ? model.AdministrationSettings.DiskLowThresholdGb
                : 10;
            settings.SystemAlertRepeatHours = model.AdministrationSettings.SystemAlertRepeatHours > 0
                ? model.AdministrationSettings.SystemAlertRepeatHours
                : 6;
            settings.KioskOfflineNotificationRecipientEmployeeIds = string.Join(",", model.KioskOfflineNotificationRecipientEmployeeIds.Distinct());
            settings.SmtpHost = model.AdministrationSettings.SmtpHost;
            settings.SmtpPort = model.AdministrationSettings.SmtpPort > 0 ? model.AdministrationSettings.SmtpPort : 587;
            settings.SmtpEnableSsl = model.AdministrationSettings.SmtpEnableSsl;
            settings.SmtpUsername = model.AdministrationSettings.SmtpUsername;
            if (!string.IsNullOrWhiteSpace(model.AdministrationSettings.SmtpPassword))
                settings.SmtpPassword = model.AdministrationSettings.SmtpPassword;
            settings.SmtpFromEmail = model.AdministrationSettings.SmtpFromEmail;
            settings.SmtpFromName = model.AdministrationSettings.SmtpFromName;
            settings.KioskOfflineTelegramNotificationEnabled = model.AdministrationSettings.KioskOfflineTelegramNotificationEnabled;
            settings.TelegramBotCommandsEnabled = model.AdministrationSettings.TelegramBotCommandsEnabled;
            if (!string.IsNullOrWhiteSpace(model.AdministrationSettings.TelegramBotToken))
                settings.TelegramBotToken = model.AdministrationSettings.TelegramBotToken;
            settings.TelegramChatIds = model.AdministrationSettings.TelegramChatIds;
        }

        private List<TelegramChatRequest> SyncTelegramChatRequestApprovalState(AdministrationSettings settings)
        {
            var approvedChatIds = KioskTelegramSender.GetChatIds(settings).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var requests = _repo.GetTelegramChatRequests().ToList();

            foreach (var request in requests)
            {
                var shouldBeApproved = approvedChatIds.Contains(request.ChatId);
                if (request.IsApproved == shouldBeApproved)
                    continue;

                request.IsApproved = shouldBeApproved;
                request.ApprovedAtUtc = shouldBeApproved ? DateTime.UtcNow : null;
                _repo.UpsertTelegramChatRequest(request);
            }

            return _repo.GetTelegramChatRequests().ToList();
        }

        private void SaveKioskDeviceNames(IEnumerable<KioskDeviceNameInput>? deviceNames)
        {
            if (deviceNames == null)
                return;

            foreach (var input in deviceNames)
            {
                if (string.IsNullOrWhiteSpace(input.DeviceId))
                    continue;

                var device = _repo.GetKioskDeviceByDeviceId(input.DeviceId);
                if (device == null)
                    continue;

                var displayName = input.DisplayName?.Trim();
                device.DisplayNameOverride = string.IsNullOrWhiteSpace(displayName) ||
                                             string.Equals(displayName, device.DeviceName, StringComparison.Ordinal)
                    ? null
                    : displayName;
                device.IsActive = input.IsActive;
                _repo.UpsertKioskDevice(device);
            }
        }

        private void AddKioskTestMailLog(AdministrationSettings settings, string[] recipients, bool success, string error)
        {
            AddKioskTestNotificationLog(
                "Mail settings",
                "TestEmail",
                recipients.Length == 0
                    ? new[] { settings.KioskOfflineNotificationRecipientEmployeeIds ?? string.Empty }
                    : recipients,
                success,
                error);
        }

        private void AddKioskTestNotificationLog(string deviceName, string eventType, string[] recipients, bool success, string error)
        {
            _repo.AddKioskNotificationLog(new KioskNotificationLog
            {
                TimestampUtc = DateTime.UtcNow,
                DeviceName = deviceName,
                EventType = eventType,
                Recipients = string.Join(", ", recipients.Where(r => !string.IsNullOrWhiteSpace(r))),
                Success = success,
                Error = error ?? string.Empty
            });
        }

        private SystemHealthViewModel BuildSystemHealth(AdministrationSettings settings, List<KioskDevice> kioskDevices)
        {
            var nowLocal = DateTime.Now;
            var nowUtc = DateTime.UtcNow;
            var online = 0;
            var delayed = 0;
            var offline = 0;

            foreach (var device in kioskDevices.Where(d => d.IsActive))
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

            var punchDataFolder = Path.Combine(AppContext.BaseDirectory, "Punchdata");
            var backupFolder = Path.Combine(punchDataFolder, "Backup");
            var latestBackup = Directory.Exists(backupFolder)
                ? Directory.GetFiles(backupFolder, "*.zip")
                    .Select(path => new FileInfo(path))
                    .OrderByDescending(file => file.LastWriteTime)
                    .FirstOrDefault()
                : null;

            var drive = new DriveInfo(Path.GetPathRoot(_env.ContentRootPath) ?? _env.ContentRootPath);
            var recipients = KioskMailSender.GetRecipientEmails(_repo, settings);
            var serverUptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
            var allStarts = _repo.GetAppStartupLogs(int.MaxValue).ToList();
            var startupLogs = allStarts.Take(10).ToList();
            var hasCurrentStartupLog = startupLogs.Any(log =>
                Math.Abs((log.StartedAt - _runtimeInfo.AppStartedAt).TotalSeconds) < 2 &&
                string.Equals(log.MachineName, Environment.MachineName, StringComparison.OrdinalIgnoreCase));
            var startupLogsForDisplay = hasCurrentStartupLog
                ? startupLogs
                : new[]
                    {
                        new AppStartupLog
                        {
                            StartedAt = _runtimeInfo.AppStartedAt,
                            ServerStartedAt = _runtimeInfo.ServerStartedAt,
                            MachineName = Environment.MachineName,
                            EnvironmentName = _env.EnvironmentName,
                            BaseDirectory = AppContext.BaseDirectory
                        }
                    }
                    .Concat(startupLogs)
                    .Take(10)
                    .ToList();
            var startupLogCount = _repo.GetAppStartupLogCount() + (hasCurrentStartupLog ? 0 : 1);

            return new SystemHealthViewModel
            {
                AppStartedAt = _runtimeInfo.AppStartedAt,
                Uptime = nowLocal - _runtimeInfo.AppStartedAt,
                PreviousAppStartedAt = startupLogsForDisplay.Skip(1).FirstOrDefault()?.StartedAt,
                AppRestartCount = Math.Max(0, startupLogCount - 1),
                RecentAppStartups = startupLogsForDisplay,
                Releases = AppRelease.History(allStarts),
                ServerStartedAt = _runtimeInfo.ServerStartedAt,
                ServerUptime = serverUptime,
                EnvironmentName = _env.EnvironmentName,
                ContentRootPath = _env.ContentRootPath,
                BaseDirectory = AppContext.BaseDirectory,
                CurrentRequestIsHttps = Request.IsHttps,
                MailConfigured = KioskMailSender.MailSettingsAreUsable(settings) && recipients.Length > 0,
                MailRecipientCount = recipients.Length,
                MailHost = settings.SmtpHost ?? string.Empty,
                KioskOnlineCount = online,
                KioskDelayedCount = delayed,
                KioskOfflineCount = offline,
                KioskInactiveCount = kioskDevices.Count(d => !d.IsActive),
                LatestKioskHeartbeatAt = kioskDevices.Any()
                    ? kioskDevices.Max(d => d.LastSeenAtUtc.Kind == DateTimeKind.Utc ? d.LastSeenAtUtc.ToLocalTime() : d.LastSeenAtUtc)
                    : null,
                LastBackupAt = settings.LastDatabaseBackupRunAt,
                LastBackupStatus = latestBackup == null ? "Missing" : "HealthOk",
                LatestBackupFileName = latestBackup?.Name,
                Files = new List<SystemHealthFileItem>
                {
                    BuildFileItem("Punchdata.db", Path.Combine(punchDataFolder, "Punchdata.db")),
                    BuildFileItem("Punchdata-log.db", Path.Combine(punchDataFolder, "Punchdata-log.db")),
                    BuildFileItem("Auth.db", Path.Combine(punchDataFolder, "Auth.db")),
                    BuildFileItem("Latest backup", latestBackup?.FullName)
                },
                Disks = new List<SystemHealthDiskItem>
                {
                    new()
                    {
                        Name = drive.Name,
                        TotalBytes = drive.TotalSize,
                        FreeBytes = drive.AvailableFreeSpace
                    }
                }
            };
        }

        private static SystemHealthFileItem BuildFileItem(string name, string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path))
            {
                return new SystemHealthFileItem
                {
                    Name = name,
                    Path = path ?? string.Empty,
                    Exists = false
                };
            }

            var file = new FileInfo(path);
            return new SystemHealthFileItem
            {
                Name = name,
                Path = file.FullName,
                Exists = true,
                SizeBytes = file.Length,
                LastWriteTime = file.LastWriteTime
            };
        }

        private string GetCertificateFolder()
        {
            return Path.Combine(_env.ContentRootPath, "certificate");
        }

        private List<string> GetCertificateFiles()
        {
            var folder = GetCertificateFolder();
            if (!Directory.Exists(folder))
                return new List<string>();

            return Directory.GetFiles(folder)
                .Select(Path.GetFileName)
                .Where(fileName => !string.IsNullOrWhiteSpace(fileName)
                    && DownloadableCertificateExtensions.Contains(Path.GetExtension(fileName)))
                .Select(fileName => fileName!)
                .OrderBy(fileName => fileName)
                .ToList();
        }

        private static bool HasNote(Employee employee)
        {
            return !string.IsNullOrWhiteSpace(employee.KioskNote);
        }

        private static string NormalizeNoteStatus(string? noteStatus)
        {
            return noteStatus is "active" or "future" or "expired" or "empty"
                ? noteStatus
                : "all";
        }

        private static string NormalizeColor(string? value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
                return fallback;

            var color = value.Trim();
            if (color.Length != 7 || color[0] != '#')
                return fallback;

            for (var i = 1; i < color.Length; i++)
            {
                if (!Uri.IsHexDigit(color[i]))
                    return fallback;
            }

            return color.ToLowerInvariant();
        }

        private static string NormalizeFontFamily(string? value)
        {
            return value is "Default" or "Arial" or "Segoe UI" or "Tahoma" or "Verdana" or "Georgia" or "Times New Roman" or "Courier New"
                ? value
                : "Default";
        }

        private static int NormalizeFontSize(int value, int fallback)
        {
            return value >= 8 && value <= 160 ? value : fallback;
        }

        private static string NormalizeTextStyle(string? value)
        {
            return value switch
            {
                "None" or "Bold" or "Italic" or "Bold,Italic" => value,
                "normal" => "None",
                "bold" => "Bold",
                "italic" => "Italic",
                "boldItalic" => "Bold,Italic",
                _ => "None"
            };
        }

        private static List<int> ParseIdList(string? value)
        {
            return (value ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(item => int.TryParse(item, out var id) ? id : (int?)null)
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .Distinct()
                .ToList();
        }

        private string SaveKioskImage(IFormFile image)
        {
            var extension = Path.GetExtension(image.FileName);
            var safeExtension = string.IsNullOrWhiteSpace(extension) ? ".jpg" : extension.ToLowerInvariant();
            var fileName = $"kiosk_idle_{DateTime.Now:yyyyMMdd_HHmmssfff}{safeExtension}";
            var folder = Path.Combine(_env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot"), "kiosk_images");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, fileName);

            using var stream = new FileStream(path, FileMode.Create);
            image.CopyTo(stream);

            return $"/kiosk_images/{fileName}";
        }

        private void CleanupKioskImages()
        {
            var folder = Path.Combine(_env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot"), "kiosk_images");
            if (!Directory.Exists(folder))
                return;

            var activeImageUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddKioskImage(activeImageUrls, _repo.GetAdministrationSettings().KioskIdleNoteImageUrl);

            // Disabled notes still own their images and may be enabled later.
            foreach (var holiday in _repo.GetHolidays())
                AddKioskImage(activeImageUrls, holiday.KioskIdleNoteImageUrl);

            foreach (var file in Directory.GetFiles(folder))
            {
                var url = "/kiosk_images/" + Path.GetFileName(file);
                if (!activeImageUrls.Contains(url))
                    System.IO.File.Delete(file);
            }
        }

        private static void AddKioskImage(HashSet<string> imageUrls, string? imageUrl)
        {
            if (!string.IsNullOrWhiteSpace(imageUrl) && imageUrl.StartsWith("/kiosk_images/", StringComparison.OrdinalIgnoreCase))
                imageUrls.Add(imageUrl);
        }

        [Authorize(Roles = AuthRoles.Admin + "," + AuthRoles.HR)]
        public IActionResult AutoPunchOutRuns(int? employeeId, DateTime? fromDate, DateTime? toDate)
        {
            var today = DateTime.Today;
            var defaultFrom = today.AddDays(-6).Date;
            var defaultTo = today.Date;

            var filterFrom = (fromDate ?? defaultFrom).Date;
            var filterTo = (toDate ?? defaultTo).Date;

            var runs = _repo.GetAutoPunchOutRunLogs(200)
                .Where(r => r.StartedAt.Date >= filterFrom && r.StartedAt.Date <= filterTo)
                .Where(r => !employeeId.HasValue || r.AddedPunches.Any(p => p.EmployeeId == employeeId.Value))
                .ToList();

            ViewBag.AutoPunchOutEmployees = _repo.GetEmployees().OrderBy(e => e.FullName).ToList();
            ViewBag.SelectedEmployeeId = employeeId;
            ViewBag.FilterFrom = filterFrom;
            ViewBag.FilterTo = filterTo;

            return View(runs);
        }
    }
}
