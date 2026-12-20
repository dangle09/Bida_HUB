using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace QuanLyQuanBida.Utilities
{
    public class ParticipantFeeMeta
    {
        public bool IsPaid { get; set; }
        public string PaymentMethod { get; set; } = "Chờ thu tại quầy";
        public decimal AmountPaid { get; set; }
        public DateTime? PaidAt { get; set; }
        public int? InvoiceId { get; set; }
        public string InvoiceCode { get; set; } = "";
        public string RankNote { get; set; } = "";
        public string ClubName { get; set; } = "";
        public string ChallengeResult { get; set; } = "";
        public string PreferredPaymentMethod { get; set; } = "";
    }

    public class TournamentMetaModel
    {
        public int MaxParticipants { get; set; } = 40;
        public string FormatNote { get; set; } = "Vòng loại BO1 • Tứ kết/Bán kết BO3 • Chung kết BO5";
        /// <summary>
        /// "StandardBracket" (Nhánh BO1/BO3/BO5) hoặc "MasterSoloChallenge" (Solo BO3 với 3 Kiện Tướng)
        /// </summary>
        public string TournamentKind { get; set; } = "StandardBracket";

        [JsonIgnore]
        public Dictionary<int, ParticipantFeeMeta> ParticipantFees { get; set; } = new();
    }

    /// <summary>
    /// Thư viện tĩnh xử lý nghiệp vụ Giải Đấu (100% EF Core MVC):
    /// - Lưu tách AiStates (TOURNAMENT_META_{id}, TOURNAMENT_FEE_{tid}_{cid}, TOURNAMENT_RULES_{tid}_P{n}) không bao giờ tràn 4000 ký tự
    /// - Giải Nhánh Chuẩn: Vòng loại BO1 -> Tứ kết BO3 -> Bán kết BO3 -> Chung kết BO5
    /// - Giải Solo Kiện Tướng Làng Cơ: Random 1/3 Kiện tướng CLB, đấu BO3 1 trận phân thắng bại
    /// - Khóa chấm tỷ số nếu chưa chuyển sang "Đang thi đấu"; tự đánh số phân biệt nếu trùng tên
    /// </summary>
    public static class TournamentUtility
    {
        public const string SplitStorageFlagKey = "TOURNAMENT_SPLIT_STORAGE_V4";
        public static readonly string[] MasterCodes = { "KT_DANG", "KT_GIANG", "KT_SANG" };

        private static readonly JsonSerializerOptions SafeJsonOpts = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static string MetaKey(int tournamentId) => $"TOURNAMENT_META_{tournamentId}";
        public static string FeeKey(int tournamentId, int customerId) => $"TOURNAMENT_FEE_{tournamentId}_{customerId}";
        public static string FeePrefix(int tournamentId) => $"TOURNAMENT_FEE_{tournamentId}_";
        public static string RulesPrefix(int tournamentId) => $"TOURNAMENT_RULES_{tournamentId}_P";

        public static bool IsMasterCustomerCode(string? code)
            => !string.IsNullOrWhiteSpace(code) && code.StartsWith("KT_", StringComparison.OrdinalIgnoreCase);

        public static bool IsWalkInCustomer(Customer? c)
        {
            if (c == null) return true;
            return CustomerCodeUtility.IsWalkInCode(c.Code)
                || CustomerCodeUtility.IsSystemWalkInCode(c.Code)
                || c.FullName.Equals("Khách vãng lai", StringComparison.OrdinalIgnoreCase);
        }

        public static bool CanScoreTournament(string? status)
        {
            if (string.IsNullOrWhiteSpace(status)) return false;
            if (status.Contains("Sắp", StringComparison.OrdinalIgnoreCase)
                || status.Contains("Mở", StringComparison.OrdinalIgnoreCase)
                || status.Contains("Kết thúc", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return status.Contains("Đang thi", StringComparison.OrdinalIgnoreCase)
                || status.Contains("diễn ra", StringComparison.OrdinalIgnoreCase);
        }

        public static (string BoLabel, int WinsRequired, int MaxGames) GetMatchFormat(string? tournamentKind, string? roundName)
        {
            if (string.Equals(tournamentKind, "MasterSoloChallenge", StringComparison.OrdinalIgnoreCase))
            {
                return ("BO3", 2, 3);
            }

            if (!string.IsNullOrWhiteSpace(roundName))
            {
                if (roundName.StartsWith("Chung Kết", StringComparison.OrdinalIgnoreCase))
                    return ("BO5", 3, 5);
                if (roundName.StartsWith("Vòng 1/8", StringComparison.OrdinalIgnoreCase)
                    || roundName.StartsWith("Tứ Kết", StringComparison.OrdinalIgnoreCase)
                    || roundName.Contains("Bán Kết", StringComparison.OrdinalIgnoreCase))
                    return ("BO3", 2, 3);
            }

            return ("BO1", 1, 1);
        }

        public static int GetWebStatusSortOrder(string? status)
        {
            if (string.IsNullOrWhiteSpace(status)) return 3;
            if (status.Contains("mở", StringComparison.OrdinalIgnoreCase)) return 1;
            if (status.Contains("đang thi", StringComparison.OrdinalIgnoreCase) || (status.Contains("diễn ra", StringComparison.OrdinalIgnoreCase) && !status.Contains("sắp", StringComparison.OrdinalIgnoreCase))) return 2;
            if (status.Contains("sắp", StringComparison.OrdinalIgnoreCase)) return 3;
            if (status.Contains("kết thúc", StringComparison.OrdinalIgnoreCase)) return 4;
            return 3;
        }

        private class LegacyMetaWithFees
        {
            public int MaxParticipants { get; set; } = 40;
            public string FormatNote { get; set; } = "";
            public string TournamentKind { get; set; } = "StandardBracket";
            public Dictionary<int, ParticipantFeeMeta>? ParticipantFees { get; set; }
        }

        public static TournamentMetaModel GetMeta(QuanLyQuanBidaContext context, int tournamentId)
        {
            var meta = new TournamentMetaModel();
            var state = context.AiStates.AsNoTracking()
                .FirstOrDefault(s => s.AiSessionId == null && s.StateKey == MetaKey(tournamentId));
            if (state != null && !string.IsNullOrWhiteSpace(state.StateValue))
            {
                try
                {
                    var parsed = JsonSerializer.Deserialize<LegacyMetaWithFees>(state.StateValue, SafeJsonOpts);
                    if (parsed != null)
                    {
                        meta.MaxParticipants = parsed.MaxParticipants > 0 ? parsed.MaxParticipants : 40;
                        meta.FormatNote = parsed.FormatNote;
                        meta.TournamentKind = string.IsNullOrWhiteSpace(parsed.TournamentKind) ? "StandardBracket" : parsed.TournamentKind;
                        if (parsed.ParticipantFees != null)
                        {
                            foreach (var kv in parsed.ParticipantFees) meta.ParticipantFees[kv.Key] = kv.Value;
                        }
                    }
                }
                catch
                {
                }
            }

            string prefix = FeePrefix(tournamentId);
            var feeRows = context.AiStates.AsNoTracking()
                .Where(s => s.AiSessionId == null && s.StateKey.StartsWith(prefix))
                .ToList();
            foreach (var row in feeRows)
            {
                if (int.TryParse(row.StateKey.Substring(prefix.Length), out int cid))
                {
                    try
                    {
                        var fm = JsonSerializer.Deserialize<ParticipantFeeMeta>(row.StateValue, SafeJsonOpts);
                        if (fm != null) meta.ParticipantFees[cid] = fm;
                    }
                    catch
                    {
                    }
                }
            }

            return meta;
        }

        public static Dictionary<int, TournamentMetaModel> GetAllMetas(QuanLyQuanBidaContext context, IEnumerable<int> tournamentIds)
        {
            var ids = tournamentIds.Distinct().ToList();
            var result = ids.ToDictionary(id => id, _ => new TournamentMetaModel());
            if (!ids.Any()) return result;

            var metaKeys = ids.Select(MetaKey).ToHashSet();
            var allStates = context.AiStates.AsNoTracking()
                .Where(s => s.AiSessionId == null && (metaKeys.Contains(s.StateKey) || s.StateKey.StartsWith("TOURNAMENT_FEE_")))
                .ToList();

            foreach (var st in allStates)
            {
                if (st.StateKey.StartsWith("TOURNAMENT_META_") && int.TryParse(st.StateKey.Substring(16), out int tid) && result.TryGetValue(tid, out var tm))
                {
                    try
                    {
                        var parsed = JsonSerializer.Deserialize<LegacyMetaWithFees>(st.StateValue, SafeJsonOpts);
                        if (parsed != null)
                        {
                            tm.MaxParticipants = parsed.MaxParticipants > 0 ? parsed.MaxParticipants : 40;
                            tm.FormatNote = parsed.FormatNote;
                            tm.TournamentKind = string.IsNullOrWhiteSpace(parsed.TournamentKind) ? "StandardBracket" : parsed.TournamentKind;
                            if (parsed.ParticipantFees != null)
                            {
                                foreach (var kv in parsed.ParticipantFees) tm.ParticipantFees[kv.Key] = kv.Value;
                            }
                        }
                    }
                    catch { }
                }
                else if (st.StateKey.StartsWith("TOURNAMENT_FEE_"))
                {
                    var parts = st.StateKey.Split('_');
                    if (parts.Length == 4 && int.TryParse(parts[2], out int ftid) && int.TryParse(parts[3], out int fcid) && result.TryGetValue(ftid, out var tm2))
                    {
                        try
                        {
                            var fm = JsonSerializer.Deserialize<ParticipantFeeMeta>(st.StateValue, SafeJsonOpts);
                            if (fm != null) tm2.ParticipantFees[fcid] = fm;
                        }
                        catch { }
                    }
                }
            }

            return result;
        }

        public static async Task SaveMetaAsync(QuanLyQuanBidaContext context, int tournamentId, TournamentMetaModel meta)
        {
            string key = MetaKey(tournamentId);
            using var _ = await StateLockUtility.AcquireAsync(key);
            string json = JsonSerializer.Serialize(new
            {
                meta.MaxParticipants,
                meta.FormatNote,
                meta.TournamentKind
            }, SafeJsonOpts);

            var state = await context.AiStates.FirstOrDefaultAsync(s => s.AiSessionId == null && s.StateKey == key);
            if (state == null)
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
                state.StateValue = json;
                state.UpdatedAt = DateTime.Now;
            }
            await context.SaveChangesAsync();
        }

        public static async Task SaveParticipantFeeAsync(QuanLyQuanBidaContext context, int tournamentId, int customerId, ParticipantFeeMeta fee)
        {
            string key = FeeKey(tournamentId, customerId);
            using var _ = await StateLockUtility.AcquireAsync(key);
            string json = JsonSerializer.Serialize(fee, SafeJsonOpts);
            if (json.Length > 3900) json = json[..3900];

            var state = await context.AiStates.FirstOrDefaultAsync(s => s.AiSessionId == null && s.StateKey == key);
            if (state == null)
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
                state.StateValue = json;
                state.UpdatedAt = DateTime.Now;
            }
            await context.SaveChangesAsync();
        }

        public static string SanitizeRulesHtml(string? rawHtml)
        {
            if (string.IsNullOrWhiteSpace(rawHtml)) return "";
            string clean = System.Text.RegularExpressions.Regex.Replace(rawHtml, @"<\s*(script|iframe|object|embed|style|link|meta|svg|math|form|details)[^>]*>[\s\S]*?<\s*/\s*\1\s*>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            clean = System.Text.RegularExpressions.Regex.Replace(clean, @"<\s*(script|iframe|object|embed|link|meta|img)[^>]*\/?>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            clean = System.Text.RegularExpressions.Regex.Replace(clean, @"[\s/]+on\w+\s*=\s*(['""]).*?\1", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            clean = System.Text.RegularExpressions.Regex.Replace(clean, @"[\s/]+on\w+\s*=\s*[^\s>]+", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            clean = System.Text.RegularExpressions.Regex.Replace(clean, @"(javascript|vbscript|data)\s*:", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return clean.Trim();
        }

        public static string BuildDefaultRulesHtml(string? kind, string? tourName, int maxP)
        {
            if (string.Equals(kind, "MasterSoloChallenge", StringComparison.OrdinalIgnoreCase))
            {
                return $@"
<div class='rule-doc'>
    <div class='d-flex flex-wrap align-items-center justify-content-between gap-2 pb-2 mb-3 border-bottom border-secondary border-opacity-50'>
        <h6 class='fw-bold text-white mb-0'><i class='bi bi-lightning-charge text-info me-2'></i>THỂ LỆ SOLO CÙNG KIỆN TƯỚNG LÀNG CƠ</h6>
        <span class='badge bg-info text-dark fw-bold'>SOLO BO3 • TỐI ĐA {maxP} SUẤT</span>
    </div>
    <ul class='ps-3 mb-0' style='line-height: 1.75; color: #cbd5e1;'>
        <li class='mb-2'><strong class='text-white'>3 Kiện Tướng tiếp chiêu:</strong> <span style='color:#a6ff00;'>Master Lê Nhật Đăng</span> (Kiện tướng QG), <span style='color:#38bdf8;'>HLV Đào Ngọc Giang</span> (HLV Trưởng) &amp; <span style='color:#fbbf24;'>Cơ Thủ T.N.T Sang</span> (Đại sứ CLB).</li>
        <li class='mb-2'><strong class='text-info'>Bốc thăm ngẫu nhiên tức thì:</strong> Ngay sau khi ghi danh, hệ thống ghép bạn ngẫu nhiên gặp <strong>1 trong 3 Kiện Tướng</strong> trên bàn VIP.</li>
        <li class='mb-2'><strong class='text-warning'>Đánh nhanh thắng gọn (BO3):</strong> Thi đấu duy nhất 1 trận chạm <strong>2 ván thắng</strong> (2-0 hoặc 2-1). Thắng Kiện Tướng lập tức <strong>ăn giải ngay</strong>; thua sẽ dừng cuộc chơi.</li>
        <li class='mb-0'><strong class='text-white'>Quy định bàn đấu:</strong> Có mặt trước giờ thi đấu 10 phút, tuân thủ điều hành của trọng tài bàn CLB.</li>
    </ul>
</div>";
            }

            return $@"
<div class='rule-doc'>
    <div class='d-flex flex-wrap align-items-center justify-content-between gap-2 pb-2 mb-3 border-bottom border-secondary border-opacity-50'>
        <h6 class='fw-bold text-white mb-0'><i class='bi bi-trophy text-warning me-2'></i>BỘ LUẬT THI ĐẤU: {System.Net.WebUtility.HtmlEncode(tourName ?? "GIẢI BIDA CLB")}</h6>
        <span class='badge text-dark fw-bold' style='background: #a6ff00;'>{maxP} CƠ THỦ</span>
    </div>
    <ul class='ps-3 mb-0' style='line-height: 1.75; color: #cbd5e1;'>
        <li class='mb-2'><strong class='text-white'>Luật chung:</strong> Áp dụng luật Pool 9-Ball WPA, luân phiên đề bi. Cơ thủ có mặt trước 15 phút; trễ quá 10 phút xử thua cuộc.</li>
        <li class='mb-2'><strong style='color:#38bdf8;'>Vòng Loại (BO1):</strong> Đấu <strong>1 ván quyết định (1 - 0)</strong>. Tự động ghép cặp khi đăng ký; nếu lẻ người sẽ tạm giữ vị trí chờ ghép ngay khi có cơ thủ kế tiếp.</li>
        <li class='mb-2'><strong style='color:#38bdf8;'>Phân nhánh Tứ Kết cùng tầm:</strong> Kết thúc toàn bộ Vòng Loại, Top 8 người thắng có hiệu số &amp; điểm ấn tượng nhất được ghép gặp đối thủ <strong>ngang trình độ</strong>.</li>
        <li class='mb-2'><strong style='color:#fbbf24;'>Tứ Kết &amp; Bán Kết (BO3):</strong> Chạm <strong>2 ván thắng</strong> trước giành vé đi tiếp (2-0 hoặc 2-1).</li>
        <li class='mb-0'><strong style='color:#a6ff00;'>Chung Kết (BO5):</strong> Chạm <strong>3 ván thắng</strong> trước lên ngôi Vô Địch.</li>
    </ul>
</div>";
        }

        public static string GetRulesHtml(QuanLyQuanBidaContext context, int tournamentId, string? kind = null, string? tourName = null, int maxP = 40)
        {
            string prefix = RulesPrefix(tournamentId);
            var chunks = context.AiStates.AsNoTracking()
                .Where(s => s.AiSessionId == null && s.StateKey.StartsWith(prefix))
                .OrderBy(s => s.StateKey)
                .ToList();

            if (chunks.Any())
            {
                var combined = string.Concat(chunks.Select(c => c.StateValue));
                if (!string.IsNullOrWhiteSpace(combined))
                    return SanitizeRulesHtml(combined);
            }

            return BuildDefaultRulesHtml(kind, tourName, maxP);
        }

        public static async Task SaveRulesHtmlAsync(QuanLyQuanBidaContext context, int tournamentId, string? rawHtml)
        {
            string prefix = RulesPrefix(tournamentId);
            var existingChunks = await context.AiStates
                .Where(s => s.AiSessionId == null && s.StateKey.StartsWith(prefix))
                .ToListAsync();
            if (existingChunks.Any())
            {
                context.AiStates.RemoveRange(existingChunks);
                await context.SaveChangesAsync();
            }

            string clean = SanitizeRulesHtml(rawHtml);
            if (string.IsNullOrWhiteSpace(clean)) return;

            const int chunkSize = 3800;
            int idx = 0;
            for (int pos = 0; pos < clean.Length; pos += chunkSize)
            {
                string slice = clean.Substring(pos, Math.Min(chunkSize, clean.Length - pos));
                context.AiStates.Add(new AiState
                {
                    AiSessionId = null,
                    StateKey = $"{prefix}{idx:D2}",
                    StateValue = slice,
                    UpdatedAt = DateTime.Now
                });
                idx++;
            }
            await context.SaveChangesAsync();
        }

        /// <summary>
        /// Tạo hoặc lấy hồ sơ cơ thủ tham gia giải:
        /// - Nếu tên trùng với cơ thủ đã có trong giải -> tự động đánh số (2), (3)... để phân biệt rạch ròi
        /// - Nếu dùng SĐT trùng với người đã có trong giải -> tạo hồ sơ mới đánh số để không bị báo lỗi chặn nhầm
        /// </summary>
        public static async Task<Customer> ResolveCustomerForTournamentAsync(
            QuanLyQuanBidaContext context,
            Tournament tour,
            string fullName,
            string phoneNumber,
            bool createOfficialIfNew = true)
        {
            string cleanName = ValidationUtility.CleanText(fullName);
            string cleanPhone = ValidationUtility.NormalizePhone(phoneNumber);

            if (!string.IsNullOrWhiteSpace(cleanPhone))
            {
                var matchesByPhone = await context.Customers
                    .Where(c => c.PhoneNumber == cleanPhone
                                && !c.Code.StartsWith("KT_")
                                && c.Code != CustomerCodeUtility.SystemWalkInCode)
                    .ToListAsync();

                var existingOfficial = matchesByPhone.FirstOrDefault(c => !CustomerCodeUtility.IsWalkInCode(c.Code));
                if (existingOfficial != null)
                {
                    return existingOfficial;
                }

                var existingWalkIn = matchesByPhone.FirstOrDefault(c => CustomerCodeUtility.IsWalkInCode(c.Code));
                if (existingWalkIn != null)
                {
                    if (createOfficialIfNew)
                    {
                        var bronzeId = await context.MembershipTiers.OrderBy(m => m.MinPoints).Select(m => m.Id).FirstOrDefaultAsync();
                        if (bronzeId <= 0) bronzeId = 1;
                        existingWalkIn.MembershipTierId = bronzeId;
                        existingWalkIn.Code = await CustomerCodeUtility.GenerateNextCodeForTierAsync(context, bronzeId);
                        if (!string.IsNullOrWhiteSpace(cleanName))
                            existingWalkIn.FullName = ValidationUtility.Truncate(cleanName, 95);
                        await context.SaveChangesAsync();
                    }
                    return existingWalkIn;
                }
            }

            var stdTierId = await context.MembershipTiers
                .OrderBy(m => m.MinPoints)
                .Select(m => m.Id)
                .FirstOrDefaultAsync();
            if (stdTierId <= 0) stdTierId = 1;

            string newCode = (createOfficialIfNew && !string.IsNullOrWhiteSpace(cleanPhone))
                ? await CustomerCodeUtility.GenerateNextCodeForTierAsync(context, stdTierId)
                : await CustomerCodeUtility.GenerateNextWalkInCodeAsync(context);

            var newCust = new Customer
            {
                MembershipTierId = stdTierId,
                Code = newCode,
                FullName = ValidationUtility.Truncate(cleanName, 95),
                PhoneNumber = ValidationUtility.Truncate(cleanPhone, 15),
                AccumulatedPoints = 0,
                AccountBalance = 0m,
                CreatedAt = DateTime.Now
            };
            context.Customers.Add(newCust);
            await context.SaveChangesAsync();
            return newCust;
        }

        public static async Task<List<Customer>> EnsureMasterAccountsAsync(QuanLyQuanBidaContext context)
        {
            var tierId = await context.MembershipTiers.OrderByDescending(t => t.MinPoints).Select(t => t.Id).FirstOrDefaultAsync();
            if (tierId <= 0) tierId = 1;

            var defs = new[]
            {
                ("KT_DANG", "Master Lê Nhật Đăng", "0901000001"),
                ("KT_GIANG", "HLV Đào Ngọc Giang", "0901000002"),
                ("KT_SANG", "Cơ Thủ T.N.T Sang", "0901000003")
            };

            foreach (var d in defs)
            {
                if (!await context.Customers.AnyAsync(c => c.Code == d.Item1))
                {
                    context.Customers.Add(new Customer
                    {
                        MembershipTierId = tierId,
                        Code = d.Item1,
                        FullName = d.Item2,
                        PhoneNumber = d.Item3,
                        AccumulatedPoints = 2500,
                        AccountBalance = 0m,
                        CreatedAt = DateTime.Now
                    });
                }
            }
            await context.SaveChangesAsync();

            return await context.Customers
                .Where(c => MasterCodes.Contains(c.Code))
                .OrderBy(c => c.Id)
                .ToListAsync();
        }

        public static readonly string[] StandardRankOptions =
        {
            "Hạng E (Chạm 6)",
            "Hạng F (Chạm 5)",
            "Hạng G (Chạm 4)",
            "Hạng Open (Chạm 7)"
        };

        public static string NormalizeRankNote(string? rankNote, string fallback = "Hạng E (Chạm 6)")
        {
            string raw = (rankNote ?? "").Trim();
            if (string.IsNullOrWhiteSpace(raw)
                || raw.Equals("Hạt giống CLB", StringComparison.OrdinalIgnoreCase)
                || raw.Equals("Cơ thủ CLB", StringComparison.OrdinalIgnoreCase)
                || raw.Equals("Cơ thủ tự do", StringComparison.OrdinalIgnoreCase)
                || raw.Equals("Chưa chọn hạng", StringComparison.OrdinalIgnoreCase)
                || raw.Equals("Hạng mặc định CLB", StringComparison.OrdinalIgnoreCase)
                || raw.Equals("Thách đấu Kiện Tướng", StringComparison.OrdinalIgnoreCase))
            {
                return fallback;
            }
            if (raw.Equals("Mở rộng Open", StringComparison.OrdinalIgnoreCase))
            {
                return "Hạng Open (Chạm 7)";
            }
            return raw;
        }

        public static async Task<ParticipantFeeMeta> RecordFeeAsync(
            QuanLyQuanBidaContext context,
            Tournament tour,
            Customer customer,
            string paymentChoice,
            int? staffUserId = null,
            string? rankNote = null,
            string? clubName = null,
            DateTime? customPaidAt = null,
            bool isOnlineChannel = false)
        {
            var meta = GetMeta(context, tour.Id);
            meta.ParticipantFees.TryGetValue(customer.Id, out var existing);
            existing ??= new ParticipantFeeMeta();

            string effectiveIncomingRank = !string.IsNullOrWhiteSpace(rankNote) ? rankNote : existing.RankNote;
            existing.RankNote = NormalizeRankNote(effectiveIncomingRank);
            if (!string.IsNullOrWhiteSpace(clubName)) existing.ClubName = clubName.Trim();

            if (tour.EntryFee <= 0)
            {
                existing.IsPaid = true;
                existing.PaymentMethod = "Miễn phí (0đ)";
                existing.AmountPaid = 0m;
                existing.PaidAt ??= customPaidAt ?? DateTime.Now;
                existing.InvoiceCode = "MIỄN PHÍ 0Đ";
                await SaveParticipantFeeAsync(context, tour.Id, customer.Id, existing);
                return existing;
            }

            string normalizedChoice = (paymentChoice ?? "").Trim().ToLowerInvariant();
            bool markPaidNow = normalizedChoice == "vietqr" || normalizedChoice == "paid_qr" || normalizedChoice == "qr"
                || normalizedChoice == "cash" || normalizedChoice == "paid_cash" || normalizedChoice == "tien_mat";

            if (!markPaidNow)
            {
                if (!existing.IsPaid)
                {
                    if (normalizedChoice == "pending_qr" || normalizedChoice == "qr_later")
                    {
                        existing.PreferredPaymentMethod = "vietqr";
                        existing.PaymentMethod = "Chờ thu VietQR";
                    }
                    else if (normalizedChoice == "pending_cash" || normalizedChoice == "cash_later")
                    {
                        existing.PreferredPaymentMethod = "cash";
                        existing.PaymentMethod = "Chờ thu Tiền mặt";
                    }
                    else
                    {
                        existing.PreferredPaymentMethod = "";
                        existing.PaymentMethod = "Chờ thu tại quầy";
                    }
                    existing.AmountPaid = 0m;
                }
                await SaveParticipantFeeAsync(context, tour.Id, customer.Id, existing);
                return existing;
            }

            if (existing.IsPaid && existing.InvoiceId.HasValue && await context.Invoices.AnyAsync(i => i.Id == existing.InvoiceId.Value))
            {
                await SaveParticipantFeeAsync(context, tour.Id, customer.Id, existing);
                return existing;
            }

            bool isQr = normalizedChoice.Contains("qr");
            string payLabel = isQr ? "VietQR" : "Tiền mặt";
            DateTime paidTime = customPaidAt ?? DateTime.Now;

            int validTableId = await context.BilliardTables.AsNoTracking().OrderBy(t => t.Id).Select(t => t.Id).FirstOrDefaultAsync();
            if (validTableId <= 0) validTableId = 1;

            int validUserId = staffUserId.GetValueOrDefault();
            if (validUserId <= 0 || !await context.Users.AnyAsync(u => u.Id == validUserId))
            {
                validUserId = await context.Users.AsNoTracking().OrderBy(u => u.Id).Select(u => u.Id).FirstOrDefaultAsync();
            }

            string invCode = $"LG{tour.Id % 100:D2}-{customer.Id % 1000:D3}-{paidTime:HHmm}";
            if (await context.Invoices.AnyAsync(i => i.InvoiceCode == invCode))
            {
                invCode = $"LG{tour.Id % 100:D2}-{customer.Id % 1000:D3}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";
            }
            if (invCode.Length > 20) invCode = invCode[..20];

            var invoice = new Invoice
            {
                BilliardTableId = validTableId,
                UserId = validUserId > 0 ? validUserId : 1,
                CustomerId = customer.Id,
                InvoiceCode = invCode,
                StartTime = paidTime,
                EndTime = paidTime,
                TableAmount = 0m,
                ServiceAmount = tour.EntryFee,
                DiscountAmount = 0m,
                TotalPayment = tour.EntryFee,
                Status = "Đã thanh toán"
            };
            context.Invoices.Add(invoice);
            await context.SaveChangesAsync();

            var pmList = await context.PaymentMethods.AsNoTracking().ToListAsync();
            var pm = isQr
                ? pmList.FirstOrDefault(p => p.Name.Contains("QR", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("Chuyển", StringComparison.OrdinalIgnoreCase))
                : pmList.FirstOrDefault(p => p.Name.Contains("Tiền mặt", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("Cash", StringComparison.OrdinalIgnoreCase));
            pm ??= pmList.FirstOrDefault();

            InvoicePayment? createdPay = null;
            if (pm != null)
            {
                createdPay = new InvoicePayment
                {
                    InvoiceId = invoice.Id,
                    PaymentMethodId = pm.Id,
                    Amount = tour.EntryFee,
                    PaymentTime = paidTime
                };
                context.InvoicePayments.Add(createdPay);
            }

            context.ActivityLogs.Add(new ActivityLog
            {
                UserId = validUserId > 0 ? validUserId : 1,
                Action = "TOURNAMENT_FEE",
                Description = ValidationUtility.Truncate(
                    $"Thu lệ phí {tour.TournamentName}: {customer.FullName} ({tour.EntryFee:N0}đ - {payLabel}) -> HĐ {invoice.InvoiceCode}",
                    250),
                CreatedAt = paidTime
            });

            await context.SaveChangesAsync();

            if (createdPay != null)
            {
                if (isOnlineChannel)
                {
                    await ReservationLedgerUtility.MapPaymentToShiftSlotAsync(context, createdPay.Id, 0);
                    await StaffOperationsUtility.RecordInvoiceCollectedAsync(
                        context,
                        invoice.Id,
                        invoice.UserId,
                        "Hệ thống Online (VietQR)",
                        paidTime,
                        invoice.UserId,
                        "Hệ thống Online (VietQR)",
                        paidTime,
                        "Kênh Online 24/7");
                }
                else if (staffUserId.HasValue && staffUserId.Value > 0)
                {
                    var openShift = await StaffOperationsUtility.GetOpenPosShiftAsync(context);
                    if (openShift != null && openShift.UserId == staffUserId.Value)
                    {
                        await StaffOperationsUtility.LinkPaymentToActiveShiftAsync(context, createdPay.Id);
                    }

                    var staffName = await context.Users.AsNoTracking()
                        .Where(u => u.Id == invoice.UserId)
                        .Select(u => u.FullName)
                        .FirstOrDefaultAsync() ?? $"NV #{invoice.UserId}";
                    await StaffOperationsUtility.RecordInvoiceCollectedAsync(
                        context,
                        invoice.Id,
                        invoice.UserId,
                        staffName,
                        paidTime,
                        invoice.UserId,
                        staffName,
                        paidTime,
                        openShift?.ShiftName ?? StaffOperationsUtility.ResolveShiftNameAt(paidTime));
                }
            }

            existing.IsPaid = true;
            existing.PaymentMethod = payLabel;
            existing.AmountPaid = tour.EntryFee;
            existing.PaidAt = paidTime;
            existing.InvoiceId = invoice.Id;
            existing.InvoiceCode = invoice.InvoiceCode;

            await SaveParticipantFeeAsync(context, tour.Id, customer.Id, existing);
            return existing;
        }

        public static async Task<(bool Ok, string? Error)> CanAcceptRegistrationAsync(
            QuanLyQuanBidaContext context,
            Tournament tour,
            int customerId)
        {
            if (tour.Status == "Đã kết thúc")
                return (false, "Giải đấu này đã kết thúc.");

            if (tour.Status == "Sắp diễn ra")
                return (false, "Giải đấu đang ở trạng thái Sắp diễn ra, chưa mở cổng đăng ký.");

            if (CanScoreTournament(tour.Status))
                return (false, "Giải đấu đang diễn ra, đã ngừng nhận cơ thủ mới.");

            var meta = GetMeta(context, tour.Id);
            if (!string.Equals(meta.TournamentKind, "MasterSoloChallenge", StringComparison.OrdinalIgnoreCase))
            {
                bool hasKnockout = await context.Matches.AnyAsync(m =>
                    m.TournamentId == tour.Id
                    && (m.RoundName.StartsWith("Vòng 1/8")
                        || m.RoundName.StartsWith("Tứ Kết")
                        || m.RoundName.Contains("Bán Kết")
                        || m.RoundName.StartsWith("Chung Kết")));
                if (hasKnockout)
                    return (false, "Giải đã bước vào vòng Knock-out nên đã đóng cổng ghi danh mới.");
            }

            int maxP = Math.Max(2, meta.MaxParticipants);
            int currentCount = await context.TournamentParticipants.CountAsync(p => p.TournamentId == tour.Id);
            if (currentCount >= maxP)
                return (false, $"Giải đã đạt giới hạn tối đa {currentCount}/{maxP} cơ thủ.");

            bool alreadyIn = await context.TournamentParticipants.AnyAsync(p => p.TournamentId == tour.Id && p.CustomerId == customerId);
            if (alreadyIn)
                return (false, "Cơ thủ này đã có tên trong danh sách tham gia giải đấu.");

            return (true, null);
        }

        public static async Task<string> AssignPlayerOnRegisterAsync(
            QuanLyQuanBidaContext context,
            Tournament tour,
            int customerId)
        {
            var meta = GetMeta(context, tour.Id);
            if (tour.EntryFee > 0 && (!meta.ParticipantFees.TryGetValue(customerId, out var feeRec) || !feeRec.IsPaid))
            {
                return "Chờ thanh toán lệ phí trước khi xếp cặp đấu.";
            }

            if (string.Equals(meta.TournamentKind, "MasterSoloChallenge", StringComparison.OrdinalIgnoreCase))
            {
                bool hasSolo = await context.Matches.AnyAsync(m => m.TournamentId == tour.Id && m.Player1Id == customerId);
                if (hasSolo) return "Cơ thủ đã có kèo Solo BO3 với Kiện tướng.";

                var masters = await EnsureMasterAccountsAsync(context);
                if (!masters.Any()) return "Chưa có hồ sơ Kiện tướng để ghép cặp.";

                int seq = await context.Matches.CountAsync(m => m.TournamentId == tour.Id) + 1;
                var pickedMaster = masters[Random.Shared.Next(masters.Count)];
                int tableId = await PickMatchTableIdAsync(context, tour, seq - 1);

                var soloMatch = new Match
                {
                    TournamentId = tour.Id,
                    BilliardTableId = tableId,
                    RoundName = $"Solo BO3 - Trận #{seq}",
                    Player1Id = customerId,
                    Player2Id = pickedMaster.Id,
                    ScorePlayer1 = 0,
                    ScorePlayer2 = 0,
                    WinnerId = null,
                    MatchTime = DateTime.Today.AddHours(14 + (seq % 6)),
                    Status = "Chưa đấu"
                };
                context.Matches.Add(soloMatch);
                await context.SaveChangesAsync();
                return $"Đã bốc thăm ngẫu nhiên gặp Kiện tướng {pickedMaster.FullName} ({soloMatch.RoundName}, BO3: 0 - 0)!";
            }

            bool alreadyInQualifying = await context.Matches.AnyAsync(m =>
                m.TournamentId == tour.Id
                && m.RoundName.StartsWith("Vòng Loại")
                && (m.Player1Id == customerId || m.Player2Id == customerId));
            if (alreadyInQualifying)
            {
                return "Cơ thủ đã được xếp lịch Vòng Loại (BO1).";
            }

            var openMatch = await context.Matches
                .Where(m => m.TournamentId == tour.Id
                            && m.RoundName.StartsWith("Vòng Loại")
                            && m.Player2Id == 0
                            && m.Status != "Đã kết thúc")
                .OrderBy(m => m.Id)
                .FirstOrDefaultAsync();

            if (openMatch != null)
            {
                openMatch.Player2Id = customerId;
                openMatch.ScorePlayer1 = 0;
                openMatch.ScorePlayer2 = 0;
                openMatch.WinnerId = null;
                openMatch.Status = "Chưa đấu";
                await context.SaveChangesAsync();
                return $"Đã tự động ghép cặp vào {openMatch.RoundName} (BO1: 0 - 0).";
            }

            int vlCount = await context.Matches.CountAsync(m => m.TournamentId == tour.Id && m.RoundName.StartsWith("Vòng Loại"));
            var tblId = await PickMatchTableIdAsync(context, tour, vlCount);

            var newMatch = new Match
            {
                TournamentId = tour.Id,
                BilliardTableId = tblId,
                RoundName = $"Vòng Loại - Trận {vlCount + 1}",
                Player1Id = customerId,
                Player2Id = 0,
                ScorePlayer1 = 0,
                ScorePlayer2 = 0,
                WinnerId = null,
                MatchTime = tour.StartDate.Date.AddHours(14 + (vlCount % 6)),
                Status = "Chưa đấu"
            };
            context.Matches.Add(newMatch);
            await context.SaveChangesAsync();
            return $"Đã xếp lịch {newMatch.RoundName} (BO1 • Cơ thủ 2 đang trống chờ đối thủ, 0 - 0).";
        }

        private static async Task<int> PickMatchTableIdAsync(QuanLyQuanBidaContext context, Tournament tour, int index)
        {
            var allTables = await context.BilliardTables.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
            if (!allTables.Any()) return 1;

            bool isVip = tour.TournamentName.Contains("Kiện Tướng", StringComparison.OrdinalIgnoreCase)
                         || tour.TournamentName.Contains("Solo", StringComparison.OrdinalIgnoreCase);

            var preferred = isVip
                ? allTables.Where(t => t.Name.Contains("VIP", StringComparison.OrdinalIgnoreCase) || t.Name.Contains("3 Băng", StringComparison.OrdinalIgnoreCase)).ToList()
                : allTables.Where(t => t.Name.Contains("Lỗ", StringComparison.OrdinalIgnoreCase) || t.Name.Contains("Pool", StringComparison.OrdinalIgnoreCase)).ToList();

            var pool = preferred.Any() ? preferred : allTables;
            return pool[index % pool.Count].Id;
        }

        public static async Task<string?> TryProcessMatchCompletionAsync(
            QuanLyQuanBidaContext context,
            Tournament tour,
            Match completedMatch,
            IHttpClientFactory? httpClientFactory = null,
            IConfiguration? configuration = null)
        {
            var meta = GetMeta(context, tour.Id);

            if (string.Equals(meta.TournamentKind, "MasterSoloChallenge", StringComparison.OrdinalIgnoreCase))
            {
                int challengerId = completedMatch.Player1Id;
                int masterId = completedMatch.Player2Id;
                var part = await context.TournamentParticipants.FirstOrDefaultAsync(p => p.TournamentId == tour.Id && p.CustomerId == challengerId);
                var challenger = await context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == challengerId);
                var master = await context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == masterId);

                bool challengerWon = completedMatch.WinnerId == challengerId;
                if (part != null)
                {
                    part.FinalRank = challengerWon ? 1 : 99;
                }
                meta.ParticipantFees.TryGetValue(challengerId, out var pf);
                pf ??= new ParticipantFeeMeta
                {
                    IsPaid = tour.EntryFee <= 0,
                    PaymentMethod = tour.EntryFee <= 0 ? "Miễn phí (0đ)" : "Đã xác nhận"
                };
                pf.ChallengeResult = challengerWon
                    ? $"Thắng Kiện tướng {master?.FullName ?? ""} ({completedMatch.ScorePlayer1}-{completedMatch.ScorePlayer2}) — Ăn giải!"
                    : $"Thua Kiện tướng {master?.FullName ?? ""} ({completedMatch.ScorePlayer1}-{completedMatch.ScorePlayer2})";
                await SaveParticipantFeeAsync(context, tour.Id, challengerId, pf);
                await context.SaveChangesAsync();

                return challengerWon
                    ? $"CHINH PHỤC THÀNH CÔNG! Cơ thủ {challenger?.FullName ?? $"#{challengerId}"} đã thắng BO3 trước {master?.FullName ?? "Kiện tướng"} ({completedMatch.ScorePlayer1}-{completedMatch.ScorePlayer2}) và ĐOẠT GIẢI!"
                    : $"Trận Solo BO3 kết thúc: {master?.FullName ?? "Kiện tướng"} thắng {completedMatch.ScorePlayer2}-{completedMatch.ScorePlayer1}. Cơ thủ {challenger?.FullName ?? $"#{challengerId}"} dừng thử thách.";
            }

            return await TryAutoAdvanceBracketAsync(context, tour, httpClientFactory, configuration);
        }

        private static async Task FinalizePendingByeMatchAsync(
            QuanLyQuanBidaContext context,
            Tournament tour,
            Match oddMatch,
            int winsReq)
        {
            oddMatch.ScorePlayer1 = winsReq;
            oddMatch.ScorePlayer2 = 0;
            oddMatch.WinnerId = oddMatch.Player1Id;
            oddMatch.Status = "Đã kết thúc";
            if (!oddMatch.RoundName.Contains("BYE", StringComparison.OrdinalIgnoreCase))
            {
                oddMatch.RoundName = oddMatch.RoundName + " (BYE)";
            }
            await context.SaveChangesAsync();

            var store = TournamentAiService.GetStore(context, tour.Id);
            store.MatchInsights[oddMatch.Id] = new MatchAiInsight
            {
                MatchId = oddMatch.Id,
                IsByeMatch = true,
                RoundStage = oddMatch.RoundName,
                Player1Id = oddMatch.Player1Id,
                Player2Id = 0,
                Player1WinRate = 100,
                Player2WinRate = 0,
                AiReasoning = "Suất lẻ vòng đấu được tự động đặc cách Miễn đấu (BYE) — không chiếm bàn."
            };
            await TournamentAiService.SaveStoreAsync(context, store);
        }

        public static async Task<string?> TryAutoAdvanceBracketAsync(
            QuanLyQuanBidaContext context,
            Tournament tour,
            IHttpClientFactory? httpClientFactory = null,
            IConfiguration? configuration = null)
        {
            var meta = GetMeta(context, tour.Id);
            if (string.Equals(meta.TournamentKind, "MasterSoloChallenge", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var matches = await context.Matches
                .Where(m => m.TournamentId == tour.Id)
                .OrderBy(m => m.Id)
                .ToListAsync();
            if (!matches.Any()) return null;

            // Nếu Chung Kết đã khép lại -> chốt Vô địch / Á quân
            var finalMatch = matches.FirstOrDefault(m => m.RoundName.StartsWith("Chung Kết", StringComparison.OrdinalIgnoreCase) && m.Status == "Đã kết thúc" && m.WinnerId.HasValue);
            if (finalMatch != null)
            {
                int championId = finalMatch.WinnerId!.Value;
                int runnerUpId = championId == finalMatch.Player1Id ? finalMatch.Player2Id : finalMatch.Player1Id;
                var parts = await context.TournamentParticipants.Where(p => p.TournamentId == tour.Id).ToListAsync();
                foreach (var p in parts)
                {
                    if (p.CustomerId == championId) p.FinalRank = 1;
                    else if (p.CustomerId == runnerUpId && runnerUpId > 0) p.FinalRank = 2;
                }
                tour.Status = "Đã kết thúc";
                await context.SaveChangesAsync();
                var champ = await context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == championId);
                return $"CHUNG KẾT BO5 KHÉP LẠI! Chúc mừng cơ thủ {champ?.FullName ?? $"KH#{championId}"} lên ngôi VÔ ĐỊCH {tour.TournamentName}!";
            }

            bool hasR16 = matches.Any(m => m.RoundName.StartsWith("Vòng 1/8", StringComparison.OrdinalIgnoreCase));
            bool hasQuarter = matches.Any(m => m.RoundName.StartsWith("Tứ Kết", StringComparison.OrdinalIgnoreCase));
            bool hasSemi = matches.Any(m => m.RoundName.Contains("Bán Kết", StringComparison.OrdinalIgnoreCase));
            bool hasFinal = matches.Any(m => m.RoundName.StartsWith("Chung Kết", StringComparison.OrdinalIgnoreCase));

            var qualifyingMatches = matches.Where(m => m.RoundName.StartsWith("Vòng Loại", StringComparison.OrdinalIgnoreCase)).ToList();
            if (qualifyingMatches.Any() && !hasR16 && !hasQuarter && !hasSemi && !hasFinal)
            {
                bool hasPaired = qualifyingMatches.Any(m => m.Player2Id > 0);
                bool pairedDone = hasPaired && qualifyingMatches.Where(m => m.Player2Id > 0).All(m => m.Status == "Đã kết thúc" && m.WinnerId.HasValue);
                if (!pairedDone) return null;

                foreach (var odd in qualifyingMatches.Where(m => m.Player2Id <= 0 && m.Status != "Đã kết thúc"))
                {
                    await FinalizePendingByeMatchAsync(context, tour, odd, 1);
                }

                var plan = await TournamentAiService.BuildDrawPlanAsync(context, tour, httpClientFactory, configuration, scope: "next_round", allowLlmRefine: httpClientFactory != null);
                if (!string.IsNullOrWhiteSpace(plan.BlockingError) || !plan.ProposedMatches.Any()) return null;
                return await TournamentAiService.ApplyPlanAsync(context, tour, plan);
            }

            var r16Matches = matches.Where(m => m.RoundName.StartsWith("Vòng 1/8", StringComparison.OrdinalIgnoreCase)).ToList();
            if (r16Matches.Any() && !hasQuarter && !hasSemi && !hasFinal)
            {
                if (!r16Matches.All(m => m.Player2Id <= 0 || (m.Status == "Đã kết thúc" && m.WinnerId.HasValue))) return null;
                foreach (var odd in r16Matches.Where(m => m.Player2Id <= 0 && m.Status != "Đã kết thúc"))
                {
                    await FinalizePendingByeMatchAsync(context, tour, odd, 2);
                }
                var plan = await TournamentAiService.BuildDrawPlanAsync(context, tour, httpClientFactory, configuration, scope: "next_round", allowLlmRefine: httpClientFactory != null);
                if (!string.IsNullOrWhiteSpace(plan.BlockingError) || !plan.ProposedMatches.Any()) return null;
                return await TournamentAiService.ApplyPlanAsync(context, tour, plan);
            }

            var quarterMatches = matches.Where(m => m.RoundName.StartsWith("Tứ Kết", StringComparison.OrdinalIgnoreCase)).ToList();
            if (quarterMatches.Any() && !hasSemi && !hasFinal)
            {
                if (!quarterMatches.All(m => m.Player2Id <= 0 || (m.Status == "Đã kết thúc" && m.WinnerId.HasValue))) return null;
                foreach (var odd in quarterMatches.Where(m => m.Player2Id <= 0 && m.Status != "Đã kết thúc"))
                {
                    await FinalizePendingByeMatchAsync(context, tour, odd, 2);
                }
                var plan = await TournamentAiService.BuildDrawPlanAsync(context, tour, httpClientFactory, configuration, scope: "next_round", allowLlmRefine: httpClientFactory != null);
                if (!string.IsNullOrWhiteSpace(plan.BlockingError) || !plan.ProposedMatches.Any()) return null;
                return await TournamentAiService.ApplyPlanAsync(context, tour, plan);
            }

            var semiMatches = matches.Where(m => m.RoundName.Contains("Bán Kết", StringComparison.OrdinalIgnoreCase)).ToList();
            if (semiMatches.Any() && !hasFinal)
            {
                if (!semiMatches.All(m => m.Player2Id <= 0 || (m.Status == "Đã kết thúc" && m.WinnerId.HasValue))) return null;
                foreach (var odd in semiMatches.Where(m => m.Player2Id <= 0 && m.Status != "Đã kết thúc"))
                {
                    await FinalizePendingByeMatchAsync(context, tour, odd, 2);
                }
                var plan = await TournamentAiService.BuildDrawPlanAsync(context, tour, httpClientFactory, configuration, scope: "next_round", allowLlmRefine: httpClientFactory != null);
                if (!string.IsNullOrWhiteSpace(plan.BlockingError) || !plan.ProposedMatches.Any()) return null;
                return await TournamentAiService.ApplyPlanAsync(context, tour, plan);
            }

            return null;
        }

        /// <summary>
        /// Chế độ 1 (C# thuần nhanh): Xếp cặp ngẫu nhiên / theo mã cơ thủ đã thanh toán + tự động cấp suất Miễn đấu BYE nếu lẻ người.
        /// </summary>
        public static async Task<(bool Ok, string Message)> ExecuteFastRandomDrawAsync(QuanLyQuanBidaContext context, Tournament tour, bool shuffle = true)
        {
            var meta = GetMeta(context, tour.Id);
            if (string.Equals(meta.TournamentKind, "MasterSoloChallenge", StringComparison.OrdinalIgnoreCase))
            {
                int added = 0;
                var parts = await context.TournamentParticipants.Where(p => p.TournamentId == tour.Id).OrderBy(p => p.SeedNumber ?? 999).ToListAsync();
                foreach (var p in parts)
                {
                    bool isPaid = tour.EntryFee <= 0 || (meta.ParticipantFees.TryGetValue(p.CustomerId, out var pf) && pf.IsPaid);
                    if (!isPaid) continue;
                    bool hasSolo = await context.Matches.AnyAsync(m => m.TournamentId == tour.Id && m.Player1Id == p.CustomerId);
                    if (!hasSolo)
                    {
                        await AssignPlayerOnRegisterAsync(context, tour, p.CustomerId);
                        added++;
                    }
                }
                return (true, added > 0 ? $"Đã bốc thăm nhanh {added} kèo Solo BO3 với Kiện tướng." : "Toàn bộ cơ thủ đã đóng lệ phí đều đã có kèo Solo BO3.");
            }

            var existingMatches = await context.Matches.Where(m => m.TournamentId == tour.Id).OrderBy(m => m.Id).ToListAsync();
            bool hasKnockout = existingMatches.Any(m =>
                m.RoundName.StartsWith("Vòng 1/8", StringComparison.OrdinalIgnoreCase)
                || m.RoundName.StartsWith("Tứ Kết", StringComparison.OrdinalIgnoreCase)
                || m.RoundName.Contains("Bán Kết", StringComparison.OrdinalIgnoreCase)
                || m.RoundName.StartsWith("Chung Kết", StringComparison.OrdinalIgnoreCase));
            bool qualAnyPlayed = existingMatches.Any(m =>
                m.RoundName.StartsWith("Vòng Loại", StringComparison.OrdinalIgnoreCase)
                && m.Player2Id > 0
                && (m.Status != "Chưa đấu" || (m.ScorePlayer1 ?? 0) > 0 || (m.ScorePlayer2 ?? 0) > 0));

            if (hasKnockout || qualAnyPlayed)
            {
                if (shuffle)
                {
                    return (false, "Giải đấu đã có trận đang thi đấu (LIVE) hoặc đã có tỷ số — đã khóa bốc thăm xáo cặp vòng này để bảo toàn kết quả!");
                }
                // Đồng bộ cơ thủ còn thiếu / kết thúc suất lẻ BYE nếu cần
                foreach (var odd in existingMatches.Where(m => m.Player2Id <= 0 && m.Status != "Đã kết thúc"))
                {
                    var fmt = GetMatchFormat(meta.TournamentKind, odd.RoundName);
                    await FinalizePendingByeMatchAsync(context, tour, odd, fmt.WinsRequired);
                }
                string? adv = await TryAutoAdvanceBracketAsync(context, tour);
                return (true, !string.IsNullOrWhiteSpace(adv) ? adv : "Giải đã bước vào thi đấu — đã đồng bộ suất Miễn đấu BYE cho người lẻ (nếu có) và bảo toàn tỷ số.");
            }

            var allParts = await context.TournamentParticipants.Where(p => p.TournamentId == tour.Id).ToListAsync();
            var custIds = allParts.Select(p => p.CustomerId).ToList();
            var custDict = await context.Customers.AsNoTracking().Where(c => custIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
            var paidCusts = allParts
                .Where(p => tour.EntryFee <= 0 || (meta.ParticipantFees.TryGetValue(p.CustomerId, out var pf) && pf.IsPaid))
                .Select(p => custDict.TryGetValue(p.CustomerId, out var c) ? c : null)
                .Where(c => c != null)
                .Select(c => c!)
                .ToList();

            int skippedUnpaid = allParts.Count - paidCusts.Count;
            if (paidCusts.Count < 2)
            {
                return (false, $"Cần ít nhất 2 cơ thủ đã đóng lệ phí để bốc thăm xếp cặp (hiện có {paidCusts.Count} hợp lệ).");
            }

            var ordered = shuffle
                ? paidCusts.OrderBy(_ => Random.Shared.Next()).ToList()
                : paidCusts.OrderBy(c => DropdownSortUtility.NaturalSortKey(c.Code)).ToList();

            // Xóa sạch các trận Vòng Loại nháp chưa đấu để bốc thăm lại đồng bộ
            var store = TournamentAiService.GetStore(context, tour.Id);
            foreach (var oldM in existingMatches)
            {
                store.MatchInsights.Remove(oldM.Id);
            }
            if (existingMatches.Any())
            {
                context.Matches.RemoveRange(existingMatches);
                await context.SaveChangesAsync();
            }

            var allTables = await context.BilliardTables.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
            int fallbackTableId = allTables.FirstOrDefault()?.Id ?? 1;

            int matchIdx = 1;
            for (int i = 0; i + 1 < ordered.Count; i += 2)
            {
                int tId = await PickMatchTableIdAsync(context, tour, matchIdx - 1);
                context.Matches.Add(new Match
                {
                    TournamentId = tour.Id,
                    BilliardTableId = tId,
                    RoundName = $"Vòng Loại - Trận {matchIdx}",
                    Player1Id = ordered[i].Id,
                    Player2Id = ordered[i + 1].Id,
                    ScorePlayer1 = 0,
                    ScorePlayer2 = 0,
                    WinnerId = null,
                    MatchTime = tour.StartDate.Date.AddHours(14 + ((matchIdx - 1) % 6)),
                    Status = "Chưa đấu"
                });
                matchIdx++;
            }

            Match? byeEntity = null;
            if (ordered.Count % 2 == 1)
            {
                var byeCust = ordered[^1];
                byeEntity = new Match
                {
                    TournamentId = tour.Id,
                    BilliardTableId = fallbackTableId,
                    RoundName = "Vòng Loại - Miễn đấu (BYE)",
                    Player1Id = byeCust.Id,
                    Player2Id = 0,
                    ScorePlayer1 = 1,
                    ScorePlayer2 = 0,
                    WinnerId = byeCust.Id,
                    MatchTime = tour.StartDate.Date.AddHours(14),
                    Status = "Đã kết thúc"
                };
                context.Matches.Add(byeEntity);
            }

            await context.SaveChangesAsync();

            if (byeEntity != null)
            {
                store.MatchInsights[byeEntity.Id] = new MatchAiInsight
                {
                    MatchId = byeEntity.Id,
                    IsByeMatch = true,
                    RoundStage = "Vòng Loại (BO1)",
                    Player1Id = byeEntity.Player1Id,
                    Player2Id = 0,
                    Player1WinRate = 100,
                    Player2WinRate = 0,
                    AiReasoning = "Suất lẻ khi bốc thăm nhanh — đặc cách BYE (1-0) vào vòng kế tiếp, không chiếm bàn."
                };
            }
            store.StageLabel = "Vòng Loại (BO1)";
            store.EngineUsed = "Xếp cặp ngẫu nhiên C# (Nhanh)";
            store.OverviewSummary = $"Đã bốc thăm ngẫu nhiên C# cho {paidCusts.Count} cơ thủ đã đóng lệ phí" +
                                    (byeEntity != null ? " (kèm 1 suất Miễn đấu BYE không chiếm bàn)." : ".");
            await TournamentAiService.SaveStoreAsync(context, store);

            string unpaidNote = skippedUnpaid > 0 ? $" (Đã bỏ qua {skippedUnpaid} cơ thủ chưa đóng lệ phí.)" : "";
            return (true, $"Đã xếp cặp ngẫu nhiên thành công {(ordered.Count / 2)} trận Vòng Loại" +
                          (byeEntity != null ? " + 1 suất Miễn đấu BYE (1-0)" : "") +
                          $"!{unpaidNote}");
        }

        public static async Task EnsureTournamentCleanStartAsync(QuanLyQuanBidaContext context)
        {
            if (await context.AiStates.AnyAsync(s => s.AiSessionId == null && s.StateKey == SplitStorageFlagKey))
            {
                return;
            }

            await EnsureMasterAccountsAsync(context);
            var tournaments = await context.Tournaments.OrderBy(t => t.Id).ToListAsync();

            // 1. Tách mọi dữ liệu phí legacy trong TOURNAMENT_META_* sang TOURNAMENT_FEE_{tid}_{cid} để không bao giờ tràn 4000 ký tự
            foreach (var tour in tournaments)
            {
                var meta = GetMeta(context, tour.Id);
                if (tour.TournamentName.Contains("Kiện Tướng", StringComparison.OrdinalIgnoreCase))
                {
                    meta.TournamentKind = "MasterSoloChallenge";
                }
                foreach (var kv in meta.ParticipantFees)
                {
                    await SaveParticipantFeeAsync(context, tour.Id, kv.Key, kv.Value);
                }
                await SaveMetaAsync(context, tour.Id, meta);

                // Bù phí/trận còn thiếu do bug tràn chuỗi 4000 ký tự trước đó (vd KH 167, 168 ở Tour 1)
                var parts = await context.TournamentParticipants
                    .Where(p => p.TournamentId == tour.Id)
                    .OrderBy(p => p.SeedNumber)
                    .ThenBy(p => p.Id)
                    .ToListAsync();

                foreach (var p in parts)
                {
                    if (!meta.ParticipantFees.ContainsKey(p.CustomerId))
                    {
                        var inv = await context.Invoices.AsNoTracking()
                            .Where(i => i.CustomerId == p.CustomerId && i.InvoiceCode.StartsWith("LG"))
                            .OrderByDescending(i => i.Id)
                            .FirstOrDefaultAsync();
                        if (inv != null)
                        {
                            await SaveParticipantFeeAsync(context, tour.Id, p.CustomerId, new ParticipantFeeMeta
                            {
                                IsPaid = true,
                                PaymentMethod = "VietQR",
                                AmountPaid = inv.TotalPayment,
                                PaidAt = inv.StartTime,
                                InvoiceId = inv.Id,
                                InvoiceCode = inv.InvoiceCode
                            });
                        }
                    }

                    bool hasAnyMatch = await context.Matches.AnyAsync(m =>
                        m.TournamentId == tour.Id
                        && (m.Player1Id == p.CustomerId || m.Player2Id == p.CustomerId));
                    if (!hasAnyMatch)
                    {
                        await AssignPlayerOnRegisterAsync(context, tour, p.CustomerId);
                    }
                }
            }

            context.AiStates.Add(new AiState
            {
                AiSessionId = null,
                StateKey = SplitStorageFlagKey,
                StateValue = DateTime.Now.ToString("O"),
                UpdatedAt = DateTime.Now
            });
            await context.SaveChangesAsync();
        }
    }
}
