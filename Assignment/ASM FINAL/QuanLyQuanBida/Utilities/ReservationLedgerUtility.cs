using Microsoft.EntityFrameworkCore;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace QuanLyQuanBida.Utilities
{
    /// <summary>
    /// Lưu vết xác thực cọc thật &amp; nhật ký xử lý đặt bàn đồng bộ trong AiStates (Key = RESERVATION_META_V1 / RESERVATION_AUDIT_V1).
    /// Tuyệt đối không xác nhận "Đã cọc" nếu chưa có giao dịch xác thực vào sổ.
    /// </summary>
    public class ReservationMetaItem
    {
        public int ReservationId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public bool DepositRequired { get; set; }
        public decimal RequiredDepositAmount { get; set; }
        public bool DepositVerified { get; set; }
        public decimal VerifiedDepositAmount { get; set; }
        public string DepositMethod { get; set; } = "";
        public string DepositTxnCode { get; set; } = "";
        public DateTime? DepositVerifiedAt { get; set; }
        public string? VerifiedByStaff { get; set; }
        public int DepositShiftId { get; set; }
        public string BookingSource { get; set; } = "Web Khách";
        public string? Notes { get; set; }
        public int? LinkedInvoiceId { get; set; }
        public int? ForfeitInvoiceId { get; set; }
        public int? RefundVoucherId { get; set; }
    }

    public class ReservationAuditEntry
    {
        public int ReservationId { get; set; }
        public string TableName { get; set; } = "";
        public string CustomerName { get; set; } = "";
        public string Action { get; set; } = "";
        public string StaffName { get; set; } = "";
        public DateTime Timestamp { get; set; } = DateTime.Now;
        public string Reason { get; set; } = "";
        public string DepositHandling { get; set; } = "";
    }

    public static class ReservationLedgerUtility
    {
        public const decimal StandardDepositAmount = 50000m;
        public const int NoDepositGraceMinutes = 15;
        public const int DepositedGraceMinutes = 20;
        public const int PreArrivalWarningMinutes = 30;
        public const int PendingPaymentExpireMinutes = 15;

        private const string MetaStateKey = "RESERVATION_META_V1";
        private const string AuditStateKey = "RESERVATION_AUDIT_V1";
        private const string PosPaymentShiftMapKey = "POS_PAYMENT_SHIFT_MAP_V1";

        public static bool IsPeakDepositRequired(DateTime arrivalTime)
        {
            bool isWeekend = arrivalTime.DayOfWeek == DayOfWeek.Saturday || arrivalTime.DayOfWeek == DayOfWeek.Sunday;
            bool isEveningShift = arrivalTime.Hour >= 16 || arrivalTime.Hour < 5;
            return isWeekend || isEveningShift;
        }

        public static string GetPeakReasonLabel(DateTime arrivalTime)
        {
            bool isWeekend = arrivalTime.DayOfWeek == DayOfWeek.Saturday || arrivalTime.DayOfWeek == DayOfWeek.Sunday;
            bool isEveningShift = arrivalTime.Hour >= 16 || arrivalTime.Hour < 5;
            if (isWeekend && isEveningShift) return "Cuối tuần (T7/CN) • Ca Tối (16:00 - 23:59)";
            if (isWeekend) return "Cuối tuần (Thứ 7 / Chủ Nhật cả ngày)";
            if (isEveningShift) return "Khung giờ Ca Tối (16:00 - 23:59)";
            return "Khung giờ thường (T2–T6 ban ngày)";
        }

        public static int GetGraceMinutes(bool hasVerifiedDeposit)
            => hasVerifiedDeposit ? DepositedGraceMinutes : NoDepositGraceMinutes;

        public static bool HasVerifiedDeposit(Reservation r, ReservationMetaItem? meta)
        {
            if (meta != null)
            {
                return meta.DepositVerified && meta.VerifiedDepositAmount > 0m;
            }
            // Dữ liệu seed cũ (không có meta): chỉ coi là có cọc nếu status == "Đã đặt cọc" và Deposit > 0
            return string.Equals(r.Status, "Đã đặt cọc", StringComparison.OrdinalIgnoreCase) && r.Deposit > 0m;
        }

        public static decimal GetVerifiedDepositAmount(Reservation r, ReservationMetaItem? meta)
        {
            if (!HasVerifiedDeposit(r, meta)) return 0m;
            return meta != null && meta.VerifiedDepositAmount > 0m ? meta.VerifiedDepositAmount : r.Deposit;
        }

        public static bool IsActiveHoldStatus(string? status)
            => string.Equals(status, "Chờ xác nhận", StringComparison.OrdinalIgnoreCase)
               || string.Equals(status, "Đã xác nhận", StringComparison.OrdinalIgnoreCase)
               || string.Equals(status, "Đã đặt cọc", StringComparison.OrdinalIgnoreCase);

        public static async Task<Dictionary<int, ReservationMetaItem>> GetMetaMapAsync(QuanLyQuanBidaContext context)
        {
            var row = await context.AiStates.AsNoTracking()
                .FirstOrDefaultAsync(s => s.AiSessionId == null && s.StateKey == MetaStateKey);
            if (row == null || string.IsNullOrWhiteSpace(row.StateValue))
                return new Dictionary<int, ReservationMetaItem>();
            try
            {
                return JsonSerializer.Deserialize<Dictionary<int, ReservationMetaItem>>(row.StateValue)
                       ?? new Dictionary<int, ReservationMetaItem>();
            }
            catch
            {
                return new Dictionary<int, ReservationMetaItem>();
            }
        }

        public static async Task SaveMetaMapAsync(QuanLyQuanBidaContext context, Dictionary<int, ReservationMetaItem> map)
        {
            var row = await context.AiStates
                .FirstOrDefaultAsync(s => s.AiSessionId == null && s.StateKey == MetaStateKey);
            var json = JsonSerializer.Serialize(map);
            if (row == null)
            {
                context.AiStates.Add(new AiState
                {
                    AiSessionId = null,
                    StateKey = MetaStateKey,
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

        public static async Task UpsertMetaAsync(QuanLyQuanBidaContext context, ReservationMetaItem item)
        {
            using var _ = await StateLockUtility.AcquireAsync(MetaStateKey);
            var map = await GetMetaMapAsync(context);
            map[item.ReservationId] = item;
            await SaveMetaMapAsync(context, map);
        }

        public static async Task<ReservationMetaItem?> GetMetaAsync(QuanLyQuanBidaContext context, int reservationId)
        {
            var map = await GetMetaMapAsync(context);
            return map.TryGetValue(reservationId, out var m) ? m : null;
        }

        public static async Task<ReservationMetaItem?> FindMetaByLinkedInvoiceAsync(QuanLyQuanBidaContext context, int invoiceId)
        {
            var map = await GetMetaMapAsync(context);
            return map.Values.FirstOrDefault(m => m.LinkedInvoiceId == invoiceId);
        }

        public static async Task<List<ReservationMetaItem>> FindAllMetasByLinkedInvoiceAsync(QuanLyQuanBidaContext context, int invoiceId)
        {
            var map = await GetMetaMapAsync(context);
            return map.Values.Where(m => m.LinkedInvoiceId == invoiceId).ToList();
        }

        public static async Task RelinkInvoiceMetaAsync(QuanLyQuanBidaContext context, int oldInvoiceId, int newInvoiceId)
        {
            using var _ = await StateLockUtility.AcquireAsync(MetaStateKey);
            var map = await GetMetaMapAsync(context);
            var hits = map.Values.Where(m => m.LinkedInvoiceId == oldInvoiceId).ToList();
            if (hits.Count > 0)
            {
                foreach (var hit in hits)
                {
                    hit.LinkedInvoiceId = newInvoiceId;
                }
                await SaveMetaMapAsync(context, map);
            }
        }

        public static async Task<List<ReservationAuditEntry>> GetAuditLogsAsync(QuanLyQuanBidaContext context, int take = 30)
        {
            var row = await context.AiStates.AsNoTracking()
                .FirstOrDefaultAsync(s => s.AiSessionId == null && s.StateKey == AuditStateKey);
            if (row == null || string.IsNullOrWhiteSpace(row.StateValue))
                return new List<ReservationAuditEntry>();
            try
            {
                var list = JsonSerializer.Deserialize<List<ReservationAuditEntry>>(row.StateValue) ?? new List<ReservationAuditEntry>();
                return list.OrderByDescending(x => x.Timestamp).Take(take).ToList();
            }
            catch
            {
                return new List<ReservationAuditEntry>();
            }
        }

        public static async Task AppendAuditAsync(QuanLyQuanBidaContext context, ReservationAuditEntry entry)
        {
            using var _ = await StateLockUtility.AcquireAsync(AuditStateKey);
            var list = await GetAuditLogsAsync(context, 120);
            list.Insert(0, entry);
            if (list.Count > 120) list = list.Take(120).ToList();

            var row = await context.AiStates
                .FirstOrDefaultAsync(s => s.AiSessionId == null && s.StateKey == AuditStateKey);
            var json = JsonSerializer.Serialize(list);
            if (row == null)
            {
                context.AiStates.Add(new AiState
                {
                    AiSessionId = null,
                    StateKey = AuditStateKey,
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

        public static async Task MapPaymentToShiftSlotAsync(QuanLyQuanBidaContext context, int paymentId, int shiftSessionId)
        {
            using var _ = await StateLockUtility.AcquireAsync(PosPaymentShiftMapKey);
            var row = await context.AiStates
                .FirstOrDefaultAsync(s => s.AiSessionId == null && s.StateKey == PosPaymentShiftMapKey);
            Dictionary<int, int> map;
            if (row != null && !string.IsNullOrWhiteSpace(row.StateValue))
            {
                try { map = JsonSerializer.Deserialize<Dictionary<int, int>>(row.StateValue) ?? new(); }
                catch { map = new(); }
            }
            else
            {
                map = new();
            }
            map[paymentId] = shiftSessionId;
            var json = JsonSerializer.Serialize(map);
            if (row == null)
            {
                context.AiStates.Add(new AiState { AiSessionId = null, StateKey = PosPaymentShiftMapKey, StateValue = json, UpdatedAt = DateTime.Now });
            }
            else
            {
                row.StateValue = json;
                row.UpdatedAt = DateTime.Now;
            }
            await context.SaveChangesAsync();
        }

        /// <summary>
        /// Xác thực tiền cọc THẬT từ Webhook ngân hàng / VietQR hoặc Thu ngân xác nhận tại quầy.
        /// Chỉ sau khi qua hàm này, đơn mới được đánh dấu "Đã đặt cọc" và khóa giữ bàn 20 phút.
        /// </summary>
        public static async Task<(bool ok, string msg, ReservationMetaItem? meta)> VerifyAndRecordDepositAsync(
            QuanLyQuanBidaContext context,
            int reservationId,
            decimal amount,
            string method,
            string verifiedBy,
            int staffUserId,
            string? txnRef = null,
            bool addShiftCashInIfCash = false)
        {
            var res = await context.Reservations.FindAsync(reservationId);
            if (res == null)
                return (false, "Không tìm thấy phiếu đặt bàn cần xác thực cọc.", null);

            if (string.Equals(res.Status, "Đã nhận bàn", StringComparison.OrdinalIgnoreCase)
                || res.Status.Contains("Hủy", StringComparison.OrdinalIgnoreCase)
                || res.Status.Contains("Quá giờ", StringComparison.OrdinalIgnoreCase))
            {
                return (false, $"Đơn đặt #{res.Id} hiện ở trạng thái '{res.Status}', không thể ghi nhận cọc mới.", null);
            }

            if (amount <= 0m)
                return (false, "Số tiền cọc xác thực phải lớn hơn 0đ.", null);

            var map = await GetMetaMapAsync(context);
            var existing = map.TryGetValue(reservationId, out var m) ? m : new ReservationMetaItem
            {
                ReservationId = reservationId,
                DepositRequired = IsPeakDepositRequired(res.ArrivalTime),
                RequiredDepositAmount = StandardDepositAmount
            };

            if (existing.DepositVerified && existing.VerifiedDepositAmount > 0m)
                return (true, $"Đơn đặt #{res.Id} đã xác nhận nhận cọc {existing.VerifiedDepositAmount:N0}đ trước đó (Mã GD: {existing.DepositTxnCode}).", existing);

            var now = DateTime.Now;
            string cleanMethod = string.IsNullOrWhiteSpace(method) ? "VietQR Online" : method.Trim();
            string cleanTxn = string.IsNullOrWhiteSpace(txnRef)
                ? $"QR-BIDA{res.Id}-{now:HHmmss}"
                : txnRef.Trim();

            var openShift = await StaffOperationsUtility.GetOpenPosShiftAsync(context);
            int shiftId = 0;

            // Nếu thu tiền mặt trực tiếp tại quầy trong ca đang mở -> ghi Thu két (IN) ngay để khớp két vật lý cuối ca
            if (addShiftCashInIfCash
                && cleanMethod.Contains("Tiền mặt", StringComparison.OrdinalIgnoreCase)
                && openShift != null)
            {
                shiftId = openShift.Id;
                await StaffOperationsUtility.AddShiftCashTransactionAsync(
                    context,
                    openShift.Id,
                    "IN",
                    amount,
                    $"Thu cọc giữ bàn #{res.Id}",
                    verifiedBy,
                    staffUserId);
            }

            existing.DepositVerified = true;
            existing.VerifiedDepositAmount = amount;
            existing.DepositMethod = cleanMethod;
            existing.DepositTxnCode = cleanTxn;
            existing.DepositVerifiedAt = now;
            existing.VerifiedByStaff = verifiedBy;
            existing.DepositShiftId = shiftId;
            map[reservationId] = existing;

            res.Deposit = amount;
            res.Status = "Đã đặt cọc";

            var tbl = await context.BilliardTables.FindAsync(res.BilliardTableId);
            if (tbl != null && tbl.Status == "Trống" && res.ArrivalTime <= now.AddHours(24))
            {
                tbl.Status = "Đã đặt trước";
            }

            var cust = await context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == res.CustomerId);
            if (staffUserId > 0)
            {
                context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = staffUserId,
                    Action = "VERIFY_DEPOSIT",
                    TableName = "Reservations",
                    RecordId = res.Id,
                    Description = ValidationUtility.Truncate($"Xác nhận cọc thật {amount:N0}đ ({cleanMethod} • {cleanTxn}) cho đơn #{res.Id} - {cust?.FullName} tại {tbl?.Name}", 250),
                    IpAddress = "127.0.0.1",
                    CreatedAt = now
                });
            }

            await context.SaveChangesAsync();
            await SaveMetaMapAsync(context, map);

            await AppendAuditAsync(context, new ReservationAuditEntry
            {
                ReservationId = res.Id,
                TableName = tbl?.Name ?? $"Bàn #{res.BilliardTableId}",
                CustomerName = cust?.FullName ?? "Khách đặt bàn",
                Action = "DEPOSIT_VERIFIED",
                StaffName = verifiedBy,
                Timestamp = now,
                Reason = $"Đã kiểm tra giao dịch {cleanTxn}",
                DepositHandling = $"Đã nhận cọc {amount:N0}đ ({cleanMethod})"
            });

            return (true, $"Đã xác nhận giao dịch cọc {amount:N0}đ ({cleanMethod} • {cleanTxn}) cho đơn #{res.Id}!", existing);
        }

        public static async Task<int> ResolvePaymentMethodIdAsync(QuanLyQuanBidaContext context, string methodHint)
        {
            var methods = await context.PaymentMethods.AsNoTracking().OrderBy(p => p.Id).ToListAsync();
            if (!methods.Any()) return 1;
            if (!string.IsNullOrWhiteSpace(methodHint) &&
                (methodHint.Contains("QR", StringComparison.OrdinalIgnoreCase) || methodHint.Contains("Chuyển khoản", StringComparison.OrdinalIgnoreCase)))
            {
                var qr = methods.FirstOrDefault(m => m.Name.Contains("QR", StringComparison.OrdinalIgnoreCase) || m.Name.Contains("Chuyển khoản", StringComparison.OrdinalIgnoreCase));
                if (qr != null) return qr.Id;
            }
            var cash = methods.FirstOrDefault(m => m.Name.Contains("Tiền mặt", StringComparison.OrdinalIgnoreCase));
            return cash?.Id ?? methods.First().Id;
        }

        private static async Task<string> GenerateForfeitInvoiceCodeAsync(QuanLyQuanBidaContext context, int reservationId)
        {
            string baseCode = $"COC-{DateTime.Now:ddMM}-{reservationId:D4}";
            if (!await context.Invoices.AsNoTracking().AnyAsync(i => i.InvoiceCode == baseCode))
                return baseCode;
            return $"COC-{DateTime.Now:HHmmss}-{reservationId}";
        }

        /// <summary>
        /// Kiểm tra và tự động hủy các lịch quá giờ giữ bàn (15 phút chưa cọc / 20 phút đã cọc) và các đơn Chờ cọc quá hạn thanh toán.
        /// </summary>
        public static async Task<int> ProcessOverdueReservationsAsync(QuanLyQuanBidaContext context, string actorName = "Hệ thống tự động")
        {
            var now = DateTime.Now;
            var metaMap = await GetMetaMapAsync(context);
            var candidates = await context.Reservations
                .Where(r => r.Status == "Chờ xác nhận" || r.Status == "Đã xác nhận" || r.Status == "Đã đặt cọc" || r.Status == "Chờ cọc")
                .ToListAsync();

            if (!candidates.Any()) return 0;

            int actorUserId = await context.Users.OrderBy(u => u.Id).Select(u => u.Id).FirstOrDefaultAsync();
            if (actorUserId <= 0) actorUserId = 1;

            int cancelledCount = 0;
            foreach (var r in candidates)
            {
                metaMap.TryGetValue(r.Id, out var meta);

                if (string.Equals(r.Status, "Chờ cọc", StringComparison.OrdinalIgnoreCase))
                {
                    DateTime created = meta?.CreatedAt ?? r.ArrivalTime;
                    if (now > created.AddMinutes(PendingPaymentExpireMinutes) && now > r.ArrivalTime.AddMinutes(NoDepositGraceMinutes))
                    {
                        r.Status = "Hủy (Chưa cọc)";
                        cancelledCount++;
                        await context.SaveChangesAsync();
                        var tbl0 = await context.BilliardTables.AsNoTracking().FirstOrDefaultAsync(t => t.Id == r.BilliardTableId);
                        var cust0 = await context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == r.CustomerId);
                        await AppendAuditAsync(context, new ReservationAuditEntry
                        {
                            ReservationId = r.Id,
                            TableName = tbl0?.Name ?? $"Bàn #{r.BilliardTableId}",
                            CustomerName = cust0?.FullName ?? "Khách đặt bàn",
                            Action = "AUTO_EXPIRE_UNPAID",
                            StaffName = actorName,
                            Timestamp = now,
                            Reason = $"Đơn Chờ cọc quá {PendingPaymentExpireMinutes}p chưa phát sinh giao dịch chuyển khoản thật",
                            DepositHandling = "Không ghi nhận doanh thu (Chưa có tiền vào)"
                        });
                    }
                    continue;
                }

                bool hasDep = HasVerifiedDeposit(r, meta);
                int graceMin = GetGraceMinutes(hasDep);
                if (now > r.ArrivalTime.AddMinutes(graceMin))
                {
                    var outcome = await ExecuteCancelOrForfeitAsync(
                        context,
                        r.Id,
                        "auto_no_show",
                        actorName,
                        actorUserId,
                        $"Quá hạn giữ bàn {graceMin} phút từ giờ hẹn ({r.ArrivalTime:HH:mm dd/MM})",
                        null,
                        "cash");
                    if (outcome.ok) cancelledCount++;
                }
            }

            if (cancelledCount > 0)
            {
                await BidaPricingUtility.SyncTableStatusesAsync(context);
            }

            return cancelledCount;
        }

        /// <summary>
        /// Xử lý thống nhất cả 4 trường hợp Hủy / Mất cọc / Hoàn cọc / Dời lịch / Tự động No-Show.
        /// Ghi nhận chặt chẽ doanh thu phí hủy cọc hoặc phiếu chi hoàn cọc (trừ ExpectedCash nếu chi tiền mặt từ két) + AuditLog.
        /// </summary>
        public static async Task<(bool ok, string msg)> ExecuteCancelOrForfeitAsync(
            QuanLyQuanBidaContext context,
            int reservationId,
            string mode,
            string staffName,
            int staffUserId,
            string? reason = null,
            DateTime? newArrivalTime = null,
            string refundMethod = "cash")
        {
            var res = await context.Reservations.FindAsync(reservationId);
            if (res == null)
                return (false, "Không tìm thấy phiếu đặt bàn.");

            if (string.Equals(res.Status, "Đã nhận bàn", StringComparison.OrdinalIgnoreCase)
                || res.Status.StartsWith("Đã hủy", StringComparison.OrdinalIgnoreCase)
                || res.Status.StartsWith("Hủy", StringComparison.OrdinalIgnoreCase)
                || res.Status.StartsWith("Quá giờ", StringComparison.OrdinalIgnoreCase))
            {
                return (false, $"Đơn đặt #{res.Id} đã được xử lý trước đó ({res.Status}).");
            }

            var now = DateTime.Now;
            var metaMap = await GetMetaMapAsync(context);
            metaMap.TryGetValue(res.Id, out var meta);
            var table = await context.BilliardTables.FindAsync(res.BilliardTableId);
            var cust = await context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == res.CustomerId);
            decimal verifiedDeposit = GetVerifiedDepositAmount(res, meta);
            string cleanReason = string.IsNullOrWhiteSpace(reason) ? "Xử lý theo yêu cầu vận hành POS" : reason.Trim();
            if (staffUserId <= 0) staffUserId = 1;

            if (string.Equals(mode, "reschedule", StringComparison.OrdinalIgnoreCase))
            {
                if (!newArrivalTime.HasValue || newArrivalTime.Value < now.AddMinutes(-5))
                    return (false, "Vui lòng chọn thời gian hẹn mới hợp lệ (không ở trong quá khứ).");

                DateTime oldTime = res.ArrivalTime;
                res.ArrivalTime = newArrivalTime.Value;
                if (verifiedDeposit > 0m) res.Status = "Đã đặt cọc";
                else if (res.Status == "Chờ xác nhận") res.Status = "Đã xác nhận";

                context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = staffUserId,
                    Action = "RESCHEDULE_BOOKING",
                    TableName = "Reservations",
                    RecordId = res.Id,
                    Description = ValidationUtility.Truncate($"Dời lịch đặt #{res.Id} ({table?.Name}): {oldTime:HH:mm dd/MM} -> {newArrivalTime.Value:HH:mm dd/MM}. Lý do: {cleanReason}", 250),
                    IpAddress = "127.0.0.1",
                    CreatedAt = now
                });
                await context.SaveChangesAsync();
                await BidaPricingUtility.SyncTableStatusesAsync(context);

                await AppendAuditAsync(context, new ReservationAuditEntry
                {
                    ReservationId = res.Id,
                    TableName = table?.Name ?? $"Bàn #{res.BilliardTableId}",
                    CustomerName = cust?.FullName ?? "Khách đặt bàn",
                    Action = "RESCHEDULE",
                    StaffName = staffName,
                    Timestamp = now,
                    Reason = cleanReason,
                    DepositHandling = verifiedDeposit > 0 ? $"Dời từ {oldTime:HH:mm} sang {newArrivalTime.Value:HH:mm}, bảo lưu cọc {verifiedDeposit:N0}đ" : $"Dời giờ hẹn sang {newArrivalTime.Value:HH:mm} (Chưa cọc)"
                });

                return (true, $"Đã dời lịch đặt #{res.Id} sang {newArrivalTime.Value:HH:mm dd/MM/yyyy}{(verifiedDeposit > 0 ? $" (giữ nguyên cọc {verifiedDeposit:N0}đ)" : "")}.");
            }

            if (string.Equals(mode, "refund", StringComparison.OrdinalIgnoreCase))
            {
                res.Status = verifiedDeposit > 0m ? "Đã hủy (Hoàn cọc)" : "Đã hủy";
                string depositNote = "Không có tiền cọc";

                if (verifiedDeposit > 0m)
                {
                    // Hoàn cọc chỉ là hoàn trả tiền giữ hộ: trừ két POS nếu hoàn tiền mặt, KHÔNG tạo phiếu chi chi phí để không làm giảm oan Lợi nhuận ròng
                    string refCode = $"HC-{res.Id:D4}-{now:mmss}";
                    bool isCashRefund = !string.Equals(refundMethod, "qr", StringComparison.OrdinalIgnoreCase)
                                     && !string.Equals(refundMethod, "transfer", StringComparison.OrdinalIgnoreCase);

                    if (meta != null)
                    {
                        meta.RefundVoucherId = null;
                        metaMap[res.Id] = meta;
                    }

                    bool deductedDrawer = false;
                    if (isCashRefund)
                    {
                        var openShift = await StaffOperationsUtility.GetOpenPosShiftAsync(context);
                        if (openShift != null)
                        {
                            await StaffOperationsUtility.AddShiftCashTransactionAsync(
                                context,
                                openShift.Id,
                                "OUT",
                                verifiedDeposit,
                                $"Hoàn cọc đặt bàn #{res.Id} ({refCode})",
                                staffName,
                                staffUserId,
                                refCode);
                            deductedDrawer = true;
                        }
                    }

                    depositNote = $"Hoàn cọc {verifiedDeposit:N0}đ ({refCode}){(deductedDrawer ? " • Đã trừ ExpectedCash ca POS (Không tính chi phí)" : " • CK/Quỹ CLB (Không tính chi phí)")}";
                }

                context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = staffUserId,
                    Action = "CANCEL_BOOKING_REFUND",
                    TableName = "Reservations",
                    RecordId = res.Id,
                    Description = ValidationUtility.Truncate($"Hủy & hoàn cọc đơn #{res.Id} ({table?.Name} - {cust?.FullName}): {depositNote}. Lý do: {cleanReason}", 250),
                    IpAddress = "127.0.0.1",
                    CreatedAt = now
                });

                await context.SaveChangesAsync();
                if (meta != null) await SaveMetaMapAsync(context, metaMap);
                await BidaPricingUtility.SyncTableStatusesAsync(context);

                await AppendAuditAsync(context, new ReservationAuditEntry
                {
                    ReservationId = res.Id,
                    TableName = table?.Name ?? $"Bàn #{res.BilliardTableId}",
                    CustomerName = cust?.FullName ?? "Khách đặt bàn",
                    Action = "CANCEL_REFUND",
                    StaffName = staffName,
                    Timestamp = now,
                    Reason = cleanReason,
                    DepositHandling = depositNote
                });

                return (true, $"Đã hủy đơn #{res.Id} ({depositNote}) và cập nhật trạng thái bàn.");
            }

            // mode == "forfeit" | "auto_no_show" | "demo_expire"
            bool isAutoOrDemo = string.Equals(mode, "auto_no_show", StringComparison.OrdinalIgnoreCase)
                             || string.Equals(mode, "demo_expire", StringComparison.OrdinalIgnoreCase);

            if (string.Equals(mode, "demo_expire", StringComparison.OrdinalIgnoreCase))
            {
                int grace = GetGraceMinutes(verifiedDeposit > 0m);
                res.ArrivalTime = now.AddMinutes(-(grace + 2));
            }

            res.Status = verifiedDeposit > 0m
                ? (isAutoOrDemo ? "Quá giờ (Mất cọc)" : "Đã hủy (Mất cọc)")
                : (isAutoOrDemo ? "Quá giờ (Hủy)" : "Đã hủy");

            string forfeitSummary = "Không có cọc bị tịch thu";
            if (verifiedDeposit > 0m)
            {
                string invCode = await GenerateForfeitInvoiceCodeAsync(context, res.Id);
                var forfeitInv = new Invoice
                {
                    BilliardTableId = res.BilliardTableId,
                    UserId = staffUserId,
                    CustomerId = res.CustomerId,
                    InvoiceCode = invCode,
                    StartTime = res.ArrivalTime,
                    EndTime = now,
                    TableAmount = 0m,
                    ServiceAmount = 0m,
                    DiscountAmount = 0m,
                    TotalPayment = verifiedDeposit,
                    Status = "Đã thanh toán"
                };
                context.Invoices.Add(forfeitInv);
                await context.SaveChangesAsync();

                int pmId = await ResolvePaymentMethodIdAsync(context, meta?.DepositMethod ?? "VietQR");
                var pay = new InvoicePayment
                {
                    InvoiceId = forfeitInv.Id,
                    PaymentMethodId = pmId,
                    Amount = verifiedDeposit,
                    PaymentTime = now
                };
                context.InvoicePayments.Add(pay);
                await context.SaveChangesAsync();

                // Tránh cộng trùng ExpectedCash nếu tiền mặt cọc đã vào từ lúc thu trước đó hoặc online VietQR (map = 0 trừ khi thu ngân thu ngay cùng ca)
                await MapPaymentToShiftSlotAsync(context, pay.Id, 0);
                bool isOnlineForfeit = (meta?.DepositMethod ?? "VietQR").Contains("QR", StringComparison.OrdinalIgnoreCase);
                string forfeitCollector = isOnlineForfeit ? "Hệ thống Online (VietQR)" : StaffOperationsUtility.StripRoleSuffix(staffName);
                await StaffOperationsUtility.RecordInvoiceCollectedAsync(
                    context,
                    forfeitInv.Id,
                    forfeitInv.UserId,
                    forfeitCollector,
                    now,
                    forfeitInv.UserId,
                    forfeitCollector,
                    now,
                    isOnlineForfeit ? "Kênh Online 24/7" : StaffOperationsUtility.ResolveShiftNameAt(now));

                if (meta == null)
                {
                    meta = new ReservationMetaItem { ReservationId = res.Id, DepositVerified = true, VerifiedDepositAmount = verifiedDeposit, DepositMethod = "VietQR" };
                }
                meta.ForfeitInvoiceId = forfeitInv.Id;
                metaMap[res.Id] = meta;

                forfeitSummary = $"Tịch thu cọc {verifiedDeposit:N0}đ -> Doanh thu phí hủy cọc ({invCode})";
            }

            context.ActivityLogs.Add(new ActivityLog
            {
                UserId = staffUserId,
                Action = isAutoOrDemo ? "NO_SHOW_AUTO_CANCEL" : "CANCEL_BOOKING_FORFEIT",
                TableName = "Reservations",
                RecordId = res.Id,
                Description = ValidationUtility.Truncate($"{(isAutoOrDemo ? "Quá giờ giữ bàn" : "Hủy đặt bàn")} #{res.Id} ({table?.Name} - {cust?.FullName}): {forfeitSummary}. Lý do: {cleanReason}", 250),
                IpAddress = "127.0.0.1",
                CreatedAt = now
            });

            await context.SaveChangesAsync();
            if (metaMap.Any()) await SaveMetaMapAsync(context, metaMap);
            await BidaPricingUtility.SyncTableStatusesAsync(context);

            await AppendAuditAsync(context, new ReservationAuditEntry
            {
                ReservationId = res.Id,
                TableName = table?.Name ?? $"Bàn #{res.BilliardTableId}",
                CustomerName = cust?.FullName ?? "Khách đặt bàn",
                Action = string.Equals(mode, "demo_expire", StringComparison.OrdinalIgnoreCase)
                    ? "DEMO_EXPIRE"
                    : isAutoOrDemo ? "AUTO_NO_SHOW" : "CANCEL_FORFEIT",
                StaffName = staffName,
                Timestamp = now,
                Reason = cleanReason,
                DepositHandling = forfeitSummary
            });

            return (true, verifiedDeposit > 0m
                ? $"Đơn #{res.Id} đã chuyển trạng thái '{res.Status}' — Đã ghi nhận {verifiedDeposit:N0}đ vào Doanh thu phí hủy cọc!"
                : $"Đơn #{res.Id} đã chuyển trạng thái '{res.Status}' và mở lại bàn trống.");
        }
    }
}
