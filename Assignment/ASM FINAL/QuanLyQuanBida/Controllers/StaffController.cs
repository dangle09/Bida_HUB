using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Models;
using QuanLyQuanBida.Utilities;
using QuanLyQuanBida.ViewModels;
using System.Globalization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

// ===================================================================================
// CONTROLLER LAB 5 (BÀI 1B): QUẢN LÝ NHÂN VIÊN & PHÂN QUYỀN TÀI KHOẢN
// - Kiến trúc: 100% ASP.NET Core MVC + Entity Framework Core (KHÔNG dùng DAL)
// - Route chính: /Staff (Index, Details, Create, Edit, Delete, ToggleActive)
// - Phân quyền: AdminOnly (Chỉ Admin mới có quyền quản trị nhân sự & vai trò)
// ===================================================================================
namespace QuanLyQuanBida.Controllers
{
    [Authorize(Policy = "Perm_HR_MANAGEMENT")]
    public class StaffController : Controller
    {
        private readonly QuanLyQuanBidaContext _context;
        private readonly IWebHostEnvironment _env;

        public StaffController(QuanLyQuanBidaContext context, IWebHostEnvironment env)
        {
            _context = context;
            _env = env;
        }

        // =========================================================================
        // 1. GET: /Staff/Index?roleId=...&searchString=...&tab=...&weekStart=...
        // =========================================================================
        public async Task<IActionResult> Index(int? roleId, string? searchString, string? tab = null, string? weekStart = null, string? scheduleRole = null)
        {
            ViewData["Title"] = "Nhân sự & Phân ca - BOLT BILLIARDS";
            bool isAdminUser = User.IsInRole("Admin");
            string requestedTab = string.IsNullOrWhiteSpace(tab) ? "dsnhanvien" : tab.Trim().ToLowerInvariant();
            if (!isAdminUser && (requestedTab == "bangluong" || requestedTab == "phanquyen" || requestedTab == "audit"))
            {
                requestedTab = "lichca";
            }
            ViewBag.ActiveTab = requestedTab;

            var roles = await _context.Roles.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
            var roleDict = roles.ToDictionary(r => r.Id, r => r.Name);
            var userRoles = await _context.UserRoles.AsNoTracking().ToListAsync();
            var userRoleMap = userRoles
                .GroupBy(ur => ur.UserId)
                .ToDictionary(g => g.Key, g => g.First().RoleId);

            var allUsers = await _context.Users.AsNoTracking().OrderBy(u => u.Id).ToListAsync();

            var staffList = allUsers.Select(u =>
            {
                int rId = userRoleMap.ContainsKey(u.Id) ? userRoleMap[u.Id] : 0;
                return new StaffViewModel
                {
                    Id = u.Id,
                    Username = u.Username,
                    FullName = StaffOperationsUtility.StripRoleSuffix(u.FullName),
                    Email = u.Email ?? "",
                    PhoneNumber = u.PhoneNumber,
                    Avatar = u.Avatar,
                    IsActive = u.IsActive,
                    CreatedAt = u.CreatedAt,
                    RoleId = rId,
                    RoleName = roleDict.ContainsKey(rId) ? roleDict[rId] : "Chưa gán"
                };
            })
            .OrderByDescending(s => s.IsActive)
            .ThenBy(s => DropdownSortUtility.GetRoleSortWeight(s.RoleName))
            .ThenBy(s => s.FullName)
            .ToList();

            // KPI thực tế từ SQL Server
            ViewBag.TotalStaff = staffList.Count;
            ViewBag.ActiveStaff = staffList.Count(x => x.IsActive);
            ViewBag.LockedStaff = staffList.Count(x => !x.IsActive);
            ViewBag.Roles = roles;
            ViewBag.SelectedRoleId = roleId;
            ViewBag.SearchString = searchString;

            // Nhật ký hệ thống thực tế (Chỉ Admin xem tab Audit & dữ liệu lương/phân quyền nhạy cảm)
            var userDict = staffList.ToDictionary(u => u.Id, u => u.FullName);
            var logs = isAdminUser
                ? await _context.ActivityLogs.AsNoTracking().OrderByDescending(l => l.CreatedAt).Take(20).ToListAsync()
                : new List<ActivityLog>();
            ViewBag.ActivityLogs = logs;
            ViewBag.UserDict = userDict;

            // Tính tuần hiển thị trên Lịch Biểu Tuần (Thứ 2 -> Chủ Nhật)
            DateTime anchorDate = DateTime.Today;
            if (!string.IsNullOrWhiteSpace(weekStart) &&
                DateTime.TryParseExact(weekStart.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedWs))
            {
                anchorDate = parsedWs.Date;
            }
            int diffToMon = ((int)anchorDate.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
            DateTime monday = anchorDate.AddDays(-diffToMon).Date;
            var weekDays = Enumerable.Range(0, 7).Select(i => monday.AddDays(i)).ToList();
            ViewBag.WeekStart = monday;
            ViewBag.WeekDays = weekDays;

            string normScheduleRole = string.IsNullOrWhiteSpace(scheduleRole) ? "OPERATIONAL" : scheduleRole.Trim();
            ViewBag.ScheduleRoleFilter = normScheduleRole;

            await StaffOperationsUtility.AutoSyncOverdueSchedulesAsync(_context);
            var attendanceRules = await StaffOperationsUtility.GetAttendanceRulesAsync(_context);
            ViewBag.AttendanceRules = attendanceRules;

            // Bậc lương cơ bản từng nhân viên, Trạng thái lịch ca, Lịch sử Mở/Kết ca POS & Kỷ luật Phạt
            var staffRoleNameDict = staffList.ToDictionary(s => s.Id, s => s.RoleName ?? "");
            var staffRates = await StaffOperationsUtility.GetStaffRatesAsync(_context, allUsers, staffRoleNameDict);
            var scheduleMetaMap = await StaffOperationsUtility.GetScheduleMetaMapAsync(_context);
            var posShiftSessions = await StaffOperationsUtility.GetPosShiftSessionsAsync(_context);
            var staffPenalties = await StaffOperationsUtility.GetPenaltiesAsync(_context);

            ViewBag.StaffRates = staffRates;
            ViewBag.PosShiftSessions = posShiftSessions;
            ViewBag.StaffPenalties = staffPenalties;
            ViewBag.AllStaffModels = staffList;

            // Lịch phân ca (Shifts & WorkSchedules) - tách biệt khỏi dữ liệu giao ca
            var shifts = await _context.Shifts.AsNoTracking().OrderBy(s => s.StartTime).ToListAsync();
            var shiftDict = shifts.ToDictionary(s => s.Id, s => s);
            var schedules = await _context.WorkSchedules.AsNoTracking().OrderByDescending(w => w.WorkDate).ThenBy(w => w.ShiftId).ToListAsync();

            var weekUserIdsWithShifts = schedules
                .Where(w => w.WorkDate.Date >= monday && w.WorkDate.Date <= weekDays.Last().Date)
                .Select(w => w.UserId)
                .ToHashSet();

            // Danh sách nhân sự cho Ma trận Lịch Ca: mặc định ẩn Admin trừ khi tuần đó Admin có ca trực thay đột xuất
            var matrixStaff = staffList
                .Where(s => s.IsActive && (
                    normScheduleRole.Equals("ALL", StringComparison.OrdinalIgnoreCase)
                    || (normScheduleRole.Equals("OPERATIONAL", StringComparison.OrdinalIgnoreCase) && (!(s.RoleName ?? "").Equals("Admin", StringComparison.OrdinalIgnoreCase) || weekUserIdsWithShifts.Contains(s.Id)))
                    || (s.RoleName ?? "").Equals(normScheduleRole, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(s => s.RoleId)
                .ThenBy(s => s.Id)
                .ToList();
            ViewBag.MatrixStaff = matrixStaff;

            ViewBag.Shifts = shifts;
            ViewBag.WorkSchedules = schedules.Select(w =>
            {
                shiftDict.TryGetValue(w.ShiftId, out var sh);
                scheduleMetaMap.TryGetValue(w.Id, out var meta);
                string rName = (staffRoleNameDict.TryGetValue(w.UserId, out var r1) ? r1 : null) ?? "";
                bool isAdminRow = rName.Equals("Admin", StringComparison.OrdinalIgnoreCase);
                decimal baseRate = isAdminRow ? 0m : (staffRates.TryGetValue(w.UserId, out var br) ? br : 22000m);
                decimal effectiveRate = isAdminRow
                    ? 0m
                    : ((meta != null && meta.EffectiveHourlyRate > 0)
                        ? meta.EffectiveHourlyRate
                        : StaffOperationsUtility.ComputeEffectiveRate(baseRate, sh, false));
                string status = (meta != null && !string.IsNullOrWhiteSpace(meta.Status))
                    ? meta.Status
                    : (w.WorkDate.Date < DateTime.Today ? StaffOperationsUtility.StatusAbsent : StaffOperationsUtility.StatusPlanned);

                return new WorkScheduleRowViewModel
                {
                    Id = w.Id,
                    UserId = w.UserId,
                    StaffName = userDict.ContainsKey(w.UserId) ? userDict[w.UserId] : $"NV #{w.UserId}",
                    RoleName = rName,
                    ShiftId = w.ShiftId,
                    ShiftName = sh?.Name ?? $"Ca #{w.ShiftId}",
                    ShiftWindow = sh != null ? $"{sh.StartTime:hh\\:mm} - {sh.EndTime:hh\\:mm}" : "",
                    BaseHourlyRate = baseRate,
                    HourlyRate = effectiveRate,
                    WorkDate = w.WorkDate,
                    Status = status,
                    Notes = w.Notes,
                    IsSubstitute = meta?.IsSubstitute ?? false,
                    SubstituteForName = meta?.SubstituteForName,
                    IsLateUnlocked = meta?.IsLateUnlocked ?? false,
                    IsOutOfSchedule = meta?.IsOutOfSchedule ?? false,
                    OutOfScheduleTitle = meta?.OutOfScheduleTitle
                };
            }).ToList();

            // Chấm công (Timekeepings)
            var tks = await _context.Timekeepings.AsNoTracking().OrderByDescending(t => t.WorkDate).ThenByDescending(t => t.CheckInTime).Take(30).ToListAsync();
            var tkMetaMap = await StaffOperationsUtility.GetTimekeepingMetaMapAsync(_context);
            ViewBag.Timekeepings = tks.Select(t =>
            {
                tkMetaMap.TryGetValue(t.Id, out var tMeta);
                bool isOutTk = (tMeta?.IsOutOfSchedule ?? false)
                    || posShiftSessions.Any(s => s.IsOutOfSchedule && s.UserId == t.UserId && s.OpenedAt.Date == t.WorkDate.Date);
                return new TimekeepingRowViewModel
                {
                    Id = t.Id,
                    UserId = t.UserId,
                    StaffName = userDict.ContainsKey(t.UserId) ? userDict[t.UserId] : $"NV #{t.UserId}",
                    WorkDate = t.WorkDate,
                    CheckInTime = t.CheckInTime,
                    CheckOutTime = t.CheckOutTime,
                    WorkHours = t.WorkHours,
                    LateMinutes = t.LateMinutes,
                    EarlyLeaveMinutes = t.EarlyLeaveMinutes,
                    IsOutOfSchedule = isOutTk,
                    OutOfScheduleLabel = tMeta?.OutOfScheduleLabel ?? (isOutTk ? "Ngoài lịch phân ca" : null)
                };
            }).ToList();

            // Bảng lương (Payrolls) - chỉ nạp cho Admin
            var payrolls = isAdminUser
                ? await _context.Payrolls.AsNoTracking().OrderByDescending(p => p.SalaryYear).ThenByDescending(p => p.SalaryMonth).ThenBy(p => p.UserId).ToListAsync()
                : new List<Payroll>();
            ViewBag.Payrolls = payrolls.Select(p =>
            {
                decimal staffRate = p.TotalHours > 0
                    ? Math.Round(p.BaseSalary / p.TotalHours, 0)
                    : (staffRates.TryGetValue(p.UserId, out var sr) ? sr : 22000m);
                int outCount = posShiftSessions.Count(s => s.IsOutOfSchedule && s.UserId == p.UserId && s.OpenedAt.Month == p.SalaryMonth && s.OpenedAt.Year == p.SalaryYear);
                return new PayrollRowViewModel
                {
                    Id = p.Id,
                    UserId = p.UserId,
                    StaffName = userDict.ContainsKey(p.UserId) ? userDict[p.UserId] : $"NV #{p.UserId}",
                    RoleName = (staffRoleNameDict.TryGetValue(p.UserId, out var r2) ? r2 : null) ?? "",
                    SalaryMonth = p.SalaryMonth,
                    SalaryYear = p.SalaryYear,
                    TotalHours = p.TotalHours,
                    HourlyRate = staffRate,
                    BaseSalary = p.BaseSalary,
                    Allowance = p.Allowance,
                    Bonus = p.Bonus,
                    Penalty = p.Penalty,
                    NetSalary = p.NetSalary,
                    OutOfScheduleShiftCount = outCount
                };
            }).ToList();

            // Ma trận Phân quyền (Permissions & RolePermissions - chỉ Admin)
            ViewBag.AllPermissions = isAdminUser
                ? await _context.Permissions.AsNoTracking().OrderBy(p => p.Id).ToListAsync()
                : new List<Permission>();
            ViewBag.RolePermissions = isAdminUser
                ? await _context.RolePermissions.AsNoTracking().ToListAsync()
                : new List<RolePermission>();
            ViewBag.AllStaffDropdown = allUsers;

            if (roleId.HasValue && roleId.Value > 0)
            {
                staffList = staffList.Where(s => s.RoleId == roleId.Value).ToList();
            }

            if (!string.IsNullOrWhiteSpace(searchString))
            {
                var kw = searchString.Trim().ToLower();
                staffList = staffList.Where(s =>
                    s.FullName.ToLower().Contains(kw) ||
                    s.Username.ToLower().Contains(kw) ||
                    s.Email.ToLower().Contains(kw) ||
                    (s.PhoneNumber ?? "").Contains(kw)).ToList();
            }

            return View(staffList);
        }

        // =========================================================================
        // 2. GET: /Staff/Details/5
        // =========================================================================
        public async Task<IActionResult> Details(int? id)
        {
            if (id == null) return NotFound();

            var vm = await BuildStaffViewModel(id.Value);
            if (vm == null) return NotFound();

            // Dữ liệu thống kê & hoạt động đồng bộ từ SQL Server cho trang Hồ sơ chi tiết
            var staffInvoices = await _context.Invoices.AsNoTracking()
                .Where(i => i.UserId == id.Value)
                .OrderByDescending(i => i.StartTime)
                .ToListAsync();

            var staffLogs = await _context.ActivityLogs.AsNoTracking()
                .Where(l => l.UserId == id.Value)
                .OrderByDescending(l => l.CreatedAt)
                .Take(8)
                .ToListAsync();

            var receiptsCount = await _context.GoodsReceipts.AsNoTracking()
                .CountAsync(g => g.UserId == id.Value);

            var roleEntity = await _context.Roles.AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == vm.RoleId);

            var rolePermIds = await _context.RolePermissions.AsNoTracking()
                .Where(rp => rp.RoleId == vm.RoleId)
                .Select(rp => rp.PermissionId)
                .ToListAsync();

            var permissions = await _context.Permissions.AsNoTracking()
                .Where(p => rolePermIds.Contains(p.Id))
                .ToListAsync();

            ViewBag.InvoiceCount = staffInvoices.Count;
            ViewBag.TotalCollected = staffInvoices.Where(i => i.Status == "Đã thanh toán").Sum(i => i.TotalPayment);
            ViewBag.RecentInvoices = staffInvoices.Take(6).ToList();
            ViewBag.StaffLogs = staffLogs;
            ViewBag.ReceiptsCount = receiptsCount;
            ViewBag.RoleDescription = roleEntity?.Description ?? "Nhân sự vận hành CLB Bida";
            ViewBag.Permissions = permissions;

            ViewData["Title"] = $"Hồ sơ nhân viên: {vm.FullName}";
            return View(vm);
        }

        // =========================================================================
        // 3. GET: /Staff/Create
        // =========================================================================
        [Authorize(Policy = "AdminOnly")]
        public async Task<IActionResult> Create()
        {
            ViewData["Title"] = "Thêm nhân viên mới";
            await PopulateRolesDropDown();
            return View(new StaffViewModel { IsActive = true });
        }

        // POST: /Staff/Create
        [Authorize(Policy = "AdminOnly")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(StaffViewModel model)
        {
            if (string.IsNullOrWhiteSpace(model.Password))
            {
                ModelState.AddModelError("Password", "Vui lòng nhập mật khẩu khởi tạo cho nhân viên mới (tối thiểu 6 ký tự).");
            }

            var normUser = (model.Username ?? "").Trim().ToLower();
            var normEmail = (model.Email ?? "").Trim().ToLower();
            var normPhone = Utilities.ValidationUtility.NormalizePhone(model.PhoneNumber);

            if (await _context.Users.AnyAsync(u => u.Username.ToLower() == normUser))
            {
                ModelState.AddModelError("Username", $"Tên đăng nhập '{model.Username}' đã tồn tại.");
            }
            if (!string.IsNullOrEmpty(normEmail) && await _context.Users.AnyAsync(u => u.Email != null && u.Email.ToLower() == normEmail))
            {
                ModelState.AddModelError("Email", $"Email '{model.Email}' đã được sử dụng cho tài khoản khác.");
            }
            if (!string.IsNullOrEmpty(normPhone))
            {
                var existingPhones = await _context.Users.AsNoTracking()
                    .Where(u => u.PhoneNumber != null && u.PhoneNumber != "")
                    .Select(u => u.PhoneNumber)
                    .ToListAsync();
                if (existingPhones.Any(ph => Utilities.ValidationUtility.NormalizePhone(ph) == normPhone))
                {
                    ModelState.AddModelError("PhoneNumber", $"Số điện thoại '{model.PhoneNumber}' đã được sử dụng cho nhân viên khác.");
                }
            }

            if (ModelState.IsValid)
            {
                string? avatarPath = null;
                if (model.AvatarFile != null && model.AvatarFile.Length > 0)
                {
                    var uploadRes = await BidaPricingUtility.SaveUploadedImageAsync(model.AvatarFile, _env.WebRootPath, "images/staff", "staff", maxSizeMb: 5);
                    if (!uploadRes.Ok)
                    {
                        ModelState.AddModelError("AvatarFile", uploadRes.ErrorMessage);
                        await PopulateRolesDropDown(model.RoleId);
                        return View(model);
                    }
                    avatarPath = uploadRes.RelativePath;
                }

                var newUser = new User
                {
                    Username = (model.Username ?? "").Trim(),
                    PasswordHash = HashPassword(model.Password!),
                    FullName = (model.FullName ?? "").Trim(),
                    Email = (model.Email ?? "").Trim(),
                    PhoneNumber = model.PhoneNumber?.Trim(),
                    Avatar = avatarPath,
                    IsActive = model.IsActive,
                    CreatedAt = DateTime.Now
                };

                _context.Users.Add(newUser);
                await _context.SaveChangesAsync();

                // Gán vai trò vào bảng UserRoles
                _context.UserRoles.Add(new UserRole
                {
                    UserId = newUser.Id,
                    RoleId = model.RoleId,
                    CreatedAt = DateTime.Now
                });
                await _context.SaveChangesAsync();

                TempData["SuccessMessage"] = $"Đã tạo tài khoản nhân viên '{newUser.FullName}' (Username: {newUser.Username}) thành công! Có thể đăng nhập ngay.";
                return RedirectToAction(nameof(Index));
            }

            await PopulateRolesDropDown(model.RoleId);
            return View(model);
        }

        // =========================================================================
        // 4. GET: /Staff/Edit/5
        // =========================================================================
        [Authorize(Policy = "AdminOnly")]
        public async Task<IActionResult> Edit(int? id)
        {
            if (id == null) return NotFound();

            var vm = await BuildStaffViewModel(id.Value);
            if (vm == null) return NotFound();

            ViewData["Title"] = $"Chỉnh sửa nhân viên: {vm.FullName}";
            await PopulateRolesDropDown(vm.RoleId);
            return View(vm);
        }

        // POST: /Staff/Edit/5
        [Authorize(Policy = "AdminOnly")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, StaffViewModel model)
        {
            if (id != model.Id) return NotFound();

            var user = await _context.Users.FindAsync(id);
            if (user == null) return NotFound();

            // Mật khẩu là tùy chọn khi Sửa (để trống nếu giữ nguyên mật khẩu cũ)
            if (string.IsNullOrWhiteSpace(model.Password))
            {
                ModelState.Remove("Password");
            }

            var normUser = (model.Username ?? "").Trim().ToLower();
            var normEmail = (model.Email ?? "").Trim().ToLower();
            var normPhone = Utilities.ValidationUtility.NormalizePhone(model.PhoneNumber);

            if (await _context.Users.AnyAsync(u => u.Username.ToLower() == normUser && u.Id != id))
            {
                ModelState.AddModelError("Username", $"Tên đăng nhập '{model.Username}' đã thuộc về tài khoản khác.");
            }
            if (!string.IsNullOrEmpty(normEmail) && await _context.Users.AnyAsync(u => u.Email != null && u.Email.ToLower() == normEmail && u.Id != id))
            {
                ModelState.AddModelError("Email", $"Email '{model.Email}' đã được đăng ký cho nhân viên khác.");
            }
            if (!string.IsNullOrEmpty(normPhone))
            {
                var existingPhones = await _context.Users.AsNoTracking()
                    .Where(u => u.Id != id && u.PhoneNumber != null && u.PhoneNumber != "")
                    .Select(u => u.PhoneNumber)
                    .ToListAsync();
                if (existingPhones.Any(ph => Utilities.ValidationUtility.NormalizePhone(ph) == normPhone))
                {
                    ModelState.AddModelError("PhoneNumber", $"Số điện thoại '{model.PhoneNumber}' đã được đăng ký cho nhân viên khác.");
                }
            }

            if (int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out int currentAdminUid) && currentAdminUid == user.Id)
            {
                if (!model.IsActive)
                {
                    ModelState.AddModelError("IsActive", "Bạn không thể tự khóa tài khoản Admin đang đăng nhập.");
                }
                var targetRole = await _context.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.Id == model.RoleId);
                if (targetRole == null || !targetRole.Name.Equals("Admin", StringComparison.OrdinalIgnoreCase))
                {
                    ModelState.AddModelError("RoleId", "Bạn không thể tự gỡ vai trò Admin khỏi chính tài khoản đang đăng nhập.");
                }
            }

            if (ModelState.IsValid)
            {
                if (model.AvatarFile != null && model.AvatarFile.Length > 0)
                {
                    var uploadRes = await BidaPricingUtility.SaveUploadedImageAsync(model.AvatarFile, _env.WebRootPath, "images/staff", "staff", maxSizeMb: 5);
                    if (!uploadRes.Ok)
                    {
                        ModelState.AddModelError("AvatarFile", uploadRes.ErrorMessage);
                        await PopulateRolesDropDown(model.RoleId);
                        return View(model);
                    }
                    user.Avatar = uploadRes.RelativePath;
                }

                user.Username = (model.Username ?? "").Trim();
                user.FullName = (model.FullName ?? "").Trim();
                user.Email = (model.Email ?? "").Trim();
                user.PhoneNumber = model.PhoneNumber?.Trim();
                user.IsActive = model.IsActive;

                if (!string.IsNullOrWhiteSpace(model.Password))
                {
                    user.PasswordHash = HashPassword(model.Password);
                }

                // Cập nhật vai trò trong bảng UserRoles
                var existingRoles = await _context.UserRoles.Where(ur => ur.UserId == user.Id).ToListAsync();
                if (existingRoles.Any()) _context.UserRoles.RemoveRange(existingRoles);

                _context.UserRoles.Add(new UserRole
                {
                    UserId = user.Id,
                    RoleId = model.RoleId,
                    CreatedAt = DateTime.Now
                });

                await _context.SaveChangesAsync();

                TempData["SuccessMessage"] = $"Đã cập nhật hồ sơ nhân viên '{user.FullName}' thành công.";
                return RedirectToAction(nameof(Index));
            }

            await PopulateRolesDropDown(model.RoleId);
            return View(model);
        }

        // =========================================================================
        // 5. POST: /Staff/ToggleActive/5 (Khóa / Mở khóa tài khoản nhân viên)
        // =========================================================================
        [Authorize(Policy = "AdminOnly")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleActive(int id)
        {
            var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (currentUserId == id.ToString())
            {
                TempData["ErrorMessage"] = "Không thể tự khóa tài khoản Admin đang đăng nhập!";
                return RedirectToAction(nameof(Index));
            }

            var user = await _context.Users.FindAsync(id);
            if (user == null) return NotFound();

            user.IsActive = !user.IsActive;
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = user.IsActive
                ? $"Đã mở khóa tài khoản nhân viên '{user.FullName}'."
                : $"Đã khóa tài khoản nhân viên '{user.FullName}' (không thể đăng nhập).";

            return RedirectToAction(nameof(Index));
        }

        // =========================================================================
        // 6. GET: /Staff/Delete/5
        // =========================================================================
        [Authorize(Policy = "AdminOnly")]
        public async Task<IActionResult> Delete(int? id)
        {
            if (id == null) return NotFound();

            var vm = await BuildStaffViewModel(id.Value);
            if (vm == null) return NotFound();

            ViewBag.IsCurrentUser = User.FindFirstValue(ClaimTypes.NameIdentifier) == id.Value.ToString();
            ViewData["Title"] = $"Xác nhận xóa nhân viên: {vm.FullName}";
            return View(vm);
        }

        // POST: /Staff/Delete/5
        [Authorize(Policy = "AdminOnly")]
        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            if (User.FindFirstValue(ClaimTypes.NameIdentifier) == id.ToString())
            {
                TempData["ErrorMessage"] = "Không thể xóa chính tài khoản Admin đang đăng nhập!";
                return RedirectToAction(nameof(Index));
            }

            var user = await _context.Users.FindAsync(id);
            if (user != null)
            {
                bool hasBusinessRecords =
                    await _context.Invoices.AnyAsync(i => i.UserId == id) ||
                    await _context.GoodsReceipts.AnyAsync(g => g.UserId == id) ||
                    await _context.PaymentVouchers.AnyAsync(p => p.UserId == id);

                if (hasBusinessRecords)
                {
                    // Bảo toàn lịch sử tài chính: tự động chuyển sang Khóa tài khoản nếu nhân viên đã lập hóa đơn/phiếu thu chi
                    user.IsActive = false;
                    await _context.SaveChangesAsync();
                    TempData["SuccessMessage"] = $"Nhân viên '{user.FullName}' đã phát sinh chứng từ hóa đơn nên hệ thống đã chuyển sang trạng thái KHÓA TÀI KHOẢN để bảo toàn dữ liệu kế toán.";
                    return RedirectToAction(nameof(Index));
                }

                await using var tx = await _context.Database.BeginTransactionAsync();

                // Dọn sạch các bảng phụ thuộc trước khi xóa cứng User
                var uRoles = await _context.UserRoles.Where(x => x.UserId == id).ToListAsync();
                if (uRoles.Any()) _context.UserRoles.RemoveRange(uRoles);

                var logs = await _context.ActivityLogs.Where(x => x.UserId == id).ToListAsync();
                if (logs.Any()) _context.ActivityLogs.RemoveRange(logs);

                var schedules = await _context.WorkSchedules.Where(x => x.UserId == id).ToListAsync();
                if (schedules.Any()) _context.WorkSchedules.RemoveRange(schedules);

                var tks = await _context.Timekeepings.Where(x => x.UserId == id).ToListAsync();
                if (tks.Any()) _context.Timekeepings.RemoveRange(tks);

                var payrolls = await _context.Payrolls.Where(x => x.UserId == id).ToListAsync();
                if (payrolls.Any()) _context.Payrolls.RemoveRange(payrolls);

                var audits = await _context.InventoryAudits.Where(x => x.UserId == id).ToListAsync();
                if (audits.Any()) _context.InventoryAudits.RemoveRange(audits);

                var aiSessions = await _context.AiSessions.Where(x => x.UserId == id).ToListAsync();
                if (aiSessions.Any())
                {
                    var sIds = aiSessions.Select(s => s.Id).ToList();
                    var aiMsgs = await _context.AiMessages.Where(m => sIds.Contains(m.AiSessionId)).ToListAsync();
                    if (aiMsgs.Any()) _context.AiMessages.RemoveRange(aiMsgs);
                    var aiStates = await _context.AiStates.Where(st => st.AiSessionId.HasValue && sIds.Contains(st.AiSessionId.Value)).ToListAsync();
                    if (aiStates.Any()) _context.AiStates.RemoveRange(aiStates);
                    _context.AiSessions.RemoveRange(aiSessions);
                }

                _context.Users.Remove(user);
                await _context.SaveChangesAsync();
                await tx.CommitAsync();

                TempData["SuccessMessage"] = $"Đã xóa thành công nhân viên '{user.FullName}' ({user.Username}) khỏi SQL Server.";
            }

            return RedirectToAction(nameof(Index));
        }

        private async Task<StaffViewModel?> BuildStaffViewModel(int id)
        {
            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id);
            if (user == null) return null;

            var userRole = await _context.UserRoles.AsNoTracking().FirstOrDefaultAsync(ur => ur.UserId == id);
            var role = userRole != null ? await _context.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.Id == userRole.RoleId) : null;

            return new StaffViewModel
            {
                Id = user.Id,
                Username = user.Username,
                FullName = user.FullName,
                Email = user.Email ?? "",
                PhoneNumber = user.PhoneNumber,
                Avatar = user.Avatar,
                IsActive = user.IsActive,
                CreatedAt = user.CreatedAt,
                RoleId = role?.Id ?? 0,
                RoleName = role?.Name ?? "Chưa gán"
            };
        }

