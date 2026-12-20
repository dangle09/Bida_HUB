using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Models;
using QuanLyQuanBida.Utilities;
using QuanLyQuanBida.ViewModels;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

// ===================================================================================
// CONTROLLER CỔNG ĐĂNG NHẬP NỘI BỘ & QUÊN MẬT KHẨU (LAB 4 + LAB 5 BÀI 2)
// - Route chính: /Login, /Login/Login, /Login/ForgotPassword, /Login/Logout
// - Kiến trúc: 100% ASP.NET Core MVC + Entity Framework Core (KHÔNG dùng DAL)
// ===================================================================================
namespace QuanLyQuanBida.Controllers
{
    public class LoginController : Controller
    {
        private sealed record OtpResetEntry(int UserId, string Username, string Email, string OtpCode, DateTime ExpiresAtUtc, int FailedAttempts);

        private readonly QuanLyQuanBidaContext _context;
        private readonly IConfiguration _configuration;
        private readonly IWebHostEnvironment _env;
        private readonly IMemoryCache _cache;

        public LoginController(
            QuanLyQuanBidaContext context,
            IConfiguration configuration,
            IWebHostEnvironment env,
            IMemoryCache cache)
        {
            _context = context;
            _configuration = configuration;
            _env = env;
            _cache = cache;
        }

        // ==========================================
        // 1. GET: /Login hoặc /Login/Login
        // ==========================================
        [HttpGet]
        [AllowAnonymous]
        public Task<IActionResult> Index(string? returnUrl = null)
        {
            return Login(returnUrl);
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> Login(string? returnUrl = null, string? locked = null)
        {
            if (User.Identity != null && User.Identity.IsAuthenticated)
            {
                int curUid = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var idVal) ? idVal : 0;
                bool stillActive = curUid > 0 && await _context.Users.AsNoTracking().AnyAsync(u => u.Id == curUid && u.IsActive);
                if (stillActive)
                {
                    if (User.IsInRole("Waiter"))
                        return RedirectToAction("Index", "Pos");
                    return RedirectToAction("Index", "Dashboard");
                }
                await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                locked = "1";
            }

            if (locked == "1")
            {
                ViewBag.LockedMessage = "Tài khoản của bạn đã bị khóa bởi Quản trị viên và phiên đăng nhập đã bị thu hồi. Vui lòng liên hệ Quản lý hoặc Chủ cơ sở để được hỗ trợ mở khóa.";
            }

            await PopulateQuickAccountsAsync();
            ViewData["Title"] = "Đăng nhập hệ thống";
            var model = new LoginViewModel
            {
                ReturnUrl = returnUrl
            };

            return View("Login", model);
        }

        // ==========================================
        // 2. POST: /Login/Login
        // ==========================================
        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Login(LoginViewModel model, string? returnUrl = null)
        {
            model.ReturnUrl = returnUrl ?? model.ReturnUrl ?? Url.Content("~/Dashboard");

            if (!ModelState.IsValid)
            {
                await PopulateQuickAccountsAsync();
                return View(model);
            }

            var input = (model.Email ?? string.Empty).Trim().ToLower();

            // Truy vấn trực tiếp từ DbSet<User> qua Entity Framework Core (tìm cả tài khoản đã khóa để báo đúng nguyên nhân)
            var user = await _context.Users.FirstOrDefaultAsync(u =>
                u.Username.ToLower() == input ||
                (u.Email != null && u.Email.ToLower() == input));

            if (user != null)
            {
                // Kiểm tra mật khẩu bằng PBKDF2 (có salt) hoặc tự động nâng cấp từ SHA-256 cũ
                bool isPasswordValid = PasswordSecurityUtility.VerifyPassword(user.PasswordHash, model.Password ?? string.Empty, out bool needsRehash);

                if (isPasswordValid && !user.IsActive)
                {
                    const string lockedMsg = "Tài khoản của bạn đã bị khóa bởi Quản trị viên. Vui lòng liên hệ Quản lý hoặc Chủ cơ sở để được hỗ trợ mở khóa.";
                    ModelState.AddModelError("", lockedMsg);
                    ViewBag.LockedMessage = lockedMsg;
                    await PopulateQuickAccountsAsync();
                    return View("Login", model);
                }

                if (isPasswordValid)
                {
                    if (needsRehash)
                    {
                        user.PasswordHash = PasswordSecurityUtility.HashPassword(model.Password ?? string.Empty);
                        await _context.SaveChangesAsync();
                    }
                    await SignInUserAsync(user, model.RememberMe, isFreshLogin: true);

                    bool isWaiter = User.IsInRole("Waiter")
                        || await (from ur in _context.UserRoles
                                  join r in _context.Roles on ur.RoleId equals r.Id
                                  where ur.UserId == user.Id
                                  select r.Name).FirstOrDefaultAsync() == "Waiter";
                    if (isWaiter)
                    {
                        if (!string.IsNullOrWhiteSpace(model.ReturnUrl) && Url.IsLocalUrl(model.ReturnUrl)
                            && !model.ReturnUrl.StartsWith("/Dashboard", StringComparison.OrdinalIgnoreCase))
                        {
                            return LocalRedirect(model.ReturnUrl);
                        }
                        return RedirectToAction("Index", "Pos");
                    }

                    if (!string.IsNullOrWhiteSpace(model.ReturnUrl) && Url.IsLocalUrl(model.ReturnUrl))
                    {
                        return LocalRedirect(model.ReturnUrl);
                    }
                    return RedirectToAction("Index", "Dashboard");
                }
            }

            await PopulateQuickAccountsAsync();
            ModelState.AddModelError(string.Empty, "Tài khoản hoặc mật khẩu không chính xác.");
            return View(model);
        }

