using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Hubs;
using QuanLyQuanBida.Models;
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
    // CONTROLLER: QUẢN LÝ HÓA ĐƠN & THU NGÂN POS (100% ASP.NET CORE MVC + EF CORE)
    // - Hiển thị danh sách tất cả đơn hàng, xem chi tiết đơn hàng (/Invoices/Details/{id})
    // - Tạo hóa đơn mới, thêm/sửa/xóa món, chốt thanh toán, hủy đơn & hoàn tồn kho
    // - Đồng bộ trực tiếp SQL Server với Thống kê (/Reports), Kho (/Inventory) & Trang chủ
    // ===================================================================================
    [Authorize(Policy = "CashierOrAbove")]
    public class InvoicesController : Controller
    {
        private readonly QuanLyQuanBidaContext _context;
        private readonly IHubContext<BidaHub> _hub;

        public InvoicesController(QuanLyQuanBidaContext context, IHubContext<BidaHub> hub)
        {
            _context = context;
            _hub = hub;
        }

        // ==========================================
        // 1. DANH SÁCH TẤT CẢ ĐƠN HÀNG: GET /Invoices
        // ==========================================
        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> Index(string? searchString, string? methodKey, string? statusFilter, string? invoiceType)
        {
            ViewData["Title"] = "Quản lý Hóa đơn & Thu ngân - BOLT BILLIARDS";

            var invoices = await _context.Invoices.AsNoTracking()
                .OrderByDescending(i => i.EndTime ?? i.StartTime)
                .ThenByDescending(i => i.StartTime)
                .ThenByDescending(i => i.Id)
                .ToListAsync();

            var rawTables = await _context.BilliardTables.AsNoTracking().ToListAsync();
            var tablesList = DropdownSortUtility.SortTablesSmart(rawTables, prioritizeAvailable: true);
            var tableTypeDict = await _context.TableTypes.AsNoTracking().ToDictionaryAsync(tt => tt.Id, tt => tt);
            var areaDict = await _context.TableAreas.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Name);
            var tableOptionLabelDict = tablesList.ToDictionary(t => t.Id, t =>
            {
                tableTypeDict.TryGetValue(t.TableTypeId, out var tt);
                string aName = areaDict.TryGetValue(t.TableAreaId, out var an) ? an : "";
                string rateText = tt != null ? $"{tt.BasePrice:N0}đ/h • " : "";
                return $"[{t.Code}] {t.Name} • {(tt?.Name ?? "Bàn Bida")}{(string.IsNullOrEmpty(aName) ? "" : $" ({aName})")} — {rateText}{t.Status}";
            });

            var tierList = await _context.MembershipTiers.AsNoTracking().OrderBy(t => t.MinPoints).ToListAsync();
            var tierObjDict = tierList.ToDictionary(t => t.Id, t => t);
            var tiers = tierList.ToDictionary(t => t.Id, t => t.Name);
            var allCustomers = await _context.Customers.AsNoTracking().ToListAsync();
            var customersList = DropdownSortUtility.SortCustomersSmart(allCustomers, tierObjDict, includeWalkIns: true);
            var users = await _context.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.FullName);
            var payMethodsList = await _context.PaymentMethods.AsNoTracking().OrderBy(p => p.Id).ToListAsync();
            var payments = await _context.InvoicePayments.AsNoTracking().ToListAsync();
            var categoriesList = await _context.Categories.AsNoTracking().OrderBy(c => c.Id).ToListAsync();
            var rawItemsList = await _context.ServiceItems.AsNoTracking().ToListAsync();
            var details = await _context.InvoiceDetails.AsNoTracking().ToListAsync();
            var inventories = await _context.Inventories.AsNoTracking().ToListAsync();

            var tableDict = rawTables.ToDictionary(t => t.Id, t => t);
            var customerDict = allCustomers.ToDictionary(c => c.Id, c => c);
            var payMethodDict = payMethodsList.ToDictionary(p => p.Id, p => p.Name);
            var payByInvoice = payments.GroupBy(p => p.InvoiceId).ToDictionary(g => g.Key, g => g.First());
            var catDict = categoriesList.ToDictionary(c => c.Id, c => c.Name);
            var itemDict = rawItemsList.ToDictionary(s => s.Id, s => s);
            var detailsByInvoice = details.GroupBy(d => d.InvoiceId).ToDictionary(g => g.Key, g => g.ToList());
            var stockDict = inventories.GroupBy(i => i.ServiceItemId).ToDictionary(g => g.Key, g => g.Sum(x => x.StockQuantity));
            var itemsList = DropdownSortUtility.SortServiceItemsSmart(rawItemsList, stockDict);
            var traceMap = await StaffOperationsUtility.GetInvoiceTraceMapAsync(_context);

            var rows = invoices.Select(inv =>
                MapInvoiceRow(
                    inv,
                    tableDict,
                    customerDict,
                    tiers,
                    users,
                    payMethodDict,
                    payByInvoice,
                    itemDict,
                    catDict,
                    detailsByInvoice.TryGetValue(inv.Id, out var invLines) ? invLines : new List<InvoiceDetail>(),
                    traceMap)
            ).ToList();

            var paidRows = rows.Where(r => r.Status == "Đã thanh toán").ToList();
            var earnedPaidRows = paidRows.Where(r => r.InvoiceKind != "WALLET").ToList();
            var vm = new InvoicesPageViewModel
            {
                TotalRevenue = earnedPaidRows.Sum(r => r.TotalPayment),
                PaidCount = earnedPaidRows.Count,
                PlayingCount = rows.Count(r => r.Status == "Đang chơi"),
                CancelledCount = rows.Count(r => r.Status == "Đã hủy"),
                CashTotal = earnedPaidRows.Where(r => r.PaymentMethodKey == "cash").Sum(r => r.TotalPayment),
                TransferTotal = earnedPaidRows.Where(r => r.PaymentMethodKey == "qr").Sum(r => r.TotalPayment),
                CardTotal = earnedPaidRows.Where(r => r.PaymentMethodKey == "card").Sum(r => r.TotalPayment),
                WalletTotal = earnedPaidRows.Where(r => r.PaymentMethodKey == "wallet").Sum(r => r.TotalPayment),
                WalletTopUpTotal = paidRows.Where(r => r.InvoiceKind == "WALLET").Sum(r => r.TotalPayment),
                Tables = tablesList,
                Customers = customersList,
                MenuItems = itemsList.Where(s => s.IsActive).ToList(),
                PaymentMethods = payMethodsList,
                StockDict = stockDict,
                CategoryDict = catDict,
                CustomerTierDict = tierObjDict,
                TableOptionLabelDict = tableOptionLabelDict
            };

            var filtered = rows.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(searchString))
            {
                var kw = searchString.Trim().ToLower();
                filtered = filtered.Where(r =>
                    r.InvoiceCode.ToLower().Contains(kw) ||
                    r.CustomerName.ToLower().Contains(kw) ||
                    r.CustomerPhone.ToLower().Contains(kw) ||
                    r.TableName.ToLower().Contains(kw) ||
                    r.StaffName.ToLower().Contains(kw) ||
                    r.OpenedByName.ToLower().Contains(kw) ||
                    r.CollectedByName.ToLower().Contains(kw));
            }
            if (!string.IsNullOrWhiteSpace(methodKey))
            {
                filtered = filtered.Where(r => r.PaymentMethodKey == methodKey);
            }
            if (!string.IsNullOrWhiteSpace(statusFilter))
            {
                filtered = filtered.Where(r => r.Status == statusFilter);
            }
            if (!string.IsNullOrWhiteSpace(invoiceType))
            {
                filtered = invoiceType.Trim().ToLowerInvariant() switch
                {
                    "pos" => filtered.Where(r => r.InvoiceKind == "POS"),
                    "tour" => filtered.Where(r => r.InvoiceKind == "TOURNAMENT"),
                    "deposit" => filtered.Where(r => r.InvoiceKind == "DEPOSIT"),
                    "locker_wallet" => filtered.Where(r => r.InvoiceKind == "LOCKER" || r.InvoiceKind == "WALLET"),
                    _ => filtered
                };
            }

            vm.Invoices = filtered.ToList();
            ViewBag.SearchString = searchString;
            ViewBag.MethodKey = methodKey;
            ViewBag.StatusFilter = statusFilter;
            ViewBag.InvoiceType = invoiceType;

            return View(vm);
        }

        // ==========================================
        // 2. XEM CHI TIẾT ĐƠN HÀNG: GET /Invoices/Details/5
        // ==========================================
        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> Details(int? id)
        {
            if (id == null) return NotFound();

            var inv = await _context.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id);
            if (inv == null) return NotFound();

            var tables = await _context.BilliardTables.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t);
            var customers = await _context.Customers.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c);
            var tiers = await _context.MembershipTiers.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name);
            var users = await _context.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.FullName);
            var payMethods = await _context.PaymentMethods.AsNoTracking().OrderBy(p => p.Id).ToListAsync();
            var payMethodDict = payMethods.ToDictionary(p => p.Id, p => p.Name);
            var payments = await _context.InvoicePayments.AsNoTracking().Where(p => p.InvoiceId == inv.Id).ToListAsync();
            var payByInvoice = payments.GroupBy(p => p.InvoiceId).ToDictionary(g => g.Key, g => g.First());

            var categories = await _context.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name);
            var stockDict = await _context.Inventories.AsNoTracking()
                .GroupBy(i => i.ServiceItemId)
                .ToDictionaryAsync(g => g.Key, g => g.Sum(x => x.StockQuantity));
            var rawItemsList = await _context.ServiceItems.AsNoTracking().ToListAsync();
            var itemsList = DropdownSortUtility.SortServiceItemsSmart(rawItemsList, stockDict);
            var itemDict = rawItemsList.ToDictionary(s => s.Id, s => s);
            var invLines = await _context.InvoiceDetails.AsNoTracking().Where(d => d.InvoiceId == inv.Id).OrderBy(d => d.Id).ToListAsync();
            var traceMap = await StaffOperationsUtility.GetInvoiceTraceMapAsync(_context);

            var row = MapInvoiceRow(inv, tables, customers, tiers, users, payMethodDict, payByInvoice, itemDict, categories, invLines, traceMap);
            await EnrichSpecialInvoiceDetailAsync(inv, row, tables);

            // Tách rõ tiền cọc giữ bàn (từ ReservationLedgerUtility) & tạm tính tiền giờ cho hóa đơn Đang chơi giống /Pos
            if (row.InvoiceKind == "POS")
            {
                var linkedMetas = await ReservationLedgerUtility.FindAllMetasByLinkedInvoiceAsync(_context, inv.Id);
                var verifiedMetas = linkedMetas.Where(m => m.DepositVerified && m.VerifiedDepositAmount > 0m).ToList();
                decimal verifiedDeposit = verifiedMetas.Sum(m => m.VerifiedDepositAmount);
                row.VerifiedDepositAmount = verifiedDeposit;
                row.DepositMethod = verifiedMetas.FirstOrDefault()?.DepositMethod ?? "";

                // Hỗ trợ hiển thị đúng cho các hóa đơn Đang chơi cũ từng bị check-in nhét nhầm tiền cọc vào DiscountAmount
                if (inv.Status == "Đang chơi" && verifiedDeposit > 0m && row.DiscountAmount == verifiedDeposit)
                {
                    row.DiscountAmount = 0m;
                }

                if (inv.Status == "Đang chơi" && tables.TryGetValue(inv.BilliardTableId, out var playTbl))
                {
                    var settings = BidaPricingUtility.GetSettings(_context);
                    var tableType = await _context.TableTypes.AsNoTracking().FirstOrDefaultAsync(tt => tt.Id == playTbl.TableTypeId);
                    var tSlots = await _context.TimeSlotPrices.AsNoTracking()
                        .Where(s => s.TableTypeId == playTbl.TableTypeId)
                        .ToListAsync();
                    decimal liveFee = BidaPricingUtility.CalculateTableFee(
                        inv.StartTime,
                        DateTime.Now,
                        tSlots,
                        tableType?.BasePrice ?? 59000m,
                        settings.RoundingMinutes,
                        settings.WeekendSurchargePercent);
                    row.TableAmount = inv.TableAmount + liveFee;
                    row.IsLiveTableEstimate = true;
                    row.TotalPayment = Math.Max(0m, row.TableAmount + row.ServiceAmount - row.DiscountAmount);
                }

                row.BalanceDue = Math.Max(0m, row.TotalPayment - Math.Min(row.TotalPayment, verifiedDeposit));
            }
            else
            {
                row.BalanceDue = row.TotalPayment;
            }

            var vm = new InvoiceDetailPageViewModel
            {
                Invoice = row,
                AvailableItems = itemsList.Where(s => s.IsActive).ToList(),
                PaymentMethods = payMethods,
                StockDict = stockDict,
                CategoryDict = categories
            };

            ViewData["Title"] = $"Chi tiết hóa đơn #{inv.InvoiceCode}";
            ViewBag.ActivePromotions = await _context.Promotions.AsNoTracking()
                .Where(p => p.EndDate >= DateTime.Today)
                .OrderBy(p => p.Code)
                .ToListAsync();

            var transfers = await _context.TableTransfers.AsNoTracking()
                .Where(t => t.InvoiceId == inv.Id)
                .OrderBy(t => t.TransferTime)
                .ToListAsync();
            ViewBag.Transfers = transfers.Select(t => new TableTransferRowViewModel
            {
                Id = t.Id,
                InvoiceId = t.InvoiceId,
                InvoiceCode = inv.InvoiceCode ?? "",
                FromTableName = tables.TryGetValue(t.FromTableId, out var ft) ? ft.Name : $"Bàn #{t.FromTableId}",
                ToTableName = tables.TryGetValue(t.ToTableId, out var tt) ? tt.Name : $"Bàn #{t.ToTableId}",
                TransferTime = t.TransferTime,
                Notes = t.Notes
            }).ToList();

            return View(vm);
        }

        // ==========================================
        // 2B. IN BILL NHIỆT K80: GET /Invoices/Print/5
        // ==========================================
        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> Print(int? id)
        {
            if (id == null) return NotFound();
            var inv = await _context.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id);
            if (inv == null) return NotFound();

            var tables = await _context.BilliardTables.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t);
            var customers = await _context.Customers.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c);
            var tiers = await _context.MembershipTiers.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name);
            var users = await _context.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.FullName);
            var payMethods = await _context.PaymentMethods.AsNoTracking().ToListAsync();
            var payMethodDict = payMethods.ToDictionary(p => p.Id, p => p.Name);
            var payments = await _context.InvoicePayments.AsNoTracking().Where(p => p.InvoiceId == inv.Id).ToListAsync();
            var payByInvoice = payments.GroupBy(p => p.InvoiceId).ToDictionary(g => g.Key, g => g.First());
            var categories = await _context.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name);
            var itemDict = await _context.ServiceItems.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s);
            var invLines = await _context.InvoiceDetails.AsNoTracking().Where(d => d.InvoiceId == inv.Id).OrderBy(d => d.Id).ToListAsync();
            var traceMap = await StaffOperationsUtility.GetInvoiceTraceMapAsync(_context);

            var row = MapInvoiceRow(inv, tables, customers, tiers, users, payMethodDict, payByInvoice, itemDict, categories, invLines, traceMap);
            await EnrichSpecialInvoiceDetailAsync(inv, row, tables);

            // Tách rõ tiền cọc giữ bàn (từ ReservationLedgerUtility) & tạm tính tiền giờ cho hóa đơn Đang chơi giống /Pos
            if (row.InvoiceKind == "POS")
            {
                var linkedMetas = await ReservationLedgerUtility.FindAllMetasByLinkedInvoiceAsync(_context, inv.Id);
                var verifiedMetas = linkedMetas.Where(m => m.DepositVerified && m.VerifiedDepositAmount > 0m).ToList();
                decimal verifiedDeposit = verifiedMetas.Sum(m => m.VerifiedDepositAmount);
                row.VerifiedDepositAmount = verifiedDeposit;
                row.DepositMethod = verifiedMetas.FirstOrDefault()?.DepositMethod ?? "";

                // Hỗ trợ hiển thị đúng cho các hóa đơn Đang chơi cũ từng bị check-in nhét nhầm tiền cọc vào DiscountAmount
                if (inv.Status == "Đang chơi" && verifiedDeposit > 0m && row.DiscountAmount == verifiedDeposit)
                {
                    row.DiscountAmount = 0m;
                }

                if (inv.Status == "Đang chơi" && tables.TryGetValue(inv.BilliardTableId, out var playTbl))
                {
                    var settings = BidaPricingUtility.GetSettings(_context);
                    var tableType = await _context.TableTypes.AsNoTracking().FirstOrDefaultAsync(tt => tt.Id == playTbl.TableTypeId);
                    var tSlots = await _context.TimeSlotPrices.AsNoTracking()
                        .Where(s => s.TableTypeId == playTbl.TableTypeId)
                        .ToListAsync();
                    decimal liveFee = BidaPricingUtility.CalculateTableFee(
                        inv.StartTime,
                        DateTime.Now,
                        tSlots,
                        tableType?.BasePrice ?? 59000m,
                        settings.RoundingMinutes,
                        settings.WeekendSurchargePercent);
                    row.TableAmount = inv.TableAmount + liveFee;
                    row.IsLiveTableEstimate = true;
                    row.TotalPayment = Math.Max(0m, row.TableAmount + row.ServiceAmount - row.DiscountAmount);
                }

                row.BalanceDue = Math.Max(0m, row.TotalPayment - Math.Min(row.TotalPayment, verifiedDeposit));
            }
            else
            {
                row.BalanceDue = row.TotalPayment;
            }
            var cfg = BidaPricingUtility.GetSettings(_context);
            ViewBag.ClubSettings = cfg;
            ViewBag.VietQrUrl = BidaPricingUtility.BuildVietQrImageUrl(cfg, row.TotalPayment, $"BIDA {row.InvoiceCode}");

            return View(row);
        }

        // ==========================================
        // 3. TẠO HÓA ĐƠN MỚI: POST /Invoices/Create
        // ==========================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(
            int billiardTableId,
            int customerId,
            decimal tableAmount,
            decimal discountAmount,
            bool payNow,
            int paymentMethodId,
            int[]? serviceItemIds,
            int[]? quantities)
        {
            if (tableAmount < 0 || discountAmount < 0)
            {
                TempData["ErrorMessage"] = "Tiền giờ bàn và giảm giá không được nhỏ hơn 0.";
                return RedirectToAction(nameof(Index));
            }

            var table = await _context.BilliardTables.FindAsync(billiardTableId);
            if (table == null)
            {
                TempData["ErrorMessage"] = "Bàn bida được chọn không tồn tại.";
                return RedirectToAction(nameof(Index));
            }

            // Gộp các dòng sản phẩm trùng ID nếu người dùng chọn trùng dòng
            var mergedLines = new Dictionary<int, int>();
            if (serviceItemIds != null && quantities != null)
            {
                int count = Math.Min(serviceItemIds.Length, quantities.Length);
                for (int i = 0; i < count; i++)
                {
                    int sid = serviceItemIds[i];
                    int qty = quantities[i];
                    if (sid > 0 && qty > 0)
                    {
                        mergedLines[sid] = mergedLines.TryGetValue(sid, out int existing) ? existing + qty : qty;
                    }
                }
            }

            if (mergedLines.Count == 0 && tableAmount <= 0)
            {
                TempData["ErrorMessage"] = "Vui lòng nhập tiền giờ bàn hoặc chọn ít nhất 1 sản phẩm F&B để tạo hóa đơn.";
                return RedirectToAction(nameof(Index));
            }

            var selectedIds = mergedLines.Keys.ToList();
            var dbItems = selectedIds.Any()
                ? await _context.ServiceItems.Where(s => selectedIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s)
                : new Dictionary<int, ServiceItem>();

            foreach (var kv in mergedLines)
            {
                if (!dbItems.ContainsKey(kv.Key))
                {
                    TempData["ErrorMessage"] = $"Sản phẩm #{kv.Key} không tồn tại.";
                    return RedirectToAction(nameof(Index));
                }
                var invStock = await _context.Inventories.FirstOrDefaultAsync(i => i.ServiceItemId == kv.Key);
                if (invStock != null && invStock.StockQuantity < kv.Value)
                {
                    TempData["ErrorMessage"] = $"Món \"{dbItems[kv.Key].Name}\" chỉ còn tồn {invStock.StockQuantity} {dbItems[kv.Key].Unit}, không đủ số lượng {kv.Value}.";
                    return RedirectToAction(nameof(Index));
                }
            }

            int userId = GetCurrentUserId();
            var now = DateTime.Now;
            int seq = await _context.Invoices.CountAsync() + 1;
            string code;
            do
            {
                code = $"HD-{now:yyMM}-{seq:000}";
                seq++;
            } while (await _context.Invoices.AnyAsync(i => i.InvoiceCode == code));

            decimal serviceAmount = mergedLines.Sum(kv => dbItems[kv.Key].UnitPrice * kv.Value);
            decimal totalPayment = Math.Max(0m, tableAmount + serviceAmount - discountAmount);

            int resolvedCustomerId = customerId > 0 ? customerId : 1;
            int resolvedPmId = paymentMethodId > 0 ? paymentMethodId : await _context.PaymentMethods.OrderBy(p => p.Id).Select(p => p.Id).FirstOrDefaultAsync();
            Customer? payCust = null;
            bool payByWallet = false;
            if (payNow)
            {
                var selectedPm = await _context.PaymentMethods.AsNoTracking().FirstOrDefaultAsync(p => p.Id == resolvedPmId);
                payByWallet = CustomerCodeUtility.IsWalletPaymentMethodName(selectedPm?.Name);
                if (payByWallet)
                {
                    payCust = await _context.Customers.FindAsync(resolvedCustomerId);
                    if (payCust == null || !DropdownSortUtility.IsOfficialMember(payCust) || TournamentUtility.IsWalkInCustomer(payCust))
                    {
                        TempData["ErrorMessage"] = "Khách vãng lai chưa có Ví thành viên. Vui lòng chọn Hội viên chính thức hoặc đổi sang Tiền mặt / VietQR / Quẹt thẻ!";
                        return RedirectToAction(nameof(Index));
                    }
                    if (payCust.AccountBalance < totalPayment)
                    {
                        TempData["ErrorMessage"] = $"Số dư Ví thành viên của {payCust.FullName} hiện có {payCust.AccountBalance:N0}đ, không đủ thanh toán {totalPayment:N0}đ!";
                        return RedirectToAction(nameof(Index));
                    }
                    payCust.AccountBalance -= totalPayment;
                }
            }

            await using var tx = await _context.Database.BeginTransactionAsync();

            var invoice = new Invoice
            {
                BilliardTableId = billiardTableId,
                UserId = userId,
                CustomerId = resolvedCustomerId,
                InvoiceCode = code,
                StartTime = now,
                EndTime = payNow ? now : null,
                TableAmount = tableAmount,
                ServiceAmount = serviceAmount,
                DiscountAmount = discountAmount,
                TotalPayment = totalPayment,
                Status = payNow ? "Đã thanh toán" : "Đang chơi"
            };

            _context.Invoices.Add(invoice);
            await _context.SaveChangesAsync();

            string creatorName = await _context.Users.AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => u.FullName)
                .FirstOrDefaultAsync() ?? User.Identity?.Name ?? $"NV #{userId}";
            await StaffOperationsUtility.RecordInvoiceOpenedAsync(_context, invoice.Id, userId, creatorName, invoice.StartTime);
            if (payNow)
            {
                await StaffOperationsUtility.RecordInvoiceCollectedAsync(
                    _context, invoice.Id, userId, creatorName, invoice.StartTime,
                    userId, creatorName, now, StaffOperationsUtility.ResolveShiftNameAt(now));
            }

            foreach (var kv in mergedLines)
            {
                var item = dbItems[kv.Key];
                _context.InvoiceDetails.Add(new InvoiceDetail
                {
                    InvoiceId = invoice.Id,
                    ServiceItemId = item.Id,
                    Quantity = kv.Value,
                    UnitPrice = item.UnitPrice,
                    TotalAmount = item.UnitPrice * kv.Value
                });
                await AdjustInventoryStockAsync(item.Id, -kv.Value);
            }

            InvoicePayment? createdPayment = null;
            if (payNow)
            {
                int pmId = Math.Max(1, resolvedPmId);
                createdPayment = new InvoicePayment
                {
                    InvoiceId = invoice.Id,
                    PaymentMethodId = pmId,
                    Amount = totalPayment,
                    PaymentTime = now
                };
                _context.InvoicePayments.Add(createdPayment);
                await AwardCustomerPointsAsync(invoice.CustomerId, totalPayment, invoice.InvoiceCode);
            }
            else
            {
                table.Status = "Đang chơi";
            }

            AddLog("CREATE_INVOICE", "Invoices", invoice.Id,
                ValidationUtility.Truncate($"Tạo hóa đơn {invoice.InvoiceCode} ({invoice.Status}) tổng {totalPayment:N0} đ cho {table.Name}{(payByWallet && payCust != null ? $" • Trừ Ví HV (còn {payCust.AccountBalance:N0}đ)" : "")}", 250));

            await _context.SaveChangesAsync();
            if (createdPayment != null && createdPayment.Id > 0)
            {
                await StaffOperationsUtility.LinkPaymentToActiveShiftAsync(_context, createdPayment.Id);
            }
            await tx.CommitAsync();

            TempData["SuccessMessage"] = $"Đã tạo hóa đơn {invoice.InvoiceCode} ({invoice.Status}) thành công!{(payByWallet && payCust != null ? $" Đã trừ Ví HV {totalPayment:N0}đ (số dư còn {payCust.AccountBalance:N0}đ)." : "")} Dữ liệu thống kê & tồn kho đã tự động đồng bộ.";
            return RedirectToAction(nameof(Details), new { id = invoice.Id });
        }

        // ==========================================
        // 4. THÊM SẢN PHẨM VÀO ĐƠN: POST /Invoices/AddItem
        // ==========================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddItem(int invoiceId, int serviceItemId, int quantity = 1)
        {
            var invoice = await _context.Invoices.FindAsync(invoiceId);
            if (invoice == null) return NotFound();

            if (!CanEditInvoiceItems(invoice))
            {
                TempData["ErrorMessage"] = "Chỉ có thể chỉnh sửa món của hóa đơn đang chơi hoặc cần quyền Quản lý/Admin đối với hóa đơn đã chốt.";
                return RedirectToAction(nameof(Details), new { id = invoiceId });
            }

            if (quantity <= 0)
            {
                TempData["ErrorMessage"] = "Số lượng thêm phải lớn hơn 0.";
                return RedirectToAction(nameof(Details), new { id = invoiceId });
            }

            var item = await _context.ServiceItems.FindAsync(serviceItemId);
            if (item == null || !item.IsActive)
            {
                TempData["ErrorMessage"] = "Sản phẩm không tồn tại hoặc đã tạm ngưng bán.";
                return RedirectToAction(nameof(Details), new { id = invoiceId });
            }

            var invStock = await _context.Inventories.FirstOrDefaultAsync(i => i.ServiceItemId == item.Id);
            if (invStock != null && invStock.StockQuantity < quantity)
            {
                TempData["ErrorMessage"] = $"Kho chỉ còn {invStock.StockQuantity} {item.Unit} \"{item.Name}\".";
                return RedirectToAction(nameof(Details), new { id = invoiceId });
            }

            var existingLine = await _context.InvoiceDetails
                .FirstOrDefaultAsync(d => d.InvoiceId == invoiceId && d.ServiceItemId == serviceItemId);

            if (existingLine != null)
            {
                existingLine.Quantity += quantity;
                existingLine.UnitPrice = item.UnitPrice;
                existingLine.TotalAmount = existingLine.Quantity * existingLine.UnitPrice;
            }
            else
            {
                _context.InvoiceDetails.Add(new InvoiceDetail
                {
                    InvoiceId = invoiceId,
                    ServiceItemId = item.Id,
                    Quantity = quantity,
                    UnitPrice = item.UnitPrice,
                    TotalAmount = item.UnitPrice * quantity
                });
            }

            await AdjustInventoryStockAsync(item.Id, -quantity);
            await _context.SaveChangesAsync();
            await RecalculateInvoiceTotalsAsync(invoice);

            AddLog("ADD_INVOICE_ITEM", "Invoices", invoice.Id,
                $"Thêm {quantity} {item.Unit} {item.Name} vào hóa đơn {invoice.InvoiceCode}");
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Đã thêm {quantity} {item.Unit} \"{item.Name}\" vào hóa đơn {invoice.InvoiceCode}.";
            return RedirectToAction(nameof(Details), new { id = invoiceId });
        }

        // ==========================================
        // 5. CẬP NHẬT SỐ LƯỢNG MÓN: POST /Invoices/UpdateItemQuantity
        // ==========================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateItemQuantity(int detailId, int quantity)
        {
            var detail = await _context.InvoiceDetails.FindAsync(detailId);
            if (detail == null) return NotFound();

            var invoice = await _context.Invoices.FindAsync(detail.InvoiceId);
            if (invoice == null) return NotFound();

            if (!CanEditInvoiceItems(invoice))
            {
                TempData["ErrorMessage"] = "Bạn không có quyền chỉnh sửa hóa đơn này.";
                return RedirectToAction(nameof(Details), new { id = invoice.Id });
            }

            if (quantity <= 0)
            {
                return await RemoveItem(detailId);
            }

            int delta = quantity - detail.Quantity;
            if (delta > 0)
            {
                var invStock = await _context.Inventories.FirstOrDefaultAsync(i => i.ServiceItemId == detail.ServiceItemId);
                if (invStock != null && invStock.StockQuantity < delta)
                {
                    TempData["ErrorMessage"] = $"Tồn kho không đủ để tăng thêm {delta} đơn vị (còn {invStock.StockQuantity}).";
                    return RedirectToAction(nameof(Details), new { id = invoice.Id });
                }
            }

            detail.Quantity = quantity;
            detail.TotalAmount = detail.UnitPrice * quantity;
            await AdjustInventoryStockAsync(detail.ServiceItemId, -delta);
            await _context.SaveChangesAsync();
            await RecalculateInvoiceTotalsAsync(invoice);
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Đã cập nhật số lượng món trong hóa đơn {invoice.InvoiceCode}.";
            return RedirectToAction(nameof(Details), new { id = invoice.Id });
        }

        // ==========================================
        // 6. XÓA MÓN KHỎI ĐƠN: POST /Invoices/RemoveItem
        // ==========================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RemoveItem(int detailId)
        {
            var detail = await _context.InvoiceDetails.FindAsync(detailId);
            if (detail == null) return NotFound();

            var invoice = await _context.Invoices.FindAsync(detail.InvoiceId);
            if (invoice == null) return NotFound();

            if (!CanEditInvoiceItems(invoice))
            {
                TempData["ErrorMessage"] = "Bạn không có quyền xóa món trong hóa đơn này.";
                return RedirectToAction(nameof(Details), new { id = invoice.Id });
            }

            await AdjustInventoryStockAsync(detail.ServiceItemId, detail.Quantity);
            _context.InvoiceDetails.Remove(detail);
            await _context.SaveChangesAsync();

            await RecalculateInvoiceTotalsAsync(invoice);
            AddLog("REMOVE_INVOICE_ITEM", "Invoices", invoice.Id, $"Gỡ sản phẩm #{detail.ServiceItemId} khỏi hóa đơn {invoice.InvoiceCode}");
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Đã xóa món khỏi hóa đơn {invoice.InvoiceCode} và hoàn trả tồn kho.";
            return RedirectToAction(nameof(Details), new { id = invoice.Id });
        }

        // ==========================================
        // 7. THANH TOÁN HOÀN TẤT ĐƠN: POST /Invoices/CompletePayment
        // ==========================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CompletePayment(int invoiceId, decimal tableAmount, decimal discountAmount, int paymentMethodId, int? promotionId = null)
        {
            var invoice = await _context.Invoices.FindAsync(invoiceId);
            if (invoice == null) return NotFound();

            if (invoice.Status == "Đã hủy")
            {
                TempData["ErrorMessage"] = "Không thể thanh toán hóa đơn đã hủy.";
                return RedirectToAction(nameof(Details), new { id = invoiceId });
            }

            bool isSpecialInvoice = CustomerCodeUtility.IsWalletTopUpInvoice(invoice.InvoiceCode)
                || invoice.InvoiceCode.StartsWith("LG", StringComparison.OrdinalIgnoreCase)
                || invoice.InvoiceCode.StartsWith("COC-", StringComparison.OrdinalIgnoreCase)
                || invoice.InvoiceCode.StartsWith("TU-", StringComparison.OrdinalIgnoreCase);
            if (invoice.Status == "Đã thanh toán" && (isSpecialInvoice || !(User.IsInRole("Admin") || User.IsInRole("Manager"))))
            {
                TempData["ErrorMessage"] = "Không thể chỉnh sửa trực tiếp hóa đơn đã thanh toán hoặc hóa đơn dịch vụ đặc biệt (Nạp ví/Giải đấu/Tủ đồ/Cọc).";
                return RedirectToAction(nameof(Details), new { id = invoiceId });
            }

            if (tableAmount < 0 || discountAmount < 0)
            {
                TempData["ErrorMessage"] = "Tiền giờ bàn và giảm giá không được nhỏ hơn 0.";
                return RedirectToAction(nameof(Details), new { id = invoiceId });
            }

            bool wasPlaying = invoice.Status != "Đã thanh toán";
            int curUid = GetCurrentUserId();
            PosShiftSessionItem? openShift = null;
            if (wasPlaying)
            {
                bool requiresShift = User.IsInRole("Admin") || User.IsInRole("Manager") || User.IsInRole("Cashier");
                if (requiresShift)
                {
                    var shiftCheck = await StaffOperationsUtility.ValidateCounterShiftAsync(_context, curUid);
                    if (!shiftCheck.Ok)
                    {
                        TempData["ErrorMessage"] = shiftCheck.ErrorMessage;
                        return RedirectToAction(nameof(Details), new { id = invoiceId });
                    }
                    openShift = shiftCheck.OpenShift;
                }
            }

            var now = DateTime.Now;
            int origOpenerUserId = invoice.UserId;
            DateTime origOpenedAt = invoice.StartTime;
            string origOpenerName = await _context.Users.AsNoTracking()
                .Where(u => u.Id == origOpenerUserId)
                .Select(u => u.FullName)
                .FirstOrDefaultAsync() ?? $"NV #{origOpenerUserId}";
            string collectorName = await _context.Users.AsNoTracking()
                .Where(u => u.Id == curUid)
                .Select(u => u.FullName)
                .FirstOrDefaultAsync() ?? User.Identity?.Name ?? $"NV #{curUid}";

            var serviceAmt = await _context.InvoiceDetails
                .Where(d => d.InvoiceId == invoice.Id)
                .SumAsync(d => (decimal?)d.TotalAmount) ?? 0m;

            decimal promoDisc = 0m;
            int? newPromoId = null;
            if (promotionId.HasValue && promotionId.Value > 0)
            {
                var promo = await _context.Promotions.FirstOrDefaultAsync(p => p.Id == promotionId.Value && p.EndDate >= DateTime.Today);
                if (promo != null)
                {
                    promoDisc = BidaPricingUtility.CalculatePromotionDiscount(tableAmount, serviceAmt, promo);
                    newPromoId = promo.Id;
                }
            }
            var linkedMetas = await ReservationLedgerUtility.FindAllMetasByLinkedInvoiceAsync(_context, invoice.Id);
            var verifiedMetas = linkedMetas.Where(m => m.DepositVerified && m.VerifiedDepositAmount > 0m).ToList();
            decimal verifiedDeposit = verifiedMetas.Sum(m => m.VerifiedDepositAmount);
            decimal finalDisc = Math.Min(tableAmount + serviceAmt, discountAmount + promoDisc);
            decimal newTotalPay = Math.Max(0m, tableAmount + serviceAmt - finalDisc);
            decimal appliedDeposit = Math.Min(newTotalPay, verifiedDeposit);
            decimal balanceDue = Math.Max(0m, newTotalPay - appliedDeposit);

            int pmId = paymentMethodId > 0 ? paymentMethodId : 1;
            var payMethodDict = await _context.PaymentMethods.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name);
            string newPmName = payMethodDict.TryGetValue(pmId, out var pmNm) ? pmNm : "";
            bool isNewWallet = CustomerCodeUtility.IsWalletPaymentMethodName(newPmName);
            if (isNewWallet && CustomerCodeUtility.IsWalletTopUpInvoice(invoice.InvoiceCode))
            {
                TempData["ErrorMessage"] = "Không thể dùng Ví thành viên để thanh toán chính hóa đơn Nạp ví!";
                return RedirectToAction(nameof(Details), new { id = invoiceId });
            }

            var existingPayments = await _context.InvoicePayments
                .Where(p => p.InvoiceId == invoice.Id)
                .OrderByDescending(p => p.PaymentTime)
                .ToListAsync();
            var existingPayment = existingPayments.FirstOrDefault();
            bool oldWasWallet = !wasPlaying
                && existingPayment != null
                && payMethodDict.TryGetValue(existingPayment.PaymentMethodId, out var oldPmName)
                && CustomerCodeUtility.IsWalletPaymentMethodName(oldPmName);
            decimal refundableOldWallet = oldWasWallet ? existingPayment!.Amount : 0m;

            var cust = await _context.Customers.FindAsync(invoice.CustomerId);
            decimal availableWallet = (cust?.AccountBalance ?? 0m) + refundableOldWallet;
            string walletAdjNote = "";
            if (isNewWallet)
            {
                if (cust == null || !DropdownSortUtility.IsOfficialMember(cust) || TournamentUtility.IsWalkInCustomer(cust))
                {
                    TempData["ErrorMessage"] = "Khách vãng lai chưa có Ví thành viên. Vui lòng chọn Tiền mặt, VietQR hoặc Quẹt thẻ POS!";
                    return RedirectToAction(nameof(Details), new { id = invoiceId });
                }
                if (availableWallet < balanceDue)
                {
                    TempData["ErrorMessage"] = $"Số dư Ví thành viên khả dụng của {cust.FullName} là {availableWallet:N0}đ, không đủ thanh toán {balanceDue:N0}đ!";
                    return RedirectToAction(nameof(Details), new { id = invoiceId });
                }
            }

            await using var tx = await _context.Database.BeginTransactionAsync();

            if (isNewWallet && cust != null)
            {
                cust.AccountBalance = availableWallet - balanceDue;
                walletAdjNote = $" • Ví HV còn {cust.AccountBalance:N0}đ";
            }
            else if (refundableOldWallet > 0m && cust != null)
            {
                cust.AccountBalance = availableWallet;
                walletAdjNote = $" • Đã hoàn {refundableOldWallet:N0}đ về Ví HV";
            }

            invoice.UserId = curUid;
            invoice.TableAmount = tableAmount;
            invoice.ServiceAmount = serviceAmt;
            if (newPromoId.HasValue) invoice.PromotionId = newPromoId.Value;
            invoice.DiscountAmount = finalDisc;
            invoice.TotalPayment = newTotalPay;
            invoice.EndTime ??= now;
            invoice.Status = "Đã thanh toán";

            InvoicePayment? newPayment = null;
            InvoicePayment? depositPayment = null;
            if (wasPlaying)
            {
                if (existingPayments.Any())
                    _context.InvoicePayments.RemoveRange(existingPayments);

                if (appliedDeposit > 0m)
                {
                    var firstVerifiedMeta = verifiedMetas.First();
                    int depMethodId = await ReservationLedgerUtility.ResolvePaymentMethodIdAsync(_context, firstVerifiedMeta.DepositMethod ?? "VietQR");
                    depositPayment = new InvoicePayment
                    {
                        InvoiceId = invoice.Id,
                        PaymentMethodId = Math.Max(1, depMethodId),
                        Amount = appliedDeposit,
                        PaymentTime = firstVerifiedMeta.DepositVerifiedAt ?? invoice.StartTime
                    };
                    _context.InvoicePayments.Add(depositPayment);
                }

                if (balanceDue > 0m || appliedDeposit <= 0m)
                {
                    newPayment = new InvoicePayment
                    {
                        InvoiceId = invoice.Id,
                        PaymentMethodId = pmId,
                        Amount = balanceDue,
                        PaymentTime = now
                    };
                    _context.InvoicePayments.Add(newPayment);
                }
            }
            else if (existingPayment != null)
            {
                existingPayment.PaymentMethodId = pmId;
                existingPayment.Amount = balanceDue;
                existingPayment.PaymentTime = now;
            }
            else
            {
                newPayment = new InvoicePayment
                {
                    InvoiceId = invoice.Id,
                    PaymentMethodId = pmId,
                    Amount = balanceDue,
                    PaymentTime = now
                };
                _context.InvoicePayments.Add(newPayment);
            }

            if (wasPlaying)
            {
                bool hasOtherActiveOnTable = await _context.Invoices
                    .AnyAsync(i => i.Id != invoice.Id && i.BilliardTableId == invoice.BilliardTableId && i.Status == "Đang chơi");
                if (!hasOtherActiveOnTable)
                {
                    var table = await _context.BilliardTables.FindAsync(invoice.BilliardTableId);
                    if (table != null && table.Status == "Đang chơi")
                    {
                        table.Status = "Trống";
                    }
                }
                await AwardCustomerPointsAsync(invoice.CustomerId, invoice.TotalPayment, invoice.InvoiceCode);
            }

            string depositNote = appliedDeposit > 0m ? $" (trừ cọc {appliedDeposit:N0}đ, thu thêm {balanceDue:N0}đ)" : "";
            AddLog("PAY_INVOICE", "Invoices", invoice.Id,
                ValidationUtility.Truncate($"Thanh toán hóa đơn {invoice.InvoiceCode} số tiền {invoice.TotalPayment:N0} đ{depositNote}{walletAdjNote}", 250));
            await _context.SaveChangesAsync();

            var linkedPaymentId = (wasPlaying ? newPayment?.Id : existingPayment?.Id ?? newPayment?.Id) ?? 0;
            if (linkedPaymentId > 0)
            {
                await StaffOperationsUtility.LinkPaymentToActiveShiftAsync(_context, linkedPaymentId);
            }

            var activeShiftForTrace = openShift ?? await StaffOperationsUtility.GetOpenPosShiftAsync(_context);
            await StaffOperationsUtility.RecordInvoiceCollectedAsync(
                _context,
                invoice.Id,
                origOpenerUserId,
                origOpenerName,
                origOpenedAt,
                curUid,
                collectorName,
                now,
                activeShiftForTrace?.ShiftName ?? StaffOperationsUtility.ResolveShiftNameAt(now));
            await tx.CommitAsync();

            TempData["SuccessMessage"] = $"Đã hoàn tất thanh toán hóa đơn {invoice.InvoiceCode} ({invoice.TotalPayment:N0} đ){depositNote}!{walletAdjNote} Báo cáo doanh thu đã tự động cập nhật.";
            return RedirectToAction(nameof(Details), new { id = invoice.Id });
        }

        // ==========================================
        // 8. HỦY ĐƠN HÀNG & HOÀN TỒN KHO: POST /Invoices/Cancel
        // ==========================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(int id, string? returnTo)
        {
            var invoice = await _context.Invoices.FindAsync(id);
            if (invoice == null) return NotFound();

            if (invoice.Status == "Đã hủy")
            {
                TempData["ErrorMessage"] = $"Hóa đơn {invoice.InvoiceCode} đã ở trạng thái Đã hủy.";
                return returnTo == "index" ? RedirectToAction(nameof(Index)) : RedirectToAction(nameof(Details), new { id });
            }

            bool canCancelInv = await Utilities.PermissionUtility.HasPermissionAsync(_context, User, Utilities.PermissionUtility.CancelInvoice);
            if (!canCancelInv)
            {
                TempData["ErrorMessage"] = "Vai trò của bạn chưa được cấp quyền [CANCEL_INVOICE - Hủy hóa đơn] trong Ma trận Quyền!";
                return returnTo == "index" ? RedirectToAction(nameof(Index)) : RedirectToAction(nameof(Details), new { id });
            }

            var details = await _context.InvoiceDetails.Where(d => d.InvoiceId == invoice.Id).ToListAsync();
            var payments = await _context.InvoicePayments.Where(p => p.InvoiceId == invoice.Id).ToListAsync();
            var pmNameDict = await _context.PaymentMethods.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name);

            // Nếu hủy hóa đơn đặc biệt đã thanh toán ngoài NAPVI- (LG-/TU-/COC-), yêu cầu xử lý tại đúng phân hệ để không lệch trạng thái giải/tủ/cọc
            bool isPaidWalletTopUp = CustomerCodeUtility.IsWalletTopUpInvoice(invoice.InvoiceCode) && invoice.Status == "Đã thanh toán";
            if (invoice.Status == "Đã thanh toán" && !isPaidWalletTopUp &&
                (invoice.InvoiceCode.StartsWith("LG", StringComparison.OrdinalIgnoreCase) ||
                 invoice.InvoiceCode.StartsWith("TU-", StringComparison.OrdinalIgnoreCase) ||
                 invoice.InvoiceCode.StartsWith("COC-", StringComparison.OrdinalIgnoreCase)))
            {
                TempData["ErrorMessage"] = $"Hóa đơn đặc biệt {invoice.InvoiceCode} đã thanh toán không được hủy trực tiếp tại đây. Vui lòng hoàn/hủy tại đúng phân hệ Giải đấu / Tủ đồ / Đặt bàn để đồng bộ trạng thái.";
                return returnTo == "index" ? RedirectToAction(nameof(Index)) : RedirectToAction(nameof(Details), new { id });
            }

            await using var tx = await _context.Database.BeginTransactionAsync();

            string walletCancelNote = "";
            if (isPaidWalletTopUp)
            {
                var topUpCust = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == invoice.CustomerId);
                if (topUpCust != null)
                {
                    int deducted = await _context.Customers
                        .Where(c => c.Id == invoice.CustomerId && c.AccountBalance >= invoice.TotalPayment)
                        .ExecuteUpdateAsync(s => s.SetProperty(c => c.AccountBalance, c => c.AccountBalance - invoice.TotalPayment));
                    if (deducted == 0)
                    {
                        await tx.RollbackAsync();
                        TempData["ErrorMessage"] = $"Hội viên {topUpCust.FullName} đã sử dụng tiền từ hóa đơn nạp ví này (số dư hiện còn {topUpCust.AccountBalance:N0}đ < {invoice.TotalPayment:N0}đ), không thể hủy!";
                        return returnTo == "index" ? RedirectToAction(nameof(Index)) : RedirectToAction(nameof(Details), new { id });
                    }
                    decimal remainBal = await _context.Customers.AsNoTracking()
                        .Where(c => c.Id == invoice.CustomerId).Select(c => c.AccountBalance).FirstOrDefaultAsync();
                    walletCancelNote = $" • Thu hồi {invoice.TotalPayment:N0}đ từ Ví HV {topUpCust.FullName} (còn {remainBal:N0}đ)";
                }
            }
            else if (payments.Any())
            {
                decimal walletRefund = payments
                    .Where(p => pmNameDict.TryGetValue(p.PaymentMethodId, out var mName) && CustomerCodeUtility.IsWalletPaymentMethodName(mName))
                    .Sum(p => p.Amount);
                if (walletRefund > 0m)
                {
                    var payCust = await _context.Customers.FindAsync(invoice.CustomerId);
                    if (payCust != null && DropdownSortUtility.IsOfficialMember(payCust))
                    {
                        payCust.AccountBalance += walletRefund;
                        walletCancelNote = $" • Đã hoàn +{walletRefund:N0}đ về Ví HV {payCust.FullName} (mới: {payCust.AccountBalance:N0}đ)";
                    }
                }

                // Tự động lập phiếu chi hoàn tiền cho phần Tiền mặt / VietQR / Thẻ đã thu để cân đối két ca & báo cáo lợi nhuận
                decimal nonWalletRefund = payments
                    .Where(p => !(pmNameDict.TryGetValue(p.PaymentMethodId, out var mName) && CustomerCodeUtility.IsWalletPaymentMethodName(mName)))
                    .Sum(p => p.Amount);
                if (nonWalletRefund > 0m)
                {
                    int uid = GetCurrentUserId();
                    if (uid <= 0)
                    {
                        await tx.RollbackAsync();
                        return Unauthorized();
                    }
                    const string refundTypeName = "Hoàn tiền hủy hóa đơn";
                    var expType = await _context.ExpenseTypes.FirstOrDefaultAsync(e => e.Name == refundTypeName);
                    if (expType == null)
                    {
                        expType = new ExpenseType { Name = refundTypeName, Description = "Chi hoàn tiền khách khi hủy hóa đơn đã thanh toán" };
                        _context.ExpenseTypes.Add(expType);
                        await _context.SaveChangesAsync();
                    }
                    string vBase = ValidationUtility.Truncate($"PC-HT-{invoice.InvoiceCode}", 20);
                    string vCode = vBase;
                    int suffix = 1;
                    while (await _context.PaymentVouchers.AnyAsync(v => v.Code == vCode))
                    {
                        string suffixStr = $"-{suffix++}";
                        vCode = ValidationUtility.Truncate(vBase, 20 - suffixStr.Length) + suffixStr;
                    }
                    _context.PaymentVouchers.Add(new PaymentVoucher
                    {
                        ExpenseTypeId = expType.Id,
                        UserId = uid,
                        Code = vCode,
                        Amount = nonWalletRefund,
                        CreatedAt = DateTime.Now,
                        ExpensePurpose = ValidationUtility.Truncate($"Hoàn tiền hủy hóa đơn {invoice.InvoiceCode}", 255),
                        Notes = ValidationUtility.Truncate($"Tự động lập khi hủy bill đã thu ({nonWalletRefund:N0}đ).", 255)
                    });
                    walletCancelNote += $" • Lập phiếu chi hoàn tiền {vCode} ({nonWalletRefund:N0}đ)";
                }
            }

            foreach (var d in details)
            {
                await AdjustInventoryStockAsync(d.ServiceItemId, d.Quantity);
            }

            if (payments.Any())
            {
                _context.InvoicePayments.RemoveRange(payments);
            }

            // Thu hồi điểm VIP đã cộng từ hóa đơn này (nếu có) để đồng bộ điểm hội viên & hạng
            if (invoice.CustomerId > 0 && !string.IsNullOrWhiteSpace(invoice.InvoiceCode))
            {
                var earnedTxs = await _context.PointTransactions
                    .Where(pt => pt.CustomerId == invoice.CustomerId && pt.TransactionType == "EARN" && pt.Notes != null && pt.Notes.Contains(invoice.InvoiceCode))
                    .ToListAsync();
                int revokePts = earnedTxs.Sum(t => t.Points);
                if (revokePts > 0)
                {
                    var cust = await _context.Customers.FindAsync(invoice.CustomerId);
                    if (cust != null)
                    {
                        cust.AccumulatedPoints = Math.Max(0, cust.AccumulatedPoints - revokePts);
                        var tiers = await _context.MembershipTiers.OrderBy(t => t.MinPoints).ToListAsync();
                        BidaPricingUtility.SyncCustomerTierByPoints(cust, tiers);
                        _context.PointTransactions.Add(new PointTransaction
                        {
                            CustomerId = cust.Id,
                            TransactionType = "REVOKE",
                            Points = -revokePts,
                            CreatedAt = DateTime.Now,
                            Notes = $"Thu hồi điểm do hủy hóa đơn {invoice.InvoiceCode}"
                        });
                    }
                }
            }

            bool hasOtherActive = await _context.Invoices
                .AnyAsync(i => i.Id != invoice.Id && i.BilliardTableId == invoice.BilliardTableId && i.Status == "Đang chơi");
            if (!hasOtherActive)
            {
                var table = await _context.BilliardTables.FindAsync(invoice.BilliardTableId);
                if (table != null && table.Status == "Đang chơi")
                {
                    table.Status = "Trống";
                }
            }

            invoice.Status = "Đã hủy";
            invoice.EndTime ??= DateTime.Now;

            AddLog("CANCEL_INVOICE", "Invoices", invoice.Id,
                ValidationUtility.Truncate($"Hủy hóa đơn {invoice.InvoiceCode} và hoàn trả tồn kho ({details.Count} dòng hàng){walletCancelNote}", 250));
            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            TempData["SuccessMessage"] = $"Đã hủy hóa đơn {invoice.InvoiceCode}, hoàn tồn kho{walletCancelNote} và đồng bộ lại số liệu doanh thu.";
            return returnTo == "index" ? RedirectToAction(nameof(Index)) : RedirectToAction(nameof(Details), new { id });
        }

        // ==========================================
        // HELPERS NỘI BỘ (ĐỒNG BỘ LOGIC & KHÔNG LẶP CODE)
        // ==========================================
        private InvoiceRowViewModel MapInvoiceRow(
            Invoice inv,
            Dictionary<int, BilliardTable> tables,
            Dictionary<int, Customer> customers,
            Dictionary<int, string> tiers,
            Dictionary<int, string> users,
            Dictionary<int, string> payMethods,
            Dictionary<int, InvoicePayment> payByInvoice,
            Dictionary<int, ServiceItem> itemsDict,
            Dictionary<int, string> categoryDict,
            List<InvoiceDetail> lines,
            Dictionary<int, InvoiceStaffTraceItem> traceMap)
        {
            tables.TryGetValue(inv.BilliardTableId, out var tbl);
            string codeUpper = (inv.InvoiceCode ?? "").Trim().ToUpperInvariant();
            string invoiceKind = codeUpper.StartsWith("LG")
                ? "TOURNAMENT"
                : codeUpper.StartsWith("COC-")
                    ? "DEPOSIT"
                    : codeUpper.StartsWith("TU-")
                        ? "LOCKER"
                        : codeUpper.StartsWith("NAPVI-")
                            ? "WALLET"
                            : "POS";

            string tblName = invoiceKind switch
            {
                "TOURNAMENT" => "Giải đấu",
                "DEPOSIT" => "Cọc giữ bàn",
                "LOCKER" => "Thuê tủ cơ",
                "WALLET" => "Nạp ví HV",
                _ => tbl?.Name ?? $"Bàn #{inv.BilliardTableId}"
            };
            bool isVip = tblName.Contains("VIP", StringComparison.OrdinalIgnoreCase);

            customers.TryGetValue(inv.CustomerId, out var cust);
            string custName = cust?.FullName ?? "Khách vãng lai";
            string custPhone = cust?.PhoneNumber ?? "";
            string custTier = (cust != null && tiers.TryGetValue(cust.MembershipTierId, out var tName)) ? tName : "Khách lẻ";

            string fallbackStaff = StaffOperationsUtility.StripRoleSuffix(users.TryGetValue(inv.UserId, out var uName) ? uName : $"NV #{inv.UserId}");
            traceMap.TryGetValue(inv.Id, out var trace);
            string openedBy = (trace != null && !string.IsNullOrWhiteSpace(trace.OpenedByName)) ? trace.OpenedByName : fallbackStaff;
            string collectedBy = inv.Status == "Đã thanh toán"
                ? ((trace != null && !string.IsNullOrWhiteSpace(trace.CollectedByName)) ? trace.CollectedByName : fallbackStaff)
                : (inv.Status == "Đã hủy" ? "Đã hủy" : "Chưa thanh toán");
            string collectedShift = trace?.CollectedShiftName ?? "";
            string staffName = inv.Status == "Đã thanh toán" ? collectedBy : openedBy;

            string pmName = inv.Status == "Đã hủy" ? "Đã hủy bill" : "Chưa thanh toán";
            string pmKey = inv.Status == "Đã hủy" ? "cancelled" : "unpaid";
            DateTime? payTime = null;
            if (payByInvoice.TryGetValue(inv.Id, out var pay))
            {
                payTime = pay.PaymentTime;
                if (payMethods.TryGetValue(pay.PaymentMethodId, out var mName))
                {
                    pmName = mName;
                    pmKey = CustomerCodeUtility.ClassifyPaymentMethodKey(mName);
                }
            }

            string duration = invoiceKind != "POS"
                ? "—"
                : inv.Status == "Đã hủy"
                    ? "Đã hủy"
                    : "Đang tính giờ";
            if (invoiceKind == "POS" && inv.EndTime.HasValue && inv.Status != "Đã hủy")
            {
                var span = inv.EndTime.Value - inv.StartTime;
                if (span.TotalMinutes < 0) span = TimeSpan.Zero;
                duration = $"{(int)span.TotalHours}h {span.Minutes:00}p";
            }

            (string spCode, string spName, string spUnit) = invoiceKind switch
            {
                "TOURNAMENT" => ("LEGI", "Lệ phí tham gia giải đấu", "Suất"),
                "DEPOSIT" => ("COC", "Tiền cọc giữ chỗ đặt bàn trước", "Lượt"),
                "LOCKER" => ("TUDO", "Phí thuê / gia hạn tủ cơ cá nhân", "Tháng"),
                "WALLET" => ("NAPVI", "Nạp tiền vào ví thành viên CLB", "Lần"),
                _ => ("", "", "")
            };

            var invDetails = lines.Select(d =>
            {
                itemsDict.TryGetValue(d.ServiceItemId, out var svc);
                string catName = (svc != null && categoryDict.TryGetValue(svc.CategoryId, out var cName)) ? cName : "Dịch vụ";
                return new InvoiceLineDisplay
                {
                    DetailId = d.Id,
                    ServiceItemId = d.ServiceItemId,
                    ItemCode = svc?.Code ?? $"SP#{d.ServiceItemId}",
                    ItemName = svc?.Name ?? $"Món #{d.ServiceItemId}",
                    CategoryName = catName,
                    Unit = svc?.Unit ?? "Phần",
                    Quantity = d.Quantity,
                    UnitPrice = d.UnitPrice,
                    TotalAmount = d.TotalAmount
                };
            }).ToList();

            return new InvoiceRowViewModel
            {
                Id = inv.Id,
                BilliardTableId = inv.BilliardTableId,
                CustomerId = inv.CustomerId,
                UserId = inv.UserId,
                InvoiceCode = inv.InvoiceCode ?? "",
                TableName = tblName,
                IsVipTable = isVip,
                CustomerName = custName,
                CustomerPhone = custPhone,
                CustomerTierName = custTier,
                StaffName = staffName,
                OpenedByName = openedBy,
                CollectedByName = collectedBy,
                CollectedShiftName = collectedShift,
                StartTime = inv.StartTime,
                EndTime = inv.EndTime,
                DurationText = duration,
                TableAmount = inv.TableAmount,
                ServiceAmount = inv.ServiceAmount,
                DiscountAmount = inv.DiscountAmount,
                TotalPayment = inv.TotalPayment,
                PaymentMethodName = pmName,
                PaymentMethodKey = pmKey,
                CustomerWalletBalance = cust?.AccountBalance ?? 0m,
                CustomerIsOfficial = DropdownSortUtility.IsOfficialMember(cust),
                PaymentTime = payTime,
                Status = inv.Status,
                InvoiceKind = invoiceKind,
                SpecialItemCode = spCode,
                SpecialItemName = spName,
                SpecialItemUnit = spUnit,
                Details = invDetails
            };
        }

        private async Task EnrichSpecialInvoiceDetailAsync(
            Invoice inv,
            InvoiceRowViewModel row,
            Dictionary<int, BilliardTable> tables)
        {
            if (row.InvoiceKind == "TOURNAMENT")
            {
                row.TableName = "Giải đấu giao lưu";
                if (row.InvoiceCode.Length >= 4 && int.TryParse(row.InvoiceCode.Substring(2, 2), out int tourSuffix))
                {
                    var tour = await _context.Tournaments.AsNoTracking()
                        .FirstOrDefaultAsync(t => (t.Id % 100) == tourSuffix);
                    if (tour != null)
                    {
                        row.SpecialItemName = $"Lệ phí tham gia {tour.TournamentName}";
                    }
                }
            }
            else if (row.InvoiceKind == "DEPOSIT")
            {
                if (row.InvoiceCode.StartsWith("COC-TU-", StringComparison.OrdinalIgnoreCase))
                {
                    row.TableName = "Tịch thu cọc Tủ cơ";
                    row.SpecialItemName = "Tịch thu tiền cọc thuê tủ cơ cá nhân";
                    row.DepositStatusNote = "Đã tịch thu cọc tủ cơ vào doanh thu CLB";
                    return;
                }

                row.TableName = "Đặt bàn online";
                var metaMap = await ReservationLedgerUtility.GetMetaMapAsync(_context);
                var matchedMeta = metaMap.Values.FirstOrDefault(m => m.ForfeitInvoiceId == inv.Id)
                    ?? metaMap.Values
                        .Where(m => m.DepositVerified && m.VerifiedDepositAmount == inv.TotalPayment)
                        .OrderByDescending(m => m.DepositVerifiedAt ?? m.CreatedAt)
                        .FirstOrDefault();

                Reservation? linkedRes = null;
                if (matchedMeta != null)
                {
                    linkedRes = await _context.Reservations.AsNoTracking().FirstOrDefaultAsync(r => r.Id == matchedMeta.ReservationId);
                }
                linkedRes ??= await _context.Reservations.AsNoTracking()
                    .Where(r => r.CustomerId == inv.CustomerId && r.Deposit > 0)
                    .OrderByDescending(r => r.Id)
                    .FirstOrDefaultAsync();

                if (linkedRes != null)
                {
                    if (tables.TryGetValue(linkedRes.BilliardTableId, out var resTbl))
                    {
                        row.TableName = $"Đặt bàn online ({resTbl.Name})";
                    }

                    if (matchedMeta?.LinkedInvoiceId is int linkedPlayInvId && linkedPlayInvId > 0)
                    {
                        var playInv = await _context.Invoices.AsNoTracking()
                            .Where(i => i.Id == linkedPlayInvId)
                            .Select(i => i.InvoiceCode)
                            .FirstOrDefaultAsync();
                        row.DepositStatusNote = !string.IsNullOrWhiteSpace(playInv)
                            ? $"Đã khấu trừ vào hóa đơn {playInv}"
                            : $"Đã khấu trừ vào hóa đơn bàn #{linkedPlayInvId}";
                    }
                    else if (linkedRes.Status.Contains("Quá giờ", StringComparison.OrdinalIgnoreCase))
                    {
                        row.DepositStatusNote = "Đã tịch thu do khách quá giờ giữ bàn";
                    }
                    else if (linkedRes.Status.Contains("Mất cọc", StringComparison.OrdinalIgnoreCase))
                    {
                        row.DepositStatusNote = "Đã hủy lịch & tịch thu tiền cọc";
                    }
                    else
                    {
                        row.DepositStatusNote = $"Trạng thái đặt bàn: {linkedRes.Status}";
                    }
                }
                else
                {
                    row.DepositStatusNote = "Phiếu cọc giữ chỗ đặt bàn trực tuyến";
                }
            }
        }

        private static bool IsSpecialInvoiceCode(string? code)
        {
            if (string.IsNullOrWhiteSpace(code)) return false;
            string u = code.Trim().ToUpperInvariant();
            return u.StartsWith("LG") || u.StartsWith("COC-") || u.StartsWith("TU-") || u.StartsWith("NAPVI-");
        }

        private bool CanEditInvoiceItems(Invoice invoice)
        {
            if (IsSpecialInvoiceCode(invoice.InvoiceCode)) return false;
            return invoice.Status == "Đang chơi";
        }

        private async Task AdjustInventoryStockAsync(int serviceItemId, int deltaQty)
        {
            var inv = await _context.Inventories.FirstOrDefaultAsync(i => i.ServiceItemId == serviceItemId);
            if (inv != null)
            {
                inv.StockQuantity = Math.Max(0, inv.StockQuantity + deltaQty);
            }
        }

        private async Task RecalculateInvoiceTotalsAsync(Invoice invoice)
        {
            decimal svcAmt = await _context.InvoiceDetails
                .Where(d => d.InvoiceId == invoice.Id)
                .SumAsync(d => (decimal?)d.TotalAmount) ?? 0m;

            invoice.ServiceAmount = svcAmt;
            invoice.TotalPayment = Math.Max(0m, invoice.TableAmount + svcAmt - invoice.DiscountAmount);

            var payment = await _context.InvoicePayments.FirstOrDefaultAsync(p => p.InvoiceId == invoice.Id);
            if (payment != null)
            {
                payment.Amount = invoice.TotalPayment;
            }
        }

        private async Task AwardCustomerPointsAsync(int customerId, decimal totalPayment, string invoiceCode)
        {
            int pts = (int)(totalPayment / 10000m);
            if (pts <= 0 || customerId <= 0) return;

            var cust = await _context.Customers.FindAsync(customerId);
            if (cust != null && !TournamentUtility.IsWalkInCustomer(cust))
            {
                cust.AccumulatedPoints += pts;
                var tiers = await _context.MembershipTiers.OrderBy(t => t.MinPoints).ToListAsync();
                BidaPricingUtility.SyncCustomerTierByPoints(cust, tiers);
                _context.PointTransactions.Add(new PointTransaction
                {
                    CustomerId = cust.Id,
                    TransactionType = "EARN",
                    Points = pts,
                    CreatedAt = DateTime.Now,
                    Notes = $"Tích điểm từ hóa đơn {invoiceCode}"
                });
            }
        }

        private int GetCurrentUserId()
        {
            return int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) && uid > 0 ? uid : 0;
        }

        private void AddLog(string action, string tableName, int recordId, string description)
        {
            _context.ActivityLogs.Add(new ActivityLog
            {
                UserId = GetCurrentUserId(),
                Action = ValidationUtility.Truncate(action, 50),
                TableName = ValidationUtility.Truncate(tableName, 50),
                RecordId = recordId,
                Description = ValidationUtility.Truncate(description, 250),
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1",
                CreatedAt = DateTime.Now
            });
        }
    }
}
