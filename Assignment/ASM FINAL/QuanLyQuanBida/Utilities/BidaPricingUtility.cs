using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Models;
using System;
using System.Collections.Generic;
using System.IO;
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
            using var _ = await StateLockUtility.AcquireAsync(SettingsStateKey);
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

        public static int GetSlotDurationMinutes(int startMin, int endMin)
        {
            if (startMin == endMin) return 1440;
            return endMin > startMin ? endMin - startMin : 1440 - (startMin - endMin);
        }

        public static decimal GetRateForMinute(int minOfDay, List<TimeSlotPrice> typeSlots, decimal fallbackRate)
        {
            if (typeSlots == null || typeSlots.Count == 0) return fallbackRate > 0 ? fallbackRate : 59000m;
            var bestMatch = typeSlots
                .Where(slot => IsMinuteInRange(minOfDay, (int)slot.SlotStartTime.TotalMinutes, (int)slot.SlotEndTime.TotalMinutes))
                .OrderBy(slot => GetSlotDurationMinutes((int)slot.SlotStartTime.TotalMinutes, (int)slot.SlotEndTime.TotalMinutes))
                .ThenByDescending(slot => slot.Id)
                .FirstOrDefault();

            return bestMatch?.SlotPrice ?? (fallbackRate > 0 ? fallbackRate : 59000m);
        }

        /// <summary>
        /// Định dạng danh sách mọi khung giờ (0..N) của một loại bàn để đồng bộ cho Trang chủ Web & Chatbot AI.
        /// </summary>
        public static string FormatTimeSlotsSummary(List<TimeSlotPrice>? typeSlots, decimal fallbackBasePrice, string separator = " | ")
        {
            if (typeSlots == null || typeSlots.Count == 0)
            {
                decimal rate = fallbackBasePrice > 0m ? fallbackBasePrice : 59000m;
                return $"{rate:N0}đ/h (Giá chuẩn 24/24)";
            }

            return string.Join(separator, typeSlots
                .OrderBy(s => s.SlotStartTime)
                .ThenBy(s => s.Id)
                .Select(s => $"{s.SlotPrice:N0}đ/h ({s.SlotStartTime:hh\\:mm}-{s.SlotEndTime:hh\\:mm})"));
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

            decimal totalPerHourSum = 0m;
            int startMinOfDay = startTime.Hour * 60 + startTime.Minute;
            for (int m = 0; m < billMinutes; m++)
            {
                int curMin = (startMinOfDay + m) % 1440;
                totalPerHourSum += GetRateForMinute(curMin, typeSlots, fallbackBasePrice);
            }
            decimal total = totalPerHourSum / 60m;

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
            string bank = Uri.EscapeDataString(string.IsNullOrWhiteSpace(cfg.BankCode) ? "MB" : cfg.BankCode.Trim().ToUpperInvariant());
            string acc = Uri.EscapeDataString(string.IsNullOrWhiteSpace(cfg.AccountNumber) ? "0347987360" : cfg.AccountNumber.Trim());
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

        /// <summary>
        /// Lưu file ảnh tải lên vào thư mục wwwroot/{relativeFolder} (chấp nhận jpg/jpeg/png/webp/gif) và trả về đường dẫn tương đối.
        /// </summary>
        public static async Task<(bool Ok, string? RelativePath, string ErrorMessage)> SaveUploadedImageAsync(
            IFormFile? file,
            string webRootPath,
            string relativeFolder,
            string filePrefix,
            int maxSizeMb = 10)
        {
            if (file == null || file.Length == 0) return (true, null, "");

            var ext = Path.GetExtension(file.FileName)?.ToLowerInvariant() ?? "";
            var allowedExts = new[] { ".jpg", ".jpeg", ".png", ".webp", ".gif" };
            if (!allowedExts.Contains(ext))
            {
                return (false, null, "Chỉ chấp nhận định dạng ảnh .jpg, .jpeg, .png, .webp hoặc .gif.");
            }

            if (file.Length > maxSizeMb * 1024L * 1024L)
            {
                return (false, null, $"Dung lượng ảnh không được vượt quá {maxSizeMb}MB.");
            }

            // Kiểm tra chữ ký byte đầu (magic bytes) để chặn tệp giả đuôi ảnh
            var header = new byte[12];
            int bytesRead;
            using (var checkStream = file.OpenReadStream())
            {
                bytesRead = await checkStream.ReadAsync(header.AsMemory(0, header.Length));
            }
            bool isValidMagic = ext switch
            {
                ".jpg" or ".jpeg" => bytesRead >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF,
                ".png" => bytesRead >= 8 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47,
                ".gif" => bytesRead >= 4 && header[0] == 0x47 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x38,
                ".webp" => bytesRead >= 12 && header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46
                                           && header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50,
                _ => false
            };
            if (!isValidMagic)
            {
                return (false, null, "Nội dung tệp không phải hình ảnh hợp lệ (JPG/PNG/WEBP/GIF).");
            }

            var cleanFolder = relativeFolder.Trim('/', '\\').Replace('\\', '/');
            var folderPhysical = Path.Combine(webRootPath, cleanFolder.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(folderPhysical);

            var safePrefix = string.IsNullOrWhiteSpace(filePrefix) ? "img" : filePrefix.Trim('_');
            var fileName = $"{safePrefix}_{Guid.NewGuid():N}{ext}";
            var physicalPath = Path.Combine(folderPhysical, fileName);

            await using (var stream = new FileStream(physicalPath, FileMode.Create))
            {
                await file.CopyToAsync(stream);
            }

            return (true, $"{cleanFolder}/{fileName}", "");
        }

        /// <summary>
        /// Thêm mới bàn Bida cùng thiết bị mặc định, trả về (Ok, Message, CreatedTableId).
        /// </summary>
        public static async Task<(bool Ok, string Message, int? TableId)> CreateTableAsync(
            QuanLyQuanBidaContext context,
            string code,
            string name,
            int tableAreaId,
            int tableTypeId)
        {
            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name))
            {
                return (false, "Vui lòng nhập đầy đủ mã bàn và tên bàn.", null);
            }

            var normCode = code.Trim().ToUpperInvariant();
            if (normCode.Length > 20)
            {
                return (false, "Mã bàn tối đa 20 ký tự.", null);
            }

            if (await context.BilliardTables.AnyAsync(t => t.Code == normCode))
            {
                return (false, $"Mã bàn '{normCode}' đã tồn tại.", null);
            }

            var areaExists = await context.TableAreas.AnyAsync(a => a.Id == tableAreaId);
            var typeExists = await context.TableTypes.AnyAsync(t => t.Id == tableTypeId);
            if (!areaExists || !typeExists)
            {
                return (false, "Khu vực hoặc loại bàn không hợp lệ.", null);
            }

            var newTable = new BilliardTable
            {
                Code = normCode,
                Name = ValidationUtility.Truncate(name.Trim(), 50),
                TableAreaId = tableAreaId,
                TableTypeId = tableTypeId,
                Status = "Trống"
            };
            context.BilliardTables.Add(newTable);
            await context.SaveChangesAsync();

            context.TableEquipments.Add(new TableEquipment
            {
                BilliardTableId = newTable.Id,
                Name = "Bộ bi Aramith Pro Cup + Đèn LED 3 chao + Cơ CLB tiêu chuẩn",
                Quantity = 1,
                Status = "Hoạt động tốt"
            });
            await context.SaveChangesAsync();

            return (true, $"Đã thêm bàn mới '{newTable.Name}' ({normCode}) và thiết bị đi kèm.", newTable.Id);
        }

        /// <summary>
        /// Cập nhật thông tin bàn Bida (mã, tên, khu vực, loại bàn).
        /// </summary>
        public static async Task<(bool Ok, string Message)> UpdateTableAsync(
            QuanLyQuanBidaContext context,
            int id,
            string code,
            string name,
            int tableAreaId,
            int tableTypeId)
        {
            var table = await context.BilliardTables.FindAsync(id);
            if (table == null) return (false, "Không tìm thấy bàn cần cập nhật.");

            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name))
            {
                return (false, "Mã bàn và tên bàn không được để trống.");
            }

            var normCode = code.Trim().ToUpperInvariant();
            if (normCode.Length > 20)
            {
                return (false, "Mã bàn tối đa 20 ký tự.");
            }

            if (await context.BilliardTables.AnyAsync(t => t.Code == normCode && t.Id != id))
            {
                return (false, $"Mã bàn '{normCode}' đã được sử dụng cho bàn khác.");
            }

            var areaExists = await context.TableAreas.AnyAsync(a => a.Id == tableAreaId);
            var typeExists = await context.TableTypes.AnyAsync(t => t.Id == tableTypeId);
            if (!areaExists || !typeExists)
            {
                return (false, "Khu vực hoặc loại bàn không hợp lệ.");
            }

            if (string.Equals(table.Status, "Đang chơi", StringComparison.OrdinalIgnoreCase) && table.TableTypeId != tableTypeId)
            {
                return (false, $"Bàn '{table.Name}' ({table.Code}) đang có khách chơi, không thể đổi Loại bàn giữa chừng! Hãy thanh toán hoặc chuyển bàn trước.");
            }

            table.Code = normCode;
            table.Name = ValidationUtility.Truncate(name.Trim(), 50);
            table.TableAreaId = tableAreaId;
            table.TableTypeId = tableTypeId;

            await context.SaveChangesAsync();
            return (true, $"Đã cập nhật bàn '{table.Name}' ({table.Code}) thành công!");
        }

        /// <summary>
        /// Xóa bàn Bida an toàn — chỉ cho phép xóa bàn chưa phát sinh lịch sử hóa đơn/đặt bàn/chuyển bàn/bảo trì/trận đấu và không Đang chơi.
        /// </summary>
        public static async Task<(bool Ok, string Message)> DeleteTableAsync(QuanLyQuanBidaContext context, int id)
        {
            var table = await context.BilliardTables.FindAsync(id);
            if (table == null) return (false, "Không tìm thấy bàn cần xóa.");

            if (string.Equals(table.Status, "Đang chơi", StringComparison.OrdinalIgnoreCase))
            {
                return (false, $"Bàn '{table.Name}' ({table.Code}) đang có khách chơi, không thể xóa!");
            }

            bool hasRefs = await context.Invoices.AnyAsync(i => i.BilliardTableId == id)
                || await context.Reservations.AnyAsync(r => r.BilliardTableId == id)
                || await context.Matches.AnyAsync(m => m.BilliardTableId == id)
                || await context.TableTransfers.AnyAsync(tr => tr.FromTableId == id || tr.ToTableId == id)
                || await context.TableMaintenances.AnyAsync(m => m.BilliardTableId == id);

            if (hasRefs)
            {
                return (false, $"Bàn '{table.Name}' ({table.Code}) đã có lịch sử hóa đơn/đặt bàn/bảo trì nên không thể xóa khỏi CSDL. Vui lòng dùng tính năng Bảo trì thay thế!");
            }

            var eqs = await context.TableEquipments.Where(e => e.BilliardTableId == id).ToListAsync();
            if (eqs.Count > 0) context.TableEquipments.RemoveRange(eqs);

            string label = $"{table.Name} ({table.Code})";
            context.BilliardTables.Remove(table);
            await context.SaveChangesAsync();

            return (true, $"Đã xóa bàn '{label}' khỏi hệ thống!");
        }

        private static async Task SyncTableTypeBasePriceAsync(QuanLyQuanBidaContext context, int tableTypeId)
        {
            var firstSlot = await context.TimeSlotPrices
                .Where(s => s.TableTypeId == tableTypeId)
                .OrderBy(s => s.Id)
                .FirstOrDefaultAsync();
            if (firstSlot != null)
            {
                var tt = await context.TableTypes.FindAsync(tableTypeId);
                if (tt != null) tt.BasePrice = firstSlot.SlotPrice;
            }
        }

        /// <summary>
        /// Thêm mới khung giờ tính giá cho loại bàn và đồng bộ ngay sang POS.
        /// </summary>
        public static async Task<(bool Ok, string Message)> CreateTimeSlotAsync(
            QuanLyQuanBidaContext context,
            int tableTypeId,
            string startTime,
            string endTime,
            decimal slotPrice)
        {
            var tType = await context.TableTypes.FindAsync(tableTypeId);
            if (tType == null) return (false, "Loại bàn không hợp lệ.");

            if (!TimeSpan.TryParse(startTime, out var tsStart) || !TimeSpan.TryParse(endTime, out var tsEnd)
                || tsStart < TimeSpan.Zero || tsStart >= TimeSpan.FromDays(1)
                || tsEnd < TimeSpan.Zero || tsEnd >= TimeSpan.FromDays(1)
                || slotPrice < 0)
            {
                return (false, "Giờ bắt đầu, giờ kết thúc (00:00–23:59) hoặc đơn giá không hợp lệ.");
            }

            bool dup = await context.TimeSlotPrices.AnyAsync(s =>
                s.TableTypeId == tableTypeId && s.SlotStartTime == tsStart && s.SlotEndTime == tsEnd);
            if (dup)
            {
                return (false, $"Khung giờ {tsStart:hh\\:mm} – {tsEnd:hh\\:mm} cho {tType.Name} đã tồn tại.");
            }

            context.TimeSlotPrices.Add(new TimeSlotPrice
            {
                TableTypeId = tableTypeId,
                SlotStartTime = tsStart,
                SlotEndTime = tsEnd,
                SlotPrice = slotPrice
            });
            await context.SaveChangesAsync();
            await SyncTableTypeBasePriceAsync(context, tableTypeId);
            await context.SaveChangesAsync();

            return (true, $"Đã thêm khung giờ {tsStart:hh\\:mm} – {tsEnd:hh\\:mm} ({slotPrice:N0} đ/giờ) cho {tType.Name}. Sơ đồ bàn POS đã áp dụng ngay!");
        }

        /// <summary>
        /// Cập nhật giờ bắt đầu, giờ kết thúc và đơn giá cho một khung giờ.
        /// </summary>
        public static async Task<(bool Ok, string Message)> UpdateTimeSlotAsync(
            QuanLyQuanBidaContext context,
            int id,
            string startTime,
            string endTime,
            decimal slotPrice)
        {
            var slot = await context.TimeSlotPrices.FindAsync(id);
            if (slot == null) return (false, "Không tìm thấy khung giờ cần cập nhật.");

            if (!TimeSpan.TryParse(startTime, out var tsStart) || !TimeSpan.TryParse(endTime, out var tsEnd)
                || tsStart < TimeSpan.Zero || tsStart >= TimeSpan.FromDays(1)
                || tsEnd < TimeSpan.Zero || tsEnd >= TimeSpan.FromDays(1)
                || slotPrice < 0)
            {
                return (false, "Giờ bắt đầu, giờ kết thúc (00:00–23:59) hoặc đơn giá không hợp lệ.");
            }

            bool dup = await context.TimeSlotPrices.AnyAsync(s =>
                s.Id != id && s.TableTypeId == slot.TableTypeId && s.SlotStartTime == tsStart && s.SlotEndTime == tsEnd);
            if (dup)
            {
                return (false, $"Khung giờ {tsStart:hh\\:mm} – {tsEnd:hh\\:mm} đã tồn tại cho loại bàn này.");
            }

            slot.SlotStartTime = tsStart;
            slot.SlotEndTime = tsEnd;
            slot.SlotPrice = slotPrice;

            await context.SaveChangesAsync();
            await SyncTableTypeBasePriceAsync(context, slot.TableTypeId);
            await context.SaveChangesAsync();

            var tType = await context.TableTypes.FindAsync(slot.TableTypeId);
            return (true, $"Đã cập nhật khung giờ {tsStart:hh\\:mm} – {tsEnd:hh\\:mm} ({slotPrice:N0} đ/giờ) cho {tType?.Name}. Sơ đồ bàn POS đã tự động áp dụng biểu phí mới!");
        }

        /// <summary>
        /// Xóa khung giờ tính giá. Nếu loại bàn không còn khung nào, hệ thống tự fallback về BasePrice của loại bàn.
        /// </summary>
        public static async Task<(bool Ok, string Message)> DeleteTimeSlotAsync(QuanLyQuanBidaContext context, int id)
        {
            var slot = await context.TimeSlotPrices.FindAsync(id);
            if (slot == null) return (false, "Không tìm thấy khung giờ cần xóa.");

            int typeId = slot.TableTypeId;
            var tType = await context.TableTypes.FindAsync(typeId);
            string desc = $"{slot.SlotStartTime:hh\\:mm} – {slot.SlotEndTime:hh\\:mm}";

            context.TimeSlotPrices.Remove(slot);
            await context.SaveChangesAsync();
            await SyncTableTypeBasePriceAsync(context, typeId);
            await context.SaveChangesAsync();

            return (true, $"Đã xóa khung giờ {desc} của {tType?.Name ?? $"Loại #{typeId}"}.");
        }
    }
}