        // ==========================================
        // 3. POST: /Login/Logout
        // ==========================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize]
        public async Task<IActionResult> Logout()
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction("Index", "Home");
        }

        // ==========================================
        // 4. QUÊN MẬT KHẨU 2 BƯỚC BẰNG MÃ OTP 6 SỐ (HIỆU LỰC 5 PHÚT)
        //    GET/POST: /Login/ForgotPassword
        // ==========================================
        [HttpGet]
        [AllowAnonymous]
        public IActionResult ForgotPassword()
        {
            ViewData["Title"] = "Quên mật khẩu - Xác thực OTP 6 số";
            return View(new ForgotPasswordViewModel { Step = 1 });
        }

        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ForgotPassword(ForgotPasswordViewModel model, string? actionMode = null)
        {
            ViewData["Title"] = "Quên mật khẩu - Xác thực OTP 6 số";

            bool isSendOtpStep = model.Step != 2
                || string.Equals(actionMode, "sendOtp", StringComparison.OrdinalIgnoreCase);

            var inputEmail = (model.Email ?? string.Empty).Trim().ToLowerInvariant();
            string cacheKey = $"pwd_otp_{inputEmail}";

            if (isSendOtpStep)
            {
                model.Step = 1;
                if (!ModelState.IsValid)
                {
                    return View(model);
                }

                // Chống spam gửi OTP theo IP (tối đa 10 lần / 10 phút) và cooldown 60s theo Email
                string ipKey = $"pwd_otp_ip_{HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
                int ipCount = _cache.TryGetValue(ipKey, out int existingCnt) ? existingCnt : 0;
                if (ipCount >= 10)
                {
                    ModelState.AddModelError(string.Empty, "Bạn đã yêu cầu gửi OTP quá nhiều lần. Vui lòng thử lại sau 10 phút.");
                    return View(model);
                }

                string cdKey = $"pwd_otp_cd_{inputEmail}";
                if (_cache.TryGetValue(cdKey, out _))
                {
                    ModelState.AddModelError(string.Empty, "Vui lòng đợi ít nhất 60 giây trước khi yêu cầu gửi lại mã OTP.");
                    return View(model);
                }

                _cache.Set(ipKey, ipCount + 1, TimeSpan.FromMinutes(10));
                _cache.Set(cdKey, true, TimeSpan.FromSeconds(60));

                var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u =>
                    u.IsActive && u.Email != null && u.Email.ToLower() == inputEmail);

                if (user == null)
                {
                    // Thông báo chung tránh dò Email tồn tại (anti-enumeration)
                    ViewBag.SuccessMessage = "Nếu Email tồn tại và đang hoạt động trong hệ thống, mã OTP 6 số đã được gửi (hiệu lực 5 phút).";
                    ModelState.Clear();
                    return View(new ForgotPasswordViewModel
                    {
                        Step = 2,
                        Email = inputEmail
                    });
                }

                // 1. Sinh mã OTP 6 chữ số an toàn (lưu tạm trong MemoryCache tối đa 5 phút, CHƯA đổi mật khẩu)
                string otpCode = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
                var otpEntry = new OtpResetEntry(
                    user.Id,
                    user.Username,
                    user.Email!,
                    otpCode,
                    DateTime.UtcNow.AddMinutes(5),
                    0);
                _cache.Set(cacheKey, otpEntry, TimeSpan.FromMinutes(5));

                // 2. Gửi mã OTP qua Gmail SMTP (hoặc hiển thị Chế độ Demo nếu chưa cấu hình EmailSettings)
                var smtpServer = _configuration["EmailSettings:SmtpServer"] ?? "smtp.gmail.com";
                var smtpPort = int.TryParse(_configuration["EmailSettings:SmtpPort"], out var p) ? p : 587;
                var senderName = _configuration["EmailSettings:SenderName"] ?? "BOLT BILLIARDS POS";
                var senderEmail = _configuration["EmailSettings:SenderEmail"] ?? "";
                var senderPassword = _configuration["EmailSettings:SenderPassword"] ?? "";

                bool isSmtpConfigured = !string.IsNullOrWhiteSpace(senderEmail)
                    && !senderEmail.Contains("YOUR_GMAIL", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(senderPassword)
                    && !senderPassword.Contains("YOUR_GMAIL_APP_PASSWORD", StringComparison.OrdinalIgnoreCase);

                if (isSmtpConfigured)
                {
                    try
                    {
                        using var message = new MailMessage
                        {
                            From = new MailAddress(senderEmail, senderName),
                            Subject = "[BOLT BILLIARDS] Mã OTP 6 số xác thực đổi mật khẩu",
                            IsBodyHtml = true,
                            Body = $@"
                                <div style='font-family: Arial, sans-serif; padding: 20px; background: #0d121c; color: #f8fafc;'>
                                    <h2 style='color: #a6ff00;'>BOLT BILLIARDS — XÁC THỰC ĐỔI MẬT KHẨU</h2>
                                    <p>Xin chào <strong>{WebUtility.HtmlEncode(user.FullName)}</strong>,</p>
                                    <p>Mã OTP 6 số để xác nhận đặt lại mật khẩu cho tài khoản <strong>{WebUtility.HtmlEncode(user.Username)}</strong> là:</p>
                                    <div style='padding: 14px 22px; background: #07090e; border: 1px solid #a6ff00; color: #a6ff00; font-size: 26px; font-weight: bold; letter-spacing: 6px; display: inline-block;'>
                                        {otpCode}
                                    </div>
                                    <p style='margin-top: 16px; color: #cbd5e1; font-size: 13px;'>Mã OTP có hiệu lực trong vòng <strong>5 phút</strong>. Tuyệt đối không chia sẻ mã này cho người khác.</p>
                                </div>"
                        };
                        message.To.Add(user.Email!);

                        using var client = new SmtpClient(smtpServer, smtpPort)
                        {
                            Credentials = new NetworkCredential(senderEmail, senderPassword),
                            EnableSsl = true
                        };
                        await client.SendMailAsync(message);

                        ViewBag.SuccessMessage = $"Đã gửi mã OTP 6 số tới Email {user.Email}. Mã có hiệu lực trong 5 phút!";
                    }
                    catch (Exception ex)
                    {
                        if (_env.IsDevelopment())
                        {
                            ViewBag.SuccessMessage = $"Đã tạo mã OTP 6 số cho tài khoản '{user.Username}' (hiệu lực 5 phút).";
                            ViewBag.DemoNote = $"[Chế độ Dev] Gửi SMTP chưa thành công ({ex.Message}) — Mã OTP giả lập:";
                            ViewBag.DemoOtp = otpCode;
                            ViewBag.DemoUsername = user.Username;
                        }
                        else
                        {
                            ViewBag.ErrorMessage = "Không thể gửi email OTP lúc này. Vui lòng thử lại sau hoặc liên hệ Quản trị viên.";
                        }
                    }
                }
                else
                {
                    if (_env.IsDevelopment())
                    {
                        ViewBag.SuccessMessage = $"Đã tạo mã OTP 6 số (hiệu lực 5 phút). Hãy nhập OTP và tự đặt mật khẩu mới ở Bước 2.";
                        ViewBag.DemoNote = "[Chế độ Dev] Chưa cấu hình Gmail App Password — Mã OTP giả lập:";
                        ViewBag.DemoOtp = otpCode;
                        ViewBag.DemoUsername = user.Username;
                    }
                    else
                    {
                        ViewBag.ErrorMessage = "Chức năng gửi email OTP chưa được cấu hình. Vui lòng liên hệ Quản trị viên.";
                    }
                }

                ModelState.Clear();
                return View(new ForgotPasswordViewModel
                {
                    Step = 2,
                    Email = user.Email!
                });
            }

            // BƯỚC 2: Xác thực OTP 6 số + Lưu mật khẩu mới do người dùng tự đặt
            model.Step = 2;
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            if (!_cache.TryGetValue(cacheKey, out OtpResetEntry? cachedOtp) || cachedOtp == null || cachedOtp.ExpiresAtUtc <= DateTime.UtcNow)
            {
                _cache.Remove(cacheKey);
                ModelState.AddModelError(nameof(model.OtpCode), "Mã OTP đã hết hạn (quá 5 phút) hoặc chưa được gửi. Vui lòng bấm 'Gửi lại mã OTP'.");
                return View(model);
            }

            var otpInput = (model.OtpCode ?? string.Empty).Trim();
            if (otpInput.Length != 6 || !otpInput.All(char.IsDigit))
            {
                ModelState.AddModelError(nameof(model.OtpCode), "Mã OTP phải gồm đúng 6 chữ số.");
                return View(model);
            }

            if (!PasswordSecurityUtility.FixedTimeEqualsText(otpInput, cachedOtp.OtpCode))
            {
                int attempts = cachedOtp.FailedAttempts + 1;
                if (attempts >= 5)
                {
                    _cache.Remove(cacheKey);
                    ModelState.AddModelError(nameof(model.OtpCode), "Bạn đã nhập sai OTP quá 5 lần. Vui lòng bấm 'Gửi lại mã OTP' để lấy mã mới.");
                }
                else
                {
                    var ttl = cachedOtp.ExpiresAtUtc - DateTime.UtcNow;
                    if (ttl > TimeSpan.Zero)
                    {
                        _cache.Set(cacheKey, cachedOtp with { FailedAttempts = attempts }, ttl);
                    }
                    ModelState.AddModelError(nameof(model.OtpCode), $"Mã OTP không chính xác (còn {5 - attempts} lần thử).");
                }
                return View(model);
            }

            string newPass = model.NewPassword ?? string.Empty;
            string confirmPass = model.ConfirmPassword ?? string.Empty;
            if (newPass.Length < 6)
            {
                ModelState.AddModelError(nameof(model.NewPassword), "Mật khẩu mới phải có tối thiểu 6 ký tự.");
                return View(model);
            }
            if (!string.Equals(newPass, confirmPass, StringComparison.Ordinal))
            {
                ModelState.AddModelError(nameof(model.ConfirmPassword), "Xác nhận mật khẩu mới không khớp.");
                return View(model);
            }

            var targetUser = await _context.Users.FindAsync(cachedOtp.UserId);
            if (targetUser == null || !targetUser.IsActive)
            {
                _cache.Remove(cacheKey);
                ModelState.AddModelError(string.Empty, "Tài khoản không tồn tại hoặc đã bị khóa.");
                return View(model);
            }

            targetUser.PasswordHash = PasswordSecurityUtility.HashPassword(newPass);
            await _context.SaveChangesAsync();
            _cache.Remove(cacheKey);

            ViewBag.PasswordResetDone = true;
            ViewBag.SuccessMessage = $"Xác thực OTP thành công! Đã cập nhật mật khẩu mới cho tài khoản '{targetUser.Username}'. Bạn có thể đăng nhập ngay bây giờ.";
            return View(new ForgotPasswordViewModel { Step = 2, Email = targetUser.Email ?? model.Email ?? string.Empty });
        }