        private async Task PopulateRolesDropDown(int? selectedId = null)
        {
            var roles = await _context.Roles.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
            ViewBag.RoleList = new SelectList(roles, "Id", "Name", selectedId);
        }

        private static string HashPassword(string password)
            => PasswordSecurityUtility.HashPassword(password);

        // =========================================================================
        // 6. PHÂN LỊCH CA TRỰC (WorkSchedules: Xếp hàng loạt, Ma trận tuần & Nhân bản tuần trước)
        // =========================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddSchedule(
            int[]? userIds,
            int? userId,
            int shiftId,
            DateTime[]? workDates,
            DateTime? workDate,
            string? notes,
            string? weekStart = null,
            string? scheduleRole = null,
            bool isSubstitute = false,
            string? substituteForName = null)
        {
            var selectedUsers = (userIds != null && userIds.Length > 0)
                ? userIds.Where(id => id > 0).Distinct().ToList()
                : (userId.HasValue && userId.Value > 0 ? new List<int> { userId.Value } : new List<int>());

            var selectedDates = (workDates != null && workDates.Length > 0)
                ? workDates.Select(d => d.Date).Distinct().ToList()
                : (workDate.HasValue ? new List<DateTime> { workDate.Value.Date } : new List<DateTime>());

            var shift = await _context.Shifts.AsNoTracking().FirstOrDefaultAsync(s => s.Id == shiftId);
            if (!selectedUsers.Any() || !selectedDates.Any() || shift == null)
            {
                TempData["ErrorMessage"] = "Vui lòng chọn ít nhất 1 nhân sự, ca trực và tối thiểu 1 ngày làm việc.";
                return RedirectToAction(nameof(Index), new { tab = "lichca", weekStart, scheduleRole });
            }

            var users = await _context.Users.AsNoTracking().Where(u => selectedUsers.Contains(u.Id)).ToListAsync();
            var roles = await _context.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name);
            var uRoles = await _context.UserRoles.AsNoTracking()
                .Where(ur => selectedUsers.Contains(ur.UserId))
                .ToListAsync();
            var roleMap = uRoles.GroupBy(ur => ur.UserId)
                .ToDictionary(g => g.Key, g => roles.TryGetValue(g.First().RoleId, out var rn) ? rn : "");
            var staffRates = await StaffOperationsUtility.GetStaffRatesAsync(_context, users, roleMap);

