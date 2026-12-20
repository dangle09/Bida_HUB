using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;

namespace QuanLyQuanBida.Utilities
{
    public class MatchAiInsight
    {
        public int MatchId { get; set; }
        public bool IsByeMatch { get; set; }
        public string RoundStage { get; set; } = "";
        public int Player1Id { get; set; }
        public int Player2Id { get; set; }
        public int? Player1WinRate { get; set; }
        public int? Player2WinRate { get; set; }
        public string Player1FormTag { get; set; } = "";
        public string Player2FormTag { get; set; } = "";
        public string AiReasoning { get; set; } = "";
        public string EngineUsed { get; set; } = "Bolt AI Tournament Engine";
    }

    public class TournamentAiStore
    {
        public int TournamentId { get; set; }
        public string StageLabel { get; set; } = "";
        public string EngineUsed { get; set; } = "Bolt AI Tournament Engine";
        public string OverviewSummary { get; set; } = "";
        public DateTime AnalyzedAt { get; set; } = DateTime.Now;
        public Dictionary<int, MatchAiInsight> MatchInsights { get; set; } = new();
    }

    public class PlayerAiEvaluation
    {
        public int CustomerId { get; set; }
        public string CustomerCode { get; set; } = "";
        public string FullName { get; set; } = "";
        public string TierName { get; set; } = "";
        public string RankNote { get; set; } = "";
        public int SeedNumber { get; set; } = 999;
        public bool IsPaid { get; set; }
        public int PriorMatches { get; set; }
        public int PriorWins { get; set; }
        public int PriorLosses { get; set; }
        public int PriorTitles { get; set; }
        public int PriorRunnerUps { get; set; }
        public double BaseSkillScore { get; set; }
        public double CumulativeFormBonus { get; set; }
        public double EffectivePower => BaseSkillScore + CumulativeFormBonus;
        public int CurrentTourRealWins { get; set; }
        public int CurrentTourByes { get; set; }
        public int CurrentTourRacksWon { get; set; }
        public int CurrentTourRacksLost { get; set; }
        public int CumulativeRackDiff => CurrentTourRacksWon - CurrentTourRacksLost;
        public int DecisiveWinCount { get; set; }
        public int TightWinCount { get; set; }
        public string FormTag { get; set; } = "";
        public string CumulativeDetail { get; set; } = "";
        public List<string> RoundLogs { get; set; } = new();
    }

    public class ProposedAiMatchItem
    {
        public int TempIndex { get; set; }
        public int? ExistingMatchId { get; set; }
        public string RoundName { get; set; } = "";
        public string FormatBo { get; set; } = "BO1";
        public int WinsRequired { get; set; } = 1;
        public bool IsByeMatch { get; set; }
        public PlayerAiEvaluation Player1 { get; set; } = new();
        public PlayerAiEvaluation? Player2 { get; set; }
        public int Player1WinRate { get; set; }
        public int Player2WinRate { get; set; }
        public string AiReasoning { get; set; } = "";
    }

    public class TournamentAiDrawPlan
    {
        public int TournamentId { get; set; }
        public string TournamentName { get; set; } = "";
        public string Scope { get; set; } = "qualifying";
        public string StageLabel { get; set; } = "";
        public string EngineUsed { get; set; } = "Bolt AI Tournament Engine";
        public string OverviewSummary { get; set; } = "";
        public bool ReplacesUnplayedQualifying { get; set; }
        public bool IsFinalOnlyWinPrediction { get; set; }
        public int EligiblePlayerCount { get; set; }
        public int SkippedUnpaidCount { get; set; }
        public string? BlockingError { get; set; }
        public List<ProposedAiMatchItem> ProposedMatches { get; set; } = new();
        public List<PlayerAiEvaluation> RankedRoster { get; set; } = new();
    }

    /// <summary>
    /// Bộ não AI chuyên biệt cho toàn bộ Hệ thống Quản lý Giải đấu (Phân tích Hạng E/F/G/VIP + Lịch sử + Phong độ tích lũy qua từng vòng + Xếp cặp cân bằng & BYE + Gemini LLM).
    /// Lưu trữ trạng thái phân tích trong AiStates để đồng bộ Real-time giữa Admin & Web Vãng Lai mà không thay đổi ERD.
    /// </summary>
    public static class TournamentAiService
    {
        private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static string InsightKey(int tournamentId) => $"TOURNAMENT_AI_INSIGHT_{tournamentId}";

        public static TournamentAiStore GetStore(QuanLyQuanBidaContext context, int tournamentId)
        {
            var key = InsightKey(tournamentId);
            var row = context.AiStates.AsNoTracking()
                .FirstOrDefault(s => s.AiSessionId == null && s.StateKey == key);
            if (row == null || string.IsNullOrWhiteSpace(row.StateValue))
            {
                return new TournamentAiStore { TournamentId = tournamentId };
            }

            try
            {
                var parsed = JsonSerializer.Deserialize<TournamentAiStore>(row.StateValue, JsonOpts) ?? new TournamentAiStore();
                parsed.TournamentId = tournamentId;
                parsed.MatchInsights ??= new Dictionary<int, MatchAiInsight>();
                return parsed;
            }
            catch
            {
                return new TournamentAiStore { TournamentId = tournamentId };
            }
        }

