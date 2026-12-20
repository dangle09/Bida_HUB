using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace QuanLyQuanBida.Utilities
{
    /// <summary>
    /// Thư viện tiện ích kiểm lỗi dữ liệu, chuẩn hóa chuỗi, băm bảo mật và định dạng chứng từ (MVC Y1 &amp; Y2).
    /// </summary>
    public static class ValidationUtility
    {
        private static readonly Regex PhoneRegex = new(@"^0\d{8,11}$", RegexOptions.Compiled);
        private static readonly Regex EmailRegex = new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled);

        public static string CleanText(string? input)
        {
            return string.IsNullOrWhiteSpace(input) ? string.Empty : Regex.Replace(input.Trim(), @"\s+", " ");
        }

        public static string Truncate(string? input, int maxLength)
        {
            var cleaned = CleanText(input);
            if (cleaned.Length <= maxLength) return cleaned;
            return cleaned[..maxLength];
        }

        public static string NormalizeCode(string? input, int maxLength = 20)
        {
            var code = CleanText(input).Replace(" ", "_").ToUpperInvariant();
            return code.Length <= maxLength ? code : code[..maxLength];
        }

        public static string NormalizePhone(string? phone)
        {
            if (string.IsNullOrWhiteSpace(phone)) return string.Empty;
            var digits = new string(phone.Where(char.IsDigit).ToArray());
            if (digits.StartsWith("84") && digits.Length >= 10)
            {
                digits = "0" + digits[2..];
            }
            return digits.Length <= 15 ? digits : digits[..15];
        }

        public static string GetSafeLocalReturnUrl(string? returnUrl, string fallback)
        {
            if (string.IsNullOrWhiteSpace(returnUrl)) return fallback;
            var trimmed = returnUrl.Trim();
            if (!trimmed.StartsWith('/') || trimmed.StartsWith("//") || trimmed.StartsWith("/\\")
                || trimmed.Contains('\\') || trimmed.Contains('\r') || trimmed.Contains('\n'))
                return fallback;
            return trimmed;
        }

        public static bool IsValidPhone(string? phone)
        {
            var norm = NormalizePhone(phone);
            return PhoneRegex.IsMatch(norm);
        }

        public static bool IsValidEmail(string? email)
        {
            if (string.IsNullOrWhiteSpace(email)) return false;
            return EmailRegex.IsMatch(email.Trim());
        }

        public static string HashSha256(string password)
        {
            if (string.IsNullOrEmpty(password)) return string.Empty;
            using var sha256 = SHA256.Create();
            var bytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(password));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        public static string FormatDuration(DateTime start, DateTime? end = null)
        {
            var endTime = end ?? DateTime.Now;
            var span = endTime - start;
            if (span.TotalMinutes < 0) span = TimeSpan.Zero;
            return $"{(int)span.TotalHours}h {span.Minutes:00}p";
        }

        public static string CsvEscape(string? value)
        {
            var s = (value ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
            if (s.Length > 0 && (s[0] == '=' || s[0] == '+' || s[0] == '-' || s[0] == '@' || s[0] == '\t'))
            {
                s = "'" + s;
            }
            if (s.Contains(',') || s.Contains('"'))
            {
                return $"\"{s.Replace("\"", "\"\"")}\"";
            }
            return s;
        }
    }
}
