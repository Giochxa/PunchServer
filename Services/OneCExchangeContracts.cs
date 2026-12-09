using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PunchServerMVC.Services
{
    // Request and response bodies of the 1C HTTP service "punch" (docs/1c-exchange.md).
    public static class OneCJson
    {
        public static readonly JsonSerializerOptions Options = CreateOptions();

        private static JsonSerializerOptions CreateOptions()
        {
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                DefaultIgnoreCondition = JsonIgnoreCondition.Never
            };
            options.Converters.Add(new LenientStringConverter());
            return options;
        }

        // 1C writes codes as strings, but accept a bare number as well rather than failing the run.
        private sealed class LenientStringConverter : JsonConverter<string>
        {
            public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                return reader.TokenType switch
                {
                    JsonTokenType.String => reader.GetString(),
                    JsonTokenType.Number => reader.TryGetInt64(out var integer)
                        ? integer.ToString(CultureInfo.InvariantCulture)
                        : reader.GetDecimal().ToString(CultureInfo.InvariantCulture),
                    JsonTokenType.True => "true",
                    JsonTokenType.False => "false",
                    JsonTokenType.Null => null,
                    _ => throw new JsonException($"Unexpected token {reader.TokenType} for a string value.")
                };
            }

            public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
            {
                writer.WriteStringValue(value);
            }
        }
    }

    public class OneCRemoteSettings
    {
        public bool? Enabled { get; set; }
        public string? StartDate { get; set; }
        public string? LockDate { get; set; }
        public string? SyncFrom { get; set; }
        public string? SyncTo { get; set; }
        public bool? LoadPhotos { get; set; }
        public string? ServerTime { get; set; }
    }

    public class OneCError
    {
        public string? Error { get; set; }
        public string? Message { get; set; }
    }

    public class OneCOrganizationsResponse
    {
        public List<OneCOrganization>? Organizations { get; set; }
    }

    public class OneCOrganization
    {
        public string? Code { get; set; }
        public string? TaxId { get; set; }
        public string? Name { get; set; }
    }

    public class OneCEmployeesResponse
    {
        public List<OneCEmployee>? Employees { get; set; }
        public List<OneCEmployeeProblemItem>? Problems { get; set; }
    }

    public class OneCEmployee
    {
        public string? Code { get; set; }
        public string? PersonalId { get; set; }
        public string? FullName { get; set; }
        public string? BirthDate { get; set; }
        public string? Gender { get; set; }
        public string? Phone { get; set; }
        public string? Email { get; set; }
        public string? OrganizationCode { get; set; }
        public string? Position { get; set; }
        public string? HireDate { get; set; }
        public string? DismissalDate { get; set; }
        public decimal? VacationLeft { get; set; }
    }

    public class OneCEmployeeProblemItem
    {
        public string? Code { get; set; }
        public string? FullName { get; set; }
        public string? PersonalId { get; set; }
        public string? Reason { get; set; }
    }

    public class OneCScheduleTemplatesResponse
    {
        public List<OneCScheduleTemplate>? Templates { get; set; }
    }

    public class OneCScheduleTemplate
    {
        public string? Code { get; set; }
        public string? Name { get; set; }
        public string? Type { get; set; }
        public bool? Supplementary { get; set; }
    }

    public class OneCSchedulesResponse
    {
        public string? From { get; set; }
        public string? To { get; set; }
        public List<OneCScheduleItem>? Schedules { get; set; }
    }

    public class OneCScheduleItem
    {
        public string? EmployeeCode { get; set; }
        public string? Date { get; set; }
        public string? TemplateCode { get; set; }
        public string? Type { get; set; }
        public string? Start { get; set; }
        public string? End { get; set; }
        public decimal? BreakMinutes { get; set; }
    }

    public class OneCAbsenceTypesResponse
    {
        public List<OneCAbsenceType>? Types { get; set; }
    }

    public class OneCAbsenceType
    {
        public string? Code { get; set; }
        public string? Name { get; set; }
        public string? Abbreviation { get; set; }
        public string? Kind { get; set; }
        public bool? Paid { get; set; }
        public bool? ReducesVacationBalance { get; set; }
    }

    public class OneCAbsencesResponse
    {
        public string? From { get; set; }
        public string? To { get; set; }
        public List<OneCAbsence>? Absences { get; set; }
    }

    public class OneCAbsence
    {
        public string? EmployeeCode { get; set; }
        public string? TypeCode { get; set; }
        public string? StartDate { get; set; }
        public string? EndDate { get; set; }
        public decimal? Days { get; set; }
    }

    public class OneCHolidaysResponse
    {
        public string? From { get; set; }
        public string? To { get; set; }
        public List<string>? Holidays { get; set; }
    }

    public class OneCPunchPayload
    {
        public string Id { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public string Time { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public string? CreatedAt { get; set; }
        public string? UpdatedAt { get; set; }
        public bool Manual { get; set; }
        public bool Edited { get; set; }
        public bool AutoPunchOut { get; set; }
        public string? Comment { get; set; }
        public string? PhotoUrl { get; set; }
        public bool Deleted { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Photo { get; set; }
    }

    public class OneCPunchesRequest
    {
        public List<OneCPunchPayload> Punches { get; set; } = new();
    }

    public class OneCPunchesResponse
    {
        public List<OneCPunchResult>? Results { get; set; }
    }

    public class OneCPunchResult
    {
        public string? Id { get; set; }
        public bool? Accepted { get; set; }
        public string? Reason { get; set; }
        public string? Message { get; set; }
    }

    public class OneCAdjustmentPayload
    {
        public string EmployeeCode { get; set; } = string.Empty;
        public string Date { get; set; } = string.Empty;
        public int OvertimeHours { get; set; }
        public int LateHours { get; set; }
        public bool Deleted { get; set; }
    }

    public class OneCAdjustmentsRequest
    {
        public List<OneCAdjustmentPayload> Adjustments { get; set; } = new();
    }

    public class OneCAdjustmentsResponse
    {
        public List<OneCAdjustmentResult>? Results { get; set; }
    }

    public class OneCAdjustmentResult
    {
        public string? EmployeeCode { get; set; }
        public string? Date { get; set; }
        public bool? Accepted { get; set; }
        public string? Reason { get; set; }
        public string? Message { get; set; }
    }
}
