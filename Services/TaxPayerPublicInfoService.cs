using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PunchServerMVC.Services
{
    public class TaxPayerPublicInfoService
    {
        private readonly HttpClient _httpClient;
        private readonly string _endpoint;

        public TaxPayerPublicInfoService(HttpClient httpClient, IConfiguration configuration)
        {
            _httpClient = httpClient;
            _endpoint = configuration["TaxPayerPublicInfo:Endpoint"] ?? "https://xdata.rs.ge/TaxPayer/RSPublicInfo";
        }

        public async Task<TaxPayerVerificationResult> VerifyAsync(string personalId, string fullName, CancellationToken cancellationToken = default)
        {
            personalId = new string((personalId ?? string.Empty).Where(char.IsDigit).ToArray());
            fullName = fullName?.Trim() ?? string.Empty;

            if (personalId.Length != 11)
                return TaxPayerVerificationResult.Invalid("Personal ID must be 11 digits.");

            using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
            {
                Content = JsonContent.Create(new TaxPayerRequest { IdentCode = personalId })
            };

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return TaxPayerVerificationResult.Error($"Taxpayer API returned HTTP {(int)response.StatusCode}.");
            }

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            var record = ParseFirstTaxPayerInfo(content);
            if (record == null)
                return TaxPayerVerificationResult.NotFound("Personal ID was not found.");

            var displayFullName = PersonalNameMatcher.ToSurnameName(record.FullName);

            if (string.IsNullOrWhiteSpace(fullName))
                return TaxPayerVerificationResult.Found(displayFullName);

            var namesMatch = PersonalNameMatcher.NamesMatch(record.FullName, fullName);
            return namesMatch
                ? TaxPayerVerificationResult.Match(displayFullName)
                : TaxPayerVerificationResult.NameMismatch(displayFullName);
        }

        private static TaxPayerInfo? ParseFirstTaxPayerInfo(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
                return null;

            using var document = JsonDocument.Parse(content);
            if (document.RootElement.ValueKind == JsonValueKind.Array)
            {
                return document.RootElement
                    .EnumerateArray()
                    .Select(ReadTaxPayerInfo)
                    .FirstOrDefault(info => !string.IsNullOrWhiteSpace(info?.FullName));
            }

            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                var single = ReadTaxPayerInfo(document.RootElement);
                if (!string.IsNullOrWhiteSpace(single.FullName))
                    return single;
            }

            return null;
        }

        private static TaxPayerInfo ReadTaxPayerInfo(JsonElement element)
        {
            return new TaxPayerInfo
            {
                FullName = element.TryGetProperty("FullName", out var fullName) && fullName.ValueKind == JsonValueKind.String
                    ? fullName.GetString()
                    : null
            };
        }

        private sealed class TaxPayerRequest
        {
            public string IdentCode { get; set; } = string.Empty;
        }

        private sealed class TaxPayerInfo
        {
            public string? FullName { get; set; }
        }
    }

    public class TaxPayerVerificationResult
    {
        private TaxPayerVerificationResult(bool success, string status, string message, string? apiFullName = null)
        {
            Success = success;
            Status = status;
            Message = message;
            ApiFullName = apiFullName;
        }

        public bool Success { get; }
        public string Status { get; }
        public string Message { get; }
        public string? ApiFullName { get; }

        public static TaxPayerVerificationResult Match(string apiFullName) =>
            new(true, "match", "Personal ID and full name match.", apiFullName);

        public static TaxPayerVerificationResult Found(string apiFullName) =>
            new(true, "found", "Full name was found.", apiFullName);

        public static TaxPayerVerificationResult NameMismatch(string apiFullName) =>
            new(false, "mismatch", "Personal ID was found, but the full name does not match.", apiFullName);

        public static TaxPayerVerificationResult NotFound(string message) =>
            new(false, "notFound", message);

        public static TaxPayerVerificationResult Invalid(string message) =>
            new(false, "invalid", message);

        public static TaxPayerVerificationResult Error(string message) =>
            new(false, "error", message);
    }
}
