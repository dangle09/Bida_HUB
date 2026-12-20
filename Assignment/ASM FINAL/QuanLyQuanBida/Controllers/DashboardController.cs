using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Utilities;
using QuanLyQuanBida.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace QuanLyQuanBida.Controllers
{
    // ===================================================================================
    // CONTROLLER: TRANG CHỦ TỔNG QUAN HỆ THỐNG QUẢN TRỊ (DASHBOARD)
    // - Route: /Dashboard hoặc /Dashboard/Index
    // - Tổng hợp & đồng bộ 100% số liệu trực tiếp từ SQL Server qua EF Core
    // - Phân quyền: CashierOrAbove (Admin: full quản trị, Manager: vận hành trừ nhật ký bảo mật, Cashier: chỉ tác vụ thu ngân ca trực; Waiter: 403)
    // ===================================================================================
    [Authorize(Policy = "CashierOrAbove")]
    public class DashboardController : Controller
    {
        private readonly QuanLyQuanBidaContext _context;

        public DashboardController(QuanLyQuanBidaContext context)
        {
            _context = context;
        }

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> Index()
        {
            bool isAdmin = User.IsInRole("Admin");
            bool isAdminOrManager = isAdmin || User.IsInRole("Manager");
            bool canViewReports = isAdmin || await PermissionUtility.HasPermissionAsync(_context, User, PermissionUtility.ViewReports);
            int curUid = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) && uid > 0 ? uid : 1;

            ViewData["Title"] = isAdminOrManager
                ? "Trang chủ Tổng quan - BOLT BILLIARDS"
                : "Bàn làm việc Thu ngân - BOLT BILLIARDS";

            var today = DateTime.Today;

            var invoices = await _context.Invoices.AsNoTracking().OrderByDescending(i => i.StartTime).ToListAsync();
            var invoiceDetails = await _context.InvoiceDetails.AsNoTracking().ToListAsync();
            var invoicePayments = await _context.InvoicePayments.AsNoTracking().ToListAsync();
            var vouchers = await _context.PaymentVouchers.AsNoTracking().ToListAsync();
            var tables = await _context.BilliardTables.AsNoTracking().ToListAsync();
            var areas = await _context.TableAreas.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
            var categories = await _context.Categories.AsNoTracking().ToListAsync();
            var items = await _context.ServiceItems.AsNoTracking().ToListAsync();
            var inventories = await _context.Inventories.AsNoTracking().ToListAsync();
            var receiptDetails = await _context.GoodsReceiptDetails.AsNoTracking().ToListAsync();
            var users = await _context.Users.AsNoTracking().ToListAsync();
            var customers = await _context.Customers.AsNoTracking().OrderByDescending(c => c.AccumulatedPoints).ToListAsync();
            var tiers = await _context.MembershipTiers.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t);
            var recentLogs = await _context.ActivityLogs.AsNoTracking().OrderByDescending(l => l.CreatedAt).Take(7).ToListAsync();

            var tableDict = tables.ToDictionary(t => t.Id, t => t);
            var customerDict = customers.ToDictionary(c => c.Id, c => c.FullName);
            var userDict = users.ToDictionary(u => u.Id, u => u.FullName);
            var catDict = categories.ToDictionary(c => c.Id, c => c.Name);
            var itemDict = items.ToDictionary(i => i.Id, i => i);

            // Tính toán tồn kho & giá trị kho MAC đồng bộ 100% với /Inventory & /Menu
            var invDict = inventories.GroupBy(i => i.ServiceItemId)
                .ToDictionary(g => g.Key, g => new { Stock = g.Sum(x => x.StockQuantity), Reorder = g.First().ReorderLevel });
            var avgCostDict = await InventoryUtility.GetCostDictionaryAsync(_context, items, receiptDetails);

            var inventoryRows = items.Select(i =>
            {
                int stock = invDict.ContainsKey(i.Id) ? invDict[i.Id].Stock : 0;
                int reorder = invDict.ContainsKey(i.Id) ? invDict[i.Id].Reorder : 10;
                decimal cost = avgCostDict.ContainsKey(i.Id) ? avgCostDict[i.Id] : Math.Round(i.UnitPrice * 0.58m, 0);
                return new InventoryItemRow
                {
                    ServiceItemId = i.Id,
                    Code = i.Code,
                    Name = i.Name,
                    CategoryName = catDict.ContainsKey(i.CategoryId) ? catDict[i.CategoryId] : "Khác",
                    Unit = i.Unit,
                    Image = i.Image,
                    StockQuantity = stock,
                    ReorderLevel = reorder,
                    AvgImportPrice = cost,
                    UnitPrice = i.UnitPrice,
                    IsActive = i.IsActive
                };
            }).ToList();

            var paidInvoices = invoices.Where(i => i.Status == "Đã thanh toán").ToList();
            var earnedPaidInvoices = paidInvoices.Where(i => !CustomerCodeUtility.IsWalletTopUpInvoice(i.InvoiceCode)).ToList();
            var paidIds = earnedPaidInvoices.Select(i => i.Id).ToHashSet();
            var payByInvoice = invoicePayments.GroupBy(p => p.InvoiceId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.PaymentTime).First());
            DateTime EffectivePaidAt(Models.Invoice i) => payByInvoice.TryGetValue(i.Id, out var pay) ? pay.PaymentTime : (i.EndTime ?? i.StartTime);

            // Ca POS đang trực & cảnh báo hụt két
            var allShiftSessions = await StaffOperationsUtility.GetPosShiftSessionsAsync(_context);
            var openShift = allShiftSessions.FirstOrDefault(s => string.Equals(s.Status, "OPEN", StringComparison.OrdinalIgnoreCase));
            bool isShiftOwned = openShift != null && openShift.UserId == curUid;
            var activeShiftSummary = await StaffOperationsUtility.ComputeLiveShiftSummaryAsync(_context, openShift);
            var pendingShortages = allShiftSessions
                .Where(s => string.Equals(s.Status, "CLOSED", StringComparison.OrdinalIgnoreCase)
                            && s.Variance < 0m
                            && string.Equals(s.ReconciliationStatus, "Chờ duyệt hụt két", StringComparison.OrdinalIgnoreCase))
                .ToList();

            // Công suất bàn theo khu vực
            var areaRows = areas.Select(a =>
            {
                var areaTables = tables.Where(t => t.TableAreaId == a.Id).ToList();
                return new AreaOccupancyRow
                {
                    AreaName = a.Name ?? $"Khu vực #{a.Id}",
                    TotalCount = areaTables.Count,
                    PlayingCount = areaTables.Count(t => string.Equals(t.Status, "Đang chơi", StringComparison.OrdinalIgnoreCase)),
                    ReservedCount = areaTables.Count(t => (t.Status ?? string.Empty).Contains("đặt", StringComparison.OrdinalIgnoreCase)),
                    AvailableCount = areaTables.Count(t => string.Equals(t.Status, "Trống", StringComparison.OrdinalIgnoreCase))
                };
            }).ToList();

            // Hóa đơn gần đây:
            // - Admin/Manager: sắp xếp theo thời điểm thanh toán/hoạt động mới nhất
            // - Cashier: CHỈ lọc các hóa đơn thuộc ca POS hiện tại của thu ngân đó
            IEnumerable<Models.Invoice> recentSource;
            if (isAdminOrManager)
            {
                recentSource = invoices
                    .OrderByDescending(i => i.Status == "Đã thanh toán" ? EffectivePaidAt(i) : i.StartTime)
                    .ThenByDescending(i => i.Id)
                    .Take(6);
            }
            else if (isShiftOwned && openShift != null)
            {
                var shiftMap = await StaffOperationsUtility.GetPaymentShiftMapAsync(_context);
                var shiftPayIds = shiftMap.Where(kv => kv.Value == openShift.Id).Select(kv => kv.Key).ToHashSet();
                var shiftPaidInvoiceIds = invoicePayments
                    .Where(p => shiftPayIds.Contains(p.Id) || (!shiftMap.ContainsKey(p.Id) && p.PaymentTime >= openShift.OpenedAt))
                    .Select(p => p.InvoiceId)
                    .ToHashSet();

                recentSource = invoices
                    .Where(i =>
                        (i.Status == "Đã thanh toán" && shiftPaidInvoiceIds.Contains(i.Id))
                        || (i.Status == "Đang chơi" && (i.UserId == curUid || i.StartTime >= openShift.OpenedAt.AddMinutes(-1))))
                    .OrderByDescending(i => i.Status == "Đã thanh toán" ? EffectivePaidAt(i) : i.StartTime)
                    .ThenByDescending(i => i.Id)
                    .Take(8);
            }
            else
            {
                recentSource = Enumerable.Empty<Models.Invoice>();
            }

            var recentInvoices = recentSource.Select(inv => new InvoiceRowViewModel
            {
                Id = inv.Id,
                InvoiceCode = inv.InvoiceCode,
                TableName = tableDict.ContainsKey(inv.BilliardTableId) ? tableDict[inv.BilliardTableId].Name : $"Bàn #{inv.BilliardTableId}",
                CustomerName = customerDict.ContainsKey(inv.CustomerId) ? customerDict[inv.CustomerId] : "Khách vãng lai",
                StaffName = userDict.ContainsKey(inv.UserId) ? userDict[inv.UserId] : $"NV #{inv.UserId}",
                StartTime = inv.Status == "Đã thanh toán" ? EffectivePaidAt(inv) : inv.StartTime,
                TotalPayment = inv.TotalPayment,
                Status = inv.Status
            }).ToList();

            // Top món bán chạy
            var topItems = invoiceDetails
                .Where(d => paidIds.Contains(d.InvoiceId))
                .GroupBy(d => d.ServiceItemId)
                .Select(g => new TopItemSalesRow
                {
                    Code = itemDict.ContainsKey(g.Key) ? itemDict[g.Key].Code : $"SP#{g.Key}",
                    Name = itemDict.ContainsKey(g.Key) ? itemDict[g.Key].Name : $"Món #{g.Key}",
                    Unit = itemDict.ContainsKey(g.Key) ? itemDict[g.Key].Unit : "Phần",
                    TotalQty = g.Sum(x => x.Quantity),
                    TotalRevenue = g.Sum(x => x.TotalAmount)
                })
                .OrderByDescending(x => x.TotalQty)
                .ThenByDescending(x => x.TotalRevenue)
                .Take(5)
                .ToList();

            // Top 7 hội viên VIP tích điểm (chỉ tính Hội viên chính thức)
            var officialMembers = customers.Where(DropdownSortUtility.IsOfficialMember).ToList();
            var spendByCust = earnedPaidInvoices.GroupBy(i => i.CustomerId)
                .ToDictionary(g => g.Key, g => new { Total = g.Sum(x => x.TotalPayment), Count = g.Count() });
            var topCustomers = officialMembers.Take(7).Select(c => new CustomerRowViewModel
            {
                Id = c.Id,
                Code = c.Code,
                FullName = c.FullName,
                PhoneNumber = c.PhoneNumber,
                TierName = tiers.ContainsKey(c.MembershipTierId) ? tiers[c.MembershipTierId].Name : "Hội viên",
                AccumulatedPoints = c.AccumulatedPoints,
                TotalSpent = spendByCust.ContainsKey(c.Id) ? spendByCust[c.Id].Total : 0m,
                InvoiceCount = spendByCust.ContainsKey(c.Id) ? spendByCust[c.Id].Count : 0
            }).ToList();

            decimal todayPaidRevenue = earnedPaidInvoices.Where(i => EffectivePaidAt(i).Date == today).Sum(i => i.TotalPayment);
            decimal ownShiftRevenue = isShiftOwned
                ? (activeShiftSummary.CashSales + activeShiftSummary.VietQrSales + activeShiftSummary.CardSales + activeShiftSummary.WalletSales)
                : 0m;

            var vm = new DashboardOverviewViewModel
            {
                // Phân quyền dữ liệu ngay từ Server:
                // - Admin hoặc có VIEW_REPORTS: thấy Tổng doanh thu CLB (đã loại trừ phiếu thu hộ nạp ví NAPVI- để không trùng khi tiêu dùng bằng Ví), Hôm nay, Tổng chi phí (loại trừ PC-HC- hoàn quỹ)
                // - Manager (không có VIEW_REPORTS): ẩn tổng doanh thu & chi phí CLB
                // - Cashier: chỉ thấy số liệu ca trực của bản thân
                TotalRevenue = canViewReports ? earnedPaidInvoices.Sum(i => i.TotalPayment) : 0m,
                TodayRevenue = canViewReports ? todayPaidRevenue : ownShiftRevenue,
                TotalExpenses = canViewReports ? vouchers.Where(v => !v.Code.StartsWith("PC-HC-", StringComparison.OrdinalIgnoreCase)).Sum(v => v.Amount) : 0m,
                PlayingTables = tables.Count(t => t.Status == "Đang chơi"),
                TotalTables = tables.Count,
                PaidInvoicesCount = earnedPaidInvoices.Count,
                PlayingInvoicesCount = invoices.Count(i => i.Status == "Đang chơi"),
                TotalCategories = categories.Count,
                TotalMenuItems = items.Count,
                ActiveMenuItems = items.Count(i => i.IsActive),
                LowStockCount = isAdminOrManager ? inventoryRows.Count(r => r.StockQuantity <= r.ReorderLevel) : 0,
                TotalInventoryValue = isAdminOrManager ? inventoryRows.Sum(r => r.StockQuantity * r.AvgImportPrice) : 0m,
                TotalStaff = isAdmin ? users.Count : 0,
                ActiveStaff = isAdmin ? users.Count(u => u.IsActive) : 0,
                TotalCustomers = isAdminOrManager ? officialMembers.Count : 0,
                VipCustomers = isAdminOrManager ? officialMembers.Count(c => tiers.ContainsKey(c.MembershipTierId) && ((tiers[c.MembershipTierId].Name ?? string.Empty).Contains("Kim Cương") || (tiers[c.MembershipTierId].Name ?? string.Empty).Contains("Vàng"))) : 0,
                AreaOccupancies = areaRows,
                RecentInvoices = recentInvoices,
                LowStockItems = isAdminOrManager ? inventoryRows.Where(r => r.StockQuantity <= r.ReorderLevel).OrderBy(r => r.StockQuantity).Take(6).ToList() : new List<InventoryItemRow>(),
                TopSellingItems = isAdminOrManager
                    ? topItems
                    : topItems.Select(t => new TopItemSalesRow { Code = t.Code, Name = t.Name, Unit = t.Unit, TotalQty = t.TotalQty, TotalRevenue = 0m }).ToList(),
                TopCustomers = isAdminOrManager ? topCustomers : new List<CustomerRowViewModel>(),
                RecentLogs = isAdmin ? recentLogs : new List<Models.ActivityLog>(),
                UserNameDict = isAdmin ? userDict : new Dictionary<int, string>(),
                ActivePosShift = openShift,
                ActiveShiftSummary = (isAdminOrManager || isShiftOwned) ? activeShiftSummary : new LiveShiftSummary(),
                IsShiftOwnedByCurrentUser = isShiftOwned,
                PendingShortageCount = isAdminOrManager ? pendingShortages.Count : 0,
                PendingShortageAmount = isAdminOrManager ? pendingShortages.Sum(s => Math.Abs(s.Variance)) : 0m
            };

            return View(vm);
        }
    }
}
