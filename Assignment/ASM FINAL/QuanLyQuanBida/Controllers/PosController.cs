using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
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
using System.Text.Json;
using System.Threading.Tasks;

namespace QuanLyQuanBida.Controllers
{
    // ===================================================================================
    // CONTROLLER: VẬN HÀNH & BÁN HÀNG - SƠ ĐỒ BÀN POS THỜI GIAN THỰC (MVC + EF CORE)
    // - Đồng bộ 100% SQL Server: BilliardTables, Invoices, InvoiceDetails, InvoicePayments,
    //   TableTransfers, Reservations, Promotions, MembershipTiers, PointTransactions,
    //   Inventories, Shifts, WorkSchedules, ActivityLogs & SignalR Real-Time!
    // ===================================================================================
    [Authorize(Policy = "Perm_POS_SALES")]
    public class PosController : Controller
    {
        private readonly QuanLyQuanBidaContext _context;
        private readonly IHubContext<BidaHub> _hub;

        public PosController(QuanLyQuanBidaContext context, IHubContext<BidaHub> hub)
        {
            _context = context;
            _hub = hub;
        }

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> Index()
        {
            ViewData["Title"] = "Sơ đồ bàn (POS) - BOLT BILLIARDS";
            await ReservationLedgerUtility.ProcessOverdueReservationsAsync(_context);
            await BidaPricingUtility.SyncTableStatusesAsync(_context);
            var now = DateTime.Now;
            var today = DateTime.Today;
            var settings = BidaPricingUtility.GetSettings(_context);

            var areas = await _context.TableAreas.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
            var areaDict = areas.ToDictionary(a => a.Id, a => a);

            var types = await _context.TableTypes.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
            var typeDict = types.ToDictionary(t => t.Id, t => t);

            var slots = await _context.TimeSlotPrices.AsNoTracking().OrderBy(s => s.TableTypeId).ThenBy(s => s.Id).ToListAsync();
            var slotsByType = slots.GroupBy(s => s.TableTypeId).ToDictionary(g => g.Key, g => g.OrderBy(x => x.Id).ToList());

            var tables = (await _context.BilliardTables.AsNoTracking().ToListAsync())
                .OrderBy(t => t.TableAreaId)
                .ThenBy(t => DropdownSortUtility.NaturalSortKey(t.Code))
                .ThenBy(t => t.Id)
                .ToList();

            var openInvoices = await _context.Invoices.AsNoTracking()
                .Where(i => i.Status == "Đang chơi")
                .OrderByDescending(i => i.StartTime)
                .ToListAsync();
            var openInvByTable = openInvoices.GroupBy(i => i.BilliardTableId).ToDictionary(g => g.Key, g => g.First());
            var openInvIds = openInvoices.Select(i => i.Id).ToList();

            var openDetails = openInvIds.Any()
                ? await _context.InvoiceDetails.AsNoTracking().Where(d => openInvIds.Contains(d.InvoiceId)).ToListAsync()
                : new List<InvoiceDetail>();
            var detailsByInv = openDetails.GroupBy(d => d.InvoiceId).ToDictionary(g => g.Key, g => g.ToList());

            var rawItems = await _context.ServiceItems.AsNoTracking().Where(s => s.IsActive).ToListAsync();
            var allItemsDict = await _context.ServiceItems.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s);
            var catDict = await _context.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name);
            var stockDict = await _context.Inventories.AsNoTracking()
                .GroupBy(i => i.ServiceItemId)
                .ToDictionaryAsync(g => g.Key, g => g.Sum(x => x.StockQuantity));
            var items = DropdownSortUtility.SortServiceItemsSmart(rawItems, stockDict);

            var customers = await _context.Customers.AsNoTracking().ToListAsync();
            var custDict = customers.ToDictionary(c => c.Id, c => c);
            var tiers = await _context.MembershipTiers.AsNoTracking().OrderBy(t => t.MinPoints).ToListAsync();
            var tierDict = tiers.ToDictionary(t => t.Id, t => t);
            var sortedOfficialCustomers = DropdownSortUtility.SortCustomersSmart(customers, tierDict, includeWalkIns: false);
            var allUsersList = await _context.Users.AsNoTracking().ToListAsync();
            var allUserDict = allUsersList.ToDictionary(u => u.Id, u => u);
            var traceMap = await StaffOperationsUtility.GetInvoiceTraceMapAsync(_context);

            var resMetaMap = await ReservationLedgerUtility.GetMetaMapAsync(_context);
            var activeReservations = await _context.Reservations.AsNoTracking()
                .Where(r => r.Status == "Chờ xác nhận" || r.Status == "Đã xác nhận" || r.Status == "Đã đặt cọc" || r.Status == "Chờ cọc")
                .OrderBy(r => r.ArrivalTime)
                .ToListAsync();

            var resRows = activeReservations.Select(r =>
            {
                custDict.TryGetValue(r.CustomerId, out var c);
                var tbl = tables.FirstOrDefault(t => t.Id == r.BilliardTableId);
                string tTypeName = (tbl != null && typeDict.TryGetValue(tbl.TableTypeId, out var tt)) ? tt.Name : "";
                resMetaMap.TryGetValue(r.Id, out var meta);
                bool verifiedDep = ReservationLedgerUtility.HasVerifiedDeposit(r, meta);
                decimal verifiedAmt = ReservationLedgerUtility.GetVerifiedDepositAmount(r, meta);
                return new PosReservationRowViewModel
                {
                    Id = r.Id,
                    CustomerId = r.CustomerId,
                    CustomerName = c?.FullName ?? "Khách vãng lai",
                    CustomerPhone = c?.PhoneNumber ?? "",
                    BilliardTableId = r.BilliardTableId,
                    TableCode = tbl?.Code ?? "",
                    TableName = tbl?.Name ?? $"Bàn #{r.BilliardTableId}",
                    TableTypeName = tTypeName,
                    ArrivalTime = r.ArrivalTime,
                    GuestCount = r.GuestCount,
                    Deposit = verifiedAmt,
                    DepositVerified = verifiedDep,
                    DepositMethod = meta?.DepositMethod ?? (verifiedDep ? "VietQR" : ""),
                    DepositTxnCode = meta?.DepositTxnCode ?? "",
                    GraceMinutes = ReservationLedgerUtility.GetGraceMinutes(verifiedDep),
                    BookingSource = meta?.BookingSource ?? "Web / Lễ tân",
                    Notes = meta?.Notes,
                    Status = r.Status
                };
            }).ToList();

            var resByTable = resRows
                .Where(r => ReservationLedgerUtility.IsActiveHoldStatus(r.Status))
                .GroupBy(r => r.BilliardTableId)
                .ToDictionary(g => g.Key, g => g.OrderBy(x => x.ArrivalTime).First());

            int curMinOfDay = now.Hour * 60 + now.Minute;

            var tableCards = tables.Select(t =>
            {
                var area = areaDict.TryGetValue(t.TableAreaId, out var a) ? a : null;
                var tt = typeDict.TryGetValue(t.TableTypeId, out var typeObj) ? typeObj : null;
                var tSlots = slotsByType.TryGetValue(t.TableTypeId, out var sl) ? sl : new List<TimeSlotPrice>();
                decimal baseRate = tt?.BasePrice ?? 59000m;
                decimal curRate = BidaPricingUtility.GetRateForMinute(curMinOfDay, tSlots, baseRate);

                openInvByTable.TryGetValue(t.Id, out var inv);
                Customer? invCust = (inv != null && custDict.TryGetValue(inv.CustomerId, out var cc)) ? cc : null;
                MembershipTier? invTier = (invCust != null && tierDict.TryGetValue(invCust.MembershipTierId, out var tr)) ? tr : null;

                decimal runningFee = 0m;
                if (inv != null)
                {
                    runningFee = inv.TableAmount + BidaPricingUtility.CalculateTableFee(
                        inv.StartTime,
                        now,
                        tSlots,
                        baseRate,
                        settings.RoundingMinutes,
                        settings.WeekendSurchargePercent);
                }

                var invLines = (inv != null && detailsByInv.TryGetValue(inv.Id, out var dl))
                    ? dl.Select(d =>
                    {
                        allItemsDict.TryGetValue(d.ServiceItemId, out var si);
                        return new PosOrderLineViewModel
                        {
                            DetailId = d.Id,
                            ServiceItemId = d.ServiceItemId,
                            ItemName = si?.Name ?? $"Món #{d.ServiceItemId}",
                            Unit = si?.Unit ?? "Phần",
                            Quantity = d.Quantity,
                            UnitPrice = d.UnitPrice,
                            TotalAmount = d.TotalAmount
                        };
                    }).ToList()
                    : new List<PosOrderLineViewModel>();

                int typeIdx = types.FindIndex(x => x.Id == t.TableTypeId);
                string typeKey = typeIdx == 0 ? "pool" : typeIdx == 1 ? "carom" : typeIdx == 2 ? "vip" : $"type_{t.TableTypeId}";

                resByTable.TryGetValue(t.Id, out var nextRes);

                bool isWalkInCust = TournamentUtility.IsWalkInCustomer(invCust);
                string? displayTier = (!isWalkInCust && invTier != null && invTier.DiscountRate > 0) ? invTier.Name : null;
                decimal effectiveRate = (!isWalkInCust && invTier != null && invTier.DiscountRate > 0) ? invTier.DiscountRate : 0m;

                string activeOpenerName = "";
                if (inv != null)
                {
                    int openUid = (traceMap.TryGetValue(inv.Id, out var invTrace) && invTrace.OpenedByUserId > 0) ? invTrace.OpenedByUserId : inv.UserId;
                    if (allUserDict.TryGetValue(openUid, out var ou))
                    {
                        activeOpenerName = $"{StaffOperationsUtility.StripRoleSuffix(ou.FullName)} ({ou.Username})";
                    }
                    else if (invTrace != null && !string.IsNullOrWhiteSpace(invTrace.OpenedByName))
                    {
                        activeOpenerName = invTrace.OpenedByName;
                    }
                    else
                    {
                        activeOpenerName = $"NV #{inv.UserId}";
                    }
                }

                return new PosFullTableCardViewModel
                {
                    Id = t.Id,
                    Code = t.Code,
                    Name = t.Name,
                    AreaId = t.TableAreaId,
                    AreaCode = area?.Code ?? "",
                    AreaName = area?.Name ?? "Khu vực",
                    TableTypeId = t.TableTypeId,
                    TableTypeName = tt?.Name ?? "Pool",
                    TypeKey = typeKey,
                    CurrentHourlyRate = curRate,
                    Status = t.Status,
                    ActiveInvoiceId = inv?.Id,
                    ActiveInvoiceCode = inv?.InvoiceCode,
                    ActiveCustomerId = inv?.CustomerId,
                    ActiveCustomerName = invCust?.FullName ?? (inv != null ? "Khách vãng lai" : null),
                    ActiveCustomerPhone = invCust?.PhoneNumber,
                    ActiveOpenerName = activeOpenerName,
                    ActiveCustomerTier = displayTier,
                    ActiveCustomerDiscountRate = effectiveRate,
                    ActiveCustomerBalance = invCust?.AccountBalance ?? 0m,
                    ActiveCustomerIsOfficial = DropdownSortUtility.IsOfficialMember(invCust),
                    StartTime = inv?.StartTime,
                    SnapshotTableAmount = inv?.TableAmount ?? 0m,
                    AccruedTableAmount = runningFee,
                    ServiceAmount = inv?.ServiceAmount ?? 0m,
                    DepositCredit = inv?.DiscountAmount ?? 0m,
                    OrderLines = invLines,
                    NextReservation = nextRes
                };
            }).ToList();

