using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Hubs;
using QuanLyQuanBida.Models;
using QuanLyQuanBida.Utilities;
using QuanLyQuanBida.ViewModels;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

// ===================================================================================
// CONTROLLER CỦA WEB VÃNG LAI (DÀNH CHO KHÁCH HÀNG) - ĐỒNG BỘ 100% SQL SERVER & SIGNALR
// - Route chính: / hoặc /Home/Index
// - Hiển thị dữ liệu thật: Bảng giá 2 khung giờ, Tình trạng bàn trống trực tiếp,
//   Khuyến mãi, Thực đơn F&B & Shop phụ kiện (kèm tồn kho), Giải đấu,
//   Đặt bàn Online -> Reservations, Đăng ký giải -> TournamentParticipants,
//   Tra cứu hội viên/điểm/đặt bàn qua SĐT.
// ===================================================================================
namespace QuanLyQuanBida.Controllers
{
    public class HomeController : Controller
    {
        private readonly QuanLyQuanBidaContext _context;
        private readonly IHubContext<BidaHub> _hub;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IConfiguration _configuration;
        private readonly IMemoryCache _cache;

        private const string BookingOwnerCookieName = "bolt_res_ids";
        private const string GuestChatCookieName = "bolt_guest_chat_id";

        public HomeController(
            QuanLyQuanBidaContext context,
            IHubContext<BidaHub> hub,
            IHttpClientFactory httpClientFactory,
            IConfiguration configuration,
            IMemoryCache cache)
        {
            _context = context;
            _hub = hub;
            _httpClientFactory = httpClientFactory;
            _configuration = configuration;
            _cache = cache;
        }

        private void GrantBookingOwnershipCookie(int reservationId)
        {
            var ids = GetOwnedBookingIds();
            if (!ids.Contains(reservationId))
            {
                ids.Add(reservationId);
                if (ids.Count > 20) ids = ids.Skip(ids.Count - 20).ToList();
                Response.Cookies.Append(BookingOwnerCookieName, string.Join(",", ids), new CookieOptions
                {
                    HttpOnly = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = Request.IsHttps,
                    Expires = DateTimeOffset.UtcNow.AddHours(24)
                });
            }
        }

        private List<int> GetOwnedBookingIds()
        {
            if (!Request.Cookies.TryGetValue(BookingOwnerCookieName, out var raw) || string.IsNullOrWhiteSpace(raw))
                return new List<int>();
            return raw.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => int.TryParse(s, out var id) ? id : 0)
                .Where(id => id > 0)
                .Distinct()
                .ToList();
        }

        private bool IsValidWebhookSignature(string payload)
        {
            var secret = _configuration["WebhookSettings:Secret"];
            if (string.IsNullOrWhiteSpace(secret)) return false;
            if (!Request.Headers.TryGetValue("X-Bolt-Webhook-Signature", out var sigHeader)) return false;
            var provided = sigHeader.ToString().Trim();
            if (string.IsNullOrEmpty(provided)) return false;
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
            var expected = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
            return PasswordSecurityUtility.FixedTimeEqualsText(provided.ToLowerInvariant(), expected);
        }

        private bool IsAuthorizedBookingAccess(int reservationId, string signaturePayload)
        {
            if (User.IsInRole("Admin") || User.IsInRole("Manager") || User.IsInRole("Cashier"))
                return true;
            if (IsValidWebhookSignature(signaturePayload))
                return true;
            return GetOwnedBookingIds().Contains(reservationId);
        }

        private bool IsWebhookAllowedForDemoOrSigned(string signaturePayload)
        {
            if (User.IsInRole("Admin") || User.IsInRole("Manager") || User.IsInRole("Cashier"))
                return true;
            if (IsValidWebhookSignature(signaturePayload))
                return true;
            bool requireHmac = _configuration.GetValue<bool>("WebhookSettings:RequireHmac");
            return !requireHmac;
        }

        [AllowAnonymous]
        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> Index(int? tournamentId = null)
        {
            await TournamentUtility.EnsureTournamentCleanStartAsync(_context);
            await BidaPricingUtility.SyncTableStatusesAsync(_context);
            var settings = BidaPricingUtility.GetSettings(_context);
            var tables = DropdownSortUtility.SortTablesSmart(
                await _context.BilliardTables.AsNoTracking().ToListAsync(),
                prioritizeAvailable: true);
            var tableTypes = await _context.TableTypes.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
            var slots = await _context.TimeSlotPrices.AsNoTracking().OrderBy(s => s.TableTypeId).ThenBy(s => s.Id).ToListAsync();
            var categories = await _context.Categories.AsNoTracking().OrderBy(c => c.Id).ToListAsync();
            var items = await _context.ServiceItems.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.CategoryId).ThenBy(s => s.Id).ToListAsync();
            var inventories = await _context.Inventories.AsNoTracking().ToListAsync();
            var today = DateTime.Today;
            var activePromos = await _context.Promotions.AsNoTracking()
                .Where(p => p.EndDate >= today)
                .OrderByDescending(p => p.DiscountPercent)
                .ThenByDescending(p => p.DiscountAmount)
                .ToListAsync();

            var tournamentsRaw = await _context.Tournaments.AsNoTracking().ToListAsync();
            var tournaments = tournamentsRaw
                .OrderBy(t => TournamentUtility.GetWebStatusSortOrder(t.Status))
                .ThenBy(t => t.Id)
                .ToList();
            var featuredTour = (tournamentId.HasValue ? tournaments.FirstOrDefault(t => t.Id == tournamentId.Value) : null)
                ?? tournaments.FirstOrDefault();

            var invByItem = inventories.GroupBy(i => i.ServiceItemId)
                .ToDictionary(g => g.Key, g => new { Qty = g.Sum(x => x.StockQuantity), Reorder = g.First().ReorderLevel });
            var catDict = categories.ToDictionary(c => c.Id, c => c);

            // Chỉ đưa lên bảng giá 3 loại bàn có bàn đang vận hành (hoặc tất cả loại có khung giờ)
            var activeTableTypeIds = tables.Select(t => t.TableTypeId).ToHashSet();
            var displayTypes = tableTypes.Where(t => activeTableTypeIds.Contains(t.Id)).ToList();
            if (!displayTypes.Any()) displayTypes = tableTypes.Take(3).ToList();

            var pricingCards = displayTypes.Select((tt, idx) =>
            {
                var tSlots = slots.Where(s => s.TableTypeId == tt.Id).ToList();
                var s1 = tSlots.Count >= 1 ? tSlots[0] : null;
                var s2 = tSlots.Count >= 2 ? tSlots[1] : s1;
                var extraSlots = tSlots.Count > 2
                    ? tSlots.Skip(2).Select(s => $"{s.SlotStartTime:hh\\:mm} - {s.SlotEndTime:hh\\:mm}: {s.SlotPrice:N0}đ/h").ToList()
                    : new List<string>();
                var typeTables = tables.Where(t => t.TableTypeId == tt.Id).ToList();

                return new HomePricingCardViewModel
                {
                    TableTypeId = tt.Id,
                    Name = tt.Name,
                    DayPrice = s1?.SlotPrice ?? tt.BasePrice,
                    NightPrice = s2?.SlotPrice ?? s1?.SlotPrice ?? tt.BasePrice,
                    DaySlotText = s1 != null ? $"{s1.SlotStartTime:hh\\:mm} - {s1.SlotEndTime:hh\\:mm}" : "Giá chuẩn 24/24",
                    NightSlotText = tSlots.Count >= 2 ? $"{s2!.SlotStartTime:hh\\:mm} - {s2.SlotEndTime:hh\\:mm}" : "Đồng giá mọi giờ",
                    TotalTables = typeTables.Count,
                    AvailableTables = typeTables.Count(t => t.Status == "Trống"),
                    IsFeatured = idx == 1,
                    SlotCount = tSlots.Count,
                    ExtraSlots = extraSlots
                };
            }).ToList();

            var menuViewItems = items.Select(s =>
            {
                var cat = catDict.TryGetValue(s.CategoryId, out var c) ? c : null;
                var stock = invByItem.TryGetValue(s.Id, out var inv) ? inv.Qty : 0;
                var reorder = invByItem.TryGetValue(s.Id, out var inv2) ? inv2.Reorder : 10;
                return new HomeMenuItemViewModel
                {
                    Id = s.Id,
                    Code = s.Code,
                    Name = s.Name,
                    CategoryCode = cat?.Code ?? "OTHER",
                    CategoryName = cat?.Name ?? "Dịch vụ",
                    Unit = s.Unit,
                    UnitPrice = s.UnitPrice,
                    Image = s.Image,
                    StockQuantity = stock,
                    ReorderLevel = reorder
                };
            }).ToList();

            var fnbItems = menuViewItems.Where(m => !m.CategoryCode.Equals("ACCESSORIES", StringComparison.OrdinalIgnoreCase)).ToList();
            var shopItems = menuViewItems.Where(m => m.CategoryCode.Equals("ACCESSORIES", StringComparison.OrdinalIgnoreCase)).ToList();

            var tourMetas = TournamentUtility.GetAllMetas(_context, tournaments.Select(t => t.Id));
            var countByTour = await _context.TournamentParticipants.AsNoTracking()
                .GroupBy(p => p.TournamentId)
                .Select(g => new { g.Key, Cnt = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Cnt);

            var tournamentOptions = tournaments
                .Select(t =>
                {
                    var mt = tourMetas.TryGetValue(t.Id, out var m) ? m : new TournamentMetaModel();
                    return new HomeTournamentOptionViewModel
                    {
                        Id = t.Id,
                        TournamentName = t.TournamentName,
                        EntryFee = t.EntryFee,
                        TotalPrize = t.TotalPrize,
                        Status = t.Status,
                        StartDate = t.StartDate,
                        EndDate = t.EndDate,
                        ParticipantCount = countByTour.TryGetValue(t.Id, out var pc) ? pc : 0,
                        MaxParticipants = mt.MaxParticipants,
                        FormatNote = mt.FormatNote,
                        TournamentKind = mt.TournamentKind
                    };
                }).ToList();

            int participantCount = 0;
            int featuredMaxP = 40;
            string featuredKind = "StandardBracket";
            string featuredFormatNote = "";
            var recentMatches = new List<HomeMatchPreviewViewModel>();
            if (featuredTour != null)
            {
                participantCount = countByTour.TryGetValue(featuredTour.Id, out var fc) ? fc : 0;
                if (tourMetas.TryGetValue(featuredTour.Id, out var fm))
                {
                    featuredMaxP = fm.MaxParticipants;
                    featuredKind = fm.TournamentKind;
                    featuredFormatNote = fm.FormatNote;
                }

                var matches = await _context.Matches.AsNoTracking()
                    .Where(m => m.TournamentId == featuredTour.Id)
                    .ToListAsync();

                var custDict = await _context.Customers.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.FullName);
                var tblDict = tables.ToDictionary(t => t.Id, t => t.Name);
                recentMatches = BuildHomeMatchPreviews(featuredTour.Id, featuredKind, matches, custDict, tblDict);
            }