            var existingSet = (await _context.WorkSchedules.AsNoTracking()
                .Where(w => selectedUsers.Contains(w.UserId) && selectedDates.Contains(w.WorkDate) && w.ShiftId == shiftId)
                .Select(w => new { w.UserId, Date = w.WorkDate.Date })
                .ToListAsync())
                .Select(x => (x.UserId, x.Date))
                .ToHashSet();

            var newSchedules = new List<WorkSchedule>();
            string cleanSub = (substituteForName ?? "").Trim();
            string cleanNotes = ValidationUtility.Truncate(notes, 255);
            string defaultNote = isSubstitute
                ? (string.IsNullOrWhiteSpace(cleanSub) ? "Ca trực thay đột xuất" : $"Trực thay cho {cleanSub}")
                : "Trực theo kế hoạch tuần";
            foreach (var uid in selectedUsers)
            {
                bool isAdminUser = roleMap.TryGetValue(uid, out var rn) && rn.Equals("Admin", StringComparison.OrdinalIgnoreCase);
                foreach (var dt in selectedDates)
                {
                    if (existingSet.Contains((uid, dt))) continue;
                    string itemNote = !string.IsNullOrWhiteSpace(cleanNotes)
                        ? cleanNotes
                        : (isAdminUser ? $"{defaultNote} (0đ/h)" : defaultNote);
                    newSchedules.Add(new WorkSchedule
                    {
                        UserId = uid,
                        ShiftId = shiftId,
                        WorkDate = dt,
                        Notes = ValidationUtility.Truncate(itemNote, 255)
                    });
                }
            }

