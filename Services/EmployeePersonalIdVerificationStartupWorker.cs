using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PunchServerMVC.Data;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PunchServerMVC.Services
{
    public class EmployeePersonalIdVerificationStartupWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;

        public EmployeePersonalIdVerificationStartupWorker(IServiceScopeFactory scopeFactory)
        {
            _scopeFactory = scopeFactory;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

            using var scope = _scopeFactory.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IRepository>();
            var verifier = scope.ServiceProvider.GetRequiredService<EmployeePersonalIdVerificationService>();

            foreach (var employee in repo.GetEmployees().Where(EmployeePersonalIdVerificationService.NeedsVerification).ToList())
            {
                if (stoppingToken.IsCancellationRequested)
                    break;

                try
                {
                    await verifier.VerifyAndApplyAsync(employee, stoppingToken);
                    repo.UpdateEmployee(employee);
                }
                catch
                {
                    employee.PersonalIdVerificationStatus = "error";
                    employee.PersonalIdVerifiedAt = DateTime.Now;
                    repo.UpdateEmployee(employee);
                }
            }
        }
    }
}
