using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Hubs;
using QuanLyQuanBida.Models;
using QuanLyQuanBida.Utilities;
using QuanLyQuanBida.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;

namespace QuanLyQuanBida.Controllers
{
    [Authorize(Policy = "AdminOrManager")]
    public class TournamentsController : Controller
    {
        private readonly QuanLyQuanBidaContext _context;
        private readonly IHubContext<BidaHub> _hub;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IConfiguration _configuration;

        public TournamentsController(
            QuanLyQuanBidaContext context,
            IHubContext<BidaHub> hub,
            IHttpClientFactory httpClientFactory,
            IConfiguration configuration)
        {
            _context = context;
            _hub = hub;
            _httpClientFactory = httpClientFactory;
            _configuration = configuration;
        }

        private int GetCurrentUserId()
        {
            var raw = User.FindFirstValue(ClaimTypes.NameIdentifier);
            return int.TryParse(raw, out int uid) && uid > 0 ? uid : 0;
        }

        private static int GetRoundSortWeight(string roundName)
        {
            if (string.IsNullOrWhiteSpace(roundName)) return 99;
            if (roundName.StartsWith("Solo", StringComparison.OrdinalIgnoreCase)) return 1;
            if (roundName.StartsWith("Vòng Loại", StringComparison.OrdinalIgnoreCase)) return 1;
            if (roundName.StartsWith("Vòng 1/8", StringComparison.OrdinalIgnoreCase)) return 2;
            if (roundName.StartsWith("Tứ Kết", StringComparison.OrdinalIgnoreCase)) return 3;
            if (roundName.Contains("Bán Kết", StringComparison.OrdinalIgnoreCase)) return 4;
            if (roundName.StartsWith("Chung Kết", StringComparison.OrdinalIgnoreCase)) return 5;
            return 6;
        }

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> Index(int? tournamentId = null)
        {
            ViewData["Title"] = "Quản Lý Giải Đấu - BOLT BILLIARDS";

            await TournamentUtility.EnsureTournamentCleanStartAsync(_context);

            var tournaments = await _context.Tournaments.AsNoTracking().ToListAsync();
            tournaments = tournaments
                .OrderBy(t => TournamentUtility.GetWebStatusSortOrder(t.Status))
                .ThenBy(t => t.Id)
                .ToList();

            var selected = tournaments.FirstOrDefault(t => t.Id == tournamentId) ?? tournaments.FirstOrDefault();
            var metas = TournamentUtility.GetAllMetas(_context, tournaments.Select(t => t.Id));
            var countMap = await _context.TournamentParticipants.AsNoTracking()
                .GroupBy(p => p.TournamentId)
                .Select(g => new { g.Key, Cnt = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Cnt);

            var tierObjs = await _context.MembershipTiers.AsNoTracking().OrderBy(t => t.MinPoints).ToListAsync();
            var tierObjDict = tierObjs.ToDictionary(t => t.Id, t => t);
            var tiers = tierObjs.ToDictionary(t => t.Id, t => t.Name);
            var customers = await _context.Customers.AsNoTracking().ToListAsync();
            var custDict = customers.ToDictionary(c => c.Id, c => c);
            var rawTables = await _context.BilliardTables.AsNoTracking().ToListAsync();
            var tables = DropdownSortUtility.SortTablesSmart(rawTables, prioritizeAvailable: true);
            var ttDict = await _context.TableTypes.AsNoTracking().ToDictionaryAsync(tt => tt.Id, tt => tt.Name);
            var tableOptionLabels = tables.ToDictionary(t => t.Id, t => $"[{t.Code}] {t.Name} • {(ttDict.TryGetValue(t.TableTypeId, out var tn) ? tn : "Bàn Bida")} ({t.Status})");
            var tableDict = rawTables.ToDictionary(t => t.Id, t => t.Name);

            var participantRows = new List<TournamentParticipantRowViewModel>();
            var matchRows = new List<TournamentMatchRowViewModel>();
            var registeredIds = new HashSet<int>();
            TournamentMetaModel selectedMeta = new();
            string selectedRulesHtml = "";
            var aiStore = new TournamentAiStore();

            if (selected != null)
            {
                metas.TryGetValue(selected.Id, out selectedMeta!);
                selectedMeta ??= new TournamentMetaModel();
                selectedRulesHtml = TournamentUtility.GetRulesHtml(_context, selected.Id, selectedMeta.TournamentKind, selected.TournamentName, selectedMeta.MaxParticipants);
                aiStore = TournamentAiService.GetStore(_context, selected.Id);

                var parts = await _context.TournamentParticipants.AsNoTracking()
                    .Where(p => p.TournamentId == selected.Id)
                    .OrderBy(p => p.FinalRank ?? 500)
                    .ThenBy(p => p.SeedNumber ?? 999)
                    .ThenBy(p => p.RegisteredDate)
                    .ToListAsync();

                registeredIds = parts.Select(p => p.CustomerId).ToHashSet();

                var rawMatches = await _context.Matches.AsNoTracking()
                    .Where(m => m.TournamentId == selected.Id)
                    .ToListAsync();

                matchRows = rawMatches
                    .OrderBy(m => GetRoundSortWeight(m.RoundName))
                    .ThenBy(m => m.Id)
                    .Select(m =>
                    {
                        aiStore.MatchInsights.TryGetValue(m.Id, out var insight);
                        bool isByeMatch = (insight?.IsByeMatch ?? false) || (m.Player2Id <= 0 && m.Status == "Đã kết thúc");

                        string p1 = custDict.TryGetValue(m.Player1Id, out var c1) ? c1.FullName : $"Cơ thủ #{m.Player1Id}";
                        string p2 = isByeMatch
                            ? "— (Đặc cách vào vòng sau)"
                            : m.Player2Id <= 0
                                ? "Chờ đối thủ (Trống)"
                                : (custDict.TryGetValue(m.Player2Id, out var c2) ? c2.FullName : $"Cơ thủ #{m.Player2Id}");
                        string win = isByeMatch
                            ? $"{p1} (Miễn đấu BYE)"
                            : (m.WinnerId.HasValue && custDict.TryGetValue(m.WinnerId.Value, out var cw) ? cw.FullName : "-");
                        var fmt = TournamentUtility.GetMatchFormat(selectedMeta.TournamentKind, m.RoundName);

                        return new TournamentMatchRowViewModel
                        {
                            Id = m.Id,
                            TournamentId = m.TournamentId,
                            BilliardTableId = m.BilliardTableId,
                            TableName = isByeMatch
                                ? "— (Miễn dùng bàn)"
                                : (tableDict.TryGetValue(m.BilliardTableId, out var tb) ? tb : $"Bàn #{m.BilliardTableId}"),
                            RoundName = m.RoundName,
                            FormatBo = fmt.BoLabel,
                            WinsRequired = fmt.WinsRequired,
                            Player1Id = m.Player1Id,
                            Player1Name = p1,
                            Player2Id = m.Player2Id,
                            Player2Name = p2,
                            ScorePlayer1 = m.ScorePlayer1 ?? 0,
                            ScorePlayer2 = m.ScorePlayer2 ?? 0,
                            WinnerId = m.WinnerId,
                            WinnerName = win,
                            MatchTime = m.MatchTime,
                            Status = isByeMatch ? "Đã qua vòng" : m.Status,
                            IsByeMatch = isByeMatch,
                            Player1WinRate = insight?.Player1WinRate,
                            Player2WinRate = insight?.Player2WinRate,
                            Player1FormTag = insight?.Player1FormTag ?? "",
                            Player2FormTag = insight?.Player2FormTag ?? "",
                            AiReasoning = insight?.AiReasoning ?? ""
                        };
                    }).ToList();

                participantRows = parts.Select(p =>
                {
                    custDict.TryGetValue(p.CustomerId, out var c);
                    string tierName = c != null && tiers.TryGetValue(c.MembershipTierId, out var tn) ? tn : "Thành viên";
                    selectedMeta.ParticipantFees.TryGetValue(p.CustomerId, out var feeInfo);

                    string defaultPayLabel = selected.EntryFee <= 0 ? "Miễn phí (0đ)" : "Chờ thu tại quầy";
                    bool isPaid = selected.EntryFee <= 0 || (feeInfo?.IsPaid ?? false);

                    var activeMatch = rawMatches
                        .Where(m => m.Player1Id == p.CustomerId || m.Player2Id == p.CustomerId)
                        .OrderByDescending(m => m.Id)
                        .FirstOrDefault();
                    string matchHint = isPaid ? "Chờ xếp cặp" : "Chờ thanh toán để xếp cặp";
                    if (activeMatch != null)
                    {
                        bool isByeRow = activeMatch.Player2Id <= 0 && activeMatch.Status == "Đã kết thúc";
                        int oppId = activeMatch.Player1Id == p.CustomerId ? activeMatch.Player2Id : activeMatch.Player1Id;
                        string oppName = isByeRow
                            ? "Miễn đấu (BYE)"
                            : oppId <= 0
                                ? "Chờ đối thủ"
                                : (custDict.TryGetValue(oppId, out var oc) ? oc.FullName : $"#{oppId}");
                        matchHint = isByeRow ? $"{activeMatch.RoundName} • BYE" : $"{activeMatch.RoundName} • vs {oppName}";
                    }

                    return new TournamentParticipantRowViewModel
                    {
                        Id = p.Id,
                        CustomerId = p.CustomerId,
                        CustomerCode = c?.Code ?? $"KH_{p.CustomerId}",
                        FullName = c?.FullName ?? $"Cơ thủ #{p.CustomerId}",
                        PhoneNumber = c?.PhoneNumber ?? "-",
                        TierName = tierName,
                        SeedNumber = p.SeedNumber,
                        RegisteredDate = p.RegisteredDate,
                        FinalRank = p.FinalRank,
                        IsFeePaid = isPaid,
                        PaymentMethod = feeInfo?.PaymentMethod ?? defaultPayLabel,
                        AmountPaid = feeInfo?.AmountPaid ?? 0m,
                        PaidAt = feeInfo?.PaidAt,
                        InvoiceId = feeInfo?.InvoiceId,
                        InvoiceCode = feeInfo?.InvoiceCode ?? "",
                        RankNote = TournamentUtility.NormalizeRankNote(feeInfo?.RankNote),
                        ClubName = feeInfo?.ClubName ?? "",
                        ChallengeResult = feeInfo?.ChallengeResult ?? "",
                        AssignedMatchText = matchHint,
                        PreferredPaymentMethod = feeInfo?.PreferredPaymentMethod ?? ""
                    };
                }).ToList();
            }

            var selectableCustomers = DropdownSortUtility.SortCustomersSmart(
                customers.Where(c => !registeredIds.Contains(c.Id)),
                tierObjDict,
                includeWalkIns: false);

            bool hasKnockoutStarted = matchRows.Any(m => GetRoundSortWeight(m.RoundName) >= 2);
            bool hasScoredMatches = matchRows.Any(m => !m.IsByeMatch && (m.Status != "Chưa đấu" || m.ScorePlayer1 > 0 || m.ScorePlayer2 > 0));
            int maxRoundWeight = matchRows.Any() ? matchRows.Max(m => GetRoundSortWeight(m.RoundName)) : 0;
            var latestPaired = matchRows.Where(m => GetRoundSortWeight(m.RoundName) == maxRoundWeight && m.Player2Id > 0).ToList();
            bool allLatestPairedDone = latestPaired.Any() && latestPaired.All(m => m.Status == "Đã kết thúc" && m.WinnerId.HasValue);
            bool isRoundInProgress = latestPaired.Any(m => m.Status != "Chưa đấu" || m.ScorePlayer1 > 0 || m.ScorePlayer2 > 0) && !allLatestPairedDone;
            bool canAdvanceNextRoundWithAi = !string.Equals(selectedMeta.TournamentKind, "MasterSoloChallenge", StringComparison.OrdinalIgnoreCase)
                && allLatestPairedDone
                && maxRoundWeight < 5
                && selected != null
                && !string.Equals(selected.Status, "Đã kết thúc", StringComparison.OrdinalIgnoreCase);
            bool canRedrawOpeningRound = !hasKnockoutStarted
                && !hasScoredMatches
                && participantRows.Count(p => p.IsFeePaid) >= 2
                && selected != null
                && !string.Equals(selected.Status, "Đã kết thúc", StringComparison.OrdinalIgnoreCase);

            bool soloAlreadyAnalyzed = string.Equals(selectedMeta.TournamentKind, "MasterSoloChallenge", StringComparison.OrdinalIgnoreCase)
                && matchRows.Any()
                && matchRows.All(m => m.Player1WinRate.HasValue)
                && participantRows.Where(p => p.IsFeePaid).All(p => matchRows.Any(m => m.Player1Id == p.CustomerId || m.Player2Id == p.CustomerId));

            bool promptSmartDraw = canRedrawOpeningRound
                && !soloAlreadyAnalyzed
                && (participantRows.Count >= selectedMeta.MaxParticipants
                    || DateTime.Today > selected!.EndDate.Date
                    || string.Equals(selected.Status, "Sắp diễn ra", StringComparison.OrdinalIgnoreCase));

            string promptReason = selected == null ? "" :
                string.Equals(selected.Status, "Sắp diễn ra", StringComparison.OrdinalIgnoreCase) ? "Giải đang ở trạng thái Sắp diễn ra"
                : participantRows.Count >= selectedMeta.MaxParticipants ? $"Đã đủ sĩ số ({participantRows.Count}/{selectedMeta.MaxParticipants})"
                : DateTime.Today > selected.EndDate.Date ? "Đã quá thời hạn đăng ký"
                : "";

            var vm = new TournamentsPageViewModel
            {
                AllTournaments = tournaments,
                SelectedTournament = selected,
                Participants = participantRows,
                Matches = matchRows,
                AvailableCustomers = selectableCustomers,
                Tables = tables,
                TierById = tierObjDict,
                TableOptionLabelDict = tableOptionLabels,
                ActiveTournamentCount = tournaments.Count(t => t.Status != "Đã kết thúc"),
                TotalParticipantsAll = countMap.Values.Sum(),
                MaxParticipants = selectedMeta.MaxParticipants,
                FormatNote = selectedMeta.FormatNote,
                RulesHtml = selectedRulesHtml,
                TournamentKind = selectedMeta.TournamentKind,
                TotalCollectedFees = participantRows.Where(p => p.IsFeePaid).Sum(p => p.AmountPaid),
                PaidParticipantCount = participantRows.Count(p => p.IsFeePaid),
                HasKnockoutStarted = hasKnockoutStarted,
                HasScoredMatchesInCurrentRound = hasScoredMatches,
                CanRedrawOpeningRound = canRedrawOpeningRound,
                IsCurrentRoundInProgress = isRoundInProgress,
                CanAdvanceNextRoundWithAi = canAdvanceNextRoundWithAi,
                ShouldPromptSmartDraw = promptSmartDraw,
                SmartDrawPromptReason = promptReason,
                AiOverviewSummary = aiStore.OverviewSummary,
                AiOverviewEngine = aiStore.EngineUsed,
                AiCurrentStageLabel = aiStore.StageLabel,
                AiOverviewUpdatedAt = aiStore.MatchInsights.Any() || !string.IsNullOrWhiteSpace(aiStore.OverviewSummary) ? aiStore.AnalyzedAt : null,
                MetaByTournament = metas,
                ParticipantCountByTournament = countMap
            };

            return View(vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateTournament(
            string tournamentName,
            DateTime startDate,
            DateTime endDate,
            decimal entryFee,
            decimal totalPrize,
            int maxParticipants = 40,
            string tournamentKind = "StandardBracket",
            string? formatNote = null,
            string? rulesHtml = null,
            string status = "Đang mở đăng ký")
        {
            if (string.IsNullOrWhiteSpace(tournamentName) || endDate < startDate || entryFee < 0 || totalPrize < 0)
            {
                TempData["ErrorMessage"] = "Vui lòng kiểm tra tên giải, ngày kết thúc >= ngày bắt đầu và mức tiền hợp lệ.";
                return RedirectToAction(nameof(Index));
            }

            maxParticipants = Math.Clamp(maxParticipants, 4, 128);
            string kind = string.Equals(tournamentKind, "MasterSoloChallenge", StringComparison.OrdinalIgnoreCase)
                ? "MasterSoloChallenge"
                : "StandardBracket";

            var t = new Tournament
            {
                TournamentName = tournamentName.Trim(),
                StartDate = startDate.Date,
                EndDate = endDate.Date,
                EntryFee = entryFee,
                TotalPrize = totalPrize,
                Status = string.IsNullOrWhiteSpace(status) ? "Đang mở đăng ký" : status.Trim()
            };
            _context.Tournaments.Add(t);
            await _context.SaveChangesAsync();

            var meta = new TournamentMetaModel
            {
                MaxParticipants = maxParticipants,
                TournamentKind = kind,
                FormatNote = string.IsNullOrWhiteSpace(formatNote)
                    ? (kind == "MasterSoloChallenge"
                        ? "Solo BO3 (Chạm 2) với 1 trong 3 Kiện Tướng Làng Cơ"
                        : "Vòng loại BO1 • Tứ kết & Bán kết BO3 • Chung kết BO5")
                    : formatNote.Trim()
            };
            await TournamentUtility.SaveMetaAsync(_context, t.Id, meta);

            string effectiveRules = !string.IsNullOrWhiteSpace(rulesHtml)
                ? rulesHtml
                : TournamentUtility.BuildDefaultRulesHtml(kind, t.TournamentName, maxParticipants);
            await TournamentUtility.SaveRulesHtmlAsync(_context, t.Id, effectiveRules);

            _context.ActivityLogs.Add(new ActivityLog
            {
                UserId = GetCurrentUserId(),
                Action = "CREATE_TOURNAMENT",
                Description = ValidationUtility.Truncate($"Tạo giải {t.TournamentName} ({maxParticipants} suất, phí {entryFee:N0}đ)", 250),
                CreatedAt = DateTime.Now
            });
            await _context.SaveChangesAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TOURNAMENT_UPDATED", title = t.TournamentName });
            TempData["SuccessMessage"] = $"Đã tạo giải đấu \"{t.TournamentName}\" (Tối đa {maxParticipants} cơ thủ).";
            return RedirectToAction(nameof(Index), new { tournamentId = t.Id });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditTournament(
            int id,
            string tournamentName,
            DateTime startDate,
            DateTime endDate,
            decimal entryFee,
            decimal totalPrize,
            int maxParticipants,
            string status,
            string tournamentKind,
            string? formatNote,
            string? rulesHtml = null)
        {
            var tour = await _context.Tournaments.FindAsync(id);
            if (tour == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy giải đấu cần chỉnh sửa.";
                return RedirectToAction(nameof(Index));
            }
            if (string.IsNullOrWhiteSpace(tournamentName) || endDate < startDate || entryFee < 0 || totalPrize < 0)
            {
                TempData["ErrorMessage"] = "Thông tin chỉnh sửa chưa hợp lệ (ngày kết thúc >= ngày bắt đầu, lệ phí/thưởng >= 0).";
                return RedirectToAction(nameof(Index), new { tournamentId = id });
            }

            int currentCount = await _context.TournamentParticipants.CountAsync(p => p.TournamentId == id);
            tour.TournamentName = tournamentName.Trim();
            tour.StartDate = startDate.Date;
            tour.EndDate = endDate.Date;
            tour.EntryFee = entryFee;
            tour.TotalPrize = totalPrize;
            tour.Status = string.IsNullOrWhiteSpace(status) ? tour.Status : status.Trim();
            await _context.SaveChangesAsync();

            var meta = TournamentUtility.GetMeta(_context, id);
            meta.MaxParticipants = Math.Clamp(Math.Max(currentCount, maxParticipants), 4, 128);
            meta.TournamentKind = string.Equals(tournamentKind, "MasterSoloChallenge", StringComparison.OrdinalIgnoreCase)
                ? "MasterSoloChallenge"
                : "StandardBracket";
            if (!string.IsNullOrWhiteSpace(formatNote)) meta.FormatNote = formatNote.Trim();
            await TournamentUtility.SaveMetaAsync(_context, id, meta);

            if (!string.IsNullOrWhiteSpace(rulesHtml))
            {
                await TournamentUtility.SaveRulesHtmlAsync(_context, id, rulesHtml);
            }

            _context.ActivityLogs.Add(new ActivityLog
            {
                UserId = GetCurrentUserId(),
                Action = "EDIT_TOURNAMENT",
                Description = ValidationUtility.Truncate($"Sửa giải {tour.TournamentName} -> {tour.Status} (Tối đa {meta.MaxParticipants} suất)", 250),
                CreatedAt = DateTime.Now
            });
            await _context.SaveChangesAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TOURNAMENT_UPDATED", title = tour.TournamentName });
            TempData["SuccessMessage"] = $"Đã lưu thông tin & bộ luật giải \"{tour.TournamentName}\".";
            return RedirectToAction(nameof(Index), new { tournamentId = id });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveTournamentRules(int tournamentId, string rulesHtml)
        {
            var tour = await _context.Tournaments.FindAsync(tournamentId);
            if (tour == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy giải đấu.";
                return RedirectToAction(nameof(Index));
            }

            await TournamentUtility.SaveRulesHtmlAsync(_context, tournamentId, rulesHtml);
            _context.ActivityLogs.Add(new ActivityLog
            {
                UserId = GetCurrentUserId(),
                Action = "EDIT_TOURNAMENT_RULES",
                Description = ValidationUtility.Truncate($"Cập nhật bộ luật riêng cho giải {tour.TournamentName}", 250),
                CreatedAt = DateTime.Now
            });
            await _context.SaveChangesAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TOURNAMENT_UPDATED", title = "Cập nhật Bộ Luật " + tour.TournamentName });
            TempData["SuccessMessage"] = $"Đã cập nhật Bộ Luật Thi Đấu riêng cho giải \"{tour.TournamentName}\" (Đồng bộ sang Web Khách).";
            return RedirectToAction(nameof(Index), new { tournamentId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteTournament(int id)
        {
            var tour = await _context.Tournaments.FindAsync(id);
            if (tour == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy giải đấu cần xóa.";
                return RedirectToAction(nameof(Index));
            }

            string name = tour.TournamentName;
            var matches = await _context.Matches.Where(m => m.TournamentId == id).ToListAsync();
            if (matches.Any()) _context.Matches.RemoveRange(matches);

            var parts = await _context.TournamentParticipants.Where(p => p.TournamentId == id).ToListAsync();
            if (parts.Any()) _context.TournamentParticipants.RemoveRange(parts);

            var relStates = await _context.AiStates
                .Where(s => s.AiSessionId == null && (
                    s.StateKey == TournamentUtility.MetaKey(id)
                    || s.StateKey == TournamentAiService.InsightKey(id)
                    || s.StateKey.StartsWith($"TOURNAMENT_AI_DRAFT_{id}_")
                    || s.StateKey.StartsWith(TournamentUtility.FeePrefix(id))
                    || s.StateKey.StartsWith(TournamentUtility.RulesPrefix(id))))
                .ToListAsync();
            if (relStates.Any()) _context.AiStates.RemoveRange(relStates);

            _context.Tournaments.Remove(tour);
            _context.ActivityLogs.Add(new ActivityLog
            {
                UserId = GetCurrentUserId(),
                Action = "DELETE_TOURNAMENT",
                Description = ValidationUtility.Truncate($"Xóa giải đấu {name} (#{id})", 250),
                CreatedAt = DateTime.Now
            });
            await _context.SaveChangesAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TOURNAMENT_UPDATED", title = "Đã xóa giải " + name });
            TempData["SuccessMessage"] = $"Đã xóa vĩnh viễn giải \"{name}\" và dọn sạch lịch đấu liên quan.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangeTournamentStatus(int id, string status, int? maxParticipants = null)
        {
            var t = await _context.Tournaments.FindAsync(id);
            if (t != null && !string.IsNullOrWhiteSpace(status))
            {
                t.Status = status.Trim();
                if (maxParticipants.HasValue)
                {
                    var meta = TournamentUtility.GetMeta(_context, t.Id);
                    int currentCount = await _context.TournamentParticipants.CountAsync(p => p.TournamentId == t.Id);
                    meta.MaxParticipants = Math.Clamp(Math.Max(currentCount, maxParticipants.Value), 4, 128);
                    await TournamentUtility.SaveMetaAsync(_context, t.Id, meta);
                }
                await _context.SaveChangesAsync();
                await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TOURNAMENT_UPDATED", title = $"{t.TournamentName} -> {t.Status}" });
                TempData["SuccessMessage"] = $"Đã cập nhật trạng thái giải \"{t.TournamentName}\" thành [{t.Status}].";
            }
            return RedirectToAction(nameof(Index), new { tournamentId = id });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RegisterParticipant(
            int tournamentId,
            int? customerId = null,
            string registrationMode = "existing",
            string? guestName = null,
            string? guestPhone = null,
            int? seedNumber = null,
            string paymentMethod = "paid_cash",
            string? rankNote = null,
            string? clubName = null)
        {
            var tour = await _context.Tournaments.FindAsync(tournamentId);
            if (tour == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy giải đấu.";
                return RedirectToAction(nameof(Index), new { tournamentId });
            }

            Customer? customer = null;
            bool isGuestMode = string.Equals(registrationMode, "guest", StringComparison.OrdinalIgnoreCase)
                               || !customerId.HasValue
                               || customerId.Value <= 0;

            if (isGuestMode)
            {
                string cleanName = ValidationUtility.CleanText(guestName);
                if (string.IsNullOrWhiteSpace(cleanName))
                {
                    TempData["ErrorMessage"] = "Vui lòng chọn hội viên hoặc nhập họ và tên cơ thủ mới cần ghi danh.";
                    return RedirectToAction(nameof(Index), new { tournamentId });
                }

                string cleanPhone = ValidationUtility.NormalizePhone(guestPhone);
                if (!string.IsNullOrWhiteSpace(guestPhone) && !ValidationUtility.IsValidPhone(cleanPhone))
                {
                    TempData["ErrorMessage"] = "Số điện thoại (nếu nhập) phải gồm 10-11 chữ số Việt Nam hợp lệ.";
                    return RedirectToAction(nameof(Index), new { tournamentId });
                }

                // Nếu nhập SĐT tại quầy -> cho vào Hội viên luôn; nếu chỉ nhập tên (không SĐT) -> vào Khách vãng lai KHL_
                customer = await TournamentUtility.ResolveCustomerForTournamentAsync(
                    _context, tour, cleanName, cleanPhone, createOfficialIfNew: !string.IsNullOrWhiteSpace(cleanPhone));
            }
            else
            {
                customer = await _context.Customers.FindAsync(customerId!.Value);
            }

            if (customer == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy hồ sơ cơ thủ.";
                return RedirectToAction(nameof(Index), new { tournamentId });
            }

            var (ok, err) = await TournamentUtility.CanAcceptRegistrationAsync(_context, tour, customer.Id);
            if (!ok)
            {
                TempData["ErrorMessage"] = err ?? "Không thể ghi danh cơ thủ.";
                return RedirectToAction(nameof(Index), new { tournamentId });
            }

            // Kiểm tra ca thu ngân POS nếu thu lệ phí tiền mặt tại quầy
            int curUid = GetCurrentUserId();
            if (curUid <= 0) return Unauthorized();
            bool isCashFee = tour.EntryFee > 0 && (string.Equals(paymentMethod, "paid_cash", StringComparison.OrdinalIgnoreCase) || string.Equals(paymentMethod, "cash", StringComparison.OrdinalIgnoreCase));
            if (isCashFee)
            {
                var shiftCheck = await StaffOperationsUtility.ValidateCounterShiftAsync(_context, curUid);
                if (!shiftCheck.Ok)
                {
                    TempData["ErrorMessage"] = shiftCheck.ErrorMessage;
                    return RedirectToAction(nameof(Index), new { tournamentId });
                }
            }

            await using var tx = await _context.Database.BeginTransactionAsync();
            int maxSeed = await _context.TournamentParticipants
                .Where(p => p.TournamentId == tournamentId)
                .MaxAsync(p => (int?)p.SeedNumber) ?? 0;
            int nextSeed = seedNumber ?? (maxSeed + 1);
            _context.TournamentParticipants.Add(new TournamentParticipant
            {
                TournamentId = tournamentId,
                CustomerId = customer.Id,
                SeedNumber = nextSeed,
                RegisteredDate = DateTime.Now
            });
            await _context.SaveChangesAsync();

            var feeInfo = await TournamentUtility.RecordFeeAsync(
                _context, tour, customer, paymentMethod, curUid, rankNote, clubName);
            string pairMsg = await TournamentUtility.AssignPlayerOnRegisterAsync(_context, tour, customer.Id);
            await tx.CommitAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TOURNAMENT_UPDATED", title = $"Ghi danh {customer.FullName}" });
            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "CUSTOMER_UPDATED", title = $"Cơ thủ {customer.Code}" });

            string feeText = tour.EntryFee <= 0
                ? "Miễn phí (0đ)"
                : feeInfo.IsPaid
                    ? $"Đã thu {feeInfo.AmountPaid:N0}đ ({feeInfo.PaymentMethod} • HĐ {feeInfo.InvoiceCode})"
                    : feeInfo.PaymentMethod;

            TempData["SuccessMessage"] = $"Đã ghi danh [{customer.Code}] {customer.FullName} (#{nextSeed}) • {feeText}. {pairMsg}";
            return RedirectToAction(nameof(Index), new { tournamentId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmParticipantPayment(int tournamentId, int customerId, string paymentMethod = "cash")
        {
            var tour = await _context.Tournaments.FindAsync(tournamentId);
            var customer = await _context.Customers.FindAsync(customerId);
            if (tour == null || customer == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy dữ liệu giải đấu hoặc cơ thủ.";
                return RedirectToAction(nameof(Index), new { tournamentId });
            }

            var existingMeta = TournamentUtility.GetMeta(_context, tournamentId);
            if (existingMeta.ParticipantFees.TryGetValue(customerId, out var curFee) && curFee.IsPaid && tour.EntryFee > 0)
            {
                string ensurePair = await TournamentUtility.AssignPlayerOnRegisterAsync(_context, tour, customerId);
                TempData["SuccessMessage"] = $"Cơ thủ {customer.FullName} đã hoàn tất lệ phí trước đó (HĐ {curFee.InvoiceCode}). {ensurePair}";
                return RedirectToAction(nameof(Index), new { tournamentId });
            }

            int curUid = GetCurrentUserId();
            if (curUid <= 0) return Unauthorized();
            if (tour.EntryFee > 0 && string.Equals(paymentMethod, "cash", StringComparison.OrdinalIgnoreCase))
            {
                var shiftCheck = await StaffOperationsUtility.ValidateCounterShiftAsync(_context, curUid);
                if (!shiftCheck.Ok)
                {
                    TempData["ErrorMessage"] = shiftCheck.ErrorMessage;
                    return RedirectToAction(nameof(Index), new { tournamentId });
                }
            }

            await using var tx = await _context.Database.BeginTransactionAsync();

            // Nếu cơ thủ là khách tạm KHL_ đã có SĐT hợp lệ (đăng ký online chọn tiền mặt) -> tự nhảy lên Hội viên Đồng khi thu tiền!
            string upgradeMsg = "";
            if (CustomerCodeUtility.IsWalkInCode(customer.Code)
                && !string.IsNullOrWhiteSpace(customer.PhoneNumber)
                && ValidationUtility.IsValidPhone(customer.PhoneNumber))
            {
                var bronzeTier = await _context.MembershipTiers.OrderBy(t => t.MinPoints).FirstOrDefaultAsync();
                int bTierId = bronzeTier?.Id ?? 1;
                string oldCode = customer.Code;
                customer.MembershipTierId = bTierId;
                customer.Code = await CustomerCodeUtility.GenerateNextCodeForTierAsync(_context, bTierId);
                customer.AccumulatedPoints += 20;
                _context.PointTransactions.Add(new PointTransaction
                {
                    CustomerId = customer.Id,
                    TransactionType = "EARN",
                    Points = 20,
                    CreatedAt = DateTime.Now,
                    Notes = ValidationUtility.Truncate($"Tự động lên Hội viên {customer.Code} từ {oldCode} khi thanh toán lệ phí giải '{tour.TournamentName}'", 250)
                });
                await _context.SaveChangesAsync();
                upgradeMsg = $" (Đã chuyển {oldCode} -> Hội viên chính thức {customer.Code} +20đ)";
            }

            var feeInfo = await TournamentUtility.RecordFeeAsync(_context, tour, customer, paymentMethod, curUid);
            string pairMsg = await TournamentUtility.AssignPlayerOnRegisterAsync(_context, tour, customer.Id);
            await tx.CommitAsync();
            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TOURNAMENT_UPDATED", title = $"Thu phí {customer.FullName}" });
            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "CUSTOMER_UPDATED", title = $"Cập nhật {customer.Code}" });

            TempData["SuccessMessage"] = tour.EntryFee <= 0
                ? $"Giải miễn phí 0đ — đã xác nhận cơ thủ {customer.FullName}.{upgradeMsg} {pairMsg}"
                : $"Đã thu lệ phí {feeInfo.AmountPaid:N0}đ từ [{customer.Code}] {customer.FullName} qua {feeInfo.PaymentMethod} (HĐ {feeInfo.InvoiceCode}).{upgradeMsg} {pairMsg}";
            return RedirectToAction(nameof(Index), new { tournamentId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RemovePendingParticipant(int tournamentId, int customerId)
        {
            var tour = await _context.Tournaments.FindAsync(tournamentId);
            if (tour == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy giải đấu.";
                return RedirectToAction(nameof(Index));
            }
            if (string.Equals(tour.Status, "Đã kết thúc", StringComparison.OrdinalIgnoreCase))
            {
                TempData["ErrorMessage"] = "Giải đấu đã kết thúc, không thể xóa danh sách cơ thủ.";
                return RedirectToAction(nameof(Index), new { tournamentId });
            }

            var participant = await _context.TournamentParticipants
                .FirstOrDefaultAsync(p => p.TournamentId == tournamentId && p.CustomerId == customerId);
            if (participant == null)
            {
                TempData["ErrorMessage"] = "Cơ thủ không tồn tại trong danh sách giải đấu này.";
                return RedirectToAction(nameof(Index), new { tournamentId });
            }

            var meta = TournamentUtility.GetMeta(_context, tournamentId);
            meta.ParticipantFees.TryGetValue(customerId, out var feeInfo);
            bool isPaid = tour.EntryFee <= 0 || (feeInfo?.IsPaid ?? false);
            if (!isPaid && feeInfo?.InvoiceId is int invId && invId > 0)
            {
                isPaid = await _context.Invoices.AsNoTracking()
                    .AnyAsync(i => i.Id == invId && i.Status == "Đã thanh toán");
            }

            if (isPaid)
            {
                TempData["ErrorMessage"] = "Chỉ được xóa cơ thủ khi đang ở trạng thái Chờ thanh toán lệ phí!";
                return RedirectToAction(nameof(Index), new { tournamentId });
            }

            // Gỡ khỏi các cặp đấu nháp chưa kết thúc (nếu có)
            var orphanMatches = await _context.Matches
                .Where(m => m.TournamentId == tournamentId
                            && m.Status != "Đã kết thúc"
                            && (m.Player1Id == customerId || m.Player2Id == customerId))
                .ToListAsync();
            foreach (var m in orphanMatches)
            {
                if (m.Player2Id == customerId)
                {
                    m.Player2Id = 0;
                    m.ScorePlayer1 = 0;
                    m.ScorePlayer2 = 0;
                }
                else if (m.Player1Id == customerId)
                {
                    if (m.Player2Id > 0)
                    {
                        m.Player1Id = m.Player2Id;
                        m.Player2Id = 0;
                        m.ScorePlayer1 = 0;
                        m.ScorePlayer2 = 0;
                    }
                    else
                    {
                        _context.Matches.Remove(m);
                    }
                }
            }

            _context.TournamentParticipants.Remove(participant);

            string feeKey = $"{TournamentUtility.FeePrefix(tournamentId)}{customerId}";
            var feeRows = await _context.AiStates
                .Where(s => s.AiSessionId == null && (s.StateKey == feeKey || s.StateKey.StartsWith($"TOURNAMENT_AI_DRAFT_{tournamentId}_")))
                .ToListAsync();
            if (feeRows.Any()) _context.AiStates.RemoveRange(feeRows);

            var cust = await _context.Customers.FindAsync(customerId);
            string custLabel = cust != null ? $"[{cust.Code}] {cust.FullName}" : $"KH#{customerId}";

            await _context.SaveChangesAsync();

            // Nếu là khách vãng lai tạm (KHL_) được tạo ra khi chưa thanh toán và không có bất kỳ giao dịch nào khác -> dọn sạch hồ sơ tạm
            bool removedTempCustomer = false;
            if (cust != null && CustomerCodeUtility.IsWalkInCode(cust.Code))
            {
                bool hasAnyUsage = await _context.Invoices.AsNoTracking().AnyAsync(i => i.CustomerId == cust.Id)
                    || await _context.Reservations.AsNoTracking().AnyAsync(r => r.CustomerId == cust.Id)
                    || await _context.LockerRentals.AsNoTracking().AnyAsync(l => l.CustomerId == cust.Id)
                    || await _context.CustomerCues.AsNoTracking().AnyAsync(q => q.CustomerId == cust.Id)
                    || await _context.Matches.AsNoTracking().AnyAsync(m => m.Player1Id == cust.Id || m.Player2Id == cust.Id)
                    || await _context.TournamentParticipants.AsNoTracking().AnyAsync(tp => tp.CustomerId == cust.Id);
                if (!hasAnyUsage)
                {
                    var pTx = await _context.PointTransactions.Where(pt => pt.CustomerId == cust.Id).ToListAsync();
                    if (pTx.Any()) _context.PointTransactions.RemoveRange(pTx);
                    _context.Customers.Remove(cust);
                    removedTempCustomer = true;
                }
            }

            _context.ActivityLogs.Add(new ActivityLog
            {
                UserId = GetCurrentUserId(),
                Action = "REMOVE_PENDING_PARTICIPANT",
                TableName = "TournamentParticipants",
                RecordId = tournamentId,
                Description = ValidationUtility.Truncate($"Xóa cơ thủ chờ thanh toán {custLabel} khỏi giải {tour.TournamentName}", 250),
                CreatedAt = DateTime.Now
            });
            await _context.SaveChangesAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TOURNAMENT_UPDATED", title = $"Xóa chờ thu {custLabel}" });
            if (removedTempCustomer)
            {
                await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "CUSTOMER_UPDATED", title = "Dọn khách chờ tạm" });
            }

            TempData["SuccessMessage"] = $"Đã xóa cơ thủ {custLabel} (đang chờ thanh toán) khỏi giải đấu.";
            return RedirectToAction(nameof(Index), new { tournamentId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditPlayer(
            int tournamentId,
            int customerId,
            string fullName,
            string? phoneNumber = null,
            string? rankNote = null,
            string? clubName = null,
            int? seedNumber = null)
        {
            var tour = await _context.Tournaments.FindAsync(tournamentId);
            var customer = await _context.Customers.FindAsync(customerId);
            var participant = await _context.TournamentParticipants
                .FirstOrDefaultAsync(p => p.TournamentId == tournamentId && p.CustomerId == customerId);

            if (tour == null || customer == null || participant == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy thông tin cơ thủ trong giải đấu này.";
                return RedirectToAction(nameof(Index), new { tournamentId });
            }

            string cleanName = ValidationUtility.CleanText(fullName);
            if (string.IsNullOrWhiteSpace(cleanName))
            {
                TempData["ErrorMessage"] = "Tên cơ thủ không được để trống.";
                return RedirectToAction(nameof(Index), new { tournamentId });
            }

            bool isMaster = CustomerCodeUtility.IsMasterCode(customer.Code);
            if (!isMaster)
            {
                string cleanPhone = ValidationUtility.NormalizePhone(phoneNumber);
                if (!string.IsNullOrWhiteSpace(phoneNumber) && !ValidationUtility.IsValidPhone(cleanPhone))
                {
                    TempData["ErrorMessage"] = "Số điện thoại phải gồm 10-11 chữ số Việt Nam hợp lệ.";
                    return RedirectToAction(nameof(Index), new { tournamentId });
                }

                if (!string.IsNullOrWhiteSpace(cleanPhone))
                {
                    var dup = await _context.Customers.AsNoTracking()
                        .FirstOrDefaultAsync(c => c.Id != customerId && c.PhoneNumber == cleanPhone && !c.Code.StartsWith("KT_") && c.Code != "KH_VANGLAI");
                    if (dup != null)
                    {
                        TempData["ErrorMessage"] = $"Số điện thoại {cleanPhone} đã thuộc khách hàng [{dup.Code}] {dup.FullName}.";
                        return RedirectToAction(nameof(Index), new { tournamentId });
                    }
                    customer.PhoneNumber = ValidationUtility.Truncate(cleanPhone, 15);
                }

                customer.FullName = ValidationUtility.Truncate(cleanName, 100);
            }

            if (seedNumber.HasValue && seedNumber.Value > 0)
            {
                participant.SeedNumber = seedNumber.Value;
            }

            var meta = TournamentUtility.GetMeta(_context, tournamentId);
            var fee = meta.ParticipantFees.TryGetValue(customerId, out var existingFee)
                ? existingFee
                : new ParticipantFeeMeta();
            fee.RankNote = ValidationUtility.Truncate(TournamentUtility.NormalizeRankNote(ValidationUtility.CleanText(rankNote ?? "")), 60);
            fee.ClubName = ValidationUtility.Truncate(ValidationUtility.CleanText(clubName ?? ""), 80);

            await TournamentUtility.SaveParticipantFeeAsync(_context, tournamentId, customerId, fee);

            _context.ActivityLogs.Add(new ActivityLog
            {
                UserId = GetCurrentUserId(),
                Action = "EDIT_TOURNAMENT_PLAYER",
                TableName = "Customers",
                RecordId = customer.Id,
                Description = ValidationUtility.Truncate($"Sửa cơ thủ giải #{tournamentId}: [{customer.Code}] {customer.FullName} ({customer.PhoneNumber})", 250),
                CreatedAt = DateTime.Now
            });
            await _context.SaveChangesAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TOURNAMENT_UPDATED", title = $"Cập nhật cơ thủ {customer.FullName}" });
            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "CUSTOMER_UPDATED", title = $"Cập nhật cơ thủ {customer.FullName}" });

            TempData["SuccessMessage"] = $"Đã cập nhật cơ thủ [{customer.Code}] {customer.FullName} và đồng bộ sang Hội viên, POS & Bảng đấu!";
            return RedirectToAction(nameof(Index), new { tournamentId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateMatch(
            int tournamentId,
            int billiardTableId,
            string roundName,
            int player1Id,
            int player2Id,
            DateTime matchTime)
        {
            var tour = await _context.Tournaments.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tournamentId);
            if (tour == null || string.Equals(tour.Status, "Đã kết thúc", StringComparison.OrdinalIgnoreCase))
            {
                TempData["ErrorMessage"] = "Giải đấu đã kết thúc, không thể tạo thêm trận đấu mới.";
                return RedirectToAction(nameof(Index), new { tournamentId });
            }
            if (player1Id <= 0 || (player2Id > 0 && player1Id == player2Id) || string.IsNullOrWhiteSpace(roundName))
            {
                TempData["ErrorMessage"] = "Vui lòng chọn cơ thủ hợp lệ và nhập tên vòng đấu.";
                return RedirectToAction(nameof(Index), new { tournamentId });
            }

            if (tour.EntryFee > 0)
            {
                var metaChk = TournamentUtility.GetMeta(_context, tournamentId);
                bool p1Paid = metaChk.ParticipantFees.TryGetValue(player1Id, out var f1) && f1.IsPaid;
                if (!p1Paid)
                {
                    TempData["ErrorMessage"] = "Cơ thủ 1 chưa thanh toán lệ phí — vui lòng thu tiền lệ phí trước khi xếp cặp đấu!";
                    return RedirectToAction(nameof(Index), new { tournamentId });
                }
                if (player2Id > 0)
                {
                    var p2Cust = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == player2Id);
                    bool p2IsMaster = p2Cust != null && CustomerCodeUtility.IsMasterCode(p2Cust.Code);
                    bool p2Paid = p2IsMaster || (metaChk.ParticipantFees.TryGetValue(player2Id, out var f2) && f2.IsPaid);
                    if (!p2Paid)
                    {
                        TempData["ErrorMessage"] = "Cơ thủ 2 chưa thanh toán lệ phí — vui lòng thu tiền lệ phí trước khi xếp cặp đấu!";
                        return RedirectToAction(nameof(Index), new { tournamentId });
                    }
                }
            }

            _context.Matches.Add(new Match
            {
                TournamentId = tournamentId,
                BilliardTableId = billiardTableId,
                RoundName = roundName.Trim(),
                Player1Id = player1Id,
                Player2Id = player2Id,
                ScorePlayer1 = 0,
                ScorePlayer2 = 0,
                WinnerId = null,
                MatchTime = matchTime == default ? DateTime.Now.AddHours(1) : matchTime,
                Status = "Chưa đấu"
            });
            await _context.SaveChangesAsync();
            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TOURNAMENT_UPDATED", title = roundName });
            TempData["SuccessMessage"] = $"Đã tạo cặp đấu [{roundName}] (0 - 0).";
            return RedirectToAction(nameof(Index), new { tournamentId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AutoDrawBracket(int tournamentId, string mode = "sync")
        {
            var tour = await _context.Tournaments.FindAsync(tournamentId);
            if (tour == null) return RedirectToAction(nameof(Index));
            if (string.Equals(tour.Status, "Đã kết thúc", StringComparison.OrdinalIgnoreCase))
            {
                TempData["ErrorMessage"] = "Giải đấu đã kết thúc, không thể xếp cặp thêm!";
                return RedirectToAction(nameof(Index), new { tournamentId });
            }

            string cleanMode = (mode ?? "sync").Trim().ToLowerInvariant();
            if (cleanMode == "random" || cleanMode == "code")
            {
                var fastRes = await TournamentUtility.ExecuteFastRandomDrawAsync(_context, tour, shuffle: cleanMode == "random");
                await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TOURNAMENT_UPDATED", title = "Xếp cặp giải đấu nhanh" });
                TempData[fastRes.Ok ? "SuccessMessage" : "ErrorMessage"] = fastRes.Message;
                return RedirectToAction(nameof(Index), new { tournamentId });
            }

            var parts = await _context.TournamentParticipants
                .Where(p => p.TournamentId == tournamentId)
                .OrderBy(p => p.SeedNumber ?? 999)
                .ThenBy(p => p.Id)
                .ToListAsync();

            if (!parts.Any())
            {
                TempData["ErrorMessage"] = "Chưa có cơ thủ nào ghi danh để xếp cặp.";
                return RedirectToAction(nameof(Index), new { tournamentId });
            }

            var meta = TournamentUtility.GetMeta(_context, tournamentId);
            int newlyPaired = 0;
            int skippedUnpaid = 0;
            bool hasKnockout = !string.Equals(meta.TournamentKind, "MasterSoloChallenge", StringComparison.OrdinalIgnoreCase)
                && await _context.Matches.AnyAsync(m =>
                    m.TournamentId == tournamentId
                    && (m.RoundName.StartsWith("Vòng 1/8")
                        || m.RoundName.StartsWith("Tứ Kết")
                        || m.RoundName.Contains("Bán Kết")
                        || m.RoundName.StartsWith("Chung Kết")));

            if (!hasKnockout)
            {
                foreach (var p in parts)
                {
                    bool isPaid = tour.EntryFee <= 0 || (meta.ParticipantFees.TryGetValue(p.CustomerId, out var fee) && fee.IsPaid);
                    if (!isPaid)
                    {
                        skippedUnpaid++;
                        continue;
                    }

                    bool hasMatch = await _context.Matches.AnyAsync(m =>
                        m.TournamentId == tournamentId
                        && (m.Player1Id == p.CustomerId || m.Player2Id == p.CustomerId));
                    if (!hasMatch)
                    {
                        await TournamentUtility.AssignPlayerOnRegisterAsync(_context, tour, p.CustomerId);
                        newlyPaired++;
                    }
                }
            }

            string? advanceMsg = await TournamentUtility.TryAutoAdvanceBracketAsync(_context, tour, _httpClientFactory, _configuration);
            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TOURNAMENT_UPDATED", title = "Đồng bộ nhánh đấu" });

            string unpaidNote = skippedUnpaid > 0
                ? $" (Đã bỏ qua {skippedUnpaid} cơ thủ chưa đóng lệ phí — chỉ xếp cặp sau khi thanh toán.)"
                : "";

            TempData["SuccessMessage"] = !string.IsNullOrWhiteSpace(advanceMsg)
                ? advanceMsg + unpaidNote
                : newlyPaired > 0
                    ? $"Đã xếp lịch cho {newlyPaired} cơ thủ đã thanh toán còn thiếu.{unpaidNote}"
                    : $"Toàn bộ cơ thủ đã thanh toán đều đã có lịch đấu hợp lệ.{unpaidNote}";

            return RedirectToAction(nameof(Index), new { tournamentId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AnalyzeTournamentAi(int tournamentId, string scope = "auto")
        {
            var tour = await _context.Tournaments.FindAsync(tournamentId);
            if (tour == null)
            {
                return Json(new { ok = false, message = "Không tìm thấy giải đấu." });
            }
            if (string.Equals(tour.Status, "Đã kết thúc", StringComparison.OrdinalIgnoreCase))
            {
                return Json(new { ok = false, message = "Giải đấu đã kết thúc." });
            }

            var plan = await TournamentAiService.BuildDrawPlanAsync(
                _context,
                tour,
                _httpClientFactory,
                _configuration,
                scope: string.IsNullOrWhiteSpace(scope) ? "auto" : scope,
                allowLlmRefine: true);

            if (!string.IsNullOrWhiteSpace(plan.BlockingError))
            {
                return Json(new { ok = false, message = plan.BlockingError });
            }

            // Lưu bản nháp phân tích vào AiStates để Áp dụng nhanh không cần gọi lại LLM
            var oldDrafts = await _context.AiStates
                .Where(s => s.AiSessionId == null && s.StateKey.StartsWith($"TOURNAMENT_AI_DRAFT_{tournamentId}_"))
                .ToListAsync();
            if (oldDrafts.Any()) _context.AiStates.RemoveRange(oldDrafts);

            string draftToken = Guid.NewGuid().ToString("N")[..10];
            _context.AiStates.Add(new AiState
            {
                AiSessionId = null,
                StateKey = $"TOURNAMENT_AI_DRAFT_{tournamentId}_{draftToken}",
                StateValue = JsonSerializer.Serialize(plan, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                UpdatedAt = DateTime.Now
            });
            await _context.SaveChangesAsync();

            return Json(new
            {
                ok = true,
                draftToken,
                scope = plan.Scope,
                stageLabel = plan.StageLabel,
                engineUsed = plan.EngineUsed,
                overviewSummary = plan.OverviewSummary,
                replacesUnplayedQualifying = plan.ReplacesUnplayedQualifying,
                isFinalOnlyWinPrediction = plan.IsFinalOnlyWinPrediction,
                eligiblePlayerCount = plan.EligiblePlayerCount,
                skippedUnpaidCount = plan.SkippedUnpaidCount,
                matches = plan.ProposedMatches.Select(pm => new
                {
                    idx = pm.TempIndex,
                    roundName = pm.RoundName,
                    formatBo = pm.FormatBo,
                    isByeMatch = pm.IsByeMatch,
                    p1Name = pm.Player1.FullName,
                    p1Code = pm.Player1.CustomerCode,
                    p1Form = pm.Player1.FormTag,
                    p1Power = pm.Player1.EffectivePower,
                    p1WinRate = pm.Player1WinRate,
                    p2Name = pm.IsByeMatch ? "— (Đặc cách vào vòng sau)" : (pm.Player2?.FullName ?? ""),
                    p2Code = pm.Player2?.CustomerCode ?? "",
                    p2Form = pm.Player2?.FormTag ?? "",
                    p2Power = pm.Player2?.EffectivePower ?? 0,
                    p2WinRate = pm.Player2WinRate,
                    aiReasoning = pm.AiReasoning
                })
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ApplyAiTournamentDraw(int tournamentId, string? draftToken = null, string scope = "auto")
        {
            var tour = await _context.Tournaments.FindAsync(tournamentId);
            if (tour == null) return RedirectToAction(nameof(Index));
            bool isAjax = string.Equals(Request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.OrdinalIgnoreCase);

            if (string.Equals(tour.Status, "Đã kết thúc", StringComparison.OrdinalIgnoreCase))
            {
                string err = "Giải đấu đã kết thúc, không thể cập nhật nhánh đấu!";
                if (isAjax) return Json(new { ok = false, message = err });
                TempData["ErrorMessage"] = err;
                return RedirectToAction(nameof(Index), new { tournamentId });
            }

            TournamentAiDrawPlan? plan = null;
            if (!string.IsNullOrWhiteSpace(draftToken))
            {
                string key = $"TOURNAMENT_AI_DRAFT_{tournamentId}_{draftToken.Trim()}";
                var draftRow = await _context.AiStates.FirstOrDefaultAsync(s => s.AiSessionId == null && s.StateKey == key);
                if (draftRow != null && !string.IsNullOrWhiteSpace(draftRow.StateValue))
                {
                    try
                    {
                        plan = JsonSerializer.Deserialize<TournamentAiDrawPlan>(draftRow.StateValue, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                    }
                    catch { plan = null; }
                    _context.AiStates.Remove(draftRow);
                    await _context.SaveChangesAsync();
                }
            }

            if (plan == null || plan.TournamentId != tournamentId)
            {
                plan = await TournamentAiService.BuildDrawPlanAsync(
                    _context,
                    tour,
                    _httpClientFactory,
                    _configuration,
                    scope: string.IsNullOrWhiteSpace(scope) ? "auto" : scope,
                    allowLlmRefine: true);
            }

            if (!string.IsNullOrWhiteSpace(plan.BlockingError))
            {
                if (isAjax) return Json(new { ok = false, message = plan.BlockingError });
                TempData["ErrorMessage"] = plan.BlockingError;
                return RedirectToAction(nameof(Index), new { tournamentId });
            }

            string msg = await TournamentAiService.ApplyPlanAsync(_context, tour, plan);
            _context.ActivityLogs.Add(new ActivityLog
            {
                UserId = GetCurrentUserId(),
                Action = "AI_TOURNAMENT_DRAW",
                Description = ValidationUtility.Truncate($"[{tour.TournamentName}] {msg}", 250),
                CreatedAt = DateTime.Now
            });
            await _context.SaveChangesAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TOURNAMENT_UPDATED", title = $"AI Xếp cặp {tour.TournamentName}" });
            TempData["SuccessMessage"] = msg;

            if (isAjax)
            {
                return Json(new { ok = true, message = msg, redirectUrl = Url.Action(nameof(Index), new { tournamentId }) });
            }
            return RedirectToAction(nameof(Index), new { tournamentId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateMatchScore(
            int matchId,
            int scorePlayer1,
            int scorePlayer2,
            string status = "Đang đấu",
            bool byeWin = false)
        {
            var match = await _context.Matches.FindAsync(matchId);
            if (match == null) return RedirectToAction(nameof(Index));

            var tour = await _context.Tournaments.FindAsync(match.TournamentId);
            if (tour == null) return RedirectToAction(nameof(Index));

            if (!TournamentUtility.CanScoreTournament(tour.Status))
            {
                TempData["ErrorMessage"] = $"Giải đang ở trạng thái [{tour.Status}] — chỉ được cập nhật tỷ số khi giải chuyển sang trạng thái [Đang thi đấu]!";
                return RedirectToAction(nameof(Index), new { tournamentId = match.TournamentId });
            }

            var meta = TournamentUtility.GetMeta(_context, tour.Id);
            var (boLabel, winsReq, _) = TournamentUtility.GetMatchFormat(meta.TournamentKind, match.RoundName);

            if (byeWin && match.Player2Id <= 0)
            {
                match.ScorePlayer1 = winsReq;
                match.ScorePlayer2 = 0;
                match.Status = "Đã kết thúc";
                match.WinnerId = match.Player1Id;
                if (!match.RoundName.Contains("BYE", StringComparison.OrdinalIgnoreCase))
                {
                    match.RoundName += " (BYE)";
                }
            }
            else
            {
                if (match.Player2Id <= 0 && status == "Đã kết thúc")
                {
                    TempData["ErrorMessage"] = $"Cặp [{match.RoundName}] chưa có Cơ thủ 2! Đợi người mới đăng ký hoặc dùng nút Bye.";
                    return RedirectToAction(nameof(Index), new { tournamentId = match.TournamentId });
                }

                if (scorePlayer1 < 0 || scorePlayer2 < 0 || scorePlayer1 > winsReq || scorePlayer2 > winsReq)
                {
                    TempData["ErrorMessage"] = $"Thể thức {boLabel} (chạm {winsReq} ván): mỗi bên chỉ nhập số ván thắng từ 0 đến {winsReq}.";
                    return RedirectToAction(nameof(Index), new { tournamentId = match.TournamentId });
                }

                if (scorePlayer1 == winsReq && scorePlayer2 == winsReq)
                {
                    TempData["ErrorMessage"] = $"Thể thức {boLabel} không thể cả hai cơ thủ đều chạm {winsReq} ván thắng!";
                    return RedirectToAction(nameof(Index), new { tournamentId = match.TournamentId });
                }

                bool reachedWin = scorePlayer1 == winsReq || scorePlayer2 == winsReq;
                if (status == "Đã kết thúc" && !reachedWin)
                {
                    TempData["ErrorMessage"] = $"Thể thức {boLabel} cần 1 cơ thủ chạm {winsReq} ván thắng trước khi chốt kết thúc trận (hiện {scorePlayer1} - {scorePlayer2}).";
                    return RedirectToAction(nameof(Index), new { tournamentId = match.TournamentId });
                }

                match.ScorePlayer1 = scorePlayer1;
                match.ScorePlayer2 = scorePlayer2;
                match.Status = reachedWin ? "Đã kết thúc" : (scorePlayer1 + scorePlayer2 > 0 && status == "Chưa đấu" ? "Đang đấu" : status);

                match.WinnerId = match.Status == "Đã kết thúc"
                    ? (scorePlayer1 > scorePlayer2 ? match.Player1Id : match.Player2Id)
                    : null;
            }

            await _context.SaveChangesAsync();

            if (byeWin && match.Player2Id <= 0)
            {
                var store = TournamentAiService.GetStore(_context, tour.Id);
                store.MatchInsights[match.Id] = new MatchAiInsight
                {
                    MatchId = match.Id,
                    IsByeMatch = true,
                    RoundStage = match.RoundName,
                    Player1Id = match.Player1Id,
                    Player2Id = 0,
                    Player1WinRate = 100,
                    Player2WinRate = 0,
                    AiReasoning = "Suất lẻ được BTC xác nhận Miễn đấu (BYE) — không chiếm bàn."
                };
                await TournamentAiService.SaveStoreAsync(_context, store);
            }

            string? advanceMsg = null;
            if (match.Status == "Đã kết thúc")
            {
                advanceMsg = await TournamentUtility.TryProcessMatchCompletionAsync(_context, tour, match, _httpClientFactory, _configuration);
            }

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new
            {
                eventType = "TOURNAMENT_UPDATED",
                title = $"{match.RoundName} ({boLabel}): {match.ScorePlayer1}-{match.ScorePlayer2}"
            });

            TempData["SuccessMessage"] = !string.IsNullOrWhiteSpace(advanceMsg)
                ? $"Đã chốt [{match.RoundName}] ({boLabel}: {match.ScorePlayer1} - {match.ScorePlayer2}). {advanceMsg}"
                : $"Đã cập nhật [{match.RoundName}] ({boLabel}): {match.ScorePlayer1} - {match.ScorePlayer2} ({match.Status}).";

            return RedirectToAction(nameof(Index), new { tournamentId = match.TournamentId });
        }
    }
}