            if (!newSchedules.Any())
            {
                TempData["ErrorMessage"] = "Tất cả nhân sự & ngày đã chọn đều đã được xếp ca này trước đó (chống trùng ca).";
                return RedirectToAction(nameof(Index), new { tab = "lichca", weekStart, scheduleRole });
            }

            await using var tx = await _context.Database.BeginTransactionAsync();
            _context.WorkSchedules.AddRange(newSchedules);
            await _context.SaveChangesAsync();

            var metaMap = await StaffOperationsUtility.GetScheduleMetaMapAsync(_context);
            foreach (var ws in newSchedules)
            {
                bool isAdminUser = roleMap.TryGetValue(ws.UserId, out var rn) && rn.Equals("Admin", StringComparison.OrdinalIgnoreCase);
                decimal baseRate = isAdminUser ? 0m : (staffRates.TryGetValue(ws.UserId, out var br) ? br : 22000m);
                metaMap[ws.Id] = new WorkScheduleMeta
                {
                    Status = StaffOperationsUtility.StatusPlanned,
                    EffectiveHourlyRate = isAdminUser ? 0m : StaffOperationsUtility.ComputeEffectiveRate(baseRate, shift, false),
                    IsSubstitute = isSubstitute || isAdminUser,
                    SubstituteForName = string.IsNullOrWhiteSpace(cleanSub) ? null : cleanSub
                };
            }
            await StaffOperationsUtility.SaveScheduleMetaMapAsync(_context, metaMap);
            await tx.CommitAsync();

            int skipped = (selectedUsers.Count * selectedDates.Count) - newSchedules.Count;
            string kindText = isSubstitute ? "ca trực thay (miễn khóa 15p)" : "lịch ca";
            TempData["SuccessMessage"] = skipped > 0
                ? $"Đã xếp {newSchedules.Count} {kindText} [{shift.Name}] (bỏ qua {skipped} ô đã có sẵn)."
                : $"Đã xếp nhanh {newSchedules.Count} {kindText} [{shift.Name}] theo bậc lương nhân viên!";

