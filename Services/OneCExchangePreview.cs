using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services
{
    public record OneCPreviewField(string Name, string Before, string After, bool Changed);

    public record OneCPreviewChange(string Category, string Record, string Action, List<OneCPreviewField> Fields);

    public record OneCPreviewResult(OneCSyncRunResult Run, OneCSyncStatus Status, List<OneCPreviewChange> Changes);

    public static class OneCExchangePreview
    {
        public static async Task<OneCPreviewResult> RunAsync(
            IRepository source, HttpClient client, ILogger logger, CancellationToken cancellationToken)
        {
            using var stream = new MemoryStream();
            using var copy = new PunchRepository(stream);
            copy.SaveAdministrationSettings(new AdministrationSettings
            {
                OneCBaseUrl = source.GetAdministrationSettings().OneCBaseUrl
            });
            foreach (var item in source.GetOrganisations()) copy.AddOrganisation(item);
            foreach (var item in source.GetDepartments()) copy.AddDepartment(item);
            foreach (var item in source.GetEmployees()) copy.AddEmployee(item);
            foreach (var item in source.GetTemplates()) copy.AddTemplate(item);
            foreach (var item in source.GetSchedules()) copy.AddSchedule(item);
            foreach (var item in source.GetVacationTypes()) copy.AddVacationType(item);
            foreach (var item in source.GetVacations()) copy.AddVacation(item);
            foreach (var item in source.GetHolidays()) copy.AddHoliday(item);

            var before = Capture(copy);
            var schedulesBefore = new ScheduleSnapshot(copy);
            var absencesBefore = CaptureAbsenceDays(copy);
            var service = new OneCExchangeService(copy, client, new OneCExchangeOptions(), logger);
            var run = await service.RunAsync(preview: true, cancellationToken);
            var changes = new List<OneCPreviewChange>();
            if (run.Succeeded && copy.GetOneCSyncStatus().StartDate.HasValue)
            {
                var after = Capture(copy);
                var absencesAfter = CaptureAbsenceDays(copy);
                if (service.ScheduleWindow is { } window)
                {
                    var absenceDates = absencesBefore.Concat(absencesAfter)
                        .SelectMany(entry => entry.Value.Select(date => (entry.Key.EmployeeId, date)))
                        .ToHashSet();
                    var oldDays = schedulesBefore.Days(window);
                    var newDays = new ScheduleSnapshot(copy).Days(window);
                    // Pair shifts by employee and work date, independent of range splits and database IDs.
                    int index = 0;
                    foreach (var day in oldDays.Select(g => g.Key).Union(newDays.Select(g => g.Key))
                        .OrderBy(k => k.EmployeeId).ThenBy(k => k.Date))
                    {
                        var added = newDays[day].ToList();
                        var removed = new List<Row>();
                        foreach (var row in oldDays[day])
                        {
                            var match = added.FindIndex(r => r.Fingerprint == row.Fingerprint);
                            if (match >= 0) added.RemoveAt(match);
                            else removed.Add(row);
                        }
                        for (int i = 0; i < Math.Max(removed.Count, added.Count); i++)
                        {
                            // Only unmatched old shifts are deletions; keep paired shift edits visible.
                            if (i >= added.Count && absenceDates.Contains(day)) continue;
                            var key = ("Schedule", ++index);
                            if (i < removed.Count) before.Add(key, removed[i]);
                            if (i < added.Count) after.Add(key, added[i]);
                        }
                    }
                }
                foreach (var key in before.Keys.Union(after.Keys))
                {
                    before.TryGetValue(key, out var oldRow);
                    after.TryGetValue(key, out var newRow);
                    if (oldRow?.Fingerprint == newRow?.Fingerprint)
                        continue;

                    var action = oldRow == null ? "Added" : newRow == null ? "Deleted" :
                        oldRow.Active == true && newRow.Active == false ? "Deactivated" : "Updated";
                    using var oldValues = JsonDocument.Parse(oldRow?.Fingerprint ?? "{}");
                    using var newValues = JsonDocument.Parse(newRow?.Fingerprint ?? "{}");
                    var fieldNames = oldValues.RootElement.EnumerateObject().Select(f => f.Name)
                        .Union(newValues.RootElement.EnumerateObject().Select(f => f.Name));
                    var fields = new List<OneCPreviewField>();
                    foreach (var name in fieldNames)
                    {
                        var hasOld = oldValues.RootElement.TryGetProperty(name, out var oldValue);
                        var hasNew = newValues.RootElement.TryGetProperty(name, out var newValue);
                        fields.Add(new OneCPreviewField(name, FormatField(name, oldValue, oldRow), FormatField(name, newValue, newRow),
                            !hasOld || !hasNew || oldValue.GetRawText() != newValue.GetRawText()));
                    }
                    changes.Add(new OneCPreviewChange(key.Category, newRow?.Label ?? oldRow!.Label, action, fields));
                }
                AddAbsenceChanges(absencesBefore, absencesAfter, copy, changes);
            }
            return new OneCPreviewResult(run, copy.GetOneCSyncStatus(), changes);
        }

        private static string FormatField(string name, JsonElement value, Row? row)
        {
            if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                return "-";
            if (name == "PersonalId")
                return "Hidden";
            if (name == "BirthDate")
                return value.GetDateTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (name == "IsActive")
                return value.GetBoolean() ? "Active" : "Inactive";
            if (name == "OrganisationId" && row?.OrganisationName is string organisation)
                return $"{organisation} (#{value})";
            return value.ToString();
        }

        private sealed record Row(string Label, string Fingerprint, bool? Active, string? OrganisationName);

        private sealed class ScheduleSnapshot(IRepository repo)
        {
            private readonly List<Schedule> schedules = repo.GetSchedules().ToList();
            private readonly Dictionary<int, Employee> employees = repo.GetEmployees().ToDictionary(e => e.Id);
            private readonly Dictionary<int, ScheduleTemplate> templates = repo.GetTemplates().ToDictionary(t => t.Id);

            public ILookup<(int EmployeeId, DateTime Date), Row> Days((DateTime From, DateTime To) window)
            {
                var rows = new List<(int EmployeeId, DateTime Date, Row Value)>();
                foreach (var s in schedules.OrderBy(s => s.ShiftStart).ThenBy(s => s.ShiftEnd))
                {
                    var start = s.StartDate.Date < window.From ? window.From : s.StartDate.Date;
                    var end = s.EndDate.Date > window.To ? window.To : s.EndDate.Date;
                    var name = employees.GetValueOrDefault(s.EmployeeId)?.FullName ?? $"Employee #{s.EmployeeId}";
                    var template = s.ScheduleTemplateId is int id ? templates.GetValueOrDefault(id)?.Name : null;
                    for (var date = start; date <= end; date = date.AddDays(1))
                    {
                        if (s.Days is { Count: > 0 } && !s.Days.Contains(date.DayOfWeek)) continue;
                        var day = date.ToString("yyyy-MM-dd");
                        var values = new { s.EmployeeId, StartDate = day, EndDate = day,
                            s.ShiftStart, s.ShiftEnd, s.BreakMinutes, s.ScheduleTemplateId, Template = template, s.ScheduleType };
                        rows.Add((s.EmployeeId, date, new Row($"{name} · {day}", JsonSerializer.Serialize(values), null, null)));
                    }
                }
                return rows.ToLookup(r => (r.EmployeeId, r.Date), r => r.Value);
            }
        }

        private static Dictionary<(string Category, int Id), Row> Capture(IRepository repo)
        {
            var rows = new Dictionary<(string Category, int Id), Row>();
            var employees = repo.GetEmployees().ToDictionary(e => e.Id);
            var types = repo.GetVacationTypes().ToDictionary(t => t.Id);
            var templates = repo.GetTemplates().ToDictionary(t => t.Id);
            var organisations = repo.GetOrganisations().ToDictionary(o => o.Id);

            void Add(string category, int id, string label, object values, bool? active = null, string? organisationName = null) =>
                rows.Add((category, id), new Row(label, JsonSerializer.Serialize(values), active, organisationName));

            foreach (var e in employees.Values)
            {
                var organisation = e.OrganisationId is int id ? organisations.GetValueOrDefault(id)?.Name : null;
                Add("Employee", e.Id, $"#{e.Id} {e.FullName}",
                    new { e.FullName, e.TimesheetNumber, e.PersonalId, e.BirthDate, e.TelephoneNumber, e.Email,
                        e.OrganisationId, e.Position,
                        EmploymentStartDate = e.EmploymentStartDate?.ToString("yyyy-MM-dd"),
                        EmploymentEndDate = e.EmploymentEndDate?.ToString("yyyy-MM-dd"), e.IsActive, e.OneCVacationLeft }, e.IsActive, organisation);
            }
            foreach (var h in repo.GetHolidays())
                Add("Holiday", h.Id, $"{h.Date:yyyy-MM-dd}", new { Date = h.Date.ToString("yyyy-MM-dd"), h.Name, h.IsActive });
            foreach (var t in templates.Values)
                Add("Schedule template", t.Id, $"#{t.Id} {t.Name}", new { t.Name, t.Type, t.OneCCode });
            foreach (var t in types.Values)
                Add("Absence type", t.Id, $"#{t.Id} {t.Name}",
                    new { t.Name, t.Abbreviation, t.OneCCode, t.IntegrationValue });
            foreach (var o in organisations.Values)
                Add("Organisation", o.Id, $"#{o.Id} {o.Name}", new { o.Name, o.OrganisationNumber, o.OneCCode });
            return rows;
        }

        private static Dictionary<(int EmployeeId, int TypeId), HashSet<DateTime>> CaptureAbsenceDays(IRepository repo)
        {
            var employees = repo.GetEmployees().ToDictionary(e => e.Id);
            var departments = repo.GetDepartments();
            var holidays = repo.GetHolidays().Where(h => h.IsActive).ToList();
            var coverage = new Dictionary<(int EmployeeId, int TypeId), HashSet<DateTime>>();

            foreach (var vacation in repo.GetVacations().Where(v => v.IsActive))
            {
                if (!employees.TryGetValue(vacation.EmployeeId, out var employee))
                    continue;

                var days = vacation.VacationDays ?? VacationDayCalculator.CalculateVacationDays(
                    employee, departments, holidays, vacation.StartDate, vacation.EndDate);
                var key = (vacation.EmployeeId, vacation.VacationTypeId);
                if (!coverage.TryGetValue(key, out var dates))
                    coverage[key] = dates = new HashSet<DateTime>();

                dates.UnionWith(VacationDayCalculator.GetVacationExportDates(
                    employee, departments, holidays, vacation.StartDate, vacation.EndDate, days));
            }
            return coverage;
        }

        private static void AddAbsenceChanges(
            Dictionary<(int EmployeeId, int TypeId), HashSet<DateTime>> before,
            Dictionary<(int EmployeeId, int TypeId), HashSet<DateTime>> after,
            IRepository repo,
            List<OneCPreviewChange> changes)
        {
            var employees = repo.GetEmployees().ToDictionary(e => e.Id);
            var types = repo.GetVacationTypes().ToDictionary(t => t.Id);
            var empty = new HashSet<DateTime>();

            foreach (var key in before.Keys.Union(after.Keys))
            {
                var oldDates = before.GetValueOrDefault(key) ?? empty;
                var newDates = after.GetValueOrDefault(key) ?? empty;
                var employee = employees.GetValueOrDefault(key.EmployeeId)?.FullName ?? $"Employee #{key.EmployeeId}";
                var type = types.GetValueOrDefault(key.TypeId)?.Name ?? $"Type #{key.TypeId}";
                AddPeriods(oldDates.Except(newDates), "Deleted", employee, type, changes);
                AddPeriods(newDates.Except(oldDates), "Added", employee, type, changes);
            }
        }

        private static void AddPeriods(IEnumerable<DateTime> dates, string action, string employee, string type,
            List<OneCPreviewChange> changes)
        {
            // Group consecutive changed dates without including days whose coverage is unchanged.
            foreach (var period in dates.OrderBy(d => d).Select((date, index) => (date, index))
                         .GroupBy(item => item.date.Ticks / TimeSpan.TicksPerDay - item.index))
            {
                var first = period.First().date;
                var last = period.Last().date;
                var range = first == last ? $"{first:yyyy-MM-dd}" : $"{first:yyyy-MM-dd} - {last:yyyy-MM-dd}";
                var value = $"{range} | {type} | {period.Count()} day(s)";
                var added = action == "Added";
                changes.Add(new OneCPreviewChange("Absence", employee, action, new List<OneCPreviewField>
                {
                    new("Vacation period", added ? "-" : value, added ? value : "-", true)
                }));
            }
        }
    }
}
