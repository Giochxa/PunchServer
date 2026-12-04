using Microsoft.Extensions.Configuration;
using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace PunchServerMVC.Services
{
    public class WaybillNameLookupService
    {
        private readonly HttpClient _httpClient;
        private readonly string _endpoint;
        private readonly string _soapAction;

        public WaybillNameLookupService(HttpClient httpClient, IConfiguration configuration)
        {
            _httpClient = httpClient;
            _endpoint = configuration["WaybillApi:Endpoint"] ?? "https://services.rs.ge/WayBillService/WayBillService.asmx";
            _soapAction = configuration["WaybillApi:GetNameFromTinSoapAction"] ?? "http://tempuri.org/get_name_from_tin";
        }

        public async Task<TaxPayerVerificationResult> VerifyAsync(
            string personalId,
            string fullName,
            string? serviceUser,
            string? servicePassword,
            CancellationToken cancellationToken = default)
        {
            personalId = new string((personalId ?? string.Empty).Where(char.IsDigit).ToArray());
            fullName = fullName?.Trim() ?? string.Empty;

            if (personalId.Length != 11)
                return TaxPayerVerificationResult.Invalid("Personal ID must be 11 digits.");

            if (string.IsNullOrWhiteSpace(serviceUser) || string.IsNullOrWhiteSpace(servicePassword))
                return TaxPayerVerificationResult.Error("Waybill service credentials are missing.");

            var body = BuildSoapEnvelope(serviceUser, servicePassword, personalId);
            using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
            {
                Content = new StringContent(body, Encoding.UTF8, "text/xml")
            };
            request.Headers.TryAddWithoutValidation("SOAPAction", $"\"{_soapAction}\"");

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return TaxPayerVerificationResult.Error($"Waybill API returned HTTP {(int)response.StatusCode}.");

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            var apiFullName = ExtractResult(content);
            if (string.IsNullOrWhiteSpace(apiFullName))
                return TaxPayerVerificationResult.NotFound("Personal ID was not found.");

            var displayFullName = PersonalNameMatcher.ToSurnameName(apiFullName);

            if (string.IsNullOrWhiteSpace(fullName))
                return TaxPayerVerificationResult.Found(displayFullName);

            return PersonalNameMatcher.NamesMatch(apiFullName, fullName) ||
                   PersonalNameMatcher.InitialsMatchName(apiFullName, fullName)
                ? TaxPayerVerificationResult.Match(displayFullName)
                : TaxPayerVerificationResult.NameMismatch(displayFullName);
        }

        private static string BuildSoapEnvelope(string serviceUser, string servicePassword, string tin)
        {
            return $@"<?xml version=""1.0"" encoding=""utf-8""?>
<soap:Envelope xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance"" xmlns:xsd=""http://www.w3.org/2001/XMLSchema"" xmlns:soap=""http://schemas.xmlsoap.org/soap/envelope/"">
  <soap:Body>
    <get_name_from_tin xmlns=""http://tempuri.org/"">
      <su>{WebUtility.HtmlEncode(serviceUser)}</su>
      <sp>{WebUtility.HtmlEncode(servicePassword)}</sp>
      <tin>{WebUtility.HtmlEncode(tin)}</tin>
    </get_name_from_tin>
  </soap:Body>
</soap:Envelope>";
        }

        private static string? ExtractResult(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
                return null;

            var document = XDocument.Parse(content);
            var result = document.Descendants()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "get_name_from_tinResult", StringComparison.OrdinalIgnoreCase));

            return result?.Value?.Trim();
        }
    }
}