        // ==========================================
        // 5. POST: /Login/UpdateProfile (Cập nhật thông tin cá nhân + Avatar vào SQL Server)
        // ==========================================
        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateProfile(string fullName, string email, string? phoneNumber, IFormFile? avatarFile, string? returnUrl = null)
        {
            var idClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(idClaim, out int userId)) return RedirectToAction("Login");

            var user = await _context.Users.FindAsync(userId);
            if (user == null) return RedirectToAction("Login");

            string backUrl = !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : "/Dashboard";

            if (string.IsNullOrWhiteSpace(fullName) || string.IsNullOrWhiteSpace(email))
            {
                TempData["ErrorMessage"] = "Họ tên và Email không được để trống.";
                return Redirect(backUrl);
            }

            var cleanEmail = email.Trim();
            if (!ValidationUtility.IsValidEmail(cleanEmail))
            {
                TempData["ErrorMessage"] = "Địa chỉ Email không đúng định dạng.";
                return Redirect(backUrl);
            }

            bool duplicateEmail = await _context.Users.AnyAsync(u =>
                u.Id != userId && u.Email != null && u.Email.ToLower() == cleanEmail.ToLower());
            if (duplicateEmail)
            {
                TempData["ErrorMessage"] = $"Email '{cleanEmail}' đã được đăng ký cho tài khoản khác! Vui lòng dùng Email riêng để đồng bộ khôi phục mật khẩu OTP.";
                return Redirect(backUrl);
            }

