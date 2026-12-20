using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using QuanLyQuanBida.Data;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace QuanLyQuanBida.Utilities
{
    /// <summary>
    /// Kiểm tra và thực thi phân quyền động theo thời gian thực từ bảng SQL Roles &amp; RolePermissions.
    /// Khi Admin bật/tắt checkbox trong Ma trận Quyền (/Staff), quyền hiệu lực thay đổi ngay lập tức.
    /// </summary>
    public static class PermissionUtility
    {
        public const string ViewReports = "VIEW_REPORTS";
        public const string PosSales = "POS_SALES";
        public const string PosCashier = "POS_CASHIER";
        public const string CancelInvoice = "CANCEL_INVOICE";
        public const string StockImport = "STOCK_IMPORT";
        public const string HrManagement = "HR_MANAGEMENT";
        public const string AiManageSessions = "AI_MANAGE_SESSIONS";

        public static readonly string[] AllCodes =
        {
            ViewReports, PosSales, PosCashier, CancelInvoice, StockImport, HrManagement, AiManageSessions
        };

        public static HashSet<string> GetUserPermissions(QuanLyQuanBidaContext context, ClaimsPrincipal? user)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (user?.Identity == null || !user.Identity.IsAuthenticated)
                return result;

            int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out int uid);

            List<int> roleIds;
            List<string> roleNames;

            if (uid > 0)
            {
                var assigned = (from ur in context.UserRoles.AsNoTracking()
                                join r in context.Roles.AsNoTracking() on ur.RoleId equals r.Id
                                where ur.UserId == uid
                                select new { r.Id, r.Name }).ToList();
                roleIds = assigned.Select(x => x.Id).ToList();
                roleNames = assigned.Select(x => x.Name).ToList();
            }
            else
            {
                roleNames = user.FindAll(ClaimTypes.Role).Select(c => c.Value).Distinct().ToList();
                roleIds = context.Roles.AsNoTracking()
                    .Where(r => roleNames.Contains(r.Name))
                    .Select(r => r.Id)
                    .ToList();
            }

            if (roleNames.Any(rn => string.Equals(rn, "Admin", StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var c in AllCodes) result.Add(c);
                return result;
            }

            if (roleIds.Count == 0)
                return result;

            var codes = (from rp in context.RolePermissions.AsNoTracking()
                         join p in context.Permissions.AsNoTracking() on rp.PermissionId equals p.Id
                         where roleIds.Contains(rp.RoleId)
                         select p.Code).ToList();

            foreach (var code in codes)
            {
                if (!string.IsNullOrWhiteSpace(code)) result.Add(code);
            }

            // Hard guardrail: Vai trò Waiter KHÔNG BAO GIỜ được phép giữ quyền két tiền, hủy bill, kho, nhân sự hay báo cáo tài chính
            if (roleNames.Any() && roleNames.All(rn => string.Equals(rn, "Waiter", StringComparison.OrdinalIgnoreCase)))
            {
                result.RemoveWhere(c => !string.Equals(c, PosSales, StringComparison.OrdinalIgnoreCase));
            }
            return result;
        }

        public static bool HasPermission(QuanLyQuanBidaContext context, ClaimsPrincipal? user, string permissionCode)
            => GetUserPermissions(context, user).Contains(permissionCode);

        public static async Task<HashSet<string>> GetUserPermissionsAsync(QuanLyQuanBidaContext context, ClaimsPrincipal? user)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (user?.Identity == null || !user.Identity.IsAuthenticated)
                return result;

            int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out int uid);

            List<int> roleIds;
            List<string> roleNames;

            if (uid > 0)
            {
                var assigned = await (from ur in context.UserRoles.AsNoTracking()
                                      join r in context.Roles.AsNoTracking() on ur.RoleId equals r.Id
                                      where ur.UserId == uid
                                      select new { r.Id, r.Name }).ToListAsync();
                roleIds = assigned.Select(x => x.Id).ToList();
                roleNames = assigned.Select(x => x.Name).ToList();
            }
            else
            {
                roleNames = user.FindAll(ClaimTypes.Role).Select(c => c.Value).Distinct().ToList();
                roleIds = await context.Roles.AsNoTracking()
                    .Where(r => roleNames.Contains(r.Name))
                    .Select(r => r.Id)
                    .ToListAsync();
            }

            if (roleNames.Any(rn => string.Equals(rn, "Admin", StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var c in AllCodes) result.Add(c);
                return result;
            }

            if (roleIds.Count == 0)
                return result;

            var codes = await (from rp in context.RolePermissions.AsNoTracking()
                               join p in context.Permissions.AsNoTracking() on rp.PermissionId equals p.Id
                               where roleIds.Contains(rp.RoleId)
                               select p.Code).ToListAsync();

            foreach (var code in codes)
            {
                if (!string.IsNullOrWhiteSpace(code)) result.Add(code);
            }

            // Hard guardrail: Vai trò Waiter KHÔNG BAO GIỜ được phép giữ quyền két tiền, hủy bill, kho, nhân sự hay báo cáo tài chính
            if (roleNames.Any() && roleNames.All(rn => string.Equals(rn, "Waiter", StringComparison.OrdinalIgnoreCase)))
            {
                result.RemoveWhere(c => !string.Equals(c, PosSales, StringComparison.OrdinalIgnoreCase));
            }
            return result;
        }

        public static async Task<bool> HasPermissionAsync(QuanLyQuanBidaContext context, ClaimsPrincipal? user, string permissionCode)
            => (await GetUserPermissionsAsync(context, user)).Contains(permissionCode);

        public static AccessDenialInfo DescribeAccessDenial(QuanLyQuanBidaContext context, ClaimsPrincipal? user, string? returnUrl)
        {
            var perms = GetUserPermissions(context, user);
            bool isAuthenticated = user?.Identity?.IsAuthenticated == true;
            bool isAdmin = user?.IsInRole("Admin") == true;
            bool isManager = !isAdmin && user?.IsInRole("Manager") == true;
            bool isCashier = !isAdmin && !isManager && user?.IsInRole("Cashier") == true;
            bool isWaiter = isAuthenticated && !isAdmin && !isManager && !isCashier;

            string roleKey = !isAuthenticated ? "Anonymous"
                : isAdmin ? "Admin"
                : isManager ? "Manager"
                : isCashier ? "Cashier"
                : "Waiter";

            string roleBadgeText = roleKey switch
            {
                "Admin" => "👑 Quản trị viên (Admin)",
                "Manager" => "⭐ Quản lý cơ sở (Manager)",
                "Cashier" => "👤 Thu ngân POS (Cashier)",
                "Waiter" => "🎱 Phục vụ bàn (Waiter)",
                _ => "Khách chưa đăng nhập"
            };

            string roleScopeSummary = roleKey switch
            {
                "Admin" => "Toàn quyền điều hành hệ thống, nhân sự, bảng lương, cài đặt và Ma trận Phân quyền RBAC.",
                "Manager" => "Điều hành vận hành POS, danh mục/thực đơn, bàn & giá, kho hàng, giải đấu và nhân sự/phân ca (nếu bật HR_MANAGEMENT); các mục AdminOnly (Cài đặt, tài khoản NV, bảng lương, Ma trận quyền) và báo cáo doanh thu tổng (VIEW_REPORTS khi chưa cấp) được bảo vệ.",
                "Cashier" => "Truy cập Bàn làm việc Thu ngân, Sơ đồ bàn POS & két thu ngân (POS_CASHIER), Hóa đơn, Hội viên/Tủ đồ, xem Thực đơn & Lịch cá nhân; các phân hệ quản trị, báo cáo tổng và kho (trừ khi được Admin bật thêm quyền) được bảo vệ.",
                "Waiter" => "Chỉ thao tác Mở bàn, Gọi món F&B & Đổi bàn trên POS (khi Thu ngân/Quản lý đã mở ca), xem Thực đơn và Lịch trực cá nhân (/MySchedule); các phân hệ két tiền, Checkout, Hóa đơn, Hội viên, Kho, Báo cáo và Quản trị đều bị khóa cứng.",
                _ => "Bạn cần đăng nhập bằng tài khoản nội bộ hợp lệ để truy cập khu vực quản trị."
            };

            string rawUrl = (returnUrl ?? string.Empty).Trim();
            string pathOnly = rawUrl.Split('?')[0].Trim('/').ToLowerInvariant();
            string[] segs = string.IsNullOrEmpty(pathOnly) ? Array.Empty<string>() : pathOnly.Split('/', StringSplitOptions.RemoveEmptyEntries);
            string ctrl = segs.Length > 0 ? segs[0] : "";
            string act = segs.Length > 1 ? segs[1] : "";

            string targetLabel;
            string requirementLabel;
            string reason;

            if (!isAuthenticated)
            {
                targetLabel = string.IsNullOrWhiteSpace(rawUrl) ? "Khu vực Quản trị & POS" : rawUrl;
                requirementLabel = "Yêu cầu đăng nhập hệ thống";
                reason = "Phiên làm việc hiện chưa đăng nhập hoặc đã hết hạn. Vui lòng đăng nhập lại bằng tài khoản có quyền phù hợp.";
            }
            else if (ctrl == "reports")
            {
                targetLabel = "Doanh thu & Báo cáo (/Reports)";
                requirementLabel = "Quyền RBAC: VIEW_REPORTS";
                reason = isManager
                    ? "Phân hệ Báo cáo Doanh thu tổng, Phiếu chi & Lợi nhuận yêu cầu quyền VIEW_REPORTS. Tài khoản Quản lý cơ sở (Manager) hiện chưa được bật quyền này (Admin có thể cấu hình tại /Staff → Ma trận Phân quyền)."
                    : isCashier
                        ? "Báo cáo Doanh thu & Lợi nhuận toàn CLB yêu cầu quyền VIEW_REPORTS trong Ma trận Phân quyền. Vai trò Thu ngân (Cashier) mặc định chỉ theo dõi hóa đơn và doanh thu ca trực của bản thân."
                        : "Vai trò Phục vụ bàn (Waiter) bị khóa cứng khỏi phân hệ Báo cáo Tài chính & Doanh thu.";
            }
            else if (ctrl == "settings")
            {
                targetLabel = "Cài đặt Hệ thống CLB (/Settings)";
                requirementLabel = "Vai trò: AdminOnly (Chỉ Quản trị viên)";
                reason = "Cấu hình thông tin CLB, tài khoản VietQR, khung ca làm việc, footer hóa đơn K80 và kết nối Gemini API chỉ dành riêng cho Quản trị viên (Admin).";
            }
            else if (ctrl == "staff")
            {
                bool isAdminSubAction = act is "create" or "edit" or "delete" or "toggleactive"
                    or "updatestaffhourlyrate" or "generatepayroll" or "generateallpayrolls"
                    or "deletepayroll" or "addoperationalpenalty" or "updaterolepermissions";
                if (isAdminSubAction)
                {
                    targetLabel = "Quản trị Tài khoản, Bảng lương & Phân quyền (/Staff)";
                    requirementLabel = "Vai trò: AdminOnly (Chỉ Quản trị viên)";
                    reason = isManager
                        ? "Quản lý cơ sở (Manager) được truy cập /Staff để xếp ca, chấm công và duyệt hụt két khi bật quyền HR_MANAGEMENT; riêng thao tác tạo/sửa/khóa tài khoản, chốt bảng lương, lập phiếu phạt và chỉnh Ma trận Phân quyền chỉ dành riêng cho Admin."
                        : "Thao tác quản trị tài khoản nhân viên, bảng lương và Ma trận Phân quyền chỉ dành riêng cho Quản trị viên (Admin).";
                }
                else
                {
                    targetLabel = "Nhân sự & Phân ca (/Staff)";
                    requirementLabel = "Quyền RBAC: HR_MANAGEMENT";
                    reason = isManager
                        ? "Truy cập Nhân sự & Phân ca yêu cầu quyền HR_MANAGEMENT trong Ma trận Phân quyền. Hiện Admin đang tắt quyền HR_MANAGEMENT đối với vai trò Manager."
                        : "Quản lý Nhân sự & Phân ca yêu cầu quyền HR_MANAGEMENT (mặc định cấp cho Admin & Manager). Để xem lịch làm việc của bạn, vui lòng mở mục Lịch trực & Công cá nhân (/MySchedule).";
                }
            }
            else if (ctrl == "inventory")
            {
                targetLabel = "Kho & Nhập hàng (/Inventory)";
                requirementLabel = "Quyền RBAC: STOCK_IMPORT";
                reason = isWaiter
                    ? "Vai trò Phục vụ bàn (Waiter) bị khóa cứng khỏi Kho hàng, Phiếu nhập VAT & Giá vốn MAC; bạn chỉ xem giá bán phục vụ tại Thực đơn & Dịch vụ."
                    : "Phân hệ Kho hàng, Nhập kho VAT & Giá vốn MAC yêu cầu quyền STOCK_IMPORT trong Ma trận Phân quyền.";
            }
            else if (ctrl == "pos")
            {
                bool isStructureAction = act.Contains("table") || act.Contains("timeslot");
                if (isStructureAction)
                {
                    targetLabel = "Cấu hình Bàn & Khung giờ POS (/Pos)";
                    requirementLabel = "Vai trò: AdminOrManager";
                    reason = "Thao tác thêm/sửa/xóa bàn hoặc điều chỉnh khung giờ giá trực tiếp trên POS chỉ dành cho Quản lý (Manager) và Admin.";
                }
                else
                {
                    targetLabel = "Sơ đồ bàn POS (/Pos)";
                    requirementLabel = "Quyền RBAC: POS_SALES";
                    reason = "Truy cập Sơ đồ bàn POS yêu cầu quyền POS_SALES trong Ma trận Phân quyền (hiện vai trò của bạn chưa được bật quyền này).";
                }
            }
            else if (ctrl == "dashboard")
            {
                targetLabel = "Trang chủ Tổng quan (/Dashboard)";
                requirementLabel = "Vai trò: CashierOrAbove (Thu ngân trở lên)";
                reason = "Trang chủ Tổng quan áp dụng cho Thu ngân (Cashier), Quản lý (Manager) và Admin. Tài khoản Phục vụ bàn (Waiter) tác nghiệp trực tiếp tại Sơ đồ bàn (POS), Thực đơn và Lịch trực cá nhân.";
            }
            else if (ctrl == "invoices")
            {
                targetLabel = "Hóa đơn & Thu ngân (/Invoices)";
                requirementLabel = "Vai trò: CashierOrAbove (Thu ngân trở lên)";
                reason = "Sổ Hóa đơn & Giao dịch Thu ngân chỉ mở từ Thu ngân (Cashier) trở lên. Vai trò Phục vụ (Waiter) chỉ phụ trách mở bàn và gọi món; khi khách thanh toán, vui lòng báo Thu ngân đứng ca.";
            }
            else if (ctrl == "customers")
            {
                targetLabel = "Khách hàng, Hội viên VIP & Tủ đồ (/Customers)";
                requirementLabel = "Vai trò: CashierOrAbove (Thu ngân trở lên)";
                reason = "Quản lý Hội viên VIP, Ví thành viên, Cơ gửi & Tủ đồ cá nhân chỉ mở cho Thu ngân (Cashier), Quản lý (Manager) và Admin.";
            }
            else if (ctrl == "categories")
            {
                targetLabel = "Danh mục Hàng hóa (/Categories)";
                requirementLabel = "Vai trò: AdminOrManager";
                reason = "Quản lý Danh mục hàng hóa & dịch vụ chỉ dành cho Quản lý (Manager) và Admin.";
            }
            else if (ctrl == "menu" && act is "create" or "edit" or "delete" or "togglestatus")
            {
                targetLabel = "Thêm / Sửa / Xóa Thực đơn (/Menu)";
                requirementLabel = "Vai trò: AdminOrManager";
                reason = "Thu ngân (Cashier) và Phục vụ (Waiter) chỉ được xem & tìm kiếm Thực đơn; quyền Thêm/Sửa/Xóa hoặc Tạm ngưng món chỉ dành cho Quản lý (Manager) và Admin.";
            }
            else if (ctrl == "tables")
            {
                targetLabel = "Quản lý Bàn & Bảng giá (/Tables)";
                requirementLabel = "Vai trò: AdminOrManager";
                reason = "Cấu hình danh sách bàn, phiếu bảo trì, khung giờ giá và khuyến mãi chỉ dành cho Quản lý (Manager) và Admin.";
            }
            else if (ctrl == "tournaments")
            {
                targetLabel = "Giải đấu Giao lưu (/Tournaments)";
                requirementLabel = "Vai trò: AdminOrManager";
                reason = "Quản lý Giải đấu, xếp cặp và cập nhật tỷ số chỉ dành cho Quản lý (Manager) và Admin.";
            }
            else if (ctrl == "aiassistant")
            {
                if (act is "deletesession" or "deletequicksession" or "clearsession")
                {
                    targetLabel = "Xóa lịch sử & Phiên hội thoại AI (/AiAssistant)";
                    requirementLabel = "Quyền RBAC: AI_MANAGE_SESSIONS";
                    reason = isWaiter
                        ? "Vai trò Phục vụ bàn (Waiter) bị khóa cứng khỏi thao tác xóa lịch sử / phiên hội thoại AI."
                        : "Xóa lịch sử hoặc xóa vĩnh viễn phiên hội thoại AI yêu cầu quyền AI_MANAGE_SESSIONS trong Ma trận Phân quyền (/Staff → Ma trận Quyền).";
                }
                else
                {
                    targetLabel = "Trung tâm AI Trợ lý Điều hành (/AiAssistant)";
                    requirementLabel = "Vai trò: AdminOrManager";
                    reason = "Trang điều hành AI toàn màn hình dành cho Quản lý (Manager) và Admin. Nhân sự Thu ngân / Phục vụ vui lòng sử dụng khung Chat nhanh AI ở góc phải màn hình.";
                }
            }
            else
            {
                targetLabel = string.IsNullOrWhiteSpace(rawUrl) ? "Chức năng hệ thống được bảo vệ" : rawUrl;
                requirementLabel = "Chính sách phân quyền & Ma trận RBAC";
                reason = "Tài khoản hiện tại không đủ vai trò hoặc quyền RBAC tương ứng để truy cập chức năng vừa yêu cầu.";
            }

            return new AccessDenialInfo
            {
                ReturnUrl = rawUrl,
                TargetLabel = targetLabel,
                RequirementLabel = requirementLabel,
                Reason = reason,
                RoleKey = roleKey,
                RoleBadgeText = roleBadgeText,
                RoleScopeSummary = roleScopeSummary,
                EffectivePermissions = AllCodes.Where(perms.Contains).ToList(),
                CanAccessDashboard = isAdmin || isManager || isCashier,
                CanAccessPos = perms.Contains(PosSales),
                IsAuthenticated = isAuthenticated
            };
        }
    }

    public class AccessDenialInfo
    {
        public string ReturnUrl { get; set; } = "";
        public string TargetLabel { get; set; } = "";
        public string RequirementLabel { get; set; } = "";
        public string Reason { get; set; } = "";
        public string RoleKey { get; set; } = "";
        public string RoleBadgeText { get; set; } = "";
        public string RoleScopeSummary { get; set; } = "";
        public List<string> EffectivePermissions { get; set; } = new();
        public bool CanAccessDashboard { get; set; }
        public bool CanAccessPos { get; set; }
        public bool IsAuthenticated { get; set; }
    }

    public class PermissionRequirement : IAuthorizationRequirement
    {
        public string PermissionCode { get; }
        public PermissionRequirement(string permissionCode) => PermissionCode = permissionCode;
    }

    public class DynamicPermissionHandler : AuthorizationHandler<PermissionRequirement>
    {
        private readonly QuanLyQuanBidaContext _context;

        public DynamicPermissionHandler(QuanLyQuanBidaContext context)
        {
            _context = context;
        }

        protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
        {
            if (await PermissionUtility.HasPermissionAsync(_context, context.User, requirement.PermissionCode))
            {
                context.Succeed(requirement);
            }
        }
    }
}
