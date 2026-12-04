using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PunchServerMVC.Data;
using PunchServerMVC.Models;

namespace PunchServerMVC.Controllers
{
    [Authorize]
    public class NotificationsController : Controller
    {
        private readonly AuthDbContext _db;
        private readonly UserManager<ApplicationUser> _userManager;

        public NotificationsController(AuthDbContext db, UserManager<ApplicationUser> userManager)
        {
            _db = db;
            _userManager = userManager;
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MarkViewed(string scope, string signature)
        {
            if (string.IsNullOrWhiteSpace(scope) || string.IsNullOrWhiteSpace(signature))
                return BadRequest();

            var user = await _userManager.GetUserAsync(User);
            if (user == null)
                return Unauthorized();

            var normalizedScope = scope.Trim();
            var normalizedSignature = signature.Trim();
            if (normalizedScope.Length > 100 || normalizedSignature.Length > 1000)
                return BadRequest();

            var state = await _db.NotificationViewStates
                .FirstOrDefaultAsync(n => n.UserId == user.Id && n.Scope == normalizedScope);

            if (state == null)
            {
                state = new NotificationViewState
                {
                    UserId = user.Id,
                    Scope = normalizedScope
                };
                _db.NotificationViewStates.Add(state);
            }

            state.Signature = normalizedSignature;
            state.ViewedAtUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync();

            return Ok(new { viewed = true });
        }
    }
}