            var imgRes = await BidaPricingUtility.SaveUploadedImageAsync(avatarFile, _env.WebRootPath, "images/staff", "staff", maxSizeMb: 5);
            if (!imgRes.Ok)
            {
                TempData["ErrorMessage"] = imgRes.ErrorMessage;
                return Redirect(backUrl);
            }

            user.FullName = ValidationUtility.Truncate(fullName.Trim(), 100);
            user.Email = ValidationUtility.Truncate(cleanEmail, 100);
            user.PhoneNumber = ValidationUtility.Truncate(phoneNumber?.Trim(), 15);
            if (!string.IsNullOrWhiteSpace(imgRes.RelativePath))
            {
                user.Avatar = imgRes.RelativePath;
            }
            _context.ActivityLogs.Add(new ActivityLog
            {
                UserId = user.Id,
                Action = "UPDATE_PROFILE",
                TableName = "Users",
                RecordId = user.Id,
                Description = ValidationUtility.Truncate($"Cập nhật hồ sơ cá nhân ({user.FullName}, {user.Email}){(!string.IsNullOrWhiteSpace(imgRes.RelativePath) ? " + Avatar mới" : "")}", 250),
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1",
                CreatedAt = DateTime.Now
            });
            await _context.SaveChangesAsync();

            var authRes = await HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            await SignInUserAsync(user, authRes.Properties?.IsPersistent ?? false, isFreshLogin: false);

