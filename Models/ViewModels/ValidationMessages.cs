using System;
using System.Globalization;

namespace PunchServerMVC.Models.ViewModels
{
    public static class ValidationMessages
    {
        public static string NewPasswordConfirmationMismatch =>
            IsGeorgian()
                ? "ახალი პაროლი და განმეორებული პაროლი არ ემთხვევა."
                : "The new password and confirmation password do not match.";

        public static string PasswordRequired =>
            IsGeorgian()
                ? "პაროლის ველი აუცილებელია."
                : "The Password field is required.";

        public static string PersonalIdRequired =>
            IsGeorgian()
                ? "\u10de\u10d8\u10e0\u10d0\u10d3\u10d8 \u10dc\u10dd\u10db\u10e0\u10d8\u10e1 \u10d5\u10d4\u10da\u10d8 \u10d0\u10e3\u10ea\u10d8\u10da\u10d4\u10d1\u10d4\u10da\u10d8\u10d0."
                : "The Personal ID field is required.";

        public static string NewTemporaryPasswordRequired =>
            IsGeorgian()
                ? "ახალი დროებითი პაროლის ველი აუცილებელია."
                : "The New temporary password field is required.";

        public static string ConfirmTemporaryPasswordRequired =>
            IsGeorgian()
                ? "დროებითი პაროლის გამეორების ველი აუცილებელია."
                : "The Confirm temporary password field is required.";

        public static string PasswordConfirmationMismatch =>
            IsGeorgian()
                ? "პაროლი და განმეორებული პაროლი არ ემთხვევა."
                : "The password and confirmation password do not match.";

        private static bool IsGeorgian()
        {
            return CultureInfo.CurrentUICulture.Name.Equals("ka-GE", StringComparison.OrdinalIgnoreCase)
                || CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ka", StringComparison.OrdinalIgnoreCase);
        }
    }
}