            var slotConfig = types.Select((t, idx) =>
            {
                var tSlots = slotsByType.TryGetValue(t.Id, out var sl) ? sl : new List<TimeSlotPrice>();
                var s1 = tSlots.Count >= 1 ? tSlots[0] : null;
                var s2 = tSlots.Count >= 2 ? tSlots[1] : s1;
                string key = idx == 0 ? "pool" : idx == 1 ? "carom" : idx == 2 ? "vip" : $"type_{t.Id}";
                return new
                {
                    tableTypeId = t.Id,
                    key,
                    name = t.Name,
                    fallbackPrice = (int)t.BasePrice,
                    slot1StartMin = (int)(s1?.SlotStartTime.TotalMinutes ?? 480),
                    slot1EndMin = (int)(s1?.SlotEndTime.TotalMinutes ?? 1020),
                    slot1Price = (int)(s1?.SlotPrice ?? t.BasePrice),
                    slot2StartMin = (int)(s2?.SlotStartTime.TotalMinutes ?? 1020),
                    slot2EndMin = (int)(s2?.SlotEndTime.TotalMinutes ?? 480),
                    slot2Price = (int)(s2?.SlotPrice ?? t.BasePrice),
                    slots = tSlots.Select(s => new
                    {
                        id = s.Id,
                        startMin = (int)s.SlotStartTime.TotalMinutes,
                        endMin = (int)s.SlotEndTime.TotalMinutes,
                        startStr = s.SlotStartTime.ToString(@"hh\:mm"),
                        endStr = s.SlotEndTime.ToString(@"hh\:mm"),
                        price = (int)s.SlotPrice
                    }).ToList()
                };
            }).ToList();

            var activePromos = await _context.Promotions.AsNoTracking()
                .Where(p => p.EndDate >= today)
                .OrderBy(p => p.Code)
                .ToListAsync();

            var payMethods = await _context.PaymentMethods.AsNoTracking().Where(p => p.IsActive).OrderBy(p => p.Id).ToListAsync();
            var pmDict = payMethods.ToDictionary(p => p.Id, p => p.Name);

