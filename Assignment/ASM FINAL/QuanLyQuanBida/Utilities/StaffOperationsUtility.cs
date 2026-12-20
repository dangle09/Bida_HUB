using Microsoft.EntityFrameworkCore;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace QuanLyQuanBida.Utilities
{
    public class WorkScheduleMeta
    {
        public string Status { get; set; } = StaffOperationsUtility.StatusPlanned;
        public decimal EffectiveHourlyRate { get; set; }
        public bool IsSubstitute { get; set; }
        public string? SubstituteForName { get; set; }
        public bool IsLateUnlocked { get; set; }
        public int? ManualLateMinutes { get; set; }
        public bool IsOutOfSchedule { get; set; }
        public string? OutOfScheduleTitle { get; set; }
        public string? OutOfScheduleReason { get; set; }
    }

    public class TimekeepingExtraMeta
    {
        public int? WorkScheduleId { get; set; }
        public bool IsOutOfSchedule { get; set; }
        public string? OutOfScheduleLabel { get; set; }
    }

    public class AttendanceRulesConfig
    {
        public int GraceMinutes { get; set; } = 5;
        public int MaxLateMinutes { get; set; } = 15;
        public decimal LatePenaltyPerMinute { get; set; } = 2000m;
        public decimal AbsencePenaltyAmount { get; set; } = 100000m;
        public bool DemoModeBypassTimeLock { get; set; } = false;
        public bool LockNewTablesAfterCloseTime { get; set; } = false;
    }

    public class ScheduleCheckInEvalResult
    {
        public bool Ok { get; set; }
        public string ErrorMessage { get; set; } = "";
        public WorkSchedule? Schedule { get; set; }
        public Shift? Shift { get; set; }
        public int LateMinutes { get; set; }
        public decimal AutoPenaltyAmount { get; set; }
        public string? PenaltyReason { get; set; }
        public bool IsEarlyClamped { get; set; }
        public DateTime PayrollStartTime { get; set; }
        public bool WasAutoSubstituteCreated { get; set; }
        public bool IsOutOfSchedule { get; set; }
        public string? OutOfScheduleTitle { get; set; }
        public bool HasPreviousClosedShiftTodayOrRecent { get; set; }
        public string? PreviousClosedShiftName { get; set; }
    }

    public class ShiftHandoverLogItem
    {
        public int Id { get; set; }
        public DateTime HandoverTime { get; set; }
        public int ShiftId { get; set; }
        public string ShiftName { get; set; } = "";
        public int OutgoingUserId { get; set; }
        public string OutgoingStaffName { get; set; } = "";
        public int IncomingUserId { get; set; }
        public string IncomingStaffName { get; set; } = "";
        public decimal SystemCashRevenue { get; set; }
        public decimal CashDeclared { get; set; }
        public decimal Variance => CashDeclared - SystemCashRevenue;
        public string? Notes { get; set; }
    }

    public class ShiftCashTransactionItem
    {
        public int Id { get; set; }
        public DateTime CreatedAt { get; set; }
        public string Type { get; set; } = "OUT"; // "IN" = Thu khác vào két | "OUT" = Chi lặt vặt từ két
        public decimal Amount { get; set; }
        public string Reason { get; set; } = "";
        public int CreatedByUserId { get; set; }
        public string CreatedByName { get; set; } = "";
        public string? VoucherCode { get; set; }
    }

    public class PosShiftSessionItem
    {
        public int Id { get; set; }
        public int ShiftId { get; set; }
        public string ShiftName { get; set; } = "";
        public string ShiftWindow { get; set; } = "";
        public int UserId { get; set; }
        public string StaffName { get; set; } = "";
        public string RoleName { get; set; } = "";
        public DateTime OpenedAt { get; set; }
        public decimal OpeningCash { get; set; }
        public string? OpenNotes { get; set; }
        public string Status { get; set; } = "OPEN"; // "OPEN" | "CLOSED"
        public int? WorkScheduleId { get; set; }
        public bool IsOutOfSchedule { get; set; }
        public string? OutOfScheduleBadge { get; set; }
        public List<ShiftCashTransactionItem> CashTransactions { get; set; } = new();

        // Chốt ca (CLOSED)
        public DateTime? ClosedAt { get; set; }
        public int? ClosedByUserId { get; set; }
        public string? ClosedByName { get; set; }
        public bool IsForceClosed { get; set; }
        public decimal CashSales { get; set; }
        public decimal VietQrSales { get; set; }
        public decimal CardSales { get; set; }
        public decimal WalletSales { get; set; }
        public decimal OtherCashIn { get; set; }
        public decimal OtherCashOut { get; set; }
        public decimal ExpectedCash { get; set; }
        public decimal ActualCash { get; set; }
        public decimal Variance { get; set; }
        public decimal LeaveForNextShift { get; set; }
        public string? CloseNotes { get; set; }
        public string ReconciliationStatus { get; set; } = "Đang mở"; // Đang mở | Khớp két | Thừa két | Chờ duyệt hụt két | Đã phạt trừ lương | Đã bỏ qua
        public string? ResolvedByName { get; set; }
        public DateTime? ResolvedAt { get; set; }
        public List<ShiftHandoverPlayingTableItem> HandoverPlayingTables { get; set; } = new();
    }

    public class ShiftHandoverPlayingTableItem
    {
        public string TableCode { get; set; } = "";
        public string TableName { get; set; } = "";
        public string InvoiceCode { get; set; } = "";
        public string CustomerName { get; set; } = "";
        public string OpenedByName { get; set; } = "";
        public DateTime OpenedAt { get; set; }
        public decimal EstimatedAmountAtClose { get; set; }
    }

    public class InvoiceStaffTraceItem
    {
        public int InvoiceId { get; set; }
        public int OpenedByUserId { get; set; }
        public string OpenedByName { get; set; } = "";
        public DateTime OpenedAt { get; set; }
        public int? CollectedByUserId { get; set; }
        public string? CollectedByName { get; set; }
        public DateTime? CollectedAt { get; set; }
        public string? CollectedShiftName { get; set; }
    }

    public class LiveShiftSummary
    {
        public decimal CashSales { get; set; }
        public decimal VietQrSales { get; set; }
        public decimal CardSales { get; set; }
        public decimal WalletSales { get; set; }
        public decimal OtherCashIn { get; set; }
        public decimal OtherCashOut { get; set; }
        public decimal ExpectedCash { get; set; }
    }

    public class StaffPenaltyItem
    {
        public int Id { get; set; }
        public int UserId { get; set; }
        public string StaffName { get; set; } = "";
        public int SalaryMonth { get; set; }
        public int SalaryYear { get; set; }
        public decimal Amount { get; set; }
        public string SourceType { get; set; } = "Hụt két kết ca"; // "Hụt két kết ca" | "Vi phạm vận hành" | "Đi trễ vào ca" | "Nghỉ không phép"
        public int? ShiftSessionId { get; set; }
        public int? WorkScheduleId { get; set; }
        public string Reason { get; set; } = "";
        public string CreatedByName { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public bool IsSettled { get; set; }
    }

    /// <summary>
    /// Quản lý chuẩn hóa 2 ca (Ca Sáng & Ca Tối), Lịch ca dự kiến, Trạng thái ca, Bậc lương nhân viên,
    /// Phiên Mở ca / Kết ca POS (Auto-Logout, Thu/Chi trong ca), Schedule Guard 4 mốc chấm công và Kỷ luật Phạt trừ lương.
    /// Lưu trữ bền vững qua AiStates (SQL Server), giữ nguyên vẹn 45 bảng hiện hữu.
    /// </summary>
    public static class StaffOperationsUtility
    {
        public const string StaffRatesStateKey = "STAFF_HOURLY_RATES_V1";
        public const string ScheduleMetaStateKey = "WORK_SCHEDULE_META_V1";
        public const string AttendanceRulesKey = "ATTENDANCE_RULES_CONFIG_V1";
        public const string HandoverLogsStateKey = "SHIFT_HANDOVER_LOGS_V1";
        public const string StaffCleanFlagKey = "STAFF_SHIFT_CLEANUP_V1";
        public const string TwoShiftsOnlyFlagKey = "TWO_SHIFTS_ONLY_V1";
        public const string ShiftWindow1559FlagKey = "SHIFT_WINDOW_1559_SYNC_V1";
        public const string PosShiftSessionsKey = "POS_SHIFT_SESSIONS_V1";
        public const string PosPaymentShiftMapKey = "POS_PAYMENT_SHIFT_MAP_V1";
        public const string StaffPenaltiesKey = "STAFF_PENALTIES_V1";
        public const string InvoiceStaffTraceKey = "INVOICE_STAFF_TRACE_V1";

        public const string StatusPlanned = "Chưa vào ca";
        public const string StatusActive = "Đang trong ca";
        public const string StatusHandedOver = "Đã kết thúc ca";
        public const string StatusCompleted = StatusHandedOver;
        public const string StatusAbsent = "Vắng mặt";

        public static readonly string[] AllowedStatuses =
        {
            StatusPlanned,
            StatusActive,
            StatusHandedOver,
            StatusAbsent
        };

        private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

        public static string StripRoleSuffix(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            return Regex.Replace(
                name.Trim(),
                @"\s*\((?:Admin|Manager|Cashier|Waiter|Quản trị viên|Quản lý|Thu ngân|Phục vụ)\)\s*$",
                "",
                RegexOptions.IgnoreCase).Trim();
        }

        public static string FormatVietnameseRoleTitle(string? roleName)
        {
            var r = (roleName ?? "").Trim();
            if (r.Equals("Admin", StringComparison.OrdinalIgnoreCase)) return "Quản trị viên";
            if (r.Equals("Manager", StringComparison.OrdinalIgnoreCase)) return "Quản lý";
            if (r.Equals("Cashier", StringComparison.OrdinalIgnoreCase)) return "Thu ngân";
            if (r.Equals("Waiter", StringComparison.OrdinalIgnoreCase)) return "Phục vụ";
            return string.IsNullOrWhiteSpace(r) ? "Nhân sự" : r;
        }

        public static string ResolveShiftNameAt(DateTime dt)
            => (dt.Hour >= 8 && dt.Hour < 16) ? "Ca Sáng" : "Ca Tối";

        public static async Task<Dictionary<int, InvoiceStaffTraceItem>> GetInvoiceTraceMapAsync(QuanLyQuanBidaContext context)
        {
            return await LoadJsonStateAsync<Dictionary<int, InvoiceStaffTraceItem>>(context, InvoiceStaffTraceKey)
                ?? new Dictionary<int, InvoiceStaffTraceItem>();
        }

        public static async Task RecordInvoiceOpenedAsync(
            QuanLyQuanBidaContext context,
            int invoiceId,
            int openerUserId,
            string openerName,
            DateTime openedAt)
        {
            if (invoiceId <= 0) return;
            var map = await GetInvoiceTraceMapAsync(context);
            if (!map.TryGetValue(invoiceId, out var existing))
            {
                existing = new InvoiceStaffTraceItem { InvoiceId = invoiceId };
            }
            if (existing.OpenedByUserId <= 0 || string.IsNullOrWhiteSpace(existing.OpenedByName))
            {
                existing.OpenedByUserId = openerUserId;
                existing.OpenedByName = StripRoleSuffix(openerName);
                existing.OpenedAt = openedAt;
            }
            map[invoiceId] = existing;
            await SaveJsonStateAsync(context, InvoiceStaffTraceKey, map);
        }

        public static async Task RecordInvoiceCollectedAsync(
            QuanLyQuanBidaContext context,
            int invoiceId,
            int originalOpenerUserId,
            string originalOpenerName,
            DateTime openedAt,
            int collectorUserId,
            string collectorName,
            DateTime collectedAt,
            string? collectedShiftName)
        {
            if (invoiceId <= 0) return;
            var map = await GetInvoiceTraceMapAsync(context);
            if (!map.TryGetValue(invoiceId, out var entry))
            {
                entry = new InvoiceStaffTraceItem
                {
                    InvoiceId = invoiceId,
                    OpenedByUserId = originalOpenerUserId,
                    OpenedByName = StripRoleSuffix(originalOpenerName),
                    OpenedAt = openedAt
                };
            }
            else if (entry.OpenedByUserId <= 0 || string.IsNullOrWhiteSpace(entry.OpenedByName))
            {
                entry.OpenedByUserId = originalOpenerUserId;
                entry.OpenedByName = StripRoleSuffix(originalOpenerName);
                entry.OpenedAt = openedAt;
            }

            entry.CollectedByUserId = collectorUserId;
            entry.CollectedByName = StripRoleSuffix(collectorName);
            entry.CollectedAt = collectedAt;
            entry.CollectedShiftName = (collectedShiftName ?? "").Trim();
            map[invoiceId] = entry;
            await SaveJsonStateAsync(context, InvoiceStaffTraceKey, map);
        }

        public static async Task<List<ShiftHandoverPlayingTableItem>> BuildPlayingTableHandoverSnapshotAsync(
            QuanLyQuanBidaContext context,
            DateTime atTime)
        {
            var openInvoices = await context.Invoices.AsNoTracking()
                .Where(i => i.Status == "Đang chơi")
                .OrderBy(i => i.StartTime)
                .ToListAsync();
            if (!openInvoices.Any()) return new List<ShiftHandoverPlayingTableItem>();

            var tables = await context.BilliardTables.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t);
            var tableTypes = await context.TableTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t);
            var slotsByType = (await context.TimeSlotPrices.AsNoTracking().OrderBy(s => s.Id).ToListAsync())
                .GroupBy(s => s.TableTypeId)
                .ToDictionary(g => g.Key, g => g.ToList());
            var customers = await context.Customers.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.FullName);
            var users = await context.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => StripRoleSuffix(u.FullName));
            var traceMap = await GetInvoiceTraceMapAsync(context);
            var resMetaMap = await ReservationLedgerUtility.GetMetaMapAsync(context);
            var depositByInv = resMetaMap.Values
                .Where(m => m.LinkedInvoiceId.HasValue && m.DepositVerified && m.VerifiedDepositAmount > 0m)
                .GroupBy(m => m.LinkedInvoiceId!.Value)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.VerifiedDepositAmount));
            var svcSums = await context.InvoiceDetails.AsNoTracking()
                .Where(d => openInvoices.Select(i => i.Id).Contains(d.InvoiceId))
                .GroupBy(d => d.InvoiceId)
                .ToDictionaryAsync(g => g.Key, g => g.Sum(x => x.TotalAmount));
            var settings = BidaPricingUtility.GetSettings(context);

            var list = new List<ShiftHandoverPlayingTableItem>();
            foreach (var inv in openInvoices)
            {
                tables.TryGetValue(inv.BilliardTableId, out var tbl);
                decimal tableFee = inv.TableAmount;
                if (tbl != null)
                {
                    slotsByType.TryGetValue(tbl.TableTypeId, out var slots);
                    tableTypes.TryGetValue(tbl.TableTypeId, out var tt);
                    tableFee += BidaPricingUtility.CalculateTableFee(
                        inv.StartTime,
                        atTime,
                        slots ?? new List<TimeSlotPrice>(),
                        tt?.BasePrice ?? 59000m,
                        settings.RoundingMinutes,
                        settings.WeekendSurchargePercent);
                }

                decimal fnb = svcSums.TryGetValue(inv.Id, out var sAmt) ? sAmt : inv.ServiceAmount;
                decimal dep = depositByInv.TryGetValue(inv.Id, out var dAmt)
                    ? dAmt
                    : Math.Max(0m, inv.DiscountAmount);
                decimal est = Math.Max(0m, tableFee + fnb - dep);

                string opener = traceMap.TryGetValue(inv.Id, out var tr) && !string.IsNullOrWhiteSpace(tr.OpenedByName)
                    ? tr.OpenedByName
                    : (users.TryGetValue(inv.UserId, out var uName) ? uName : $"NV #{inv.UserId}");

                list.Add(new ShiftHandoverPlayingTableItem
                {
                    TableCode = tbl?.Code ?? $"B#{inv.BilliardTableId}",
                    TableName = tbl?.Name ?? $"Bàn #{inv.BilliardTableId}",
                    InvoiceCode = inv.InvoiceCode,
                    CustomerName = customers.TryGetValue(inv.CustomerId, out var cName) ? cName : "Khách vãng lai",
                    OpenedByName = opener,
                    OpenedAt = inv.StartTime,
                    EstimatedAmountAtClose = est
                });
            }

            return list.OrderBy(x => x.TableCode).ThenBy(x => x.OpenedAt).ToList();
        }

        public static decimal GetDefaultBaseRate(string? roleName, string? username)
        {
            var r = (roleName ?? "").Trim();
            var u = (username ?? "").Trim().ToLowerInvariant();
            if (r.Equals("Admin", StringComparison.OrdinalIgnoreCase)) return 0m; // Chủ quán không hưởng lương giờ
            if (r.Equals("Manager", StringComparison.OrdinalIgnoreCase)) return 35000m;
            if (r.Equals("Cashier", StringComparison.OrdinalIgnoreCase))
            {
                return u.Contains("mai") ? 26000m : 23000m;
            }
            return 22000m;
        }

        public static decimal GetShiftAllowance(Shift? shift)
        {
            if (shift == null) return 0m;
            var n = shift.Name ?? "";
            if (n.Contains("Tối", StringComparison.OrdinalIgnoreCase) || n.Contains("Chiều", StringComparison.OrdinalIgnoreCase) || shift.StartTime.Hours >= 15)
                return 3000m;
            return 0m;
        }

        public static Shift? ResolveCurrentShift(List<Shift> shifts, TimeSpan timeOfDay)
        {
            if (shifts == null || !shifts.Any()) return null;
            foreach (var s in shifts)
            {
                if (s.StartTime <= s.EndTime)
                {
                    var endExclusive = s.EndTime.Add(TimeSpan.FromMinutes(1));
                    if (timeOfDay >= s.StartTime && timeOfDay < endExclusive)
                        return s;
                }
                else
                {
                    var endExclusive = s.EndTime.Add(TimeSpan.FromMinutes(1));
                    if (timeOfDay >= s.StartTime || timeOfDay < endExclusive)
                        return s;
                }
            }
            return shifts.LastOrDefault();
        }

        public static decimal ComputeEffectiveRate(decimal staffBaseRate, Shift? shift, bool isAdmin = false)
        {
            if (isAdmin) return 0m;
            decimal safeBase = staffBaseRate > 0 ? staffBaseRate : 22000m;
            return safeBase + GetShiftAllowance(shift);
        }

        public static async Task<Dictionary<int, decimal>> GetStaffRatesAsync(
            QuanLyQuanBidaContext context,
            IEnumerable<User>? users = null,
            Dictionary<int, string>? userRoleNames = null)
        {
            var saved = await LoadJsonStateAsync<Dictionary<int, decimal>>(context, StaffRatesStateKey)
                        ?? new Dictionary<int, decimal>();

            if (users != null)
            {
                foreach (var u in users)
                {
                    string roleName = userRoleNames != null && userRoleNames.TryGetValue(u.Id, out var rn) ? rn : "";
                    if (roleName.Equals("Admin", StringComparison.OrdinalIgnoreCase))
                    {
                        saved[u.Id] = 0m;
                    }
                    else if (!saved.TryGetValue(u.Id, out var r) || r <= 0)
                    {
                        saved[u.Id] = GetDefaultBaseRate(roleName, u.Username);
                    }
                }
            }
            return saved;
        }

        public static async Task SaveStaffRateAsync(QuanLyQuanBidaContext context, int userId, decimal baseHourlyRate)
        {
            var rates = await LoadJsonStateAsync<Dictionary<int, decimal>>(context, StaffRatesStateKey)
                        ?? new Dictionary<int, decimal>();
            rates[userId] = Math.Max(15000m, Math.Round(baseHourlyRate, 0));
            await SaveJsonStateAsync(context, StaffRatesStateKey, rates);
        }

        public static async Task<Dictionary<int, WorkScheduleMeta>> GetScheduleMetaMapAsync(QuanLyQuanBidaContext context)
        {
            var map = await LoadJsonStateAsync<Dictionary<int, WorkScheduleMeta>>(context, ScheduleMetaStateKey)
                   ?? new Dictionary<int, WorkScheduleMeta>();
            foreach (var kv in map)
            {
                if (string.Equals(kv.Value.Status, "Đã bàn giao", StringComparison.OrdinalIgnoreCase))
                {
                    kv.Value.Status = StatusHandedOver;
                }
            }
            return map;
        }

        public static async Task SaveScheduleMetaMapAsync(QuanLyQuanBidaContext context, Dictionary<int, WorkScheduleMeta> map)
        {
            await SaveJsonStateAsync(context, ScheduleMetaStateKey, map);
        }

        public static async Task<List<PosShiftSessionItem>> GetPosShiftSessionsAsync(QuanLyQuanBidaContext context)
        {
            var list = await LoadJsonStateAsync<List<PosShiftSessionItem>>(context, PosShiftSessionsKey)
                       ?? new List<PosShiftSessionItem>();
            return list.Where(x => x != null && x.Id > 0)
                .OrderByDescending(x => x.OpenedAt)
                .ThenByDescending(x => x.Id)
                .ToList();
        }

        public static async Task SavePosShiftSessionsAsync(QuanLyQuanBidaContext context, List<PosShiftSessionItem> list)
        {
            await SaveJsonStateAsync(context, PosShiftSessionsKey, list);
        }

        public static async Task<PosShiftSessionItem?> GetOpenPosShiftAsync(QuanLyQuanBidaContext context)
        {
            var all = await GetPosShiftSessionsAsync(context);
            return all.FirstOrDefault(s => string.Equals(s.Status, "OPEN", StringComparison.OrdinalIgnoreCase));
        }

        public static async Task<(bool Ok, PosShiftSessionItem? OpenShift, string ErrorMessage)> ValidateCounterShiftAsync(
            QuanLyQuanBidaContext context,
            int currentUserId)
        {
            var openShift = await GetOpenPosShiftAsync(context);
            if (openShift == null)
            {
                return (false, null, "Vui lòng mở ca POS (hoặc dùng đúng tài khoản đang giữ ca) trước khi thực hiện giao dịch thu/chi tiền.");
            }
            if (openShift.UserId != currentUserId)
            {
                return (false, openShift, $"Ca POS hiện tại đang mở bởi [{openShift.StaffName}]. Vui lòng mở ca POS (hoặc dùng đúng tài khoản đang giữ ca) trước khi thực hiện giao dịch thu/chi tiền.");
            }
            return (true, openShift, "");
        }

        public static async Task AddShiftCashTransactionAsync(
            QuanLyQuanBidaContext context,
            int shiftSessionId,
            string txType,
            decimal amount,
            string reason,
            string createdByName,
            int createdByUserId,
            string? voucherCode = null)
        {
            var sessions = await GetPosShiftSessionsAsync(context);
            var target = sessions.FirstOrDefault(s => s.Id == shiftSessionId && string.Equals(s.Status, "OPEN", StringComparison.OrdinalIgnoreCase));
            if (target == null || amount <= 0m) return;

            target.CashTransactions ??= new List<ShiftCashTransactionItem>();
            int nextTxId = target.CashTransactions.Any() ? target.CashTransactions.Max(t => t.Id) + 1 : 1;
            target.CashTransactions.Add(new ShiftCashTransactionItem
            {
                Id = nextTxId,
                CreatedAt = DateTime.Now,
                Type = string.Equals(txType, "IN", StringComparison.OrdinalIgnoreCase) ? "IN" : "OUT",
                Amount = amount,
                Reason = ValidationUtility.Truncate(reason, 200),
                CreatedByUserId = createdByUserId,
                CreatedByName = StripRoleSuffix(createdByName),
                VoucherCode = voucherCode
            });
            await SavePosShiftSessionsAsync(context, sessions);
        }

        public static async Task<decimal> GetSuggestedOpeningCashAsync(QuanLyQuanBidaContext context)
        {
            var all = await GetPosShiftSessionsAsync(context);
            var lastClosed = all.FirstOrDefault(s => string.Equals(s.Status, "CLOSED", StringComparison.OrdinalIgnoreCase));
            if (lastClosed != null && lastClosed.LeaveForNextShift > 0)
            {
                return lastClosed.LeaveForNextShift;
            }
            return 1000000m;
        }

        public static async Task<Dictionary<int, int>> GetPaymentShiftMapAsync(QuanLyQuanBidaContext context)
        {
            return await LoadJsonStateAsync<Dictionary<int, int>>(context, PosPaymentShiftMapKey)
                   ?? new Dictionary<int, int>();
        }

        public static async Task LinkPaymentToActiveShiftAsync(QuanLyQuanBidaContext context, int invoicePaymentId)
        {
            if (invoicePaymentId <= 0) return;
            var openShift = await GetOpenPosShiftAsync(context);
            if (openShift == null) return;

            var map = await GetPaymentShiftMapAsync(context);
            map[invoicePaymentId] = openShift.Id;
            await SaveJsonStateAsync(context, PosPaymentShiftMapKey, map);
        }

        public static async Task<LiveShiftSummary> ComputeLiveShiftSummaryAsync(QuanLyQuanBidaContext context, PosShiftSessionItem? openShift)
        {
            var sum = new LiveShiftSummary();
            if (openShift == null) return sum;

            var map = await LoadJsonStateAsync<Dictionary<int, int>>(context, PosPaymentShiftMapKey)
                      ?? new Dictionary<int, int>();

            var payMethods = await context.PaymentMethods.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name);
            var safeOpenedAt = openShift.OpenedAt > DateTime.MinValue.AddMinutes(5)
                ? openShift.OpenedAt
                : DateTime.Today;
            var candidateCutoff = safeOpenedAt.AddMinutes(-1);
            var candidatePayments = await context.InvoicePayments.AsNoTracking()
                .Where(p => p.PaymentTime >= candidateCutoff)
                .ToListAsync();

            var mappedPaymentIds = map.Where(kv => kv.Value == openShift.Id).Select(kv => kv.Key).ToHashSet();
            if (mappedPaymentIds.Any())
            {
                var existingIds = candidatePayments.Select(p => p.Id).ToHashSet();
                var missingIds = mappedPaymentIds.Where(id => !existingIds.Contains(id)).ToList();
                if (missingIds.Any())
                {
                    var extraPays = await context.InvoicePayments.AsNoTracking().Where(p => missingIds.Contains(p.Id)).ToListAsync();
                    candidatePayments.AddRange(extraPays);
                }
            }

            foreach (var p in candidatePayments)
            {
                bool belongs = mappedPaymentIds.Contains(p.Id)
                               || (!map.ContainsKey(p.Id) && p.PaymentTime >= openShift.OpenedAt);
                if (!belongs) continue;

                string methodName = payMethods.TryGetValue(p.PaymentMethodId, out var mn) ? mn : "";
                switch (CustomerCodeUtility.ClassifyPaymentMethodKey(methodName))
                {
                    case "cash":
                        sum.CashSales += p.Amount;
                        break;
                    case "qr":
                        sum.VietQrSales += p.Amount;
                        break;
                    case "wallet":
                        sum.WalletSales += p.Amount;
                        break;
                    default:
                        sum.CardSales += p.Amount;
                        break;
                }
            }

            var txs = openShift.CashTransactions ?? new List<ShiftCashTransactionItem>();
            sum.OtherCashIn = txs.Where(t => string.Equals(t.Type, "IN", StringComparison.OrdinalIgnoreCase)).Sum(t => t.Amount);
            sum.OtherCashOut = txs.Where(t => string.Equals(t.Type, "OUT", StringComparison.OrdinalIgnoreCase)).Sum(t => t.Amount);
            sum.ExpectedCash = openShift.OpeningCash + sum.CashSales + sum.OtherCashIn - sum.OtherCashOut;
            return sum;
        }

        public static async Task<AttendanceRulesConfig> GetAttendanceRulesAsync(QuanLyQuanBidaContext context)
        {
            var cfg = await LoadJsonStateAsync<AttendanceRulesConfig>(context, AttendanceRulesKey)
                      ?? new AttendanceRulesConfig();
            cfg.GraceMinutes = Math.Clamp(cfg.GraceMinutes, 0, 30);
            cfg.MaxLateMinutes = Math.Clamp(cfg.MaxLateMinutes, Math.Max(cfg.GraceMinutes, 5), 120);
            cfg.LatePenaltyPerMinute = Math.Clamp(cfg.LatePenaltyPerMinute, 0m, 50000m);
            cfg.AbsencePenaltyAmount = Math.Clamp(cfg.AbsencePenaltyAmount, 0m, 2000000m);
            return cfg;
        }

        public static async Task SaveAttendanceRulesAsync(QuanLyQuanBidaContext context, AttendanceRulesConfig cfg)
        {
            cfg.GraceMinutes = Math.Clamp(cfg.GraceMinutes, 0, 30);
            cfg.MaxLateMinutes = Math.Clamp(cfg.MaxLateMinutes, Math.Max(cfg.GraceMinutes, 5), 120);
            cfg.LatePenaltyPerMinute = Math.Clamp(cfg.LatePenaltyPerMinute, 0m, 50000m);
            cfg.AbsencePenaltyAmount = Math.Clamp(cfg.AbsencePenaltyAmount, 0m, 2000000m);
            await SaveJsonStateAsync(context, AttendanceRulesKey, cfg);
        }

        public static bool IsNowInShiftWindow(DateTime now, Shift shift)
        {
            var earliest = shift.StartTime.Add(TimeSpan.FromMinutes(-60));
            var t = now.TimeOfDay;
            if (earliest <= shift.EndTime)
            {
                return t >= earliest && t <= shift.EndTime.Add(TimeSpan.FromMinutes(1));
            }
            return t >= earliest || t <= shift.EndTime.Add(TimeSpan.FromMinutes(1));
        }

        public static async Task AutoSyncOverdueSchedulesAsync(QuanLyQuanBidaContext context)
        {
            var today = DateTime.Today;
            var now = DateTime.Now;
            var rules = await GetAttendanceRulesAsync(context);
            var shifts = await context.Shifts.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s);
            var adminRoleIds = await context.Roles.AsNoTracking()
                .Where(r => r.Name == "Admin")
                .Select(r => r.Id)
                .ToListAsync();
            var adminUids = (await context.UserRoles.AsNoTracking()
                .Where(ur => adminRoleIds.Contains(ur.RoleId))
                .Select(ur => ur.UserId)
                .ToListAsync()).ToHashSet();

            var schedules = await context.WorkSchedules.AsNoTracking()
                .Where(w => w.WorkDate <= today)
                .ToListAsync();
            if (!schedules.Any()) return;

            var minPastDate = schedules.Min(w => w.WorkDate.Date);
            var tks = await context.Timekeepings.AsNoTracking()
                .Where(t => t.WorkDate >= minPastDate && t.WorkDate <= today)
                .ToListAsync();
            var openPos = await GetOpenPosShiftAsync(context);

            var metaMap = await GetScheduleMetaMapAsync(context);
            bool changed = false;

            foreach (var ws in schedules)
            {
                bool hasKey = metaMap.TryGetValue(ws.Id, out var existing);
                var meta = existing ?? new WorkScheduleMeta();
                bool isAdmin = adminUids.Contains(ws.UserId);

                if (string.Equals(meta.Status, "Đã bàn giao", StringComparison.OrdinalIgnoreCase))
                {
                    meta.Status = StatusHandedOver;
                    changed = true;
                }
                if (isAdmin && meta.EffectiveHourlyRate != 0m)
                {
                    meta.EffectiveHourlyRate = 0m;
                    changed = true;
                }

                if (meta.Status == StatusPlanned)
                {
                    shifts.TryGetValue(ws.ShiftId, out var sh);
                    var matchingTks = tks.Where(t => t.UserId == ws.UserId && t.WorkDate.Date == ws.WorkDate.Date).ToList();
                    bool hasClosedTk = matchingTks.Any(t => t.CheckOutTime != null);
                    bool hasOpenTk = matchingTks.Any(t => t.CheckOutTime == null)
                                     || (openPos != null && openPos.UserId == ws.UserId && openPos.OpenedAt.Date == ws.WorkDate.Date && openPos.ShiftId == ws.ShiftId);

                    if (hasOpenTk)
                    {
                        meta.Status = StatusActive;
                        changed = true;
                    }
                    else if (ws.WorkDate.Date < today)
                    {
                        meta.Status = hasClosedTk ? StatusHandedOver : StatusAbsent;
                        changed = true;
                    }
                    else if (ws.WorkDate.Date == today && sh != null && !isAdmin && !meta.IsSubstitute && !meta.IsLateUnlocked && !rules.DemoModeBypassTimeLock)
                    {
                        var deadline = ws.WorkDate.Date.Add(sh.StartTime).AddMinutes(rules.MaxLateMinutes);
                        if (now > deadline)
                        {
                            meta.Status = StatusAbsent;
                            changed = true;
                        }
                    }
                }

                if (!hasKey || changed)
                {
                    metaMap[ws.Id] = meta;
                }
            }

            if (changed)
            {
                await SaveScheduleMetaMapAsync(context, metaMap);
            }
        }

        public static async Task<ScheduleCheckInEvalResult> EvaluateCheckInWithScheduleGuardAsync(
            QuanLyQuanBidaContext context,
            int userId,
            string roleName,
            int? requestedShiftId,
            DateTime now,
            bool isPosOpenShift)
        {
            await AutoSyncOverdueSchedulesAsync(context);

            var rules = await GetAttendanceRulesAsync(context);
            var shifts = await context.Shifts.AsNoTracking().OrderBy(s => s.StartTime).ToListAsync();
            var today = now.Date;
            bool isAdmin = roleName.Equals("Admin", StringComparison.OrdinalIgnoreCase);
            bool isManager = roleName.Equals("Manager", StringComparison.OrdinalIgnoreCase);

            var todaySchedules = await context.WorkSchedules
                .Where(w => w.UserId == userId && w.WorkDate == today)
                .OrderBy(w => w.ShiftId)
                .ToListAsync();
            var metaMap = await GetScheduleMetaMapAsync(context);

            Shift? targetShift = requestedShiftId.HasValue
                ? shifts.FirstOrDefault(s => s.Id == requestedShiftId.Value)
                : null;

            if (targetShift == null && todaySchedules.Any())
            {
                // Ưu tiên chọn đúng ca đã phân lịch cho nhân viên có khung giờ đang mở & gần thời điểm hiện tại nhất
                var windowScheduled = todaySchedules
                    .Select(w => new { Ws = w, Sh = shifts.FirstOrDefault(s => s.Id == w.ShiftId), Meta = metaMap.GetValueOrDefault(w.Id) })
                    .Where(x => x.Sh != null && IsNowInShiftWindow(now, x.Sh) && (x.Meta == null || x.Meta.Status != StatusHandedOver))
                    .OrderBy(x => x.Meta != null && x.Meta.Status == StatusAbsent && !x.Meta.IsLateUnlocked && !x.Meta.IsSubstitute ? 1 : 0)
                    .ThenBy(x => Math.Abs((now - today.Add(x.Sh!.StartTime)).TotalMinutes))
                    .FirstOrDefault();
                if (windowScheduled != null)
                {
                    targetShift = windowScheduled.Sh;
                }
                else if (rules.DemoModeBypassTimeLock)
                {
                    var anyWs = todaySchedules.FirstOrDefault(w =>
                    {
                        var m = metaMap.GetValueOrDefault(w.Id);
                        return m == null || m.Status != StatusHandedOver;
                    }) ?? todaySchedules.First();
                    targetShift = shifts.FirstOrDefault(s => s.Id == anyWs.ShiftId);
                }
                else
                {
                    var fallbackWs = todaySchedules.FirstOrDefault(w =>
                    {
                        var m = metaMap.GetValueOrDefault(w.Id);
                        return m != null && (m.IsSubstitute || m.IsLateUnlocked) && m.Status != StatusHandedOver;
                    });
                    if (fallbackWs != null) targetShift = shifts.FirstOrDefault(s => s.Id == fallbackWs.ShiftId);
                }
            }

            targetShift ??= shifts.FirstOrDefault(s => IsNowInShiftWindow(now, s)) ?? ResolveCurrentShift(shifts, now.TimeOfDay);
            if (targetShift == null)
            {
                return new ScheduleCheckInEvalResult { Ok = false, ErrorMessage = "Không tìm thấy thông tin ca làm việc hợp lệ." };
            }

            WorkSchedule? matchedWs = todaySchedules
                .Where(w => w.ShiftId == targetShift.Id)
                .OrderByDescending(w =>
                {
                    var m = metaMap.GetValueOrDefault(w.Id);
                    return (m == null || m.Status != StatusHandedOver) ? 1 : 0;
                })
                .FirstOrDefault();

            var matchedMeta = matchedWs != null ? (metaMap.GetValueOrDefault(matchedWs.Id) ?? new WorkScheduleMeta()) : null;

            // Kiểm tra xem nhân sự có ca đã kết thúc gần đây không (VD: đã kết thúc Ca Tối rồi 03:00 mở thêm ca mới)
            var allSessions = await GetPosShiftSessionsAsync(context);
            var recentClosed = allSessions
                .Where(s => s.UserId == userId
                         && string.Equals(s.Status, "CLOSED", StringComparison.OrdinalIgnoreCase)
                         && s.ClosedAt.HasValue
                         && s.ClosedAt.Value >= now.AddHours(-16))
                .OrderByDescending(s => s.ClosedAt)
                .FirstOrDefault();
            bool hasPrevClosedShift = recentClosed != null || (matchedMeta != null && matchedMeta.Status == StatusHandedOver);
            string? prevClosedShiftName = recentClosed?.ShiftName ?? (matchedMeta?.Status == StatusHandedOver ? targetShift.Name : null);

            // HƯỚNG A — MỞ CA POS LINH HOẠT 24/7 + TỰ GẮN CỜ NGOÀI LỊCH & XẾP THẺ XẾP CHỒNG KHI KHÔNG KHỚP LỊCH
            if (isPosOpenShift)
            {
                bool isValidScheduledMatch = matchedWs != null
                    && matchedMeta != null
                    && matchedMeta.Status != StatusHandedOver
                    && (isAdmin
                        || matchedMeta.IsSubstitute
                        || matchedMeta.IsLateUnlocked
                        || rules.DemoModeBypassTimeLock
                        || (matchedMeta.Status != StatusAbsent
                            && (IsNowInShiftWindow(now, targetShift)
                                || (now <= today.Add(targetShift.StartTime) && (today.Add(targetShift.StartTime) - now).TotalMinutes <= 90))));

                if (!isValidScheduledMatch)
                {
                    var uRow = await context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
                    var rates = uRow != null
                        ? await GetStaffRatesAsync(context, new[] { uRow }, new Dictionary<int, string> { [userId] = roleName })
                        : new Dictionary<int, decimal>();
                    decimal baseRate = isAdmin ? 0m : rates.GetValueOrDefault(userId, GetDefaultBaseRate(roleName, uRow?.Username));
                    decimal effRate = ComputeEffectiveRate(baseRate, targetShift, isAdmin);
                    string cardTitle = $"Ca Đột Xuất ({now:HH:mm})";
                    string reasonText = hasPrevClosedShift && !string.IsNullOrWhiteSpace(prevClosedShiftName)
                        ? $"Sau khi đã kết thúc {prevClosedShiftName}"
                        : "Mở ca ngoài lịch phân ca";

                    var outWs = new WorkSchedule
                    {
                        UserId = userId,
                        ShiftId = targetShift.Id,
                        WorkDate = today,
                        Notes = "Ngoài lịch phân ca"
                    };
                    context.WorkSchedules.Add(outWs);
                    await context.SaveChangesAsync();

                    metaMap[outWs.Id] = new WorkScheduleMeta
                    {
                        Status = StatusActive,
                        EffectiveHourlyRate = effRate,
                        IsSubstitute = isAdmin,
                        SubstituteForName = isAdmin ? "Chủ quán trực thay" : null,
                        IsOutOfSchedule = true,
                        OutOfScheduleTitle = cardTitle,
                        OutOfScheduleReason = reasonText
                    };
                    await SaveScheduleMetaMapAsync(context, metaMap);

                    return new ScheduleCheckInEvalResult
                    {
                        Ok = true,
                        Schedule = outWs,
                        Shift = targetShift,
                        LateMinutes = 0,
                        AutoPenaltyAmount = 0m,
                        PayrollStartTime = now,
                        WasAutoSubstituteCreated = isAdmin,
                        IsOutOfSchedule = true,
                        OutOfScheduleTitle = cardTitle,
                        HasPreviousClosedShiftTodayOrRecent = hasPrevClosedShift,
                        PreviousClosedShiftName = prevClosedShiftName
                    };
                }
            }

            // 1. Ngoại lệ cho Admin khi đã có lịch trực trong ngày -> miễn kiểm tra trễ, luôn 0đ/h
            if (isAdmin)
            {
                return new ScheduleCheckInEvalResult
                {
                    Ok = true,
                    Schedule = matchedWs,
                    Shift = targetShift,
                    LateMinutes = 0,
                    AutoPenaltyAmount = 0m,
                    PayrollStartTime = now
                };
            }

            // 2. Schedule Guard cho Waiter / Tự check-in cá nhân trên /MySchedule
            if (matchedWs == null)
            {
                return new ScheduleCheckInEvalResult
                {
                    Ok = false,
                    ErrorMessage = $"Bạn không có lịch trực {targetShift.Name} hôm nay ({today:dd/MM}). Vui lòng liên hệ Quản lý nếu được điều động trực thay ca."
                };
            }

            var wsMeta = matchedMeta ?? new WorkScheduleMeta();
            bool bypassLimits = wsMeta.IsSubstitute || wsMeta.IsLateUnlocked || rules.DemoModeBypassTimeLock || (isManager && isPosOpenShift);

            if (!bypassLimits && !IsNowInShiftWindow(now, targetShift))
            {
                return new ScheduleCheckInEvalResult
                {
                    Ok = false,
                    ErrorMessage = $"Hiện tại ({now:HH:mm}) nằm ngoài khung giờ của {targetShift.Name} ({targetShift.StartTime:hh\\:mm}–{targetShift.EndTime:hh\\:mm}). Không thể vào ca trái giờ (trừ khi Quản lý xếp trực thay hoặc bật Chế độ Demo)."
                };
            }

            if (wsMeta.Status == StatusHandedOver && !rules.DemoModeBypassTimeLock)
            {
                return new ScheduleCheckInEvalResult
                {
                    Ok = false,
                    ErrorMessage = $"Ca trực {targetShift.Name} hôm nay ({today:dd/MM}) đã hoàn tất ({StatusHandedOver})."
                };
            }

            var scheduledStart = today.Add(targetShift.StartTime);
            var deadline = scheduledStart.AddMinutes(rules.MaxLateMinutes);

            if (!bypassLimits)
            {
                if (wsMeta.Status == StatusAbsent || now > deadline)
                {
                    if (wsMeta.Status != StatusAbsent)
                    {
                        wsMeta.Status = StatusAbsent;
                        metaMap[matchedWs.Id] = wsMeta;
                        await SaveScheduleMetaMapAsync(context, metaMap);
                    }
                    return new ScheduleCheckInEvalResult
                    {
                        Ok = false,
                        ErrorMessage = $"Đã quá giới hạn {rules.MaxLateMinutes} phút vào ca ({scheduledStart:HH:mm} → {deadline:HH:mm}). Hệ thống đã khóa và đánh dấu Vắng mặt — vui lòng báo Quản lý mở khóa làm bù hoặc thêm ca trực thay."
                    };
                }
            }

            // 4. Tính 4 mốc chấm công & phạt đi trễ (6-15p)
            bool earlyClamped = now < scheduledStart;
            DateTime payrollStart = earlyClamped ? scheduledStart : now;
            int lateMinutes = 0;
            decimal autoPenalty = 0m;
            string? penaltyReason = null;

            if (wsMeta.IsSubstitute || rules.DemoModeBypassTimeLock)
            {
                lateMinutes = 0;
                if (earlyClamped) payrollStart = scheduledStart;
            }
            else if (wsMeta.IsLateUnlocked)
            {
                lateMinutes = wsMeta.ManualLateMinutes ?? Math.Max(0, (int)Math.Floor((now - scheduledStart).TotalMinutes));
                payrollStart = now;
            }
            else if (now > scheduledStart)
            {
                int diffMins = (int)Math.Floor((now - scheduledStart).TotalMinutes);
                if (diffMins <= rules.GraceMinutes)
                {
                    lateMinutes = 0; // Ân hạn 5p
                }
                else
                {
                    lateMinutes = diffMins;
                    autoPenalty = Math.Round(diffMins * rules.LatePenaltyPerMinute, 0);
                    if (autoPenalty > 0m)
                    {
                        penaltyReason = $"Đi trễ {diffMins} phút {targetShift.Name} ({now:dd/MM/yyyy HH:mm}) • {diffMins}p × {rules.LatePenaltyPerMinute:N0}đ/p";
                    }
                }
            }

            return new ScheduleCheckInEvalResult
            {
                Ok = true,
                Schedule = matchedWs,
                Shift = targetShift,
                LateMinutes = lateMinutes,
                AutoPenaltyAmount = autoPenalty,
                PenaltyReason = penaltyReason,
                IsEarlyClamped = earlyClamped,
                PayrollStartTime = payrollStart
            };
        }

        public static async Task<Timekeeping> ApplyCheckInOutcomeAsync(
            QuanLyQuanBidaContext context,
            int userId,
            string displayName,
            DateTime now,
            ScheduleCheckInEvalResult eval)
        {
            if (eval.Schedule != null)
            {
                var metaMap = await GetScheduleMetaMapAsync(context);
                var meta = metaMap.TryGetValue(eval.Schedule.Id, out var existing) ? existing : new WorkScheduleMeta();
                meta.Status = StatusActive;
                metaMap[eval.Schedule.Id] = meta;
                await SaveScheduleMetaMapAsync(context, metaMap);
            }

            var existingOpenTk = await context.Timekeepings
                .FirstOrDefaultAsync(t => t.UserId == userId && t.WorkDate == now.Date && t.CheckOutTime == null);

            if (existingOpenTk == null)
            {
                existingOpenTk = new Timekeeping
                {
                    UserId = userId,
                    WorkDate = now.Date,
                    CheckInTime = now,
                    LateMinutes = eval.LateMinutes
                };
                context.Timekeepings.Add(existingOpenTk);
                await context.SaveChangesAsync();
            }

            if (eval.IsOutOfSchedule || eval.Schedule != null)
            {
                var tkMetaMap = await GetTimekeepingMetaMapAsync(context);
                tkMetaMap[existingOpenTk.Id] = new TimekeepingExtraMeta
                {
                    WorkScheduleId = eval.Schedule?.Id,
                    IsOutOfSchedule = eval.IsOutOfSchedule,
                    OutOfScheduleLabel = eval.IsOutOfSchedule ? (eval.OutOfScheduleTitle ?? $"Ngoài lịch ({now:HH:mm})") : null
                };
                await SaveTimekeepingMetaMapAsync(context, tkMetaMap);
            }

            if (eval.AutoPenaltyAmount > 0m && !string.IsNullOrWhiteSpace(eval.PenaltyReason))
            {
                var existingPens = await GetPenaltiesAsync(context, userId, now.Month, now.Year);
                bool alreadyFined = eval.Schedule != null
                    ? existingPens.Any(p => p.WorkScheduleId == eval.Schedule.Id && p.SourceType == "Đi trễ vào ca")
                    : existingPens.Any(p => p.CreatedAt.Date == now.Date && p.SourceType == "Đi trễ vào ca");

                if (!alreadyFined)
                {
                    await AddPenaltyAsync(context, new StaffPenaltyItem
                    {
                        UserId = userId,
                        StaffName = StripRoleSuffix(displayName),
                        SalaryMonth = now.Month,
                        SalaryYear = now.Year,
                        Amount = eval.AutoPenaltyAmount,
                        SourceType = "Đi trễ vào ca",
                        WorkScheduleId = eval.Schedule?.Id,
                        Reason = eval.PenaltyReason,
                        CreatedByName = "Hệ thống tự động",
                        CreatedAt = now,
                        IsSettled = false
                    });
                }
            }

            return existingOpenTk;
        }

        private const string TimekeepingMetaKey = "TIMEKEEPING_META_V1";

        public static async Task<Dictionary<int, TimekeepingExtraMeta>> GetTimekeepingMetaMapAsync(QuanLyQuanBidaContext context)
        {
            return await LoadJsonStateAsync<Dictionary<int, TimekeepingExtraMeta>>(context, TimekeepingMetaKey)
                   ?? new Dictionary<int, TimekeepingExtraMeta>();
        }

        public static async Task SaveTimekeepingMetaMapAsync(QuanLyQuanBidaContext context, Dictionary<int, TimekeepingExtraMeta> map)
        {
            await SaveJsonStateAsync(context, TimekeepingMetaKey, map);
        }

        public static async Task<decimal> ComputeClampedWorkHoursAsync(
            QuanLyQuanBidaContext context,
            Timekeeping tk,
            DateTime checkOut)
        {
            DateTime effectiveStart = tk.CheckInTime;
            var dayScheds = await context.WorkSchedules.AsNoTracking()
                .Where(w => w.UserId == tk.UserId && w.WorkDate == tk.WorkDate.Date)
                .ToListAsync();
            if (dayScheds.Any())
            {
                var shifts = await context.Shifts.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s);
                foreach (var ws in dayScheds)
                {
                    if (!shifts.TryGetValue(ws.ShiftId, out var sh)) continue;
                    var schedStart = tk.WorkDate.Date.Add(sh.StartTime);
                    // Đến sớm trước giờ vào ca tối đa 90 phút -> chốt giờ tính lương từ đúng giờ mở ca (không cộng tiền đi sớm)
                    if (tk.CheckInTime < schedStart && (schedStart - tk.CheckInTime).TotalMinutes <= 90)
                    {
                        effectiveStart = schedStart;
                        break;
                    }
                }
            }

            if (checkOut <= effectiveStart) return 0m;
            return Math.Min(99.99m, Math.Round((decimal)(checkOut - effectiveStart).TotalHours, 2));
        }

        public static async Task<decimal?> SyncTimekeepingOnCloseShiftAsync(
            QuanLyQuanBidaContext context,
            int shiftOwnerUserId,
            DateTime closedAt)
        {
            var openTk = await context.Timekeepings
                .Where(t => t.UserId == shiftOwnerUserId && t.WorkDate >= closedAt.Date.AddDays(-2) && t.CheckOutTime == null)
                .OrderByDescending(t => t.CheckInTime)
                .FirstOrDefaultAsync();
            if (openTk == null) return null;

            openTk.CheckOutTime = closedAt;
            openTk.WorkHours = await ComputeClampedWorkHoursAsync(context, openTk, closedAt);
            openTk.EarlyLeaveMinutes = 0;
            await context.SaveChangesAsync();
            return openTk.WorkHours;
        }

        public static async Task SyncScheduleOnOpenShiftAsync(QuanLyQuanBidaContext context, int userId, int? shiftId = null)
        {
            var maxDate = DateTime.Today;
            var schedules = await context.WorkSchedules
                .Where(w => w.UserId == userId && w.WorkDate == maxDate && (!shiftId.HasValue || w.ShiftId == shiftId.Value))
                .ToListAsync();
            if (!schedules.Any()) return;

            var metaMap = await GetScheduleMetaMapAsync(context);
            bool changed = false;
            foreach (var ws in schedules)
            {
                var meta = metaMap.TryGetValue(ws.Id, out var existing) ? existing : new WorkScheduleMeta();
                if (meta.Status == StatusPlanned)
                {
                    meta.Status = StatusActive;
                    metaMap[ws.Id] = meta;
                    changed = true;
                }
            }
            if (changed) await SaveScheduleMetaMapAsync(context, metaMap);
        }

        /// <summary>
        /// Đồng bộ tuyệt đối lịch trực trên Ma trận Tuần khi Kết thúc ca POS (xử lý cả trường hợp qua 0h đêm).
        /// Không bao giờ ghi đè Notes kế hoạch của WorkSchedules.
        /// </summary>
        public static async Task SyncScheduleOnCloseShiftAsync(QuanLyQuanBidaContext context, int shiftOwnerUserId, int operatorUserId, int? activeScheduleId = null)
        {
            var minDate = DateTime.Today.AddDays(-2);
            var maxDate = DateTime.Today;
            var targetUserIds = new HashSet<int> { shiftOwnerUserId };
            if (operatorUserId > 0) targetUserIds.Add(operatorUserId);

            var schedules = await context.WorkSchedules
                .Where(w => targetUserIds.Contains(w.UserId) && w.WorkDate >= minDate && w.WorkDate <= maxDate)
                .ToListAsync();
            if (!schedules.Any()) return;

            var metaMap = await GetScheduleMetaMapAsync(context);
            bool changed = false;
            foreach (var ws in schedules)
            {
                var meta = metaMap.TryGetValue(ws.Id, out var existing) ? existing : new WorkScheduleMeta();
                bool matchesActive = activeScheduleId.HasValue
                    ? (ws.Id == activeScheduleId.Value || meta.Status == StatusActive)
                    : (meta.Status == StatusActive || (ws.WorkDate.Date == maxDate && meta.Status == StatusPlanned && ws.UserId == shiftOwnerUserId));
                if (matchesActive && meta.Status != StatusHandedOver)
                {
                    meta.Status = StatusHandedOver;
                    metaMap[ws.Id] = meta;
                    changed = true;
                }
            }
            if (changed) await SaveScheduleMetaMapAsync(context, metaMap);
        }

        public static async Task<List<StaffPenaltyItem>> GetPenaltiesAsync(
            QuanLyQuanBidaContext context,
            int? userId = null,
            int? month = null,
            int? year = null)
        {
            var list = await LoadJsonStateAsync<List<StaffPenaltyItem>>(context, StaffPenaltiesKey)
                       ?? new List<StaffPenaltyItem>();
            if (userId.HasValue && userId.Value > 0)
                list = list.Where(p => p.UserId == userId.Value).ToList();
            if (month.HasValue && month.Value > 0)
                list = list.Where(p => p.SalaryMonth == month.Value).ToList();
            if (year.HasValue && year.Value > 0)
                list = list.Where(p => p.SalaryYear == year.Value).ToList();
            return list.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).ToList();
        }

        public static async Task AddPenaltyAsync(QuanLyQuanBidaContext context, StaffPenaltyItem item)
        {
            var list = await LoadJsonStateAsync<List<StaffPenaltyItem>>(context, StaffPenaltiesKey)
                       ?? new List<StaffPenaltyItem>();
            item.Id = list.Any() ? list.Max(x => x.Id) + 1 : 1;
            list.Add(item);
            await SaveJsonStateAsync(context, StaffPenaltiesKey, list);
        }

        public static async Task<decimal> GetPendingMonthlyPenaltyAmountAsync(QuanLyQuanBidaContext context, int userId, int month, int year)
        {
            var list = await GetPenaltiesAsync(context, userId, month, year);
            return list.Where(p => !p.IsSettled).Sum(p => p.Amount);
        }

        public static int ComputeOvertimeMinutesAfterMidnight(DateTime workDate, DateTime checkIn, DateTime? checkOut)
        {
            if (!checkOut.HasValue) return 0;
            var midnightCutoff = workDate.Date.AddDays(1);
            if (checkOut.Value <= midnightCutoff || checkIn >= midnightCutoff) return 0;
            return Math.Max(0, (int)Math.Round((checkOut.Value - midnightCutoff).TotalMinutes));
        }

        public static string FormatOvertimeDuration(int overtimeMinutes)
        {
            if (overtimeMinutes <= 0) return "";
            int h = overtimeMinutes / 60;
            int m = overtimeMinutes % 60;
            return h > 0 ? $"+{h}h{m:00}p tăng ca sau 23:59" : $"+{m}p tăng ca sau 23:59";
        }

        public static async Task MarkPenaltiesSettledAsync(QuanLyQuanBidaContext context, int userId, int month, int year)
        {
            var list = await LoadJsonStateAsync<List<StaffPenaltyItem>>(context, StaffPenaltiesKey)
                       ?? new List<StaffPenaltyItem>();
            bool changed = false;
            foreach (var p in list.Where(x => x.UserId == userId && x.SalaryMonth == month && x.SalaryYear == year && !x.IsSettled))
            {
                p.IsSettled = true;
                changed = true;
            }
            if (changed) await SaveJsonStateAsync(context, StaffPenaltiesKey, list);
        }

        public static async Task UnsettlePenaltiesAsync(QuanLyQuanBidaContext context, int userId, int month, int year)
        {
            var list = await LoadJsonStateAsync<List<StaffPenaltyItem>>(context, StaffPenaltiesKey)
                       ?? new List<StaffPenaltyItem>();
            bool changed = false;
            foreach (var p in list.Where(x => x.UserId == userId && x.SalaryMonth == month && x.SalaryYear == year && x.IsSettled))
            {
                p.IsSettled = false;
                changed = true;
            }
            if (changed) await SaveJsonStateAsync(context, StaffPenaltiesKey, list);
        }

        public static async Task<(int RemovedCount, decimal RemovedAmount)> RemoveUnsettledPenaltiesByScheduleAsync(
            QuanLyQuanBidaContext context,
            int workScheduleId)
        {
            var list = await LoadJsonStateAsync<List<StaffPenaltyItem>>(context, StaffPenaltiesKey)
                       ?? new List<StaffPenaltyItem>();
            var toRemove = list.Where(p => p.WorkScheduleId == workScheduleId && !p.IsSettled).ToList();
            if (!toRemove.Any()) return (0, 0m);

            decimal removedAmt = toRemove.Sum(p => p.Amount);
            int removedCount = toRemove.Count;
            list.RemoveAll(p => p.WorkScheduleId == workScheduleId && !p.IsSettled);
            await SaveJsonStateAsync(context, StaffPenaltiesKey, list);
            return (removedCount, removedAmt);
        }

        public static async Task<(bool Ok, string Message)> ResolveShiftShortageAsync(
            QuanLyQuanBidaContext context,
            int sessionId,
            string decision,
            string resolverName)
        {
            var sessions = await GetPosShiftSessionsAsync(context);
            var target = sessions.FirstOrDefault(s => s.Id == sessionId);
            if (target == null || !string.Equals(target.Status, "CLOSED", StringComparison.OrdinalIgnoreCase))
                return (false, "Không tìm thấy phiếu kết ca hợp lệ.");
            if (target.Variance >= 0)
                return (false, "Ca này không phát sinh hụt két tiền mặt.");
            if (target.ReconciliationStatus != "Chờ duyệt hụt két")
                return (false, $"Phiếu ca #{sessionId} đã được xử lý trước đó ({target.ReconciliationStatus}).");

            target.ResolvedByName = resolverName;
            target.ResolvedAt = DateTime.Now;

            if (string.Equals(decision, "PENALTY", StringComparison.OrdinalIgnoreCase))
            {
                decimal absShort = Math.Abs(target.Variance);
                target.ReconciliationStatus = "Đã phạt trừ lương";
                await SavePosShiftSessionsAsync(context, sessions);

                var dt = target.ClosedAt ?? target.OpenedAt;
                await AddPenaltyAsync(context, new StaffPenaltyItem
                {
                    UserId = target.UserId,
                    StaffName = target.StaffName,
                    SalaryMonth = dt.Month,
                    SalaryYear = dt.Year,
                    Amount = absShort,
                    SourceType = "Hụt két kết ca",
                    ShiftSessionId = target.Id,
                    Reason = $"Hụt két {target.ShiftName} ({target.OpenedAt:dd/MM}): {target.CloseNotes}",
                    CreatedByName = resolverName,
                    CreatedAt = DateTime.Now,
                    IsSettled = false
                });
                return (true, $"Đã lập phiếu phạt trừ lương {absShort:N0}đ cho {target.StaffName} (đồng bộ sang Bảng Lương T{dt.Month}/{dt.Year}).");
            }
            else
            {
                target.ReconciliationStatus = "Đã bỏ qua";
                await SavePosShiftSessionsAsync(context, sessions);
                return (true, $"Đã xác nhận bỏ qua / khớp sổ cho phiếu ca #{sessionId} của {target.StaffName}.");
            }
        }

        public static async Task<List<ShiftHandoverLogItem>> GetHandoverLogsAsync(QuanLyQuanBidaContext context)
        {
            var logs = await LoadJsonStateAsync<List<ShiftHandoverLogItem>>(context, HandoverLogsStateKey)
                       ?? new List<ShiftHandoverLogItem>();
            return logs.OrderByDescending(x => x.HandoverTime).ThenByDescending(x => x.Id).ToList();
        }

        public static void EnsureCleanStaffAndScheduleData(QuanLyQuanBidaContext context)
        {
            EnsureCleanStaffAndScheduleDataAsync(context).GetAwaiter().GetResult();
        }

        public static async Task EnsureCleanStaffAndScheduleDataAsync(QuanLyQuanBidaContext context)
        {
            // 1. Làm sạch tiêu đề AiSessions nếu còn dính mẫu "Hỗ trợ nhanh (Tên...)"
            var badSessions = await context.AiSessions
                .Where(s => s.Title.StartsWith("Hỗ trợ nhanh (") || s.Title.Contains("cho khách Đào Ngọc Giang"))
                .ToListAsync();
            foreach (var s in badSessions)
            {
                s.Title = s.Title.StartsWith("Hỗ trợ nhanh (", StringComparison.OrdinalIgnoreCase)
                    ? "Hỗ trợ vận hành nhanh"
                    : "Tư vấn bàn & đặt chỗ VIP theo khung giờ";
            }

            if (!await context.AiStates.AnyAsync(a => a.AiSessionId == null && a.StateKey == StaffCleanFlagKey))
            {
                var users = await context.Users.ToListAsync();
                foreach (var u in users)
                {
                    if (!string.IsNullOrWhiteSpace(u.FullName))
                    {
                        var cleaned = StripRoleSuffix(u.FullName);
                        if (!string.IsNullOrWhiteSpace(cleaned) && cleaned != u.FullName)
                            u.FullName = cleaned;
                    }
                }

                var roles = await context.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name);
                var userRoles = await context.UserRoles.AsNoTracking().ToListAsync();
                var userRoleMap = userRoles.GroupBy(ur => ur.UserId).ToDictionary(g => g.Key, g => roles.TryGetValue(g.First().RoleId, out var rn) ? rn : "");
                var rates = await GetStaffRatesAsync(context, users, userRoleMap);
                await SaveJsonStateAsync(context, StaffRatesStateKey, rates);

                var schedules = await context.WorkSchedules.OrderBy(w => w.Id).ToListAsync();
                var shifts = await context.Shifts.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s);
                var userDict = users.ToDictionary(u => u.Id, u => u.FullName);
                var metaMap = await GetScheduleMetaMapAsync(context);
                var handovers = await LoadJsonStateAsync<List<ShiftHandoverLogItem>>(context, HandoverLogsStateKey)
                                ?? new List<ShiftHandoverLogItem>();
                int nextLogId = handovers.Any() ? handovers.Max(x => x.Id) + 1 : 1;

                foreach (var ws in schedules)
                {
                    shifts.TryGetValue(ws.ShiftId, out var sh);
                    bool isAdminWs = userRoleMap.TryGetValue(ws.UserId, out var rWs) && rWs.Equals("Admin", StringComparison.OrdinalIgnoreCase);
                    decimal baseRate = rates.TryGetValue(ws.UserId, out var br) ? br : (isAdminWs ? 0m : 25000m);
                    decimal effRate = ComputeEffectiveRate(baseRate, sh, isAdminWs);

                    string status = StatusPlanned;
                    if (!string.IsNullOrWhiteSpace(ws.Notes) &&
                        (ws.Notes.Contains("Bàn giao ca", StringComparison.OrdinalIgnoreCase) ||
                         ws.Notes.Contains("Két thực đếm", StringComparison.OrdinalIgnoreCase)))
                    {
                        decimal declaredCash = 0m;
                        var cashMatch = Regex.Match(ws.Notes, @"Két thực đếm:\s*([\d\.,]+)", RegexOptions.IgnoreCase);
                        if (cashMatch.Success)
                        {
                            var digits = Regex.Replace(cashMatch.Groups[1].Value, @"[^\d]", "");
                            decimal.TryParse(digits, NumberStyles.Any, CultureInfo.InvariantCulture, out declaredCash);
                        }

                        string staffName = userDict.TryGetValue(ws.UserId, out var sn) ? sn : $"NV #{ws.UserId}";
                        handovers.Add(new ShiftHandoverLogItem
                        {
                            Id = nextLogId++,
                            HandoverTime = ws.WorkDate.Date.AddHours(23).AddMinutes(45),
                            ShiftId = ws.ShiftId,
                            ShiftName = sh?.Name ?? $"Ca #{ws.ShiftId}",
                            OutgoingUserId = ws.UserId,
                            OutgoingStaffName = staffName,
                            IncomingUserId = ws.UserId,
                            IncomingStaffName = staffName,
                            SystemCashRevenue = declaredCash,
                            CashDeclared = declaredCash,
                            Notes = "Đã tách từ ghi chú giao ca cũ"
                        });

                        ws.Notes = "Trực vận hành theo kế hoạch tuần";
                        status = StatusHandedOver;
                    }
                    else if (ws.WorkDate.Date < DateTime.Today)
                    {
                        status = StatusHandedOver;
                    }

                    if (!metaMap.ContainsKey(ws.Id))
                    {
                        metaMap[ws.Id] = new WorkScheduleMeta
                        {
                            Status = status,
                            EffectiveHourlyRate = effRate
                        };
                    }
                }

                await SaveJsonStateAsync(context, ScheduleMetaStateKey, metaMap);
                await SaveJsonStateAsync(context, HandoverLogsStateKey, handovers);

                context.AiStates.Add(new AiState
                {
                    AiSessionId = null,
                    StateKey = StaffCleanFlagKey,
                    StateValue = DateTime.Now.ToString("O"),
                    UpdatedAt = DateTime.Now
                });
                await context.SaveChangesAsync();
            }

            // 2. Chuẩn hóa CHỈ CÒN 2 CA (Ca Sáng & Ca Tối) + Di cư lịch sử bàn giao sang POS_SHIFT_SESSIONS_V1
            if (!await context.AiStates.AnyAsync(a => a.AiSessionId == null && a.StateKey == TwoShiftsOnlyFlagKey))
            {
                var allShifts = await context.Shifts.OrderBy(s => s.Id).ToListAsync();
                var morningShift = allShifts.FirstOrDefault(s => s.Name.Contains("Sáng", StringComparison.OrdinalIgnoreCase));
                var eveningShift = allShifts.FirstOrDefault(s => s.Name.Contains("Chiều", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("Tối", StringComparison.OrdinalIgnoreCase));
                var nightShifts = allShifts.Where(s => s.Name.Contains("Đêm", StringComparison.OrdinalIgnoreCase)).ToList();

                if (morningShift != null)
                {
                    morningShift.Name = "Ca Sáng";
                    morningShift.StartTime = new TimeSpan(8, 0, 0);
                    morningShift.EndTime = new TimeSpan(15, 59, 0);
                }
                if (eveningShift != null)
                {
                    eveningShift.Name = "Ca Tối";
                    eveningShift.StartTime = new TimeSpan(16, 0, 0);
                    eveningShift.EndTime = new TimeSpan(23, 59, 0);
                }

                if (nightShifts.Any())
                {
                    var nightIds = nightShifts.Select(s => s.Id).ToHashSet();
                    var fallbackShiftId = eveningShift?.Id ?? morningShift?.Id ?? 1;
                    var nightScheds = await context.WorkSchedules.Where(w => nightIds.Contains(w.ShiftId)).ToListAsync();
                    foreach (var w in nightScheds)
                    {
                        bool dupExists = await context.WorkSchedules.AnyAsync(x => x.Id != w.Id && x.UserId == w.UserId && x.WorkDate == w.WorkDate && x.ShiftId == fallbackShiftId);
                        if (dupExists)
                            _context_RemoveScheduleSafely(context, w);
                        else
                            w.ShiftId = fallbackShiftId;
                    }
                    await context.SaveChangesAsync();
                    context.Shifts.RemoveRange(nightShifts);
                }
                await context.SaveChangesAsync();

                // Di cư các bản ghi SHIFT_HANDOVER_LOGS_V1 sang POS_SHIFT_SESSIONS_V1
                var sessions = await GetPosShiftSessionsAsync(context);
                if (!sessions.Any())
                {
                    var oldHandovers = await GetHandoverLogsAsync(context);
                    var roles = await context.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name);
                    var userRoles = await context.UserRoles.AsNoTracking().ToListAsync();
                    var uRoleMap = userRoles.GroupBy(ur => ur.UserId).ToDictionary(g => g.Key, g => roles.TryGetValue(g.First().RoleId, out var rn) ? rn : "");
                    int sidSeq = 1;
                    foreach (var ho in oldHandovers.OrderBy(h => h.HandoverTime))
                    {
                        string sName = ho.ShiftName.Contains("Sáng", StringComparison.OrdinalIgnoreCase) ? "Ca Sáng" : "Ca Tối";
                        string sWin = sName == "Ca Sáng" ? "08:00 - 15:59" : "16:00 - 23:59";
                        decimal openCash = 1000000m;
                        decimal cashSales = Math.Max(0m, ho.SystemCashRevenue - openCash);
                        decimal expected = openCash + cashSales;
                        decimal variance = ho.CashDeclared - expected;
                        sessions.Add(new PosShiftSessionItem
                        {
                            Id = sidSeq++,
                            ShiftId = ho.ShiftId == 1 ? 1 : (eveningShift?.Id ?? 2),
                            ShiftName = sName,
                            ShiftWindow = sWin,
                            UserId = ho.OutgoingUserId,
                            StaffName = StripRoleSuffix(ho.OutgoingStaffName),
                            RoleName = uRoleMap.GetValueOrDefault(ho.OutgoingUserId, "Manager"),
                            OpenedAt = ho.HandoverTime.AddHours(-7),
                            OpeningCash = openCash,
                            Status = "CLOSED",
                            ClosedAt = ho.HandoverTime,
                            ClosedByUserId = ho.OutgoingUserId,
                            ClosedByName = StripRoleSuffix(ho.OutgoingStaffName),
                            IsForceClosed = false,
                            CashSales = cashSales,
                            VietQrSales = 0m,
                            CardSales = 0m,
                            OtherCashIn = 0m,
                            OtherCashOut = 0m,
                            ExpectedCash = expected,
                            ActualCash = ho.CashDeclared,
                            Variance = variance,
                            LeaveForNextShift = 1000000m,
                            CloseNotes = string.IsNullOrWhiteSpace(ho.Notes) ? "Chốt ca theo đối soát quầy" : ho.Notes,
                            ReconciliationStatus = variance == 0 ? "Khớp két" : (variance > 0 ? "Thừa két" : "Chờ duyệt hụt két")
                        });
                    }
                    if (sessions.Any())
                    {
                        await SavePosShiftSessionsAsync(context, sessions);
                    }
                }

                // Đồng bộ mọi WorkSchedule đang bị kẹt từ các ngày trước sang Đã bàn giao
                var metaMap = await GetScheduleMetaMapAsync(context);
                var allUsers = await context.Users.AsNoTracking().ToListAsync();
                var roleNames = await context.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name);
                var urList = await context.UserRoles.AsNoTracking().ToListAsync();
                var uRole = urList.GroupBy(ur => ur.UserId).ToDictionary(g => g.Key, g => roleNames.TryGetValue(g.First().RoleId, out var rn) ? rn : "");
                var rates = await GetStaffRatesAsync(context, allUsers, uRole);
                await SaveJsonStateAsync(context, StaffRatesStateKey, rates);

                context.AiStates.Add(new AiState
                {
                    AiSessionId = null,
                    StateKey = TwoShiftsOnlyFlagKey,
                    StateValue = DateTime.Now.ToString("O"),
                    UpdatedAt = DateTime.Now
                });
                await context.SaveChangesAsync();
            }

            // 3. Đồng bộ lại khung giờ chuẩn 2 ca: Ca Sáng (08:00 - 15:59) & Ca Tối (16:00 - 23:59) cho DB Shifts + POS_SHIFT_SESSIONS_V1
            if (!await context.AiStates.AnyAsync(a => a.AiSessionId == null && a.StateKey == ShiftWindow1559FlagKey))
            {
                var curShifts = await context.Shifts.OrderBy(s => s.Id).ToListAsync();
                foreach (var sh in curShifts)
                {
                    if (sh.Name.Contains("Sáng", StringComparison.OrdinalIgnoreCase))
                    {
                        sh.Name = "Ca Sáng";
                        sh.StartTime = new TimeSpan(8, 0, 0);
                        sh.EndTime = new TimeSpan(15, 59, 0);
                    }
                    else if (sh.Name.Contains("Tối", StringComparison.OrdinalIgnoreCase) || sh.Name.Contains("Chiều", StringComparison.OrdinalIgnoreCase))
                    {
                        sh.Name = "Ca Tối";
                        sh.StartTime = new TimeSpan(16, 0, 0);
                        sh.EndTime = new TimeSpan(23, 59, 0);
                    }
                }

                var sessions = await GetPosShiftSessionsAsync(context);
                bool sessChanged = false;
                foreach (var s in sessions)
                {
                    string expectedWin = s.ShiftName.Contains("Sáng", StringComparison.OrdinalIgnoreCase) ? "08:00 - 15:59" : "16:00 - 23:59";
                    if (!string.Equals(s.ShiftWindow, expectedWin, StringComparison.Ordinal))
                    {
                        s.ShiftWindow = expectedWin;
                        sessChanged = true;
                    }
                }
                if (sessChanged)
                {
                    await SavePosShiftSessionsAsync(context, sessions);
                }

                context.AiStates.Add(new AiState
                {
                    AiSessionId = null,
                    StateKey = ShiftWindow1559FlagKey,
                    StateValue = DateTime.Now.ToString("O"),
                    UpdatedAt = DateTime.Now
                });
                await context.SaveChangesAsync();
            }
            else if (context.ChangeTracker.HasChanges())
            {
                await context.SaveChangesAsync();
            }

            // 4. Chuẩn hóa Admin = 0đ/giờ, chuyển "Đã bàn giao" -> "Đã kết thúc ca" & đồng bộ ca quá hạn -> Vắng mặt
            const string adminZeroFlagKey = "ADMIN_ZERO_RATE_AND_COMPLETED_V1";
            if (!await context.AiStates.AnyAsync(a => a.AiSessionId == null && a.StateKey == adminZeroFlagKey))
            {
                var allUsers = await context.Users.AsNoTracking().ToListAsync();
                var roleNames = await context.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name);
                var urList = await context.UserRoles.AsNoTracking().ToListAsync();
                var uRole = urList.GroupBy(ur => ur.UserId).ToDictionary(g => g.Key, g => roleNames.TryGetValue(g.First().RoleId, out var rn) ? rn : "");
                var rates = await GetStaffRatesAsync(context, allUsers, uRole);
                await SaveJsonStateAsync(context, StaffRatesStateKey, rates);

                var metaMap = await GetScheduleMetaMapAsync(context);
                await SaveScheduleMetaMapAsync(context, metaMap);
                await AutoSyncOverdueSchedulesAsync(context);

                context.AiStates.Add(new AiState
                {
                    AiSessionId = null,
                    StateKey = adminZeroFlagKey,
                    StateValue = DateTime.Now.ToString("O"),
                    UpdatedAt = DateTime.Now
                });
                await context.SaveChangesAsync();
            }
        }

        private static void _context_RemoveScheduleSafely(QuanLyQuanBidaContext context, WorkSchedule w)
        {
            context.WorkSchedules.Remove(w);
        }

        private static async Task<T?> LoadJsonStateAsync<T>(QuanLyQuanBidaContext context, string key)
        {
            var row = await context.AiStates.AsNoTracking()
                .FirstOrDefaultAsync(s => s.AiSessionId == null && s.StateKey == key);
            if (row == null || string.IsNullOrWhiteSpace(row.StateValue)) return default;
            try
            {
                return JsonSerializer.Deserialize<T>(row.StateValue, JsonOpts);
            }
            catch
            {
                return default;
            }
        }

        private static async Task SaveJsonStateAsync<T>(QuanLyQuanBidaContext context, string key, T value)
        {
            using var _ = await StateLockUtility.AcquireAsync(key);
            var row = await context.AiStates
                .FirstOrDefaultAsync(s => s.AiSessionId == null && s.StateKey == key);
            string json = JsonSerializer.Serialize(value, JsonOpts);
            if (row == null)
            {
                context.AiStates.Add(new AiState
                {
                    AiSessionId = null,
                    StateKey = key,
                    StateValue = json,
                    UpdatedAt = DateTime.Now
                });
            }
            else
            {
                row.StateValue = json;
                row.UpdatedAt = DateTime.Now;
            }
            await context.SaveChangesAsync();
        }
    }
}
