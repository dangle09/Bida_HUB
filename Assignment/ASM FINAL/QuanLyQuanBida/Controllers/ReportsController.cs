using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Models;
using QuanLyQuanBida.Utilities;
using QuanLyQuanBida.ViewModels;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace QuanLyQuanBida.Controllers
{
    // ===================================================================================
    // CONTROLLER: QUẢN TRỊ & BÁO CÁO - THỐNG KÊ DOANH THU TỪNG NGÀY, TOP 5 & CHART.JS
    // - 100% ASP.NET Core MVC + Entity Framework Core (KHÔNG dùng DAL)
    // - Tính toán trực tiếp từ Invoices, InvoiceDetails, InvoicePayments, Categories, ServiceItems, PaymentVouchers
    // - Đồng bộ tự động theo thời gian thực khi Hóa đơn / Thực đơn / Danh mục / Phiếu chi thay đổi
    // ===================================================================================
    [Authorize(Policy = "Perm_VIEW_REPORTS")]
    public class ReportsController : Controller
    {
        private readonly QuanLyQuanBidaContext _context;
        private readonly IWebHostEnvironment _env;

        public ReportsController(QuanLyQuanBidaContext context, IWebHostEnvironment env)
        {
            _context = context;
            _env = env;
        }

        private static string ClassifyOtherRevenueKind(string? invoiceCode)
        {
            if (string.IsNullOrWhiteSpace(invoiceCode)) return "";
            if (invoiceCode.StartsWith("COC-", StringComparison.OrdinalIgnoreCase)) return "FORFEIT";
            if (invoiceCode.StartsWith("LG", StringComparison.OrdinalIgnoreCase)) return "TOURNAMENT";
            if (invoiceCode.StartsWith("TU-", StringComparison.OrdinalIgnoreCase)) return "LOCKER";
            if (invoiceCode.StartsWith("NAPVI-", StringComparison.OrdinalIgnoreCase)) return "WALLET";
            return "";
        }

        private static (decimal TableAmt, decimal FnbAmt, decimal OtherAmt) SplitRevenueComponents(Invoice inv)
        {
            if (!string.IsNullOrEmpty(ClassifyOtherRevenueKind(inv.InvoiceCode)))
            {
                return (0m, 0m, inv.TotalPayment + inv.DiscountAmount);
            }
            return (inv.TableAmount, inv.ServiceAmount, 0m);
        }

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> Index(
            string range = "all",
            DateTime? startDate = null,
            DateTime? endDate = null,
            string drinkScope = "drinks")
        {
            ViewData["Title"] = "Thống kê Doanh thu & Top 5 Theo Danh Mục - BOLT BILLIARDS";

            var today = DateTime.Today;
            var projectStartDate = new DateTime(2026, 11, 10);
            DateTime? filterStart = null;
            DateTime? filterEnd = null;

            if ((startDate.HasValue || endDate.HasValue) && range == "all")
            {
                range = "custom";
            }

            switch (range)
            {
                case "today":
                    filterStart = today;
                    filterEnd = today.AddDays(1).AddSeconds(-1);
                    break;
                case "yesterday":
                    filterStart = today.AddDays(-1);
                    filterEnd = today.AddSeconds(-1);
                    break;
                case "7days":
                    filterStart = today.AddDays(-6);
                    filterEnd = today.AddDays(1).AddSeconds(-1);
                    break;
                case "30days":
                    filterStart = today.AddDays(-29);
                    filterEnd = today.AddDays(1).AddSeconds(-1);
                    break;
                case "month":
                    filterStart = new DateTime(today.Year, today.Month, 1);
                    filterEnd = today.AddDays(1).AddSeconds(-1);
                    break;
                case "custom":
                    filterStart = startDate?.Date;
                    filterEnd = endDate?.Date.AddDays(1).AddSeconds(-1);
                    if (filterStart.HasValue && filterEnd.HasValue && filterStart.Value > filterEnd.Value)
                    {
                        (filterStart, filterEnd) = (filterEnd.Value.Date, filterStart.Value.Date.AddDays(1).AddSeconds(-1));
                    }
                    break;
                default:
                    range = "all";
                    break;
            }

            var allInvoices = await _context.Invoices.AsNoTracking()
                .OrderByDescending(i => i.StartTime)
                .ThenByDescending(i => i.Id)
                .ToListAsync();
            var allDetails = await _context.InvoiceDetails.AsNoTracking().ToListAsync();
            var allPayments = await _context.InvoicePayments.AsNoTracking().ToListAsync();
            var payMethods = await _context.PaymentMethods.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name);
            var tables = await _context.BilliardTables.AsNoTracking().ToListAsync();
            var tableDict = tables.ToDictionary(t => t.Id, t => t);
            var users = await _context.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.FullName);
            var items = await _context.ServiceItems.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s);
            var orderedCategories = await _context.Categories.AsNoTracking().OrderBy(c => c.Id).ToListAsync();
            var categories = orderedCategories.ToDictionary(c => c.Id, c => c);

            var payByInvoice = allPayments
                .GroupBy(p => p.InvoiceId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.PaymentTime).First());

            DateTime PaidAt(Invoice inv) => payByInvoice.TryGetValue(inv.Id, out var pay)
                ? pay.PaymentTime
                : (inv.EndTime ?? inv.StartTime);

            var allPaidInvoices = allInvoices.Where(i => i.Status == "Đã thanh toán").ToList();
            var paidInvoices = allPaidInvoices.Where(i =>
            {
                var pt = PaidAt(i);
                if (filterStart.HasValue && pt < filterStart.Value) return false;
                if (filterEnd.HasValue && pt > filterEnd.Value) return false;
                return true;
            })
            .OrderByDescending(PaidAt)
            .ToList();

            // Tách phiếu Nạp Ví (NAPVI-) khỏi Doanh thu vận hành (TotalRevenue) để KHÔNG TÍNH TRÙNG khi khách tiêu dùng bằng Ví thành viên
            var allEarnedPaid = allPaidInvoices.Where(i => !CustomerCodeUtility.IsWalletTopUpInvoice(i.InvoiceCode)).ToList();
            var earnedPaidInvoices = paidInvoices.Where(i => !CustomerCodeUtility.IsWalletTopUpInvoice(i.InvoiceCode)).ToList();
            var walletTopUpInvoices = paidInvoices.Where(i => CustomerCodeUtility.IsWalletTopUpInvoice(i.InvoiceCode)).ToList();
            var customerEntities = await _context.Customers.AsNoTracking().ToListAsync();
            var customers = customerEntities.ToDictionary(c => c.Id, c => c.FullName);

            var nonPaidFiltered = allInvoices.Where(i => i.Status != "Đã thanh toán").AsEnumerable();
            if (filterStart.HasValue)
                nonPaidFiltered = nonPaidFiltered.Where(i => i.StartTime >= filterStart.Value);
            if (filterEnd.HasValue)
                nonPaidFiltered = nonPaidFiltered.Where(i => i.StartTime <= filterEnd.Value);
            var filteredList = paidInvoices.Concat(nonPaidFiltered).ToList();

            var earnedIds = earnedPaidInvoices.Select(i => i.Id).ToHashSet();

            var invoiceRows = earnedPaidInvoices.Select(inv =>
            {
                var tbl = tableDict.ContainsKey(inv.BilliardTableId) ? tableDict[inv.BilliardTableId] : null;
                string tblDisplay = inv.InvoiceCode.StartsWith("TU-", StringComparison.OrdinalIgnoreCase)
                    ? "Thuê / Gia hạn Tủ cơ"
                    : inv.InvoiceCode.StartsWith("NAPVI-", StringComparison.OrdinalIgnoreCase)
                        ? "Nạp Tiền Ví Hội Viên"
                        : inv.InvoiceCode.StartsWith("COC-TU-", StringComparison.OrdinalIgnoreCase)
                            ? "Tịch thu cọc Tủ cơ"
                            : (tbl?.Name ?? $"Bàn #{inv.BilliardTableId}");
                string pmName = "Khác";
                string pmKey = "other";
                if (payByInvoice.TryGetValue(inv.Id, out var p) && payMethods.TryGetValue(p.PaymentMethodId, out var name))
                {
                    pmName = name;
                    pmKey = CustomerCodeUtility.ClassifyPaymentMethodKey(name);
                }
                string dur = inv.EndTime.HasValue
                    ? $"{(int)(inv.EndTime.Value - inv.StartTime).TotalHours}h {(inv.EndTime.Value - inv.StartTime).Minutes:00}p"
                    : "—";

                return new InvoiceRowViewModel
                {
                    Id = inv.Id,
                    InvoiceCode = inv.InvoiceCode,
                    TableName = tblDisplay,
                    IsVipTable = tblDisplay.Contains("VIP", StringComparison.OrdinalIgnoreCase),
                    CustomerName = customers.ContainsKey(inv.CustomerId) ? customers[inv.CustomerId] : "Khách vãng lai",
                    StaffName = users.ContainsKey(inv.UserId) ? users[inv.UserId] : $"NV #{inv.UserId}",
                    StartTime = PaidAt(inv),
                    EndTime = inv.EndTime,
                    DurationText = dur,
                    TableAmount = inv.TableAmount,
                    ServiceAmount = inv.ServiceAmount,
                    DiscountAmount = inv.DiscountAmount,
                    TotalPayment = inv.TotalPayment,
                    PaymentMethodName = pmName,
                    PaymentMethodKey = pmKey,
                    Status = inv.Status
                };
            }).ToList();

            var paidDetailLines = allDetails.Where(d => earnedIds.Contains(d.InvoiceId)).ToList();

            // =====================================================================
            // BÀI 2A: TOP 5 THỨC UỐNG BÁN CHẠY THEO KHOẢNG THỜI GIAN ĐANG CHỌN
            // =====================================================================
            string normalizedScope = string.IsNullOrWhiteSpace(drinkScope) ? "drinks" : drinkScope.ToLowerInvariant();
            string drinkCatName = orderedCategories.FirstOrDefault(c => string.Equals(c.Code, "DRINK", StringComparison.OrdinalIgnoreCase))?.Name ?? "Thức uống";
            string beerCatName = orderedCategories.FirstOrDefault(c => string.Equals(c.Code, "BEER", StringComparison.OrdinalIgnoreCase))?.Name ?? "Bia giải khát";
            string scopeDisplayName = normalizedScope == "drink_only"
                ? drinkCatName
                : normalizedScope == "all"
                    ? string.Join(", ", orderedCategories.Select(c => c.Name))
                    : $"{drinkCatName} & {beerCatName}";

            var topItems = paidDetailLines
                .Where(d =>
                {
                    if (!items.TryGetValue(d.ServiceItemId, out var svc)) return false;
                    string catCode = categories.TryGetValue(svc.CategoryId, out var cat) ? cat.Code : "";
                    if (normalizedScope == "drink_only")
                        return string.Equals(catCode, "DRINK", StringComparison.OrdinalIgnoreCase);
                    if (normalizedScope == "all")
                        return true;
                    return string.Equals(catCode, "DRINK", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(catCode, "BEER", StringComparison.OrdinalIgnoreCase);
                })
                .GroupBy(d => d.ServiceItemId)
                .Select(g =>
                {
                    items.TryGetValue(g.Key, out var svc);
                    Category? cat = (svc != null && categories.TryGetValue(svc.CategoryId, out var c)) ? c : null;
                    return new TopItemSalesRow
                    {
                        ServiceItemId = g.Key,
                        Code = svc?.Code ?? $"SP#{g.Key}",
                        Name = svc?.Name ?? $"Món #{g.Key}",
                        CategoryCode = cat?.Code ?? "",
                        CategoryName = cat?.Name ?? "Khác",
                        Unit = svc?.Unit ?? "Ly",
                        TotalQty = g.Sum(x => x.Quantity),
                        TotalRevenue = g.Sum(x => x.TotalAmount)
                    };
                })
                .OrderByDescending(x => x.TotalQty)
                .ThenByDescending(x => x.TotalRevenue)
                .Take(5)
                .ToList();

            // =====================================================================
            // MỞ RỘNG: 4 BIỂU ĐỒ TOP 5 DOANH THU THEO TỪNG DANH MỤC (ĐỒNG BỘ BẢNG CATEGORIES)
            // =====================================================================
            var categoryCharts = new List<CategoryTopChartViewModel>();
            foreach (var cat in orderedCategories)
            {
                var catGrouped = paidDetailLines
                    .Where(d => items.TryGetValue(d.ServiceItemId, out var svc) && svc.CategoryId == cat.Id)
                    .GroupBy(d => d.ServiceItemId)
                    .Select(g =>
                    {
                        items.TryGetValue(g.Key, out var svc);
                        return new TopItemSalesRow
                        {
                            ServiceItemId = g.Key,
                            Code = svc?.Code ?? $"SP#{g.Key}",
                            Name = svc?.Name ?? $"Món #{g.Key}",
                            CategoryCode = cat.Code,
                            CategoryName = cat.Name,
                            Unit = svc?.Unit ?? "Phần",
                            TotalQty = g.Sum(x => x.Quantity),
                            TotalRevenue = g.Sum(x => x.TotalAmount)
                        };
                    })
                    .ToList();

                var top5Cat = catGrouped
                    .OrderByDescending(x => x.TotalRevenue)
                    .ThenByDescending(x => x.TotalQty)
                    .Take(5)
                    .ToList();

                categoryCharts.Add(new CategoryTopChartViewModel
                {
                    CategoryId = cat.Id,
                    CategoryCode = cat.Code,
                    CategoryName = cat.Name,
                    TotalCategoryRevenue = catGrouped.Sum(x => x.TotalRevenue),
                    TotalCategoryQty = catGrouped.Sum(x => x.TotalQty),
                    TopItems = top5Cat,
                    Labels = top5Cat.Select(x => x.Name).ToList(),
                    Revenues = top5Cat.Select(x => x.TotalRevenue).ToList(),
                    Quantities = top5Cat.Select(x => x.TotalQty).ToList()
                });
            }

            // =====================================================================
            // BÀI 2B & BÀI 3: DOANH THU TỪNG NGÀY LIÊN TỤC TỪ NGÀY KHỞI TẠO / TÙY CHỌN
            // =====================================================================
            DateTime earliestInvoiceDate = allPaidInvoices.Any() ? allPaidInvoices.Min(i => PaidAt(i).Date) : projectStartDate;
            DateTime defaultStart = earliestInvoiceDate < projectStartDate ? earliestInvoiceDate : projectStartDate;
            DateTime maxInvoiceDate = allPaidInvoices.Any() ? allPaidInvoices.Max(i => PaidAt(i).Date) : today;
            DateTime defaultEnd = maxInvoiceDate > today ? maxInvoiceDate : today;

            DateTime axisStart = filterStart?.Date ?? defaultStart;
            DateTime axisEnd = filterEnd?.Date ?? defaultEnd;
            if (axisStart > axisEnd) (axisStart, axisEnd) = (axisEnd, axisStart);

            var chartLabels = new List<string>();
            var chartValues = new List<decimal>();
            var chartTableValues = new List<decimal>();
            var chartServiceValues = new List<decimal>();
            var chartOtherValues = new List<decimal>();
            var breakdownRows = new List<DailyRevenueRow>();

            bool isSingleDay = range == "today" || range == "yesterday"
                || (filterStart.HasValue && filterEnd.HasValue && filterStart.Value.Date == filterEnd.Value.Date);

            if (isSingleDay)
            {
                string[] slotLabels = { "00:00", "08:00", "10:00", "12:00", "14:00", "16:00", "18:00", "20:00", "22:00" };
                var totalBuckets = new decimal[9];
                var tableBuckets = new decimal[9];
                var serviceBuckets = new decimal[9];
                var otherBuckets = new decimal[9];
                var discountBuckets = new decimal[9];
                var countBuckets = new int[9];

                foreach (var inv in earnedPaidInvoices)
                {
                    int hr = PaidAt(inv).Hour;
                    int bucket = hr < 8 ? 0 : Math.Clamp(1 + (hr - 8) / 2, 1, 8);
                    var (tAmt, fAmt, oAmt) = SplitRevenueComponents(inv);
                    totalBuckets[bucket] += inv.TotalPayment;
                    tableBuckets[bucket] += tAmt;
                    serviceBuckets[bucket] += fAmt;
                    otherBuckets[bucket] += oAmt;
                    discountBuckets[bucket] += inv.DiscountAmount;
                    countBuckets[bucket]++;
                }

                for (int i = 0; i < 9; i++)
                {
                    chartLabels.Add(slotLabels[i]);
                    chartValues.Add(totalBuckets[i]);
                    chartTableValues.Add(tableBuckets[i]);
                    chartServiceValues.Add(serviceBuckets[i]);
                    chartOtherValues.Add(otherBuckets[i]);
                    if (countBuckets[i] > 0)
                    {
                        string lbl = i == 0
                            ? "00:00 - 08:00"
                            : $"{slotLabels[i]} - {int.Parse(slotLabels[i][..2]) + 2:00}:00";
                        breakdownRows.Add(new DailyRevenueRow
                        {
                            Label = lbl,
                            InvoiceCount = countBuckets[i],
                            TableRevenue = tableBuckets[i],
                            ServiceRevenue = serviceBuckets[i],
                            OtherRevenue = otherBuckets[i],
                            DiscountAmount = discountBuckets[i],
                            TotalRevenue = totalBuckets[i]
                        });
                    }
                }
            }
            else
            {
                var byDate = earnedPaidInvoices
                    .GroupBy(i => PaidAt(i).Date)
                    .ToDictionary(g => g.Key, g => g.ToList());

                double totalSpanDays = (axisEnd - axisStart).TotalDays;
                if (totalSpanDays <= 120)
                {
                    // Vẽ đầy đủ TỪNG NGÀY một trong khoảng [axisStart..axisEnd], ngày nào chưa có đơn hiển thị 0đ
                    for (var d = axisStart; d <= axisEnd; d = d.AddDays(1))
                    {
                        byDate.TryGetValue(d, out var dayInvs);
                        decimal tot = dayInvs?.Sum(x => x.TotalPayment) ?? 0m;
                        decimal tbl = 0m, svc = 0m, oth = 0m;
                        if (dayInvs != null)
                        {
                            foreach (var di in dayInvs)
                            {
                                var (tAmt, fAmt, oAmt) = SplitRevenueComponents(di);
                                tbl += tAmt;
                                svc += fAmt;
                                oth += oAmt;
                            }
                        }
                        decimal disc = dayInvs?.Sum(x => x.DiscountAmount) ?? 0m;
                        int cnt = dayInvs?.Count ?? 0;

                        chartLabels.Add(d.ToString("dd/MM/yyyy"));
                        chartValues.Add(tot);
                        chartTableValues.Add(tbl);
                        chartServiceValues.Add(svc);
                        chartOtherValues.Add(oth);

                        breakdownRows.Add(new DailyRevenueRow
                        {
                            Label = d.ToString("dd/MM/yyyy"),
                            InvoiceCount = cnt,
                            TableRevenue = tbl,
                            ServiceRevenue = svc,
                            OtherRevenue = oth,
                            DiscountAmount = disc,
                            TotalRevenue = tot
                        });
                    }
                    breakdownRows = breakdownRows
                        .OrderByDescending(r => DateTime.TryParseExact(r.Label, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ? dt : DateTime.MinValue)
                        .ToList();
                }
                else
                {
                    // Khoảng rất dài (> 120 ngày): gom theo tháng
                    var curMonth = new DateTime(axisStart.Year, axisStart.Month, 1);
                    var endMonth = new DateTime(axisEnd.Year, axisEnd.Month, 1);
                    for (var m = curMonth; m <= endMonth; m = m.AddMonths(1))
                    {
                        var monthInvs = earnedPaidInvoices.Where(i => { var pt = PaidAt(i); return pt.Year == m.Year && pt.Month == m.Month; }).ToList();
                        decimal tot = monthInvs.Sum(x => x.TotalPayment);
                        decimal tbl = 0m, svc = 0m, oth = 0m;
                        foreach (var mi in monthInvs)
                        {
                            var (tAmt, fAmt, oAmt) = SplitRevenueComponents(mi);
                            tbl += tAmt;
                            svc += fAmt;
                            oth += oAmt;
                        }
                        decimal disc = monthInvs.Sum(x => x.DiscountAmount);
                        int cnt = monthInvs.Count;

                        chartLabels.Add(m.ToString("MM/yyyy"));
                        chartValues.Add(tot);
                        chartTableValues.Add(tbl);
                        chartServiceValues.Add(svc);
                        chartOtherValues.Add(oth);
                        breakdownRows.Add(new DailyRevenueRow
                        {
                            Label = m.ToString("MM/yyyy"),
                            InvoiceCount = cnt,
                            TableRevenue = tbl,
                            ServiceRevenue = svc,
                            OtherRevenue = oth,
                            DiscountAmount = disc,
                            TotalRevenue = tot
                        });
                    }
                    breakdownRows.Reverse();
                }
            }

            // Phiếu chi thực tế từ PaymentVouchers (Loại trừ mọi phiếu hoàn cọc giữ hộ PC-HC- để không trừ oan Lợi nhuận ròng)
            var expTypes = await _context.ExpenseTypes.AsNoTracking().OrderBy(e => e.Name).ThenBy(e => e.Id).ToListAsync();
            var expTypeDict = expTypes.ToDictionary(e => e.Id, e => e.Name);
            var vouchers = await _context.PaymentVouchers.AsNoTracking()
                .Where(v => !v.Code.StartsWith("PC-HC-"))
                .OrderByDescending(v => v.CreatedAt)
                .ToListAsync();
            var filteredVouchers = vouchers.AsEnumerable();
            if (filterStart.HasValue)
                filteredVouchers = filteredVouchers.Where(v => v.CreatedAt >= filterStart.Value);
            if (filterEnd.HasValue)
                filteredVouchers = filteredVouchers.Where(v => v.CreatedAt <= filterEnd.Value);

            var voucherRows = filteredVouchers.Select(v => new ExpenseVoucherRow
            {
                Id = v.Id,
                Code = v.Code,
                ExpenseTypeName = expTypeDict.ContainsKey(v.ExpenseTypeId) ? expTypeDict[v.ExpenseTypeId] : "Chi phí khác",
                StaffName = users.ContainsKey(v.UserId) ? users[v.UserId] : "Quản trị viên",
                Amount = v.Amount,
                CreatedAt = v.CreatedAt,
                Purpose = v.ExpensePurpose,
                Notes = v.Notes,
                ReceiptImageUrl = v.ReceiptImageUrl
            }).ToList();

            // Đối soát két & xử lý lệch ca POS trong khoảng lọc (Phạt trừ lương không cộng vào Doanh thu)
            var allShiftSessions = await StaffOperationsUtility.GetPosShiftSessionsAsync(_context);
            var closedShiftsInRange = allShiftSessions
                .Where(s => string.Equals(s.Status, "CLOSED", StringComparison.OrdinalIgnoreCase))
                .Where(s =>
                {
                    var refTime = s.ClosedAt ?? s.OpenedAt;
                    if (filterStart.HasValue && refTime < filterStart.Value) return false;
                    if (filterEnd.HasValue && refTime > filterEnd.Value) return false;
                    return true;
                })
                .ToList();
            var shortageShifts = closedShiftsInRange.Where(s => s.Variance < 0m).ToList();

            var hourlyToday = new decimal[8];
            var hourlyYesterday = new decimal[8];
            foreach (var inv in allEarnedPaid)
            {
                var pt = PaidAt(inv);
                int bucket = Math.Clamp((pt.Hour - 8) / 2, 0, 7);
                if (pt.Date == today)
                    hourlyToday[bucket] += inv.TotalPayment;
                else if (pt.Date == today.AddDays(-1))
                    hourlyYesterday[bucket] += inv.TotalPayment;
            }

            var topDrinkLabels = topItems.Select(x => x.Name).ToList();
            var topDrinkQuantities = topItems.Select(x => x.TotalQty).ToList();
            var topDrinkRevenues = topItems.Select(x => x.TotalRevenue).ToList();

            decimal cashRevSplit = 0m, qrRevSplit = 0m, cardRevSplit = 0m, walletRevSplit = 0m;
            var paysByInvId = allPayments.GroupBy(p => p.InvoiceId).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var r in invoiceRows)
            {
                if (paysByInvId.TryGetValue(r.Id, out var invPays) && invPays.Count > 1 && invPays.Sum(x => x.Amount) > 0m)
                {
                    foreach (var ip in invPays)
                    {
                        string pmName = payMethods.TryGetValue(ip.PaymentMethodId, out var pn) ? pn : "";
                        switch (CustomerCodeUtility.ClassifyPaymentMethodKey(pmName))
                        {
                            case "cash": cashRevSplit += ip.Amount; break;
                            case "qr": qrRevSplit += ip.Amount; break;
                            case "wallet": walletRevSplit += ip.Amount; break;
                            default: cardRevSplit += ip.Amount; break;
                        }
                    }
                }
                else
                {
                    switch (r.PaymentMethodKey)
                    {
                        case "cash": cashRevSplit += r.TotalPayment; break;
                        case "qr": qrRevSplit += r.TotalPayment; break;
                        case "wallet": walletRevSplit += r.TotalPayment; break;
                        default: cardRevSplit += r.TotalPayment; break;
                    }
                }
            }

            decimal pureTableRev = 0m, pureFnbRev = 0m, otherRev = 0m;
            decimal tourFeeRev = 0m, lockerRev = 0m, forfeitRev = 0m;
            decimal walletTopUpRev = walletTopUpInvoices.Sum(i => i.TotalPayment + i.DiscountAmount);
            int forfeitCount = 0;

            foreach (var inv in earnedPaidInvoices)
            {
                string kind = ClassifyOtherRevenueKind(inv.InvoiceCode);
                if (string.IsNullOrEmpty(kind))
                {
                    pureTableRev += inv.TableAmount;
                    pureFnbRev += inv.ServiceAmount;
                }
                else
                {
                    decimal grossOther = inv.TotalPayment + inv.DiscountAmount;
                    otherRev += grossOther;
                    switch (kind)
                    {
                        case "TOURNAMENT":
                            tourFeeRev += grossOther;
                            break;
                        case "LOCKER":
                            lockerRev += grossOther;
                            break;
                        case "FORFEIT":
                            forfeitRev += grossOther;
                            forfeitCount++;
                            break;
                    }
                }
            }

            var heldWalletMembers = customerEntities
                .Where(c => DropdownSortUtility.IsOfficialMember(c) && c.AccountBalance > 0m)
                .ToList();
            decimal heldWalletBalance = heldWalletMembers.Sum(c => c.AccountBalance);
            int heldWalletMemberCount = heldWalletMembers.Count;

            // Quỹ tiền cọc đang giữ hộ (CHƯA tính vào Doanh thu: cọc đặt bàn chờ chơi + cọc tủ đang thuê)
            var heldLockerRentals = await _context.LockerRentals.AsNoTracking()
                .Where(r => r.Status == "Đang thuê" && r.Deposit > 0m)
                .ToListAsync();
            decimal heldLockerDeposit = heldLockerRentals.Sum(r => r.Deposit);
            int heldLockerCount = heldLockerRentals.Count;

            var activeReservations = await _context.Reservations.AsNoTracking()
                .Where(r => !r.Status.StartsWith("Đã hủy")
                         && !r.Status.StartsWith("Quá giờ")
                         && r.Status != "Đã nhận bàn"
                         && r.Status != "Đang chơi"
                         && r.Status != "Hoàn tất")
                .ToListAsync();
            var resMetaMap = await ReservationLedgerUtility.GetMetaMapAsync(_context);
            decimal heldBookingDeposit = 0m;
            int heldBookingCount = 0;
            foreach (var r in activeReservations)
            {
                decimal dep = 0m;
                if (resMetaMap.TryGetValue(r.Id, out var rm) && rm.DepositVerified && rm.VerifiedDepositAmount > 0m)
                {
                    dep = rm.VerifiedDepositAmount;
                }
                else if (r.Deposit > 0m && string.Equals(r.Status, "Đã đặt cọc", StringComparison.OrdinalIgnoreCase))
                {
                    dep = r.Deposit;
                }
                if (dep > 0m)
                {
                    heldBookingDeposit += dep;
                    heldBookingCount++;
                }
            }

            var vm = new ReportsDashboardViewModel
            {
                SelectedRange = range,
                DrinkScope = normalizedScope,
                DrinkScopeDisplayName = scopeDisplayName,
                StartDate = filterStart,
                EndDate = filterEnd,
                EffectiveStartDate = axisStart,
                EffectiveEndDate = axisEnd,
                TotalRevenue = invoiceRows.Sum(r => r.TotalPayment),
                TableRevenue = pureTableRev,
                ServiceRevenue = pureFnbRev,
                OtherRevenue = otherRev,
                TournamentFeeRevenue = tourFeeRev,
                LockerRevenue = lockerRev,
                WalletTopUpRevenue = walletTopUpRev,
                ForfeitDepositRevenue = forfeitRev,
                ForfeitDepositCount = forfeitCount,
                TotalDiscount = invoiceRows.Sum(r => r.DiscountAmount),
                TotalExpenses = voucherRows.Sum(v => v.Amount),
                HeldBookingDeposit = heldBookingDeposit,
                HeldBookingDepositCount = heldBookingCount,
                HeldLockerDeposit = heldLockerDeposit,
                HeldLockerDepositCount = heldLockerCount,
                HeldWalletBalance = heldWalletBalance,
                HeldWalletMemberCount = heldWalletMemberCount,
                ClosedShiftCount = closedShiftsInRange.Count,
                TotalShiftVariance = closedShiftsInRange.Sum(s => s.Variance),
                RecoveredShortagePenalty = shortageShifts
                    .Where(s => string.Equals(s.ReconciliationStatus, "Đã phạt trừ lương", StringComparison.OrdinalIgnoreCase))
                    .Sum(s => Math.Abs(s.Variance)),
                UnresolvedShortageLoss = shortageShifts
                    .Where(s => !string.Equals(s.ReconciliationStatus, "Đã phạt trừ lương", StringComparison.OrdinalIgnoreCase))
                    .Sum(s => Math.Abs(s.Variance)),
                PendingShortageShiftCount = shortageShifts
                    .Count(s => string.Equals(s.ReconciliationStatus, "Chờ duyệt hụt két", StringComparison.OrdinalIgnoreCase)),
                CompletedInvoiceCount = invoiceRows.Count,
                PendingInvoiceCount = filteredList.Count(i => i.Status == "Đang chơi"),
                CancelledInvoiceCount = filteredList.Count(i => i.Status == "Đã hủy"),
                PlayingTableCount = tables.Count(t => t.Status == "Đang chơi"),
                TotalTableCount = tables.Count,
                CashRevenue = cashRevSplit,
                TransferRevenue = qrRevSplit,
                CardRevenue = cardRevSplit,
                WalletRevenue = walletRevSplit,
                Invoices = invoiceRows,
                TopItems = topItems,
                CategoryCharts = categoryCharts,
                RevenueBreakdown = breakdownRows,
                Vouchers = voucherRows,
                ExpenseTypes = expTypes,
                HourlyToday = hourlyToday,
                HourlyYesterday = hourlyYesterday,
                ChartLabels = chartLabels,
                ChartValues = chartValues,
                ChartTableValues = chartTableValues,
                ChartServiceValues = chartServiceValues,
                ChartOtherValues = chartOtherValues,
                TopDrinkLabels = topDrinkLabels,
                TopDrinkQuantities = topDrinkQuantities,
                TopDrinkRevenues = topDrinkRevenues
            };

            ViewBag.Labels = chartLabels;
            ViewBag.Values = chartValues;
            ViewBag.TableValues = chartTableValues;
            ViewBag.ServiceValues = chartServiceValues;
            ViewBag.OtherValues = chartOtherValues;
            ViewBag.TopDrinkLabels = topDrinkLabels;
            ViewBag.TopDrinkQuantities = topDrinkQuantities;
            ViewBag.TopDrinkRevenues = topDrinkRevenues;

            return View(vm);
        }

        // POST: /Reports/CreateVoucher — Lập phiếu chi thật lưu vào SQL Server
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateVoucher(int expenseTypeId, decimal amount, string purpose, string? notes, IFormFile? receiptImage = null)
        {
            if (amount <= 0 || string.IsNullOrWhiteSpace(purpose))
            {
                TempData["ErrorMessage"] = "Vui lòng nhập số tiền hợp lệ và nội dung chi.";
                return RedirectToAction(nameof(Index));
            }
            if (!await _context.ExpenseTypes.AnyAsync(e => e.Id == expenseTypeId))
            {
                TempData["ErrorMessage"] = "Loại chi phí đã chọn không tồn tại trong hệ thống.";
                return RedirectToAction(nameof(Index));
            }

            var vatRes = await BidaPricingUtility.SaveUploadedImageAsync(receiptImage, _env.WebRootPath, "uploads/invoices", "vat_pc", maxSizeMb: 10);
            if (!vatRes.Ok)
            {
                TempData["ErrorMessage"] = vatRes.ErrorMessage;
                return RedirectToAction(nameof(Index));
            }

            if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) || userId <= 0)
                return Unauthorized();
            string code = $"PC-{DateTime.Now:yyMM}-{DateTime.Now:HHmmss}";

            _context.PaymentVouchers.Add(new PaymentVoucher
            {
                ExpenseTypeId = expenseTypeId,
                UserId = userId,
                Code = code,
                Amount = amount,
                CreatedAt = DateTime.Now,
                ExpensePurpose = purpose.Trim(),
                Notes = notes?.Trim(),
                ReceiptImageUrl = vatRes.RelativePath
            });
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Đã lập phiếu chi {code} ({amount:N0} đ) và cập nhật vào báo cáo tài chính.";
            return RedirectToAction(nameof(Index));
        }

        // POST: /Reports/CreateExpenseType — Thêm loại chi phí mới (ExpenseTypes)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateExpenseType(string name, string? description)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                TempData["ErrorMessage"] = "Tên loại chi phí không được để trống.";
                return RedirectToAction(nameof(Index));
            }
            _context.ExpenseTypes.Add(new ExpenseType
            {
                Name = Utilities.ValidationUtility.Truncate(name, 50),
                Description = Utilities.ValidationUtility.Truncate(description, 255)
            });
            await _context.SaveChangesAsync();
            TempData["SuccessMessage"] = $"Đã thêm loại chi phí mới '{name.Trim()}'.";
            return RedirectToAction(nameof(Index));
        }

        // GET: /Reports/ExportCsv — Xuất báo cáo doanh thu ra CSV/Excel (UTF-8 BOM)
        [HttpGet]
        public async Task<IActionResult> ExportCsv(DateTime? startDate = null, DateTime? endDate = null)
        {
            var invoices = await _context.Invoices.AsNoTracking()
                .Where(i => i.Status == "Đã thanh toán")
                .OrderByDescending(i => i.EndTime ?? i.StartTime)
                .ToListAsync();

            var payTimes = await _context.InvoicePayments.AsNoTracking()
                .GroupBy(p => p.InvoiceId)
                .Select(g => new { g.Key, Time = g.Max(x => x.PaymentTime) })
                .ToDictionaryAsync(x => x.Key, x => x.Time);
            DateTime ExportPaidAt(Invoice i) => payTimes.TryGetValue(i.Id, out var pt) ? pt : (i.EndTime ?? i.StartTime);

            if (startDate.HasValue) invoices = invoices.Where(i => ExportPaidAt(i) >= startDate.Value.Date).ToList();
            if (endDate.HasValue) invoices = invoices.Where(i => ExportPaidAt(i) <= endDate.Value.Date.AddDays(1).AddSeconds(-1)).ToList();

            var tables = await _context.BilliardTables.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name);
            var customers = await _context.Customers.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.FullName);
            var pmDict = await _context.PaymentMethods.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name);
            var allExportPays = await _context.InvoicePayments.AsNoTracking().ToListAsync();
            var expPayByInv = allExportPays.GroupBy(p => p.InvoiceId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.PaymentTime).First());

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("MaHoaDon,LoaiDon,BanHangMuc,KhachHang,BatDau,KetThuc,TienBan,TienDichVuKhoanThu,GiamGia,TongThanhToan,PhuongThucTT");
            foreach (var inv in invoices)
            {
                string codeU = (inv.InvoiceCode ?? "").Trim().ToUpperInvariant();
                string loaiDon = codeU.StartsWith("LG")
                    ? "Giai dau"
                    : codeU.StartsWith("COC-")
                        ? "Coc dat ban"
                        : codeU.StartsWith("TU-")
                            ? "Thue / Gia han tu co"
                            : codeU.StartsWith("NAPVI-")
                                ? "Nap vi hoi vien (Thu ho - khong cong trung DT)"
                                : "Ban choi POS";
                string tbl = codeU.StartsWith("LG")
                    ? "Giai dau"
                    : codeU.StartsWith("COC-")
                        ? "Coc giu ban"
                        : codeU.StartsWith("TU-")
                            ? "Thue tu co"
                            : codeU.StartsWith("NAPVI-")
                                ? "Nap vi HV"
                                : (tables.TryGetValue(inv.BilliardTableId, out var tn) ? tn : $"Ban#{inv.BilliardTableId}");
                bool isSpecial = codeU.StartsWith("LG") || codeU.StartsWith("COC-") || codeU.StartsWith("TU-") || codeU.StartsWith("NAPVI-");
                decimal tblAmt = isSpecial ? 0m : inv.TableAmount;
                decimal svcOrFeeAmt = isSpecial ? (inv.ServiceAmount > 0 ? inv.ServiceAmount : inv.TotalPayment) : inv.ServiceAmount;
                string cust = customers.TryGetValue(inv.CustomerId, out var cn) ? cn : "Khach vang lai";
                string pmLabel = (expPayByInv.TryGetValue(inv.Id, out var ep) && pmDict.TryGetValue(ep.PaymentMethodId, out var epName)) ? epName : "Khac";
                sb.AppendLine(string.Join(",",
                    Utilities.ValidationUtility.CsvEscape(inv.InvoiceCode),
                    Utilities.ValidationUtility.CsvEscape(loaiDon),
                    Utilities.ValidationUtility.CsvEscape(tbl),
                    Utilities.ValidationUtility.CsvEscape(cust),
                    inv.StartTime.ToString("yyyy-MM-dd HH:mm"),
                    inv.EndTime?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    tblAmt.ToString("0"),
                    svcOrFeeAmt.ToString("0"),
                    inv.DiscountAmount.ToString("0"),
                    inv.TotalPayment.ToString("0"),
                    Utilities.ValidationUtility.CsvEscape(pmLabel)));
            }

            var preamble = System.Text.Encoding.UTF8.GetPreamble();
            var body = System.Text.Encoding.UTF8.GetBytes(sb.ToString());
            var bytes = preamble.Concat(body).ToArray();
            return File(bytes, "text/csv; charset=utf-8", $"BaoCaoDoanhThu_{DateTime.Now:yyyyMMdd_HHmm}.csv");
        }
    }
}
