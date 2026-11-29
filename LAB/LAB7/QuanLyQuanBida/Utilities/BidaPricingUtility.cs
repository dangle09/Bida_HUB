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
    /// Cấu hình hệ thống CLB, Máy in K80 &amp; VietQR lưu đồng bộ trong bảng AiStates (Key = SYSTEM_SETTINGS_CONFIG).
    /// </summary>
    public class ClubSettingsModel
    {
        public string ClubName { get; set; } = "BOLT BILLIARDS CLUB";
        public string Hotline { get; set; } = "0362870986";
        public string Address { get; set; } = "Số 168 Đường Đồng Khởi, Phường Tân Hiệp, TP. Biên Hòa, Đồng Nai";
        public string Email { get; set; } = "contact@boltbilliards.vn";
        public string Slogan { get; set; } = "Đẳng cấp cơ thủ - Nơi hội tụ đam mê Bida chuyên nghiệp";
        public string OpenTime { get; set; } = "08:00 Sáng";
        public string CloseTime { get; set; } = "02:00 Đêm (Phục vụ 24/7)";
        public string LogoPath { get; set; } = "images/bolt-billiards-logo.png";

        // Máy in nhiệt K80
        public string PrinterName { get; set; } = "Xprinter XP-Q800 (80mm - LAN/USB)";
        public string PaperSize { get; set; } = "80";
        public string ConnectionPort { get; set; } = "LAN IP: 192.168.1.200";
        public string PrinterFooter { get; set; } = "CẢM ƠN QUÝ KHÁCH ĐÃ ĐẾN VỚI BOLT BILLIARDS!\nHẸN GẶP LẠI CƠ THỦ TRONG NHỮNG TRẬN CẦU ĐỈNH CAO!";
        public bool AutoCut { get; set; } = true;
        public bool PrintQR { get; set; } = true;
        public bool CashDrawer { get; set; } = true;
        public bool PrintLogo { get; set; } = true;

        // VietQR Banking
        public string BankCode { get; set; } = "MB";
        public string BankName { get; set; } = "MBBank - Ngân Hàng Quân Đội";
        public string AccountNumber { get; set; } = "0347987360";
        public string AccountName { get; set; } = "DAO NGOC GIANG";
        public string TransferSyntax { get; set; } = "BIDA [MA_HD] BAN [SO_BAN]";
        public string CustomQrPath { get; set; } = "";

        // Quy tắc tính giờ & phụ thu
        public int RoundingMinutes { get; set; } = 1; // 1 = chính xác theo phút (làm tròn nghìn đồng), 10 hoặc 15 = block phút
        public decimal WeekendSurchargePercent { get; set; } = 0m;
    }

    /// <summary>
    /// Thư viện tiện ích tính tiền giờ 2 khung giờ, khuyến mãi, hạng hội viên, cấu hình hệ thống và VietQR.
    /// Đảm bảo Web Vãng Lai, Sơ đồ POS, Hóa đơn và Báo cáo luôn dùng cùng một công thức chuẩn xác.
    /// </summary>
    public static class BidaPricingUtility
    {
        public const string SettingsStateKey = "SYSTEM_SETTINGS_CONFIG";

        public static ClubSettingsModel GetSettings(QuanLyQuanBidaContext context)
        {
            var state = context.AiStates.AsNoTracking()
                .FirstOrDefault(s => s.AiSessionId == null && s.StateKey == SettingsStateKey);
            if (state == null || string.IsNullOrWhiteSpace(state.StateValue))
            {
                return new ClubSettingsModel();
            }

            try
            {
                return JsonSerializer.Deserialize<ClubSettingsModel>(state.StateValue) ?? new ClubSettingsModel();
            }
            catch
            {
                return new ClubSettingsModel();
            }
        }

        public static async Task SaveSettingsAsync(QuanLyQuanBidaContext context, ClubSettingsModel model)
        {
            var state = await context.AiStates
                .FirstOrDefaultAsync(s => s.AiSessionId == null && s.StateKey == SettingsStateKey);
            var json = JsonSerializer.Serialize(model);

            if (state == null)
            {
                context.AiStates.Add(new AiState
                {
                    AiSessionId = null,
                    StateKey = SettingsStateKey,
                    StateValue = json,
                    UpdatedAt = DateTime.Now
                });
            }
            else
            {
                state.StateValue = json;
                state.UpdatedAt = DateTime.Now;
            }
            await context.SaveChangesAsync();
        }

        public static bool IsMinuteInRange(int minOfDay, int startMin, int endMin)
        {
            if (startMin == endMin) return true;
            if (startMin < endMin) return minOfDay >= startMin && minOfDay < endMin;
            return minOfDay >= startMin || minOfDay < endMin;
        }

        public static decimal GetRateForMinute(int minOfDay, List<TimeSlotPrice> typeSlots, decimal fallbackRate)
        {
            if (typeSlots == null || typeSlots.Count == 0) return fallbackRate > 0 ? fallbackRate : 59000m;
            var s1 = typeSlots[0];
            var s2 = typeSlots.Count >= 2 ? typeSlots[1] : s1;

            int s1Start = (int)s1.SlotStartTime.TotalMinutes;
            int s1End = (int)s1.SlotEndTime.TotalMinutes;
            return IsMinuteInRange(minOfDay, s1Start, s1End) ? s1.SlotPrice : s2.SlotPrice;
        }

        /// <summary>
        /// Tính tiền giờ chính xác theo từng phút qua các khung giờ (làm tròn block phút nếu cấu hình &amp; làm tròn 1.000đ).
        /// </summary>
        public static decimal CalculateTableFee(
            DateTime startTime,
            DateTime endTime,
            List<TimeSlotPrice> typeSlots,
            decimal fallbackBasePrice,
            int roundingBlockMinutes = 1,
            decimal surchargePercent = 0m)
        {
            if (endTime <= startTime) endTime = startTime.AddMinutes(1);
            int rawMinutes = Math.Max(1, (int)Math.Floor((endTime - startTime).TotalMinutes));

            int billMinutes = rawMinutes;
            if (roundingBlockMinutes > 1)
            {
                billMinutes = (int)Math.Ceiling(rawMinutes / (double)roundingBlockMinutes) * roundingBlockMinutes;
                billMinutes = Math.Max(roundingBlockMinutes, billMinutes);
            }

            decimal total = 0m;
            int startMinOfDay = startTime.Hour * 60 + startTime.Minute;
            for (int m = 0; m < billMinutes; m++)
            {
                int curMin = (startMinOfDay + m) % 1440;
                total += GetRateForMinute(curMin, typeSlots, fallbackBasePrice) / 60m;
            }

            if (surchargePercent > 0m)
            {
                total *= (1m + surchargePercent / 100m);
            }

            return Math.Round(total / 1000m, MidpointRounding.AwayFromZero) * 1000m;
        }

        /// <summary>
        /// Tính giảm giá đồng bộ từ Hạng Hội viên + Khuyến mãi + Tiền cọc đặt bàn.
        /// </summary>
        public static decimal CalculatePromotionDiscount(decimal tableAmount, decimal serviceAmount, Promotion? promo)
        {
            if (promo == null) return 0m;
            decimal subTotal = Math.Max(0m, tableAmount + serviceAmount);
            decimal pctDisc = (promo.DiscountPercent ?? 0m) > 0m
                ? Math.Round(tableAmount * (promo.DiscountPercent!.Value / 100m), 0)
                : 0m;
            decimal fixedDisc = promo.DiscountAmount ?? 0m;
            return Math.Min(subTotal, Math.Max(0m, pctDisc + fixedDisc));
        }

        public static void SyncCustomerTierByPoints(Customer customer, List<MembershipTier> tiers)
        {
            if (customer == null || tiers == null || tiers.Count == 0) return;
            var matched = tiers
                .Where(t => customer.AccumulatedPoints >= t.MinPoints)
                .OrderByDescending(t => t.MinPoints)
                .FirstOrDefault() ?? tiers.OrderBy(t => t.MinPoints).First();
            customer.MembershipTierId = matched.Id;
        }

        public static string BuildVietQrImageUrl(ClubSettingsModel cfg, decimal amount, string transferContent)
        {
            if (!string.IsNullOrWhiteSpace(cfg.CustomQrPath))
            {
                return "/" + cfg.CustomQrPath.TrimStart('/');
            }
            string bank = string.IsNullOrWhiteSpace(cfg.BankCode) ? "MB" : cfg.BankCode.Trim().ToUpperInvariant();
            string acc = string.IsNullOrWhiteSpace(cfg.AccountNumber) ? "0347987360" : cfg.AccountNumber.Trim();
            long amt = Math.Max(0, (long)Math.Round(amount, 0));
            string addInfo = Uri.EscapeDataString(string.IsNullOrWhiteSpace(transferContent) ? "BOLT BILLIARDS" : transferContent.Trim());
            string accName = Uri.EscapeDataString(string.IsNullOrWhiteSpace(cfg.AccountName) ? "DAO NGOC GIANG" : cfg.AccountName.Trim());
            return $"https://img.vietqr.io/image/{bank}-{acc}-compact2.png?amount={amt}&addInfo={addInfo}&accountName={accName}";
        }

        /// <summary>
        /// Đồng bộ chuẩn xác trạng thái 100% của toàn bộ BilliardTables với hóa đơn Đang chơi và lịch Reservations POS/Web Khách.
        /// Ngăn triệt để tình trạng bàn trống báo "Đang chơi" hoặc bàn đang mở bill báo "Trống".
        /// </summary>
        public static async Task SyncTableStatusesAsync(QuanLyQuanBidaContext context)
        {
            var tables = await context.BilliardTables.ToListAsync();
            if (tables.Count == 0) return;

            var openInvTableIds = (await context.Invoices.AsNoTracking()
                .Where(i => i.Status == "Đang chơi")
                .Select(i => i.BilliardTableId)
                .ToListAsync())
                .ToHashSet();

            var activeReservations = await context.Reservations.AsNoTracking()
                .Where(r => r.Status == "Chờ xác nhận" || r.Status == "Đã xác nhận" || r.Status == "Đã đặt cọc")
                .ToListAsync();

            var resByTable = activeReservations
                .GroupBy(r => r.BilliardTableId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var holdCutoff = DateTime.Now.AddHours(24);
            bool changed = false;

            foreach (var t in tables)
            {
                string desired;
                if (openInvTableIds.Contains(t.Id))
                {
                    desired = "Đang chơi";
                }
                else if (string.Equals(t.Status, "Bảo trì", StringComparison.OrdinalIgnoreCase))
                {
                    desired = "Bảo trì";
                }
                else if (resByTable.TryGetValue(t.Id, out var tableRes)
                         && tableRes.Any(r => r.ArrivalTime <= holdCutoff))
                {
                    desired = "Đã đặt trước";
                }
                else
                {
                    desired = "Trống";
                }

                if (!string.Equals(t.Status, desired, StringComparison.Ordinal))
                {
                    t.Status = desired;
                    changed = true;
                }
            }

            if (changed)
            {
                await context.SaveChangesAsync();
            }
        }
    }
}