            TempData["SuccessMessage"] = !string.IsNullOrWhiteSpace(imgRes.RelativePath)
                ? "Đã cập nhật thông tin cá nhân và ảnh đại diện mới thành công!"
                : "Đã cập nhật thông tin cá nhân thành công!";
            return Redirect(backUrl);
        }

        private async Task SignInUserAsync(User user, bool isPersistent, bool isFreshLogin = true)
        {
            var role = await (from ur in _context.UserRoles
                              join r in _context.Roles on ur.RoleId equals r.Id
                              where ur.UserId == user.Id
                              select r.Name).FirstOrDefaultAsync();

            string authSessionId = (!isFreshLogin && !string.IsNullOrWhiteSpace(User.FindFirstValue("AuthSessionId")))
                ? User.FindFirstValue("AuthSessionId")!
                : Guid.NewGuid().ToString("N");

            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, string.IsNullOrWhiteSpace(user.FullName) ? user.Username : user.FullName),
                new Claim(ClaimTypes.Email, user.Email ?? $"{user.Username}@boltbilliards.vn"),
                new Claim("Username", user.Username),
                new Claim("AuthSessionId", authSessionId),
                new Claim(PasswordSecurityUtility.PasswordStampClaimType, PasswordSecurityUtility.ComputePasswordStamp(user.PasswordHash))
            };

            if (!string.IsNullOrEmpty(role))
            {
                claims.Add(new Claim(ClaimTypes.Role, role));
                if (role.Equals("Admin", StringComparison.OrdinalIgnoreCase))
                {
                    claims.Add(new Claim(ClaimTypes.Role, "Manager"));
                }
                else if (role.Equals("Cashier", StringComparison.OrdinalIgnoreCase))
                {
                    claims.Add(new Claim(ClaimTypes.Role, "Employee"));
                }
            }

            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            var principal = new ClaimsPrincipal(identity);
            await HttpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                principal,
                new AuthenticationProperties { IsPersistent = isPersistent });
        }

        // ==========================================
        // 6. POST: /Login/ChangePassword (Đổi mật khẩu thật với xác thực SHA-256)
        // ==========================================
        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangePassword(string currentPassword, string newPassword, string confirmPassword, string? returnUrl = null)
        {
            var idClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(idClaim, out int userId)) return RedirectToAction("Login");

            var user = await _context.Users.FindAsync(userId);
            if (user == null) return RedirectToAction("Login");

            string backUrl = !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : "/Dashboard";

            if (string.IsNullOrWhiteSpace(currentPassword) || string.IsNullOrWhiteSpace(newPassword))
            {
                TempData["ErrorMessage"] = "Vui lòng nhập đầy đủ mật khẩu hiện tại và mật khẩu mới.";
                return Redirect(backUrl);
            }

            bool currentValid = PasswordSecurityUtility.VerifyPassword(user.PasswordHash, currentPassword, out _);

            if (!currentValid)
            {
                TempData["ErrorMessage"] = "Mật khẩu hiện tại không chính xác! Nếu bạn quên, hãy bấm 'Quên mật khẩu?' để nhận mật khẩu mới qua Email.";
                return Redirect(backUrl);
            }

            if (newPassword.Length < 6)
            {
                TempData["ErrorMessage"] = "Mật khẩu mới phải có ít nhất 6 ký tự.";
                return Redirect(backUrl);
            }

            if (newPassword != confirmPassword)
            {
                TempData["ErrorMessage"] = "Mật khẩu xác nhận không khớp với mật khẩu mới.";
                return Redirect(backUrl);
            }

            user.PasswordHash = PasswordSecurityUtility.HashPassword(newPassword);
            await _context.SaveChangesAsync();
            // Cấp lại Cookie mới với stamp mật khẩu mới -> mọi phiên/thiết bị cũ khác bị thu hồi ngay
            await SignInUserAsync(user, isPersistent: true, isFreshLogin: true);

            TempData["SuccessMessage"] = "Đã thay đổi mật khẩu thành công (mọi phiên đăng nhập cũ trên thiết bị khác đã được thu hồi)!";
            return Redirect(backUrl);
        }

        // ==========================================
        // 7. GET: /MySchedule — Lịch trực, chấm công & bảng lương cá nhân (Dành cho Waiter / Cashier / Nhân sự)
        // ==========================================
        [Authorize(Policy = "ManagementAccess")]
        [HttpGet("/MySchedule")]
        public async Task<IActionResult> MySchedule(string? weekStart = null)
        {
            ViewData["Title"] = "Lịch trực & Công cá nhân - BOLT BILLIARDS";
            var idClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(idClaim, out int uid) || uid <= 0)
            {
                return RedirectToAction("Login");
            }

            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid);
            if (user == null)
            {
                return RedirectToAction("Login");
            }

            var roles = await _context.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name);
            var roleId = await _context.UserRoles.AsNoTracking()
                .Where(ur => ur.UserId == uid)
                .Select(ur => ur.RoleId)
                .FirstOrDefaultAsync();
            string roleName = roles.TryGetValue(roleId, out var rn) ? rn : (User.FindFirstValue(ClaimTypes.Role) ?? "Waiter");

            DateTime anchorDate = DateTime.Today;
            if (!string.IsNullOrWhiteSpace(weekStart)
                && DateTime.TryParseExact(weekStart.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedWs))
            {
                anchorDate = parsedWs.Date;
            }
            int diffToMon = ((int)anchorDate.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
            DateTime monday = anchorDate.AddDays(-diffToMon).Date;
            DateTime sunday = monday.AddDays(6).Date;
            var weekDays = Enumerable.Range(0, 7).Select(i => monday.AddDays(i)).ToList();

            await StaffOperationsUtility.AutoSyncOverdueSchedulesAsync(_context);
            var shifts = await _context.Shifts.AsNoTracking().OrderBy(s => s.StartTime).ToListAsync();
            var shiftDict = shifts.ToDictionary(s => s.Id, s => s);
            bool isAdminRole = roleName.Equals("Admin", StringComparison.OrdinalIgnoreCase);
            var rates = await StaffOperationsUtility.GetStaffRatesAsync(
                _context,
                new List<User> { user },
                new Dictionary<int, string> { [uid] = roleName });
            decimal baseRate = isAdminRole ? 0m : (rates.TryGetValue(uid, out var rRate) ? rRate : StaffOperationsUtility.GetDefaultBaseRate(roleName, user.Username));

            var metaMap = await StaffOperationsUtility.GetScheduleMetaMapAsync(_context);
            var mySchedules = await _context.WorkSchedules.AsNoTracking()
                .Where(w => w.UserId == uid && w.WorkDate >= monday && w.WorkDate <= sunday)
                .OrderBy(w => w.WorkDate)
                .ThenBy(w => w.ShiftId)
                .ToListAsync();

            var scheduleRows = mySchedules.Select(ws =>
            {
                shiftDict.TryGetValue(ws.ShiftId, out var sh);
                metaMap.TryGetValue(ws.Id, out var meta);
                decimal effRate = isAdminRole
                    ? 0m
                    : ((meta != null && meta.EffectiveHourlyRate > 0) ? meta.EffectiveHourlyRate : StaffOperationsUtility.ComputeEffectiveRate(baseRate, sh, isAdminRole));
                return new PersonalScheduleRowViewModel
                {
                    ScheduleId = ws.Id,
                    WorkDate = ws.WorkDate,
                    ShiftId = ws.ShiftId,
                    ShiftName = sh?.Name ?? $"Ca #{ws.ShiftId}",
                    ShiftWindow = sh != null ? $"{sh.StartTime:hh\\:mm} - {sh.EndTime:hh\\:mm}" : "",
                    Status = meta?.Status ?? StaffOperationsUtility.StatusPlanned,
                    EffectiveHourlyRate = effRate,
                    Notes = ws.Notes,
                    IsSubstitute = meta?.IsSubstitute ?? false,
                    SubstituteForName = meta?.SubstituteForName,
                    IsLateUnlocked = meta?.IsLateUnlocked ?? false,
                    IsOutOfSchedule = meta?.IsOutOfSchedule ?? false,
                    OutOfScheduleTitle = meta?.OutOfScheduleTitle
                };
            }).ToList();

            var myTimekeepings = await _context.Timekeepings.AsNoTracking()
                .Where(t => t.UserId == uid)
                .OrderByDescending(t => t.WorkDate)
                .ThenByDescending(t => t.CheckInTime)
                .Take(30)
                .ToListAsync();
            var tkMetaMap = await StaffOperationsUtility.GetTimekeepingMetaMapAsync(_context);

            var openTk = myTimekeepings.FirstOrDefault(t => t.WorkDate >= DateTime.Today.AddDays(-1) && t.CheckOutTime == null);
            var rules = await StaffOperationsUtility.GetAttendanceRulesAsync(_context);

            var myPayrolls = await _context.Payrolls.AsNoTracking()
                .Where(p => p.UserId == uid)
                .OrderByDescending(p => p.SalaryYear)
                .ThenByDescending(p => p.SalaryMonth)
                .Take(12)
                .ToListAsync();

            var myPenalties = await StaffOperationsUtility.GetPenaltiesAsync(_context, userId: uid);
            var activePosShift = await StaffOperationsUtility.GetOpenPosShiftAsync(_context);

            string netLabel = "Mạng nội bộ CLB (Hợp lệ)";
            var remoteIp = HttpContext.Connection.RemoteIpAddress;
            if (remoteIp != null && !System.Net.IPAddress.IsLoopback(remoteIp))
            {
                string ipStr = remoteIp.ToString();
                bool isPrivateLan = ipStr.StartsWith("192.168.") || ipStr.StartsWith("10.") || ipStr.StartsWith("172.") || ipStr == "::1";
                netLabel = isPrivateLan ? $"Mạng Wi-Fi CLB ({ipStr})" : $"Mạng từ xa ({ipStr})";
            }

            string? blockReason = null;
            if (roleName.Equals("Cashier", StringComparison.OrdinalIgnoreCase))
            {
                blockReason = "Thu ngân tự động chấm công khi bấm Bắt đầu ca / Kết thúc ca ngay trên POS (chống chấm công 2 lần).";
            }
            else if (openTk == null && !isAdminRole && !roleName.Equals("Manager", StringComparison.OrdinalIgnoreCase))
            {
                var evalPreview = await StaffOperationsUtility.EvaluateCheckInWithScheduleGuardAsync(_context, uid, roleName, null, DateTime.Now, isPosOpenShift: false);
                if (!evalPreview.Ok)
                {
                    blockReason = evalPreview.ErrorMessage;
                }
            }

            var vm = new PersonalScheduleViewModel
            {
                UserId = uid,
                FullName = StaffOperationsUtility.StripRoleSuffix(user.FullName),
                Username = user.Username,
                RoleName = roleName,
                RoleTitleVi = StaffOperationsUtility.FormatVietnameseRoleTitle(roleName),
                BaseHourlyRate = baseRate,
                WeekStart = monday,
                WeekDays = weekDays,
                Shifts = shifts,
                WeekSchedules = scheduleRows,
                Timekeepings = myTimekeepings,
                TimekeepingMetaMap = tkMetaMap,
                Payrolls = myPayrolls,
                Penalties = myPenalties,
                ActiveOpenPosShift = activePosShift,
                OpenTimekeeping = openTk,
                AttendanceRules = rules,
                ClientNetworkLabel = netLabel,
                SelfCheckInBlockReason = blockReason
            };

            return View(vm);
        }

        [Authorize(Policy = "ManagementAccess")]
        [HttpPost("/MySchedule/CheckIn")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MyScheduleCheckIn()
        {
            if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out int uid) || uid <= 0)
                return RedirectToAction("Login");

            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid);
            if (user == null) return RedirectToAction("Login");

            var roles = await _context.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name);
            var roleId = await _context.UserRoles.AsNoTracking().Where(ur => ur.UserId == uid).Select(ur => ur.RoleId).FirstOrDefaultAsync();
            string roleName = roles.TryGetValue(roleId, out var rn) ? rn : (User.FindFirstValue(ClaimTypes.Role) ?? "Waiter");

            if (roleName.Equals("Cashier", StringComparison.OrdinalIgnoreCase))
            {
                TempData["ErrorMessage"] = "Thu ngân (Cashier) tự động chấm công qua thao tác Mở ca / Kết thúc ca trên màn hình POS!";
                return RedirectToAction(nameof(MySchedule));
            }

            var now = DateTime.Now;
            bool alreadyOpen = await _context.Timekeepings.AnyAsync(t => t.UserId == uid && t.WorkDate >= now.Date.AddDays(-1) && t.CheckOutTime == null);
            if (alreadyOpen)
            {
                TempData["ErrorMessage"] = "Bạn đã Check-in vào ca và chưa Check-out.";
                return RedirectToAction(nameof(MySchedule));
            }

            var eval = await StaffOperationsUtility.EvaluateCheckInWithScheduleGuardAsync(_context, uid, roleName, null, now, isPosOpenShift: false);
            if (!eval.Ok)
            {
                TempData["ErrorMessage"] = eval.ErrorMessage;
                return RedirectToAction(nameof(MySchedule));
            }

            string displayName = StaffOperationsUtility.StripRoleSuffix(user.FullName);
            await StaffOperationsUtility.ApplyCheckInOutcomeAsync(_context, uid, displayName, now, eval);

            if (eval.AutoPenaltyAmount > 0m)
            {
                TempData["SuccessMessage"] = $"Đã Check-in {eval.Shift?.Name} lúc {now:HH:mm} (Đi trễ {eval.LateMinutes} phút • Tự động ghi phạt -{eval.AutoPenaltyAmount:N0}đ sang Bảng lương).";
            }
            else if (eval.IsEarlyClamped)
            {
                TempData["SuccessMessage"] = $"Đã Check-in {eval.Shift?.Name} lúc {now:HH:mm} (Đến sớm • Giờ tính công chuẩn chốt từ {eval.PayrollStartTime:HH:mm}).";
            }
            else
            {
                TempData["SuccessMessage"] = $"Đã Check-in vào ca {eval.Shift?.Name} thành công lúc {now:HH:mm} (Đúng giờ).";
            }
            return RedirectToAction(nameof(MySchedule));
        }

        [Authorize(Policy = "ManagementAccess")]
        [HttpPost("/MySchedule/CheckOut")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MyScheduleCheckOut()
        {
            if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out int uid) || uid <= 0)
                return RedirectToAction("Login");

            var now = DateTime.Now;
            var openTk = await _context.Timekeepings
                .Where(t => t.UserId == uid && t.WorkDate >= now.Date.AddDays(-2) && t.CheckOutTime == null)
                .OrderByDescending(t => t.CheckInTime)
                .FirstOrDefaultAsync();
            if (openTk == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy phiên đang trực để Check-out.";
                return RedirectToAction(nameof(MySchedule));
            }

            openTk.CheckOutTime = now;
            openTk.WorkHours = await StaffOperationsUtility.ComputeClampedWorkHoursAsync(_context, openTk, now);
            openTk.EarlyLeaveMinutes = 0;
            await _context.SaveChangesAsync();

            await StaffOperationsUtility.SyncScheduleOnCloseShiftAsync(_context, uid, uid);
            int otMins = StaffOperationsUtility.ComputeOvertimeMinutesAfterMidnight(openTk.WorkDate, openTk.CheckInTime, now);
            string otSuffix = otMins > 0 ? $" (bao gồm {StaffOperationsUtility.FormatOvertimeDuration(otMins)})" : "";
            TempData["SuccessMessage"] = $"Đã Check-out tan ca lúc {now:HH:mm} • Ghi nhận {openTk.WorkHours:0.##} giờ công{otSuffix} & cập nhật lịch thành Đã kết thúc ca!";
            return RedirectToAction(nameof(MySchedule));
        }

        private async Task PopulateQuickAccountsAsync()
        {
            ViewBag.QuickAccounts = await (from u in _context.Users.AsNoTracking()
                                           join ur in _context.UserRoles.AsNoTracking() on u.Id equals ur.UserId into urGrp
                                           from ur in urGrp.DefaultIfEmpty()
                                           join r in _context.Roles.AsNoTracking() on ur.RoleId equals r.Id into rGrp
                                           from r in rGrp.DefaultIfEmpty()
                                           orderby (r != null ? r.Id : 99), u.Id
                                           select new QuickLoginAccountItem
                                           {
                                               Id = u.Id,
                                               Username = u.Username,
                                               FullName = StaffOperationsUtility.StripRoleSuffix(u.FullName),
                                               IsActive = u.IsActive,
                                               RoleName = r != null ? r.Name : "Staff"
                                           }).ToListAsync();
        }

        // ==========================================
        // TIỆN ÍCH BĂM MẬT KHẨU PBKDF2 CÓ SALT NGẪU NHIÊN
        // ==========================================
        private static string HashPassword(string password)
            => PasswordSecurityUtility.HashPassword(password);
    }
}
