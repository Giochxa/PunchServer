using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services
{
    public class OneCExchangeOptions
    {
        // Folder holding punch photos (wwwroot/punch_images).
        public string PunchImagesFolder { get; set; } = string.Empty;

        // Used for photoUrl when the "photo link address" setting is empty, e.g. http://MACHINE:5067.
        public string DefaultPhotoBaseUrl { get; set; } = string.Empty;

        public int BatchSize { get; set; } = 200;

        // Punch batches carrying photos are kept smaller so one request stays a few megabytes.
        public int PhotoBatchSize { get; set; } = 50;
    }

    public class OneCSyncRunResult
    {
        public bool Succeeded { get; set; }
        public string Summary { get; set; } = string.Empty;
        public string? Error { get; set; }

        // Employees created, changed or deactivated in this run: their logins are synced afterwards.
        public HashSet<int> ChangedEmployeeIds { get; } = new();
    }

    public class OneCExchangeException : Exception
    {
        public OneCExchangeException(string message)
            : base(message)
        {
        }
    }

    // One run of the 1C exchange (docs/1c-exchange.md): pull reference data from 1C, push punches and adjustments.
    public partial class OneCExchangeService
    {
        public const string NewHolidayName = "უქმე დღე"; // "უქმე დღე"
        private const string DeletedMarker = "deleted";

        private readonly IRepository _repo;
        private readonly HttpClient _http;
        private readonly OneCExchangeOptions _options;
        private readonly ILogger _logger;

        public OneCExchangeService(IRepository repo, HttpClient http, OneCExchangeOptions options, ILogger logger)
        {
            _repo = repo;
            _http = http;
            _options = options;
            _logger = logger;
        }

        public Task<OneCSyncRunResult> RunAsync(CancellationToken cancellationToken) =>
            RunAsync(preview: false, cancellationToken);

        internal async Task<OneCSyncRunResult> RunAsync(bool preview, CancellationToken cancellationToken)
        {
            var result = new OneCSyncRunResult();
            var status = _repo.GetOneCSyncStatus();
            status.LastRunStartedAt = DateTime.Now;
            _repo.SaveOneCSyncStatus(status);

            var settings = _repo.GetAdministrationSettings();
            var summary = new List<string>();
            var issues = new List<string>();

            try
            {
                if (string.IsNullOrWhiteSpace(settings.OneCBaseUrl))
                    throw new OneCExchangeException("The 1C base URL is not set.");

                var baseUrl = settings.OneCBaseUrl.Trim().TrimEnd('/') + "/";

                var remote = await GetAsync<OneCRemoteSettings>(baseUrl, "settings", cancellationToken);
                status.StartDate = OneCTime.ParseDate(remote.StartDate);
                var lockDate = OneCTime.ParseDate(remote.LockDate);
                if (!string.IsNullOrWhiteSpace(remote.LockDate) && !lockDate.HasValue)
                    throw new OneCExchangeException("1C returned an invalid payroll lock date.");
                status.LockDate = lockDate;
                status.SyncFrom = OneCTime.ParseDate(remote.SyncFrom);
                status.SyncTo = OneCTime.ParseDate(remote.SyncTo);
                status.LoadPhotos = remote.LoadPhotos == true;
                _repo.SaveOneCSyncStatus(status);

                if (remote.Enabled != true || !status.StartDate.HasValue)
                {
                    result.Succeeded = true;
                    result.Summary = "1C reports that the exchange is disabled (no start date). Nothing was synchronised.";
                    return result;
                }

                var organisations = await GetAsync<OneCOrganizationsResponse>(baseUrl, "organizations", cancellationToken);
                var organisationIds = SyncOrganisations(organisations.Organizations ?? new(), summary);

                var employees = await GetAsync<OneCEmployeesResponse>(baseUrl, "employees", cancellationToken);
                status.EmployeeProblems = (employees.Problems ?? new())
                    .Select(p => new OneCEmployeeProblem
                    {
                        Code = (p.Code ?? string.Empty).Trim(),
                        FullName = p.FullName,
                        PersonalId = p.PersonalId,
                        Reason = p.Reason ?? string.Empty
                    })
                    .ToList();
                var syncedEmployees = SyncEmployees(employees, organisationIds, result.ChangedEmployeeIds, summary, issues);

                var templates = await GetAsync<OneCScheduleTemplatesResponse>(baseUrl, "schedule-templates", cancellationToken);
                var templatesByCode = SyncScheduleTemplates(templates.Templates ?? new(), summary);

                var schedules = await GetAsync<OneCSchedulesResponse>(baseUrl, "schedules", cancellationToken);
                ReplaceSchedules(schedules, syncedEmployees, templatesByCode, summary, issues);

                var absenceTypes = await GetAsync<OneCAbsenceTypesResponse>(baseUrl, "absence-types", cancellationToken);
                var vacationTypeIds = SyncAbsenceTypes(absenceTypes.Types ?? new(), summary);

                var absences = await GetAsync<OneCAbsencesResponse>(baseUrl, "absences", cancellationToken);
                ReplaceVacations(absences, syncedEmployees, vacationTypeIds, summary, issues);

                var holidays = await GetAsync<OneCHolidaysResponse>(baseUrl, "holidays", cancellationToken);
                SyncHolidays(holidays, summary, issues);

                if (!preview)
                {
                    await PushPunchesAsync(baseUrl, settings, status.StartDate.Value, status.LoadPhotos, summary, cancellationToken);
                    await PushAdjustmentsAsync(baseUrl, status.StartDate.Value, status.LockDate, summary, cancellationToken);
                    try
                    {
                        new ClosedAttendanceReview(_repo).Refresh(status, TbilisiNow, cancellationToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogError(ex, "Local closed payroll review failed after 1C sync.");
                    }
                }

                result.Succeeded = true;
                result.Summary = string.Join("; ", summary);
                return result;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "1C exchange run failed.");
                result.Succeeded = false;
                result.Error = ex.Message;
                result.Summary = string.Join("; ", summary);
                return result;
            }
            finally
            {
                status.LastRunFinishedAt = DateTime.Now;
                status.LastRunSucceeded = result.Succeeded;
                status.LastResult = result.Summary;
                status.LastError = result.Error;
                status.PunchIssues = issues;
                if (result.Succeeded)
                    status.LastSuccessAt = status.LastRunFinishedAt;
                _repo.SaveOneCSyncStatus(status);
            }
        }

        #region HTTP

        private async Task<T> GetAsync<T>(string baseUrl, string path, CancellationToken cancellationToken)
            where T : class
        {
            using var response = await _http.GetAsync(baseUrl + path, cancellationToken);
            await EnsureSuccessAsync(response, path, cancellationToken);
            return await response.Content.ReadFromJsonAsync<T>(OneCJson.Options, cancellationToken)
                   ?? throw new OneCExchangeException($"1C returned an empty answer to GET /{path}.");
        }

        private async Task<TResponse> PostAsync<TRequest, TResponse>(string baseUrl, string path, TRequest body, CancellationToken cancellationToken)
            where TResponse : class
        {
            using var response = await _http.PostAsJsonAsync(baseUrl + path, body, OneCJson.Options, cancellationToken);
            await EnsureSuccessAsync(response, path, cancellationToken);
            return await response.Content.ReadFromJsonAsync<TResponse>(OneCJson.Options, cancellationToken)
                   ?? throw new OneCExchangeException($"1C returned an empty answer to POST /{path}.");
        }

        private static async Task EnsureSuccessAsync(HttpResponseMessage response, string path, CancellationToken cancellationToken)
        {
            if (response.IsSuccessStatusCode)
                return;

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            string? message = null;
            try
            {
                var error = JsonSerializer.Deserialize<OneCError>(body, OneCJson.Options);
                if (error != null)
                {
                    if (response.StatusCode == HttpStatusCode.Conflict && error.Error == "exchange_disabled")
                        throw new OneCExchangeException("1C reports that the exchange is disabled (no start date).");

                    message = string.Join(": ", new[] { error.Error, error.Message }.Where(s => !string.IsNullOrWhiteSpace(s)));
                }
            }
            catch (JsonException)
            {
            }

            if (string.IsNullOrWhiteSpace(message))
                message = body.Length > 300 ? body[..300] : body;

            throw new OneCExchangeException($"/{path}: HTTP {(int)response.StatusCode} {message}".Trim());
        }

        #endregion

        #region Organisations and employees

        private Dictionary<string, int> SyncOrganisations(List<OneCOrganization> items, List<string> summary)
        {
            var organisations = _repo.GetOrganisations();
            var idsByCode = new Dictionary<string, int>(StringComparer.Ordinal);
            int created = 0, updated = 0;

            foreach (var item in items)
            {
                var code = Clean(item.Code);
                if (code == null || idsByCode.ContainsKey(code))
                    continue;

                var taxId = Clean(item.TaxId);
                var name = Clean(item.Name);

                var organisation = organisations.FirstOrDefault(o => o.OneCCode == code)
                    ?? (taxId == null ? null : organisations.FirstOrDefault(o => string.IsNullOrWhiteSpace(o.OneCCode) && Clean(o.OrganisationNumber) == taxId))
                    ?? (name == null ? null : organisations.FirstOrDefault(o => string.IsNullOrWhiteSpace(o.OneCCode) && SameName(o.Name, name)));

                if (organisation == null)
                {
                    organisation = new Organisation
                    {
                        OneCCode = code,
                        OrganisationNumber = taxId ?? code,
                        Name = name ?? code,
                        IsActive = true,
                        CreatedAt = DateTime.UtcNow
                    };
                    _repo.AddOrganisation(organisation);
                    organisations.Add(organisation);
                    created++;
                }
                else
                {
                    var changed = false;
                    changed |= SetIfDifferent(organisation.OneCCode, code, v => organisation.OneCCode = v);
                    if (name != null)
                        changed |= SetIfDifferent(organisation.Name, name, v => organisation.Name = v);
                    if (taxId != null)
                        changed |= SetIfDifferent(organisation.OrganisationNumber, taxId, v => organisation.OrganisationNumber = v);

                    if (changed)
                    {
                        organisation.UpdatedAt = DateTime.UtcNow;
                        _repo.UpdateOrganisation(organisation);
                        updated++;
                    }
                }

                idsByCode[code] = organisation.Id;
            }

            summary.Add($"organisations: {items.Count} received, {created} created, {updated} updated");
            return idsByCode;
        }

        // Returns timesheet number -> employee id for the employees synchronised in this run.
        private Dictionary<string, int> SyncEmployees(
            OneCEmployeesResponse response,
            Dictionary<string, int> organisationIds,
            HashSet<int> changedEmployeeIds,
            List<string> summary,
            List<string> issues)
        {
            var items = response.Employees ?? new();
            var employees = _repo.GetEmployees().ToList();
            var byCode = new Dictionary<string, Employee>(StringComparer.Ordinal);
            foreach (var group in employees
                         .Where(e => Clean(e.TimesheetNumber) != null)
                         .GroupBy(e => Clean(e.TimesheetNumber)!, StringComparer.Ordinal))
            {
                var chosen = group.OrderByDescending(e => e.IsActive).ThenBy(e => e.Id).First();
                byCode[group.Key] = chosen;
                if (group.Count() > 1)
                {
                    issues.Add($"Timesheet number {group.Key} is set on {group.Count()} Punch employees; 1C data goes to {chosen.FullName} (#{chosen.Id}).");
                }
            }

            var synced = new Dictionary<string, int>(StringComparer.Ordinal);
            var seenCodes = new HashSet<string>(StringComparer.Ordinal);
            int created = 0, updated = 0, deactivated = 0;

            foreach (var item in items)
            {
                var code = Clean(item.Code);
                if (code == null || !seenCodes.Add(code))
                    continue;

                var personalId = Clean(item.PersonalId);
                var displayName = Clean(item.FullName) ?? code;
                byCode.TryGetValue(code, out var employee);

                if (employee == null && personalId != null)
                {
                    var samePersonalId = employees.FirstOrDefault(e => Clean(e.PersonalId) == personalId);
                    if (samePersonalId != null)
                    {
                        if (Clean(samePersonalId.TimesheetNumber) == null)
                        {
                            employee = samePersonalId;
                        }
                        else
                        {
                            issues.Add($"{displayName} ({code}): personal ID {personalId} belongs to Punch employee {samePersonalId.FullName} with timesheet number {samePersonalId.TimesheetNumber}; not synchronised.");
                            continue;
                        }
                    }
                }

                if (personalId == null && (employee == null || string.IsNullOrWhiteSpace(employee.PersonalId)))
                {
                    issues.Add($"{displayName} ({code}): 1C sent no personal ID; not synchronised.");
                    continue;
                }

                var isNew = employee == null;
                employee ??= new Employee
                {
                    UniqueId = FindAvailableKioskCode(personalId!, employees),
                    PayType = "FixedSalary",
                    CreatedAt = DateTime.UtcNow
                };

                if (isNew && employee.UniqueId.Length == 0)
                    issues.Add($"{displayName} ({code}): no available numeric kiosk code could be derived. Set it in Punch.");

                var changed = ApplyEmployee(employee, item, code, organisationIds, issues);

                try
                {
                    if (isNew)
                    {
                        _repo.AddEmployee(employee);
                        employees.Add(employee);
                        byCode[code] = employee;
                        created++;
                    }
                    else if (changed)
                    {
                        employee.UpdatedAt = DateTime.UtcNow;
                        _repo.UpdateEmployee(employee);
                        updated++;
                    }
                }
                catch (InvalidOperationException ex)
                {
                    issues.Add($"{displayName} ({code}): {ex.Message}");
                    continue;
                }

                synced[code] = employee.Id;
                if (isNew || changed)
                    changedEmployeeIds.Add(employee.Id);
            }

            var problemCodes = (response.Problems ?? new())
                .Select(p => Clean(p.Code))
                .Where(c => c != null)
                .ToHashSet(StringComparer.Ordinal);

            foreach (var employee in employees)
            {
                var code = Clean(employee.TimesheetNumber);
                if (code == null || !employee.IsActive || seenCodes.Contains(code) || problemCodes.Contains(code))
                    continue;

                employee.IsActive = false;
                employee.UpdatedAt = DateTime.UtcNow;
                try
                {
                    _repo.UpdateEmployee(employee);
                    changedEmployeeIds.Add(employee.Id);
                    deactivated++;
                }
                catch (InvalidOperationException ex)
                {
                    issues.Add($"{employee.FullName} ({code}): could not be deactivated: {ex.Message}");
                }
            }

            summary.Add($"employees: {items.Count} received, {created} created, {updated} updated, {deactivated} deactivated, {(response.Problems?.Count ?? 0)} problems");
            return synced;
        }

        private static string FindAvailableKioskCode(string personalId, List<Employee> employees)
        {
            if (personalId.Any(c => !char.IsAsciiDigit(c)))
                return string.Empty;

            for (var length = 4; length <= personalId.Length; length++)
            {
                var candidate = personalId[^length..];
                if (!employees.Any(employee => Clean(employee.UniqueId) == candidate))
                    return candidate;
            }

            return string.Empty;
        }

        private static bool ApplyEmployee(Employee employee, OneCEmployee item, string code, Dictionary<string, int> organisationIds, List<string> issues)
        {
            var changed = false;
            changed |= SetIfDifferent(employee.TimesheetNumber, code, v => employee.TimesheetNumber = v);

            var fullName = Clean(PersonalNameMatcher.ToSurnameName(item.FullName));
            if (fullName != null)
                changed |= SetIfDifferent(employee.FullName, fullName, v => employee.FullName = v);

            var personalId = Clean(item.PersonalId);
            if (personalId != null)
                changed |= SetIfDifferent(employee.PersonalId, personalId, v => employee.PersonalId = v);

            changed |= SetIfDifferent(employee.BirthDate, OneCTime.ParseDate(item.BirthDate), v => employee.BirthDate = v);
            var incomingPhone = NormalizePhone(item.Phone);
            if (NormalizePhone(employee.TelephoneNumber) != incomingPhone)
            {
                employee.TelephoneNumber = incomingPhone == null ? null : Clean(item.Phone);
                changed = true;
            }
            changed |= SetIfDifferent(employee.Email, Clean(item.Email), v => employee.Email = v);
            changed |= SetIfDifferent(employee.Position, Clean(item.Position), v => employee.Position = v);
            changed |= SetIfDifferent(employee.EmploymentStartDate, OneCTime.ParseDate(item.HireDate), v => employee.EmploymentStartDate = v);
            changed |= SetIfDifferent(employee.EmploymentEndDate, OneCTime.ParseDate(item.DismissalDate), v => employee.EmploymentEndDate = v);
            changed |= SetIfDifferent(employee.OneCVacationLeft, item.VacationLeft, v => employee.OneCVacationLeft = v);
            changed |= SetIfDifferent(employee.IsActive, true, v => employee.IsActive = v);

            var organisationCode = Clean(item.OrganizationCode);
            if (organisationCode == null)
            {
                changed |= SetIfDifferent(employee.OrganisationId, null, v => employee.OrganisationId = v);
            }
            else if (organisationIds.TryGetValue(organisationCode, out var organisationId))
            {
                changed |= SetIfDifferent<int?>(employee.OrganisationId, organisationId, v => employee.OrganisationId = v);
            }
            else
            {
                issues.Add($"{fullName ?? code} ({code}): organisation {organisationCode} is not in the 1C organisation list; organisation left unchanged.");
            }

            return changed;
        }

        #endregion

        #region Schedules

        private Dictionary<string, ScheduleTemplate> SyncScheduleTemplates(List<OneCScheduleTemplate> items, List<string> summary)
        {
            var templates = _repo.GetTemplates().ToList();
            var byCode = new Dictionary<string, ScheduleTemplate>(StringComparer.Ordinal);
            int created = 0, updated = 0;

            foreach (var item in items)
            {
                var code = Clean(item.Code);
                if (code == null || byCode.ContainsKey(code))
                    continue;

                var name = Clean(item.Name);
                var template = templates.FirstOrDefault(t => t.OneCCode == code)
                    ?? (name == null ? null : templates.FirstOrDefault(t => string.IsNullOrWhiteSpace(t.OneCCode) && SameName(t.Name, name)));
                var mappedType = MapScheduleType(item.Type);

                if (template == null)
                {
                    template = new ScheduleTemplate
                    {
                        OneCCode = code,
                        Name = name ?? code,
                        Type = mappedType ?? "Regular",
                        Days = new List<DayOfWeek>()
                    };
                    _repo.AddTemplate(template);
                    templates.Add(template);
                    created++;
                }
                else
                {
                    var changed = SetIfDifferent(template.OneCCode, code, v => template.OneCCode = v);
                    if (name != null)
                        changed |= SetIfDifferent(template.Name, name, v => template.Name = v);
                    if (mappedType != null && IsNightTypeText(template.Type) != IsNightTypeText(mappedType))
                        changed |= SetIfDifferent(template.Type, mappedType, v => template.Type = v);

                    if (changed)
                    {
                        _repo.UpdateTemplate(template);
                        updated++;
                    }
                }

                byCode[code] = template;
            }

            summary.Add($"schedule templates: {items.Count} received, {created} created, {updated} updated");
            return byCode;
        }

        internal (DateTime From, DateTime To)? ScheduleWindow { get; private set; }

        private void ReplaceSchedules(
            OneCSchedulesResponse response,
            Dictionary<string, int> syncedEmployees,
            Dictionary<string, ScheduleTemplate> templatesByCode,
            List<string> summary,
            List<string> issues)
        {
            var from = OneCTime.ParseDate(response.From);
            var to = OneCTime.ParseDate(response.To);
            if (!from.HasValue || !to.HasValue || to < from)
            {
                issues.Add("1C returned schedules without a valid from..to window; schedules were not changed.");
                return;
            }

            var employeeIds = syncedEmployees.Values.ToHashSet();
            var wanted = employeeIds.ToDictionary(id => id, _ => new List<Schedule>());
            var skipped = 0;

            if (response.Schedules == null || response.Schedules.Any(item => item == null || Clean(item.EmployeeCode) == null))
            {
                issues.Add("1C returned an incomplete schedule list; schedules were not changed.");
                return;
            }

            foreach (var item in response.Schedules)
            {
                var employeeCode = Clean(item.EmployeeCode);
                if (employeeCode == null || !syncedEmployees.TryGetValue(employeeCode, out var employeeId))
                {
                    skipped++;
                    continue;
                }

                var date = OneCTime.ParseDate(item.Date);
                var start = OneCTime.ParseDateTime(item.Start);
                var end = OneCTime.ParseDateTime(item.End);
                if (!date.HasValue || !start.HasValue || !end.HasValue || end <= start ||
                    start.Value.Date != date.Value || end.Value - start.Value >= TimeSpan.FromDays(1))
                {
                    issues.Add($"Schedule of {employeeCode} on {item.Date}: bad date or times ({item.Start} - {item.End}); schedules were not changed.");
                    return;
                }

                if (date < from || date > to)
                {
                    issues.Add($"Schedule of {employeeCode} on {item.Date} is outside the returned window; schedules were not changed.");
                    return;
                }

                var isNight = string.Equals(item.Type, "night", StringComparison.OrdinalIgnoreCase) ||
                              (item.Type == null && end.Value.Date > start.Value.Date);
                var templateCode = Clean(item.TemplateCode);
                ScheduleTemplate? template = null;
                if (templateCode != null)
                    templatesByCode.TryGetValue(templateCode, out template);

                // Keep the wording of the matching Punch template when it agrees on day/night.
                var scheduleType = template != null &&
                                   !string.IsNullOrWhiteSpace(template.Type) &&
                                   IsNightTypeText(template.Type) == isNight
                    ? template.Type
                    : isNight ? "Night" : "Day";

                wanted[employeeId].Add(new Schedule
                {
                    EmployeeId = employeeId,
                    ScheduleTemplateId = template?.Id,
                    ShiftStart = start.Value.TimeOfDay,
                    ShiftEnd = end.Value.TimeOfDay,
                    BreakMinutes = Math.Clamp((int)Math.Round(item.BreakMinutes ?? 0, MidpointRounding.AwayFromZero), 0, 999),
                    ScheduleType = scheduleType,
                    StartDate = date.Value,
                    EndDate = date.Value,
                    Days = new List<DayOfWeek> { date.Value.DayOfWeek }
                });
            }

            var existing = _repo.GetSchedules()
                .Where(s => employeeIds.Contains(s.EmployeeId) &&
                            s.StartDate.Date <= to.Value &&
                            s.EndDate.Date >= from.Value)
                .ToList();

            ScheduleWindow = (from.Value, to.Value);
            QueuePunchResendsForScheduleChanges(existing, wanted);

            var counts = ReplaceInWindow(
                existing,
                wanted,
                s => s.EmployeeId,
                s => s.StartDate,
                s => s.EndDate,
                SameSchedule,
                from.Value,
                to.Value,
                deleted => _repo.DeleteSchedule(deleted.Id),
                (schedule, newStart, newEnd) =>
                {
                    schedule.StartDate = newStart;
                    schedule.EndDate = newEnd;
                    _repo.UpdateSchedule(schedule);
                },
                (schedule, partStart, partEnd) =>
                {
                    var part = CloneSchedule(schedule);
                    part.StartDate = partStart;
                    part.EndDate = partEnd;
                    _repo.AddSchedule(part);
                },
                added => _repo.AddSchedule(added));

            summary.Add($"schedules {OneCTime.FormatDate(from.Value)}..{OneCTime.FormatDate(to.Value)}: {counts.Added} added, {counts.Deleted} deleted, {counts.Kept} unchanged, {counts.Trimmed} trimmed{(skipped > 0 ? $", {skipped} skipped" : string.Empty)}");
        }

        private void QueuePunchResendsForScheduleChanges(
            List<Schedule> existing, Dictionary<int, List<Schedule>> wanted)
        {
            var existingByEmployee = existing.ToLookup(s => s.EmployeeId);
            var changedDays = new HashSet<(int EmployeeId, DateTime Date)>();
            var overnightCutoffs = new Dictionary<(int EmployeeId, DateTime Date), TimeSpan>();

            foreach (var (employeeId, schedules) in wanted)
            {
                foreach (var day in schedules.GroupBy(s => s.StartDate.Date))
                {
                    var previous = existingByEmployee[employeeId]
                        .Where(s => s.StartDate.Date <= day.Key && s.EndDate.Date >= day.Key &&
                                    (s.Days == null || s.Days.Count == 0 || s.Days.Contains(day.Key.DayOfWeek)))
                        .ToList();
                    var unmatched = previous.ToList();
                    foreach (var schedule in day)
                    {
                        var index = unmatched.FindIndex(s => SameSchedule(s, schedule));
                        if (index >= 0)
                            unmatched.RemoveAt(index);
                    }
                    if (unmatched.Count == 0 && previous.Count == day.Count())
                        continue;

                    changedDays.Add((employeeId, day.Key));
                    foreach (var shift in day.Concat(previous).Where(s => s.ShiftEnd < s.ShiftStart))
                    {
                        var nextDay = (employeeId, day.Key.AddDays(1));
                        var cutoff = OvernightCutoff(shift);
                        if (!overnightCutoffs.TryGetValue(nextDay, out var current) || cutoff > current)
                            overnightCutoffs[nextDay] = cutoff;
                    }
                }
            }

            if (changedDays.Count == 0)
                return;

            // Save the work before changing schedules so a failed run can resume the resend.
            var states = _repo.GetOneCPunchSyncStates().Where(s => !s.ScheduleResendPending).ToDictionary(s => s.Id);
            foreach (var punch in _repo.GetAllPunches())
            {
                if (!states.TryGetValue(punch.Id, out var state))
                    continue;

                var time = OneCTime.ToLocalWallClock(punch.Timestamp);
                var day = (punch.EmployeeId, time.Date);
                var isOvernightOut = string.Equals(punch.PunchType?.Trim(), "Out", StringComparison.OrdinalIgnoreCase) &&
                                     overnightCutoffs.TryGetValue(day, out var cutoff) && time.TimeOfDay < cutoff;
                if (!changedDays.Contains(day) && !isOvernightOut)
                    continue;

                state.ScheduleResendPending = true;
                _repo.UpsertOneCPunchSyncState(state);
            }
        }

        private static bool SameSchedule(Schedule a, Schedule b)
        {
            return a.EmployeeId == b.EmployeeId &&
                   a.StartDate.Date == b.StartDate.Date &&
                   a.EndDate.Date == b.EndDate.Date &&
                   a.ShiftStart == b.ShiftStart &&
                   a.ShiftEnd == b.ShiftEnd &&
                   a.BreakMinutes == b.BreakMinutes &&
                   a.ScheduleTemplateId == b.ScheduleTemplateId &&
                   string.Equals(a.ScheduleType, b.ScheduleType, StringComparison.Ordinal) &&
                   (a.Days ?? new()).OrderBy(d => d).SequenceEqual((b.Days ?? new()).OrderBy(d => d));
        }

        private static Schedule CloneSchedule(Schedule schedule)
        {
            return new Schedule
            {
                EmployeeId = schedule.EmployeeId,
                ScheduleTemplateId = schedule.ScheduleTemplateId,
                ShiftStart = schedule.ShiftStart,
                ShiftEnd = schedule.ShiftEnd,
                BreakMinutes = schedule.BreakMinutes,
                ScheduleType = schedule.ScheduleType,
                Note = schedule.Note,
                StartDate = schedule.StartDate,
                EndDate = schedule.EndDate,
                Days = schedule.Days?.ToList() ?? new List<DayOfWeek>()
            };
        }

        private static string? MapScheduleType(string? type)
        {
            return type?.Trim().ToLowerInvariant() switch
            {
                "day" => "Day",
                "night" => "Night",
                _ => null
            };
        }

        // Punch decides night schedules by this text test (PunchRepository.IsNightSchedule, WorkSheetHourCalculator).
        private static bool IsNightTypeText(string? type)
        {
            var text = type ?? string.Empty;
            return text.Contains("night", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("ღამ", StringComparison.OrdinalIgnoreCase);
        }

        #endregion

        #region Absences and holidays

        private Dictionary<string, int> SyncAbsenceTypes(List<OneCAbsenceType> items, List<string> summary)
        {
            var types = _repo.GetVacationTypes().ToList();
            var idsByCode = new Dictionary<string, int>(StringComparer.Ordinal);
            int created = 0, updated = 0;

            foreach (var item in items)
            {
                var code = Clean(item.Code);
                if (code == null || idsByCode.ContainsKey(code))
                    continue;

                var name = Clean(item.Name);
                var type = types.FirstOrDefault(t => t.OneCCode == code)
                    ?? (name == null ? null : types.FirstOrDefault(t => string.IsNullOrWhiteSpace(t.OneCCode) && SameName(t.Name, name)))
                    ?? types.FirstOrDefault(t => string.IsNullOrWhiteSpace(t.OneCCode) && Clean(t.IntegrationValue) == code);

                if (type == null)
                {
                    var newName = name ?? code;
                    if (types.Any(t => SameName(t.Name, newName)))
                        newName = $"{newName} ({code})";

                    var abbreviation = Clean(item.Abbreviation) ?? newName.Substring(0, 1);
                    if (abbreviation.Length > 20)
                        abbreviation = abbreviation.Substring(0, 20);

                    type = new VacationType
                    {
                        OneCCode = code,
                        Name = newName.Length > 100 ? newName.Substring(0, 100) : newName,
                        Abbreviation = abbreviation,
                        IntegrationValue = code,
                        DoesNotCountAsUsedVacations = item.ReducesVacationBalance != true,
                        IsActive = true,
                        CreatedAt = DateTime.UtcNow
                    };
                    _repo.AddVacationType(type);
                    types.Add(type);
                    created++;
                }
                else
                {
                    var changed = SetIfDifferent(type.OneCCode, code, v => type.OneCCode = v);
                    if (Clean(type.IntegrationValue) == null)
                        changed |= SetIfDifferent(type.IntegrationValue, code, v => type.IntegrationValue = v);

                    if (changed)
                    {
                        type.UpdatedAt = DateTime.UtcNow;
                        _repo.UpdateVacationType(type);
                        updated++;
                    }
                }

                idsByCode[code] = type.Id;
            }

            summary.Add($"absence types: {items.Count} received, {created} created, {updated} linked");
            return idsByCode;
        }

        private void ReplaceVacations(
            OneCAbsencesResponse response,
            Dictionary<string, int> syncedEmployees,
            Dictionary<string, int> vacationTypeIds,
            List<string> summary,
            List<string> issues)
        {
            var from = OneCTime.ParseDate(response.From);
            var to = OneCTime.ParseDate(response.To);
            if (!from.HasValue || !to.HasValue || to < from)
            {
                issues.Add("1C returned absences without a valid from..to window; vacations were not changed.");
                return;
            }

            var employeeIds = syncedEmployees.Values.ToHashSet();
            var employeesById = _repo.GetEmployees().Where(e => employeeIds.Contains(e.Id)).ToDictionary(e => e.Id);
            var departments = _repo.GetDepartments();
            var wanted = employeeIds.ToDictionary(id => id, _ => new List<Vacation>());
            var skipped = 0;

            int CalculateDays(int employeeId, DateTime start, DateTime end) =>
                employeesById.TryGetValue(employeeId, out var employee)
                    ? VacationDayCalculator.CalculateVacationDays(employee, departments, _repo.GetHolidaysInRange(start, end), start, end)
                    : VacationDayCalculator.CountCalendarDays(start, end);

            if (response.Absences == null || response.Absences.Any(item => item == null || Clean(item.EmployeeCode) == null))
            {
                issues.Add("1C returned an incomplete absence list; vacations were not changed.");
                return;
            }

            foreach (var item in response.Absences)
            {
                var employeeCode = Clean(item.EmployeeCode);
                if (employeeCode == null || !syncedEmployees.TryGetValue(employeeCode, out var employeeId))
                {
                    skipped++;
                    continue;
                }

                var typeCode = Clean(item.TypeCode);
                if (typeCode == null || !vacationTypeIds.TryGetValue(typeCode, out var vacationTypeId))
                {
                    issues.Add($"Absence type {typeCode} is not in the 1C absence type list; vacations were not changed.");
                    return;
                }

                var start = OneCTime.ParseDate(item.StartDate);
                var end = OneCTime.ParseDate(item.EndDate);
                if (!start.HasValue || !end.HasValue || end < start)
                {
                    issues.Add($"Absence of {employeeCode} {item.StartDate}..{item.EndDate}: bad dates; vacations were not changed.");
                    return;
                }

                if (end < from || start > to)
                {
                    issues.Add($"Absence of {employeeCode} {item.StartDate}..{item.EndDate} is outside the returned window; vacations were not changed.");
                    return;
                }

                // 1C cuts absences at the window; clip defensively so nothing outside it is touched.
                var clipped = start < from || end > to;
                var clippedStart = start < from ? from.Value : start.Value;
                var clippedEnd = end > to ? to.Value : end.Value;
                var days = !clipped && item.Days.HasValue
                    ? (int)Math.Round(item.Days.Value, MidpointRounding.AwayFromZero)
                    : CalculateDays(employeeId, clippedStart, clippedEnd);

                wanted[employeeId].Add(new Vacation
                {
                    EmployeeId = employeeId,
                    VacationTypeId = vacationTypeId,
                    StartDate = clippedStart,
                    EndDate = clippedEnd,
                    VacationDays = days,
                    IsActive = true,
                    CreatedAt = DateTime.UtcNow
                });
            }

            var existing = _repo.GetVacations()
                .Where(v => employeeIds.Contains(v.EmployeeId) &&
                            v.StartDate.Date <= to.Value &&
                            v.EndDate.Date >= from.Value)
                .ToList();

            var counts = ReplaceInWindow(
                existing,
                wanted,
                v => v.EmployeeId,
                v => v.StartDate,
                v => v.EndDate,
                SameVacation,
                from.Value,
                to.Value,
                deleted => _repo.DeleteVacation(deleted.Id),
                (vacation, newStart, newEnd) =>
                {
                    vacation.StartDate = newStart;
                    vacation.EndDate = newEnd;
                    vacation.VacationDays = CalculateDays(vacation.EmployeeId, newStart, newEnd);
                    vacation.UpdatedAt = DateTime.UtcNow;
                    _repo.UpdateVacation(vacation);
                },
                (vacation, partStart, partEnd) =>
                {
                    _repo.AddVacation(new Vacation
                    {
                        EmployeeId = vacation.EmployeeId,
                        VacationTypeId = vacation.VacationTypeId,
                        StartDate = partStart,
                        EndDate = partEnd,
                        VacationDays = CalculateDays(vacation.EmployeeId, partStart, partEnd),
                        Notes = vacation.Notes,
                        IsActive = vacation.IsActive,
                        CreatedAt = DateTime.UtcNow
                    });
                },
                added => _repo.AddVacation(added));

            summary.Add($"absences {OneCTime.FormatDate(from.Value)}..{OneCTime.FormatDate(to.Value)}: {counts.Added} added, {counts.Deleted} deleted, {counts.Kept} unchanged, {counts.Trimmed} trimmed{(skipped > 0 ? $", {skipped} skipped" : string.Empty)}");
        }

        private static bool SameVacation(Vacation a, Vacation b)
        {
            return a.EmployeeId == b.EmployeeId &&
                   a.VacationTypeId == b.VacationTypeId &&
                   a.StartDate.Date == b.StartDate.Date &&
                   a.EndDate.Date == b.EndDate.Date &&
                   a.VacationDays == b.VacationDays &&
                   a.IsActive == b.IsActive;
        }

        private void SyncHolidays(OneCHolidaysResponse response, List<string> summary, List<string> issues)
        {
            var from = OneCTime.ParseDate(response.From);
            var to = OneCTime.ParseDate(response.To);
            if (!from.HasValue || !to.HasValue || to < from)
            {
                issues.Add("1C returned holidays without a valid from..to range; holidays were not changed.");
                return;
            }

            var dates = new HashSet<DateTime>();
            if (response.Holidays == null)
            {
                issues.Add("1C did not return a holiday list; holidays were not changed.");
                return;
            }

            foreach (var text in response.Holidays)
            {
                var date = OneCTime.ParseDate(text);
                if (!date.HasValue || date < from || date > to)
                {
                    issues.Add($"Invalid holiday date {text} in the returned window; holidays were not changed.");
                    return;
                }
                dates.Add(date.Value);
            }

            var existing = _repo.GetHolidays().ToList();
            int created = 0, activated = 0, deleted = 0;

            foreach (var date in dates.OrderBy(d => d))
            {
                var holiday = existing.FirstOrDefault(h => h.Date.Date == date);
                if (holiday == null)
                {
                    var previousMatches = HolidayKioskDesign.PreviousDateMatches(existing, date).ToList();
                    var previousName = previousMatches.Select(h => Clean(h.Name)).FirstOrDefault(name => name != null);
                    var newHoliday = new Holiday
                    {
                        Date = date,
                        Name = previousName ?? NewHolidayName,
                        IsActive = true,
                        CreatedAt = DateTime.UtcNow
                    };
                    var design = previousMatches.FirstOrDefault(h =>
                        h.Date.Year == date.Year - 1 && HolidayKioskDesign.HasContent(h));
                    if (design != null)
                    {
                        HolidayKioskDesign.Copy(design, newHoliday);
                        newHoliday.KioskDesignSourceId = design.Id;
                    }

                    _repo.AddHoliday(newHoliday);
                    created++;
                }
                else if (!holiday.IsActive)
                {
                    holiday.IsActive = true;
                    holiday.UpdatedAt = DateTime.UtcNow;
                    _repo.UpdateHoliday(holiday);
                    activated++;
                }
            }

            foreach (var holiday in existing.Where(h => h.Date.Date >= from && h.Date.Date <= to && !dates.Contains(h.Date.Date)))
            {
                _repo.DeleteHoliday(holiday.Id);
                deleted++;
            }

            summary.Add($"holidays {OneCTime.FormatDate(from.Value)}..{OneCTime.FormatDate(to.Value)}: {created} created, {deleted} deleted{(activated > 0 ? $", {activated} reactivated" : string.Empty)}");
        }

        #endregion

        #region Punches and adjustments

        private async Task PushPunchesAsync(
            string baseUrl,
            AdministrationSettings settings,
            DateTime startDate,
            bool loadPhotos,
            List<string> summary,
            CancellationToken cancellationToken)
        {
            var employeesById = _repo.GetEmployees().ToDictionary(e => e.Id);
            var states = _repo.GetOneCPunchSyncStates().ToDictionary(s => s.Id);
            var photoBaseUrl = (Clean(settings.OneCPhotoBaseUrl) ?? Clean(_options.DefaultPhotoBaseUrl))?.TrimEnd('/');
            var outgoing = new List<OutgoingPunch>();
            var currentIds = new HashSet<int>();

            foreach (var punch in _repo.GetAllPunches())
            {
                if (!employeesById.TryGetValue(punch.EmployeeId, out var employee))
                    continue;

                var employeeCode = Clean(employee.TimesheetNumber);
                if (employeeCode == null || OneCTime.ToLocalWallClock(punch.Timestamp).Date < startDate.Date)
                    continue;

                currentIds.Add(punch.Id);
                var payload = BuildPunchPayload(punch, employeeCode, photoBaseUrl);
                var json = Serialize(payload);
                var hash = Hash(json);
                states.TryGetValue(punch.Id, out var state);
                if (state != null && state.Hash == hash && !state.ScheduleResendPending)
                    continue;

                outgoing.Add(new OutgoingPunch(punch.Id, payload, json, hash, false, punch.ImageUrl));
            }

            foreach (var state in states.Values.Where(s => !currentIds.Contains(s.Id)))
            {
                if (state.Hash == DeletedMarker)
                    continue;

                if (state.AcceptedPayload == null)
                {
                    _repo.DeleteOneCPunchSyncState(state.Id);
                    continue;
                }

                var payload = JsonSerializer.Deserialize<OneCPunchPayload>(state.AcceptedPayload, OneCJson.Options)!;
                payload.Deleted = true;
                payload.Photo = null;
                var json = Serialize(payload);
                outgoing.Add(new OutgoingPunch(state.Id, payload, json, DeletedMarker, true));
            }

            await SendPunchesAsync(baseUrl, loadPhotos, outgoing, states, summary, cancellationToken);
        }

        private async Task SendPunchesAsync(string baseUrl, bool loadPhotos, List<OutgoingPunch> outgoing,
            Dictionary<int, OneCPunchSyncState> states, List<string> summary, CancellationToken cancellationToken,
            OneCResyncRun? run = null)
        {
            int accepted = 0, rejected = 0, deletedSent = 0, unanswered = 0;
            var batchSize = loadPhotos ? Math.Min(_options.BatchSize, _options.PhotoBatchSize) : _options.BatchSize;
            foreach (var batch in outgoing.Chunk(Math.Max(1, batchSize)))
            {
                if (loadPhotos)
                {
                    foreach (var item in batch)
                        if (!item.IsDeletion && (!states.TryGetValue(item.Id, out var state) || !state.PhotoSent || state.AcceptedPayload == null))
                            item.Payload.Photo = ReadPhoto(item.ImageUrl);
                }
                var response = await PostAsync<OneCPunchesRequest, OneCPunchesResponse>(
                    baseUrl,
                    "punches",
                    new OneCPunchesRequest { Punches = batch.Select(b => b.Payload).ToList() },
                    cancellationToken);

                var results = (response.Results ?? new())
                    .Where(r => r.Id != null)
                    .GroupBy(r => r.Id!.Trim())
                    .ToDictionary(g => g.Key, g => g.Last());

                foreach (var item in batch)
                {
                    if (!results.TryGetValue(item.Id.ToString(CultureInfo.InvariantCulture), out var answer))
                    {
                        unanswered++;
                        continue;
                    }

                    states.TryGetValue(item.Id, out var previous);
                    var isAccepted = answer.Accepted == true;
                    run?.Record(isAccepted, $"#{item.Id}", answer.Reason);

                    if (item.IsDeletion)
                    {
                        deletedSent++;
                        if (isAccepted)
                        {
                            _repo.DeleteOneCPunchSyncState(item.Id);
                            continue;
                        }
                    }

                    if (isAccepted)
                        accepted++;
                    else
                        rejected++;

                    _repo.UpsertOneCPunchSyncState(new OneCPunchSyncState
                    {
                        Id = item.Id,
                        Hash = item.Hash,
                        Accepted = isAccepted,
                        Reason = isAccepted ? null : answer.Reason ?? "rejected",
                        Message = isAccepted ? null : answer.Message,
                        PhotoSent = isAccepted && item.Payload.Photo != null || previous?.PhotoSent == true,
                        ScheduleResendPending = !item.IsDeletion && !isAccepted && previous?.ScheduleResendPending == true,
                        SentAt = DateTime.Now,
                        SentPayload = item.Json,
                        AcceptedPayload = isAccepted ? item.Json : previous?.AcceptedPayload
                    });
                }
                foreach (var item in batch) item.Payload.Photo = null;
            }

            summary.Add($"punches: {outgoing.Count - outgoing.Count(o => o.IsDeletion)} sent, {deletedSent} deletions sent, {accepted} accepted, {rejected} rejected{(unanswered > 0 ? $", {unanswered} unanswered" : string.Empty)}");
        }

        private static OneCPunchPayload BuildPunchPayload(Punch punch, string employeeCode, string? photoBaseUrl)
        {
            var type = (punch.PunchType ?? string.Empty).Trim().ToLowerInvariant();
            var imageFile = Clean(punch.ImageUrl);

            return new OneCPunchPayload
            {
                Id = punch.Id.ToString(CultureInfo.InvariantCulture),
                EmployeeCode = employeeCode,
                Time = OneCTime.FormatDateTime(punch.Timestamp),
                Type = type,
                CreatedAt = punch.CreatedAt == default ? null : OneCTime.FormatDateTime(punch.CreatedAt),
                UpdatedAt = punch.UpdatedAt.HasValue ? OneCTime.FormatDateTime(punch.UpdatedAt.Value) : null,
                Manual = punch.IsManualCreated,
                Edited = punch.IsManualEdited,
                AutoPunchOut = punch.IsAutoPunchOut,
                Comment = Clean(punch.Note),
                PhotoUrl = imageFile == null || photoBaseUrl == null
                    ? null
                    : $"{photoBaseUrl}/punch_images/{Uri.EscapeDataString(imageFile)}",
                Deleted = false
            };
        }

        private string? ReadPhoto(string? imageUrl)
        {
            var fileName = Clean(imageUrl);
            if (fileName == null || string.IsNullOrWhiteSpace(_options.PunchImagesFolder))
                return null;

            var path = Path.Combine(_options.PunchImagesFolder, Path.GetFileName(fileName));
            if (!File.Exists(path))
                return null;

            try
            {
                return Convert.ToBase64String(File.ReadAllBytes(path));
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "Could not read punch photo {Path} for the 1C exchange.", path);
                return null;
            }
        }

        private async Task PushAdjustmentsAsync(
            string baseUrl,
            DateTime startDate,
            DateTime? lockDate,
            List<string> summary,
            CancellationToken cancellationToken)
        {
            bool IsOpen(DateTime date) =>
                date.Date >= startDate.Date && (!lockDate.HasValue || date.Date > lockDate.Value.Date);

            var employeesById = _repo.GetEmployees().ToDictionary(e => e.Id);
            var states = _repo.GetOneCAdjustmentSyncStates().ToDictionary(s => s.Id, StringComparer.Ordinal);
            var outgoing = new List<OutgoingAdjustment>();
            var currentKeys = new HashSet<string>(StringComparer.Ordinal);

            var latestPerDay = _repo.GetHourAdjustments()
                .GroupBy(a => (a.EmployeeId, a.Date.Date))
                .Select(g => g.OrderByDescending(a => a.Id).First());

            foreach (var adjustment in latestPerDay)
            {
                if (!employeesById.TryGetValue(adjustment.EmployeeId, out var employee))
                    continue;

                var employeeCode = Clean(employee.TimesheetNumber);
                var date = adjustment.Date.Date;
                if (employeeCode == null || !IsOpen(date))
                    continue;

                var key = AdjustmentKey(adjustment.EmployeeId, date);
                currentKeys.Add(key);
                var item = BuildAdjustment(adjustment, employeeCode);
                if (states.TryGetValue(key, out var state) && state.Hash == item.Hash && !ShouldRetryAdjustment(state))
                    continue;

                outgoing.Add(item);
            }

            foreach (var state in states.Values.Where(s => !currentKeys.Contains(s.Id)))
            {
                // Days that are closed or before the start date are left as 1C has them.
                if (!IsOpen(state.Date) || (state.Hash == DeletedMarker && !ShouldRetryAdjustment(state)))
                    continue;

                if (state.AcceptedPayload == null)
                {
                    _repo.DeleteOneCAdjustmentSyncState(state.Id);
                    continue;
                }

                var payload = JsonSerializer.Deserialize<OneCAdjustmentPayload>(state.AcceptedPayload, OneCJson.Options)!;
                payload.Deleted = true;
                payload.OvertimeHours = 0;
                payload.LateHours = 0;
                outgoing.Add(new OutgoingAdjustment(state.Id, state.EmployeeId, state.Date.Date, payload, Serialize(payload), DeletedMarker, true));
            }

            await SendAdjustmentsAsync(baseUrl, outgoing, states, summary, cancellationToken);
        }

        private static OutgoingAdjustment BuildAdjustment(HourAdjustment adjustment, string employeeCode)
        {
            var date = adjustment.Date.Date;
            var payload = new OneCAdjustmentPayload
            {
                EmployeeCode = employeeCode,
                Date = OneCTime.FormatDate(date),
                OvertimeHours = adjustment.OvertimeHours ?? 0,
                LateHours = adjustment.LateComingHours ?? 0,
                Deleted = false
            };
            var json = Serialize(payload);
            return new OutgoingAdjustment(AdjustmentKey(adjustment.EmployeeId, date), adjustment.EmployeeId,
                date, payload, json, Hash(json), false);
        }

        private async Task SendAdjustmentsAsync(string baseUrl, List<OutgoingAdjustment> outgoing,
            Dictionary<string, OneCAdjustmentSyncState> states, List<string> summary, CancellationToken cancellationToken,
            OneCResyncRun? run = null)
        {
            int accepted = 0, rejected = 0, deletedSent = 0, unanswered = 0;
            foreach (var batch in outgoing.Chunk(Math.Max(1, _options.BatchSize)))
            {
                var response = await PostAsync<OneCAdjustmentsRequest, OneCAdjustmentsResponse>(
                    baseUrl,
                    "adjustments",
                    new OneCAdjustmentsRequest { Adjustments = batch.Select(b => b.Payload).ToList() },
                    cancellationToken);

                var results = (response.Results ?? new())
                    .Where(r => r.EmployeeCode != null && r.Date != null)
                    .GroupBy(r => $"{r.EmployeeCode!.Trim()}|{r.Date!.Trim()}")
                    .ToDictionary(g => g.Key, g => g.Last());

                foreach (var item in batch)
                {
                    if (!results.TryGetValue($"{item.Payload.EmployeeCode}|{item.Payload.Date}", out var answer))
                    {
                        unanswered++;
                        continue;
                    }

                    states.TryGetValue(item.Key, out var previous);
                    var isAccepted = answer.Accepted == true;
                    run?.Record(isAccepted, item.Key, answer.Reason);

                    if (item.IsDeletion)
                    {
                        deletedSent++;
                        if (isAccepted)
                        {
                            _repo.DeleteOneCAdjustmentSyncState(item.Key);
                            continue;
                        }
                    }

                    if (isAccepted)
                        accepted++;
                    else
                        rejected++;

                    _repo.UpsertOneCAdjustmentSyncState(new OneCAdjustmentSyncState
                    {
                        Id = item.Key,
                        EmployeeId = item.EmployeeId,
                        Date = item.Date,
                        Hash = item.Hash,
                        Accepted = isAccepted,
                        Reason = isAccepted ? null : answer.Reason ?? "rejected",
                        Message = isAccepted ? null : answer.Message,
                        SentAt = DateTime.Now,
                        SentPayload = item.Json,
                        AcceptedPayload = isAccepted ? item.Json : previous?.AcceptedPayload
                    });
                }
            }

            summary.Add($"adjustments: {outgoing.Count - outgoing.Count(o => o.IsDeletion)} sent, {deletedSent} deletions sent, {accepted} accepted, {rejected} rejected{(unanswered > 0 ? $", {unanswered} unanswered" : string.Empty)}");
        }

        public static string AdjustmentKey(int employeeId, DateTime date)
        {
            return $"{employeeId}|{OneCTime.FormatDate(date)}";
        }

        private sealed record OutgoingPunch(int Id, OneCPunchPayload Payload, string Json, string Hash, bool IsDeletion, string? ImageUrl = null);

        private static bool ShouldRetryAdjustment(OneCAdjustmentSyncState state) =>
            !state.Accepted && state.Reason is "no_schedule" or "period_locked" or "write_failed" or "unknown_employee";

        private sealed record OutgoingAdjustment(string Key, int EmployeeId, DateTime Date, OneCAdjustmentPayload Payload, string Json, string Hash, bool IsDeletion);

        #endregion

        #region Helpers

        private sealed record WindowCounts(int Added, int Deleted, int Kept, int Trimmed);

        // Full replace of date-ranged records inside [from, to]: records fully inside are kept when an
        // identical one is wanted and deleted otherwise; records crossing the window edge keep only
        // the part outside it; wanted records not already present are added.
        private static WindowCounts ReplaceInWindow<T>(
            List<T> existing,
            Dictionary<int, List<T>> wanted,
            Func<T, int> employeeOf,
            Func<T, DateTime> startOf,
            Func<T, DateTime> endOf,
            Func<T, T, bool> same,
            DateTime from,
            DateTime to,
            Action<T> delete,
            Action<T, DateTime, DateTime> shrink,
            Action<T, DateTime, DateTime> addPart,
            Action<T> add)
        {
            int added = 0, deleted = 0, kept = 0, trimmed = 0;

            foreach (var record in existing)
            {
                var start = startOf(record).Date;
                var end = endOf(record).Date;
                var remaining = wanted.TryGetValue(employeeOf(record), out var list) ? list : new List<T>();

                if (start >= from && end <= to)
                {
                    var match = remaining.FirstOrDefault(w => same(w, record));
                    if (match != null)
                    {
                        remaining.Remove(match);
                        kept++;
                    }
                    else
                    {
                        delete(record);
                        deleted++;
                    }

                    continue;
                }

                if (start < from && end > to)
                {
                    shrink(record, start, from.AddDays(-1));
                    addPart(record, to.AddDays(1), end);
                }
                else if (start < from)
                {
                    shrink(record, start, from.AddDays(-1));
                }
                else
                {
                    shrink(record, to.AddDays(1), end);
                }

                trimmed++;
            }

            foreach (var record in wanted.Values.SelectMany(list => list))
            {
                add(record);
                added++;
            }

            return new WindowCounts(added, deleted, kept, trimmed);
        }

        private static string Serialize<T>(T value)
        {
            return JsonSerializer.Serialize(value, OneCJson.Options);
        }

        private static string Hash(string json)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        }

        private static string? NormalizePhone(string? value)
        {
            var phone = Clean(value);
            if (phone == null)
                return null;

            var compact = string.Concat(phone.Where(c => !char.IsWhiteSpace(c)));
            if (compact == "+995")
                return null;
            if (compact.Length == 13 && compact.StartsWith("+995", StringComparison.Ordinal) &&
                compact.Skip(4).All(char.IsAsciiDigit))
                return compact[4..];

            return compact;
        }

        private static string? Clean(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        private static bool SameName(string? a, string? b)
        {
            return string.Equals(Clean(a), Clean(b), StringComparison.OrdinalIgnoreCase);
        }

        private static bool SetIfDifferent<T>(T current, T value, Action<T> set)
        {
            if (EqualityComparer<T>.Default.Equals(current, value))
                return false;

            set(value);
            return true;
        }

        #endregion
    }
}
