using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using QuanLyQuanBida.Models;

namespace QuanLyQuanBida.Utilities
{
    /// <summary>
    /// Chuẩn hóa băm mật khẩu bằng PBKDF2 có salt ngẫu nhiên (PasswordHasher&lt;User&gt;).
    /// Hỗ trợ kiểm tra tương thích ngược SHA-256 cũ (so sánh FixedTimeEquals) để tự động nâng cấp lên PBKDF2 khi đăng nhập.
    /// Không hỗ trợ so sánh mật khẩu plaintext.
    /// </summary>
    public static class PasswordSecurityUtility
    {
        public const string PasswordStampClaimType = "pwd_ver";
        private static readonly PasswordHasher<User> Hasher = new();

        public static string HashPassword(string password)
        {
            return Hasher.HashPassword(null!, password ?? string.Empty);
        }

        public static bool VerifyPassword(string? storedHash, string? inputPassword, out bool needsRehash)
        {
            needsRehash = false;
            if (string.IsNullOrEmpty(storedHash) || inputPassword == null)
                return false;

            // PBKDF2 output của ASP.NET Core Identity PasswordHasher (V2/V3 base64)
            if (storedHash.StartsWith("AQAAAA", StringComparison.Ordinal))
            {
                try
                {
                    var result = Hasher.VerifyHashedPassword(null!, storedHash, inputPassword);
                    if (result == PasswordVerificationResult.Success)
                        return true;
                    if (result == PasswordVerificationResult.SuccessRehashNeeded)
                    {
                        needsRehash = true;
                        return true;
                    }
                    return false;
                }
                catch
                {
                    return false;
                }
            }

            // Tương thích ngược SHA-256 hex 64 ký tự cho 14 tài khoản seed cũ -> tự động rehash lên PBKDF2 sau khi đăng nhập đúng
            if (storedHash.Length == 64 && IsHexString(storedHash))
            {
                var candidateHash = ValidationUtility.HashSha256(inputPassword);
                var expectedBytes = Encoding.ASCII.GetBytes(storedHash.ToLowerInvariant());
                var actualBytes = Encoding.ASCII.GetBytes(candidateHash.ToLowerInvariant());
                if (expectedBytes.Length == actualBytes.Length &&
                    CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
                {
                    needsRehash = true;
                    return true;
                }
            }

            return false;
        }

        public static string ComputePasswordStamp(string? passwordHash)
        {
            if (string.IsNullOrEmpty(passwordHash)) return string.Empty;
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(passwordHash));
            return Convert.ToHexString(hash)[..16].ToLowerInvariant();
        }

        public static bool FixedTimeEqualsText(string? left, string? right)
        {
            if (left == null || right == null) return false;
            var a = Encoding.UTF8.GetBytes(left);
            var b = Encoding.UTF8.GetBytes(right);
            return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
        }

        private static bool IsHexString(string value)
        {
            foreach (var c in value)
            {
                bool isHex = (c >= '0' && c <= '9')
                             || (c >= 'a' && c <= 'f')
                             || (c >= 'A' && c <= 'F');
                if (!isHex) return false;
            }
            return true;
        }
    }
}