            var vm = new HomePageViewModel
            {
                Settings = settings,
                TotalTables = tables.Count,
                AvailableTables = tables.Count(t => t.Status == "Trống"),
                PlayingTables = tables.Count(t => t.Status == "Đang chơi"),
                TotalCustomers = (await _context.Customers.AsNoTracking().ToListAsync()).Count(DropdownSortUtility.IsOfficialMember),
                ActiveMenuCount = items.Count,
                PricingCards = pricingCards,
                TableTypes = displayTypes,
                AvailableTableList = tables.Where(t => t.Status == "Trống").OrderBy(t => DropdownSortUtility.NaturalSortKey(t.Code)).ToList(),
                ActivePromotions = activePromos,
                FnbItems = fnbItems,
                ShopItems = shopItems,
                FeaturedTournament = featuredTour,
                OpenTournaments = tournaments,
                TournamentOptions = tournamentOptions,
                FeaturedParticipantCount = participantCount,
                FeaturedMaxParticipants = featuredMaxP,
                FeaturedTournamentKind = featuredKind,
                FeaturedFormatNote = featuredFormatNote,
                FeaturedRulesHtml = featuredTour != null
                    ? TournamentUtility.GetRulesHtml(_context, featuredTour.Id, featuredKind, featuredTour.TournamentName, featuredMaxP)
                    : "",
                RecentTournamentMatches = recentMatches,
                DepositVietQrUrl = BidaPricingUtility.BuildVietQrImageUrl(settings, 50000m, "COC BAN BOLT")
            };