            return RedirectToAction(nameof(Index), new { tab = "lichca", weekStart, scheduleRole });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateScheduleStatus(
            int id,
            string status,
            string? notes = null,
            string? weekStart = null,
            string? scheduleRole = null,
            bool isLateUnlocked = false,
            int manualLateMinutes = 0,
            bool applyAbsencePenalty = false,
            bool isSubstitute = false)
        {
            var ws = await _context.WorkSchedules.FindAsync(id);
            if (ws == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy lịch phân ca cần cập nhật.";
                return RedirectToAction(nameof(Index), new { tab = "lichca", weekStart, scheduleRole });
            }

            string cleanStatus = StaffOperationsUtility.AllowedStatuses.Contains(status)
                ? status
                : (string.Equals(status, "Đã bàn giao", StringComparison.OrdinalIgnoreCase)
                    ? StaffOperationsUtility.StatusHandedOver
                    : StaffOperationsUtility.StatusPlanned);

            if (isLateUnlocked && cleanStatus == StaffOperationsUtility.StatusAbsent)
            {
                cleanStatus = StaffOperationsUtility.StatusPlanned;
            }

            if (notes != null)
            {
                ws.Notes = ValidationUtility.Truncate(notes, 255);
                await _context.SaveChangesAsync();
            }

            var sh = await _context.Shifts.AsNoTracking().FirstOrDefaultAsync(s => s.Id == ws.ShiftId);
            var usr = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == ws.UserId);
            var roles = await _context.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name);
            var ur = await _context.UserRoles.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == ws.UserId);
            string rName = ur != null && roles.TryGetValue(ur.RoleId, out var rn) ? rn : "";
            bool isAdminUser = rName.Equals("Admin", StringComparison.OrdinalIgnoreCase);

            var metaMap = await StaffOperationsUtility.GetScheduleMetaMapAsync(_context);
            var meta = metaMap.TryGetValue(id, out var existingMeta) ? existingMeta : new WorkScheduleMeta();
            if (isAdminUser)
            {
                meta.EffectiveHourlyRate = 0m;
            }
            else if (meta.EffectiveHourlyRate <= 0)
            {
                var rates = await StaffOperationsUtility.GetStaffRatesAsync(_context, usr != null ? new[] { usr } : null, new Dictionary<int, string> { [ws.UserId] = rName });
                meta.EffectiveHourlyRate = StaffOperationsUtility.ComputeEffectiveRate(rates.GetValueOrDefault(ws.UserId, 22000m), sh, false);
            }

            meta.Status = cleanStatus;
            meta.IsLateUnlocked = isLateUnlocked || (cleanStatus != StaffOperationsUtility.StatusAbsent && existingMeta?.IsLateUnlocked == true);
            meta.IsSubstitute = isSubstitute || meta.IsSubstitute;
            if (manualLateMinutes > 0) meta.ManualLateMinutes = manualLateMinutes;
            metaMap[id] = meta;
            await StaffOperationsUtility.SaveScheduleMetaMapAsync(_context, metaMap);

            var rules = await StaffOperationsUtility.GetAttendanceRulesAsync(_context);
            string staffName = StaffOperationsUtility.StripRoleSuffix(usr?.FullName ?? $"NV #{ws.UserId}");
            int curUid = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var cuid) && cuid > 0 ? cuid : 1;
            var curUsr = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == curUid);
            string actorName = StaffOperationsUtility.StripRoleSuffix(curUsr?.FullName ?? User.Identity?.Name ?? "Quản lý");

            string extraMsg = "";
            if (!isAdminUser)
            {
                var existingPens = await StaffOperationsUtility.GetPenaltiesAsync(_context, ws.UserId, ws.WorkDate.Month, ws.WorkDate.Year);
                if (applyAbsencePenalty && cleanStatus == StaffOperationsUtility.StatusAbsent && rules.AbsencePenaltyAmount > 0m)
                {
                    bool alreadyAbsentFined = existingPens.Any(p => p.WorkScheduleId == ws.Id && p.SourceType == "Nghỉ không phép");
                    if (!alreadyAbsentFined)
                    {
                        await StaffOperationsUtility.AddPenaltyAsync(_context, new StaffPenaltyItem
                        {
                            UserId = ws.UserId,
                            StaffName = staffName,
                            SalaryMonth = ws.WorkDate.Month,
                            SalaryYear = ws.WorkDate.Year,
                            Amount = rules.AbsencePenaltyAmount,
                            SourceType = "Nghỉ không phép",
                            WorkScheduleId = ws.Id,
                            Reason = $"Nghỉ không phép {sh?.Name ?? "ca trực"} ngày {ws.WorkDate:dd/MM/yyyy}",
                            CreatedByName = actorName,
                            CreatedAt = DateTime.Now,
                            IsSettled = false
                        });
                        extraMsg += $" • Đã ghi phạt nghỉ không phép -{rules.AbsencePenaltyAmount:N0}đ";
                    }
                }
                if (manualLateMinutes > 0 && rules.LatePenaltyPerMinute > 0m)
                {
                    bool alreadyLateFined = existingPens.Any(p => p.WorkScheduleId == ws.Id && p.SourceType == "Đi trễ vào ca");
                    if (!alreadyLateFined)
                    {
                        decimal lateFine = Math.Round(manualLateMinutes * rules.LatePenaltyPerMinute, 0);
                        await StaffOperationsUtility.AddPenaltyAsync(_context, new StaffPenaltyItem
                        {
                            UserId = ws.UserId,
                            StaffName = staffName,
                            SalaryMonth = ws.WorkDate.Month,
                            SalaryYear = ws.WorkDate.Year,
                            Amount = lateFine,
                            SourceType = "Đi trễ vào ca",
                            WorkScheduleId = ws.Id,
                            Reason = $"Đi trễ {manualLateMinutes} phút {sh?.Name ?? "ca trực"} ({ws.WorkDate:dd/MM/yyyy}) • Duyệt làm bù ({manualLateMinutes}p × {rules.LatePenaltyPerMinute:N0}đ/p)",
                            CreatedByName = actorName,
                            CreatedAt = DateTime.Now,
                            IsSettled = false
                        });
                        extraMsg += $" • Đã phạt trễ {manualLateMinutes}p (-{lateFine:N0}đ)";
                    }
                }
            }

            TempData["SuccessMessage"] = $"Đã cập nhật trạng thái ca ngày {ws.WorkDate:dd/MM} sang [{cleanStatus}]{(meta.IsLateUnlocked ? " (Mở khóa làm bù)" : "")}{extraMsg}.";
            return RedirectToAction(nameof(Index), new { tab = "lichca", weekStart, scheduleRole });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CopyPreviousWeekSchedules(DateTime weekStart, string? scheduleRole = null)
        {
            int diffToMon = ((int)weekStart.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
            DateTime targetMon = weekStart.Date.AddDays(-diffToMon);
            DateTime targetSun = targetMon.AddDays(6);
            DateTime prevMon = targetMon.AddDays(-7);
            DateTime prevSun = targetMon.AddDays(-1);

            var prevSchedules = await _context.WorkSchedules.AsNoTracking()
                .Where(w => w.WorkDate >= prevMon && w.WorkDate <= prevSun)
                .ToListAsync();

            if (!prevSchedules.Any())
            {
                TempData["ErrorMessage"] = $"Tuần trước ({prevMon:dd/MM} – {prevSun:dd/MM}) chưa có lịch phân ca nào để sao chép.";
                return RedirectToAction(nameof(Index), new { tab = "lichca", weekStart = targetMon.ToString("yyyy-MM-dd"), scheduleRole });
            }

            var existingNext = (await _context.WorkSchedules.AsNoTracking()
                .Where(w => w.WorkDate >= targetMon && w.WorkDate <= targetSun)
                .Select(w => new { w.UserId, w.ShiftId, Date = w.WorkDate.Date })
                .ToListAsync())
                .Select(x => (x.UserId, x.ShiftId, x.Date))
                .ToHashSet();

            var shifts = await _context.Shifts.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s);
            var users = await _context.Users.AsNoTracking().Where(u => u.IsActive).ToListAsync();
            var activeIds = users.Select(u => u.Id).ToHashSet();
            var roles = await _context.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name);
            var uRoles = await _context.UserRoles.AsNoTracking().ToListAsync();
            var roleMap = uRoles.GroupBy(ur => ur.UserId).ToDictionary(g => g.Key, g => roles.TryGetValue(g.First().RoleId, out var rn) ? rn : "");
            var staffRates = await StaffOperationsUtility.GetStaffRatesAsync(_context, users, roleMap);

            var added = new List<WorkSchedule>();
            foreach (var prev in prevSchedules)
            {
                if (!activeIds.Contains(prev.UserId)) continue;
                // Không tự động nhân bản các ca trực thay đột xuất của Chủ quán (Admin) sang tuần kế tiếp
                if (roleMap.GetValueOrDefault(prev.UserId, "").Equals("Admin", StringComparison.OrdinalIgnoreCase)) continue;
                DateTime targetDate = prev.WorkDate.Date.AddDays(7);
                if (existingNext.Contains((prev.UserId, prev.ShiftId, targetDate))) continue;

                added.Add(new WorkSchedule
                {
                    UserId = prev.UserId,
                    ShiftId = prev.ShiftId,
                    WorkDate = targetDate,
                    Notes = string.IsNullOrWhiteSpace(prev.Notes) ? "Nhân bản từ tuần trước" : prev.Notes
                });
            }

            if (!added.Any())
            {
                TempData["ErrorMessage"] = "Toàn bộ ca từ tuần trước đã tồn tại trong tuần này.";
                return RedirectToAction(nameof(Index), new { tab = "lichca", weekStart = targetMon.ToString("yyyy-MM-dd"), scheduleRole });
            }

            _context.WorkSchedules.AddRange(added);
            await _context.SaveChangesAsync();

            var metaMap = await StaffOperationsUtility.GetScheduleMetaMapAsync(_context);
            foreach (var ws in added)
            {
                shifts.TryGetValue(ws.ShiftId, out var sh);
                decimal baseRate = staffRates.GetValueOrDefault(ws.UserId, 22000m);
                metaMap[ws.Id] = new WorkScheduleMeta
                {
                    Status = StaffOperationsUtility.StatusPlanned,
                    EffectiveHourlyRate = StaffOperationsUtility.ComputeEffectiveRate(baseRate, sh)
                };
            }
            await StaffOperationsUtility.SaveScheduleMetaMapAsync(_context, metaMap);

            TempData["SuccessMessage"] = $"Đã sao chép {added.Count} ca làm việc từ tuần {prevMon:dd/MM}–{prevSun:dd/MM} sang tuần {targetMon:dd/MM}–{targetSun:dd/MM}!";
            return RedirectToAction(nameof(Index), new { tab = "lichca", weekStart = targetMon.ToString("yyyy-MM-dd"), scheduleRole });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteSchedule(int id, string? weekStart = null, string? scheduleRole = null)
        {
            var ws = await _context.WorkSchedules.FindAsync(id);
            if (ws == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy lịch ca trực cần xóa.";
                return RedirectToAction(nameof(Index), new { tab = "lichca", weekStart, scheduleRole });
            }

            var metaMap = await StaffOperationsUtility.GetScheduleMetaMapAsync(_context);
            metaMap.TryGetValue(id, out var meta);
            string curStatus = meta?.Status ?? StaffOperationsUtility.StatusPlanned;

            bool isLockedByStatus = string.Equals(curStatus, StaffOperationsUtility.StatusActive, StringComparison.OrdinalIgnoreCase)
                || string.Equals(curStatus, StaffOperationsUtility.StatusHandedOver, StringComparison.OrdinalIgnoreCase)
                || string.Equals(curStatus, "Đã bàn giao", StringComparison.OrdinalIgnoreCase);

            var posSessions = await StaffOperationsUtility.GetPosShiftSessionsAsync(_context);
            var tkMetaMap = await StaffOperationsUtility.GetTimekeepingMetaMapAsync(_context);
            bool hasLinkedPosOrTk = posSessions.Any(s => s.WorkScheduleId == id)
                || tkMetaMap.Values.Any(t => t.WorkScheduleId == id);

            if (isLockedByStatus || hasLinkedPosOrTk)
            {
                TempData["ErrorMessage"] = "Không thể xóa ca đã phát sinh giờ làm việc hoặc giao dịch POS.";
                return RedirectToAction(nameof(Index), new { tab = "lichca", weekStart, scheduleRole });
            }

            _context.WorkSchedules.Remove(ws);
            await _context.SaveChangesAsync();

            var (removedPenCount, removedPenAmt) = await StaffOperationsUtility.RemoveUnsettledPenaltiesByScheduleAsync(_context, id);
            if (metaMap.Remove(id))
            {
                await StaffOperationsUtility.SaveScheduleMetaMapAsync(_context, metaMap);
            }

            TempData["SuccessMessage"] = removedPenCount > 0
                ? $"Đã xóa lịch ca trực [{curStatus}] và tự động hủy kèm {removedPenCount} phiếu phạt ({removedPenAmt:N0}đ) chưa quyết toán."
                : "Đã xóa lịch ca trực.";
            return RedirectToAction(nameof(Index), new { tab = "lichca", weekStart, scheduleRole });
        }

        [Authorize(Policy = "AdminOnly")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateStaffHourlyRate(int userId, decimal hourlyRate, string? returnTab = "bangluong", string? weekStart = null)
        {
            var user = await _context.Users.FindAsync(userId);
            if (user == null || hourlyRate < 15000m || hourlyRate > 500000m)
            {
                TempData["ErrorMessage"] = "Đơn giá giờ không hợp lệ (tối thiểu 15,000đ/h).";
                return RedirectToAction(nameof(Index), new { tab = returnTab, weekStart });
            }

            await StaffOperationsUtility.SaveStaffRateAsync(_context, userId, hourlyRate);
            TempData["SuccessMessage"] = $"Đã cập nhật bậc lương cơ bản của {StaffOperationsUtility.StripRoleSuffix(user.FullName)} thành {hourlyRate:N0}đ/giờ (đồng bộ sang Phân ca & Bảng lương).";
            return RedirectToAction(nameof(Index), new { tab = returnTab, weekStart });
        }

        // =========================================================================
        // 7. CHẤM CÔNG VÀO / RA CA (Timekeepings <-> Tự động cập nhật Trạng thái Lịch ca)
        // =========================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CheckInStaff(int userId)
        {
            var now = DateTime.Now;
            bool alreadyOpen = await _context.Timekeepings.AnyAsync(t => t.UserId == userId && t.WorkDate == now.Date && t.CheckOutTime == null);
            if (alreadyOpen)
            {
                TempData["ErrorMessage"] = "Nhân viên này đã Check-in vào ca hôm nay và chưa Check-out.";
                return RedirectToAction(nameof(Index), new { tab = "chamcong" });
            }

            var todaySchedules = await _context.WorkSchedules
                .Where(w => w.UserId == userId && w.WorkDate == now.Date)
                .ToListAsync();
            var schedule = todaySchedules.FirstOrDefault();
            var shift = schedule != null ? await _context.Shifts.FindAsync(schedule.ShiftId) : null;
            int lateMins = 0;
            if (shift != null && now.TimeOfDay > shift.StartTime)
            {
                lateMins = Math.Max(0, (int)(now.TimeOfDay - shift.StartTime).TotalMinutes);
            }

            _context.Timekeepings.Add(new Timekeeping
            {
                UserId = userId,
                WorkDate = now.Date,
                CheckInTime = now,
                LateMinutes = lateMins
            });
            await _context.SaveChangesAsync();

            if (todaySchedules.Any())
            {
                var metaMap = await StaffOperationsUtility.GetScheduleMetaMapAsync(_context);
                foreach (var ws in todaySchedules)
                {
                    var meta = metaMap.TryGetValue(ws.Id, out var m) ? m : new WorkScheduleMeta();
                    if (meta.Status == StaffOperationsUtility.StatusPlanned)
                    {
                        meta.Status = StaffOperationsUtility.StatusActive;
                        metaMap[ws.Id] = meta;
                    }
                }
                await StaffOperationsUtility.SaveScheduleMetaMapAsync(_context, metaMap);
            }

            TempData["SuccessMessage"] = $"Đã chấm công Check-in lúc {now:HH:mm} (Đi trễ: {lateMins} phút).";
            return RedirectToAction(nameof(Index), new { tab = "chamcong" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CheckOutStaff(int id)
        {
            var tk = await _context.Timekeepings.FindAsync(id);
            if (tk != null && tk.CheckOutTime == null)
            {
                var now = DateTime.Now;
                tk.CheckOutTime = now;
                tk.WorkHours = await StaffOperationsUtility.ComputeClampedWorkHoursAsync(_context, tk, now);
                tk.EarlyLeaveMinutes = 0;
                await _context.SaveChangesAsync();

                var todaySchedules = await _context.WorkSchedules
                    .Where(w => w.UserId == tk.UserId && w.WorkDate == tk.WorkDate)
                    .ToListAsync();
                if (todaySchedules.Any())
                {
                    var metaMap = await StaffOperationsUtility.GetScheduleMetaMapAsync(_context);
                    foreach (var ws in todaySchedules)
                    {
                        var meta = metaMap.TryGetValue(ws.Id, out var m) ? m : new WorkScheduleMeta();
                        if (meta.Status == StaffOperationsUtility.StatusActive || meta.Status == StaffOperationsUtility.StatusPlanned)
                        {
                            meta.Status = StaffOperationsUtility.StatusHandedOver;
                            metaMap[ws.Id] = meta;
                        }
                    }
                    await StaffOperationsUtility.SaveScheduleMetaMapAsync(_context, metaMap);
                }

                TempData["SuccessMessage"] = $"Đã Check-out hoàn tất ca làm: {tk.WorkHours} giờ công.";
            }
            return RedirectToAction(nameof(Index), new { tab = "chamcong" });
        }

        // =========================================================================
        // 8. TÍNH LƯƠNG THÁNG TỪ BẬC LƯƠNG NHÂN VIÊN & CHẤM CÔNG (Payrolls <-> PaymentVouchers)
        // =========================================================================
        [Authorize(Policy = "AdminOnly")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GeneratePayroll(int userId, int salaryMonth, int salaryYear, decimal allowance = 300000m, decimal bonus = 0m, bool createVoucher = true)
        {
            var user = await _context.Users.FindAsync(userId);
            if (user == null || salaryMonth < 1 || salaryMonth > 12 || allowance < 0m || bonus < 0m)
            {
                TempData["ErrorMessage"] = "Thông tin tính lương không hợp lệ (phụ cấp và thưởng không được âm).";
                return RedirectToAction(nameof(Index), new { tab = "bangluong" });
            }

            var res = await CalculateAndSavePayrollForUserAsync(user, salaryMonth, salaryYear, allowance, bonus, createVoucher);
            await _context.SaveChangesAsync();
            await StaffOperationsUtility.MarkPenaltiesSettledAsync(_context, userId, salaryMonth, salaryYear);

            string zeroWarn = (!res.IsAdmin && res.Hours <= 0m) ? " (⚠️ Cảnh báo: 0 giờ công chấm công trong tháng!)" : "";
            TempData["SuccessMessage"] = $"Đã tính lương T{salaryMonth}/{salaryYear} cho {res.CleanName}: {res.Hours:0.##}h × {res.Rate:N0}đ/h − Phạt {res.Penalty:N0}đ = Thực lĩnh {res.NetSalary:N0}đ{zeroWarn}";
            return RedirectToAction(nameof(Index), new { tab = "bangluong" });
        }

        [Authorize(Policy = "AdminOnly")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GenerateAllPayrolls(int salaryMonth, int salaryYear, decimal allowance = 300000m, decimal bonus = 0m, bool createVoucher = true)
        {
            if (salaryMonth < 1 || salaryMonth > 12 || salaryYear < 2024 || salaryYear > 2035 || allowance < 0m || bonus < 0m)
            {
                TempData["ErrorMessage"] = "Tháng/năm hoặc phụ cấp/thưởng tính lương hàng loạt không hợp lệ.";
                return RedirectToAction(nameof(Index), new { tab = "bangluong" });
            }

            var roles = await _context.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name);
            var userRoles = await _context.UserRoles.AsNoTracking().ToListAsync();
            var roleByUid = userRoles.GroupBy(x => x.UserId)
                .ToDictionary(g => g.Key, g => roles.GetValueOrDefault(g.First().RoleId, "Staff"));

            var activeUsers = await _context.Users.Where(u => u.IsActive).OrderBy(u => u.Id).ToListAsync();
            int closedCount = 0;
            int skippedCount = 0;
            decimal totalPayout = 0m;

            foreach (var u in activeUsers)
            {
                string rName = roleByUid.GetValueOrDefault(u.Id, "Staff");
                if (rName.Equals("Admin", StringComparison.OrdinalIgnoreCase)) continue;

                decimal mHours = await _context.Timekeepings.AsNoTracking()
                    .Where(t => t.UserId == u.Id && t.WorkDate.Month == salaryMonth && t.WorkDate.Year == salaryYear)
                    .SumAsync(t => (decimal?)t.WorkHours) ?? 0m;
                decimal pendingPen = await StaffOperationsUtility.GetPendingMonthlyPenaltyAmountAsync(_context, u.Id, salaryMonth, salaryYear);

                if (mHours <= 0m && pendingPen <= 0m)
                {
                    skippedCount++;
                    continue;
                }

                var res = await CalculateAndSavePayrollForUserAsync(u, salaryMonth, salaryYear, allowance, bonus, createVoucher);
                await StaffOperationsUtility.MarkPenaltiesSettledAsync(_context, u.Id, salaryMonth, salaryYear);
                closedCount++;
                totalPayout += res.NetSalary;
            }

            await _context.SaveChangesAsync();
            TempData[closedCount > 0 ? "SuccessMessage" : "ErrorMessage"] = closedCount > 0
                ? $"⚡ Đã chốt lương tự động cho {closedCount} nhân viên T{salaryMonth}/{salaryYear} (Tổng quỹ lương: {totalPayout:N0}đ • Bỏ qua {skippedCount} nhân sự 0 giờ công)."
                : $"Không có nhân viên nào phát sinh giờ công hoặc phiếu phạt trong T{salaryMonth}/{salaryYear} để chốt tự động.";
            return RedirectToAction(nameof(Index), new { tab = "bangluong" });
        }

        [Authorize(Policy = "AdminOnly")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeletePayroll(int payrollId)
        {
            var pr = await _context.Payrolls.FindAsync(payrollId);
            if (pr == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy bảng lương cần hủy chốt.";
                return RedirectToAction(nameof(Index), new { tab = "bangluong" });
            }

            string salaryCode = $"PC-L{pr.SalaryYear % 100:00}{pr.SalaryMonth:00}-{pr.UserId:00}";
            string legacyCode = $"PC-LUONG-{pr.SalaryMonth:00}{pr.UserId}";
            var linkedVouchers = await _context.PaymentVouchers
                .Where(v => v.Code == salaryCode || v.Code == legacyCode)
                .ToListAsync();
            if (linkedVouchers.Any())
            {
                _context.PaymentVouchers.RemoveRange(linkedVouchers);
            }

            await StaffOperationsUtility.UnsettlePenaltiesAsync(_context, pr.UserId, pr.SalaryMonth, pr.SalaryYear);
            var staffUser = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == pr.UserId);
            string staffName = StaffOperationsUtility.StripRoleSuffix(staffUser?.FullName ?? $"NV #{pr.UserId}");

            _context.Payrolls.Remove(pr);
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Đã hủy chốt bảng lương T{pr.SalaryMonth}/{pr.SalaryYear} của {staffName}, hoàn tác Phiếu Chi liên kết & mở lại phiếu phạt chờ trừ lương!";
            return RedirectToAction(nameof(Index), new { tab = "bangluong" });
        }

        private async Task<(string CleanName, decimal Hours, decimal Rate, decimal Penalty, decimal NetSalary, bool IsAdmin)> CalculateAndSavePayrollForUserAsync(
            User user,
            int salaryMonth,
            int salaryYear,
            decimal allowance,
            decimal bonus,
            bool createVoucher)
        {
            int userId = user.Id;
            var monthHours = await _context.Timekeepings.AsNoTracking()
                .Where(t => t.UserId == userId && t.WorkDate.Month == salaryMonth && t.WorkDate.Year == salaryYear)
                .SumAsync(t => (decimal?)t.WorkHours) ?? 0m;

            var roles = await _context.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name);
            var ur = await _context.UserRoles.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == userId);
            string roleName = ur != null && roles.TryGetValue(ur.RoleId, out var rn) ? rn : "";
            bool isTargetAdmin = roleName.Equals("Admin", StringComparison.OrdinalIgnoreCase);
            var rates = await StaffOperationsUtility.GetStaffRatesAsync(_context, new[] { user }, new Dictionary<int, string> { [userId] = roleName });
            decimal staffBaseRate = isTargetAdmin ? 0m : rates.GetValueOrDefault(userId, 22000m);

            var monthScheds = await _context.WorkSchedules.AsNoTracking()
                .Where(w => w.UserId == userId && w.WorkDate.Month == salaryMonth && w.WorkDate.Year == salaryYear)
                .ToListAsync();
            var shifts = await _context.Shifts.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s);
            var metaMap = await StaffOperationsUtility.GetScheduleMetaMapAsync(_context);

            decimal rate = staffBaseRate;
            if (!isTargetAdmin && monthScheds.Any())
            {
                var effRates = monthScheds.Select(w =>
                {
                    if (metaMap.TryGetValue(w.Id, out var m) && m.EffectiveHourlyRate > 0) return m.EffectiveHourlyRate;
                    shifts.TryGetValue(w.ShiftId, out var sh);
                    return StaffOperationsUtility.ComputeEffectiveRate(staffBaseRate, sh, false);
                }).ToList();
                rate = Math.Round(effRates.Average(), 0);
            }

            var existing = await _context.Payrolls.FirstOrDefaultAsync(p => p.UserId == userId && p.SalaryMonth == salaryMonth && p.SalaryYear == salaryYear);
            decimal pendingPenalty = isTargetAdmin ? 0m : await StaffOperationsUtility.GetPendingMonthlyPenaltyAmountAsync(_context, userId, salaryMonth, salaryYear);
            decimal penalty = isTargetAdmin ? 0m : (existing != null ? existing.Penalty + pendingPenalty : pendingPenalty);

            if (isTargetAdmin)
            {
                rate = 0m;
                allowance = 0m;
                bonus = 0m;
                penalty = 0m;
                createVoucher = false;
            }

            decimal baseSalary = Math.Round(monthHours * rate, 0);
            decimal netSalary = isTargetAdmin ? 0m : Math.Max(0m, baseSalary + allowance + bonus - penalty);

            if (existing != null)
            {
                existing.TotalHours = monthHours;
                existing.BaseSalary = baseSalary;
                existing.Allowance = allowance;
                existing.Bonus = bonus;
                existing.Penalty = penalty;
                existing.NetSalary = netSalary;
            }
            else
            {
                _context.Payrolls.Add(new Payroll
                {
                    UserId = userId,
                    SalaryMonth = salaryMonth,
                    SalaryYear = salaryYear,
                    TotalHours = monthHours,
                    BaseSalary = baseSalary,
                    Allowance = allowance,
                    Bonus = bonus,
                    Penalty = penalty,
                    NetSalary = netSalary
                });
            }

            string cleanName = StaffOperationsUtility.StripRoleSuffix(user.FullName);
            if (createVoucher && netSalary > 0)
            {
                const string salaryExpenseTypeName = "Chi trả lương nhân viên";
                var expType = await _context.ExpenseTypes.FirstOrDefaultAsync(e =>
                    e.Name == salaryExpenseTypeName || e.Name.Contains("lương"));
                if (expType == null)
                {
                    expType = new ExpenseType
                    {
                        Name = salaryExpenseTypeName,
                        Description = "Chi phí trả lương tháng cho nhân viên CLB"
                    };
                    _context.ExpenseTypes.Add(expType);
                    await _context.SaveChangesAsync();
                }

                if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var curAdmin) || curAdmin <= 0)
                    throw new UnauthorizedAccessException("Phiên đăng nhập không hợp lệ.");
                string salaryCode = $"PC-L{salaryYear % 100:00}{salaryMonth:00}-{user.Id:00}";
                string legacyCode = $"PC-LUONG-{salaryMonth:00}{user.Id}";
                var existingVoucher = await _context.PaymentVouchers
                    .FirstOrDefaultAsync(v => v.Code == salaryCode || v.Code == legacyCode);
                string purpose = Utilities.ValidationUtility.Truncate($"Chi lương T{salaryMonth}/{salaryYear} cho {cleanName} ({monthHours}h)", 255);
                string notes = Utilities.ValidationUtility.Truncate($"Bậc lương {rate:N0}đ/h, Phụ cấp {allowance:N0}đ, Thưởng {bonus:N0}đ, Phạt {penalty:N0}đ", 255);

                if (existingVoucher != null)
                {
                    existingVoucher.ExpenseTypeId = expType.Id;
                    existingVoucher.UserId = curAdmin;
                    existingVoucher.Code = salaryCode;
                    existingVoucher.Amount = netSalary;
                    existingVoucher.CreatedAt = DateTime.Now;
                    existingVoucher.ExpensePurpose = purpose;
                    existingVoucher.Notes = notes;
                }
                else
                {
                    _context.PaymentVouchers.Add(new PaymentVoucher
                    {
                        ExpenseTypeId = expType.Id,
                        UserId = curAdmin,
                        Code = salaryCode,
                        Amount = netSalary,
                        CreatedAt = DateTime.Now,
                        ExpensePurpose = purpose,
                        Notes = notes
                    });
                }
            }

            return (cleanName, monthHours, rate, penalty, netSalary, isTargetAdmin);
        }

        [Authorize(Policy = "AdminOrManager")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResolveShiftShortage(int sessionId, string decision)
        {
            int curUid = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) && uid > 0 ? uid : 1;
            var curUser = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == curUid);
            string resolverName = StaffOperationsUtility.StripRoleSuffix(curUser?.FullName ?? User.Identity?.Name ?? "Quản lý");

            var (ok, msg) = await StaffOperationsUtility.ResolveShiftShortageAsync(_context, sessionId, decision, resolverName);
            TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index), new { tab = "chamcong" });
        }

        [Authorize(Policy = "AdminOnly")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddOperationalPenalty(int userId, int salaryMonth, int salaryYear, decimal amount, string reason)
        {
            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null || amount <= 0m || string.IsNullOrWhiteSpace(reason))
            {
                TempData["ErrorMessage"] = "Vui lòng chọn nhân viên, số tiền phạt (> 0) và lý do vi phạm.";
                return RedirectToAction(nameof(Index), new { tab = "bangluong" });
            }

            int curUid = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) && uid > 0 ? uid : 1;
            var curUser = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == curUid);
            string creatorName = StaffOperationsUtility.StripRoleSuffix(curUser?.FullName ?? User.Identity?.Name ?? "Quản lý");
            string staffName = StaffOperationsUtility.StripRoleSuffix(user.FullName);

            await StaffOperationsUtility.AddPenaltyAsync(_context, new StaffPenaltyItem
            {
                UserId = userId,
                StaffName = staffName,
                SalaryMonth = Math.Clamp(salaryMonth, 1, 12),
                SalaryYear = Math.Clamp(salaryYear, 2024, 2035),
                Amount = Math.Round(amount, 0),
                SourceType = "Vi phạm vận hành",
                Reason = Utilities.ValidationUtility.Truncate(reason.Trim(), 200),
                CreatedByName = creatorName,
                CreatedAt = DateTime.Now,
                IsSettled = false
            });

            TempData["SuccessMessage"] = $"Đã ghi nhận phiếu phạt {amount:N0}đ cho {staffName} (T{salaryMonth}/{salaryYear}, tách biệt két POS).";
            return RedirectToAction(nameof(Index), new { tab = "bangluong" });
        }

        [Authorize(Policy = "AdminOrManager")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateAttendanceRules(
            bool demoModeBypassTimeLock = false,
            int? graceMinutes = null,
            int? maxLateMinutes = null,
            decimal? latePenaltyPerMinute = null,
            decimal? absencePenaltyAmount = null,
            bool lockNewTablesAfterCloseTime = false,
            bool applyLockAfterCloseOption = false,
            string? returnTab = "lichca",
            string? weekStart = null,
            string? scheduleRole = null)
        {
            var cfg = await StaffOperationsUtility.GetAttendanceRulesAsync(_context);
            cfg.DemoModeBypassTimeLock = demoModeBypassTimeLock;

            if (User.IsInRole("Admin"))
            {
                if (graceMinutes.HasValue) cfg.GraceMinutes = graceMinutes.Value;
                if (maxLateMinutes.HasValue) cfg.MaxLateMinutes = maxLateMinutes.Value;
                if (latePenaltyPerMinute.HasValue) cfg.LatePenaltyPerMinute = latePenaltyPerMinute.Value;
                if (absencePenaltyAmount.HasValue) cfg.AbsencePenaltyAmount = absencePenaltyAmount.Value;
                if (applyLockAfterCloseOption) cfg.LockNewTablesAfterCloseTime = lockNewTablesAfterCloseTime;
            }

            await StaffOperationsUtility.SaveAttendanceRulesAsync(_context, cfg);
            await StaffOperationsUtility.AutoSyncOverdueSchedulesAsync(_context);

            TempData["SuccessMessage"] = cfg.DemoModeBypassTimeLock
                ? "🧪 Đã BẬT Chế độ Demo (Tạm miễn giới hạn trễ 15p & khung giờ ca để test bảo vệ)!"
                : $"✅ Đã lưu Quy tắc Chấm công & Phạt (Ân hạn {cfg.GraceMinutes}p • Khóa Vắng sau {cfg.MaxLateMinutes}p • Phạt trễ {cfg.LatePenaltyPerMinute:N0}đ/p • Nghỉ KP {cfg.AbsencePenaltyAmount:N0}đ • Khóa mở bàn sau 23:59: {(cfg.LockNewTablesAfterCloseTime ? "BẬT" : "TẮT")} • Demo: TẮT).";

            return RedirectToAction(nameof(Index), new { tab = returnTab ?? "lichca", weekStart, scheduleRole });
        }

        // =========================================================================
        // 9. CẬP NHẬT MA TRẬN PHÂN QUYỀN (Permissions & RolePermissions)
        // =========================================================================
        [Authorize(Policy = "AdminOnly")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateRolePermissions(int roleId, int[]? permissionIds)
        {
            var role = await _context.Roles.FindAsync(roleId);
            if (role == null) return RedirectToAction(nameof(Index), new { tab = "phanquyen" });
            if (role.Name == "Admin")
            {
                TempData["ErrorMessage"] = "Vai trò Admin mặc định luôn có toàn bộ quyền hệ thống.";
                return RedirectToAction(nameof(Index), new { tab = "phanquyen" });
            }

            var allowedIds = new HashSet<int>();
            if (permissionIds != null)
            {
                if (string.Equals(role.Name, "Waiter", StringComparison.OrdinalIgnoreCase))
                {
                    int? safePosOrderId = await _context.Permissions.AsNoTracking()
                        .Where(p => p.Code == Utilities.PermissionUtility.PosSales)
                        .Select(p => (int?)p.Id)
                        .FirstOrDefaultAsync();
                    foreach (var pid in permissionIds.Distinct())
                    {
                        if (safePosOrderId.HasValue && pid == safePosOrderId.Value)
                        {
                            allowedIds.Add(pid);
                        }
                    }
                }
                else
                {
                    foreach (var pid in permissionIds.Distinct()) allowedIds.Add(pid);
                }
            }

            var oldRps = await _context.RolePermissions.Where(rp => rp.RoleId == roleId).ToListAsync();
            if (oldRps.Any()) _context.RolePermissions.RemoveRange(oldRps);

            foreach (var pid in allowedIds)
            {
                _context.RolePermissions.Add(new RolePermission { RoleId = roleId, PermissionId = pid });
            }
            await _context.SaveChangesAsync();
            TempData["SuccessMessage"] = string.Equals(role.Name, "Waiter", StringComparison.OrdinalIgnoreCase)
                ? "Đã cập nhật quyền cho vai trò 'Waiter' (các quyền két tiền, thanh toán và quản trị được khóa cứng an toàn)!"
                : $"Đã cập nhật ma trận quyền cho vai trò '{role.Name}' (có hiệu lực ngay tức thì)!";
            return RedirectToAction(nameof(Index), new { tab = "phanquyen" });
        }
    }
}
