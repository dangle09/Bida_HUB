using Microsoft.EntityFrameworkCore;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace QuanLyQuanBida.Utilities
{
    /// <summary>
    /// Chuẩn hóa mã định danh Hội viên theo hạng VIP (VIPBRZ_, VIPSIL_, VIPGOLD_, VIPDIAMOND_),
    /// mã Khách vãng lai (KHL_), mã & thứ tự Tủ đồ cá nhân (TU- / TU-VIP-),
    /// và liên kết dòng tiền Quầy hội viên/Tủ đồ vào Ca POS + Doanh thu.
    /// </summary>
    public static class CustomerCodeUtility
    {
        public const string StandardizeFlagKey = "CUSTOMER_LOCKER_STANDARD_V1";
        public const string SystemWalkInCode = "KH_VANGLAI";

        public static bool IsSystemWalkInCode(string? code)
            => !string.IsNullOrWhiteSpace(code)
               && string.Equals(code.Trim(), SystemWalkInCode, StringComparison.OrdinalIgnoreCase);

        public static bool IsMasterCode(string? code)
            => !string.IsNullOrWhiteSpace(code)
               && code.Trim().StartsWith("KT_", StringComparison.OrdinalIgnoreCase);

        public static bool IsWalkInCode(string? code)
            => !string.IsNullOrWhiteSpace(code)
               && (code.Trim().StartsWith("KHL_", StringComparison.OrdinalIgnoreCase)
                   || code.Trim().StartsWith("KL_", StringComparison.OrdinalIgnoreCase));

        public static bool IsVipLocker(Locker? locker)
        {
            if (locker == null) return false;
            return locker.MonthlyRent >= 200000m
                   || (!string.IsNullOrWhiteSpace(locker.Area) && locker.Area.Contains("VIP", StringComparison.OrdinalIgnoreCase))
                   || (!string.IsNullOrWhiteSpace(locker.LockerNumber) && locker.LockerNumber.Contains("VIP", StringComparison.OrdinalIgnoreCase));
        }

        public static int ExtractTrailingNumber(string? code)
        {
            if (string.IsNullOrWhiteSpace(code)) return int.MaxValue;
            var matches = Regex.Matches(code, @"\d+");
            if (matches.Count == 0) return int.MaxValue;
            return int.TryParse(matches[^1].Value, out int n) ? n : int.MaxValue;
        }

        public static string GetTierCodePrefix(string? tierName)
        {
            if (string.IsNullOrWhiteSpace(tierName)) return "VIPBRZ_";
            if (tierName.Contains("Kim Cương", StringComparison.OrdinalIgnoreCase)) return "VIPDIAMOND_";
            if (tierName.Contains("Vàng", StringComparison.OrdinalIgnoreCase)) return "VIPGOLD_";
            if (tierName.Contains("Bạc", StringComparison.OrdinalIgnoreCase)) return "VIPSIL_";
            return "VIPBRZ_";
        }

        public static string GetCustomerCodeStyle(string? code)
        {
            if (string.IsNullOrWhiteSpace(code)) return "color: #cbd5e1;";
            string upper = code.Trim().ToUpperInvariant();
            if (upper.StartsWith("VIPDIAMOND_")) return "color: #38bdf8;";
            if (upper.StartsWith("VIPGOLD_")) return "color: #facc15;";
            if (upper.StartsWith("VIPSIL_")) return "color: #e2e8f0;";
            if (upper.StartsWith("VIPBRZ_")) return "color: #e08e45;";
            if (upper.StartsWith("KT_")) return "color: #a6ff00;";
            if (upper.StartsWith("KHL_") || upper.StartsWith("KL_")) return "color: #fbbf24;";
            return "color: #cbd5e1;";
        }

        public static string GetTierBadgeStyle(string? tierName)
        {
            if (string.IsNullOrWhiteSpace(tierName))
                return "background: rgba(180, 83, 9, 0.28); color: #f4a261; border: 1px solid #cd7f32; font-weight: 600;";
            if (tierName.Contains("Kim Cương", StringComparison.OrdinalIgnoreCase))
                return "background: #38bdf8; color: #0f172a; font-weight: 700;";
            if (tierName.Contains("Vàng", StringComparison.OrdinalIgnoreCase))
                return "background: #facc15; color: #0f172a; font-weight: 700;";
            if (tierName.Contains("Bạc", StringComparison.OrdinalIgnoreCase))
                return "background: #64748b; color: #f8fafc; font-weight: 600;";
            return "background: rgba(180, 83, 9, 0.28); color: #f4a261; border: 1px solid #cd7f32; font-weight: 600;";
        }

        public static string GenerateNextCodeForTier(IEnumerable<string> existingCodes, string? tierName)
        {
            string prefix = GetTierCodePrefix(tierName);
            int maxSeq = 0;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var raw in existingCodes)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string c = raw.Trim();
                used.Add(c);
                if (c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    string tail = c[prefix.Length..];
                    if (int.TryParse(tail, out int num) && num > maxSeq)
                    {
                        maxSeq = num;
                    }
                }
            }

            int next = maxSeq + 1;
            string candidate = $"{prefix}{next:D2}";
            while (used.Contains(candidate))
            {
                next++;
                candidate = $"{prefix}{next:D2}";
            }
            return ValidationUtility.Truncate(candidate, 20);
        }

        public static async Task<string> GenerateNextCodeForTierAsync(QuanLyQuanBidaContext context, int tierId)
        {
            var tier = await context.MembershipTiers.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tierId);
            var existing = await context.Customers.AsNoTracking().Select(c => c.Code).ToListAsync();
            return GenerateNextCodeForTier(existing, tier?.Name);
        }

        public static async Task<string> GenerateNextWalkInCodeAsync(QuanLyQuanBidaContext context)
        {
            var existing = (await context.Customers.AsNoTracking().Select(c => c.Code).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < 20; i++)
            {
                string code = $"KHL_{DateTime.Now:ddHHmmss}{Random.Shared.Next(10, 99)}";
                if (!existing.Contains(code))
                    return ValidationUtility.Truncate(code, 20);
            }
            return ValidationUtility.Truncate($"KHL_{DateTime.Now:HHmmssffff}", 20);
        }

        /// <summary>
        /// Đồng bộ mã thẻ VIPBRZ_/VIPSIL_/VIPGOLD_/VIPDIAMOND_ khớp với hạng hiện tại của hội viên.
        /// Không chạm tới mã Kiện Tướng (KT_), khách vãng lai (KHL_) hay hệ thống (KH_VANGLAI).
        /// </summary>
        public static async Task<bool> SyncMemberCodeWithTierAsync(
            QuanLyQuanBidaContext context,
            Customer cust,
            IReadOnlyList<MembershipTier>? tiers = null)
        {
            if (cust == null || IsMasterCode(cust.Code) || IsWalkInCode(cust.Code) || IsSystemWalkInCode(cust.Code))
                return false;

            tiers ??= await context.MembershipTiers.AsNoTracking().OrderBy(t => t.MinPoints).ToListAsync();
            var targetTier = tiers.FirstOrDefault(t => t.Id == cust.MembershipTierId)
                             ?? tiers.OrderBy(t => t.MinPoints).FirstOrDefault();
            if (targetTier == null) return false;

            string expectedPrefix = GetTierCodePrefix(targetTier.Name);
            if (!string.IsNullOrWhiteSpace(cust.Code) && cust.Code.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
                return false;

            var existingCodes = await context.Customers.AsNoTracking()
                .Where(c => c.Id != cust.Id)
                .Select(c => c.Code)
                .ToListAsync();

            cust.Code = GenerateNextCodeForTier(existingCodes, targetTier.Name);
            return true;
        }

        public static List<Locker> SortLockersSmart(IEnumerable<Locker> lockers)
        {
            return lockers
                .OrderBy(l => l.Status != "Trống" ? 0 : 1)
                .ThenBy(l => IsVipLocker(l) ? 1 : 0)
                .ThenBy(l => ExtractTrailingNumber(l.LockerNumber))
                .ThenBy(l => DropdownSortUtility.NaturalSortKey(l.LockerNumber))
                .ThenBy(l => l.Id)
                .ToList();
        }

        public const string WalletPaymentMethodName = "Ví thành viên (Wallet)";
        public const decimal PointsToWalletVndRate = 500m; // Quy chuẩn: 10 điểm = 5,000đ (1 điểm = 500đ)

        public static string ClassifyPaymentMethodKey(string? paymentMethodName)
        {
            if (string.IsNullOrWhiteSpace(paymentMethodName)) return "card";
            if (paymentMethodName.Contains("Tiền mặt", StringComparison.OrdinalIgnoreCase)
                || paymentMethodName.Contains("Cash", StringComparison.OrdinalIgnoreCase))
                return "cash";
            if (paymentMethodName.Contains("QR", StringComparison.OrdinalIgnoreCase)
                || paymentMethodName.Contains("Chuyển khoản", StringComparison.OrdinalIgnoreCase))
                return "qr";
            if (paymentMethodName.Contains("Ví", StringComparison.OrdinalIgnoreCase)
                || paymentMethodName.Contains("Wallet", StringComparison.OrdinalIgnoreCase))
                return "wallet";
            return "card";
        }

        public static bool IsWalletPaymentMethodName(string? paymentMethodName)
            => ClassifyPaymentMethodKey(paymentMethodName) == "wallet";

        public static bool IsWalletTopUpInvoice(string? invoiceCode)
            => !string.IsNullOrWhiteSpace(invoiceCode)
               && invoiceCode.Trim().StartsWith("NAPVI-", StringComparison.OrdinalIgnoreCase);

        public static async Task<(bool Ok, decimal NewBalance, string ErrorMessage)> TryDeductWalletAsync(
            QuanLyQuanBidaContext context,
            int customerId,
            decimal amount)
        {
            if (amount <= 0m) return (true, 0m, "");

            var cust = await context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId);
            if (cust == null) return (false, 0m, "Không tìm thấy khách hàng để trừ Ví thành viên.");
            if (IsSystemWalkInCode(cust.Code) || IsWalkInCode(cust.Code) || IsMasterCode(cust.Code))
            {
                return (false, cust.AccountBalance, "Chỉ hội viên chính thức mới được thanh toán bằng Ví thành viên.");
            }

            int affected = await context.Customers
                .Where(c => c.Id == customerId && c.AccountBalance >= amount)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(c => c.AccountBalance, c => c.AccountBalance - amount));

            if (affected == 0)
            {
                return (false, cust.AccountBalance,
                    $"Số dư Ví thành viên của '{cust.FullName}' hiện có {cust.AccountBalance:N0}đ, không đủ thanh toán {amount:N0}đ.");
            }

            decimal newBalance = await context.Customers.AsNoTracking()
                .Where(c => c.Id == customerId)
                .Select(c => c.AccountBalance)
                .FirstOrDefaultAsync();
            return (true, newBalance, "");
        }

        public static string ResolvePaymentMethodLabel(string? paymentMethodKey)
        {
            return (paymentMethodKey ?? "cash").Trim().ToLowerInvariant() switch
            {
                "qr" or "vietqr" or "paid_qr" => "Chuyển khoản VietQR",
                "wallet" or "vi" => WalletPaymentMethodName,
                "card" or "pos" => "Quẹt thẻ POS",
                _ => "Tiền mặt (Cash)"
            };
        }

        /// <summary>
        /// Ghi nhận doanh thu dịch vụ (Nạp ví hội viên / Thuê & Gia hạn tủ / Tịch thu cọc)
        /// sang Invoices + InvoicePayments & Báo cáo doanh thu (mã chuẩn ngày Việt Nam ddMMyyHHmmss).
        /// Quầy bắt buộc qua Ca POS; kênh Online tự động gắn shift slot 0 & nhãn "Hệ thống Online (VietQR)".
        /// </summary>
        public static async Task<(Invoice Invoice, string PaymentMethodName)> RecordCounterRevenueAsync(
            QuanLyQuanBidaContext context,
            int customerId,
            int staffUserId,
            string codePrefix,
            string paymentMethodKey,
            decimal amount,
            string logAction,
            string logDescription,
            bool isOnlineChannel = false,
            bool skipShiftDrawerLink = false)
        {
            var now = DateTime.Now;
            string pmLabel = ResolvePaymentMethodLabel(paymentMethodKey);
            int pmId = await ReservationLedgerUtility.ResolvePaymentMethodIdAsync(context, pmLabel);
            if (pmId <= 0)
            {
                pmId = await context.PaymentMethods.OrderBy(p => p.Id).Select(p => p.Id).FirstOrDefaultAsync();
            }

            int fallbackTableId = await context.BilliardTables.OrderBy(t => t.Id).Select(t => t.Id).FirstOrDefaultAsync();
            if (fallbackTableId <= 0) fallbackTableId = 1;

            string safePrefix = string.IsNullOrWhiteSpace(codePrefix) ? "DV" : codePrefix.Trim().ToUpperInvariant();
            string stamp = safePrefix.Length >= 6 ? now.ToString("ddMMyyHHmm") : now.ToString("ddMMyyHHmmss");
            string baseCode = ValidationUtility.Truncate($"{safePrefix}-{stamp}", 20);
            string invCode = baseCode;
            int dupSeq = 2;
            while (await context.Invoices.AsNoTracking().AnyAsync(i => i.InvoiceCode == invCode))
            {
                string suffix = $"-{dupSeq++}";
                invCode = ValidationUtility.Truncate(baseCode, 20 - suffix.Length) + suffix;
            }

            var inv = new Invoice
            {
                BilliardTableId = fallbackTableId,
                UserId = staffUserId > 0 ? staffUserId : 1,
                CustomerId = customerId,
                InvoiceCode = invCode,
                StartTime = now,
                EndTime = now,
                TableAmount = 0m,
                ServiceAmount = safePrefix.StartsWith("COC", StringComparison.OrdinalIgnoreCase) ? 0m : amount,
                DiscountAmount = 0m,
                TotalPayment = amount,
                Status = "Đã thanh toán"
            };
            context.Invoices.Add(inv);
            await context.SaveChangesAsync();

            var pay = new InvoicePayment
            {
                InvoiceId = inv.Id,
                PaymentMethodId = Math.Max(1, pmId),
                Amount = amount,
                PaymentTime = now
            };
            context.InvoicePayments.Add(pay);
            await context.SaveChangesAsync();

            if (isOnlineChannel)
            {
                await ReservationLedgerUtility.MapPaymentToShiftSlotAsync(context, pay.Id, 0);
                await StaffOperationsUtility.RecordInvoiceCollectedAsync(
                    context,
                    inv.Id,
                    inv.UserId,
                    "Hệ thống Online (VietQR)",
                    now,
                    inv.UserId,
                    "Hệ thống Online (VietQR)",
                    now,
                    "Kênh Online 24/7");
            }
            else
            {
                var openShift = await StaffOperationsUtility.GetOpenPosShiftAsync(context);
                if (!skipShiftDrawerLink && openShift != null)
                {
                    await StaffOperationsUtility.LinkPaymentToActiveShiftAsync(context, pay.Id);
                }
                else
                {
                    await ReservationLedgerUtility.MapPaymentToShiftSlotAsync(context, pay.Id, 0);
                }

                var staffName = await context.Users.AsNoTracking()
                    .Where(u => u.Id == inv.UserId)
                    .Select(u => u.FullName)
                    .FirstOrDefaultAsync() ?? $"NV #{inv.UserId}";

                await StaffOperationsUtility.RecordInvoiceCollectedAsync(
                    context,
                    inv.Id,
                    inv.UserId,
                    staffName,
                    now,
                    inv.UserId,
                    staffName,
                    now,
                    openShift?.ShiftName ?? StaffOperationsUtility.ResolveShiftNameAt(now));
            }

            context.ActivityLogs.Add(new ActivityLog
            {
                UserId = inv.UserId,
                Action = logAction,
                TableName = "Invoices",
                RecordId = inv.Id,
                Description = ValidationUtility.Truncate(
                    isOnlineChannel
                        ? logDescription
                        : $"{logDescription} ({inv.InvoiceCode} - {pmLabel}: {amount:N0}đ)",
                    250),
                CreatedAt = now
            });
            await context.SaveChangesAsync();

            return (inv, pmLabel);
        }

        private static readonly string[] CleanSampleNames =
        {
            "Nguyễn Văn An",
            "Trần Minh Quân",
            "Lê Quốc Bảo",
            "Phạm Gia Huy",
            "Hoàng Đức Anh",
            "Vũ Thành Đạt",
            "Đặng Minh Khang",
            "Bùi Tuấn Kiệt"
        };

        private static bool IsGibberishName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            string norm = name.Trim().ToLowerInvariant();
            if (norm.Contains("vua trò chơi") || norm == "vua" || norm.Contains("dasdad")
                || norm == "fdsf" || norm == "adads" || norm == "drfasdff"
                || norm == "test" || norm == "abc" || norm == "aaa")
                return true;

            return false;
        }

        public static void EnsureCustomerAndLockerStandards(QuanLyQuanBidaContext context)
        {
            EnsureCustomerAndLockerStandardsAsync(context).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Chuẩn hóa dữ liệu một lần (idempotent):
        /// 1. Dọn tên test phản cảm -> tên cơ thủ thật.
        /// 2. Đổi KL_ -> KHL_.
        /// 3. Đồng bộ hạng theo điểm & đánh lại mã thẻ VIPDIAMOND_01.., VIPGOLD_01.., VIPSIL_01.., VIPBRZ_01..
        /// 4. Chuẩn hóa 200 tủ đồ thành TU-001.. và TU-VIP-001.. giữ nguyên PK Id.
        /// </summary>
        public static async Task EnsureCustomerAndLockerStandardsAsync(QuanLyQuanBidaContext context)
        {
            if (await context.AiStates.AnyAsync(a => a.AiSessionId == null && a.StateKey == StandardizeFlagKey))
                return;

            var tiers = await context.MembershipTiers.AsNoTracking().OrderBy(t => t.MinPoints).ToListAsync();
            var customers = await context.Customers.OrderBy(c => c.Id).ToListAsync();

            int sampleIdx = 0;
            string NextCleanName()
            {
                string picked = CleanSampleNames[sampleIdx % CleanSampleNames.Length];
                sampleIdx++;
                return picked;
            }

            // 1. Dọn tên test & chuẩn hóa KL_ -> KHL_
            var usedCodes = new HashSet<string>(customers.Select(c => c.Code), StringComparer.OrdinalIgnoreCase);
            foreach (var c in customers)
            {
                if (IsSystemWalkInCode(c.Code)) continue;

                if (IsGibberishName(c.FullName))
                {
                    if (c.FullName.Contains("vua trò chơi", StringComparison.OrdinalIgnoreCase))
                        c.FullName = "Nguyễn Văn An";
                    else if (c.FullName.Contains("dasdadsa", StringComparison.OrdinalIgnoreCase))
                        c.FullName = "Trần Minh Quân";
                    else
                        c.FullName = NextCleanName();
                }

                if (c.Code.StartsWith("KL_", StringComparison.OrdinalIgnoreCase))
                {
                    string candidate = ValidationUtility.Truncate("KHL_" + c.Code[3..], 20);
                    int guard = 1;
                    while (usedCodes.Contains(candidate))
                    {
                        candidate = ValidationUtility.Truncate($"KHL_{DateTime.Now:ddHHmm}{guard++:D2}", 20);
                    }
                    usedCodes.Remove(c.Code);
                    c.Code = candidate;
                    usedCodes.Add(candidate);
                }
            }

            // 2. Đồng bộ MembershipTier theo điểm & cấp lại mã thẻ VIPDIAMOND_/VIPGOLD_/VIPSIL_/VIPBRZ_ đánh số từ 01 theo từng hạng
            var officialMembers = customers
                .Where(c => !IsMasterCode(c.Code) && !IsSystemWalkInCode(c.Code) && !IsWalkInCode(c.Code))
                .ToList();

            foreach (var c in officialMembers)
            {
                BidaPricingUtility.SyncCustomerTierByPoints(c, tiers);
            }

            var tierById = tiers.ToDictionary(t => t.Id, t => t);
            var orderedTiers = tiers.OrderByDescending(t => t.MinPoints).ToList();

            foreach (var t in orderedTiers)
            {
                string prefix = GetTierCodePrefix(t.Name);
                var membersInTier = officialMembers
                    .Where(c => c.MembershipTierId == t.Id)
                    .OrderByDescending(c => c.AccumulatedPoints)
                    .ThenBy(c => c.CreatedAt)
                    .ThenBy(c => c.Id)
                    .ToList();

                int seq = 1;
                foreach (var m in membersInTier)
                {
                    m.Code = ValidationUtility.Truncate($"{prefix}{seq:D2}", 20);
                    seq++;
                }
            }

            // 3. Chuẩn hóa LockerNumber -> TU-001.. (Thường) & TU-VIP-001.. (VIP), giữ nguyên Locker.Id
            var lockers = await context.Lockers.ToListAsync();
            var normalLockers = lockers
                .Where(l => !IsVipLocker(l))
                .OrderBy(l => ExtractTrailingNumber(l.LockerNumber))
                .ThenBy(l => l.Id)
                .ToList();

            int nSeq = 1;
            foreach (var l in normalLockers)
            {
                l.LockerNumber = $"TU-{nSeq:D3}";
                if (string.IsNullOrWhiteSpace(l.Area)) l.Area = "Khu Tủ Tầng 1";
                nSeq++;
            }

            var vipLockers = lockers
                .Where(IsVipLocker)
                .OrderBy(l => ExtractTrailingNumber(l.LockerNumber))
                .ThenBy(l => l.Id)
                .ToList();

            int vSeq = 1;
            foreach (var l in vipLockers)
            {
                l.LockerNumber = $"TU-VIP-{vSeq:D3}";
                if (string.IsNullOrWhiteSpace(l.Area) || !l.Area.Contains("VIP", StringComparison.OrdinalIgnoreCase))
                    l.Area = "Phòng VIP Tầng 2";
                vSeq++;
            }

            // 4. Đồng bộ trạng thái các hợp đồng cũ nếu tủ đang "Trống" mà LockerRental vẫn "Đang thuê"
            var emptyLockerIds = lockers.Where(l => l.Status == "Trống").Select(l => l.Id).ToHashSet();
            var staleRentals = await context.LockerRentals
                .Where(r => r.Status == "Đang thuê" && emptyLockerIds.Contains(r.LockerId))
                .ToListAsync();
            foreach (var sr in staleRentals)
            {
                sr.Status = "Đã thanh lý / Hoàn cọc";
            }

            context.AiStates.Add(new AiState
            {
                AiSessionId = null,
                StateKey = StandardizeFlagKey,
                StateValue = DateTime.Now.ToString("O"),
                UpdatedAt = DateTime.Now
            });

            await context.SaveChangesAsync();
        }
    }
}
