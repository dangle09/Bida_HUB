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

        public static readonly string[] AllCodes =
        {
            ViewReports, PosSales, PosCashier, CancelInvoice, StockImport, HrManagement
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
