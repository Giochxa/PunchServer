using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using PunchServer;
using PunchServerMVC.Models;
using PunchServerMVC.Models.ViewModels;
using PunchServerMVC.Services;

namespace PunchServerMVC.Controllers
{
    public class AccountController : Controller
    {
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IStringLocalizer<SharedResource> _localizer;
        private readonly UserSessionService _userSessionService;

        public AccountController(
            SignInManager<ApplicationUser> signInManager,
            UserManager<ApplicationUser> userManager,
            IStringLocalizer<SharedResource> localizer,
            UserSessionService userSessionService)
        {
            _signInManager = signInManager;
            _userManager = userManager;
            _localizer = localizer;
            _userSessionService = userSessionService;
        }

        [AllowAnonymous]
        public IActionResult Login(string? returnUrl = null)
        {
            if (User.Identity?.IsAuthenticated == true)
                return RedirectToLocal(returnUrl);

            return View(new LoginViewModel { ReturnUrl = returnUrl });
        }

        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Login(LoginViewModel model)
        {
            if (!ModelState.IsValid)
                return View(model);

            var user = await _userManager.FindByNameAsync(model.PersonalId.Trim());
            if (user == null)
            {
                ModelState.AddModelError(string.Empty, _localizer["InvalidLoginAttempt"]);
                return View(model);
            }

            if (!user.IsActive)
            {
                ModelState.AddModelError(string.Empty, _localizer["InactiveUserLogin"]);
                return View(model);
            }

            var result = await _signInManager.PasswordSignInAsync(
                user,
                model.Password,
                isPersistent: model.RememberMe,
                lockoutOnFailure: true);

            if (result.Succeeded)
            {
                await _userSessionService.StartSessionAsync(user);

                if (user.MustChangePassword)
                    return RedirectToAction(nameof(ChangePassword), new { returnUrl = model.ReturnUrl });

                return RedirectToLocal(model.ReturnUrl);
            }

            if (result.IsLockedOut)
                ModelState.AddModelError(string.Empty, _localizer["UserTemporarilyLockedOut"]);
            else
                ModelState.AddModelError(string.Empty, _localizer["InvalidLoginAttempt"]);

            return View(model);
        }

        [Authorize]
        public IActionResult ChangePassword(string? returnUrl = null)
        {
            ViewBag.ReturnUrl = returnUrl;
            return View(new ChangePasswordViewModel());
        }

        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangePassword(ChangePasswordViewModel model, string? returnUrl = null)
        {
            ViewBag.ReturnUrl = returnUrl;
            if (!ModelState.IsValid)
                return View(model);

            var user = await _userManager.GetUserAsync(User);
            if (user == null)
                return Challenge();

            var result = await _userManager.ChangePasswordAsync(user, model.CurrentPassword, model.NewPassword);
            if (!result.Succeeded)
            {
                foreach (var error in result.Errors)
                    ModelState.AddModelError(string.Empty, LocalizeIdentityError(error.Description));

                return View(model);
            }

            user.MustChangePassword = false;
            await _userManager.UpdateAsync(user);
            await _signInManager.RefreshSignInAsync(user);
            return RedirectToLocal(returnUrl);
        }

        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            await _userSessionService.MarkCurrentSessionLoggedOutAsync();
            await _signInManager.SignOutAsync();
            return RedirectToAction(nameof(Login));
        }

        private IActionResult RedirectToLocal(string? returnUrl)
        {
            if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
                return Redirect(returnUrl);

            return RedirectToAction("Dashboard", "Home");
        }

        private string LocalizeIdentityError(string description)
        {
            var localized = _localizer[description];
            return localized.ResourceNotFound ? description : localized.Value;
        }
    }
}
