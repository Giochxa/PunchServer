using System.ComponentModel.DataAnnotations;

namespace PunchServerMVC.Models.ViewModels
{
    public class ResetUserPasswordViewModel
    {
        public string UserId { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string PersonalId { get; set; } = string.Empty;

        [Required(ErrorMessageResourceType = typeof(ValidationMessages), ErrorMessageResourceName = nameof(ValidationMessages.NewTemporaryPasswordRequired))]
        [DataType(DataType.Password)]
        [Display(Name = "New temporary password")]
        public string NewPassword { get; set; } = string.Empty;

        [Required(ErrorMessageResourceType = typeof(ValidationMessages), ErrorMessageResourceName = nameof(ValidationMessages.ConfirmTemporaryPasswordRequired))]
        [DataType(DataType.Password)]
        [Compare(nameof(NewPassword), ErrorMessageResourceType = typeof(ValidationMessages), ErrorMessageResourceName = nameof(ValidationMessages.PasswordConfirmationMismatch))]
        [Display(Name = "Confirm temporary password")]
        public string ConfirmPassword { get; set; } = string.Empty;
    }
}
