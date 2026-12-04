using System;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace PunchServerMVC.Controllers
{
    [AllowAnonymous]
    public class LanguageController : Controller
    {
        private const string LanguageCookieName = "PunchServer.Language";

        public IActionResult SetLanguage(string culture, string? returnUrl = null)
        {
            var safeCulture = culture is "ka-GE" or "en" ? culture : "en";

            Response.Cookies.Append(
                LanguageCookieName,
                safeCulture,
                new CookieOptions
                {
                    Expires = DateTimeOffset.UtcNow.AddYears(1),
                    IsEssential = true,
                    SameSite = SameSiteMode.Lax
                });

            if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
                return LocalRedirect(returnUrl);

            return RedirectToAction("Dashboard", "Home");
        }
    }
}
