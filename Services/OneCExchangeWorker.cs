using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServerMVC.Services
{
    // Lets the Settings page ask for an immediate run and see whether one is in progress.
    public class OneCExchangeCoordinator
    {
        private readonly SemaphoreSlim _wake = new(0, 1);
        private readonly object _gate = new();
        private bool _running;
        internal record Request(OneCResyncFilter Filter, string Actor, string Confirmation);
        private Request? _pending;

        public bool IsRunning { get { lock (_gate) return _running || _pending != null; } }

        public bool QueueResync(OneCResyncFilter filter, string actor, string confirmation)
        {
            lock (_gate)
            {
                if (_running || _pending != null) return false;
                _pending = new Request(filter, actor, confirmation);
            }
            RequestRun();
            return true;
        }

        internal Request? BeginRun()
        {
            lock (_gate)
            {
                _running = true;
                var request = _pending;
                _pending = null;
                return request;
            }
        }

        public void RequestRun()
        {
            try
            {
                _wake.Release();
            }
            catch (SemaphoreFullException)
            {
                // A run is already requested.
            }
        }

        internal Task<bool> WaitForRequestAsync(TimeSpan timeout, CancellationToken cancellationToken)
        {
            return _wake.WaitAsync(timeout, cancellationToken);
        }

        internal void EndRun()
        {
            lock (_gate) _running = false;
        }
    }

    // Runs the 1C exchange every OneCSyncIntervalMinutes while it is switched on. One loop, so two runs never overlap.
    public class OneCExchangeWorker : BackgroundService
    {
        public const string HttpClientName = "OneCExchange";
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

        private readonly ILogger<OneCExchangeWorker> _logger;
        private readonly IRepository _repo;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly OneCExchangeCoordinator _coordinator;
        private readonly OneCExchangeOptions _options;

        public OneCExchangeWorker(
            ILogger<OneCExchangeWorker> logger,
            IRepository repo,
            IHttpClientFactory httpClientFactory,
            IServiceScopeFactory scopeFactory,
            OneCExchangeCoordinator coordinator,
            IWebHostEnvironment env,
            IConfiguration configuration)
        {
            _logger = logger;
            _repo = repo;
            _httpClientFactory = httpClientFactory;
            _scopeFactory = scopeFactory;
            _coordinator = coordinator;
            _options = BuildOptions(env, configuration);
        }

        internal static OneCExchangeOptions BuildOptions(IWebHostEnvironment env, IConfiguration configuration)
        {
            var httpPort = configuration.GetValue<int?>("Server:HttpPort") ?? 5067;
            return new OneCExchangeOptions
            {
                PunchImagesFolder = System.IO.Path.Combine(env.WebRootPath ?? System.IO.Path.Combine(env.ContentRootPath, "wwwroot"), "punch_images"),
                DefaultPhotoBaseUrl = $"http://{Environment.MachineName}:{httpPort}"
            };
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                bool requested;
                try
                {
                    requested = await _coordinator.WaitForRequestAsync(PollInterval, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                try
                {
                    var settings = _repo.GetAdministrationSettings();
                    var status = _repo.GetOneCSyncStatus();
                    var lastStarted = status.LastRunStartedAt;
                    var interval = TimeSpan.FromMinutes(Math.Max(1, settings.OneCSyncIntervalMinutes));
                    var due = requested || !lastStarted.HasValue || DateTime.Now - lastStarted.Value >= interval;
                    if (!requested && (!settings.OneCExchangeEnabled ||
                        (!due && !OneCExchangeService.NightlyDue(settings, status, OneCExchangeService.TbilisiNow))))
                        continue;

                    await RunOnceAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "1C exchange worker failed.");
                }
            }
        }

        private async Task RunOnceAsync(CancellationToken stoppingToken)
        {
            var request = _coordinator.BeginRun();
            try
            {
                using var client = _httpClientFactory.CreateClient(HttpClientName);
                var service = new OneCExchangeService(_repo, client, _options, _logger);
                if (request != null)
                {
                    await service.ResyncAsync(request.Filter, request.Actor, request.Confirmation, false, stoppingToken);
                    return;
                }
                var settings = _repo.GetAdministrationSettings();
                if (!settings.OneCExchangeEnabled) return;
                var now = OneCExchangeService.TbilisiNow;
                if (OneCExchangeService.NightlyDue(settings, _repo.GetOneCSyncStatus(), now))
                {
                    var filter = new OneCResyncFilter {
                        Month = now.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture),
                        Punches = true, Adjustments = true
                    };
                    await service.ResyncAsync(filter, "System", null, true, stoppingToken);
                }
                else
                {
                    var result = await service.RunAsync(stoppingToken);
                    if (result.ChangedEmployeeIds.Count > 0)
                        await SyncEmployeeLoginsAsync(result);
                }
            }
            finally
            {
                _coordinator.EndRun();
            }
        }

        // Keeps login name, full name and active flag of employee logins in step with what the sync changed.
        private async Task SyncEmployeeLoginsAsync(OneCSyncRunResult result)
        {
            using var scope = _scopeFactory.CreateScope();
            var userSync = scope.ServiceProvider.GetRequiredService<EmployeeUserSyncService>();
            var employees = _repo.GetEmployees()
                .Where(e => result.ChangedEmployeeIds.Contains(e.Id))
                .ToList();

            foreach (var employee in employees)
            {
                try
                {
                    await userSync.SyncEmployeeAsync(employee);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not sync the login of employee {EmployeeId} after the 1C exchange.", employee.Id);
                }
            }
        }
    }
}
