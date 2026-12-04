using PunchServerMVC.Data;
using PunchServerMVC.Models;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace PunchServerMVC.Services
{
    public class EmployeePersonalIdVerificationService
    {
        private readonly IRepository _repo;
        private readonly TaxPayerPublicInfoService _taxPayerPublicInfoService;
        private readonly WaybillNameLookupService _waybillNameLookupService;

        public EmployeePersonalIdVerificationService(
            IRepository repo,
            TaxPayerPublicInfoService taxPayerPublicInfoService,
            WaybillNameLookupService waybillNameLookupService)
        {
            _repo = repo;
            _taxPayerPublicInfoService = taxPayerPublicInfoService;
            _waybillNameLookupService = waybillNameLookupService;
        }

        public async Task<TaxPayerVerificationResult> VerifyAndApplyAsync(Employee employee, CancellationToken cancellationToken = default)
        {
            var result = await VerifyAsync(employee.PersonalId, employee.FullName, cancellationToken);
            Apply(employee, result);
            return result;
        }

        public async Task<TaxPayerVerificationResult> VerifyAsync(string personalId, string fullName, CancellationToken cancellationToken = default)
        {
            var settings = _repo.GetAdministrationSettings();
            TaxPayerVerificationResult? lastResult = null;

            if (settings.EmployeeValidationTaxPayerPublicInfoEnabled)
            {
                lastResult = await _taxPayerPublicInfoService.VerifyAsync(personalId, fullName, cancellationToken);
                if (lastResult.Success)
                    return lastResult;
            }

            if (settings.EmployeeValidationWaybillEnabled)
            {
                var waybillResult = await _waybillNameLookupService.VerifyAsync(
                    personalId,
                    fullName,
                    settings.EmployeeValidationWaybillServiceUser,
                    settings.EmployeeValidationWaybillServicePassword,
                    cancellationToken);

                if (waybillResult.Success || lastResult == null)
                    return waybillResult;

                if (lastResult.Status is "notFound" or "error")
                    return waybillResult;
            }

            return lastResult ?? TaxPayerVerificationResult.Error("Employee ID validation is disabled.");
        }

        public static void Apply(Employee employee, TaxPayerVerificationResult result)
        {
            employee.PersonalIdVerificationStatus = result.Status;
            employee.PersonalIdVerificationApiFullName = result.ApiFullName;
            employee.PersonalIdVerifiedAt = DateTime.Now;
        }

        public static bool NeedsVerification(Employee employee)
        {
            return string.IsNullOrWhiteSpace(employee.PersonalIdVerificationStatus);
        }

        public static bool IdentityChanged(Employee current, Employee updated)
        {
            return !string.Equals(current.PersonalId, updated.PersonalId, StringComparison.Ordinal) ||
                   !string.Equals(current.FullName, updated.FullName, StringComparison.Ordinal);
        }
    }
}
