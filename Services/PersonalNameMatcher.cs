using System;
using System.Globalization;
using System.Linq;
using System.Text;

namespace PunchServerMVC.Services
{
    public static class PersonalNameMatcher
    {
        public static bool NamesMatch(string? left, string? right)
        {
            return NormalizeNameForComparison(left) == NormalizeNameForComparison(right);
        }

        public static bool InitialsMatchName(string? initialsValue, string? fullName)
        {
            var initials = GetInitials(initialsValue);
            var nameInitials = GetInitials(fullName);

            return initials.Length > 0 &&
                   initials.Length == nameInitials.Length &&
                   initials.OrderBy(ch => ch).SequenceEqual(nameInitials.OrderBy(ch => ch));
        }

        public static string ToSurnameName(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            var tokens = value
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToArray();

            if (tokens.Length != 2)
                return value.Trim();

            return $"{tokens[1]} {tokens[0]}";
        }

        private static string NormalizeNameForComparison(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            return string.Join(
                " ",
                value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(NormalizeNameToken)
                    .Where(token => token.Length > 0)
                    .OrderBy(token => token, StringComparer.Ordinal));
        }

        private static string NormalizeNameToken(string value)
        {
            var builder = new StringBuilder(value.Length);
            foreach (var ch in value.ToUpperInvariant().Normalize(NormalizationForm.FormC))
                if (char.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                    builder.Append(ch);

            return builder.ToString();
        }

        private static char[] GetInitials(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return Array.Empty<char>();

            return value
                .Split(new[] { ' ', '.', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(NormalizeNameToken)
                .Where(token => token.Length > 0)
                .Select(token => token[0])
                .ToArray();
        }
    }
}