            bool canSeeRevenue = User.IsInRole("Admin") || User.IsInRole("Manager") || User.IsInRole("Cashier");
            decimal todayRev = 0m, todayCash = 0m, todayQr = 0m, todayCard = 0m, todayWallet = 0m;
            if (canSeeRevenue)
            {
                // Loại trừ phiếu thu hộ NAPVI- khỏi Doanh thu hôm nay để tránh tính trùng khi khách thanh toán bill bằng Ví HV
                var allPaidTodayInvs = await _context.Invoices.AsNoTracking()
                    .Where(i => i.Status == "Đã thanh toán")
                    .ToListAsync();
                var allPays = await _context.InvoicePayments.AsNoTracking().ToListAsync();
                var latestPayByInv = allPays.GroupBy(p => p.InvoiceId)
                    .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.PaymentTime).First());
                var todayPaidIds = allPaidTodayInvs
                    .Where(i => !CustomerCodeUtility.IsWalletTopUpInvoice(i.InvoiceCode)
                                && (latestPayByInv.TryGetValue(i.Id, out var lp) ? lp.PaymentTime : (i.EndTime ?? i.StartTime)).Date == today)
                    .Select(i => i.Id)
                    .ToHashSet();
                todayRev = allPaidTodayInvs.Where(i => todayPaidIds.Contains(i.Id)).Sum(i => i.TotalPayment);
                foreach (var p in allPays.Where(x => todayPaidIds.Contains(x.InvoiceId)))
                {
                    string m = pmDict.TryGetValue(p.PaymentMethodId, out var n) ? n : "";
                    switch (CustomerCodeUtility.ClassifyPaymentMethodKey(m))
                    {
                        case "cash": todayCash += p.Amount; break;
                        case "qr": todayQr += p.Amount; break;
                        case "wallet": todayWallet += p.Amount; break;
                        default: todayCard += p.Amount; break;
                    }
                }
            }

            await StaffOperationsUtility.AutoSyncOverdueSchedulesAsync(_context);
            var shifts = await _context.Shifts.AsNoTracking().OrderBy(s => s.StartTime).ToListAsync();
            var curShift = StaffOperationsUtility.ResolveCurrentShift(shifts, now.TimeOfDay);
            var attendanceRules = await StaffOperationsUtility.GetAttendanceRulesAsync(_context);

            int curUid = GetCurrentUserId();
            var curUserRow = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == curUid);
            string curDisplayName = StaffOperationsUtility.StripRoleSuffix(curUserRow?.FullName ?? User.Identity?.Name ?? "Nhân sự");
            bool isAdminUser = User.IsInRole("Admin");
            bool isManagerUser = User.IsInRole("Manager");
            bool isCashRole = isAdminUser || isManagerUser || User.IsInRole("Cashier");
            bool hasCashierPerm = await PermissionUtility.HasPermissionAsync(_context, User, PermissionUtility.PosCashier);
            bool requiresShift = isCashRole && hasCashierPerm;
            bool isWaiter = User.IsInRole("Waiter") && !isCashRole;
            bool canForceClose = isAdminUser || isManagerUser;
            var activePosShift = await StaffOperationsUtility.GetOpenPosShiftAsync(_context);
            bool isShiftOwned = activePosShift != null && activePosShift.UserId == curUid;
            bool canOperateCash = isCashRole && hasCashierPerm && activePosShift != null && isShiftOwned;
            var activeShiftSummary = await StaffOperationsUtility.ComputeLiveShiftSummaryAsync(_context, activePosShift);
            decimal suggestedOpenCash = await StaffOperationsUtility.GetSuggestedOpeningCashAsync(_context);

            string? schedNotice = null;
            bool schedBlocked = false;
            if (activePosShift == null && requiresShift)
            {
                if (isAdminUser)
                {
                    schedNotice = "👑 Chủ quán (Admin): Tự động chèn lịch trực thay đột xuất (0đ/h) & miễn khóa giờ ca.";
                }
                else if (isManagerUser)
                {
                    schedNotice = "⭐ Quản lý (Manager): Được phép mở ca khẩn cấp mọi khung giờ thay cho thu ngân.";
                }
                else
                {
                    var todayScheds = await _context.WorkSchedules.AsNoTracking()
                        .Where(w => w.UserId == curUid && w.WorkDate == DateTime.Today)
                        .ToListAsync();
                    var metaMap = await StaffOperationsUtility.GetScheduleMetaMapAsync(_context);
                    var matchingWs = curShift != null
                        ? (todayScheds.FirstOrDefault(w => w.ShiftId == curShift.Id)
                           ?? todayScheds.FirstOrDefault(w => metaMap.TryGetValue(w.Id, out var mm) && (mm.IsSubstitute || mm.IsLateUnlocked)))
                        : todayScheds.FirstOrDefault();

                    if (matchingWs == null)
                    {
                        schedNotice = $"⚠️ Ngoài lịch phân ca ({DateTime.Now:HH:mm}): Bạn chưa có lịch trực {curShift?.Name ?? "hôm nay"} ({DateTime.Today:dd/MM}). Hệ thống vẫn cho Mở ca 24/7 nhưng sẽ tự tạo thẻ Ca Đột Xuất (Ngoài lịch phân ca) & gửi cảnh báo tới Nhật ký Admin.";
                    }
                    else
                    {
                        var wsMeta = metaMap.GetValueOrDefault(matchingWs.Id) ?? new WorkScheduleMeta();
                        var matchSh = shifts.FirstOrDefault(s => s.Id == matchingWs.ShiftId);
                        if (wsMeta.IsSubstitute)
                        {
                            schedNotice = $"🔄 Ca trực thay ({matchSh?.Name}): Miễn giới hạn trễ {attendanceRules.MaxLateMinutes} phút.";
                        }
                        else if (wsMeta.IsLateUnlocked)
                        {
                            schedNotice = $"🔓 Đã được Quản lý mở khóa làm bù ({matchSh?.Name}).";
                        }
                        else if (wsMeta.Status == StaffOperationsUtility.StatusHandedOver)
                        {
                            schedNotice = $"⚠️ Ca trực trước ({matchSh?.Name}) hôm nay đã kết thúc ca. Nếu bạn mở thêm ca lúc {DateTime.Now:HH:mm}, hệ thống sẽ xếp thành Ca Đột Xuất #2 (Ngoài lịch phân ca) & gửi cảnh báo bất thường cho Admin.";
                        }
                        else if (wsMeta.Status == StaffOperationsUtility.StatusAbsent && !attendanceRules.DemoModeBypassTimeLock)
                        {
                            schedNotice = $"⚠️ {matchSh?.Name ?? "Ca trực"} trước đó bị đánh dấu Vắng mặt — nếu mở ca lúc {DateTime.Now:HH:mm}, hệ thống sẽ mở 24/7 dưới dạng Ca Đột Xuất (Ngoài lịch phân ca) & ghi nhận cảnh báo Admin.";
                        }
                        else if (matchSh != null && !attendanceRules.DemoModeBypassTimeLock && !StaffOperationsUtility.IsNowInShiftWindow(DateTime.Now, matchSh) && DateTime.Now > DateTime.Today.Add(matchSh.StartTime).AddMinutes(attendanceRules.MaxLateMinutes))
                        {
                            schedNotice = $"⚠️ Ngoài khung giờ {matchSh.Name} ({matchSh.StartTime:hh\\:mm}–{matchSh.EndTime:hh\\:mm}). Bấm Bắt đầu ca sẽ mở Ca Đột Xuất / Ngoài lịch phân ca & gửi cảnh báo tới Nhật ký Admin.";
                        }
                        else
                        {
                            schedNotice = $"✅ Lịch phân ca hợp lệ hôm nay: {matchSh?.Name} ({matchSh?.StartTime:hh\\:mm}–{matchSh?.EndTime:hh\\:mm}).";
                        }
                    }
                }
            }

            var vm = new PosFullPageViewModel
            {
                Settings = settings,
                Tables = tableCards,
                Areas = areas,
                Customers = sortedOfficialCustomers,
                TierNameById = tiers.ToDictionary(t => t.Id, t => t.Name),
                TierDiscountById = tiers.ToDictionary(t => t.Id, t => t.DiscountRate),
                TierById = tierDict,
                MenuItems = items,
                CategoryNameById = catDict,
                StockByItemId = stockDict,
                PaymentMethods = payMethods,
                ActivePromotions = activePromos,
                PendingReservations = resRows,
                StaffList = allUsersList.Where(u => u.IsActive).OrderBy(u => u.FullName).ToList(),
                Shifts = shifts,
                CurrentShift = curShift,
                TotalTables = tables.Count,
                PlayingTables = tables.Count(t => t.Status == "Đang chơi"),
                AvailableTables = tables.Count(t => t.Status == "Trống"),
                ReservedTables = tables.Count(t => t.Status == "Đã đặt trước"),
                MaintenanceTables = tables.Count(t => t.Status == "Bảo trì"),
                TodayRevenue = isAdminUser ? todayRev : 0m,
                TodayCashRevenue = isAdminUser ? todayCash : 0m,
                TodayQrRevenue = isAdminUser ? todayQr : 0m,
                TodayCardRevenue = isAdminUser ? todayCard : 0m,
                TodayWalletRevenue = isAdminUser ? todayWallet : 0m,
                TimeSlotsJson = JsonSerializer.Serialize(slotConfig),
                TableTypes = types,
                TimeSlots = slots.Select(s => new TimeSlotRowViewModel
                {
                    Id = s.Id,
                    TableTypeId = s.TableTypeId,
                    TableTypeName = typeDict.TryGetValue(s.TableTypeId, out var stType) ? stType.Name : $"Loại #{s.TableTypeId}",
                    SlotStartTime = s.SlotStartTime,
                    SlotEndTime = s.SlotEndTime,
                    SlotPrice = s.SlotPrice
                }).ToList(),
                PromotionsJson = JsonSerializer.Serialize(activePromos.Select(p => new
                {
                    id = p.Id,
                    code = p.Code,
                    name = p.Name,
                    percent = p.DiscountPercent ?? 0m,
                    amount = p.DiscountAmount ?? 0m
                })),
                ReservationAudits = await ReservationLedgerUtility.GetAuditLogsAsync(_context, 25),
                CurrentUserId = curUid,
                CurrentUserDisplayName = curDisplayName,
                RequiresShiftControl = requiresShift,
                IsWaiter = isWaiter,
                CanWaiterOperateTables = !isWaiter || activePosShift != null,
                CanForceCloseShift = canForceClose,
                ActivePosShift = activePosShift,
                IsShiftOwnedByCurrentUser = isShiftOwned,
                CanOperateCashPos = canOperateCash,
                SuggestedOpeningCash = suggestedOpenCash,
                ActiveShiftSummary = activeShiftSummary,
                HandoverPlayingTables = await StaffOperationsUtility.BuildPlayingTableHandoverSnapshotAsync(_context, DateTime.Now),
                AttendanceRules = attendanceRules,
                ScheduleGuardNotice = schedNotice,
                IsScheduleGuardBlocked = schedBlocked
            };

            return View(vm);
        }

        // =========================================================================
        // 1. MỞ BÀN MỚI: POST /Pos/OpenTable
        // =========================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> OpenTable(int billiardTableId, int customerId = 0, string? walkInName = null, string? walkInPhone = null, string? notes = null)
        {
            var waiterCheck = await EnsureWaiterShiftReadyAsync();
            if (!waiterCheck.Ok)
            {
                TempData["ErrorMessage"] = waiterCheck.ErrorMessage;
                return RedirectToAction(nameof(Index));
            }

            var attRules = await StaffOperationsUtility.GetAttendanceRulesAsync(_context);
            if (attRules.LockNewTablesAfterCloseTime && !attRules.DemoModeBypassTimeLock && DateTime.Now.Hour < 6)
            {
                TempData["ErrorMessage"] = "Đã qua giờ đóng cửa (23:59) — hệ thống tạm khóa mở bàn mới! Chỉ cho phép phục vụ và tính tiền các bàn đang chơi.";
                return RedirectToAction(nameof(Index));
            }

            var table = await _context.BilliardTables.FindAsync(billiardTableId);
            if (table == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy bàn được chọn.";
                return RedirectToAction(nameof(Index));
            }
            if (table.Status == "Bảo trì")
            {
                TempData["ErrorMessage"] = $"{table.Name} đang bảo trì, không thể mở bàn.";
                return RedirectToAction(nameof(Index));
            }
            if (await _context.Invoices.AnyAsync(i => i.BilliardTableId == billiardTableId && i.Status == "Đang chơi"))
            {
                TempData["ErrorMessage"] = $"{table.Name} đang có hóa đơn chưa thanh toán!";
                return RedirectToAction(nameof(Index));
            }

            Customer? selectedCustomer = customerId > 0
                ? await _context.Customers.FirstOrDefaultAsync(c => c.Id == customerId)
                : null;

            if (selectedCustomer == null)
            {
                var cleanGuestName = ValidationUtility.CleanText(walkInName);
                if (string.IsNullOrWhiteSpace(cleanGuestName))
                {
                    TempData["ErrorMessage"] = "Vui lòng chọn hội viên hoặc nhập tên khách chơi trước khi mở bàn!";
                    return RedirectToAction(nameof(Index));
                }

                var rawPhone = (walkInPhone ?? "").Trim();
                string storedPhone = "";
                if (!string.IsNullOrWhiteSpace(rawPhone))
                {
                    var normalizedPhone = ValidationUtility.NormalizePhone(rawPhone);
                    if (!ValidationUtility.IsValidPhone(normalizedPhone))
                    {
                        TempData["ErrorMessage"] = "Số điện thoại khách (nếu nhập) phải gồm 10-11 chữ số hợp lệ bắt đầu bằng 0.";
                        return RedirectToAction(nameof(Index));
                    }
                    storedPhone = normalizedPhone;
                }

                var zeroTierId = await _context.MembershipTiers
                    .OrderBy(t => t.DiscountRate)
                    .ThenBy(t => t.MinPoints)
                    .Select(t => t.Id)
                    .FirstOrDefaultAsync();
                if (zeroTierId <= 0) zeroTierId = 1;

                if (!string.IsNullOrWhiteSpace(storedPhone))
                {
                    var phoneMatches = await _context.Customers
                        .Where(c => c.PhoneNumber == storedPhone && !c.Code.StartsWith("KT_") && c.Code != CustomerCodeUtility.SystemWalkInCode)
                        .ToListAsync();
                    selectedCustomer = phoneMatches.FirstOrDefault(c => !CustomerCodeUtility.IsWalkInCode(c.Code))
                                       ?? phoneMatches.FirstOrDefault();
                }

                selectedCustomer ??= await _context.Customers.FirstOrDefaultAsync(c =>
                    (c.Code.StartsWith("KHL_") || c.Code.StartsWith("KL_"))
                    && c.FullName == cleanGuestName
                    && c.PhoneNumber == storedPhone);

                if (selectedCustomer == null)
                {
                    string walkInCode = await CustomerCodeUtility.GenerateNextWalkInCodeAsync(_context);
                    selectedCustomer = new Customer
                    {
                        MembershipTierId = zeroTierId,
                        Code = walkInCode,
                        FullName = ValidationUtility.Truncate(cleanGuestName, 95),
                        PhoneNumber = storedPhone,
                        AccumulatedPoints = 0,
                        AccountBalance = 0m,
                        CreatedAt = DateTime.Now
                    };
                    _context.Customers.Add(selectedCustomer);
                    await _context.SaveChangesAsync();
                }
            }

            string invCode = await GenerateNextInvoiceCodeAsync();
            var invoice = new Invoice
            {
                BilliardTableId = table.Id,
                UserId = GetCurrentUserId(),
                CustomerId = selectedCustomer.Id,
                InvoiceCode = invCode,
                StartTime = DateTime.Now,
                EndTime = null,
                TableAmount = 0m,
                ServiceAmount = 0m,
                DiscountAmount = 0m,
                TotalPayment = 0m,
                Status = "Đang chơi"
            };
            _context.Invoices.Add(invoice);
            table.Status = "Đang chơi";
            await _context.SaveChangesAsync();

            var openerName = await _context.Users.AsNoTracking()
                .Where(u => u.Id == invoice.UserId)
                .Select(u => u.FullName)
                .FirstOrDefaultAsync() ?? User.Identity?.Name ?? $"NV #{invoice.UserId}";
            await StaffOperationsUtility.RecordInvoiceOpenedAsync(_context, invoice.Id, invoice.UserId, openerName, invoice.StartTime);

            AddLog("OPEN_TABLE", "Invoices", invoice.Id,
                ValidationUtility.Truncate($"POS Mở {table.Name} - Khách: {selectedCustomer.FullName} (HĐ {invCode}){(string.IsNullOrWhiteSpace(notes) ? "" : " - " + notes)}", 250));
            await _context.SaveChangesAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_UPDATED", title = "Mở bàn POS", message = $"Đã mở {table.Name} cho {selectedCustomer.FullName} ({invCode})." });
            TempData["SuccessMessage"] = $"Đã mở {table.Name} cho khách \"{selectedCustomer.FullName}\" (Bill {invCode}).";
            return RedirectToAction(nameof(Index));
        }

        // =========================================================================
        // 2. ĐẶT BÀN THỦ CÔNG (HOTLINE / TIN NHẮN) & XÁC NHẬN / CHECK-IN / HỦY ĐẶT BÀN
        // =========================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReserveTable(
            int billiardTableId,
            int customerId = 0,
            string? guestName = null,
            string? guestPhone = null,
            DateTime? arrivalTime = null,
            int guestCount = 2,
            decimal deposit = 0m,
            string depositMethod = "none",
            string? bookingSource = null,
            string? notes = null)
        {
            var cashPerm = await EnsureCanCheckoutOrManageMoneyAsync();
            if (!cashPerm.Ok)
            {
                TempData["ErrorMessage"] = cashPerm.ErrorMessage;
                return RedirectToAction(nameof(Index));
            }

            var table = await _context.BilliardTables.FindAsync(billiardTableId);
            if (table == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy bàn cần đặt trước.";
                return RedirectToAction(nameof(Index));
            }
            if (table.Status == "Bảo trì" || table.Status == "Đang chơi"
                || await _context.Invoices.AnyAsync(i => i.BilliardTableId == billiardTableId && i.Status == "Đang chơi"))
            {
                TempData["ErrorMessage"] = $"{table.Name} hiện đang bận hoặc bảo trì, không thể đặt giữ chỗ.";
                return RedirectToAction(nameof(Index));
            }
            if (table.Status == "Đã đặt trước" || await _context.Reservations.AnyAsync(r =>
                r.BilliardTableId == billiardTableId && (r.Status == "Chờ xác nhận" || r.Status == "Đã xác nhận" || r.Status == "Đã đặt cọc")))
            {
                TempData["ErrorMessage"] = $"{table.Name} đang có lịch đặt trước chờ check-in.";
                return RedirectToAction(nameof(Index));
            }

            Customer? customer = customerId > 0
                ? await _context.Customers.FirstOrDefaultAsync(c => c.Id == customerId)
                : null;

            if (customer == null)
            {
                var cleanName = ValidationUtility.CleanText(guestName);
                var cleanPhone = ValidationUtility.NormalizePhone(guestPhone);
                if (string.IsNullOrWhiteSpace(cleanName) || !ValidationUtility.IsValidPhone(cleanPhone))
                {
                    TempData["ErrorMessage"] = "Vui lòng nhập đầy đủ Tên khách và Số điện thoại Việt Nam hợp lệ (10-11 số, bắt đầu bằng 0) khi đặt bàn trước!";
                    return RedirectToAction(nameof(Index));
                }

                var phoneMatches = await _context.Customers
                    .Where(c => c.PhoneNumber == cleanPhone)
                    .ToListAsync();
                customer = phoneMatches.FirstOrDefault(c => !TournamentUtility.IsMasterCustomerCode(c.Code));

                if (customer == null)
                {
                    var zeroTierId = await _context.MembershipTiers
                        .OrderBy(t => t.DiscountRate)
                        .ThenBy(t => t.MinPoints)
                        .Select(t => t.Id)
                        .FirstOrDefaultAsync();
                    if (zeroTierId <= 0) zeroTierId = 1;

                    string walkInCode = await CustomerCodeUtility.GenerateNextWalkInCodeAsync(_context);
                    customer = new Customer
                    {
                        MembershipTierId = zeroTierId,
                        Code = walkInCode,
                        FullName = ValidationUtility.Truncate(cleanName, 95),
                        PhoneNumber = cleanPhone,
                        AccumulatedPoints = 0,
                        AccountBalance = 0m,
                        CreatedAt = DateTime.Now
                    };
                    _context.Customers.Add(customer);
                    await _context.SaveChangesAsync();
                }
            }

            var targetTime = arrivalTime.HasValue && arrivalTime.Value > DateTime.Now.AddMinutes(-15)
                ? arrivalTime.Value
                : DateTime.Now.AddMinutes(30);

            bool hasCollectedDeposit = deposit > 0m && !string.Equals(depositMethod, "none", StringComparison.OrdinalIgnoreCase);
            bool isCashDeposit = hasCollectedDeposit && !string.Equals(depositMethod, "qr", StringComparison.OrdinalIgnoreCase);
            if (isCashDeposit && (User.IsInRole("Admin") || User.IsInRole("Manager") || User.IsInRole("Cashier")))
            {
                int uidChk = GetCurrentUserId();
                var openShift = await StaffOperationsUtility.GetOpenPosShiftAsync(_context);
                if (openShift == null)
                {
                    TempData["ErrorMessage"] = "Chưa có ca POS nào được mở! Vui lòng Mở ca trước khi thu tiền mặt cọc tại quầy.";
                    return RedirectToAction(nameof(Index));
                }
                if (openShift.UserId != uidChk)
                {
                    TempData["ErrorMessage"] = $"Két tiền mặt hiện do [{openShift.StaffName}] nắm giữ. Bạn không thể thu tiền mặt vào két ca của người khác (hãy chọn Chưa cọc hoặc Cọc VietQR)!";
                    return RedirectToAction(nameof(Index));
                }
            }
            string srcLabel = string.IsNullOrWhiteSpace(bookingSource) ? "Hotline / Quầy" : bookingSource.Trim();

            var res = new Reservation
            {
                CustomerId = customer.Id,
                BilliardTableId = table.Id,
                ArrivalTime = targetTime,
                GuestCount = Math.Clamp(guestCount, 1, 20),
                Deposit = 0m,
                Status = "Đã xác nhận"
            };
            _context.Reservations.Add(res);
            table.Status = "Đã đặt trước";
            await _context.SaveChangesAsync();

            await ReservationLedgerUtility.UpsertMetaAsync(_context, new ReservationMetaItem
            {
                ReservationId = res.Id,
                CreatedAt = DateTime.Now,
                DepositRequired = ReservationLedgerUtility.IsPeakDepositRequired(targetTime),
                RequiredDepositAmount = deposit > 0 ? deposit : ReservationLedgerUtility.StandardDepositAmount,
                DepositVerified = false,
                VerifiedDepositAmount = 0m,
                BookingSource = srcLabel,
                Notes = ValidationUtility.Truncate(notes, 200)
            });

            if (hasCollectedDeposit)
            {
                string mLabel = string.Equals(depositMethod, "qr", StringComparison.OrdinalIgnoreCase)
                    ? "VietQR quầy"
                    : "Tiền mặt quầy";
                int uid = GetCurrentUserId();
                var curUsr = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid);
                string staffName = StaffOperationsUtility.StripRoleSuffix(curUsr?.FullName ?? User.Identity?.Name ?? "Thu ngân");
                await ReservationLedgerUtility.VerifyAndRecordDepositAsync(
                    _context, res.Id, deposit, mLabel, staffName, uid, null, addShiftCashInIfCash: true);
            }

            AddLog("MANUAL_BOOKING", "Reservations", res.Id,
                ValidationUtility.Truncate($"Đặt bàn thủ công ({srcLabel}): {table.Name} cho {customer.FullName} ({customer.PhoneNumber}) lúc {targetTime:HH:mm dd/MM}{(hasCollectedDeposit ? $" • Cọc thật {deposit:N0}đ" : " • Chưa cọc")}", 250));
            await _context.SaveChangesAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new
            {
                eventType = "TABLE_UPDATED",
                title = "Đặt bàn trước (POS)",
                message = $"{table.Name} đã giữ chỗ ({srcLabel}) cho {customer.FullName} lúc {targetTime:HH:mm} ({(hasCollectedDeposit ? $"Đã cọc {deposit:N0}đ" : "Chưa cọc")})."
            });
            TempData["SuccessMessage"] = $"Đã giữ chỗ {table.Name} ({srcLabel}) cho \"{customer.FullName}\" lúc {targetTime:HH:mm dd/MM} ({(hasCollectedDeposit ? $"Đã thu cọc {deposit:N0}đ" : "Chưa cọc")})!";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmReservation(int reservationId)
        {
            var moneyCheck = await EnsureCanCheckoutOrManageMoneyAsync();
            if (!moneyCheck.Ok)
            {
                TempData["ErrorMessage"] = moneyCheck.ErrorMessage;
                return RedirectToAction(nameof(Index));
            }
            var res = await _context.Reservations.FindAsync(reservationId);
            if (res == null) return RedirectToAction(nameof(Index));

            var meta = await ReservationLedgerUtility.GetMetaAsync(_context, res.Id);
            bool hasDep = ReservationLedgerUtility.HasVerifiedDeposit(res, meta);
            res.Status = hasDep ? "Đã đặt cọc" : "Đã xác nhận";
            var tbl = await _context.BilliardTables.FindAsync(res.BilliardTableId);
            if (tbl != null && tbl.Status == "Trống") tbl.Status = "Đã đặt trước";

            AddLog("CONFIRM_BOOKING", "Reservations", res.Id, $"Xác nhận đơn đặt bàn #{res.Id} ({tbl?.Name})");
            await _context.SaveChangesAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_UPDATED", title = "Xác nhận đặt bàn", message = $"Đơn #{res.Id} đã được xác nhận." });
            TempData["SuccessMessage"] = $"Đã xác nhận lịch đặt bàn #{res.Id} ({tbl?.Name}).";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> VerifyReservationDeposit(int reservationId, decimal amount = 50000m, string paymentMethod = "VietQR quầy", string? txnRef = null)
        {
            var cashPerm = await EnsureCanCheckoutOrManageMoneyAsync();
            if (!cashPerm.Ok)
            {
                TempData["ErrorMessage"] = cashPerm.ErrorMessage;
                return RedirectToAction(nameof(Index));
            }

            int uid = GetCurrentUserId();
            string safeMethod = string.IsNullOrWhiteSpace(paymentMethod) ? "VietQR quầy" : paymentMethod.Trim();
            bool isCashMethod = safeMethod.Contains("Tiền mặt", StringComparison.OrdinalIgnoreCase);
            if (isCashMethod && (User.IsInRole("Admin") || User.IsInRole("Manager") || User.IsInRole("Cashier")))
            {
                var openShift = await StaffOperationsUtility.GetOpenPosShiftAsync(_context);
                if (openShift == null)
                {
                    TempData["ErrorMessage"] = "Vui lòng Mở ca POS trước khi xác nhận thu cọc tiền mặt tại quầy!";
                    return RedirectToAction(nameof(Index));
                }
                if (openShift.UserId != uid)
                {
                    TempData["ErrorMessage"] = $"Két tiền mặt hiện đang do [{openShift.StaffName}] nắm giữ. Chỉ người giữ két mới được thu cọc tiền mặt (hoặc dùng VietQR chuyển khoản)!";
                    return RedirectToAction(nameof(Index));
                }
            }
            var usr = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid);
            string staffName = StaffOperationsUtility.StripRoleSuffix(usr?.FullName ?? User.Identity?.Name ?? "Thu ngân");

            var outcome = await ReservationLedgerUtility.VerifyAndRecordDepositAsync(
                _context,
                reservationId,
                amount > 0 ? amount : ReservationLedgerUtility.StandardDepositAmount,
                safeMethod,
                staffName,
                uid,
                txnRef,
                addShiftCashInIfCash: true);

            TempData[outcome.ok ? "SuccessMessage" : "ErrorMessage"] = outcome.msg;
            if (outcome.ok)
            {
                await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new
                {
                    eventType = "RESERVATION_DEPOSITED",
                    title = "Xác nhận tiền cọc thật!",
                    message = outcome.msg
                });
            }
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CheckInReservation(int reservationId)
        {
            var waiterCheck = await EnsureWaiterShiftReadyAsync();
            if (!waiterCheck.Ok)
            {
                TempData["ErrorMessage"] = waiterCheck.ErrorMessage;
                return RedirectToAction(nameof(Index));
            }

            var res = await _context.Reservations.FindAsync(reservationId);
            if (res == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy phiếu đặt bàn.";
                return RedirectToAction(nameof(Index));
            }
            if (string.Equals(res.Status, "Chờ cọc", StringComparison.OrdinalIgnoreCase))
            {
                TempData["ErrorMessage"] = $"Đơn #{res.Id} đang Chờ chuyển khoản cọc (chưa có tiền vào). Vui lòng xác nhận nhận tiền cọc hoặc chuyển sang giữ chỗ trước khi Check-in!";
                return RedirectToAction(nameof(Index));
            }
            var allowedCheckInStatuses = new[] { "Chờ xác nhận", "Đã xác nhận", "Đã đặt cọc" };
            if (!allowedCheckInStatuses.Any(s => string.Equals(res.Status, s, StringComparison.OrdinalIgnoreCase)))
            {
                TempData["ErrorMessage"] = $"Đơn #{res.Id} đang ở trạng thái '{res.Status}', không thể Check-in trùng!";
                return RedirectToAction(nameof(Index));
            }

            var table = await _context.BilliardTables.FindAsync(res.BilliardTableId);
            if (table == null)
            {
                TempData["ErrorMessage"] = "Bàn đặt không tồn tại.";
                return RedirectToAction(nameof(Index));
            }

            // Nếu bàn cũ đang có người chơi thì tự động tìm bàn trống cùng loại hoặc thông báo rõ
            if (table.Status == "Đang chơi" || await _context.Invoices.AnyAsync(i => i.BilliardTableId == table.Id && i.Status == "Đang chơi"))
            {
                var altTable = await _context.BilliardTables
                    .Where(t => t.TableTypeId == table.TableTypeId && t.Status == "Trống")
                    .FirstOrDefaultAsync();
                if (altTable == null)
                {
                    TempData["ErrorMessage"] = $"{table.Name} đang có khách chơi và không còn bàn trống cùng loại. Vui lòng đổi/chuyển bàn cho khách đang chơi hoặc thanh toán trước!";
                    return RedirectToAction(nameof(Index));
                }
                table = altTable;
                res.BilliardTableId = altTable.Id;
            }

            var meta = await ReservationLedgerUtility.GetMetaAsync(_context, res.Id);
            decimal verifiedDeposit = ReservationLedgerUtility.GetVerifiedDepositAmount(res, meta);

            string invCode = await GenerateNextInvoiceCodeAsync();
            var invoice = new Invoice
            {
                BilliardTableId = table.Id,
                UserId = GetCurrentUserId(),
                CustomerId = res.CustomerId,
                InvoiceCode = invCode,
                StartTime = DateTime.Now,
                TableAmount = 0m,
                ServiceAmount = 0m,
                DiscountAmount = verifiedDeposit,
                TotalPayment = 0m,
                Status = "Đang chơi"
            };
            _context.Invoices.Add(invoice);
            res.Status = "Đã nhận bàn";
            table.Status = "Đang chơi";
            await _context.SaveChangesAsync();

            var openerName = await _context.Users.AsNoTracking()
                .Where(u => u.Id == invoice.UserId)
                .Select(u => u.FullName)
                .FirstOrDefaultAsync() ?? User.Identity?.Name ?? $"NV #{invoice.UserId}";
            await StaffOperationsUtility.RecordInvoiceOpenedAsync(_context, invoice.Id, invoice.UserId, openerName, invoice.StartTime);

            var metaMap = await ReservationLedgerUtility.GetMetaMapAsync(_context);
            if (!metaMap.TryGetValue(res.Id, out var linkedMeta))
            {
                linkedMeta = new ReservationMetaItem
                {
                    ReservationId = res.Id,
                    DepositVerified = verifiedDeposit > 0m,
                    VerifiedDepositAmount = verifiedDeposit,
                    DepositMethod = verifiedDeposit > 0m ? "VietQR" : ""
                };
            }
            linkedMeta.LinkedInvoiceId = invoice.Id;
            metaMap[res.Id] = linkedMeta;
            await ReservationLedgerUtility.SaveMetaMapAsync(_context, metaMap);

            AddLog("CHECKIN_BOOKING", "Reservations", res.Id, $"Check-in đơn đặt #{res.Id} -> Mở {table.Name} (Bill {invCode}, Cọc xác thực {verifiedDeposit:N0}đ)");
            await _context.SaveChangesAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_UPDATED", title = "Khách đặt đã Check-in", message = $"Đã check-in đơn #{res.Id} vào {table.Name}." });
            TempData["SuccessMessage"] = $"Đã check-in khách đặt bàn vào {table.Name} (Bill {invCode}{(verifiedDeposit > 0 ? $", trừ cọc {verifiedDeposit:N0}đ khi thanh toán" : "")})!";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelReservation(
            int reservationId,
            string mode = "forfeit",
            string? reason = null,
            DateTime? newArrivalTime = null,
            string refundMethod = "cash")
        {
            var cashPerm = await EnsureCanCheckoutOrManageMoneyAsync();
            if (!cashPerm.Ok)
            {
                TempData["ErrorMessage"] = cashPerm.ErrorMessage;
                return RedirectToAction(nameof(Index));
            }

            int uid = GetCurrentUserId();
            if (string.Equals(mode, "refund", StringComparison.OrdinalIgnoreCase)
                && string.Equals(refundMethod, "cash", StringComparison.OrdinalIgnoreCase)
                && (User.IsInRole("Admin") || User.IsInRole("Manager") || User.IsInRole("Cashier")))
            {
                var openShift = await StaffOperationsUtility.GetOpenPosShiftAsync(_context);
                if (openShift != null && openShift.UserId != uid)
                {
                    var resChk = await _context.Reservations.AsNoTracking().FirstOrDefaultAsync(r => r.Id == reservationId);
                    var metaChk = resChk != null ? await ReservationLedgerUtility.GetMetaAsync(_context, resChk.Id) : null;
                    if (resChk != null && ReservationLedgerUtility.GetVerifiedDepositAmount(resChk, metaChk) > 0m)
                    {
                        TempData["ErrorMessage"] = $"Két tiền mặt hiện đang do [{openShift.StaffName}] nắm giữ. Vui lòng chọn hoàn chuyển khoản hoặc nhờ thu ngân ca trực chi hoàn cọc!";
                        return RedirectToAction(nameof(Index));
                    }
                }
            }
            var usr = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid);
            string staffName = StaffOperationsUtility.StripRoleSuffix(usr?.FullName ?? User.Identity?.Name ?? "Thu ngân");

            var outcome = await ReservationLedgerUtility.ExecuteCancelOrForfeitAsync(
                _context,
                reservationId,
                mode,
                staffName,
                uid,
                reason,
                newArrivalTime,
                refundMethod);

            if (outcome.ok)
            {
                await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_UPDATED", title = "Cập nhật lịch đặt bàn", message = outcome.msg });
            }
            TempData[outcome.ok ? "SuccessMessage" : "ErrorMessage"] = outcome.msg;
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ProcessOverdueNow()
        {
            int cancelled = await ReservationLedgerUtility.ProcessOverdueReservationsAsync(_context, "Bộ đếm quá giờ POS");
            if (cancelled > 0)
            {
                await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new
                {
                    eventType = "TABLE_UPDATED",
                    title = "Tự động hủy lịch quá giờ",
                    message = $"Hệ thống đã tự động xử lý {cancelled} lịch đặt bàn quá thời hạn giữ chỗ (15p/20p)."
                });
            }
            return Json(new { ok = true, cancelled });
        }

        // =========================================================================
        // 3. GỌI MÓN F&B / PHỤ KIỆN VÀO BÀN: POST /Pos/AddOrderItem
        // =========================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddOrderItem(int invoiceId, int serviceItemId, int quantity = 1)
        {
            var waiterCheck = await EnsureWaiterShiftReadyAsync();
            if (!waiterCheck.Ok)
            {
                TempData["ErrorMessage"] = waiterCheck.ErrorMessage;
                return RedirectToAction(nameof(Index));
            }

            if (quantity <= 0)
            {
                TempData["ErrorMessage"] = "Số lượng gọi món phải lớn hơn 0.";
                return RedirectToAction(nameof(Index));
            }

            var invoice = await _context.Invoices.FindAsync(invoiceId);
            var item = await _context.ServiceItems.FindAsync(serviceItemId);
            if (invoice == null || invoice.Status != "Đang chơi" || item == null)
            {
                TempData["ErrorMessage"] = "Hóa đơn bàn không hợp lệ hoặc món không tồn tại.";
                return RedirectToAction(nameof(Index));
            }
            if (!item.IsActive)
            {
                TempData["ErrorMessage"] = $"Món '{item.Name}' hiện đang tạm ngưng bán.";
                return RedirectToAction(nameof(Index));
            }

            var invStock = await _context.Inventories.FirstOrDefaultAsync(i => i.ServiceItemId == serviceItemId);
            if (invStock != null && invStock.StockQuantity < quantity)
            {
                TempData["ErrorMessage"] = $"Món '{item.Name}' chỉ còn tồn {invStock.StockQuantity} {item.Unit}, không đủ số lượng {quantity}.";
                return RedirectToAction(nameof(Index));
            }

            var existingLine = await _context.InvoiceDetails
                .FirstOrDefaultAsync(d => d.InvoiceId == invoiceId && d.ServiceItemId == serviceItemId);
            if (existingLine != null)
            {
                existingLine.Quantity += quantity;
                existingLine.UnitPrice = item.UnitPrice;
                existingLine.TotalAmount = existingLine.Quantity * item.UnitPrice;
            }
            else
            {
                _context.InvoiceDetails.Add(new InvoiceDetail
                {
                    InvoiceId = invoiceId,
                    ServiceItemId = serviceItemId,
                    Quantity = quantity,
                    UnitPrice = item.UnitPrice,
                    TotalAmount = item.UnitPrice * quantity
                });
            }

            if (invStock != null)
            {
                invStock.StockQuantity = Math.Max(0, invStock.StockQuantity - quantity);
            }

            await _context.SaveChangesAsync();
            invoice.ServiceAmount = await _context.InvoiceDetails.Where(d => d.InvoiceId == invoiceId).SumAsync(d => (decimal?)d.TotalAmount) ?? 0m;
            invoice.TotalPayment = Math.Max(0m, invoice.TableAmount + invoice.ServiceAmount - invoice.DiscountAmount);

            var tbl = await _context.BilliardTables.FindAsync(invoice.BilliardTableId);
            AddLog("POS_ORDER", "Invoices", invoice.Id, $"Gọi +{quantity} {item.Unit} '{item.Name}' cho {tbl?.Name} ({invoice.InvoiceCode})");
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Đã thêm {quantity} {item.Unit} '{item.Name}' vào {tbl?.Name} ({invoice.InvoiceCode}). Tồn kho đã tự động trừ!";
            return RedirectToAction(nameof(Index));
        }

        // =========================================================================
        // 4. CHUYỂN BÀN / ĐỔI BÀN: POST /Pos/TransferTable (GHI THẬT VÀO TableTransfers!)
        // =========================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TransferTable(int invoiceId, int toTableId, string? notes = null)
        {
            var waiterCheck = await EnsureWaiterShiftReadyAsync();
            if (!waiterCheck.Ok)
            {
                TempData["ErrorMessage"] = waiterCheck.ErrorMessage;
                return RedirectToAction(nameof(Index));
            }

            var invoice = await _context.Invoices.FindAsync(invoiceId);
            var toTable = await _context.BilliardTables.FindAsync(toTableId);
            if (invoice == null || invoice.Status != "Đang chơi" || toTable == null)
            {
                TempData["ErrorMessage"] = "Không thể chuyển bàn: hóa đơn hoặc bàn đích không hợp lệ.";
                return RedirectToAction(nameof(Index));
            }
            if (toTable.Status != "Trống" || await _context.Invoices.AnyAsync(i => i.BilliardTableId == toTableId && i.Status == "Đang chơi"))
            {
                TempData["ErrorMessage"] = $"Bàn đích {toTable.Name} hiện không trống!";
                return RedirectToAction(nameof(Index));
            }

            var fromTable = await _context.BilliardTables.FindAsync(invoice.BilliardTableId);
            var settings = BidaPricingUtility.GetSettings(_context);
            var now = DateTime.Now;

            await using var tx = await _context.Database.BeginTransactionAsync();

            if (fromTable != null)
            {
                var fromSlots = await _context.TimeSlotPrices.AsNoTracking()
                    .Where(s => s.TableTypeId == fromTable.TableTypeId)
                    .OrderBy(s => s.Id)
                    .ToListAsync();
                var fromType = await _context.TableTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == fromTable.TableTypeId);

                decimal oldSegmentFee = BidaPricingUtility.CalculateTableFee(
                    invoice.StartTime, now, fromSlots, fromType?.BasePrice ?? 59000m,
                    settings.RoundingMinutes, settings.WeekendSurchargePercent);

                invoice.TableAmount += oldSegmentFee;
                fromTable.Status = "Trống";
            }

            int oldTableId = invoice.BilliardTableId;
            invoice.BilliardTableId = toTable.Id;
            invoice.StartTime = now;
            toTable.Status = "Đang chơi";

            var transferNote = string.IsNullOrWhiteSpace(notes)
                ? $"Chuyển từ {fromTable?.Name} sang {toTable.Name} (tiền giờ bàn cũ bảo lưu: {invoice.TableAmount:N0}đ)"
                : notes.Trim();

            _context.TableTransfers.Add(new TableTransfer
            {
                InvoiceId = invoice.Id,
                FromTableId = oldTableId,
                ToTableId = toTable.Id,
                TransferTime = now,
                Notes = ValidationUtility.Truncate(transferNote, 255)
            });

            AddLog("TRANSFER_TABLE", "TableTransfers", invoice.Id,
                ValidationUtility.Truncate($"Chuyển {invoice.InvoiceCode}: {fromTable?.Name} -> {toTable.Name}", 250));
            await _context.SaveChangesAsync();
            await BidaPricingUtility.SyncTableStatusesAsync(_context);
            await tx.CommitAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_UPDATED", title = "Chuyển bàn POS", message = $"{fromTable?.Name} đã chuyển sang {toTable.Name}." });
            TempData["SuccessMessage"] = $"Đã chuyển hóa đơn {invoice.InvoiceCode} từ {fromTable?.Name} sang {toTable.Name} và lưu lịch sử TableTransfers!";
            return RedirectToAction(nameof(Index));
        }

        // =========================================================================
        // 5. GỘP BÀN / GHÉP HÓA ĐƠN: POST /Pos/MergeInvoices
        // =========================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MergeInvoices(int sourceInvoiceId, int targetInvoiceId, string? notes = null)
        {
            var cashPerm = await EnsureCanCheckoutOrManageMoneyAsync();
            if (!cashPerm.Ok)
            {
                TempData["ErrorMessage"] = cashPerm.ErrorMessage;
                return RedirectToAction(nameof(Index));
            }

            if (sourceInvoiceId == targetInvoiceId)
            {
                TempData["ErrorMessage"] = "Vui lòng chọn 2 bàn khác nhau để gộp hóa đơn.";
                return RedirectToAction(nameof(Index));
            }

            var srcInv = await _context.Invoices.FindAsync(sourceInvoiceId);
            var dstInv = await _context.Invoices.FindAsync(targetInvoiceId);
            if (srcInv == null || dstInv == null || srcInv.Status != "Đang chơi" || dstInv.Status != "Đang chơi")
            {
                TempData["ErrorMessage"] = "Cả 2 bàn gộp phải đang ở trạng thái mở hóa đơn.";
                return RedirectToAction(nameof(Index));
            }

            var srcTable = await _context.BilliardTables.FindAsync(srcInv.BilliardTableId);
            var dstTable = await _context.BilliardTables.FindAsync(dstInv.BilliardTableId);
            var settings = BidaPricingUtility.GetSettings(_context);
            var now = DateTime.Now;

            await using var tx = await _context.Database.BeginTransactionAsync();

            decimal srcRunningFee = srcInv.TableAmount;
            if (srcTable != null)
            {
                var srcSlots = await _context.TimeSlotPrices.AsNoTracking().Where(s => s.TableTypeId == srcTable.TableTypeId).OrderBy(s => s.Id).ToListAsync();
                var srcType = await _context.TableTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == srcTable.TableTypeId);
                srcRunningFee += BidaPricingUtility.CalculateTableFee(srcInv.StartTime, now, srcSlots, srcType?.BasePrice ?? 59000m, settings.RoundingMinutes, settings.WeekendSurchargePercent);
                srcTable.Status = "Trống";
            }

            dstInv.TableAmount += srcRunningFee;
            dstInv.DiscountAmount += srcInv.DiscountAmount;

            var srcLines = await _context.InvoiceDetails.Where(d => d.InvoiceId == srcInv.Id).ToListAsync();
            var dstLines = await _context.InvoiceDetails.Where(d => d.InvoiceId == dstInv.Id).ToListAsync();
            foreach (var sl in srcLines)
            {
                var match = dstLines.FirstOrDefault(x => x.ServiceItemId == sl.ServiceItemId);
                if (match != null)
                {
                    match.Quantity += sl.Quantity;
                    match.TotalAmount = match.Quantity * match.UnitPrice;
                    _context.InvoiceDetails.Remove(sl);
                }
                else
                {
                    sl.InvoiceId = dstInv.Id;
                }
            }

            srcInv.TableAmount = 0m;
            srcInv.ServiceAmount = 0m;
            srcInv.DiscountAmount = 0m;
            srcInv.TotalPayment = 0m;
            srcInv.EndTime = now;
            srcInv.Status = "Đã hủy";

            await _context.SaveChangesAsync();

            dstInv.ServiceAmount = await _context.InvoiceDetails.Where(d => d.InvoiceId == dstInv.Id).SumAsync(d => (decimal?)d.TotalAmount) ?? 0m;
            dstInv.TotalPayment = Math.Max(0m, dstInv.TableAmount + dstInv.ServiceAmount - dstInv.DiscountAmount);

            _context.TableTransfers.Add(new TableTransfer
            {
                InvoiceId = dstInv.Id,
                FromTableId = srcInv.BilliardTableId,
                ToTableId = dstInv.BilliardTableId,
                TransferTime = now,
                Notes = ValidationUtility.Truncate($"Gộp hóa đơn {srcInv.InvoiceCode} ({srcTable?.Name}) vào {dstInv.InvoiceCode} ({dstTable?.Name}). {notes}", 255)
            });

            AddLog("MERGE_INVOICES", "Invoices", dstInv.Id, $"Gộp {srcInv.InvoiceCode} ({srcTable?.Name}) sang {dstInv.InvoiceCode} ({dstTable?.Name})");
            await _context.SaveChangesAsync();
            await ReservationLedgerUtility.RelinkInvoiceMetaAsync(_context, srcInv.Id, dstInv.Id);
            await BidaPricingUtility.SyncTableStatusesAsync(_context);
            await tx.CommitAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_UPDATED", title = "Gộp bàn POS", message = $"Đã gộp {srcTable?.Name} vào {dstTable?.Name}." });
            TempData["SuccessMessage"] = $"Đã gộp tiền giờ & món từ {srcTable?.Name} ({srcInv.InvoiceCode}) sang {dstTable?.Name} ({dstInv.InvoiceCode})!";
            return RedirectToAction(nameof(Index));
        }

        // =========================================================================
        // 6. THANH TOÁN POS: POST /Pos/Checkout (ĐỒNG BỘ KHUYẾN MÃI + VIP + TÍCH ĐIỂM + BÁO CÁO)
        // =========================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Checkout(
            int invoiceId,
            int paymentMethodId,
            int? promotionId = null,
            decimal manualDiscount = 0m,
            decimal? overrideTableAmount = null)
        {
            var cashPerm = await EnsureCanCheckoutOrManageMoneyAsync();
            if (!cashPerm.Ok)
            {
                TempData["ErrorMessage"] = cashPerm.ErrorMessage;
                return RedirectToAction(nameof(Index));
            }

            var invoice = await _context.Invoices.FindAsync(invoiceId);
            if (invoice == null || invoice.Status != "Đang chơi")
            {
                TempData["ErrorMessage"] = "Hóa đơn bàn không còn ở trạng thái đang chơi.";
                return RedirectToAction(nameof(Index));
            }

            bool requiresShift = User.IsInRole("Admin") || User.IsInRole("Manager") || User.IsInRole("Cashier");
            int curUid = GetCurrentUserId();
            PosShiftSessionItem? activePosShift = null;
            if (requiresShift)
            {
                var shiftCheck = await StaffOperationsUtility.ValidateCounterShiftAsync(_context, curUid);
                if (!shiftCheck.Ok)
                {
                    TempData["ErrorMessage"] = shiftCheck.ErrorMessage;
                    return RedirectToAction(nameof(Index));
                }
                activePosShift = shiftCheck.OpenShift;
            }
            else
            {
                activePosShift = await StaffOperationsUtility.GetOpenPosShiftAsync(_context);
            }

            var table = await _context.BilliardTables.FindAsync(invoice.BilliardTableId);
            var settings = BidaPricingUtility.GetSettings(_context);
            var now = DateTime.Now;

            decimal computedTableFee = invoice.TableAmount;
            if (table != null)
            {
                var slots = await _context.TimeSlotPrices.AsNoTracking().Where(s => s.TableTypeId == table.TableTypeId).OrderBy(s => s.Id).ToListAsync();
                var tt = await _context.TableTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == table.TableTypeId);
                computedTableFee += BidaPricingUtility.CalculateTableFee(
                    invoice.StartTime, now, slots, tt?.BasePrice ?? 59000m,
                    settings.RoundingMinutes, settings.WeekendSurchargePercent);
            }

            bool canOverrideTableFee = User.IsInRole("Admin") || User.IsInRole("Manager");
            decimal finalTableAmt = computedTableFee;
            if (overrideTableAmount.HasValue && overrideTableAmount.Value >= 0 && overrideTableAmount.Value != computedTableFee)
            {
                if (!canOverrideTableFee)
                {
                    TempData["ErrorMessage"] = "Chỉ Admin hoặc Manager mới được phép điều chỉnh tiền giờ bàn thủ công.";
                    return RedirectToAction(nameof(Index), new { tableId = invoice.BilliardTableId });
                }
                finalTableAmt = overrideTableAmount.Value;
                AddLog("OVERRIDE_TABLE_FEE", "Invoices", invoice.Id,
                    $"Điều chỉnh tiền giờ {invoice.InvoiceCode}: {computedTableFee:N0}đ → {finalTableAmt:N0}đ");
            }

            decimal svcAmt = await _context.InvoiceDetails
                .Where(d => d.InvoiceId == invoice.Id)
                .SumAsync(d => (decimal?)d.TotalAmount) ?? 0m;

            // Tính ưu đãi VIP + Khuyến mãi + Tiền cọc (KHÔNG áp dụng giảm giá VIP / cộng điểm cho Khách vãng lai)
            var cust = await _context.Customers.FindAsync(invoice.CustomerId);
            var tiers = await _context.MembershipTiers.OrderBy(t => t.MinPoints).ToListAsync();
            bool isWalkIn = TournamentUtility.IsWalkInCustomer(cust);
            var tier = (!isWalkIn && cust != null) ? tiers.FirstOrDefault(t => t.Id == cust.MembershipTierId) : null;

            decimal vipDiscount = (!isWalkIn && tier != null && tier.DiscountRate > 0)
                ? Math.Round(finalTableAmt * (tier.DiscountRate / 100m), 0)
                : 0m;

            Promotion? promo = null;
            decimal promoDiscount = 0m;
            if (promotionId.HasValue && promotionId.Value > 0)
            {
                promo = await _context.Promotions.FirstOrDefaultAsync(p => p.Id == promotionId.Value && p.EndDate >= DateTime.Today);
                if (promo != null)
                {
                    promoDiscount = BidaPricingUtility.CalculatePromotionDiscount(finalTableAmt, svcAmt, promo);
                    invoice.PromotionId = promo.Id;
                }
            }

            var linkedMetas = await ReservationLedgerUtility.FindAllMetasByLinkedInvoiceAsync(_context, invoice.Id);
            decimal verifiedDeposit = linkedMetas.Count > 0
                ? linkedMetas.Where(m => m.DepositVerified && m.VerifiedDepositAmount > 0m).Sum(m => m.VerifiedDepositAmount)
                : Math.Max(0m, invoice.DiscountAmount);

            decimal actualDiscount = Math.Min(finalTableAmt + svcAmt, Math.Max(0m, vipDiscount + promoDiscount + Math.Max(0m, manualDiscount)));
            decimal totalBillValue = Math.Max(0m, finalTableAmt + svcAmt - actualDiscount);
            decimal appliedDeposit = Math.Min(totalBillValue, verifiedDeposit);
            decimal balanceDue = Math.Max(0m, totalBillValue - appliedDeposit);

            int pmId = paymentMethodId > 0 ? paymentMethodId : await _context.PaymentMethods.OrderBy(p => p.Id).Select(p => p.Id).FirstOrDefaultAsync();
            var selectedPm = await _context.PaymentMethods.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pmId);
            bool payByWallet = CustomerCodeUtility.IsWalletPaymentMethodName(selectedPm?.Name);
            if (payByWallet)
            {
                if (isWalkIn || cust == null || !DropdownSortUtility.IsOfficialMember(cust))
                {
                    TempData["ErrorMessage"] = "Khách vãng lai chưa có Ví thành viên. Vui lòng nâng cấp hội viên hoặc chọn Tiền mặt / VietQR / Quẹt thẻ!";
                    return RedirectToAction(nameof(Index));
                }
                if (cust.AccountBalance < balanceDue)
                {
                    TempData["ErrorMessage"] = $"Số dư Ví thành viên của {cust.FullName} hiện có {cust.AccountBalance:N0}đ, không đủ thanh toán {balanceDue:N0}đ!";
                    return RedirectToAction(nameof(Index));
                }
            }

            await using var tx = await _context.Database.BeginTransactionAsync();

            if (payByWallet && cust != null)
            {
                cust.AccountBalance -= balanceDue;
            }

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

            invoice.UserId = curUid;
            invoice.TableAmount = finalTableAmt;
            invoice.ServiceAmount = svcAmt;
            invoice.DiscountAmount = actualDiscount;
            invoice.TotalPayment = totalBillValue;
            invoice.EndTime = now;
            invoice.Status = "Đã thanh toán";

            InvoicePayment? balancePayment = null;
            InvoicePayment? depositPayment = null;

            if (appliedDeposit > 0m)
            {
                var firstVerifiedMeta = linkedMetas.FirstOrDefault(m => m.DepositVerified && m.VerifiedDepositAmount > 0m);
                int depMethodId = await ReservationLedgerUtility.ResolvePaymentMethodIdAsync(_context, firstVerifiedMeta?.DepositMethod ?? "VietQR");
                depositPayment = new InvoicePayment
                {
                    InvoiceId = invoice.Id,
                    PaymentMethodId = Math.Max(1, depMethodId),
                    Amount = appliedDeposit,
                    PaymentTime = firstVerifiedMeta?.DepositVerifiedAt ?? invoice.StartTime
                };
                _context.InvoicePayments.Add(depositPayment);
            }

            if (balanceDue > 0m || appliedDeposit <= 0m)
            {
                balancePayment = new InvoicePayment
                {
                    InvoiceId = invoice.Id,
                    PaymentMethodId = Math.Max(1, pmId),
                    Amount = balanceDue,
                    PaymentTime = now
                };
                _context.InvoicePayments.Add(balancePayment);
            }

            if (table != null)
            {
                table.Status = "Trống";
            }

            // Tích điểm hội viên & tự động thăng hạng VIP nếu đủ điểm (chỉ áp dụng Hội Viên chính thức)
            int earnedPts = (!isWalkIn && cust != null) ? (int)(totalBillValue / 10000m) : 0;
            if (!isWalkIn && cust != null && earnedPts > 0)
            {
                cust.AccumulatedPoints += earnedPts;
                BidaPricingUtility.SyncCustomerTierByPoints(cust, tiers);
                await CustomerCodeUtility.SyncMemberCodeWithTierAsync(_context, cust, tiers);
                _context.PointTransactions.Add(new PointTransaction
                {
                    CustomerId = cust.Id,
                    TransactionType = "EARN",
                    Points = earnedPts,
                    CreatedAt = now,
                    Notes = $"Tích +{earnedPts} điểm từ POS ({invoice.InvoiceCode})"
                });
            }

            string walletPayNote = payByWallet && cust != null
                ? $" • Đã trừ Ví HV {balanceDue:N0}đ (còn {cust.AccountBalance:N0}đ)"
                : "";
            AddLog("PAY_INVOICE", "Invoices", invoice.Id,
                ValidationUtility.Truncate($"POS thanh toán {invoice.InvoiceCode} ({table?.Name}): Tổng bill {totalBillValue:N0}đ{(appliedDeposit > 0 ? $" (Cọc trước {appliedDeposit:N0}đ + Thu thêm {balanceDue:N0}đ)" : "")}{walletPayNote}", 250));
            await _context.SaveChangesAsync();
            await BidaPricingUtility.SyncTableStatusesAsync(_context);

            // Cọc đã thu trước đó gắn slot 0 (tránh cộng trùng két ca), chỉ số tiền thu thêm tại quầy gắn vào PosShiftSession đang mở!
            if (depositPayment != null)
            {
                await ReservationLedgerUtility.MapPaymentToShiftSlotAsync(_context, depositPayment.Id, 0);
            }
            if (balancePayment != null)
            {
                await StaffOperationsUtility.LinkPaymentToActiveShiftAsync(_context, balancePayment.Id);
            }

            string collectedShiftLabel = activePosShift?.ShiftName ?? StaffOperationsUtility.ResolveShiftNameAt(now);
            await StaffOperationsUtility.RecordInvoiceCollectedAsync(
                _context,
                invoice.Id,
                origOpenerUserId,
                origOpenerName,
                origOpenedAt,
                curUid,
                collectorName,
                now,
                collectedShiftLabel);
            await tx.CommitAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_UPDATED", title = "Thanh toán hoàn tất", message = $"{table?.Name} đã thanh toán {totalBillValue:N0}đ{(appliedDeposit > 0 ? $" (khách trả thêm {balanceDue:N0}đ)" : "")}." });
            TempData["SuccessMessage"] = $"Thanh toán thành công {invoice.InvoiceCode} ({table?.Name}): Tổng bill {totalBillValue:N0}đ{(appliedDeposit > 0 ? $" (đã trừ cọc {appliedDeposit:N0}đ → thu thêm {balanceDue:N0}đ)" : "")}!{(payByWallet && cust != null ? $" Đã trừ Ví thành viên {balanceDue:N0}đ (số dư còn {cust.AccountBalance:N0}đ)." : "")}{(earnedPts > 0 ? $" Hội viên +{earnedPts} điểm." : "")}";
            TempData["PrintInvoiceId"] = invoice.Id;
            return RedirectToAction(nameof(Index));
        }

        // =========================================================================
        // 7. QUẢN LÝ CA LÀM VIỆC: MỞ CA / THU-CHI TRONG CA / KẾT THÚC CA & AUTO LOGOUT
        // =========================================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> OpenShift(int shiftId, decimal openingCash, string? notes = null)
        {
            var cashPerm = await EnsureCanCheckoutOrManageMoneyAsync();
            if (!cashPerm.Ok)
            {
                TempData["ErrorMessage"] = cashPerm.ErrorMessage;
                return RedirectToAction(nameof(Index));
            }

            var existingOpen = await StaffOperationsUtility.GetOpenPosShiftAsync(_context);
            if (existingOpen != null)
            {
                TempData["ErrorMessage"] = $"Hiện đang có [{existingOpen.ShiftName}] mở bởi [{existingOpen.StaffName}] từ {existingOpen.OpenedAt:HH:mm}. Không thể mở đè ca!";
                return RedirectToAction(nameof(Index));
            }

            var shift = await _context.Shifts.AsNoTracking().FirstOrDefaultAsync(s => s.Id == shiftId);
            if (shift == null)
            {
                TempData["ErrorMessage"] = "Ca trực được chọn không hợp lệ.";
                return RedirectToAction(nameof(Index));
            }
            if (openingCash < 0m)
            {
                TempData["ErrorMessage"] = "Tiền quỹ đầu ca không được âm.";
                return RedirectToAction(nameof(Index));
            }

            int uid = GetCurrentUserId();
            var usr = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid);
            string displayName = StaffOperationsUtility.StripRoleSuffix(usr?.FullName ?? User.Identity?.Name ?? $"NV #{uid}");
            string roleName = User.IsInRole("Admin") ? "Admin" : User.IsInRole("Manager") ? "Manager" : "Cashier";

            var now = DateTime.Now;
            var eval = await StaffOperationsUtility.EvaluateCheckInWithScheduleGuardAsync(_context, uid, roleName, shiftId, now, isPosOpenShift: true);
            if (!eval.Ok)
            {
                TempData["ErrorMessage"] = eval.ErrorMessage;
                return RedirectToAction(nameof(Index));
            }

            var sessions = await StaffOperationsUtility.GetPosShiftSessionsAsync(_context);
            int nextId = sessions.Any() ? sessions.Max(s => s.Id) + 1 : 1;
            var newSess = new PosShiftSessionItem
            {
                Id = nextId,
                ShiftId = shift.Id,
                ShiftName = eval.IsOutOfSchedule ? $"{shift.Name} (Đột xuất {now:HH:mm})" : shift.Name,
                ShiftWindow = eval.IsOutOfSchedule ? $"Mở 24/7 lúc {now:HH:mm}" : $"{shift.StartTime:hh\\:mm} - {shift.EndTime:hh\\:mm}",
                UserId = uid,
                StaffName = displayName,
                RoleName = roleName,
                OpenedAt = now,
                OpeningCash = openingCash,
                OpenNotes = ValidationUtility.Truncate(notes, 200),
                Status = "OPEN",
                ReconciliationStatus = "Đang mở",
                WorkScheduleId = eval.Schedule?.Id,
                IsOutOfSchedule = eval.IsOutOfSchedule,
                OutOfScheduleBadge = eval.IsOutOfSchedule ? $"Ngoài lịch phân ca ({now:HH:mm})" : null
            };
            sessions.Add(newSess);
            await StaffOperationsUtility.SavePosShiftSessionsAsync(_context, sessions);

            // Tự động đồng bộ Chấm công (Timekeepings), Trạng thái Lịch trực (Đang trong ca) & Phạt trễ 6-15p (nếu có)
            await StaffOperationsUtility.ApplyCheckInOutcomeAsync(_context, uid, displayName, now, eval);

            if (eval.IsOutOfSchedule)
            {
                string roleTitle = StaffOperationsUtility.FormatVietnameseRoleTitle(roleName);
                string alertText = eval.HasPreviousClosedShiftTodayOrRecent && !string.IsNullOrWhiteSpace(eval.PreviousClosedShiftName)
                    ? $"🚨 [Cảnh báo bất thường] {roleTitle} {displayName} vừa mở thêm Ca ngoài lịch lúc {now:HH:mm} ({now:dd/MM/yyyy}) sau khi đã kết thúc {eval.PreviousClosedShiftName} (quỹ đầu ca {openingCash:N0}đ)."
                    : $"⚠️ [Cảnh báo ngoài lịch] {roleTitle} {displayName} vừa mở Ca đột xuất lúc {now:HH:mm} ({now:dd/MM/yyyy}) với quỹ đầu ca {openingCash:N0} đ.";
                AddLog("OPEN_SHIFT_ALERT", "Shifts", shift.Id, ValidationUtility.Truncate(alertText, 250));
            }
            else
            {
                AddLog("OPEN_POS_SHIFT", "Shifts", shift.Id,
                    ValidationUtility.Truncate($"{displayName} mở {shift.Name} với quỹ đầu ca {openingCash:N0}đ{(eval.LateMinutes > 0 ? $" (Trễ {eval.LateMinutes}p)" : "")}", 250));
            }
            await _context.SaveChangesAsync();

            string extraNote = "";
            if (eval.IsOutOfSchedule)
            {
                extraNote = eval.WasAutoSubstituteCreated
                    ? " • Ca đột xuất (Chủ quán 0đ/h • Ngoài lịch phân ca) đã đẩy cảnh báo Admin"
                    : " • Đã tự chèn thẻ Ngoài lịch phân ca & gửi cảnh báo lên Nhật ký Admin";
            }
            else if (eval.AutoPenaltyAmount > 0m)
            {
                extraNote = $" • Đi trễ {eval.LateMinutes}p (tự động ghi phạt -{eval.AutoPenaltyAmount:N0}đ)";
            }
            else if (eval.IsEarlyClamped)
            {
                extraNote = $" • Đến sớm (giờ tính công chuẩn từ {eval.PayrollStartTime:HH:mm})";
            }

            TempData["SuccessMessage"] = $"Đã bắt đầu {newSess.ShiftName} ({displayName}) • Quỹ đầu ca: {openingCash:N0}đ{extraNote}!";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddShiftCashTransaction(string txType, decimal amount, string reason)
        {
            var cashPerm = await EnsureCanCheckoutOrManageMoneyAsync();
            if (!cashPerm.Ok)
            {
                TempData["ErrorMessage"] = cashPerm.ErrorMessage;
                return RedirectToAction(nameof(Index));
            }

            var sessions = await StaffOperationsUtility.GetPosShiftSessionsAsync(_context);
            var openShift = sessions.FirstOrDefault(s => string.Equals(s.Status, "OPEN", StringComparison.OrdinalIgnoreCase));
            int uid = GetCurrentUserId();
            if (openShift == null)
            {
                TempData["ErrorMessage"] = "Vui lòng mở ca POS (hoặc dùng đúng tài khoản đang giữ ca) trước khi thực hiện giao dịch thu/chi tiền.";
                return RedirectToAction(nameof(Index));
            }
            if (openShift.UserId != uid)
            {
                TempData["ErrorMessage"] = $"Ca POS hiện tại đang mở bởi [{openShift.StaffName}]. Vui lòng mở ca POS (hoặc dùng đúng tài khoản đang giữ ca) trước khi thực hiện giao dịch thu/chi tiền.";
                return RedirectToAction(nameof(Index));
            }

            if (amount <= 0m || string.IsNullOrWhiteSpace(reason))
            {
                TempData["ErrorMessage"] = "Vui lòng nhập số tiền dương (> 0) và lý do thu/chi cụ thể.";
                return RedirectToAction(nameof(Index));
            }

            string cleanType = string.Equals(txType, "IN", StringComparison.OrdinalIgnoreCase) ? "IN" : "OUT";
            string cleanReason = reason.Trim();
            var now = DateTime.Now;
            var usr = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid);
            string displayName = StaffOperationsUtility.StripRoleSuffix(usr?.FullName ?? User.Identity?.Name ?? $"NV #{uid}");

            string? createdVoucherCode = null;
            if (cleanType == "OUT")
            {
                const string posExpenseTypeName = "Chi vận hành tại quầy / Thu chi ca POS";
                var expType = await _context.ExpenseTypes.FirstOrDefaultAsync(e =>
                    e.Name == posExpenseTypeName || e.Name.Contains("Thu chi ca POS") || e.Name.Contains("tại quầy"));
                if (expType == null)
                {
                    expType = new ExpenseType
                    {
                        Name = posExpenseTypeName,
                        Description = "Khoản chi lặt vặt từ két thu ngân trong ca POS (tự động đồng bộ sang Báo cáo)"
                    };
                    _context.ExpenseTypes.Add(expType);
                    await _context.SaveChangesAsync();
                }

                openShift.CashTransactions ??= new List<ShiftCashTransactionItem>();
                int previewTxId = openShift.CashTransactions.Any() ? openShift.CashTransactions.Max(t => t.Id) + 1 : 1;
                string baseCode = $"PC-CA{openShift.Id}-{previewTxId:00}-{now:HHmm}";
                createdVoucherCode = ValidationUtility.Truncate(baseCode, 20);
                int suffix = 1;
                while (await _context.PaymentVouchers.AnyAsync(v => v.Code == createdVoucherCode))
                {
                    string suffixStr = $"-{suffix++}";
                    createdVoucherCode = ValidationUtility.Truncate(baseCode, 20 - suffixStr.Length) + suffixStr;
                }

                _context.PaymentVouchers.Add(new PaymentVoucher
                {
                    ExpenseTypeId = expType.Id,
                    UserId = uid,
                    Code = createdVoucherCode,
                    Amount = amount,
                    CreatedAt = now,
                    ExpensePurpose = ValidationUtility.Truncate($"[{openShift.ShiftName}] {cleanReason}", 255),
                    Notes = ValidationUtility.Truncate($"Chi lặt vặt ca POS #{openShift.Id} bởi {displayName}", 255)
                });
            }

            openShift.CashTransactions ??= new List<ShiftCashTransactionItem>();
            int nextTxId = openShift.CashTransactions.Any() ? openShift.CashTransactions.Max(t => t.Id) + 1 : 1;
            openShift.CashTransactions.Add(new ShiftCashTransactionItem
            {
                Id = nextTxId,
                CreatedAt = now,
                Type = cleanType,
                Amount = amount,
                Reason = ValidationUtility.Truncate(cleanReason, 200),
                CreatedByUserId = uid,
                CreatedByName = displayName,
                VoucherCode = createdVoucherCode
            });

            await StaffOperationsUtility.SavePosShiftSessionsAsync(_context, sessions);
            string typeLabel = cleanType == "IN" ? "Thu tiền mặt vào két" : "Chi lặt vặt từ két";
            AddLog("SHIFT_CASH_TX", "Shifts", openShift.ShiftId,
                ValidationUtility.Truncate($"{typeLabel}: {amount:N0}đ ({cleanReason}){(createdVoucherCode != null ? $" [Phiếu chi {createdVoucherCode}]" : "")}", 250));
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = createdVoucherCode != null
                ? $"Đã ghi nhận {typeLabel}: {amount:N0}đ (đã trừ lý thuyết két & tự động tạo Phiếu chi {createdVoucherCode} sang Báo cáo lợi nhuận)."
                : $"Đã ghi nhận {typeLabel}: {amount:N0}đ (cập nhật vào lý thuyết két, không tính vào doanh thu bán hàng).";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CloseShift(decimal actualCash, decimal leaveForNextShift = 1000000m, string? notes = null, bool forceClose = false)
        {
            var cashPerm = await EnsureCanCheckoutOrManageMoneyAsync();
            if (!cashPerm.Ok)
            {
                TempData["ErrorMessage"] = cashPerm.ErrorMessage;
                return RedirectToAction(nameof(Index));
            }

            var sessions = await StaffOperationsUtility.GetPosShiftSessionsAsync(_context);
            var openShift = sessions.FirstOrDefault(s => string.Equals(s.Status, "OPEN", StringComparison.OrdinalIgnoreCase));
            if (openShift == null)
            {
                TempData["ErrorMessage"] = "Hiện không có ca nào đang mở để kết thúc.";
                return RedirectToAction(nameof(Index));
            }

            int uid = GetCurrentUserId();
            bool isOwner = openShift.UserId == uid;
            bool canForce = User.IsInRole("Admin") || User.IsInRole("Manager");
            if (!isOwner && (!canForce || !forceClose))
            {
                TempData["ErrorMessage"] = $"Ca hiện tại thuộc về [{openShift.StaffName}]. Chỉ người mở ca hoặc Admin/Quản lý mới có thể kết thúc ca!";
                return RedirectToAction(nameof(Index));
            }

            if (actualCash < 0m)
            {
                TempData["ErrorMessage"] = "Tiền mặt thực đếm tại két không hợp lệ.";
                return RedirectToAction(nameof(Index));
            }

            var live = await StaffOperationsUtility.ComputeLiveShiftSummaryAsync(_context, openShift);
            decimal variance = actualCash - live.ExpectedCash;
            string cleanNotes = (notes ?? "").Trim();

            if (variance != 0m && string.IsNullOrWhiteSpace(cleanNotes))
            {
                TempData["ErrorMessage"] = $"Phát hiện chênh lệch két {(variance > 0 ? "+" : "")}{variance:N0}đ! Bắt buộc nhập Lý do chênh lệch vào ô Ghi chú kết ca trước khi xác nhận.";
                return RedirectToAction(nameof(Index));
            }

            var usr = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid);
            string operatorName = StaffOperationsUtility.StripRoleSuffix(usr?.FullName ?? User.Identity?.Name ?? $"NV #{uid}");

            openShift.ClosedAt = DateTime.Now;
            openShift.ClosedByUserId = uid;
            openShift.ClosedByName = operatorName;
            openShift.IsForceClosed = !isOwner;
            openShift.Status = "CLOSED";
            openShift.CashSales = live.CashSales;
            openShift.VietQrSales = live.VietQrSales;
            openShift.CardSales = live.CardSales;
            openShift.WalletSales = live.WalletSales;
            openShift.OtherCashIn = live.OtherCashIn;
            openShift.OtherCashOut = live.OtherCashOut;
            openShift.ExpectedCash = live.ExpectedCash;
            openShift.ActualCash = actualCash;
            openShift.Variance = variance;
            openShift.LeaveForNextShift = Math.Clamp(leaveForNextShift, 0m, Math.Max(0m, actualCash));
            openShift.CloseNotes = ValidationUtility.Truncate(string.IsNullOrWhiteSpace(cleanNotes) ? "Kết ca chuẩn khớp két" : cleanNotes, 250);
            openShift.ReconciliationStatus = variance == 0m
                ? "Khớp két"
                : (variance > 0m ? "Thừa két" : "Chờ duyệt hụt két");
            openShift.HandoverPlayingTables = await StaffOperationsUtility.BuildPlayingTableHandoverSnapshotAsync(_context, openShift.ClosedAt.Value);

            await StaffOperationsUtility.SavePosShiftSessionsAsync(_context, sessions);

            // Đồng bộ tuyệt đối trạng thái Lịch phân ca sang Đã kết thúc ca & chốt giờ công Timekeepings
            var closedHours = await StaffOperationsUtility.SyncTimekeepingOnCloseShiftAsync(_context, openShift.UserId, openShift.ClosedAt.Value);
            await StaffOperationsUtility.SyncScheduleOnCloseShiftAsync(_context, openShift.UserId, uid, openShift.WorkScheduleId);
            int closeOtMins = StaffOperationsUtility.ComputeOvertimeMinutesAfterMidnight(openShift.OpenedAt.Date, openShift.OpenedAt, openShift.ClosedAt.Value);
            string closeOtNote = closeOtMins > 0 ? $" • +{StaffOperationsUtility.FormatOvertimeDuration(closeOtMins)}" : "";

            AddLog("CLOSE_POS_SHIFT", "Shifts", openShift.ShiftId,
                ValidationUtility.Truncate($"{(isOwner ? openShift.StaffName : operatorName + " kết hộ " + openShift.StaffName)} chốt {openShift.ShiftName}: Thực đếm {actualCash:N0}đ / Lý thuyết {live.ExpectedCash:N0}đ ({openShift.ReconciliationStatus}){closeOtNote}", 250));
            await _context.SaveChangesAsync();

            if (isOwner)
            {
                await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                string hrText = closedHours.HasValue ? $" ({closedHours.Value:0.##}h công{closeOtNote})" : "";
                TempData["SuccessMessage"] = $"Đã kết thúc {openShift.ShiftName}{hrText} (Thực đếm: {actualCash:N0}đ • {openShift.ReconciliationStatus}) và tự động đăng xuất để ca sau nhận ca!";
                return RedirectToAction("Login", "Login");
            }

            TempData["SuccessMessage"] = $"Đã kết thúc ca hộ [{openShift.StaffName}] ({openShift.ShiftName} • {openShift.ReconciliationStatus}). Bạn có thể bấm Bắt đầu ca mới ngay!";
            return RedirectToAction(nameof(Index));
        }

        private async Task<(bool Ok, string ErrorMessage)> EnsureWaiterShiftReadyAsync()
        {
            if (User.IsInRole("Waiter") && !(User.IsInRole("Admin") || User.IsInRole("Manager") || User.IsInRole("Cashier")))
            {
                var openShift = await StaffOperationsUtility.GetOpenPosShiftAsync(_context);
                if (openShift == null)
                {
                    return (false, "Quầy thu ngân chưa mở ca làm việc! Vui lòng đợi Thu ngân (Cashier) hoặc Quản lý mở ca POS trước khi mở bàn / gọi món.");
                }
            }
            return (true, "");
        }

        private async Task<(bool Ok, string ErrorMessage)> EnsureCanCheckoutOrManageMoneyAsync()
        {
            bool isCashRole = User.IsInRole("Admin") || User.IsInRole("Manager") || User.IsInRole("Cashier");
            if (!isCashRole || User.IsInRole("Waiter") && !isCashRole)
            {
                return (false, "Vai trò Phục vụ (Waiter) bị khóa quyền cầm két, thu/chi và thanh toán (Checkout)! Vui lòng báo Thu ngân đang đứng ca xử lý.");
            }
            if (!await PermissionUtility.HasPermissionAsync(_context, User, PermissionUtility.PosCashier))
            {
                return (false, "Tài khoản chưa được cấp quyền POS_CASHIER (Cầm két POS & Thanh toán Checkout). Vui lòng liên hệ Admin.");
            }
            return (true, "");
        }

        private async Task<string> GenerateNextInvoiceCodeAsync()
        {
            int seq = await _context.Invoices.CountAsync() + 1;
            string code;
            do
            {
                code = $"HD-{DateTime.Now:yyMM}-{seq++:000}";
            } while (await _context.Invoices.AnyAsync(i => i.InvoiceCode == code));
            return code;
        }

        private int GetCurrentUserId()
        {
            return int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) && uid > 0 ? uid : 0;
        }

        // =========================================================================
        // QUẢN LÝ BÀN & KHUNG GIỜ GIÁ NGAY TRÊN POS (CHỈ ADMIN & MANAGER)
        // =========================================================================
        [HttpPost]
        [Authorize(Policy = "AdminOrManager")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateTable(string code, string name, int tableAreaId, int tableTypeId)
        {
            var (ok, msg, newId) = await BidaPricingUtility.CreateTableAsync(_context, code, name, tableAreaId, tableTypeId);
            if (ok && newId.HasValue)
            {
                AddLog("CREATE_TABLE", "BilliardTables", newId.Value, msg);
                await _context.SaveChangesAsync();
                await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_STRUCTURE_UPDATED", title = "Thêm bàn POS", message = msg });
            }
            TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [Authorize(Policy = "AdminOrManager")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateTable(int id, string code, string name, int tableAreaId, int tableTypeId)
        {
            var (ok, msg) = await BidaPricingUtility.UpdateTableAsync(_context, id, code, name, tableAreaId, tableTypeId);
            if (ok)
            {
                AddLog("UPDATE_TABLE", "BilliardTables", id, msg);
                await _context.SaveChangesAsync();
                await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_STRUCTURE_UPDATED", title = "Cập nhật bàn POS", message = msg });
            }
            TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [Authorize(Policy = "AdminOrManager")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteTable(int id)
        {
            var (ok, msg) = await BidaPricingUtility.DeleteTableAsync(_context, id);
            if (ok)
            {
                AddLog("DELETE_TABLE", "BilliardTables", id, msg);
                await _context.SaveChangesAsync();
                await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_STRUCTURE_UPDATED", title = "Xóa bàn POS", message = msg });
            }
            TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [Authorize(Policy = "AdminOrManager")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateTimeSlot(int tableTypeId, string startTime, string endTime, decimal slotPrice)
        {
            var (ok, msg) = await BidaPricingUtility.CreateTimeSlotAsync(_context, tableTypeId, startTime, endTime, slotPrice);
            if (ok)
            {
                AddLog("CREATE_TIMESLOT", "TimeSlotPrices", tableTypeId, msg);
                await _context.SaveChangesAsync();
                await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_STRUCTURE_UPDATED", title = "Thêm khung giờ giá", message = msg });
            }
            TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [Authorize(Policy = "AdminOrManager")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateTimeSlot(int id, string startTime, string endTime, decimal slotPrice)
        {
            var (ok, msg) = await BidaPricingUtility.UpdateTimeSlotAsync(_context, id, startTime, endTime, slotPrice);
            if (ok)
            {
                AddLog("UPDATE_TIMESLOT", "TimeSlotPrices", id, msg);
                await _context.SaveChangesAsync();
                await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_STRUCTURE_UPDATED", title = "Cập nhật khung giờ giá", message = msg });
            }
            TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [Authorize(Policy = "AdminOrManager")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteTimeSlot(int id)
        {
            var (ok, msg) = await BidaPricingUtility.DeleteTimeSlotAsync(_context, id);
            if (ok)
            {
                AddLog("DELETE_TIMESLOT", "TimeSlotPrices", id, msg);
                await _context.SaveChangesAsync();
                await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_STRUCTURE_UPDATED", title = "Xóa khung giờ giá", message = msg });
            }
            TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index));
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
