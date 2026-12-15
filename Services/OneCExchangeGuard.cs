using System;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using PunchServer;
using PunchServerMVC.Data;

namespace PunchServerMVC.Services
{
    // Read by views to hide the buttons that edit data owned by 1C while the exchange is on.
    public class OneCExchangeState
    {
        private readonly IRepository _repo;

        public OneCExchangeState(IRepository repo)
        {
            _repo = repo;
        }

        public bool Enabled => _repo.GetAdministrationSettings().OneCExchangeEnabled;

        public const string PayrollLockedPopupKey = "OneCPayrollLockedPopup";

        public static IActionResult ShowPayrollLockedPopup(Controller controller, IActionResult fallback)
        {
            controller.TempData[PayrollLockedPopupKey] = true;
            var request = controller.Request;
            if (Uri.TryCreate(request.Headers.Referer.ToString(), UriKind.Absolute, out var referer) &&
                string.Equals(referer.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(referer.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(referer.AbsolutePath, request.Path.Value, StringComparison.OrdinalIgnoreCase) &&
                controller.Url.IsLocalUrl(referer.PathAndQuery))
            {
                return controller.LocalRedirect(referer.PathAndQuery);
            }

            return fallback;
        }

        public static bool IsAdjustmentDateLocked(IRepository repo, DateTime date)
        {
            return repo.GetAdministrationSettings().OneCExchangeEnabled &&
                   repo.GetOneCSyncStatus().LockDate is DateTime lockDate &&
                   date.Date <= lockDate.Date;
        }
    }

    // Refuses an action that edits data owned by 1C while the exchange is on. Forms get the message in
    // TempData["Error"] and go back to the page they came from; AJAX callers get 409 with the message.
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false)]
    public class BlockedWhileOneCExchangeOnAttribute : Attribute, IActionFilter
    {
        public const string MessageKey = "OneCExchangeReadOnly";

        public string FallbackController { get; set; } = "Home";
        public string FallbackAction { get; set; } = "Dashboard";
        public string? FallbackActiveTab { get; set; }

        public void OnActionExecuting(ActionExecutingContext context)
        {
            var services = context.HttpContext.RequestServices;
            if (!services.GetRequiredService<IRepository>().GetAdministrationSettings().OneCExchangeEnabled)
                return;

            var message = services.GetRequiredService<IStringLocalizer<SharedResource>>()[MessageKey].Value;
            var request = context.HttpContext.Request;
            var isAjax = string.Equals(request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.OrdinalIgnoreCase) ||
                         request.Headers.Accept.ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase);
            if (isAjax)
            {
                context.Result = new ConflictObjectResult(new { success = false, message });
                return;
            }

            var tempData = services.GetRequiredService<ITempDataDictionaryFactory>().GetTempData(context.HttpContext);
            tempData["Error"] = message;

            var referer = request.Headers.Referer.ToString();
            if (Uri.TryCreate(referer, UriKind.Absolute, out var refererUri) &&
                string.Equals(refererUri.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(refererUri.AbsolutePath, request.Path.Value, StringComparison.OrdinalIgnoreCase))
            {
                context.Result = new LocalRedirectResult(refererUri.PathAndQuery);
                return;
            }

            context.Result = FallbackActiveTab == null
                ? new RedirectToActionResult(FallbackAction, FallbackController, null)
                : new RedirectToActionResult(FallbackAction, FallbackController, new { activeTab = FallbackActiveTab });
        }

        public void OnActionExecuted(ActionExecutedContext context)
        {
        }
    }
}
