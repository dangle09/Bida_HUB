using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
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
        private readonly QuanLyQuanBidaContext _context;
        private readonly IConfiguration _configuration;

        public LoginController(QuanLyQuanBidaContext context, IConfiguration configuration)
        {
            _context = context;
            _configuration = configuration;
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
            var hashedPassword = HashPassword(model.Password ?? string.Empty);

            // Truy vấn trực tiếp từ DbSet<User> qua Entity Framework Core (tìm cả tài khoản đã khóa để báo đúng nguyên nhân)
            var user = await _context.Users.FirstOrDefaultAsync(u =>
                u.Username.ToLower() == input ||
                (u.Email != null && u.Email.ToLower() == input));

            if (user != null)
            {
                // Kiểm tra mật khẩu (băm SHA256 chuẩn bảo mật)
                bool isPasswordValid = string.Equals(user.PasswordHash, hashedPassword, StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(user.PasswordHash, model.Password, StringComparison.Ordinal);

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
                    // Lấy vai trò của người dùng từ Database qua EF Core
                    var role = await (from ur in _context.UserRoles
                                      join r in _context.Roles on ur.RoleId equals r.Id
                                      where ur.UserId == user.Id
                                      select r.Name).FirstOrDefaultAsync();

                    // Thiết lập danh sách Claim Roles chuẩn:
                    // Admin: nhận cả Role "Admin" và "Manager"
                    // Manager: nhận Role "Manager"
                    // Cashier: nhận Role "Cashier" và "Employee"
                    var claims = new List<Claim>
                    {
                        new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                        new Claim(ClaimTypes.Name, string.IsNullOrWhiteSpace(user.FullName) ? user.Username : user.FullName),
                        new Claim(ClaimTypes.Email, user.Email ?? $"{user.Username}@boltbilliards.vn"),
                        new Claim("Username", user.Username)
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

                    var authProperties = new AuthenticationProperties
                    {
                        IsPersistent = model.RememberMe
                    };

                    await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, authProperties);

                    bool isWaiter = string.Equals(role, "Waiter", StringComparison.OrdinalIgnoreCase);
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
        // 4. LAB 5 (BÀI 2): QUÊN MẬT KHẨU & GỬI MẬT KHẨU NGẪU NHIÊN QUA EMAIL
        //    GET/POST: /Login/ForgotPassword
        // ==========================================
        [HttpGet]
        [AllowAnonymous]
        public IActionResult ForgotPassword()
        {
            ViewData["Title"] = "Quên mật khẩu - Cấp lại mật khẩu qua Email";
            return View(new ForgotPasswordViewModel());
        }

        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ForgotPassword(ForgotPasswordViewModel model)
        {
            ViewData["Title"] = "Quên mật khẩu - Cấp lại mật khẩu qua Email";
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            var inputEmail = model.Email.Trim().ToLower();
            var user = await _context.Users.FirstOrDefaultAsync(u =>
                u.IsActive && u.Email != null && u.Email.ToLower() == inputEmail);

            if (user == null)
            {
                ModelState.AddModelError("Email", "Không tìm thấy tài khoản nhân viên đang hoạt động nào khớp với Email này.");
                return View(model);
            }

            // 1. Sinh mật khẩu ngẫu nhiên an toàn (8 ký tự chữ hoa + số)
            var newPassword = GenerateRandomPassword(8);

            // 2. Băm SHA-256 và cập nhật vào SQL Server qua EF Core
            user.PasswordHash = HashPassword(newPassword);
            await _context.SaveChangesAsync();

            // 3. Gửi mật khẩu mới qua SMTP Email (cấu hình trong appsettings.json)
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
                        Subject = "[BOLT BILLIARDS] Cấp lại mật khẩu đăng nhập hệ thống POS",
                        IsBodyHtml = true,
                        Body = $@"
                            <div style='font-family: Arial, sans-serif; padding: 20px; background: #0d121c; color: #f8fafc;'>
                                <h2 style='color: #a6ff00;'>BOLT BILLIARDS — CẤP LẠI MẬT KHẨU</h2>
                                <p>Xin chào <strong>{WebUtility.HtmlEncode(user.FullName)}</strong>,</p>
                                <p>Hệ thống vừa tiếp nhận yêu cầu cấp lại mật khẩu cho tài khoản <strong>{WebUtility.HtmlEncode(user.Username)}</strong>.</p>
                                <p>Mật khẩu đăng nhập mới của bạn là:</p>
                                <div style='padding: 12px 18px; background: #07090e; border: 1px solid #a6ff00; color: #a6ff00; font-size: 20px; font-weight: bold; letter-spacing: 2px; display: inline-block;'>
                                    {newPassword}
                                </div>
                                <p style='margin-top: 16px; color: #94a3b8; font-size: 13px;'>Vui lòng đăng nhập và đổi lại mật khẩu cá nhân ngay sau khi vào hệ thống.</p>
                            </div>"
                    };
                    message.To.Add(user.Email!);

                    using var client = new SmtpClient(smtpServer, smtpPort)
                    {
                        Credentials = new NetworkCredential(senderEmail, senderPassword),
                        EnableSsl = true
                    };
                    await client.SendMailAsync(message);

                    ViewBag.SuccessMessage = $"Đã đặt lại mật khẩu mới trong CSDL và gửi thành công tới email {user.Email}. Vui lòng kiểm tra hộp thư đến (hoặc Spam) để đăng nhập!";
                }
                catch (Exception ex)
                {
                    ViewBag.SuccessMessage = $"Đã cập nhật mật khẩu mới vào CSDL SQL Server cho tài khoản '{user.Username}'. (Gửi SMTP chưa thành công: {ex.Message})";
                    ViewBag.DemoPassword = newPassword;
                    ViewBag.DemoUsername = user.Username;
                }
            }
            else
            {
                // Chế độ thử nghiệm nội bộ khi chưa điền Gmail App Password vào appsettings.json
                ViewBag.SuccessMessage = $"Đã cập nhật mật khẩu ngẫu nhiên mới vào CSDL SQL Server cho tài khoản '{user.Username}' ({user.Email}).";
                ViewBag.DemoNote = "Chưa cấu hình Gmail App Password trong appsettings.json (EmailSettings) nên hệ thống hiển thị mật khẩu vừa cấp để bạn test đăng nhập ngay:";
                ViewBag.DemoPassword = newPassword;
                ViewBag.DemoUsername = user.Username;
            }

            return View(new ForgotPasswordViewModel());
        }

        // ==========================================
        // 5. POST: /Login/UpdateProfile (Cập nhật thông tin cá nhân thật vào SQL Server)
        // ==========================================
        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateProfile(string fullName, string email, string? phoneNumber, string? returnUrl = null)
        {
            var idClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(idClaim, out int userId)) return RedirectToAction("Login");

            var user = await _context.Users.FindAsync(userId);
            if (user == null) return RedirectToAction("Login");

            if (string.IsNullOrWhiteSpace(fullName) || string.IsNullOrWhiteSpace(email))
            {
                TempData["ErrorMessage"] = "Họ tên và Email không được để trống.";
                return Redirect(returnUrl ?? "/Dashboard");
            }

            user.FullName = fullName.Trim();
            user.Email = email.Trim();
            user.PhoneNumber = phoneNumber?.Trim();
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = "Đã cập nhật thông tin cá nhân thành công!";
            return Redirect(!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : "/Dashboard");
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

            var currentHash = HashPassword(currentPassword);
            bool currentValid = string.Equals(user.PasswordHash, currentHash, StringComparison.OrdinalIgnoreCase)
                             || string.Equals(user.PasswordHash, currentPassword, StringComparison.Ordinal);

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

            user.PasswordHash = HashPassword(newPassword);
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = "Đã thay đổi mật khẩu thành công! Lần đăng nhập tới hãy dùng mật khẩu mới.";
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

        private static string GenerateRandomPassword(int length)
        {
            const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";
            var result = new char[length];
            var randomBytes = RandomNumberGenerator.GetBytes(length);
            for (int i = 0; i < length; i++)
            {
                result[i] = chars[randomBytes[i] % chars.Length];
            }
            return new string(result);
        }

        // ==========================================
        // TIỆN ÍCH BĂM MẬT KHẨU SHA-256
        // ==========================================
        private static string HashPassword(string password)
        {
            if (string.IsNullOrEmpty(password)) return string.Empty;
            using var sha256 = SHA256.Create();
            var bytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(password));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }
    }
}