        public static async Task SaveStoreAsync(QuanLyQuanBidaContext context, TournamentAiStore store)
        {
            store.AnalyzedAt = DateTime.Now;
            var key = InsightKey(store.TournamentId);
            string json = JsonSerializer.Serialize(store, JsonOpts);
            var row = await context.AiStates.FirstOrDefaultAsync(s => s.AiSessionId == null && s.StateKey == key);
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

        /// <summary>
        /// Trọng số 1 (50% = tối đa 50đ): Trình độ thực tế từ Hạng cơ thủ dự kiến (Open/E/F/G).
        /// </summary>
        public static double ParseDeclaredRankScore(string? rankNote, out string normalizedLabel)
        {
            string raw = TournamentUtility.NormalizeRankNote(rankNote);
            string low = raw.ToLowerInvariant();
            if (low.Contains("chạm 9") || low.Contains("chạm 8") || low.Contains("hạng a") || low.Contains("hạng b") || low.Contains("pro")
                || low.Contains("open") || low.Contains("chạm 7") || low.Contains("hạng c") || low.Contains("hạng d"))
            {
                normalizedLabel = raw;
                return 50.0;
            }
            if (low.Contains("hạng e") || low.Contains("chạm 6"))
            {
                normalizedLabel = raw;
                return 38.0;
            }
            if (low.Contains("hạng f") || low.Contains("chạm 5"))
            {
                normalizedLabel = raw;
                return 26.0;
            }
            if (low.Contains("hạng g") || low.Contains("chạm 4"))
            {
                normalizedLabel = raw;
                return 14.0;
            }

            normalizedLabel = raw;
            return 30.0;
        }

        /// <summary>
        /// Trọng số 3 (15% = tối đa 15đ, biên độ hẹp 4.5-15đ nhỏ hơn 1 bậc hạng): Mức độ quen mặt bàn, tốc độ bi & ánh sáng CLB từ Hạng thẻ VIP.
        /// </summary>
        private static double GetVipRatingBonus(Customer? cust, MembershipTier? tier)
        {
            if (cust == null) return 6.0;
            if (TournamentUtility.IsWalkInCustomer(cust)) return 4.5;

            string tName = (tier?.Name ?? "").ToLowerInvariant();
            double tierFamiliarity = tName.Contains("kim cương") ? 13.5
                : tName.Contains("vàng") ? 11.0
                : tName.Contains("bạc") ? 8.5
                : 6.0;

            double ptMicro = Math.Min(1.5, Math.Log10(Math.Max(0, cust.AccumulatedPoints) + 1) * 0.35);
            return Math.Round(Math.Min(15.0, tierFamiliarity + ptMicro), 2);
        }

        private static int GetRoundChronologyOrder(string? roundName)
        {
            if (string.IsNullOrWhiteSpace(roundName)) return 1;
            if (roundName.StartsWith("Solo", StringComparison.OrdinalIgnoreCase)) return 1;
            if (roundName.StartsWith("Vòng Loại", StringComparison.OrdinalIgnoreCase)) return 1;
            if (roundName.StartsWith("Vòng 1/8", StringComparison.OrdinalIgnoreCase)) return 2;
            if (roundName.StartsWith("Tứ Kết", StringComparison.OrdinalIgnoreCase)) return 3;
            if (roundName.Contains("Bán Kết", StringComparison.OrdinalIgnoreCase)) return 4;
            if (roundName.StartsWith("Chung Kết", StringComparison.OrdinalIgnoreCase)) return 5;
            return 2;
        }

        private static string ShortRoundTag(string roundName)
        {
            if (roundName.StartsWith("Vòng Loại", StringComparison.OrdinalIgnoreCase)) return "VL";
            if (roundName.StartsWith("Vòng 1/8", StringComparison.OrdinalIgnoreCase)) return "1/8";
            if (roundName.StartsWith("Tứ Kết", StringComparison.OrdinalIgnoreCase)) return "TK";
            if (roundName.Contains("Bán Kết", StringComparison.OrdinalIgnoreCase)) return "BK";
            if (roundName.StartsWith("Chung Kết", StringComparison.OrdinalIgnoreCase)) return "CK";
            return roundName;
        }

        /// <summary>
        /// Chấm điểm trình độ & phong độ tích lũy của toàn bộ cơ thủ trong giải (từ Vòng Loại -> Tứ Kết -> Bán Kết -> Chung Kết) + Lịch sử các giải trước.
        /// </summary>
        public static async Task<List<PlayerAiEvaluation>> EvaluateRosterAsync(
            QuanLyQuanBidaContext context,
            Tournament tour,
            IEnumerable<int>? restrictCustomerIds = null,
            bool requirePaid = true)
        {
            var meta = TournamentUtility.GetMeta(context, tour.Id);
            var participants = await context.TournamentParticipants.AsNoTracking()
                .Where(p => p.TournamentId == tour.Id)
                .OrderBy(p => p.SeedNumber ?? 999)
                .ThenBy(p => p.Id)
                .ToListAsync();

            if (restrictCustomerIds != null)
            {
                var set = restrictCustomerIds.ToHashSet();
                participants = participants.Where(p => set.Contains(p.CustomerId)).ToList();
            }

            var allCustIds = participants.Select(p => p.CustomerId).Distinct().ToList();
            var currentMatches = await context.Matches.AsNoTracking()
                .Where(m => m.TournamentId == tour.Id)
                .OrderBy(m => m.Id)
                .ToListAsync();

            var oppIdsInTour = currentMatches
                .SelectMany(m => new[] { m.Player1Id, m.Player2Id })
                .Where(id => id > 0)
                .Distinct()
                .ToList();

            var loadCustIds = allCustIds.Union(oppIdsInTour).Distinct().ToList();
            var customers = await context.Customers.AsNoTracking()
                .Where(c => loadCustIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id);

            var tiers = await context.MembershipTiers.AsNoTracking().ToDictionaryAsync(t => t.Id);

            // Lịch sử thắng/thua & danh hiệu từ TẤT CẢ các giải đấu trước đó
            var priorFinishedMatches = await context.Matches.AsNoTracking()
                .Where(m => m.TournamentId != tour.Id
                            && m.Status == "Đã kết thúc"
                            && m.Player2Id > 0
                            && (loadCustIds.Contains(m.Player1Id) || loadCustIds.Contains(m.Player2Id)))
                .ToListAsync();

            var priorRanks = await context.TournamentParticipants.AsNoTracking()
                .Where(p => p.TournamentId != tour.Id
                            && p.FinalRank.HasValue
                            && p.FinalRank <= 2
                            && allCustIds.Contains(p.CustomerId))
                .ToListAsync();

            // Trọng số 1 (50% = rankScore 14..50) + Trọng số 2 nền (Lịch sử các giải trước quanh mức 17.5/35) + Trọng số 3 (15% = quen bàn CLB 4.5..15)
            double ComputeBaseForId(int cid, string? rankNoteOverride)
            {
                customers.TryGetValue(cid, out var c);
                MembershipTier? tier = (c != null && tiers.TryGetValue(c.MembershipTierId, out var tObj)) ? tObj : null;
                string? rn = rankNoteOverride ?? (meta.ParticipantFees.TryGetValue(cid, out var pf) ? pf.RankNote : null);
                double rankScore = ParseDeclaredRankScore(rn, out _); // Max 50đ (50%)
                double clubFamiliarity = GetVipRatingBonus(c, tier);   // Max 15đ (15%)

                var pMatches = priorFinishedMatches.Where(m => m.Player1Id == cid || m.Player2Id == cid).ToList();
                int played = pMatches.Count;
                int wins = pMatches.Count(m => m.WinnerId == cid);
                double winRate = played > 0 ? (double)wins / played : 0.5;
                int titles = priorRanks.Count(r => r.CustomerId == cid && r.FinalRank == 1);
                int runnerUps = priorRanks.Count(r => r.CustomerId == cid && r.FinalRank == 2);

                double historyBase = 17.5; // Trung tính trong dải 35đ khi chưa có lịch sử giải cũ
                double histDelta = played > 0 ? (winRate - 0.5) * 14.0 * Math.Min(1.0, played / 4.0) : 0.0;
                double trophyBonus = Math.Min(4.5, (titles * 2.2) + (runnerUps * 1.1));
                double priorFormScore = Math.Clamp(historyBase + histDelta + trophyBonus, 8.0, 29.0);

                return Math.Round(rankScore + priorFormScore + clubFamiliarity, 2);
            }

            var baseScoreMap = loadCustIds.ToDictionary(id => id, id => ComputeBaseForId(id, null));
            var evals = new List<PlayerAiEvaluation>();

            foreach (var p in participants)
            {
                bool isPaid = tour.EntryFee <= 0 || (meta.ParticipantFees.TryGetValue(p.CustomerId, out var feeInfo) && feeInfo.IsPaid);
                if (requirePaid && !isPaid)
                {
                    continue;
                }

                customers.TryGetValue(p.CustomerId, out var cust);
                MembershipTier? tier = (cust != null && tiers.TryGetValue(cust.MembershipTierId, out var tObj)) ? tObj : null;
                meta.ParticipantFees.TryGetValue(p.CustomerId, out var pFee);
                string rawRankNote = pFee?.RankNote ?? "";
                ParseDeclaredRankScore(rawRankNote, out string rankLabel);

                var pPrior = priorFinishedMatches.Where(m => m.Player1Id == p.CustomerId || m.Player2Id == p.CustomerId).ToList();
                int pPriorWins = pPrior.Count(m => m.WinnerId == p.CustomerId);
                int pPriorLosses = pPrior.Count - pPriorWins;
                int titles = priorRanks.Count(r => r.CustomerId == p.CustomerId && r.FinalRank == 1);
                int runnerUps = priorRanks.Count(r => r.CustomerId == p.CustomerId && r.FinalRank == 2);

                double baseSkill = baseScoreMap.TryGetValue(p.CustomerId, out var bs) ? bs : 58.0;

                // Đánh giá hiệu suất TÍCH LŨY từ toàn bộ các vòng trước đã đấu trong giải này
                var finishedForPlayer = currentMatches
                    .Where(m => m.Status == "Đã kết thúc" && (m.Player1Id == p.CustomerId || m.Player2Id == p.CustomerId))
                    .OrderBy(m => GetRoundChronologyOrder(m.RoundName))
                    .ThenBy(m => m.Id)
                    .ToList();

                double formBonus = 0.0;
                int realWins = 0;
                int byes = 0;
                int racksWon = 0;
                int racksLost = 0;
                int decisive = 0;
                int tight = 0;
                var logs = new List<string>();

                foreach (var cm in finishedForPlayer)
                {
                    if (cm.WinnerId != p.CustomerId) continue;

                    bool isBye = cm.Player2Id <= 0;
                    string rt = ShortRoundTag(cm.RoundName);
                    if (isBye)
                    {
                        byes++;
                        formBonus += 2.5;
                        logs.Add($"{rt} BYE");
                        continue;
                    }

                    realWins++;
                    int s1 = cm.ScorePlayer1 ?? 0;
                    int s2 = cm.ScorePlayer2 ?? 0;
                    int myScore = cm.Player1Id == p.CustomerId ? s1 : s2;
                    int oppScore = cm.Player1Id == p.CustomerId ? s2 : s1;
                    int oppId = cm.Player1Id == p.CustomerId ? cm.Player2Id : cm.Player1Id;
                    double oppBase = baseScoreMap.TryGetValue(oppId, out var ob) ? ob : 58.0;

                    racksWon += myScore;
                    racksLost += oppScore;

                    var fmt = TournamentUtility.GetMatchFormat(meta.TournamentKind, cm.RoundName);
                    double upsetBonus = oppBase > baseSkill + 5.0 ? Math.Min(6.0, (oppBase - baseSkill) * 0.25) : 0.0;

                    if (fmt.WinsRequired >= 2)
                    {
                        // BO3 / BO5: thắng trắng (2-0 / 3-0) là Áp đảo; thắng sát nút (2-1 / 3-2) là Suýt soát
                        if (oppScore == 0)
                        {
                            decisive++;
                            formBonus += 9.5 + upsetBonus;
                            logs.Add($"{rt} {myScore}-{oppScore} (Áp đảo)");
                        }
                        else if (oppScore >= fmt.WinsRequired - 1)
                        {
                            tight++;
                            formBonus += 4.0 + upsetBonus;
                            logs.Add($"{rt} {myScore}-{oppScore} (Suýt soát)");
                        }
                        else
                        {
                            decisive++;
                            formBonus += 7.0 + upsetBonus;
                            logs.Add($"{rt} {myScore}-{oppScore}");
                        }
                    }
                    else
                    {
                        // Vòng Loại BO1: thắng đối thủ mạnh hơn hoặc ngang hạng là thuyết phục/áp đảo; thắng nhẹ trước đối thủ yếu hơn
                        if (oppBase >= baseSkill + 4.0)
                        {
                            decisive++;
                            formBonus += 8.0 + upsetBonus;
                            logs.Add($"{rt} {myScore}-{oppScore} (Gây sốc)");
                        }
                        else if (oppBase >= 68.0)
                        {
                            decisive++;
                            formBonus += 6.5;
                            logs.Add($"{rt} {myScore}-{oppScore} (Thắng cứng)");
                        }
                        else
                        {
                            formBonus += 4.5;
                            logs.Add($"{rt} {myScore}-{oppScore}");
                        }
                    }
                }

                // Bonus duy trì ổn định qua nhiều vòng (quan trọng ở Bán Kết & Chung Kết)
                if (realWins >= 2 && tight == 0)
                {
                    formBonus += 3.5;
                }

                string formTag;
                if (realWins == 0 && byes == 0)
                {
                    string histText = pPrior.Count > 0 ? $" • Lịch sử {pPriorWins}W/{pPriorLosses}L" : "";
                    formTag = $"{rankLabel} • {tier?.Name ?? "Hội viên"}{histText}";
                }
                else if (realWins == 0 && byes > 0)
                {
                    formTag = $"Đặc cách BYE ({string.Join(", ", logs)}) • {rankLabel}";
                }
                else
                {
                    string statusLabel = decisive > 0 && tight == 0
                        ? "Áp đảo"
                        : tight > 0 && decisive == 0
                            ? "Thắng suýt soát"
                            : "Bản lĩnh ổn định";
                    int diff = racksWon - racksLost;
                    string diffText = diff >= 0 ? $"+{diff}" : diff.ToString();
                    formTag = $"{statusLabel} • {string.Join(" → ", logs)} (HS {diffText})";
                }

                evals.Add(new PlayerAiEvaluation
                {
                    CustomerId = p.CustomerId,
                    CustomerCode = cust?.Code ?? $"KH_{p.CustomerId}",
                    FullName = cust?.FullName ?? $"Cơ thủ #{p.CustomerId}",
                    TierName = tier?.Name ?? "Hội viên Đồng",
                    RankNote = rankLabel,
                    SeedNumber = p.SeedNumber ?? 999,
                    IsPaid = isPaid,
                    PriorMatches = pPrior.Count,
                    PriorWins = pPriorWins,
                    PriorLosses = pPriorLosses,
                    PriorTitles = titles,
                    PriorRunnerUps = runnerUps,
                    BaseSkillScore = baseSkill,
                    CumulativeFormBonus = Math.Round(formBonus, 2),
                    CurrentTourRealWins = realWins,
                    CurrentTourByes = byes,
                    CurrentTourRacksWon = racksWon,
                    CurrentTourRacksLost = racksLost,
                    DecisiveWinCount = decisive,
                    TightWinCount = tight,
                    FormTag = formTag,
                    CumulativeDetail = logs.Any() ? string.Join(" → ", logs) : "Chưa ra quân ở giải này",
                    RoundLogs = logs
                });
            }

            return evals
                .OrderByDescending(e => e.EffectivePower)
                .ThenByDescending(e => e.CumulativeRackDiff)
                .ThenByDescending(e => e.DecisiveWinCount)
                .ThenBy(e => e.SeedNumber)
                .ThenBy(e => e.CustomerId)
                .ToList();
        }

        public static (int P1Rate, int P2Rate) ComputeWinProbabilities(double power1, double power2, string boLabel, bool againstNationalMaster = false)
        {
            if (againstNationalMaster)
            {
                // Đối thủ là Kiện tướng cấp Quốc gia (Đăng / Giang / Sang) kinh nghiệm dày dặn -> luôn nhỉnh hơn,
                // nhưng thể thức Solo BO3 ngắn (chạm 2) vẫn giữ cơ hội lật kèo hợp lý (28% - 48%) cho người thách đấu, không để quá áp đảo.
                double soloDiff = power1 - power2;
                double probChallenger = 1.0 / (1.0 + Math.Pow(10.0, -soloDiff / 115.0));
                int challengerRate = Math.Clamp((int)Math.Round(probChallenger * 100.0), 28, 48);
                return (challengerRate, 100 - challengerRate);
            }

            double diff = power1 - power2;
            if (boLabel == "BO1")
            {
                // Thể thức 1 ván (BO1) có tính bất ngờ rất cao -> giữ tỷ lệ thắng quanh 50% - 72% (tối đa 72/28)
                double probBo1 = 1.0 / (1.0 + Math.Pow(10.0, -diff / 105.0));
                int rate1 = Math.Clamp((int)Math.Round(probBo1 * 100.0), 28, 72);
                return (rate1, 100 - rate1);
            }

            if (boLabel == "BO5")
            {
                double probBo5 = 1.0 / (1.0 + Math.Pow(10.0, -diff / 52.0));
                int rate1 = Math.Clamp((int)Math.Round(probBo5 * 100.0), 15, 85);
                return (rate1, 100 - rate1);
            }

            // BO3 (Tứ Kết / Bán Kết / Solo thường)
            double probBo3 = 1.0 / (1.0 + Math.Pow(10.0, -diff / 68.0));
            int p1 = Math.Clamp((int)Math.Round(probBo3 * 100.0), 20, 80);
            return (p1, 100 - p1);
        }

        private static string BuildMatchReasoning(PlayerAiEvaluation p1, PlayerAiEvaluation p2, int r1, int r2, string stageLabel, string boLabel)
        {
            var sb = new StringBuilder();
            bool closeMatch = Math.Abs(r1 - r2) <= 6;
            if (closeMatch)
            {
                sb.Append($"Cặp đấu rất cân tài ({r1}% vs {r2}% • {boLabel}): ");
            }
            else
            {
                var fav = r1 > r2 ? p1 : p2;
                int favPct = Math.Max(r1, r2);
                int dogPct = 100 - favPct;
                sb.Append($"{fav.FullName} nhỉnh hơn ({favPct}% vs {dogPct}% • {boLabel}): ");
            }

            if (p1.CurrentTourRealWins > 0 || p2.CurrentTourRealWins > 0)
            {
                sb.Append($"Dựa trên trình độ chuyên môn ({p1.RankNote} vs {p2.RankNote}) & hiệu suất tích lũy: {p1.FullName} [{p1.CumulativeDetail}] vs {p2.FullName} [{p2.CumulativeDetail}].");
            }
            else
            {
                var fav = r1 >= r2 ? p1 : p2;
                var dog = r1 >= r2 ? p2 : p1;
                string histPart = fav.PriorMatches > 0 ? $", thành tích {fav.PriorWins}W/{fav.PriorMatches} trận các giải trước" : "";
                string familiarPart = fav.TierName.Contains("Kim Cương") || fav.TierName.Contains("Vàng")
                    ? $" cùng độ quen mặt bàn & ánh sáng CLB ({fav.TierName})"
                    : "";
                string bo1Note = boLabel == "BO1" ? " (thể thức 1 ván nên cơ hội lật kèo vẫn rộng mở)" : "";
                sb.Append($"Có lợi thế chuyên môn [{fav.RankNote}]{histPart}{familiarPart} khi gặp {dog.FullName} [{dog.RankNote}]{bo1Note}.");
            }
            return sb.ToString();
        }

        /// <summary>
        /// Tạo kế hoạch AI xếp cặp cho vòng hiện tại hoặc vòng tiếp theo (hỗ trợ cả Gemini LLM + fallback thuật toán SQL).
        /// </summary>
        public static async Task<TournamentAiDrawPlan> BuildDrawPlanAsync(
            QuanLyQuanBidaContext context,
            Tournament tour,
            IHttpClientFactory? httpClientFactory = null,
            IConfiguration? configuration = null,
            string scope = "auto",
            bool allowLlmRefine = true)
        {
            var meta = TournamentUtility.GetMeta(context, tour.Id);
            var existingMatches = await context.Matches.AsNoTracking()
                .Where(m => m.TournamentId == tour.Id)
                .OrderBy(m => m.Id)
                .ToListAsync();

            var allParticipants = await context.TournamentParticipants.AsNoTracking()
                .Where(p => p.TournamentId == tour.Id)
                .ToListAsync();

            int skippedUnpaid = allParticipants.Count(p => tour.EntryFee > 0 && (!meta.ParticipantFees.TryGetValue(p.CustomerId, out var pf) || !pf.IsPaid));

            // 1. Nếu là Solo Kiện tướng
            if (string.Equals(meta.TournamentKind, "MasterSoloChallenge", StringComparison.OrdinalIgnoreCase))
            {
                return await BuildMasterSoloPlanAsync(context, tour, existingMatches, skippedUnpaid, allowLlmRefine, httpClientFactory, configuration);
            }

            if (string.Equals(scope, "predict_only", StringComparison.OrdinalIgnoreCase))
            {
                if (!existingMatches.Any())
                {
                    return new TournamentAiDrawPlan
                    {
                        TournamentId = tour.Id,
                        TournamentName = tour.TournamentName,
                        BlockingError = "Chưa có cặp đấu nào để dự báo tỷ lệ thắng."
                    };
                }
                return await BuildPredictionForActiveMatchesAsync(context, tour, existingMatches, skippedUnpaid, allowLlmRefine, httpClientFactory, configuration);
            }

            // 2. Xác định giai đoạn của giải
            bool hasKnockout = existingMatches.Any(m =>
                m.RoundName.StartsWith("Vòng 1/8", StringComparison.OrdinalIgnoreCase)
                || m.RoundName.StartsWith("Tứ Kết", StringComparison.OrdinalIgnoreCase)
                || m.RoundName.Contains("Bán Kết", StringComparison.OrdinalIgnoreCase)
                || m.RoundName.StartsWith("Chung Kết", StringComparison.OrdinalIgnoreCase));

            bool qualifyingAnyPlayed = existingMatches.Any(m =>
                m.RoundName.StartsWith("Vòng Loại", StringComparison.OrdinalIgnoreCase)
                && m.Player2Id > 0
                && (m.Status != "Chưa đấu" || (m.ScorePlayer1 ?? 0) > 0 || (m.ScorePlayer2 ?? 0) > 0));

            bool qualifyingAllDone = existingMatches.Any(m => m.RoundName.StartsWith("Vòng Loại", StringComparison.OrdinalIgnoreCase))
                && !hasKnockout
                && existingMatches.Where(m => m.RoundName.StartsWith("Vòng Loại", StringComparison.OrdinalIgnoreCase))
                                  .All(m => m.Player2Id <= 0 || (m.Status == "Đã kết thúc" && m.WinnerId.HasValue));

            if (scope == "qualifying" || (!hasKnockout && !qualifyingAnyPlayed))
            {
                if (hasKnockout || qualifyingAnyPlayed)
                {
                    return new TournamentAiDrawPlan
                    {
                        TournamentId = tour.Id,
                        TournamentName = tour.TournamentName,
                        BlockingError = "Vòng Loại đã bắt đầu chấm điểm hoặc đã sang vòng trong, không thể xáo lại cặp Vòng Loại để bảo toàn tỷ số."
                    };
                }

                var roster = await EvaluateRosterAsync(context, tour, requirePaid: true);
                if (roster.Count < 2)
                {
                    return new TournamentAiDrawPlan
                    {
                        TournamentId = tour.Id,
                        TournamentName = tour.TournamentName,
                        SkippedUnpaidCount = skippedUnpaid,
                        EligiblePlayerCount = roster.Count,
                        BlockingError = $"Cần ít nhất 2 cơ thủ đã thanh toán lệ phí để AI phân tích & xếp cặp (hiện có {roster.Count} cơ thủ hợp lệ{(skippedUnpaid > 0 ? $", {skippedUnpaid} chưa đóng phí" : "")})."
                    };
                }

                var plan = BuildInitialQualifyingPlan(tour, roster, skippedUnpaid, existingMatches.Any());
                if (allowLlmRefine && httpClientFactory != null)
                {
                    await TryRefineWithGeminiAsync(context, configuration, httpClientFactory, plan);
                }
                return plan;
            }

            // Nếu Vòng Loại hoặc vòng Knock-out hiện tại đang có cặp CHƯA ĐẤU xong -> phân tích tỷ lệ thắng cho các cặp đang mở/đã tạo
            if (!qualifyingAllDone && !CanAdvanceLatestCompletedRound(existingMatches, out _, out _))
            {
                return await BuildPredictionForActiveMatchesAsync(context, tour, existingMatches, skippedUnpaid, allowLlmRefine, httpClientFactory, configuration);
            }

            // Nếu đã xong hoàn toàn 1 vòng (Vòng Loại -> 1/8 hoặc Tứ Kết; Tứ Kết -> Bán Kết; Bán Kết -> Chung Kết) -> đề xuất vòng kế tiếp!
            return await BuildNextRoundAdvancePlanAsync(context, tour, existingMatches, skippedUnpaid, allowLlmRefine, httpClientFactory, configuration);
        }

        private static async Task<Dictionary<int, (PlayerAiEvaluation Eval, string TraitText)>> BuildNationalMasterEvaluationsAsync(
            QuanLyQuanBidaContext context,
            List<Customer> masters)
        {
            var masterIds = masters.Select(m => m.Id).ToList();
            var pastSoloMatches = masterIds.Any()
                ? await context.Matches.AsNoTracking()
                    .Where(m => m.Status == "Đã kết thúc" && masterIds.Contains(m.Player2Id))
                    .ToListAsync()
                : new List<Match>();

            var result = new Dictionary<int, (PlayerAiEvaluation, string)>();
            foreach (var m in masters)
            {
                string code = (m.Code ?? "").ToUpperInvariant();
                string nameLow = (m.FullName ?? "").ToLowerInvariant();

                var (baseSkill, traitText) = code == "KT_DANG" || nameLow.Contains("lê nhật đăng")
                    ? (89.5, "điều bi chuẩn xác & kiểm soát thế trận")
                    : code == "KT_GIANG" || nameLow.Contains("đào ngọc giang")
                        ? (88.5, "chiến thuật an toàn & bản lĩnh trận mạc")
                        : (88.0, "khai cuộc uy lực & dứt điểm nhanh");

                var mMatches = pastSoloMatches.Where(x => x.Player2Id == m.Id).ToList();
                int wins = mMatches.Count(x => x.WinnerId == m.Id);
                double formShift = mMatches.Any()
                    ? Math.Clamp(((double)wins / mMatches.Count - 0.65) * 4.0, -1.5, 2.0)
                    : 0.0;

                var eval = new PlayerAiEvaluation
                {
                    CustomerId = m.Id,
                    CustomerCode = m.Code ?? "KT",
                    FullName = m.FullName ?? "Kiện Tướng",
                    TierName = "Kiện Tướng Cấp Quốc Gia",
                    RankNote = "Cấp Quốc gia • Kinh nghiệm dày dặn",
                    BaseSkillScore = Math.Round(baseSkill + formShift, 2),
                    FormTag = $"Kiện tướng cấp Quốc gia • Kinh nghiệm dày dặn ({traitText})"
                };
                result[m.Id] = (eval, traitText);
            }
            return result;
        }

        private static string BuildMasterSoloReasoning(
            PlayerAiEvaluation challenger,
            PlayerAiEvaluation masterEval,
            string masterTrait,
            int rChallenger,
            int rMaster)
        {
            string intro = rChallenger >= 42
                ? $"Thế trận bám sát ({rChallenger}% vs {rMaster}% • Solo BO3)"
                : $"Thử thách bản lĩnh ({rChallenger}% vs {rMaster}% • Solo BO3)";

            string histNote = challenger.PriorMatches > 0
                ? $" và kinh nghiệm giải CLB ({challenger.PriorWins}W/{challenger.PriorLosses}L)"
                : "";

            return $"{intro}: Đối thủ {masterEval.FullName} ở trình độ cấp Quốc gia, kinh nghiệm {masterTrait} dày dặn nên giữ ưu thế; tuy nhiên với nền tảng [{challenger.RankNote}]{histNote} trong kèo BO3 chạm 2 ngắn, {challenger.FullName} vẫn giữ {rChallenger}% cơ hội bùng nổ, không quá áp đảo.";
        }

        private static async Task<TournamentAiDrawPlan> BuildMasterSoloPlanAsync(
            QuanLyQuanBidaContext context,
            Tournament tour,
            List<Match> existingMatches,
            int skippedUnpaid,
            bool allowLlmRefine = false,
            IHttpClientFactory? httpClientFactory = null,
            IConfiguration? configuration = null)
        {
            var paidRoster = await EvaluateRosterAsync(context, tour, requirePaid: true);
            var existingIds = existingMatches.Select(m => m.Player1Id).ToHashSet();
            var unpaired = paidRoster.Where(p => !existingIds.Contains(p.CustomerId)).ToList();
            var masters = await TournamentUtility.EnsureMasterAccountsAsync(context);
            var masterEvalMap = await BuildNationalMasterEvaluationsAsync(context, masters);

            var plan = new TournamentAiDrawPlan
            {
                TournamentId = tour.Id,
                TournamentName = tour.TournamentName,
                Scope = "solo_master",
                StageLabel = "Solo Kiện Tướng (BO3)",
                EligiblePlayerCount = paidRoster.Count,
                SkippedUnpaidCount = skippedUnpaid,
                RankedRoster = paidRoster
            };

            if (!unpaired.Any() && existingMatches.Any())
            {
                // Đánh giá win rate cho các kèo solo đã tạo — chỉ cập nhật Insight, KHÔNG tạo thêm trận trùng lặp
                plan.Scope = "predict_only";
                plan.IsFinalOnlyWinPrediction = true;

                var evalMap = paidRoster.ToDictionary(x => x.CustomerId);
                int idx = 1;
                foreach (var m in existingMatches)
                {
                    if (!evalMap.TryGetValue(m.Player1Id, out var p1)) continue;
                    var (mEval, trait) = masterEvalMap.TryGetValue(m.Player2Id, out var found)
                        ? found
                        : (new PlayerAiEvaluation { CustomerId = m.Player2Id, FullName = "Kiện Tướng", TierName = "Kiện Tướng Cấp Quốc Gia", RankNote = "Cấp Quốc gia • Kinh nghiệm dày dặn", BaseSkillScore = 88.5 }, "thi đấu trận mạc dày dặn");

                    var (r1, r2) = ComputeWinProbabilities(p1.EffectivePower, mEval.EffectivePower, "BO3", againstNationalMaster: true);
                    plan.ProposedMatches.Add(new ProposedAiMatchItem
                    {
                        TempIndex = idx++,
                        ExistingMatchId = m.Id,
                        RoundName = m.RoundName,
                        FormatBo = "BO3",
                        WinsRequired = 2,
                        Player1 = p1,
                        Player2 = mEval,
                        Player1WinRate = r1,
                        Player2WinRate = r2,
                        AiReasoning = BuildMasterSoloReasoning(p1, mEval, trait, r1, r2)
                    });
                }

                plan.OverviewSummary = $"Đã phân tích {plan.ProposedMatches.Count} kèo Solo BO3: Đối thủ (Master Lê Nhật Đăng, HLV Đào Ngọc Giang, Cơ Thủ T.N.T Sang) đều đạt trình độ cấp Quốc gia & kinh nghiệm dày dặn (giữ lợi thế 52%–72%), nhưng thể thức BO3 ngắn vẫn giữ cơ hội lật kèo công bằng 28%–48% cho người thách đấu.";
                if (allowLlmRefine && httpClientFactory != null)
                {
                    await TryRefineWithGeminiAsync(context, configuration, httpClientFactory, plan);
                }
                return plan;
            }

            if (!masters.Any())
            {
                plan.BlockingError = "Chưa có hồ sơ Kiện Tướng để ghép kèo.";
                return plan;
            }

            int seq = 1;
            foreach (var challenger in unpaired)
            {
                var master = masters[(seq - 1) % masters.Count];
                var (mEval, trait) = masterEvalMap[master.Id];
                var (r1, r2) = ComputeWinProbabilities(challenger.EffectivePower, mEval.EffectivePower, "BO3", againstNationalMaster: true);
                plan.ProposedMatches.Add(new ProposedAiMatchItem
                {
                    TempIndex = seq,
                    RoundName = $"Solo BO3 - Trận #{existingMatches.Count + seq}",
                    FormatBo = "BO3",
                    WinsRequired = 2,
                    Player1 = challenger,
                    Player2 = mEval,
                    Player1WinRate = r1,
                    Player2WinRate = r2,
                    AiReasoning = BuildMasterSoloReasoning(challenger, mEval, trait, r1, r2)
                });
                seq++;
            }

            plan.OverviewSummary = $"AI đã ghép & chấm tỷ lệ {plan.ProposedMatches.Count} kèo Solo BO3 với 3 Kiện tướng cấp Quốc gia (Đăng / Giang / Sang): Kiện tướng giữ ưu thế kinh nghiệm trận mạc nhưng tỷ lệ của cơ thủ thách đấu vẫn cân bằng (28%–48%), không quá áp đảo.";
            if (allowLlmRefine && httpClientFactory != null)
            {
                await TryRefineWithGeminiAsync(context, configuration, httpClientFactory, plan);
            }
            return plan;
        }

        private static TournamentAiDrawPlan BuildInitialQualifyingPlan(
            Tournament tour,
            List<PlayerAiEvaluation> rankedRoster,
            int skippedUnpaid,
            bool replacesUnplayedQualifying)
        {
            var plan = new TournamentAiDrawPlan
            {
                TournamentId = tour.Id,
                TournamentName = tour.TournamentName,
                Scope = "qualifying",
                StageLabel = "Vòng Loại (BO1)",
                EligiblePlayerCount = rankedRoster.Count,
                SkippedUnpaidCount = skippedUnpaid,
                ReplacesUnplayedQualifying = replacesUnplayedQualifying,
                RankedRoster = rankedRoster
            };

            var working = rankedRoster.ToList();
            PlayerAiEvaluation? byePlayer = null;
            if (working.Count % 2 == 1)
            {
                // Lẻ người: ưu tiên suất BYE cho cơ thủ có đánh giá trình độ cao nhất (#1)
                byePlayer = working[0];
                working.RemoveAt(0);
            }

            int pairCount = working.Count / 2;
            int matchIdx = 1;
            for (int i = 0; i < pairCount; i++)
            {
                var p1 = working[i];
                var p2 = working[working.Count - 1 - i];
                var (r1, r2) = ComputeWinProbabilities(p1.EffectivePower, p2.EffectivePower, "BO1");

                plan.ProposedMatches.Add(new ProposedAiMatchItem
                {
                    TempIndex = matchIdx,
                    RoundName = $"Vòng Loại - Trận {matchIdx}",
                    FormatBo = "BO1",
                    WinsRequired = 1,
                    IsByeMatch = false,
                    Player1 = p1,
                    Player2 = p2,
                    Player1WinRate = r1,
                    Player2WinRate = r2,
                    AiReasoning = BuildMatchReasoning(p1, p2, r1, r2, "Vòng Loại BO1", "BO1")
                });
                matchIdx++;
            }

            if (byePlayer != null)
            {
                plan.ProposedMatches.Add(new ProposedAiMatchItem
                {
                    TempIndex = matchIdx,
                    RoundName = "Vòng Loại - Miễn đấu (BYE)",
                    FormatBo = "BO1",
                    WinsRequired = 1,
                    IsByeMatch = true,
                    Player1 = byePlayer,
                    Player2 = null,
                    Player1WinRate = 100,
                    Player2WinRate = 0,
                    AiReasoning = $"Danh sách lẻ ({rankedRoster.Count} cơ thủ): AI đặc cách suất BYE Vòng 1 cho [{byePlayer.FullName}] ({byePlayer.FormTag}) — tự động thắng 1-0, không chiếm bàn thi đấu."
                });
            }

            var topNote = string.Join(", ", rankedRoster.Take(3).Select(x => $"{x.FullName} [{x.RankNote}]"));
            plan.OverviewSummary = $"AI đã đánh giá {rankedRoster.Count} cơ thủ hợp lệ theo trọng số chuyên môn (50% Hạng Open/E/F/G + 35% Lịch sử & Phong độ + 15% Độ quen mặt bàn CLB). " +
                                   $"Top trình độ: {topNote}. Áp dụng cân bằng nhánh đấu (Bracket Balance) tách hạt giống mạnh ở 2 nhánh để tránh loại sớm" +
                                   (byePlayer != null ? $", kèm 1 suất Miễn đấu BYE (1-0) cho {byePlayer.FullName}." : ".");

            return plan;
        }

        private static bool CanAdvanceLatestCompletedRound(List<Match> matches, out string nextRoundBase, out List<int> advancingWinnerIds)
        {
            nextRoundBase = "";
            advancingWinnerIds = new List<int>();
            if (!matches.Any()) return false;

            var qMatches = matches.Where(m => m.RoundName.StartsWith("Vòng Loại", StringComparison.OrdinalIgnoreCase)).ToList();
            var r16Matches = matches.Where(m => m.RoundName.StartsWith("Vòng 1/8", StringComparison.OrdinalIgnoreCase)).ToList();
            var qfMatches = matches.Where(m => m.RoundName.StartsWith("Tứ Kết", StringComparison.OrdinalIgnoreCase)).ToList();
            var sfMatches = matches.Where(m => m.RoundName.Contains("Bán Kết", StringComparison.OrdinalIgnoreCase)).ToList();
            var finMatches = matches.Where(m => m.RoundName.StartsWith("Chung Kết", StringComparison.OrdinalIgnoreCase)).ToList();

            if (finMatches.Any()) return false;

            List<Match>? finishedStage = null;
            if (sfMatches.Any())
            {
                if (sfMatches.All(m => m.Player2Id <= 0 || (m.Status == "Đã kết thúc" && m.WinnerId.HasValue)))
                    finishedStage = sfMatches;
            }
            else if (qfMatches.Any())
            {
                if (qfMatches.All(m => m.Player2Id <= 0 || (m.Status == "Đã kết thúc" && m.WinnerId.HasValue)))
                    finishedStage = qfMatches;
            }
            else if (r16Matches.Any())
            {
                if (r16Matches.All(m => m.Player2Id <= 0 || (m.Status == "Đã kết thúc" && m.WinnerId.HasValue)))
                    finishedStage = r16Matches;
            }
            else if (qMatches.Any())
            {
                bool hasPaired = qMatches.Any(m => m.Player2Id > 0);
                bool pairedDone = qMatches.Where(m => m.Player2Id > 0).All(m => m.Status == "Đã kết thúc" && m.WinnerId.HasValue);
                if (hasPaired && pairedDone)
                    finishedStage = qMatches;
            }

            if (finishedStage == null) return false;

            advancingWinnerIds = finishedStage
                .Select(m => m.WinnerId ?? m.Player1Id)
                .Where(id => id > 0)
                .Distinct()
                .ToList();

            if (advancingWinnerIds.Count < 2) return false;

            if (sfMatches.Any() || advancingWinnerIds.Count == 2) nextRoundBase = "Chung Kết";
            else if (qfMatches.Any() || advancingWinnerIds.Count <= 4) nextRoundBase = "Bán Kết";
            else if (r16Matches.Any() || advancingWinnerIds.Count <= 8) nextRoundBase = "Tứ Kết";
            else nextRoundBase = "Vòng 1/8";

            return true;
        }

        private static async Task<TournamentAiDrawPlan> BuildNextRoundAdvancePlanAsync(
            QuanLyQuanBidaContext context,
            Tournament tour,
            List<Match> existingMatches,
            int skippedUnpaid,
            bool allowLlmRefine,
            IHttpClientFactory? httpClientFactory,
            IConfiguration? configuration)
        {
            if (!CanAdvanceLatestCompletedRound(existingMatches, out string nextRoundBase, out var winnerIds))
            {
                return await BuildPredictionForActiveMatchesAsync(context, tour, existingMatches, skippedUnpaid, allowLlmRefine, httpClientFactory, configuration);
            }

            var evaluatedWinners = await EvaluateRosterAsync(context, tour, restrictCustomerIds: winnerIds, requirePaid: false);
            var fmt = TournamentUtility.GetMatchFormat("StandardBracket", nextRoundBase);

            var plan = new TournamentAiDrawPlan
            {
                TournamentId = tour.Id,
                TournamentName = tour.TournamentName,
                Scope = nextRoundBase == "Chung Kết" ? "final_prediction" : "next_round",
                StageLabel = $"{nextRoundBase} ({fmt.BoLabel})",
                EligiblePlayerCount = evaluatedWinners.Count,
                SkippedUnpaidCount = skippedUnpaid,
                IsFinalOnlyWinPrediction = nextRoundBase == "Chung Kết",
                RankedRoster = evaluatedWinners
            };

            int mCount = evaluatedWinners.Count;

            // Nếu là Chung Kết: không còn chọn cặp nữa, chỉ phân tích tỷ lệ thắng cho 2 cơ thủ dựa trên hiệu suất tích lũy cả giải
            if (nextRoundBase == "Chung Kết" && mCount >= 2)
            {
                var p1 = evaluatedWinners[0];
                var p2 = evaluatedWinners[1];
                var (r1, r2) = ComputeWinProbabilities(p1.EffectivePower, p2.EffectivePower, "BO5");
                plan.ProposedMatches.Add(new ProposedAiMatchItem
                {
                    TempIndex = 1,
                    RoundName = "Chung Kết",
                    FormatBo = "BO5",
                    WinsRequired = 3,
                    IsByeMatch = false,
                    Player1 = p1,
                    Player2 = p2,
                    Player1WinRate = r1,
                    Player2WinRate = r2,
                    AiReasoning = $"AI phân tích tổng hiệu suất tích lũy từ Vòng Loại đến Bán Kết (BO5 chạm 3): {p1.FullName} ({p1.FormTag}) vs {p2.FullName} ({p2.FormTag})."
                });
                plan.OverviewSummary = $"CHUNG KẾT BO5: AI tổng hợp phong độ tích lũy xuyên suốt giải của {p1.FullName} ({r1}%) và {p2.FullName} ({r2}%) — sẵn sàng tranh cúp!";
                if (allowLlmRefine && httpClientFactory != null)
                {
                    await TryRefineWithGeminiAsync(context, configuration, httpClientFactory, plan);
                }
                return plan;
            }

            // Các vòng Vòng 1/8 / Tứ Kết / Bán Kết:
            // - Luôn ghép cặp tối đa mọi cơ thủ; CHỈ cấp ĐÚNG 1 suất BYE nếu sĩ số vòng đấu bị LẺ (mCount % 2 == 1), tránh cấp hàng loạt BYE.
            // - Xếp cặp cân bằng nhánh (Bracket Balance: #1 vs #K, #2 vs #(K-1)).
            int byeCount = (mCount >= 3 && mCount % 2 == 1) ? 1 : 0;
            var byePlayers = evaluatedWinners.Take(byeCount).ToList();
            var activePool = evaluatedWinners.Skip(byeCount).ToList();

            int activePairs = activePool.Count / 2;
            int idx = 1;
            for (int i = 0; i < activePairs; i++)
            {
                var p1 = activePool[i];
                var p2 = activePool[activePool.Count - 1 - i];
                var (r1, r2) = ComputeWinProbabilities(p1.EffectivePower, p2.EffectivePower, fmt.BoLabel);

                plan.ProposedMatches.Add(new ProposedAiMatchItem
                {
                    TempIndex = idx,
                    RoundName = $"{nextRoundBase} {idx}",
                    FormatBo = fmt.BoLabel,
                    WinsRequired = fmt.WinsRequired,
                    IsByeMatch = false,
                    Player1 = p1,
                    Player2 = p2,
                    Player1WinRate = r1,
                    Player2WinRate = r2,
                    AiReasoning = BuildMatchReasoning(p1, p2, r1, r2, nextRoundBase, fmt.BoLabel)
                });
                idx++;
            }

            foreach (var bp in byePlayers)
            {
                plan.ProposedMatches.Add(new ProposedAiMatchItem
                {
                    TempIndex = idx,
                    RoundName = $"{nextRoundBase} - Miễn đấu (BYE)",
                    FormatBo = fmt.BoLabel,
                    WinsRequired = fmt.WinsRequired,
                    IsByeMatch = true,
                    Player1 = bp,
                    Player2 = null,
                    Player1WinRate = 100,
                    Player2WinRate = 0,
                    AiReasoning = $"Danh sách {nextRoundBase} lẻ ({mCount} cơ thủ): Đặc cách duy nhất 1 suất BYE cho [{bp.FullName}] ({bp.FormTag}) vào thẳng vòng kế tiếp, không chiếm bàn."
                });
                idx++;
            }

            string cumulativeDesc = nextRoundBase == "Bán Kết"
                ? "tích lũy cả Vòng Loại + Tứ Kết"
                : nextRoundBase == "Tứ Kết"
                    ? "Vòng Loại + độ áp đảo"
                    : "tổng hợp toàn giải";

            plan.OverviewSummary = $"AI đã phân tích hiệu suất {cumulativeDesc} của {evaluatedWinners.Count} cơ thủ đi tiếp vào {nextRoundBase} ({fmt.BoLabel}): " +
                                   $"{activePairs} cặp đấu cân bằng nhánh" +
                                   (byePlayers.Any() ? $" + {byePlayers.Count} suất Miễn đấu BYE cho top hiệu suất ({string.Join(", ", byePlayers.Select(b => b.FullName))})." : ".");

            if (allowLlmRefine && httpClientFactory != null)
            {
                await TryRefineWithGeminiAsync(context, configuration, httpClientFactory, plan);
            }

            return plan;
        }

        private static async Task<TournamentAiDrawPlan> BuildPredictionForActiveMatchesAsync(
            QuanLyQuanBidaContext context,
            Tournament tour,
            List<Match> existingMatches,
            int skippedUnpaid,
            bool allowLlmRefine,
            IHttpClientFactory? httpClientFactory,
            IConfiguration? configuration)
        {
            var roster = await EvaluateRosterAsync(context, tour, requirePaid: false);
            var evalMap = roster.ToDictionary(r => r.CustomerId);
            var meta = TournamentUtility.GetMeta(context, tour.Id);

            int maxWeight = existingMatches.Any() ? existingMatches.Max(m => GetRoundChronologyOrder(m.RoundName)) : 1;
            var currentRoundMatches = existingMatches.Where(m => GetRoundChronologyOrder(m.RoundName) == maxWeight).ToList();
            string curStageLabel = maxWeight switch
            {
                5 => "Chung Kết (BO5)",
                4 => "Bán Kết (BO3)",
                3 => "Tứ Kết (BO3)",
                2 => "Vòng 1/8 (BO3)",
                _ => "Vòng Loại (BO1)"
            };

            var plan = new TournamentAiDrawPlan
            {
                TournamentId = tour.Id,
                TournamentName = tour.TournamentName,
                Scope = "predict_only",
                StageLabel = curStageLabel,
                EligiblePlayerCount = roster.Count,
                SkippedUnpaidCount = skippedUnpaid,
                IsFinalOnlyWinPrediction = true,
                RankedRoster = roster
            };

            int idx = 1;
            foreach (var m in currentRoundMatches)
            {
                if (!evalMap.TryGetValue(m.Player1Id, out var p1)) continue;
                bool isBye = m.Player2Id <= 0 && m.Status == "Đã kết thúc";
                var fmt = TournamentUtility.GetMatchFormat(meta.TournamentKind, m.RoundName);

                if (m.Player2Id <= 0)
                {
                    plan.ProposedMatches.Add(new ProposedAiMatchItem
                    {
                        TempIndex = idx++,
                        ExistingMatchId = m.Id,
                        RoundName = m.RoundName,
                        FormatBo = fmt.BoLabel,
                        WinsRequired = fmt.WinsRequired,
                        IsByeMatch = isBye,
                        Player1 = p1,
                        Player2 = null,
                        Player1WinRate = isBye ? 100 : 50,
                        Player2WinRate = isBye ? 0 : 50,
                        AiReasoning = isBye
                            ? $"Suất Miễn đấu BYE ({p1.FullName} đi tiếp, không chiếm bàn)."
                            : $"Cặp {m.RoundName}: {p1.FullName} đang đợi ghép đối thủ."
                    });
                    continue;
                }

                if (!evalMap.TryGetValue(m.Player2Id, out var p2)) continue;
                var (r1, r2) = ComputeWinProbabilities(p1.EffectivePower, p2.EffectivePower, fmt.BoLabel);
                plan.ProposedMatches.Add(new ProposedAiMatchItem
                {
                    TempIndex = idx++,
                    ExistingMatchId = m.Id,
                    RoundName = m.RoundName,
                    FormatBo = fmt.BoLabel,
                    WinsRequired = fmt.WinsRequired,
                    IsByeMatch = false,
                    Player1 = p1,
                    Player2 = p2,
                    Player1WinRate = r1,
                    Player2WinRate = r2,
                    AiReasoning = BuildMatchReasoning(p1, p2, r1, r2, curStageLabel, fmt.BoLabel)
                });
            }

            plan.OverviewSummary = $"AI đã chấm tỷ lệ thắng & phong độ tích lũy cho {plan.ProposedMatches.Count} cặp đấu tại {curStageLabel}.";
            if (allowLlmRefine && httpClientFactory != null)
            {
                await TryRefineWithGeminiAsync(context, configuration, httpClientFactory, plan);
            }
            return plan;
        }

        /// <summary>
        /// Nếu hệ thống đã cấu hình Gemini API Key, gọi Gemini tối đa 5 giây để tối ưu hóa nhận định chiến thuật & tỷ lệ thắng;
        /// tự động fallback về Bolt AI Tournament Engine trong <200ms nếu không có key / lỗi mạng / timeout.
        /// </summary>
        private static async Task TryRefineWithGeminiAsync(
            QuanLyQuanBidaContext context,
            IConfiguration? configuration,
            IHttpClientFactory httpClientFactory,
            TournamentAiDrawPlan plan)
        {
            var cfg = BoltAiService.GetEffectiveConfig(context, configuration);
            if (!BoltAiService.HasConfiguredKey(cfg) || !plan.ProposedMatches.Any())
            {
                return;
            }

            try
            {
                var sb = new StringBuilder();
                sb.AppendLine($"Giải đấu: {plan.TournamentName} | Giai đoạn: {plan.StageLabel} | Tổng cơ thủ hợp lệ: {plan.EligiblePlayerCount}");
                sb.AppendLine("Danh sách cặp đấu đề xuất ban đầu (giữ nguyên danh sách cặp/ID, chỉ tinh chỉnh winRate1/winRate2 và viết nhận định ngắn 1 câu tiếng Việt):");
                foreach (var pm in plan.ProposedMatches.Take(20))
                {
                    if (pm.IsByeMatch)
                    {
                        sb.AppendLine($"- idx={pm.TempIndex} | {pm.RoundName} | BYE: [{pm.Player1.CustomerId}] {pm.Player1.FullName} ({pm.Player1.FormTag})");
                    }
                    else if (pm.Player2 != null)
                    {
                        sb.AppendLine($"- idx={pm.TempIndex} | {pm.RoundName} ({pm.FormatBo}) | P1: [{pm.Player1.CustomerId}] {pm.Player1.FullName} (Power {pm.Player1.EffectivePower:0.#}, {pm.Player1.FormTag}) VS P2: [{pm.Player2.CustomerId}] {pm.Player2.FullName} (Power {pm.Player2.EffectivePower:0.#}, {pm.Player2.FormTag}) | BaselineWin%: {pm.Player1WinRate}-{pm.Player2WinRate}");
                    }
                }

                bool isSoloMasterPlan = plan.StageLabel.Contains("Solo Kiện Tướng", StringComparison.OrdinalIgnoreCase);
                string soloPromptRule = isSoloMasterPlan
                    ? " ĐẶC BIỆT CHO SOLO KIỆN TƯỚNG: 3 đối thủ Master Lê Nhật Đăng, HLV Đào Ngọc Giang, Cơ Thủ T.N.T Sang đều là Kiện tướng trình độ cấp Quốc gia & kinh nghiệm thi đấu dày dặn nên giữ lợi thế nhưng thể thức BO3 ngắn vẫn giữ cơ hội lật kèo cho người thách đấu — giữ p1Win của người thách đấu trong khoảng 28..48 (KHÔNG để quá áp đảo)."
                    : "";

                string sysPrompt = "Bạn là Chuyên gia Phân tích Giải đấu Bida BOLT AI. " +
                                   "NGUYÊN TẮC BẮT BUỘC: " +
                                   "1) Trọng số đánh giá: 50% Hạng chuyên môn (Open/E/F/G — hạng cao đánh hay hơn hạng thấp bất kể VIP), 35% Lịch sử & Phong độ áp đảo/suýt soát từ các vòng trước, 15% Độ quen mặt bàn & tốc độ bi CLB (thẻ VIP). TUYỆT ĐỐI KHÔNG viết VIP mạnh hơn vì nạp tiền. " +
                                   "2) Biên độ thắng: Với Vòng Loại BO1 (1 ván nhiều biến số), giữ p1Win trong khoảng 28 đến 72 (dao động chủ yếu 55%-68%); BO3 giữ 20..80; BO5 giữ 15..85. Trận BYE giữ 100/0." +
                                   soloPromptRule +
                                   " 3) Trả về đúng JSON hợp lệ không markdown ```json: " +
                                   "{\"overview\":\"2 câu tóm tắt cân bằng nhánh đấu\",\"matches\":[{\"idx\":1,\"p1Win\":60,\"p2Win\":40,\"note\":\"Nhận định thể thao 1 câu ngắn\"}]}.";

                var payloadJson = JsonSerializer.Serialize(new
                {
                    systemInstruction = new { parts = new[] { new { text = sysPrompt } } },
                    contents = new[] { new { role = "user", parts = new[] { new { text = sb.ToString() } } } },
                    generationConfig = new { temperature = 0.2, maxOutputTokens = 900 }
                });

                var client = httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(5);

                if (!BoltAiService.IsAllowedGoogleAiBaseUrl(cfg.BaseUrl)) return;
                string endpoint = $"{cfg.BaseUrl.TrimEnd('/')}/models/{Uri.EscapeDataString(cfg.Model)}:generateContent";
                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
                };
                req.Headers.TryAddWithoutValidation("x-goog-api-key", cfg.ApiKey.Trim());

                using var resp = await client.SendAsync(req);
                if (!resp.IsSuccessStatusCode) return;

                string body = await resp.Content.ReadAsStringAsync();
                using var outer = JsonDocument.Parse(body);
                if (!outer.RootElement.TryGetProperty("candidates", out var cands) || cands.GetArrayLength() == 0) return;
                var text = cands[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString() ?? "";
                text = text.Trim();
                int jsonStart = text.IndexOf('{');
                int jsonEnd = text.LastIndexOf('}');
                if (jsonStart < 0 || jsonEnd <= jsonStart) return;

                string cleanJson = text[jsonStart..(jsonEnd + 1)];
                using var aiDoc = JsonDocument.Parse(cleanJson);
                if (aiDoc.RootElement.TryGetProperty("overview", out var ov) && !string.IsNullOrWhiteSpace(ov.GetString()))
                {
                    plan.OverviewSummary = ov.GetString()!.Trim();
                }

                if (aiDoc.RootElement.TryGetProperty("matches", out var mArr) && mArr.ValueKind == JsonValueKind.Array)
                {
                    var matchLookup = plan.ProposedMatches.ToDictionary(m => m.TempIndex);
                    foreach (var item in mArr.EnumerateArray())
                    {
                        if (!item.TryGetProperty("idx", out var idxEl) || !idxEl.TryGetInt32(out int idx)) continue;
                        if (!matchLookup.TryGetValue(idx, out var pm) || pm.IsByeMatch || pm.Player2 == null) continue;

                        if (item.TryGetProperty("p1Win", out var w1El) && w1El.TryGetInt32(out int w1))
                        {
                            int minRate = isSoloMasterPlan ? 28 : pm.FormatBo == "BO1" ? 28 : pm.FormatBo == "BO5" ? 15 : 20;
                            int maxRate = isSoloMasterPlan ? 48 : 100 - minRate;
                            w1 = Math.Clamp(w1, minRate, maxRate);
                            pm.Player1WinRate = w1;
                            pm.Player2WinRate = 100 - w1;
                        }
                        if (item.TryGetProperty("note", out var noteEl) && !string.IsNullOrWhiteSpace(noteEl.GetString()))
                        {
                            pm.AiReasoning = noteEl.GetString()!.Trim();
                        }
                    }
                }

                plan.EngineUsed = $"Gemini AI ({cfg.Model})";
            }
            catch
            {
                // Giữ nguyên kết quả phân tích SQL Engine nếu Gemini offline/lỗi/timeout
            }
        }

        private static void UpsertMatchInsight(
            TournamentAiStore store,
            Match match,
            TournamentAiDrawPlan plan,
            ProposedAiMatchItem pm)
        {
            store.MatchInsights[match.Id] = new MatchAiInsight
            {
                MatchId = match.Id,
                IsByeMatch = pm.IsByeMatch,
                RoundStage = plan.StageLabel,
                Player1Id = match.Player1Id,
                Player2Id = match.Player2Id,
                Player1WinRate = pm.Player1WinRate,
                Player2WinRate = pm.Player2WinRate,
                Player1FormTag = pm.Player1.FormTag,
                Player2FormTag = pm.Player2?.FormTag ?? "",
                AiReasoning = pm.AiReasoning,
                EngineUsed = plan.EngineUsed
            };
        }

        /// <summary>
        /// Thực thi lưu kế hoạch AI thành Matches thật trong SQL + ghi MatchAiInsights vào AiStates.
        /// </summary>
        public static async Task<string> ApplyPlanAsync(QuanLyQuanBidaContext context, Tournament tour, TournamentAiDrawPlan plan)
        {
            if (!string.IsNullOrWhiteSpace(plan.BlockingError))
            {
                return plan.BlockingError;
            }

            var store = GetStore(context, tour.Id);
            store.StageLabel = plan.StageLabel;
            store.EngineUsed = plan.EngineUsed;
            store.OverviewSummary = plan.OverviewSummary;

            var allTables = await context.BilliardTables.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
            int fallbackTableId = allTables.FirstOrDefault()?.Id ?? 1;

            // Trường hợp chỉ dự báo WinRate cho các trận đang mở/đang chạy mà không tạo lại Match
            if (plan.Scope == "predict_only")
            {
                var existing = await context.Matches.Where(m => m.TournamentId == tour.Id).ToListAsync();
                foreach (var pm in plan.ProposedMatches)
                {
                    var match = (pm.ExistingMatchId.HasValue
                            ? existing.FirstOrDefault(m => m.Id == pm.ExistingMatchId.Value)
                            : null)
                        ?? existing.FirstOrDefault(m =>
                            m.RoundName == pm.RoundName && m.Player1Id == pm.Player1.CustomerId && (m.Player2Id == (pm.Player2?.CustomerId ?? 0)))
                        ?? existing.FirstOrDefault(m =>
                            m.Player1Id == pm.Player1.CustomerId && (m.Player2Id == (pm.Player2?.CustomerId ?? 0)));
                    if (match != null)
                    {
                        UpsertMatchInsight(store, match, plan, pm);
                    }
                }
                await SaveStoreAsync(context, store);
                return $"Đã cập nhật dự báo tỷ lệ thắng AI ({plan.EngineUsed}) cho {plan.ProposedMatches.Count} trận tại {plan.StageLabel}.";
            }

            var liveMatches = await context.Matches.Where(m => m.TournamentId == tour.Id).OrderBy(m => m.Id).ToListAsync();

            // Khóa & làm sạch vòng nháp khi áp dụng Vòng Loại (tránh nhân đôi cặp khi bấm lặp hoặc draft cũ)
            if (plan.Scope == "qualifying")
            {
                bool hasKnockoutInDb = liveMatches.Any(m => GetRoundChronologyOrder(m.RoundName) >= 2);
                bool qualPlayedInDb = liveMatches.Any(m =>
                    m.RoundName.StartsWith("Vòng Loại", StringComparison.OrdinalIgnoreCase)
                    && m.Player2Id > 0
                    && (m.Status != "Chưa đấu" || (m.ScorePlayer1 ?? 0) > 0 || (m.ScorePlayer2 ?? 0) > 0));
                if (hasKnockoutInDb || qualPlayedInDb)
                {
                    return "Vòng Loại đã bắt đầu chấm điểm hoặc đã sang vòng trong, không thể tạo lại cặp để bảo toàn kết quả.";
                }

                var unplayedQual = liveMatches
                    .Where(m => m.RoundName.StartsWith("Vòng Loại", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                foreach (var oldM in unplayedQual)
                {
                    store.MatchInsights.Remove(oldM.Id);
                }
                if (unplayedQual.Any())
                {
                    context.Matches.RemoveRange(unplayedQual);
                    await context.SaveChangesAsync();
                    liveMatches.RemoveAll(m => unplayedQual.Any(u => u.Id == m.Id));
                }
            }
            else if (plan.Scope is "next_round" or "final_prediction" && plan.ProposedMatches.Any())
            {
                int targetWeight = GetRoundChronologyOrder(plan.ProposedMatches[0].RoundName);
                if (targetWeight >= 2)
                {
                    var existingTargetRound = liveMatches
                        .Where(m => GetRoundChronologyOrder(m.RoundName) == targetWeight)
                        .ToList();
                    if (existingTargetRound.Any())
                    {
                        bool targetPlayed = existingTargetRound.Any(m =>
                            m.Player2Id > 0 && (m.Status != "Chưa đấu" || (m.ScorePlayer1 ?? 0) > 0 || (m.ScorePlayer2 ?? 0) > 0));
                        if (targetPlayed)
                        {
                            // Vòng này đã có hoặc đã chấm điểm -> chỉ cập nhật WinRate Insight, tuyệt đối không nhân đôi trận
                            foreach (var pm in plan.ProposedMatches)
                            {
                                var matched = existingTargetRound.FirstOrDefault(m =>
                                    m.Player1Id == pm.Player1.CustomerId && (m.Player2Id == (pm.Player2?.CustomerId ?? 0)));
                                if (matched != null)
                                {
                                    UpsertMatchInsight(store, matched, plan, pm);
                                }
                            }
                            await SaveStoreAsync(context, store);
                            return $"Đã cập nhật phân tích AI cho {existingTargetRound.Count} trận hiện có tại {plan.StageLabel}.";
                        }

                        foreach (var oldM in existingTargetRound)
                        {
                            store.MatchInsights.Remove(oldM.Id);
                        }
                        context.Matches.RemoveRange(existingTargetRound);
                        await context.SaveChangesAsync();
                        liveMatches.RemoveAll(m => existingTargetRound.Any(u => u.Id == m.Id));
                    }
                }
            }

            var createdPairs = new List<(Match Entity, ProposedAiMatchItem PlanItem)>();
            int activeTableSeq = 0;
            bool isMasterSoloPlan = string.Equals(plan.Scope, "solo_master", StringComparison.OrdinalIgnoreCase);
            var existingSoloByP1 = isMasterSoloPlan
                ? liveMatches.GroupBy(m => m.Player1Id).ToDictionary(g => g.Key, g => g.First())
                : new Dictionary<int, Match>();
            int soloSeq = liveMatches.Count;

            foreach (var pm in plan.ProposedMatches)
            {
                if (isMasterSoloPlan && existingSoloByP1.TryGetValue(pm.Player1.CustomerId, out var existingSoloMatch))
                {
                    // Tuyệt đối không tạo nhân đôi kèo Solo cho cơ thủ đã có trận — chỉ cập nhật WinRate Insight
                    UpsertMatchInsight(store, existingSoloMatch, plan, pm);
                    continue;
                }

                string roundName = isMasterSoloPlan ? $"Solo BO3 - Trận #{++soloSeq}" : pm.RoundName;
                int tableId = pm.IsByeMatch
                    ? fallbackTableId // Không khóa bàn thực tế; chỉ lưu FK hợp lệ, UI hiển thị "— (Miễn dùng bàn)"
                    : await PickTableForRoundAsync(context, tour, activeTableSeq++);

                var match = new Match
                {
                    TournamentId = tour.Id,
                    BilliardTableId = tableId,
                    RoundName = roundName,
                    Player1Id = pm.Player1.CustomerId,
                    Player2Id = pm.IsByeMatch ? 0 : (pm.Player2?.CustomerId ?? 0),
                    ScorePlayer1 = pm.IsByeMatch ? pm.WinsRequired : 0,
                    ScorePlayer2 = 0,
                    WinnerId = pm.IsByeMatch ? pm.Player1.CustomerId : null,
                    MatchTime = tour.StartDate.Date.AddHours(14 + ((pm.TempIndex - 1) % 6)),
                    Status = pm.IsByeMatch ? "Đã kết thúc" : "Chưa đấu"
                };

                context.Matches.Add(match);
                createdPairs.Add((match, pm));
                if (isMasterSoloPlan)
                {
                    existingSoloByP1[match.Player1Id] = match;
                }
            }

            if (createdPairs.Any())
            {
                await context.SaveChangesAsync();
                foreach (var (entity, pm) in createdPairs)
                {
                    UpsertMatchInsight(store, entity, plan, pm);
                }
            }

            await SaveStoreAsync(context, store);

            if (!createdPairs.Any() && plan.ProposedMatches.Any())
            {
                return $"Đã cập nhật dự báo tỷ lệ thắng AI ({plan.EngineUsed}) cho {plan.ProposedMatches.Count} trận tại {plan.StageLabel}.";
            }

            int realCount = createdPairs.Count(x => !x.PlanItem.IsByeMatch);
            int byeCount = createdPairs.Count(x => x.PlanItem.IsByeMatch);
            return $"[{plan.EngineUsed}] Đã đồng bộ {realCount} cặp đấu tại {plan.StageLabel}" +
                   (byeCount > 0 ? $" + {byeCount} suất Miễn đấu BYE (không chiếm bàn)" : "") +
                   " kèm phân tích Win Rate %!";
        }

        private static async Task<int> PickTableForRoundAsync(QuanLyQuanBidaContext context, Tournament tour, int index)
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
    }
}