            return View(vm);
        }

        private bool IsAjaxRequest()
            => string.Equals(Request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.OrdinalIgnoreCase);

        private List<HomeMatchPreviewViewModel> BuildHomeMatchPreviews(
            int tournamentId,
            string tournamentKind,
            List<Models.Match> matches,
            Dictionary<int, string> custDict,
            Dictionary<int, string> tblDict)
        {
            int RoundWeight(string rn) =>
                rn.StartsWith("Chung Kết", StringComparison.OrdinalIgnoreCase) ? 5 :
                rn.Contains("Bán Kết", StringComparison.OrdinalIgnoreCase) ? 4 :
                rn.StartsWith("Tứ Kết", StringComparison.OrdinalIgnoreCase) ? 3 :
                rn.StartsWith("Vòng 1/8", StringComparison.OrdinalIgnoreCase) ? 2 : 1;

            var aiStore = TournamentAiService.GetStore(_context, tournamentId);

            return matches
                .OrderByDescending(m => m.Status == "Đang đấu")
                .ThenByDescending(m => RoundWeight(m.RoundName))
                .ThenBy(m => m.Id)
                .Take(30)
                .Select(m =>
                {
                    aiStore.MatchInsights.TryGetValue(m.Id, out var insight);
                    bool isBye = (insight?.IsByeMatch ?? false) || (m.Player2Id <= 0 && m.Status == "Đã kết thúc");

                    return new HomeMatchPreviewViewModel
                    {
                        RoundName = m.RoundName,
                        FormatBo = TournamentUtility.GetMatchFormat(tournamentKind, m.RoundName).BoLabel,
                        TableName = isBye
                            ? "Không cần bàn"
                            : (tblDict.TryGetValue(m.BilliardTableId, out var tn) ? tn : $"Bàn #{m.BilliardTableId}"),
                        Player1Name = custDict.TryGetValue(m.Player1Id, out var p1) ? p1 : $"Cơ thủ #{m.Player1Id}",
                        Player2Name = isBye
                            ? "— (Đặc cách vào vòng sau)"
                            : (m.Player2Id <= 0
                                ? "Chờ đối thủ (Trống)"
                                : (custDict.TryGetValue(m.Player2Id, out var p2) ? p2 : $"Cơ thủ #{m.Player2Id}")),
                        Score1 = m.ScorePlayer1 ?? 0,
                        Score2 = m.ScorePlayer2 ?? 0,
                        Status = isBye ? "Đã qua vòng" : (m.Player2Id <= 0 && m.Status == "Chưa đấu" ? "Đợi ghép cặp" : m.Status),
                        MatchTime = m.MatchTime,
                        IsByeMatch = isBye,
                        Player1WinRate = insight?.Player1WinRate,
                        Player2WinRate = insight?.Player2WinRate,
                        AiReasoning = insight?.AiReasoning ?? ""
                    };
                }).ToList();
        }

        [AllowAnonymous]
        [HttpGet]
        public async Task<IActionResult> GetTournamentDetails(int id)
        {
            var tour = await _context.Tournaments.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id);
            if (tour == null) return Json(new { ok = false });

            var meta = TournamentUtility.GetMeta(_context, tour.Id);
            int pCount = await _context.TournamentParticipants.AsNoTracking().CountAsync(p => p.TournamentId == tour.Id);
            var custDict = await _context.Customers.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.FullName);
            var tblDict = await _context.BilliardTables.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name);

            var rawMatches = await _context.Matches.AsNoTracking()
                .Where(m => m.TournamentId == tour.Id)
                .ToListAsync();

            var matches = BuildHomeMatchPreviews(tour.Id, meta.TournamentKind, rawMatches, custDict, tblDict)
                .Select(m => new
                {
                    roundName = m.RoundName,
                    formatBo = m.FormatBo,
                    tableName = m.TableName,
                    player1Name = m.Player1Name,
                    player2Name = m.Player2Name,
                    score1 = m.Score1,
                    score2 = m.Score2,
                    status = m.Status,
                    isByeMatch = m.IsByeMatch,
                    player1WinRate = m.Player1WinRate,
                    player2WinRate = m.Player2WinRate,
                    aiReasoning = m.AiReasoning
                }).ToList();

            return Json(new
            {
                ok = true,
                tournament = new
                {
                    id = tour.Id,
                    name = tour.TournamentName,
                    totalPrize = tour.TotalPrize,
                    entryFee = tour.EntryFee,
                    status = tour.Status,
                    startDate = tour.StartDate.ToString("dd/MM"),
                    endDate = tour.EndDate.ToString("dd/MM/yyyy"),
                    participantCount = pCount,
                    maxParticipants = meta.MaxParticipants,
                    formatNote = meta.FormatNote,
                    rulesHtml = TournamentUtility.GetRulesHtml(_context, tour.Id, meta.TournamentKind, tour.TournamentName, meta.MaxParticipants),
                    tournamentKind = meta.TournamentKind,
                    isFull = pCount >= meta.MaxParticipants,
                    isOpenForRegistration = string.Equals(tour.Status, "Đang mở đăng ký", StringComparison.OrdinalIgnoreCase) && pCount < meta.MaxParticipants
                },
                matches
            });
        }

        // =========================================================================
        // POST: /Home/BookTable — Đặt bàn trực tuyến (Kiểm tra khung cao điểm & kiểm soát cọc thật)
        // =========================================================================
        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> BookTable(
            string fullName,
            string phoneNumber,
            int tableTypeId,
            int? billiardTableId,
            int guestCount,
            DateTime bookDate,
            string bookTime,
            string? notes)
        {
            IActionResult RespondError(string msg)
            {
                if (IsAjaxRequest())
                    return Json(new { ok = false, title = "Không Thể Đặt Bàn", message = msg });
                TempData["HomeError"] = msg;
                return Redirect("/Home/Index#booking");
            }

            var cleanName = ValidationUtility.CleanText(fullName);
            var cleanPhone = ValidationUtility.NormalizePhone(phoneNumber);

            if (string.IsNullOrWhiteSpace(cleanName) || !ValidationUtility.IsValidPhone(cleanPhone))
                return RespondError("Vui lòng nhập họ tên và số điện thoại Việt Nam hợp lệ (10-11 số, bắt đầu bằng 0).");

            if (!TimeSpan.TryParse(bookTime, out var tsArrival))
                return RespondError("Giờ đến dự kiến không hợp lệ.");

            var arrivalTime = bookDate.Date.Add(tsArrival);
            if (arrivalTime < DateTime.Now.AddMinutes(-30))
                return RespondError("Thời gian đặt bàn không thể ở trong quá khứ.");

            await ReservationLedgerUtility.ProcessOverdueReservationsAsync(_context);

            guestCount = Math.Clamp(guestCount, 1, 20);
            var customer = await GetOrCreateCustomerByPhoneAsync(cleanName, cleanPhone);

            BilliardTable? selectedTable = null;
            var windowStart = arrivalTime.AddHours(-2);
            var windowEnd = arrivalTime.AddHours(2);

            var busyReservedTableIds = await _context.Reservations.AsNoTracking()
                .Where(r => (r.Status == "Chờ xác nhận" || r.Status == "Đã xác nhận" || r.Status == "Đã đặt cọc")
                            && r.ArrivalTime >= windowStart && r.ArrivalTime <= windowEnd)
                .Select(r => r.BilliardTableId)
                .ToListAsync();

            if (billiardTableId.HasValue && billiardTableId.Value > 0)
            {
                selectedTable = await _context.BilliardTables.FindAsync(billiardTableId.Value);
                if (selectedTable != null && (selectedTable.Status == "Bảo trì" || busyReservedTableIds.Contains(selectedTable.Id)))
                    return RespondError($"Rất tiếc, {selectedTable.Name} đang bảo trì hoặc đã có lịch đặt trong khung giờ {arrivalTime:HH:mm dd/MM}. Vui lòng chọn bàn khác!");
            }

            if (selectedTable == null)
            {
                var candidates = await _context.BilliardTables
                    .Where(t => (tableTypeId <= 0 || t.TableTypeId == tableTypeId) && t.Status != "Bảo trì")
                    .OrderBy(t => t.Status == "Trống" ? 0 : 1)
                    .ThenBy(t => t.Code)
                    .ToListAsync();

                selectedTable = candidates.FirstOrDefault(t => !busyReservedTableIds.Contains(t.Id));
            }

            if (selectedTable == null)
                return RespondError("Hiện tại CLB chưa còn bàn phù hợp trong khung giờ này. Vui lòng liên hệ hotline để được hỗ trợ xếp bàn!");

            bool isPeakMandatory = ReservationLedgerUtility.IsPeakDepositRequired(arrivalTime);
            string peakReason = ReservationLedgerUtility.GetPeakReasonLabel(arrivalTime);

            // Tuyệt đối không ghi nhận "Đã đặt cọc" khi chưa có giao dịch chuyển khoản thật!
            var reservation = new Reservation
            {
                CustomerId = customer.Id,
                BilliardTableId = selectedTable.Id,
                ArrivalTime = arrivalTime,
                GuestCount = guestCount,
                Deposit = 0m,
                Status = "Chờ cọc"
            };
            _context.Reservations.Add(reservation);
            await _context.SaveChangesAsync();

            await ReservationLedgerUtility.UpsertMetaAsync(_context, new ReservationMetaItem
            {
                ReservationId = reservation.Id,
                CreatedAt = DateTime.Now,
                DepositRequired = isPeakMandatory,
                RequiredDepositAmount = ReservationLedgerUtility.StandardDepositAmount,
                DepositVerified = false,
                VerifiedDepositAmount = 0m,
                DepositMethod = "",
                DepositTxnCode = "",
                BookingSource = "Web Khách",
                Notes = ValidationUtility.Truncate(notes, 200)
            });

            var adminUserId = await _context.Users.OrderBy(u => u.Id).Select(u => u.Id).FirstOrDefaultAsync();
            if (adminUserId > 0)
            {
                _context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = adminUserId,
                    Action = "WEB_BOOKING",
                    TableName = "Reservations",
                    RecordId = reservation.Id,
                    Description = ValidationUtility.Truncate($"Web Khách tạo đơn #{reservation.Id} ({customer.FullName} - {customer.PhoneNumber}) {selectedTable.Name} lúc {arrivalTime:HH:mm dd/MM} | Chưa có tiền cọc vào", 250),
                    IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1",
                    CreatedAt = DateTime.Now
                });
                await _context.SaveChangesAsync();
            }

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new
            {
                eventType = "NEW_RESERVATION",
                title = "Khách đặt bàn Web (Chưa nhận cọc)",
                message = $"{customer.FullName} ({customer.PhoneNumber}) vừa gửi yêu cầu {selectedTable.Name} lúc {arrivalTime:HH:mm dd/MM}. Trạng thái tiền cọc: CHƯA CHUYỂN KHOẢN ({peakReason}).",
                targetUrl = "/Pos"
            });

            var settings = BidaPricingUtility.GetSettings(_context);
            string transferContent = $"COC BIDA{reservation.Id}";
            string qrUrl = BidaPricingUtility.BuildVietQrImageUrl(settings, ReservationLedgerUtility.StandardDepositAmount, transferContent);

            GrantBookingOwnershipCookie(reservation.Id);

            if (IsAjaxRequest())
            {
                return Json(new
                {
                    ok = true,
                    reservationId = reservation.Id,
                    bookingCode = $"BIDA{reservation.Id}",
                    customerName = customer.FullName,
                    phoneNumber = customer.PhoneNumber,
                    tableName = $"{selectedTable.Code} • {selectedTable.Name}",
                    arrivalDisplay = arrivalTime.ToString("HH:mm dd/MM/yyyy"),
                    guestCount,
                    isPeakMandatory,
                    peakReason,
                    depositAmount = (long)ReservationLedgerUtility.StandardDepositAmount,
                    qrUrl,
                    bankName = settings.BankName,
                    accountNumber = settings.AccountNumber,
                    accountName = settings.AccountName,
                    transferContent,
                    depositVerified = false,
                    depositStatusText = "Chưa phát hiện tiền cọc vào tài khoản",
                    title = "Xác Nhận Quy Định & Đặt Bàn",
                    message = $"Đơn #{reservation.Id} tại {selectedTable.Name} lúc {arrivalTime:HH:mm dd/MM/yyyy} đã được tạo."
                });
            }

            TempData["HomeSuccess"] = $"Đã tạo yêu cầu giữ chỗ #{reservation.Id} tại {selectedTable.Name} lúc {arrivalTime:HH:mm dd/MM/yyyy}.";
            return Redirect("/Home/Index#booking");
        }

        [HttpPost("/Booking/ConfirmDepositWebhook")]
        [HttpPost("/Home/ConfirmDepositWebhook")]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmDepositWebhook(int reservationId, string? txnRef = null)
        {
            if (!IsAuthorizedBookingAccess(reservationId, $"deposit:{reservationId}:{txnRef ?? ""}") ||
                !IsWebhookAllowedForDemoOrSigned($"deposit:{reservationId}:{txnRef ?? ""}"))
                return StatusCode(403, new { ok = false, message = "Không có quyền xác nhận giao dịch cho đơn đặt bàn này." });

            var res = await _context.Reservations.FindAsync(reservationId);
            if (res == null)
                return Json(new { ok = false, message = "Không tìm thấy phiếu đặt bàn." });

            int adminUserId = await _context.Users.OrderBy(u => u.Id).Select(u => u.Id).FirstOrDefaultAsync();
            var outcome = await ReservationLedgerUtility.VerifyAndRecordDepositAsync(
                _context,
                reservationId,
                ReservationLedgerUtility.StandardDepositAmount,
                "VietQR Online",
                "Webhook VietQR",
                adminUserId,
                txnRef,
                addShiftCashInIfCash: false);

            if (!outcome.ok)
                return Json(new { ok = false, message = outcome.msg });

            var cust = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == res.CustomerId);
            var tbl = await _context.BilliardTables.AsNoTracking().FirstOrDefaultAsync(t => t.Id == res.BilliardTableId);

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new
            {
                eventType = "RESERVATION_DEPOSITED",
                title = "ĐÃ NHẬN CỌC 50.000đ (VietQR)!",
                message = $"{cust?.FullName} ({cust?.PhoneNumber}) đã chuyển khoản cọc THẬT 50.000đ (Mã GD: {outcome.meta?.DepositTxnCode}) cho {tbl?.Name} lúc {res.ArrivalTime:HH:mm dd/MM}. Bàn đã khóa giữ chỗ 20 phút.",
                targetUrl = "/Pos"
            });

            return Json(new
            {
                ok = true,
                reservationId = res.Id,
                depositVerified = true,
                txnCode = outcome.meta?.DepositTxnCode ?? "",
                depositAmount = (long)(outcome.meta?.VerifiedDepositAmount ?? ReservationLedgerUtility.StandardDepositAmount),
                title = "Đã Nhận Cọc Thành Công!",
                message = $"Hệ thống đã xác nhận giao dịch {outcome.meta?.DepositTxnCode} (+50.000đ). {tbl?.Name} đã được khóa giữ chỗ lúc {res.ArrivalTime:HH:mm dd/MM/yyyy} (giữ tối đa 20 phút)!"
            });
        }

        [HttpPost("/Home/FinalizeUnpaidBooking")]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> FinalizeUnpaidBooking(int reservationId)
        {
            if (!IsAuthorizedBookingAccess(reservationId, $"finalize:{reservationId}"))
                return StatusCode(403, new { ok = false, message = "Không có quyền xác nhận đơn đặt bàn này." });

            var res = await _context.Reservations.FindAsync(reservationId);
            if (res == null)
                return Json(new { ok = false, message = "Không tìm thấy phiếu đặt bàn." });

            if (ReservationLedgerUtility.IsPeakDepositRequired(res.ArrivalTime))
                return Json(new { ok = false, message = $"Lịch lúc {res.ArrivalTime:HH:mm dd/MM} thuộc {ReservationLedgerUtility.GetPeakReasonLabel(res.ArrivalTime)}, bắt buộc thanh toán cọc 50.000đ mới được giữ bàn!" });

            var meta = await ReservationLedgerUtility.GetMetaAsync(_context, res.Id);
            if (meta != null && meta.DepositVerified)
                return Json(new { ok = true, title = "Đặt bàn đã xác nhận", message = $"Đơn #{res.Id} đã được xác nhận cọc trước đó." });

            res.Deposit = 0m;
            res.Status = "Chờ xác nhận";
            var tbl = await _context.BilliardTables.FindAsync(res.BilliardTableId);
            if (tbl != null && tbl.Status == "Trống" && res.ArrivalTime <= DateTime.Now.AddHours(24))
            {
                tbl.Status = "Đã đặt trước";
            }

            var cust = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == res.CustomerId);
            await _context.SaveChangesAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new
            {
                eventType = "NEW_RESERVATION",
                title = "Đặt bàn Online mới (CHƯA CỌC)",
                message = $"{cust?.FullName} ({cust?.PhoneNumber}) đặt {tbl?.Name} lúc {res.ArrivalTime:HH:mm dd/MM} — Trạng thái: CHƯA ĐẶT CỌC (Chỉ giữ tối đa 15 phút).",
                targetUrl = "/Pos"
            });

            return Json(new
            {
                ok = true,
                depositVerified = false,
                title = "Đã Xác Nhận Giữ Chỗ (Chưa Cọc)",
                message = $"Đã xác nhận giữ chỗ #{res.Id} tại {tbl?.Name} lúc {res.ArrivalTime:HH:mm dd/MM/yyyy}. Lưu ý: đơn chưa cọc chỉ được giữ tối đa 15 phút sau giờ hẹn!"
            });
        }

        [HttpGet("/Home/CheckDepositStatus")]
        [AllowAnonymous]
        public async Task<IActionResult> CheckDepositStatus(int reservationId)
        {
            if (!IsAuthorizedBookingAccess(reservationId, $"check:{reservationId}"))
                return StatusCode(403, new { ok = false, verified = false, message = "Không có quyền tra cứu trạng thái cọc đơn đặt bàn này." });

            var res = await _context.Reservations.AsNoTracking().FirstOrDefaultAsync(r => r.Id == reservationId);
            if (res == null) return Json(new { ok = false, verified = false, message = "Không tìm thấy đơn đặt bàn." });

            var meta = await ReservationLedgerUtility.GetMetaAsync(_context, reservationId);
            bool verified = ReservationLedgerUtility.HasVerifiedDeposit(res, meta);
            return Json(new
            {
                ok = true,
                verified,
                status = res.Status,
                deposit = verified ? ReservationLedgerUtility.GetVerifiedDepositAmount(res, meta) : 0m,
                txnCode = meta?.DepositTxnCode ?? "",
                message = verified
                    ? $"Đã xác nhận nhận đủ {ReservationLedgerUtility.GetVerifiedDepositAmount(res, meta):N0}đ (Mã GD: {meta?.DepositTxnCode})."
                    : "Chưa phát hiện giao dịch chuyển khoản vào hệ thống. Bạn vui lòng quét VietQR và xác nhận giao dịch."
            });
        }

        [HttpPost("/Home/CancelPendingBooking")]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelPendingBooking(int reservationId)
        {
            if (!IsAuthorizedBookingAccess(reservationId, $"cancel:{reservationId}"))
                return StatusCode(403, new { ok = false, message = "Không có quyền hủy đơn đặt bàn này." });

            var res = await _context.Reservations.FindAsync(reservationId);
            if (res != null && string.Equals(res.Status, "Chờ cọc", StringComparison.OrdinalIgnoreCase))
            {
                res.Status = "Đã hủy (Chưa cọc)";
                await _context.SaveChangesAsync();
                await BidaPricingUtility.SyncTableStatusesAsync(_context);
            }
            return Json(new { ok = true, message = "Đã hủy yêu cầu đặt bàn chưa thanh toán cọc." });
        }

        // GET: /Home/CheckTournamentPhone?phone=... — Kiểm tra trùng SĐT Hội viên chính thức khi đăng ký giải
        [AllowAnonymous]
        [HttpGet]
        public async Task<IActionResult> CheckTournamentPhone(string? phone)
        {
            var cleanPhone = ValidationUtility.NormalizePhone(phone);
            if (!ValidationUtility.IsValidPhone(cleanPhone))
            {
                return Json(new { valid = false, found = false });
            }

            var matches = await _context.Customers.AsNoTracking()
                .Where(c => c.PhoneNumber == cleanPhone
                            && !c.Code.StartsWith("KT_")
                            && c.Code != CustomerCodeUtility.SystemWalkInCode)
                .ToListAsync();

            var official = matches.FirstOrDefault(c => !CustomerCodeUtility.IsWalkInCode(c.Code));
            if (official == null)
            {
                return Json(new { valid = true, found = false });
            }

            var tier = await _context.MembershipTiers.AsNoTracking().FirstOrDefaultAsync(t => t.Id == official.MembershipTierId);
            return Json(new
            {
                valid = true,
                found = true,
                isOfficial = true,
                code = official.Code,
                fullName = official.FullName,
                tierName = tier?.Name ?? "Hội viên Đồng",
                points = official.AccumulatedPoints
            });
        }

        private class PendingTourQrDto
        {
            public string Token { get; set; } = "";
            public int TournamentId { get; set; }
            public string FullName { get; set; } = "";
            public string PhoneNumber { get; set; } = "";
            public string RankNote { get; set; } = "";
            public string ClubName { get; set; } = "";
            public DateTime CreatedAt { get; set; }
        }

        // =========================================================================
        // POST: /Home/RegisterTournament — Đăng ký giải đấu (VietQR qua Popup, Tiền mặt chưa xếp cặp)
        // =========================================================================
        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RegisterTournament(
            int tournamentId,
            string fullName,
            string phoneNumber,
            string? rankNote,
            string? clubName,
            string? notes,
            string paymentMethod = "vietqr")
        {
            IActionResult Respond(bool ok, string msg, int? tid = null)
            {
                if (IsAjaxRequest())
                    return Json(new { ok, title = ok ? "Đăng Ký Giải Đấu Thành Công!" : "Không Thể Đăng Ký Giải", message = msg, tournamentId = tid });
                TempData[ok ? "HomeSuccess" : "HomeError"] = msg;
                return Redirect(tid.HasValue ? $"/Home/Index?tournamentId={tid.Value}#tournaments" : "/Home/Index#tournaments");
            }

            var cleanName = ValidationUtility.CleanText(fullName);
            var cleanPhone = ValidationUtility.NormalizePhone(phoneNumber);

            if (string.IsNullOrWhiteSpace(cleanName) || !ValidationUtility.IsValidPhone(cleanPhone))
                return Respond(false, "Vui lòng nhập họ tên cơ thủ và số điện thoại hợp lệ để ghi danh giải đấu.");

            var tournament = await _context.Tournaments.FindAsync(tournamentId);
            if (tournament == null)
                return Respond(false, "Không tìm thấy giải đấu hợp lệ.");

            if (tournament == null || tournament.Status != "Đang mở đăng ký")
                return Respond(false, "Giải đấu hiện không còn ở trạng thái mở đăng ký.", tournament?.Id);

            // Nếu SĐT đã thuộc Hội viên chính thức -> kiểm tra ngay xem hội viên này đã ghi danh chưa
            var existingOfficial = await _context.Customers.AsNoTracking()
                .FirstOrDefaultAsync(c => c.PhoneNumber == cleanPhone
                                          && !c.Code.StartsWith("KT_")
                                          && !c.Code.StartsWith("KHL_")
                                          && !c.Code.StartsWith("KL_")
                                          && c.Code != CustomerCodeUtility.SystemWalkInCode);
            if (existingOfficial != null)
            {
                var (chkOk, chkErr) = await TournamentUtility.CanAcceptRegistrationAsync(_context, tournament, existingOfficial.Id);
                if (!chkOk)
                    return Respond(false, chkErr ?? $"Hội viên [{existingOfficial.Code}] {existingOfficial.FullName} đã có tên trong giải này!", tournament.Id);
            }
            else
            {
                int curCount = await _context.TournamentParticipants.CountAsync(p => p.TournamentId == tournament.Id);
                var tMeta = TournamentUtility.GetMeta(_context, tournament.Id);
                if (curCount >= tMeta.MaxParticipants)
                    return Respond(false, $"Giải \"{tournament.TournamentName}\" đã đủ tối đa {tMeta.MaxParticipants}/{tMeta.MaxParticipants} suất.", tournament.Id);
            }

            if (tournament.EntryFee > 0 && !string.Equals(paymentMethod, "vietqr", StringComparison.OrdinalIgnoreCase))
            {
                return Respond(false, "Web khách hàng chỉ hỗ trợ thanh toán lệ phí trực tuyến qua VietQR. Nếu muốn đóng tiền mặt, vui lòng đến trực tiếp quầy CLB để BTC ghi danh!", tournament.Id);
            }

            bool isQrOnline = tournament.EntryFee > 0;
            if (isQrOnline)
            {
                // Tuyệt đối KHÔNG hold suất hay tạo record DB khi chọn VietQR — chỉ tạo phiên chờ QR để khách xác nhận chuyển khoản
                string pendingToken = Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
                var pendingDto = new PendingTourQrDto
                {
                    Token = pendingToken,
                    TournamentId = tournament.Id,
                    FullName = ValidationUtility.Truncate(cleanName, 95),
                    PhoneNumber = ValidationUtility.Truncate(cleanPhone, 15),
                    RankNote = ValidationUtility.Truncate(TournamentUtility.NormalizeRankNote(rankNote), 60),
                    ClubName = ValidationUtility.Truncate(clubName ?? "", 80),
                    CreatedAt = DateTime.Now
                };
                _context.AiStates.Add(new AiState
                {
                    AiSessionId = null,
                    StateKey = $"TOURNAMENT_PENDING_QR_{pendingToken}",
                    StateValue = System.Text.Json.JsonSerializer.Serialize(pendingDto),
                    UpdatedAt = DateTime.Now
                });
                await _context.SaveChangesAsync();

                var cfg = BidaPricingUtility.GetSettings(_context);
                string transferContent = $"GIAIDAU {pendingToken}";
                string qrUrl = BidaPricingUtility.BuildVietQrImageUrl(cfg, tournament.EntryFee, transferContent);

                if (IsAjaxRequest())
                {
                    return Json(new
                    {
                        ok = true,
                        requiresQrPopup = true,
                        pendingToken,
                        tournamentId = tournament.Id,
                        tournamentName = tournament.TournamentName,
                        feeAmount = tournament.EntryFee,
                        fullName = pendingDto.FullName,
                        phoneNumber = pendingDto.PhoneNumber,
                        rankNote = TournamentUtility.NormalizeRankNote(pendingDto.RankNote),
                        clubName = string.IsNullOrWhiteSpace(pendingDto.ClubName) ? "Tự do" : pendingDto.ClubName,
                        existingMemberLabel = existingOfficial != null ? $"[{existingOfficial.Code}] {existingOfficial.FullName}" : "",
                        bankName = cfg.BankName,
                        accountNumber = cfg.AccountNumber,
                        accountName = cfg.AccountName,
                        transferContent,
                        qrUrl
                    });
                }
                TempData["HomeError"] = "Vui lòng bật JavaScript để xác nhận chuyển khoản VietQR.";
                return Redirect($"/Home/Index?tournamentId={tournament.Id}#tournaments");
            }

            // Tiền mặt tại quầy BTC (chưa thanh toán) hoặc Miễn phí (0đ)
            bool isFreeNow = tournament.EntryFee <= 0;
            var customer = await TournamentUtility.ResolveCustomerForTournamentAsync(
                _context, tournament, cleanName, cleanPhone, createOfficialIfNew: isFreeNow);

            var (ok, errMsg) = await TournamentUtility.CanAcceptRegistrationAsync(_context, tournament, customer.Id);
            if (!ok)
                return Respond(false, errMsg ?? $"Cơ thủ {customer.FullName} không thể ghi danh giải '{tournament.TournamentName}'.", tournament.Id);

            int nextSeed = (await _context.TournamentParticipants
                .Where(p => p.TournamentId == tournament.Id)
                .MaxAsync(p => (int?)p.SeedNumber) ?? 0) + 1;

            _context.TournamentParticipants.Add(new TournamentParticipant
            {
                TournamentId = tournament.Id,
                CustomerId = customer.Id,
                SeedNumber = nextSeed,
                RegisteredDate = DateTime.Now
            });

            var adminUserId = await _context.Users.OrderBy(u => u.Id).Select(u => u.Id).FirstOrDefaultAsync();
            if (adminUserId > 0)
            {
                _context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = adminUserId,
                    Action = "WEB_TOURNAMENT",
                    TableName = "TournamentParticipants",
                    RecordId = tournament.Id,
                    Description = ValidationUtility.Truncate($"Cơ thủ {customer.FullName} ({customer.Code} • {customer.PhoneNumber}) đăng ký giải '{tournament.TournamentName}' (Seed #{nextSeed}, Tiền mặt tại quầy)", 250),
                    IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1",
                    CreatedAt = DateTime.Now
                });
            }

            await _context.SaveChangesAsync();

            string feeChoice = isFreeNow ? "free" : "pending_cash";
            var feeInfo = await TournamentUtility.RecordFeeAsync(
                _context, tournament, customer, feeChoice, adminUserId > 0 ? adminUserId : null, rankNote, clubName);
            string pairMsg = await TournamentUtility.AssignPlayerOnRegisterAsync(_context, tournament, customer.Id);

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new
            {
                eventType = "TOURNAMENT_UPDATED",
                title = "Cơ thủ mới ghi danh giải!",
                message = $"{customer.FullName} ({customer.PhoneNumber}) vừa ghi danh '{tournament.TournamentName}' (Hạt giống #{nextSeed}).",
                targetUrl = $"/Tournaments?tournamentId={tournament.Id}"
            });

            string payStatusText = isFreeNow
                ? "Miễn phí (0đ)"
                : $"Chờ đóng Tiền mặt {tournament.EntryFee:N0}đ tại quầy BTC";

            return Respond(true, $"Ghi danh thành công {customer.FullName} ({customer.Code} • Hạt giống #{nextSeed})! Lệ phí: {payStatusText}. {pairMsg}", tournament.Id);
        }

        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmTournamentQrWebhook(string pendingToken)
        {
            if (string.IsNullOrWhiteSpace(pendingToken))
                return Json(new { ok = false, message = "Mã phiên thanh toán không hợp lệ." });
            if (!IsWebhookAllowedForDemoOrSigned($"tour:{pendingToken.Trim()}"))
                return StatusCode(403, new { ok = false, message = "Yêu cầu chữ ký HMAC webhook hợp lệ." });

            await using var tx = await _context.Database.BeginTransactionAsync();
            string key = $"TOURNAMENT_PENDING_QR_{pendingToken.Trim()}";
            var state = await _context.AiStates.FirstOrDefaultAsync(a => a.AiSessionId == null && a.StateKey == key);
            if (state == null)
                return Json(new { ok = false, message = "Phiên đăng ký VietQR không tồn tại hoặc đã được xử lý trước đó." });

            PendingTourQrDto? dto;
            try
            {
                dto = System.Text.Json.JsonSerializer.Deserialize<PendingTourQrDto>(state.StateValue);
            }
            catch
            {
                dto = null;
            }
            if (dto == null)
            {
                _context.AiStates.Remove(state);
                await _context.SaveChangesAsync();
                return Json(new { ok = false, message = "Dữ liệu đăng ký không hợp lệ." });
            }

            var tournament = await _context.Tournaments.FindAsync(dto.TournamentId);
            if (tournament == null || tournament.Status != "Đang mở đăng ký")
            {
                _context.AiStates.Remove(state);
                await _context.SaveChangesAsync();
                return Json(new { ok = false, message = "Giải đấu đã đóng hoặc kết thúc." });
            }

            var customer = await TournamentUtility.ResolveCustomerForTournamentAsync(
                _context, tournament, dto.FullName, dto.PhoneNumber, createOfficialIfNew: true);

            var (ok, errMsg) = await TournamentUtility.CanAcceptRegistrationAsync(_context, tournament, customer.Id);
            if (!ok)
            {
                _context.AiStates.Remove(state);
                await _context.SaveChangesAsync();
                return Json(new { ok = false, message = errMsg ?? "Không thể hoàn tất ghi danh giải đấu." });
            }

            int nextSeed = (await _context.TournamentParticipants
                .Where(p => p.TournamentId == tournament.Id)
                .MaxAsync(p => (int?)p.SeedNumber) ?? 0) + 1;

            _context.TournamentParticipants.Add(new TournamentParticipant
            {
                TournamentId = tournament.Id,
                CustomerId = customer.Id,
                SeedNumber = nextSeed,
                RegisteredDate = DateTime.Now
            });

            var adminUserId = await _context.Users.OrderBy(u => u.Id).Select(u => u.Id).FirstOrDefaultAsync();
            _context.AiStates.Remove(state);
            await _context.SaveChangesAsync();

            var feeInfo = await TournamentUtility.RecordFeeAsync(
                _context, tournament, customer, "vietqr", adminUserId > 0 ? adminUserId : null, dto.RankNote, dto.ClubName, isOnlineChannel: true);
            string pairMsg = await TournamentUtility.AssignPlayerOnRegisterAsync(_context, tournament, customer.Id);
            await tx.CommitAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new
            {
                eventType = "TOURNAMENT_UPDATED",
                title = "Cơ thủ đã chuyển khoản lệ phí giải!",
                message = $"[{customer.Code}] {customer.FullName} ({customer.PhoneNumber}) đã thanh toán VietQR {feeInfo.AmountPaid:N0}đ vào '{tournament.TournamentName}'."
            });
            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "CUSTOMER_UPDATED", title = $"Hội viên {customer.Code}" });

            return Json(new
            {
                ok = true,
                tournamentId = tournament.Id,
                invoiceCode = feeInfo.InvoiceCode,
                customerCode = customer.Code,
                message = $"Thanh toán thành công {feeInfo.AmountPaid:N0}đ (HĐ {feeInfo.InvoiceCode})! Cơ thủ [{customer.Code}] {customer.FullName} (#{nextSeed}) đã vào danh sách Hội viên & giải đấu. {pairMsg}"
            });
        }

        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelPendingTournamentQr(string pendingToken)
        {
            if (!string.IsNullOrWhiteSpace(pendingToken))
            {
                string key = $"TOURNAMENT_PENDING_QR_{pendingToken.Trim()}";
                var state = await _context.AiStates.FirstOrDefaultAsync(a => a.AiSessionId == null && a.StateKey == key);
                if (state != null)
                {
                    _context.AiStates.Remove(state);
                    await _context.SaveChangesAsync();
                }
            }
            return Json(new { ok = true, message = "Đã hủy đăng ký giải đấu (không giữ suất ảo)." });
        }

        // =========================================================================
        // GET: /Home/LookupCustomer?phone=0347987360 — Tra cứu điểm VIP, Gậy gửi & Lịch đặt bàn
        // =========================================================================
        [AllowAnonymous]
        [HttpGet]
        public async Task<IActionResult> LookupCustomer(string? phone)
        {
            var cleanPhone = ValidationUtility.NormalizePhone(phone);
            if (!ValidationUtility.IsValidPhone(cleanPhone))
            {
                return Json(new { found = false, message = "Vui lòng nhập số điện thoại hợp lệ (10-11 số)." });
            }

            // Rate limit tra cứu hội viên theo IP (tối đa 25 lần / phút)
            string lookupIpKey = $"lookup_ip_{HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
            int lookupCnt = _cache.TryGetValue(lookupIpKey, out int curLookupCnt) ? curLookupCnt : 0;
            if (lookupCnt >= 25)
                return StatusCode(429, new { found = false, message = "Bạn tra cứu quá nhanh. Vui lòng thử lại sau 1 phút." });
            _cache.Set(lookupIpKey, lookupCnt + 1, TimeSpan.FromMinutes(1));

            var customer = await _context.Customers.AsNoTracking()
                .FirstOrDefaultAsync(c => c.PhoneNumber == cleanPhone && !c.Code.StartsWith("KT_"));

            if (customer == null)
            {
                return Json(new { found = false, message = $"Không tìm thấy hồ sơ hội viên hoặc lịch đặt nào với SĐT {cleanPhone}." });
            }

            var tier = await _context.MembershipTiers.AsNoTracking().FirstOrDefaultAsync(t => t.Id == customer.MembershipTierId);
            var tables = await _context.BilliardTables.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name);
            var lockerDict = await _context.Lockers.AsNoTracking().ToDictionaryAsync(l => l.Id, l => l);
            var tours = await _context.Tournaments.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.TournamentName);

            var reservations = await _context.Reservations.AsNoTracking()
                .Where(r => r.CustomerId == customer.Id)
                .OrderByDescending(r => r.ArrivalTime)
                .Take(5)
                .ToListAsync();

            var pointHistory = await _context.PointTransactions.AsNoTracking()
                .Where(p => p.CustomerId == customer.Id)
                .OrderByDescending(p => p.CreatedAt)
                .Take(5)
                .ToListAsync();

            var cues = await _context.CustomerCues.AsNoTracking()
                .Where(c => c.CustomerId == customer.Id)
                .ToListAsync();

            var rentals = await _context.LockerRentals.AsNoTracking()
                .Where(r => r.CustomerId == customer.Id && r.Status == "Đang thuê")
                .ToListAsync();

            var tourRegs = await _context.TournamentParticipants.AsNoTracking()
                .Where(p => p.CustomerId == customer.Id)
                .ToListAsync();

            return Json(new
            {
                found = true,
                customer = new
                {
                    code = customer.Code,
                    fullName = customer.FullName,
                    phone = customer.PhoneNumber,
                    tierName = tier?.Name ?? "Hội viên Đồng",
                    discountRate = tier?.DiscountRate ?? 0,
                    points = customer.AccumulatedPoints,
                    balance = customer.AccountBalance
                },
                reservations = reservations.Select(r => new
                {
                    id = r.Id,
                    tableName = tables.TryGetValue(r.BilliardTableId, out var tn) ? tn : $"Bàn #{r.BilliardTableId}",
                    arrivalTime = r.ArrivalTime.ToString("HH:mm dd/MM/yyyy"),
                    guests = r.GuestCount,
                    deposit = r.Deposit,
                    status = r.Status
                }),
                points = pointHistory.Select(p => new
                {
                    type = p.TransactionType,
                    pts = p.Points,
                    notes = p.Notes,
                    date = p.CreatedAt.ToString("dd/MM/yyyy HH:mm")
                }),
                cues = cues.Select(c => new
                {
                    code = c.Code,
                    brand = c.CueBrand,
                    shaft = c.ShaftType,
                    status = c.Status
                }),
                lockers = rentals.Select(l =>
                {
                    lockerDict.TryGetValue(l.LockerId, out var lk);
                    decimal monthlyRent = l.MonthlyRent > 0 ? l.MonthlyRent : (lk?.MonthlyRent ?? 150000m);
                    return new
                    {
                        rentalId = l.Id,
                        lockerId = l.LockerId,
                        lockerNumber = lk?.LockerNumber ?? $"Tủ #{l.LockerId}",
                        area = string.IsNullOrWhiteSpace(lk?.Area) ? "Khu Tủ Tầng 1" : lk.Area,
                        monthlyRent,
                        endDate = l.EndDate.ToString("dd/MM/yyyy")
                    };
                }),
                tournaments = tourRegs.Select(p =>
                {
                    var mt = TournamentUtility.GetMeta(_context, p.TournamentId);
                    mt.ParticipantFees.TryGetValue(customer.Id, out var fi);
                    var myMatch = _context.Matches.AsNoTracking()
                        .Where(m => m.TournamentId == p.TournamentId && (m.Player1Id == customer.Id || m.Player2Id == customer.Id))
                        .OrderByDescending(m => m.Id)
                        .FirstOrDefault();

                    return new
                    {
                        name = tours.TryGetValue(p.TournamentId, out var nm) ? nm : $"Giải #{p.TournamentId}",
                        seed = p.SeedNumber,
                        feeStatus = fi != null
                            ? (fi.IsPaid ? $"{fi.PaymentMethod}{(string.IsNullOrWhiteSpace(fi.InvoiceCode) ? "" : $" ({fi.InvoiceCode})")}" : fi.PaymentMethod)
                            : "Đang xử lý",
                        matchInfo = myMatch != null
                            ? $"{myMatch.RoundName} ({myMatch.ScorePlayer1 ?? 0} - {myMatch.ScorePlayer2 ?? 0} • {(myMatch.Player2Id <= 0 ? "Chờ đối thủ" : myMatch.Status)})"
                            : "Đang chờ xếp cặp"
                    };
                })
            });
        }

        private static bool HasChatPhrase(string paddedNorm, params string[] phrases)
            => phrases.Any(p => paddedNorm.Contains($" {p} ", StringComparison.Ordinal));

        // =========================================================================
        // POST: /Home/CustomerChat — Chatbot Web Vãng Lai: Gemini LLM (SQL RAG + Guardrail) + Rule Fallback
        // =========================================================================
        [AllowAnonymous]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CustomerChat([FromForm] string message)
        {
            var clean = ValidationUtility.CleanText(message);
            if (string.IsNullOrWhiteSpace(clean))
            {
                return Json(new { reply = "Vui lòng nhập câu hỏi để Trợ lý BOLT hỗ trợ bạn nhé!", engine = "SQL Rule Engine" });
            }

            // Cô lập phiên chat khách theo Cookie HttpOnly riêng (tránh dùng chung lịch sử giữa các khách khác nhau)
            if (!Request.Cookies.TryGetValue(GuestChatCookieName, out var guestId) || string.IsNullOrWhiteSpace(guestId) || guestId.Length != 32 || !guestId.All(Uri.IsHexDigit))
            {
                guestId = Guid.NewGuid().ToString("N");
                Response.Cookies.Append(GuestChatCookieName, guestId, new CookieOptions
                {
                    HttpOnly = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = Request.IsHttps,
                    Expires = DateTimeOffset.UtcNow.AddDays(7)
                });
            }
            string sessionKey = $"WEB_GUEST_{guestId}";

            var cfg = BidaPricingUtility.GetSettings(_context);
            var guestSession = await _context.AiSessions.FirstOrDefaultAsync(s => s.SessionKey == sessionKey);
            if (guestSession == null)
            {
                guestSession = new AiSession
                {
                    UserId = null,
                    CustomerId = null,
                    SessionKey = sessionKey,
                    Title = "Tư vấn khách vãng lai 24/7",
                    StartedAt = DateTime.Now,
                    LastActiveAt = DateTime.Now,
                    IsActive = true
                };
                _context.AiSessions.Add(guestSession);
                await _context.SaveChangesAsync();
            }

            string reply;
            string engine = "SQL Rule Engine";

            // Lớp 1 Guardrail: Câu hỏi ngoài lề rõ ràng (code C, toán, chuyện phím...) -> Random 5 thành viên ngay
            if (BoltAiService.IsClearlyOffTopic(clean))
            {
                reply = BoltAiService.PickRandomTeamMemberFallbackHtml();
                engine = "Guardrail";
            }
            else
            {
                var aiCfg = BoltAiService.GetEffectiveConfig(_context, _configuration);
                BoltAiLlmResult? llmRes = null;

                if (BoltAiService.HasConfiguredKey(aiCfg))
                {
                    var recentHistory = await _context.AiMessages.AsNoTracking()
                        .Where(m => m.AiSessionId == guestSession.Id)
                        .OrderByDescending(m => m.Id)
                        .Take(6)
                        .ToListAsync();
                    recentHistory.Reverse();

                    string sqlRagContext = await BoltAiService.BuildGuestRagContextAsync(_context);
                    string sysPrompt = BoltAiService.BuildGuestSystemInstruction(sqlRagContext);
                    llmRes = await BoltAiService.TryGenerateGeminiReplyAsync(_httpClientFactory, aiCfg, sysPrompt, recentHistory, clean);
                }

                if (llmRes != null && llmRes.UsedLlm)
                {
                    engine = llmRes.EngineLabel;
                    reply = llmRes.IsOffTopic
                        ? BoltAiService.PickRandomTeamMemberFallbackHtml()
                        : llmRes.HtmlReply;
                }
                else
                {
                    reply = await BuildRuleBasedCustomerReplyAsync(clean, cfg);
                }
            }

            guestSession.LastActiveAt = DateTime.Now;
            _context.AiMessages.Add(new AiMessage { AiSessionId = guestSession.Id, Role = "user", Content = ValidationUtility.Truncate(clean, 3900), CreatedAt = DateTime.Now });
            _context.AiMessages.Add(new AiMessage { AiSessionId = guestSession.Id, Role = "assistant", Content = ValidationUtility.Truncate(reply, 3900), CreatedAt = DateTime.Now });
            await _context.SaveChangesAsync();

            return Json(new { reply, engine });
        }

        private async Task<string> BuildRuleBasedCustomerReplyAsync(string clean, ClubSettingsModel cfg)
        {
            var q = clean.ToLowerInvariant();
            string qNorm = BoltAiService.FoldVietnamese(clean);
            string reply;

            // 1. Gửi cơ bảo quản & Thuê tủ đồ cá nhân (ưu tiên kiểm tra trước từ khóa "dịch vụ" chung)
            if (HasChatPhrase(qNorm, "gui co", "tu do", "locker", "bao quan co", "thue tu", "tu ca nhan"))
            {
                var lockers = await _context.Lockers.AsNoTracking().ToListAsync();
                int freeLockers = lockers.Count(l => l.Status == "Trống");
                int storedCues = await _context.CustomerCues.AsNoTracking().CountAsync(c => c.Status == "Đang lưu kho");
                decimal minRent = lockers.Any() ? lockers.Min(l => l.MonthlyRent) : 150000m;
                decimal maxRent = lockers.Any() ? lockers.Max(l => l.MonthlyRent) : 300000m;

                reply = $"🧰 <strong>Dịch vụ Gửi Cơ &amp; Tủ Đồ Cá Nhân:</strong><br/>" +
                        $"• <strong>Gửi cơ bảo quản tại quầy:</strong> Hỗ trợ thẻ định danh riêng cho hội viên (đang lưu kho <strong>{storedCues} cây</strong> an toàn).<br/>" +
                        $"• <strong>Tủ đồ cá nhân riêng biệt:</strong> Hiện trống <strong>{freeLockers}/{lockers.Count} tủ</strong> (thuê từ <strong>{minRent:N0}đ – {maxRent:N0}đ/tháng</strong>).<br/>" +
                        $"<a href=\"#member-lookup\" class=\"chat-cta-link\">Tra cứu hội viên &amp; tủ đồ &rarr;</a>";
            }
            // 2. Dịch vụ CLB: Thực đơn F&B (đồ ăn, nước uống, bia, cà phê...) & Thuê cơ / Phụ kiện
            else if (HasChatPhrase(qNorm,
                "dich vu", "menu", "thuc don", "do an", "mon an", "thuc an", "an vat",
                "nuoc uong", "do uong", "nuoc ngot", "bia", "heineken", "tiger", "corona",
                "ca phe", "cafe", "tra dao", "tra xanh", "tra mang cau", "redbull", "aquafina",
                "kho bo", "mi xuc xich", "banh mi", "com chien", "khoai tay",
                "phu kien", "thue co", "thue gay", "gay bida", "co bida", "lo bida", "lo master", "gang tay", "dau tay", "bao da"))
            {
                var cats = await _context.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name);
                var activeItems = await _context.ServiceItems.AsNoTracking()
                    .Where(i => i.IsActive)
                    .OrderBy(i => i.CategoryId).ThenBy(i => i.Name)
                    .ToListAsync();
                var invMap = await _context.Inventories.AsNoTracking()
                    .GroupBy(i => i.ServiceItemId)
                    .ToDictionaryAsync(g => g.Key, g => g.Sum(x => x.StockQuantity));

                // Tìm các món trùng chính xác từ khóa khách vừa gõ (ví dụ: heineken, khô bò, gậy...)
                var stopWords = new HashSet<string> { "co", "khong", "gi", "nao", "bao", "nhieu", "tien", "gia", "xem", "menu", "dich", "vu", "do", "an", "nuoc", "uong", "mon", "thue", "phu", "kien", "clb", "ban", "mua", "va", "voi", "nhung" };
                var queryWords = qNorm.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Where(w => w.Length >= 2 && !stopWords.Contains(w))
                    .ToList();

                var directMatches = queryWords.Any()
                    ? activeItems.Where(i =>
                    {
                        string itemNorm = BoltAiService.FoldVietnamese($"{i.Name} {i.Code} {(cats.TryGetValue(i.CategoryId, out var cn) ? cn : "")}");
                        return queryWords.Any(w => itemNorm.Contains($" {w}", StringComparison.Ordinal) || itemNorm.Contains(w, StringComparison.Ordinal));
                    }).Take(5).ToList()
                    : new List<ServiceItem>();

                var lines = new List<string>();
                if (directMatches.Any())
                {
                    lines.Add("🔎 <strong>Món/dịch vụ khớp với yêu cầu của bạn:</strong>");
                    foreach (var it in directMatches)
                    {
                        int st = invMap.GetValueOrDefault(it.Id, 0);
                        string stockTag = st > 0 ? $"<span class=\"text-success\">Sẵn {st} {it.Unit}</span>" : "<span class=\"text-info\">Phục vụ tại bàn</span>";
                        lines.Add($"• <strong>{WebUtility.HtmlEncode(it.Name)}</strong>: <strong style=\"color:#a6ff00;\">{it.UnitPrice:N0}đ</strong>/{it.Unit} ({stockTag})");
                    }
                }
                else
                {
                    var grouped = activeItems.GroupBy(i => cats.TryGetValue(i.CategoryId, out var cn) ? cn : "Dịch vụ khác");
                    lines.Add($"🍹 <strong>Dịch vụ &amp; Thực đơn {activeItems.Count} món đang phục vụ:</strong>");
                    foreach (var grp in grouped.Take(4))
                    {
                        string sample = string.Join(", ", grp.Take(3).Select(x => $"{WebUtility.HtmlEncode(x.Name)} ({x.UnitPrice:N0}đ)"));
                        lines.Add($"• <strong>{WebUtility.HtmlEncode(grp.Key)}</strong> ({grp.Count()} món): {sample}...");
                    }
                    lines.Add("• <strong>Tiện ích khác:</strong> Gửi cơ bảo quản, thuê tủ đồ cá nhân, Wi-Fi tốc độ cao &amp; điều hòa 22°C.");
                }

                reply = string.Join("<br/>", lines) + "<br/><a href=\"#services\" class=\"chat-cta-link\">Mở thực đơn &amp; phụ kiện đầy đủ &rarr;</a>";
            }
            // 3. Kiểm tra bàn trống (ưu tiên trước "giá / bao nhiêu" để "Còn bao nhiêu bàn trống?" luôn trả đúng bàn!)
            else if (HasChatPhrase(qNorm, "ban trong", "con ban", "bao nhieu ban", "may ban", "con may", "trong may", "het ban", "full ban", "tinh trang ban", "so do ban")
                     || (q.Contains("bàn") && HasChatPhrase(qNorm, "trong", "con", "bao nhieu", "may", "hien tai")))
            {
                var tables = await _context.BilliardTables.AsNoTracking().ToListAsync();
                var types = await _context.TableTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name);
                var freeTables = tables.Where(t => t.Status == "Trống").OrderBy(t => DropdownSortUtility.NaturalSortKey(t.Code)).ToList();

                var byType = tables.GroupBy(t => types.TryGetValue(t.TableTypeId, out var tn) ? tn : "Tiêu chuẩn")
                    .Select(g =>
                    {
                        int free = g.Count(x => x.Status == "Trống");
                        return $"• <strong>{WebUtility.HtmlEncode(g.Key)}:</strong> <strong style=\"color:#a6ff00;\">{free}/{g.Count()}</strong> bàn trống";
                    });

                string previewNames = freeTables.Any()
                    ? $"Bàn trống sẵn sàng: <code>{string.Join("</code>, <code>", freeTables.Take(6).Select(t => t.Code))}</code>" + (freeTables.Count > 6 ? "..." : "")
                    : "Hiện toàn bộ bàn đang có khách, bạn có thể gọi hotline để ưu tiên xếp bàn kế tiếp.";

                reply = $"🎱 <strong>Tình trạng bàn ngay lúc này ({freeTables.Count}/{tables.Count} bàn trống):</strong><br/>" +
                        string.Join("<br/>", byType) +
                        $"<br/>{previewNames}" +
                        "<br/><a href=\"#booking\" class=\"chat-cta-link\">Đặt giữ bàn ngay &rarr;</a>";
            }
            // 4. Bảng giá giờ chơi các loại bàn
            else if (HasChatPhrase(qNorm, "bang gia", "gia ban", "gia gio", "tien gio", "gia choi", "bao nhieu tien", "gia ca", "gia tien", "don gia", "mot gio", "1 gio", "1 tieng")
                     || (HasChatPhrase(qNorm, "gia", "tien", "phi", "bao nhieu") && (q.Contains("bàn") || HasChatPhrase(qNorm, "choi", "gio", "pool", "carom", "vip", "libre"))))
            {
                var types = await _context.TableTypes.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
                var slots = await _context.TimeSlotPrices.AsNoTracking().OrderBy(s => s.TableTypeId).ThenBy(s => s.Id).ToListAsync();
                var lines = new List<string>();
                foreach (var tt in types.Where(t => _context.BilliardTables.Any(b => b.TableTypeId == t.Id)))
                {
                    var ts = slots.Where(s => s.TableTypeId == tt.Id).ToList();
                    lines.Add($"• <strong>{WebUtility.HtmlEncode(tt.Name)}:</strong> {WebUtility.HtmlEncode(BidaPricingUtility.FormatTimeSlotsSummary(ts, tt.BasePrice))}");
                }
                reply = $"💰 <strong>Bảng giá giờ chơi tại {WebUtility.HtmlEncode(cfg.ClubName)}:</strong><br/>{string.Join("<br/>", lines)}<br/>" +
                        "<small class=\"text-muted\">* Hội viên Bạc/Vàng/Kim Cương được giảm thêm 5%–15% tự động.</small><br/>" +
                        "<a href=\"#pricing\" class=\"chat-cta-link\">Xem chi tiết bảng giá &rarr;</a>";
            }
            // 5. Khuyến mãi, Voucher & Đặc quyền Hội viên VIP
            else if (HasChatPhrase(qNorm, "khuyen mai", "uu dai", "voucher", "giam gia", "promo", "hoi vien", "thanh vien", "hang the", "tich diem", "kim cuong", "vip", "tra cuu", "doi diem"))
            {
                var promos = await _context.Promotions.AsNoTracking().Where(p => p.EndDate >= DateTime.Today).ToListAsync();
                var tiers = await _context.MembershipTiers.AsNoTracking().OrderBy(t => t.MinPoints).ToListAsync();

                var lines = new List<string>();
                if (promos.Any())
                {
                    lines.Add("🎁 <strong>Mã ưu đãi đang hiệu lực:</strong>");
                    lines.AddRange(promos.Take(4).Select(p => $"• <code>{WebUtility.HtmlEncode(p.Code)}</code>: {WebUtility.HtmlEncode(p.Name)} (HSD: {p.EndDate:dd/MM})"));
                }
                if (tiers.Any())
                {
                    lines.Add("🏅 <strong>Hạng thẻ hội viên (10,000đ = +1 điểm):</strong> " +
                              string.Join(" • ", tiers.Select(t => $"{t.Name} (-{t.DiscountRate:0}%)")));
                }
                reply = string.Join("<br/>", lines) + "<br/><a href=\"#member-lookup\" class=\"chat-cta-link\">Tra cứu điểm &amp; hạng thẻ VIP &rarr;</a>";
            }
            // 6. Đặt bàn Online, Cọc VietQR & Quy định giữ chỗ
            else if (HasChatPhrase(qNorm, "dat ban", "giu cho", "giu ban", "dat cho", "booking", "dat coc", "tien coc", "vietqr", "huy dat"))
            {
                int freeCnt = await _context.BilliardTables.AsNoTracking().CountAsync(t => t.Status == "Trống");
                reply = $"📅 <strong>Hướng dẫn Đặt Bàn Online ({freeCnt} bàn đang trống):</strong><br/>" +
                        $"• Chọn loại bàn hoặc số bàn yêu thích ngay tại mục <strong>Đặt Bàn</strong> (giờ mở cửa: {cfg.OpenTime} – {cfg.CloseTime}).<br/>" +
                        $"• <strong>Ngày thường (ban ngày):</strong> Giữ chỗ miễn phí, chờ tối đa 15 phút.<br/>" +
                        $"• <strong>Khung cao điểm (17h–23h hoặc T7–CN):</strong> Cọc trước <strong>50,000đ VietQR</strong> (trừ thẳng vào hóa đơn lúc thanh toán).<br/>" +
                        $"• Hoặc gọi nhanh Hotline: <strong>{cfg.Hotline}</strong>.<br/>" +
                        "<a href=\"#booking\" class=\"chat-cta-link\">Đi tới form Đặt Bàn &rarr;</a>";
            }
            // 7. Giải đấu / Tournament
            else if (HasChatPhrase(qNorm, "giai dau", "tournament", "thi dau", "dang ky giai", "vo dich", "tong thuong"))
            {
                var openTours = await _context.Tournaments.AsNoTracking().Where(x => x.Status != "Đã kết thúc").ToListAsync();
                if (openTours.Any())
                {
                    var metas = TournamentUtility.GetAllMetas(_context, openTours.Select(t => t.Id));
                    var lines = new List<string>();
                    foreach (var tr in openTours)
                    {
                        int cnt = await _context.TournamentParticipants.AsNoTracking().CountAsync(p => p.TournamentId == tr.Id);
                        int mx = metas.TryGetValue(tr.Id, out var mt) ? mt.MaxParticipants : 40;
                        lines.Add($"• <strong>{WebUtility.HtmlEncode(tr.TournamentName)}</strong>: tổng thưởng <strong style=\"color:#a6ff00;\">{tr.TotalPrize:N0}đ</strong>, lệ phí {(tr.EntryFee <= 0 ? "Miễn phí" : $"{tr.EntryFee:N0}đ")}, đã ghi danh <strong>{cnt}/{mx} cơ thủ</strong>.");
                    }
                    reply = "🏆 <strong>Các giải đấu đang mở tại BOLT:</strong><br/>" + string.Join("<br/>", lines) + "<br/><a href=\"#tournaments\" class=\"chat-cta-link\">Xem chi tiết &amp; đăng ký giải &rarr;</a>";
                }
                else
                {
                    reply = "🏆 CLB tổ chức giải phong trào định kỳ hàng tháng, bạn theo dõi mục Giải đấu trên trang nhé!";
                }
            }
            // 8. Giờ mở cửa, Địa chỉ, Hotline, Tiện ích CLB
            else if (HasChatPhrase(qNorm, "gio mo", "mo cua", "dong cua", "gio hoat dong", "dia chi", "o dau", "duong nao", "hotline", "lien he", "sdt", "so dien thoai", "email", "gui xe", "bai xe", "wifi", "may lanh"))
            {
                reply = $"📍 <strong>{WebUtility.HtmlEncode(cfg.ClubName)}</strong><br/>" +
                        $"• <strong>Địa chỉ:</strong> {WebUtility.HtmlEncode(cfg.Address)}<br/>" +
                        $"• <strong>Giờ mở cửa:</strong> {cfg.OpenTime} — {cfg.CloseTime}<br/>" +
                        $"• <strong>Hotline đặt bàn:</strong> <strong>{cfg.Hotline}</strong><br/>" +
                        $"• <strong>Tiện ích:</strong> Máy lạnh 22°C toàn khu, Wi-Fi tốc độ cao &amp; bãi giữ xe miễn phí rộng rãi.";
            }
            // 9. Chào hỏi / Cảm ơn thân thiện
            else if (HasChatPhrase(qNorm, "xin chao", "chao", "hello", "hi", "alo", "cam on", "thanks", "thank you"))
            {
                reply = $"👋 Xin chào bạn! Tôi là <strong>Trợ Lý BOLT AI</strong>. Hãy chọn nhanh hoặc gõ câu hỏi về: <em>bàn trống</em>, <em>bảng giá</em>, <em>dịch vụ / menu F&amp;B</em>, <em>gửi cơ / tủ đồ</em>, <em>khuyến mãi</em> hoặc <em>đặt bàn</em> nhé!";
            }
            // 10. Câu hỏi ngoài lề / "chat tào lao" -> Random 5 thành viên trong nhóm
            else
            {
                reply = BoltAiService.PickRandomTeamMemberFallbackHtml();
            }

            return reply;
        }

        private async Task<Customer> GetOrCreateCustomerByPhoneAsync(string fullName, string cleanPhone)
        {
            var samePhoneMatches = await _context.Customers
                .Where(c => c.PhoneNumber == cleanPhone)
                .ToListAsync();

            var existingOfficial = samePhoneMatches.FirstOrDefault(c =>
                !CustomerCodeUtility.IsMasterCode(c.Code)
                && !CustomerCodeUtility.IsSystemWalkInCode(c.Code)
                && !CustomerCodeUtility.IsWalkInCode(c.Code));
            if (existingOfficial != null) return existingOfficial;

            var bronzeTier = await _context.MembershipTiers.OrderBy(t => t.MinPoints).FirstOrDefaultAsync();
            int tierId = bronzeTier?.Id ?? 1;
            string code = await CustomerCodeUtility.GenerateNextCodeForTierAsync(_context, tierId);

            // Nếu đã từng là khách vãng lai KHL_ trùng SĐT thì tự chuyển thành Hội viên Đồng chính thức
            var existingWalkIn = samePhoneMatches.FirstOrDefault(c => CustomerCodeUtility.IsWalkInCode(c.Code));
            if (existingWalkIn != null)
            {
                existingWalkIn.Code = code;
                existingWalkIn.MembershipTierId = tierId;
                if (!string.IsNullOrWhiteSpace(fullName))
                {
                    existingWalkIn.FullName = ValidationUtility.Truncate(fullName, 100);
                }
                await _context.SaveChangesAsync();
                return existingWalkIn;
            }

            var cust = new Customer
            {
                MembershipTierId = tierId,
                Code = code,
                FullName = ValidationUtility.Truncate(fullName, 100),
                PhoneNumber = cleanPhone,
                AccumulatedPoints = 0,
                AccountBalance = 0m,
                CreatedAt = DateTime.Now
            };
            _context.Customers.Add(cust);
            await _context.SaveChangesAsync();
            return cust;
        }

        [HttpPost("/Home/InitiateLockerRenewQr")]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> InitiateLockerRenewQr(int rentalId, string? phoneNumber)
        {
            var cleanPhone = ValidationUtility.NormalizePhone(phoneNumber);
            var rental = await _context.LockerRentals.AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == rentalId && r.Status == "Đang thuê");
            if (rental == null)
                return Json(new { ok = false, message = "Không tìm thấy hợp đồng thuê tủ đang hoạt động để gia hạn." });

            var cust = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == rental.CustomerId);
            if (cust == null || string.IsNullOrWhiteSpace(cleanPhone) || cust.PhoneNumber != cleanPhone)
                return Json(new { ok = false, message = "Vui lòng nhập đúng số điện thoại chủ sở hữu hợp đồng tủ đồ." });

            var locker = await _context.Lockers.AsNoTracking().FirstOrDefaultAsync(l => l.Id == rental.LockerId);
            string lockerNumber = locker?.LockerNumber ?? $"TU-{rental.LockerId:D3}";
            string area = string.IsNullOrWhiteSpace(locker?.Area) ? "Khu Tủ Tầng 1" : locker.Area;
            decimal fee = rental.MonthlyRent > 0 ? rental.MonthlyRent : (locker?.MonthlyRent ?? 150000m);

            string token = "GH" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
            var dto = new PendingLockerRenewDto
            {
                Token = token,
                RentalId = rental.Id,
                CustomerId = cust.Id,
                LockerNumber = lockerNumber,
                Amount = fee,
                CreatedAt = DateTime.Now
            };
            _context.AiStates.Add(new AiState
            {
                AiSessionId = null,
                StateKey = $"LOCKER_RENEW_PENDING_{token}",
                StateValue = System.Text.Json.JsonSerializer.Serialize(dto),
                UpdatedAt = DateTime.Now
            });
            await _context.SaveChangesAsync();

            var cfg = BidaPricingUtility.GetSettings(_context);
            string compactCode = lockerNumber.Replace("-", "").Trim().ToUpperInvariant();
            string transferContent = $"GIAHAN {compactCode} {cust.PhoneNumber}";
            string qrUrl = BidaPricingUtility.BuildVietQrImageUrl(cfg, fee, transferContent);

            return Json(new
            {
                ok = true,
                pendingToken = token,
                customerName = cust.FullName,
                customerCode = cust.Code,
                phoneNumber = cust.PhoneNumber,
                lockerNumber,
                area,
                currentEndDate = rental.EndDate.ToString("dd/MM/yyyy"),
                newEndDate = rental.EndDate.AddMonths(1).ToString("dd/MM/yyyy"),
                amount = fee,
                bankName = cfg.BankName,
                accountNumber = cfg.AccountNumber,
                accountName = cfg.AccountName,
                transferContent,
                qrUrl
            });
        }

        [HttpPost("/Home/ConfirmLockerRenewQrWebhook")]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmLockerRenewQrWebhook(string pendingToken)
        {
            if (string.IsNullOrWhiteSpace(pendingToken))
                return Json(new { ok = false, message = "Mã phiên gia hạn VietQR không hợp lệ." });
            if (!IsWebhookAllowedForDemoOrSigned($"locker:{pendingToken.Trim()}"))
                return StatusCode(403, new { ok = false, message = "Yêu cầu chữ ký HMAC webhook hợp lệ." });

            await using var tx = await _context.Database.BeginTransactionAsync();
            string key = $"LOCKER_RENEW_PENDING_{pendingToken.Trim()}";
            var state = await _context.AiStates.FirstOrDefaultAsync(a => a.AiSessionId == null && a.StateKey == key);
            if (state == null)
                return Json(new { ok = false, message = "Phiên gia hạn VietQR không tồn tại hoặc đã được xác nhận trước đó." });

            PendingLockerRenewDto? dto;
            try
            {
                dto = System.Text.Json.JsonSerializer.Deserialize<PendingLockerRenewDto>(state.StateValue);
            }
            catch
            {
                dto = null;
            }
            _context.AiStates.Remove(state);
            if (dto == null)
            {
                await _context.SaveChangesAsync();
                return Json(new { ok = false, message = "Dữ liệu phiên gia hạn không hợp lệ." });
            }

            var rental = await _context.LockerRentals.FirstOrDefaultAsync(r => r.Id == dto.RentalId && r.Status == "Đang thuê");
            if (rental == null)
            {
                await _context.SaveChangesAsync();
                return Json(new { ok = false, message = "Hợp đồng thuê tủ không còn hiệu lực." });
            }

            var cust = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == rental.CustomerId);
            var locker = await _context.Lockers.AsNoTracking().FirstOrDefaultAsync(l => l.Id == rental.LockerId);
            string custName = cust?.FullName ?? $"KH #{rental.CustomerId}";
            string lockerNum = locker?.LockerNumber ?? dto.LockerNumber;
            decimal fee = dto.Amount > 0 ? dto.Amount : (rental.MonthlyRent > 0 ? rental.MonthlyRent : 150000m);

            rental.EndDate = rental.EndDate.AddMonths(1);
            await _context.SaveChangesAsync();

            var adminUserId = await _context.Users.OrderBy(u => u.Id).Select(u => u.Id).FirstOrDefaultAsync();
            var (inv, _) = await CustomerCodeUtility.RecordCounterRevenueAsync(
                _context,
                rental.CustomerId,
                adminUserId > 0 ? adminUserId : 1,
                "TU",
                "vietqr",
                fee,
                "WEB_EXTEND_LOCKER",
                $"Hội viên {custName} tự gia hạn tủ {lockerNum} (+1 tháng) qua VietQR - Thu {fee:N0}đ.",
                isOnlineChannel: true);
            await tx.CommitAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new
            {
                eventType = "CUSTOMER_UPDATED",
                title = "Khách tự gia hạn tủ qua VietQR!",
                message = $"Hội viên {custName} tự gia hạn tủ {lockerNum} (+1 tháng) qua VietQR - Thu {fee:N0}đ (HĐ {inv.InvoiceCode}).",
                targetUrl = "/Customers?tab=hopdong"
            });

            return Json(new
            {
                ok = true,
                invoiceCode = inv.InvoiceCode,
                newEndDate = rental.EndDate.ToString("dd/MM/yyyy"),
                phoneNumber = cust?.PhoneNumber ?? "",
                message = $"Gia hạn tủ {lockerNum} thành công đến {rental.EndDate:dd/MM/yyyy} (HĐ {inv.InvoiceCode} - Thu {fee:N0}đ qua VietQR)!"
            });
        }

        [HttpPost("/Home/CancelLockerRenewQr")]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelLockerRenewQr(string pendingToken)
        {
            if (!string.IsNullOrWhiteSpace(pendingToken))
            {
                string key = $"LOCKER_RENEW_PENDING_{pendingToken.Trim()}";
                var state = await _context.AiStates.FirstOrDefaultAsync(a => a.AiSessionId == null && a.StateKey == key);
                if (state != null)
                {
                    _context.AiStates.Remove(state);
                    await _context.SaveChangesAsync();
                }
            }
            return Json(new { ok = true, message = "Đã hủy phiên gia hạn tủ qua VietQR." });
        }

        private class PendingLockerRenewDto
        {
            public string Token { get; set; } = "";
            public int RentalId { get; set; }
            public int CustomerId { get; set; }
            public string LockerNumber { get; set; } = "";
            public decimal Amount { get; set; }
            public DateTime CreatedAt { get; set; }
        }

        [AllowAnonymous]
        public IActionResult Privacy() => View();

        [AllowAnonymous]
        public IActionResult AccessDenied(string? returnUrl = null)
        {
            ViewData["Title"] = "Không có quyền truy cập (403)";
            ViewBag.DenialInfo = PermissionUtility.DescribeAccessDenial(_context, User, returnUrl);
            return View();
        }

        [AllowAnonymous]
        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error()
        {
            return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
        }
    }
}
