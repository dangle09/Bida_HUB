using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using QuanLyQuanBida.Data;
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
    // ===================================================================================
    // CONTROLLER: AI TRỢ LÝ BIDA THÔNG MINH (GEMINI LLM + SQL SERVER RAG + GUARDRAIL)
    // - Phân tích dữ liệu vận hành thực tế theo thời gian thực (có fallback Rule Engine)
    // - Lưu toàn bộ lịch sử phiên hội thoại & snapshot trạng thái phân tích vào SQL Server
    // ===================================================================================
    [Authorize(Policy = "ManagementAccess")]
    public class AiAssistantController : Controller
    {
        private readonly QuanLyQuanBidaContext _context;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IConfiguration _configuration;

        public AiAssistantController(
            QuanLyQuanBidaContext context,
            IHttpClientFactory httpClientFactory,
            IConfiguration configuration)
        {
            _context = context;
            _httpClientFactory = httpClientFactory;
            _configuration = configuration;
        }

        [Authorize(Policy = "AdminOrManager")]
        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> Index(int? sessionId = null)
        {
            ViewData["Title"] = "AI Trợ lý Bida - BOLT BILLIARDS";
            await BidaPricingUtility.SyncTableStatusesAsync(_context);
            int uid = GetCurrentUserId();
            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid);
            string fullName = StripRoleSuffix(user?.FullName ?? User.Identity?.Name ?? "Quản trị viên");

            var (sessions, ownerMap) = await GetAccessibleSessionsAsync(uid, take: 20);

            foreach (var s in sessions.Where(s => s.Title.StartsWith("Hỗ trợ nhanh (", StringComparison.OrdinalIgnoreCase)))
            {
                s.Title = "Hỗ trợ vận hành nhanh";
            }
            if (_context.ChangeTracker.HasChanges())
            {
                await _context.SaveChangesAsync();
            }

            // Nếu không chỉ định ?sessionId= thì gắn chặt theo phiên đăng nhập hiện tại (AuthSessionId).
            // Mỗi lần đăng xuất rồi đăng nhập lại sẽ tự động tạo 1 phiên trò chuyện mới kèm lời chào từ AI,
            // nhưng F5 hay chuyển tab trong cùng 1 lần đăng nhập vẫn giữ nguyên cuộc trò chuyện đang mở.
            string authSid = User.FindFirstValue("AuthSessionId") ?? "";
            string sidShort = authSid.Length > 12 ? authSid[..12] : authSid;
            string loginSessKey = !string.IsNullOrEmpty(sidShort) ? $"LOGIN_{uid}_{sidShort}" : "";
            string quickSessKey = !string.IsNullOrEmpty(sidShort) ? $"QUICK_{uid}_{sidShort}" : "";

            AiSession? activeSession = null;
            if (sessionId.HasValue)
            {
                activeSession = sessions.FirstOrDefault(s => s.Id == sessionId.Value);
            }
            else if (!string.IsNullOrEmpty(loginSessKey))
            {
                activeSession = await _context.AiSessions
                    .Where(s => s.UserId == uid && (s.SessionKey == loginSessKey || s.SessionKey == quickSessKey))
                    .OrderByDescending(s => s.LastActiveAt)
                    .FirstOrDefaultAsync();
                if (activeSession != null && !sessions.Any(s => s.Id == activeSession.Id))
                {
                    sessions.Insert(0, activeSession);
                }
            }
            else
            {
                activeSession = sessions.FirstOrDefault(s => s.UserId == uid && s.IsActive)
                    ?? sessions.FirstOrDefault(s => s.UserId == uid);
            }

            if (activeSession == null)
            {
                var prevActives = await _context.AiSessions
                    .Where(s => s.UserId == uid && s.IsActive)
                    .ToListAsync();
                foreach (var old in prevActives) old.IsActive = false;

                var now = DateTime.Now;
                activeSession = new AiSession
                {
                    UserId = uid,
                    SessionKey = !string.IsNullOrEmpty(loginSessKey) ? loginSessKey : $"SESS_{uid}_{now:yyyyMMddHHmmss}",
                    Title = $"Phiên hỗ trợ {now:dd/MM HH:mm}",
                    StartedAt = now,
                    LastActiveAt = now,
                    IsActive = true
                };
                _context.AiSessions.Add(activeSession);
                await _context.SaveChangesAsync();

                _context.AiMessages.Add(new AiMessage
                {
                    AiSessionId = activeSession.Id,
                    Role = "assistant",
                    Content = await BuildWelcomeSummaryAsync(fullName),
                    CreatedAt = now
                });
                await _context.SaveChangesAsync();
                sessions.Insert(0, activeSession);
                ownerMap[uid] = new AiSessionOwnerInfo
                {
                    FullName = fullName,
                    RoleLabel = ResolveHighestRoleTitle(User.IsInRole("Admin"), User.IsInRole("Manager"), User.IsInRole("Cashier"))
                };
            }

            ownerMap.TryGetValue(activeSession.UserId ?? uid, out var activeOwner);

            var messages = await _context.AiMessages.AsNoTracking()
                .Where(m => m.AiSessionId == activeSession.Id)
                .OrderBy(m => m.CreatedAt)
                .ThenBy(m => m.Id)
                .ToListAsync();

            // 4 Khối chỉ số thực từ SQL Server
            var today = DateTime.Today;
            var tables = await _context.BilliardTables.AsNoTracking().ToListAsync();
            var paidAllRaw = (await _context.Invoices.AsNoTracking()
                .Where(i => i.Status == "Đã thanh toán")
                .ToListAsync())
                .Where(i => !CustomerCodeUtility.IsWalletTopUpInvoice(i.InvoiceCode))
                .ToList();
            var paidPayTimes = await _context.InvoicePayments.AsNoTracking()
                .GroupBy(p => p.InvoiceId)
                .Select(g => new { InvoiceId = g.Key, PaidAt = g.Max(p => p.PaymentTime) })
                .ToDictionaryAsync(x => x.InvoiceId, x => x.PaidAt);
            DateTime EffectivePaidAt(Invoice i) => paidPayTimes.TryGetValue(i.Id, out var pt) ? pt : (i.EndTime ?? i.StartTime);
            var paidToday = paidAllRaw.Where(i => EffectivePaidAt(i) >= today).ToList();
            var pendingRes = await _context.Reservations.AsNoTracking()
                .CountAsync(r => r.Status == "Chờ xác nhận" || r.Status == "Đã xác nhận" || r.Status == "Đã đặt cọc");

            var invDetails = await _context.InvoiceDetails.AsNoTracking().ToListAsync();
            var items = await _context.ServiceItems.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s);
            var topSvc = invDetails.GroupBy(d => d.ServiceItemId)
                .Select(g => new
                {
                    Name = items.TryGetValue(g.Key, out var it) ? it.Name : $"SP #{g.Key}",
                    Qty = g.Sum(x => x.Quantity),
                    Rev = g.Sum(x => x.TotalAmount)
                })
                .OrderByDescending(x => x.Rev)
                .FirstOrDefault();

            var lowInv = await _context.Inventories.AsNoTracking()
                .Where(i => i.StockQuantity <= i.ReorderLevel)
                .ToListAsync();
            string lowSummary = lowInv.Any()
                ? string.Join(", ", lowInv.Take(3).Select(i => $"{(items.TryGetValue(i.ServiceItemId, out var it) ? it.Name : $"SP#{i.ServiceItemId}")} ({i.StockQuantity})"))
                : "Kho hàng ổn định 100%";

            var maintTables = tables.Where(t => t.Status == "Bảo trì").ToList();
            string maintSummary = maintTables.Any()
                ? string.Join(", ", maintTables.Select(t => t.Name))
                : "Tất cả bàn đang vận hành ổn định";

            var tiers = await _context.MembershipTiers.AsNoTracking().OrderBy(t => t.MinPoints).ToListAsync();
            int goldMin = tiers.Count >= 3 ? tiers[2].MinPoints : 500;
            var officialMembers = (await _context.Customers.AsNoTracking().OrderByDescending(c => c.AccumulatedPoints).ToListAsync())
                .Where(DropdownSortUtility.IsOfficialMember)
                .ToList();
            var topVip = officialMembers.FirstOrDefault();

            var lastSnapshot = await _context.AiStates.AsNoTracking()
                .FirstOrDefaultAsync(s => s.StateKey == "AI_INTELLIGENCE_SNAPSHOT");

            var vm = new AiAssistantPageViewModel
            {
                ActiveSession = activeSession,
                Sessions = sessions,
                Messages = messages,
                CurrentUserName = fullName,
                CurrentUserId = uid,
                ActiveSessionOwnerName = activeOwner?.FullName ?? fullName,
                ActiveSessionOwnerRole = activeOwner?.RoleLabel ?? "",
                SessionOwners = ownerMap,
                PlayingTables = tables.Count(t => t.Status == "Đang chơi"),
                TotalTables = tables.Count,
                VipPlayingTables = tables.Count(t => t.Name.Contains("VIP") && t.Status == "Đang chơi"),
                VipTotalTables = tables.Count(t => t.Name.Contains("VIP")),
                TodayRevenue = paidToday.Sum(i => i.TotalPayment),
                TodayInvoiceCount = paidToday.Count,
                PendingReservationsCount = pendingRes,
                TopComboTitle = topSvc != null ? $"{topSvc.Name} ({topSvc.Qty} lượt bán)" : "Chưa có dữ liệu F&B",
                TopComboRevenue = topSvc?.Rev ?? 0m,
                LowStockCount = lowInv.Count,
                LowStockSummary = lowSummary,
                MaintenanceTableCount = maintTables.Count,
                MaintenanceSummary = maintSummary,
                TotalCustomers = officialMembers.Count,
                VipCount = officialMembers.Count(c => c.AccumulatedPoints >= goldMin),
                TopVipName = topVip?.FullName ?? "Chưa có",
                TopVipPoints = topVip?.AccumulatedPoints ?? 0,
                LastTrainedAt = lastSnapshot?.UpdatedAt.ToString("dd/MM/yyyy HH:mm") ?? DateTime.Now.ToString("dd/MM/yyyy HH:mm")
            };

            return View(vm);
        }

        [Authorize(Policy = "AdminOrManager")]
        [HttpGet]
        public async Task<IActionResult> GetSessionData(int sessionId)
        {
            int uid = GetCurrentUserId();
            var session = await _context.AiSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sessionId);
            if (session == null || !await CanAccessSessionAsync(session, uid))
            {
                return Json(new { ok = false, message = "Bạn không có quyền truy cập hoặc phiên hội thoại không tồn tại." });
            }

            string ownerName = "Nhân sự";
            if (session.UserId.HasValue)
            {
                var ownerUser = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == session.UserId.Value);
                if (ownerUser != null) ownerName = StripRoleSuffix(ownerUser.FullName);
            }

            var msgs = await _context.AiMessages.AsNoTracking()
                .Where(m => m.AiSessionId == session.Id)
                .OrderBy(m => m.CreatedAt)
                .ThenBy(m => m.Id)
                .ToListAsync();

            return Json(new
            {
                ok = true,
                sessionId = session.Id,
                title = session.Title,
                ownerName,
                messages = msgs.Select(m => new
                {
                    role = m.Role,
                    content = m.Content,
                    time = m.CreatedAt.ToString("HH:mm")
                })
            });
        }

        [Authorize(Policy = "AdminOrManager")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SendMessage([FromForm] int sessionId, [FromForm] string prompt)
        {
            var cleanPrompt = ValidationUtility.CleanText(prompt);
            if (string.IsNullOrWhiteSpace(cleanPrompt))
            {
                return Json(new { ok = false, answer = "Vui lòng nhập câu hỏi để Trợ lý AI phân tích." });
            }

            int uid = GetCurrentUserId();
            var session = await _context.AiSessions.FindAsync(sessionId);
            if (session == null || !await CanAccessSessionAsync(session, uid))
            {
                return Json(new { ok = false, answer = "Bạn không có quyền truy cập hoặc phiên làm việc AI không tồn tại." });
            }

            var (answer, engine) = await AnalyzeWithAiOrRuleFallbackAsync(session.Id, cleanPrompt);

            _context.AiMessages.Add(new AiMessage
            {
                AiSessionId = session.Id,
                Role = "user",
                Content = ValidationUtility.Truncate(cleanPrompt, 3900),
                CreatedAt = DateTime.Now
            });
            _context.AiMessages.Add(new AiMessage
            {
                AiSessionId = session.Id,
                Role = "assistant",
                Content = ValidationUtility.Truncate(answer, 3900),
                CreatedAt = DateTime.Now
            });

            session.LastActiveAt = DateTime.Now;
            var state = await _context.AiStates.FirstOrDefaultAsync(s => s.AiSessionId == session.Id && s.StateKey == "LAST_INTENT");
            if (state == null)
            {
                _context.AiStates.Add(new AiState
                {
                    AiSessionId = session.Id,
                    StateKey = "LAST_INTENT",
                    StateValue = ValidationUtility.Truncate(cleanPrompt, 3900),
                    UpdatedAt = DateTime.Now
                });
            }
            else
            {
                state.StateValue = ValidationUtility.Truncate(cleanPrompt, 3900);
                state.UpdatedAt = DateTime.Now;
            }

            await _context.SaveChangesAsync();
            return Json(new { ok = true, answer, engine });
        }

        [Authorize(Policy = "AdminOrManager")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> NewSession()
        {
            int uid = GetCurrentUserId();
            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid);
            var s = new AiSession
            {
                UserId = uid,
                SessionKey = $"SESS_{DateTime.Now:yyyyMMddHHmmss}",
                Title = $"Phiên tư vấn {DateTime.Now:HH:mm dd/MM}",
                StartedAt = DateTime.Now,
                LastActiveAt = DateTime.Now,
                IsActive = true
            };
            _context.AiSessions.Add(s);
            await _context.SaveChangesAsync();

            _context.AiMessages.Add(new AiMessage
            {
                AiSessionId = s.Id,
                Role = "assistant",
                Content = await BuildWelcomeSummaryAsync(user?.FullName ?? "Quản trị viên"),
                CreatedAt = DateTime.Now
            });
            await _context.SaveChangesAsync();
            return RedirectToAction(nameof(Index), new { sessionId = s.Id });
        }

        [Authorize(Policy = "AdminOrManager")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ClearSession(int sessionId)
        {
            int uid = GetCurrentUserId();
            var session = await _context.AiSessions.FindAsync(sessionId);
            if (session == null || !await CanDeleteSessionAsync(session, uid))
            {
                TempData["ErrorMessage"] = "Bạn không có quyền (AI_MANAGE_SESSIONS) xóa lịch sử phiên hội thoại này.";
                return RedirectToAction(nameof(Index));
            }
            var msgs = await _context.AiMessages.Where(m => m.AiSessionId == sessionId).ToListAsync();
            if (msgs.Any()) _context.AiMessages.RemoveRange(msgs);
            await _context.SaveChangesAsync();
            TempData["SuccessMessage"] = "Đã dọn sạch lịch sử tin nhắn trong phiên AI hiện tại.";
            return RedirectToAction(nameof(Index), new { sessionId });
        }

        [Authorize(Policy = "AdminOrManager")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteSession(int sessionId, int? activeSessionId = null)
        {
            int uid = GetCurrentUserId();
            var session = await _context.AiSessions.FindAsync(sessionId);
            if (session == null)
            {
                TempData["ErrorMessage"] = "Phiên hội thoại AI không tồn tại hoặc đã được xóa trước đó.";
                return RedirectToAction(nameof(Index));
            }
            if (!await CanDeleteSessionAsync(session, uid))
            {
                TempData["ErrorMessage"] = "Bạn không có quyền (AI_MANAGE_SESSIONS) xóa phiên hội thoại này.";
                return RedirectToAction(nameof(Index), activeSessionId.HasValue ? new { sessionId = activeSessionId.Value } : null);
            }

            string deletedTitle = session.Title;
            await DeleteSessionCascadeAsync(session);
            TempData["SuccessMessage"] = $"Đã xóa phiên hội thoại AI '{deletedTitle}'.";

            if (activeSessionId.HasValue && activeSessionId.Value != sessionId)
            {
                return RedirectToAction(nameof(Index), new { sessionId = activeSessionId.Value });
            }
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteQuickSession([FromForm] int sessionId, [FromForm] int? activeSessionId = null)
        {
            int uid = GetCurrentUserId();
            var session = await _context.AiSessions.FindAsync(sessionId);
            if (session == null)
            {
                return Json(new { ok = false, message = "Phiên hội thoại không tồn tại hoặc đã bị xóa." });
            }
            if (!await CanDeleteSessionAsync(session, uid))
            {
                return Json(new { ok = false, message = "Bạn không có quyền (AI_MANAGE_SESSIONS) xóa phiên hội thoại này." });
            }

            await DeleteSessionCascadeAsync(session);

            int? nextId = (activeSessionId.HasValue && activeSessionId.Value != sessionId) ? activeSessionId.Value : null;
            return await GetQuickHistory(nextId);
        }

        [Authorize(Policy = "AdminOrManager")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RetrainSnapshot(int sessionId)
        {
            var paidTotal = await _context.Invoices.AsNoTracking().Where(i => i.Status == "Đã thanh toán").SumAsync(i => (decimal?)i.TotalPayment) ?? 0m;
            var totalInv = await _context.Invoices.AsNoTracking().CountAsync();
            var lowCnt = await _context.Inventories.AsNoTracking().CountAsync(i => i.StockQuantity <= i.ReorderLevel);

            var payload = JsonSerializer.Serialize(new
            {
                TrainedAt = DateTime.Now,
                TotalPaidRevenue = paidTotal,
                InvoiceCount = totalInv,
                LowStockItems = lowCnt
            });

            var snap = await _context.AiStates.FirstOrDefaultAsync(s => s.StateKey == "AI_INTELLIGENCE_SNAPSHOT");
            if (snap == null)
            {
                _context.AiStates.Add(new AiState
                {
                    AiSessionId = sessionId,
                    StateKey = "AI_INTELLIGENCE_SNAPSHOT",
                    StateValue = payload,
                    UpdatedAt = DateTime.Now
                });
            }
            else
            {
                snap.StateValue = payload;
                snap.UpdatedAt = DateTime.Now;
            }
            await _context.SaveChangesAsync();
            TempData["SuccessMessage"] = $"Đã đồng bộ lại dữ liệu huấn luyện AI từ {totalInv} hóa đơn & {lowCnt} cảnh báo kho trong SQL Server!";
            return RedirectToAction(nameof(Index), new { sessionId });
        }

        [HttpGet]
        public async Task<IActionResult> GetQuickHistory(int? sessionId = null)
        {
            int uid = GetCurrentUserId();
            var (sessions, ownerMap) = await GetAccessibleSessionsAsync(uid, take: 20);

            AiSession? activeSession = null;
            if (sessionId.HasValue)
            {
                activeSession = sessions.FirstOrDefault(s => s.Id == sessionId.Value);
                if (activeSession == null)
                {
                    var probe = await _context.AiSessions.FindAsync(sessionId.Value);
                    if (probe != null && await CanAccessSessionAsync(probe, uid))
                    {
                        activeSession = probe;
                        sessions.Insert(0, probe);
                    }
                    else
                    {
                        return Json(new { ok = false, message = "Bạn không có quyền truy cập phiên hội thoại này." });
                    }
                }
            }
            else
            {
                activeSession = await GetOrCreateQuickSessionAsync();
                if (!sessions.Any(s => s.Id == activeSession.Id))
                {
                    sessions.Insert(0, activeSession);
                }
            }

            var msgs = await _context.AiMessages.AsNoTracking()
                .Where(m => m.AiSessionId == activeSession.Id)
                .OrderByDescending(m => m.Id)
                .Take(30)
                .ToListAsync();
            msgs.Reverse();

            bool canManageAiSessions = await PermissionUtility.HasPermissionAsync(_context, User, PermissionUtility.AiManageSessions);
            return Json(new
            {
                ok = true,
                activeSessionId = activeSession.Id,
                activeSessionTitle = activeSession.Title,
                canManageSessions = canManageAiSessions,
                sessions = FormatMiniSessionsPayload(sessions, ownerMap, uid, activeSession.Id, canManageAiSessions),
                messages = msgs.Select(m => new
                {
                    role = m.Role,
                    content = m.Content,
                    time = m.CreatedAt.ToString("HH:mm")
                })
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> NewQuickSession()
        {
            int uid = GetCurrentUserId();
            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid);
            string fullName = StripRoleSuffix(user?.FullName ?? User.Identity?.Name ?? "Nhân sự");
            var now = DateTime.Now;
            var s = new AiSession
            {
                UserId = uid,
                SessionKey = $"QUICK_{uid}_{now:yyyyMMddHHmmss}",
                Title = $"Phiên tư vấn {now:HH:mm dd/MM}",
                StartedAt = now,
                LastActiveAt = now,
                IsActive = true
            };
            _context.AiSessions.Add(s);
            await _context.SaveChangesAsync();

            _context.AiMessages.Add(new AiMessage
            {
                AiSessionId = s.Id,
                Role = "assistant",
                Content = "Xin chào! Phiên trò chuyện mới đã sẵn sàng. Bạn cần tra cứu bàn trống, đặt bàn, tồn kho, ca trực hay hóa đơn hôm nay?",
                CreatedAt = now
            });
            await _context.SaveChangesAsync();

            return await GetQuickHistory(s.Id);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> QuickChat([FromForm] string prompt, [FromForm] int? sessionId = null)
        {
            var cleanPrompt = ValidationUtility.CleanText(prompt);
            if (string.IsNullOrWhiteSpace(cleanPrompt))
            {
                return Json(new { ok = false, answer = "Vui lòng nhập câu hỏi để AI hỗ trợ ngay." });
            }

            int uid = GetCurrentUserId();
            await BidaPricingUtility.SyncTableStatusesAsync(_context);

            AiSession? session = null;
            if (sessionId.HasValue && sessionId.Value > 0)
            {
                session = await _context.AiSessions.FindAsync(sessionId.Value);
                if (session == null || !await CanAccessSessionAsync(session, uid))
                {
                    return Json(new { ok = false, answer = "Bạn không có quyền gửi tin nhắn vào phiên hội thoại này." });
                }
            }
            session ??= await GetOrCreateQuickSessionAsync();

            var (answer, engine) = await AnalyzeWithAiOrRuleFallbackAsync(session.Id, cleanPrompt);

            var now = DateTime.Now;
            _context.AiMessages.Add(new AiMessage
            {
                AiSessionId = session.Id,
                Role = "user",
                Content = ValidationUtility.Truncate(cleanPrompt, 3900),
                CreatedAt = now
            });
            _context.AiMessages.Add(new AiMessage
            {
                AiSessionId = session.Id,
                Role = "assistant",
                Content = ValidationUtility.Truncate(answer, 3900),
                CreatedAt = now
            });
            session.LastActiveAt = now;
            await _context.SaveChangesAsync();

            return Json(new { ok = true, sessionId = session.Id, answer, engine, time = now.ToString("HH:mm") });
        }

        private async Task<(string Answer, string Engine)> AnalyzeWithAiOrRuleFallbackAsync(int sessionId, string cleanPrompt)
        {
            if (BoltAiService.IsClearlyOffTopic(cleanPrompt))
            {
                return (
                    $"⚠️ <strong>Phạm vi Trợ lý Điều hành BOLT:</strong> Tôi chỉ hỗ trợ phân tích dữ liệu vận hành CLB Bida (doanh thu, bàn chơi, tồn kho, ca POS, nhân sự, giải đấu), không giải toán/viết code hoặc xử lý nội dung ngoài nghiệp vụ quán.",
                    "Guardrail"
                );
            }

            var aiCfg = BoltAiService.GetEffectiveConfig(_context, _configuration);
            if (BoltAiService.HasConfiguredKey(aiCfg))
            {
                var recentHistory = await _context.AiMessages.AsNoTracking()
                    .Where(m => m.AiSessionId == sessionId)
                    .OrderByDescending(m => m.Id)
                    .Take(6)
                    .ToListAsync();
                recentHistory.Reverse();

                string staffName = StripRoleSuffix(User.Identity?.Name ?? "Quản trị viên");
                string adminRag = await BoltAiService.BuildAdminRagContextAsync(_context, User);
                string sysPrompt = BoltAiService.BuildAdminSystemInstruction(adminRag, staffName);

                var llmRes = await BoltAiService.TryGenerateGeminiReplyAsync(_httpClientFactory, aiCfg, sysPrompt, recentHistory, cleanPrompt);
                if (llmRes.UsedLlm)
                {
                    if (llmRes.IsOffTopic)
                    {
                        return (
                            $"⚠️ Câu hỏi ngoài phạm vi điều hành <strong>BOLT BILLIARDS POS</strong>. Vui lòng hỏi về <em>bàn &amp; đặt chỗ</em>, <em>doanh thu &amp; hóa đơn</em>, <em>tồn kho &amp; giá vốn MAC</em>, <em>ca trực POS</em> hoặc <em>giải đấu &amp; hội viên</em>.",
                            llmRes.EngineLabel
                        );
                    }
                    return (llmRes.HtmlReply, llmRes.EngineLabel);
                }
            }

            return (await AnalyzeRealDatabaseQueryAsync(cleanPrompt), "SQL Rule Engine");
        }

        private async Task<AiSession> GetOrCreateQuickSessionAsync()
        {
            int uid = GetCurrentUserId();
            bool isAdmin = User.IsInRole("Admin");
            bool isManager = !isAdmin && User.IsInRole("Manager");
            bool isCashier = !isAdmin && !isManager && User.IsInRole("Cashier");
            bool isWaiter = !isAdmin && !isManager && !isCashier;

            string authSid = User.FindFirstValue("AuthSessionId") ?? "";
            string sidShort = authSid.Length > 12 ? authSid[..12] : authSid;
            string loginSessKey = !string.IsNullOrEmpty(sidShort) ? $"LOGIN_{uid}_{sidShort}" : "";
            string quickSessKey = !string.IsNullOrEmpty(sidShort) ? $"QUICK_{uid}_{sidShort}" : "";

            AiSession? session = !string.IsNullOrEmpty(quickSessKey)
                ? await _context.AiSessions
                    .Where(s => s.UserId == uid && (s.SessionKey == loginSessKey || s.SessionKey == quickSessKey))
                    .OrderByDescending(s => s.LastActiveAt)
                    .FirstOrDefaultAsync()
                : await _context.AiSessions
                    .Where(s => s.UserId == uid && s.IsActive)
                    .OrderByDescending(s => s.LastActiveAt)
                    .FirstOrDefaultAsync();

            if (session == null)
            {
                var prevActives = await _context.AiSessions
                    .Where(s => s.UserId == uid && s.IsActive)
                    .ToListAsync();
                foreach (var old in prevActives) old.IsActive = false;

                var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid);
                string fullName = StripRoleSuffix(user?.FullName ?? User.Identity?.Name ?? "Nhân sự");
                string greeting = isWaiter
                    ? $"Xin chào <strong>{fullName}</strong>! Trợ lý AI chế độ <strong>Phục vụ (Waiter)</strong> sẵn sàng hỗ trợ tra cứu <strong>bàn trống theo khu vực</strong>, <strong>menu đồ ăn/uống &amp; giá bán</strong>, <strong>bảng giá giờ bàn</strong>, <strong>lịch trực cá nhân</strong> và <strong>quy trình mở bàn POS</strong> (dữ liệu tài chính, kho MAC &amp; khách VIP được khóa an toàn)."
                    : isCashier
                        ? $"Xin chào <strong>{fullName}</strong>! Trợ lý AI chế độ <strong>Thu ngân (Cashier)</strong> sẵn sàng hỗ trợ <strong>sơ đồ bàn &amp; đặt chỗ</strong>, <strong>hóa đơn đang mở bàn</strong>, <strong>menu &amp; bảng giá</strong>, <strong>hội viên VIP/tủ đồ</strong> và <strong>ca trực POS</strong> (ẩn doanh thu tổng CLB, giá vốn kho &amp; bảng lương)."
                        : isManager
                            ? $"Xin chào <strong>{fullName}</strong>! Trợ lý AI chế độ <strong>Quản lý (Manager)</strong> sẵn sàng hỗ trợ <strong>vận hành bàn, đặt chỗ, kho hàng, giải đấu, hội viên VIP &amp; phân ca POS</strong> (dữ liệu Doanh thu/Lợi nhuận tuân theo quyền <code>VIEW_REPORTS</code>)."
                            : await BuildWelcomeSummaryAsync(fullName);

                var now = DateTime.Now;
                session = new AiSession
                {
                    UserId = uid,
                    SessionKey = !string.IsNullOrEmpty(quickSessKey) ? quickSessKey : $"QUICK_{uid}_{now:yyyyMMddHHmmss}",
                    Title = $"Hỗ trợ nhanh {now:dd/MM HH:mm}",
                    StartedAt = now,
                    LastActiveAt = now,
                    IsActive = true
                };
                _context.AiSessions.Add(session);
                await _context.SaveChangesAsync();

                _context.AiMessages.Add(new AiMessage
                {
                    AiSessionId = session.Id,
                    Role = "assistant",
                    Content = greeting,
                    CreatedAt = now
                });
                await _context.SaveChangesAsync();
            }
            else if (session.Title.StartsWith("Hỗ trợ nhanh (", StringComparison.OrdinalIgnoreCase))
            {
                session.Title = "Hỗ trợ vận hành nhanh";
                await _context.SaveChangesAsync();
            }

            return session;
        }

        private async Task<(List<AiSession> Sessions, Dictionary<int, AiSessionOwnerInfo> OwnerMap)> GetAccessibleSessionsAsync(int currentUserId, int take = 20)
        {
            var allUsers = await _context.Users.AsNoTracking().ToListAsync();
            var userRoles = await (from ur in _context.UserRoles.AsNoTracking()
                                   join r in _context.Roles.AsNoTracking() on ur.RoleId equals r.Id
                                   select new { ur.UserId, RoleName = r.Name })
                .ToListAsync();

            var roleLookup = userRoles
                .GroupBy(x => x.UserId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.RoleName).ToHashSet(StringComparer.OrdinalIgnoreCase));

            var ownerMap = new Dictionary<int, AiSessionOwnerInfo>();
            foreach (var u in allUsers)
            {
                roleLookup.TryGetValue(u.Id, out var rSet);
                rSet ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                ownerMap[u.Id] = new AiSessionOwnerInfo
                {
                    FullName = StripRoleSuffix(u.FullName),
                    RoleLabel = ResolveHighestRoleTitle(rSet.Contains("Admin"), rSet.Contains("Manager"), rSet.Contains("Cashier"))
                };
            }

            bool isAdmin = User.IsInRole("Admin");
            bool isManager = !isAdmin && User.IsInRole("Manager");

            var candidateSessions = await _context.AiSessions
                .Where(s => s.UserId != null)
                .OrderByDescending(s => s.LastActiveAt)
                .ThenByDescending(s => s.Id)
                .Take(Math.Max(take * 4, 60))
                .ToListAsync();

            var filtered = candidateSessions
                .Where(s => IsSessionPermitted(s.UserId, currentUserId, isAdmin, isManager, roleLookup))
                .Take(take)
                .ToList();

            return (filtered, ownerMap);
        }

        private async Task<bool> CanAccessSessionAsync(AiSession? session, int currentUserId)
        {
            if (session == null || !session.UserId.HasValue) return false;
            if (User.IsInRole("Admin")) return true;
            if (session.UserId.Value == currentUserId) return true;
            if (!User.IsInRole("Manager")) return false;

            var ownerRoles = await (from ur in _context.UserRoles.AsNoTracking()
                                    join r in _context.Roles.AsNoTracking() on ur.RoleId equals r.Id
                                    where ur.UserId == session.UserId.Value
                                    select r.Name)
                .ToListAsync();
            var rSet = ownerRoles.ToHashSet(StringComparer.OrdinalIgnoreCase);
            return (rSet.Contains("Cashier") || rSet.Contains("Waiter")) && !rSet.Contains("Admin") && !rSet.Contains("Manager");
        }

        private static bool IsSessionPermitted(
            int? sessionUserId,
            int currentUserId,
            bool isAdmin,
            bool isManager,
            Dictionary<int, HashSet<string>> roleLookup)
        {
            if (!sessionUserId.HasValue) return false;
            if (isAdmin) return true;
            if (sessionUserId.Value == currentUserId) return true;
            if (!isManager) return false;

            if (!roleLookup.TryGetValue(sessionUserId.Value, out var ownerRoles)) return false;
            return (ownerRoles.Contains("Cashier") || ownerRoles.Contains("Waiter")) && !ownerRoles.Contains("Admin") && !ownerRoles.Contains("Manager");
        }

        private async Task<bool> CanDeleteSessionAsync(AiSession? session, int currentUserId)
        {
            if (session == null) return false;
            if (!await PermissionUtility.HasPermissionAsync(_context, User, PermissionUtility.AiManageSessions))
                return false;
            return await CanAccessSessionAsync(session, currentUserId);
        }

        private async Task DeleteSessionCascadeAsync(AiSession session)
        {
            int sid = session.Id;
            var msgs = await _context.AiMessages.Where(m => m.AiSessionId == sid).ToListAsync();
            if (msgs.Any()) _context.AiMessages.RemoveRange(msgs);

            var states = await _context.AiStates.Where(s => s.AiSessionId == sid).ToListAsync();
            foreach (var st in states)
            {
                if (string.Equals(st.StateKey, "AI_INTELLIGENCE_SNAPSHOT", StringComparison.OrdinalIgnoreCase))
                {
                    st.AiSessionId = null;
                }
                else
                {
                    _context.AiStates.Remove(st);
                }
            }

            _context.AiSessions.Remove(session);
            await _context.SaveChangesAsync();
        }

        private static string ResolveHighestRoleTitle(bool isAdmin, bool isManager, bool isCashier)
        {
            if (isAdmin) return "Admin";
            if (isManager) return "Quản lý";
            if (isCashier) return "Thu ngân";
            return "Phục vụ";
        }

        private static IEnumerable<object> FormatMiniSessionsPayload(
            List<AiSession> sessions,
            Dictionary<int, AiSessionOwnerInfo> ownerMap,
            int currentUserId,
            int activeSessionId,
            bool canManageSessions)
        {
            return sessions.Select(s =>
            {
                ownerMap.TryGetValue(s.UserId ?? 0, out var info);
                return new
                {
                    id = s.Id,
                    title = s.Title,
                    isActive = s.Id == activeSessionId,
                    isMine = s.UserId == currentUserId,
                    canDelete = canManageSessions,
                    ownerName = info?.FullName ?? "Nhân sự",
                    ownerRole = info?.RoleLabel ?? "",
                    time = s.LastActiveAt.ToString("dd/MM HH:mm")
                };
            });
        }

        private static string StripRoleSuffix(string? name)
        {
            var cleaned = StaffOperationsUtility.StripRoleSuffix(name);
            return string.IsNullOrWhiteSpace(cleaned) ? "Nhân sự" : cleaned;
        }

        private async Task<string> BuildWelcomeSummaryAsync(string userName)
        {
            int playing = await _context.BilliardTables.AsNoTracking().CountAsync(t => t.Status == "Đang chơi");
            int total = await _context.BilliardTables.AsNoTracking().CountAsync();
            bool canViewReports = await PermissionUtility.HasPermissionAsync(_context, User, PermissionUtility.ViewReports);
            if (!canViewReports)
            {
                return $"Xin chào <strong>{userName}</strong>! Hệ thống AI đang đồng bộ dữ liệu thực tế: <strong>{playing}/{total} bàn đang chơi</strong>. Chế độ Quản lý sẵn sàng hỗ trợ phân tích bàn, kho hàng, giải đấu, hội viên VIP &amp; phân ca (số liệu doanh thu ẩn theo quyền <code>VIEW_REPORTS</code>).";
            }

            var today = DateTime.Today;
            var paidList842 = (await _context.Invoices.AsNoTracking()
                .Where(i => i.Status == "Đã thanh toán")
                .ToListAsync())
                .Where(i => !CustomerCodeUtility.IsWalletTopUpInvoice(i.InvoiceCode))
                .ToList();
            var payTimeMap842 = await _context.InvoicePayments.AsNoTracking()
                .GroupBy(p => p.InvoiceId)
                .Select(g => new { InvoiceId = g.Key, PaidAt = g.Max(p => p.PaymentTime) })
                .ToDictionaryAsync(x => x.InvoiceId, x => x.PaidAt);
            var todayList842 = paidList842
                .Where(i => (payTimeMap842.TryGetValue(i.Id, out var pt) ? pt : (i.EndTime ?? i.StartTime)) >= today)
                .ToList();
            decimal revToday = todayList842.Sum(i => i.TotalPayment);
            int cntToday = todayList842.Count;

            return $"Xin chào <strong>{userName}</strong>! Hệ thống AI đang đồng bộ dữ liệu thực tế: <strong>{playing}/{total} bàn đang chơi</strong>, doanh thu hôm nay <strong>{revToday:N0} đ</strong> từ <strong>{cntToday} hóa đơn</strong>. Bạn muốn phân tích chỉ số nào?";
        }

        private static string RemoveDiacritics(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            var normalized = text.Normalize(System.Text.NormalizationForm.FormD);
            var sb = new System.Text.StringBuilder(normalized.Length);
            foreach (var ch in normalized)
            {
                var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch);
                if (cat != System.Globalization.UnicodeCategory.NonSpacingMark)
                {
                    sb.Append(ch == 'đ' ? 'd' : ch == 'Đ' ? 'D' : ch);
                }
            }
            return sb.ToString().Normalize(System.Text.NormalizationForm.FormC).ToLowerInvariant();
        }

        private async Task<string> AnalyzeRealDatabaseQueryAsync(string query)
        {
            var rawLower = query.Trim().ToLowerInvariant();
            var q = RemoveDiacritics(query);
            var today = DateTime.Today;
            var now = DateTime.Now;

            static bool MatchesPhrase(string source, string phrase)
            {
                var pattern = $@"(?<!\p{{L}})(?<!\d){System.Text.RegularExpressions.Regex.Escape(phrase)}(?!\p{{L}})(?!\d)";
                return System.Text.RegularExpressions.Regex.IsMatch(source, pattern);
            }

            bool HasAny(params string[] keys) => keys.Any(k => MatchesPhrase(q, k) || MatchesPhrase(rawLower, k));
            bool isAdmin = User.IsInRole("Admin");
            bool isManager = !isAdmin && User.IsInRole("Manager");
            bool isCashier = !isAdmin && !isManager && User.IsInRole("Cashier");
            bool isWaiter = !isAdmin && !isManager && !isCashier;
            bool canViewReports = (isAdmin || isManager) && await PermissionUtility.HasPermissionAsync(_context, User, PermissionUtility.ViewReports);
            bool canHr = (isAdmin || isManager) && await PermissionUtility.HasPermissionAsync(_context, User, PermissionUtility.HrManagement);
            bool canStock = (isAdmin || isManager) && await PermissionUtility.HasPermissionAsync(_context, User, PermissionUtility.StockImport);

            // 1. HƯỚNG DẪN NGHIỆP VỤ & QUY TRÌNH VẬN HÀNH (THEO VAI TRÒ)
            if (HasAny("quy trinh", "huong dan", "lam sao", "cach ", "nghiep vu", "he thong co", "mo ca", "ket ca", "hut ket", "thieu tien", "thua tien"))
            {
                if (isWaiter)
                {
                    return "<strong>Quy trình chuẩn dành cho Phục vụ (Waiter Order — Cashier Thu tiền):</strong><br/>" +
                           "• <strong>1. Điều kiện mở bàn:</strong> Quầy POS bắt buộc phải có Thu ngân/Quản lý đã <em>Mở ca (OPEN)</em> trước đó.<br/>" +
                           "• <strong>2. Mở bàn &amp; Order tại bàn:</strong> Bấm <em>Mở Bàn / Gọi món F&amp;B / Đổi bàn</em> trên điện thoại hoặc POS — hệ thống ghi nhận <em>Người tạo đơn</em> của bạn.<br/>" +
                           "• <strong>3. Không chạm két &amp; thanh toán:</strong> Khi khách gọi tính tiền, vui lòng báo Thu ngân đang trực ca bấm <em>Thanh toán (Checkout)</em>.";
                }
                return "<strong>Quy trình Nghiệp vụ Chuẩn tại BOLT BILLIARDS POS (2 Ca: Sáng &amp; Tối):</strong><br/>" +
                       "• <strong>1. Mở ca làm việc (Admin / Manager / Cashier):</strong> Vào POS tự hiện Popup <em>Mở ca</em> để xác nhận quỹ đầu ca (tự gợi ý từ tiền để lại ca trước). Manager/Admin có quyền <em>Kết thúc ca hộ (Force Close)</em>.<br/>" +
                       "• <strong>2. Phục vụ, Thu/Chi két &amp; Thu ngân:</strong> Hỗ trợ <em>Mở bàn ngay</em>, <em>Đặt trước</em>, <em>Thu/Chi lặt vặt trong ca</em> (cộng/trừ lý thuyết két, không tính nhầm doanh thu), <em>VietQR</em> &amp; in K80.<br/>" +
                       "• <strong>3. Kết thúc ca &amp; Tự động đăng xuất:</strong> Nhập thực đếm két, bắt buộc ghi lý do nếu lệch két; giữ nguyên bàn đang chơi và tự động đăng xuất để ca sau nhận két mới.<br/>" +
                       "• <strong>4. Xử lý Hụt két &amp; Trừ lương:</strong> Ca hụt két gắn cảnh báo đỏ tại <em>Nhân sự → Chấm công &amp; Ca POS</em> để Admin/Manager bấm <em>Phạt trừ lương</em> đồng bộ sang Bảng lương cuối tháng.";
            }

            // 2. HÓA ĐƠN ĐANG MỞ / PHƯƠNG THỨC THANH TOÁN / HỦY BILL
            if (HasAny("hoa don", "bill", "vietqr", "tien mat", "chuyen khoan", "quet the", "chua thanh toan", "huy don", "huy hoa don", "thanh toan"))
            {
                if (isWaiter)
                {
                    return "Vai trò <strong>Phục vụ (Waiter)</strong> không có quyền truy cập Hóa đơn hay Thanh toán (<code>POS_CASHIER</code> / <code>CashierOrAbove</code>). Khi khách gọi tính tiền, bạn vui lòng báo cho Thu ngân đang mở ca trên quầy POS.";
                }
                var openBills = await _context.Invoices.AsNoTracking().Where(i => i.Status == "Đang chơi").OrderBy(i => i.StartTime).ToListAsync();
                var tablesDict = await _context.BilliardTables.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name);
                var custDict = await _context.Customers.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.FullName);

                var openLines = openBills.Take(8).Select(b =>
                {
                    string tName = tablesDict.TryGetValue(b.BilliardTableId, out var tn) ? tn : $"Bàn #{b.BilliardTableId}";
                    string cName = custDict.TryGetValue(b.CustomerId, out var cn) ? cn : "Khách";
                    int mins = Math.Max(1, (int)(now - b.StartTime).TotalMinutes);
                    return $"• <code>{b.InvoiceCode}</code> — {tName} (<strong>{cName}</strong>, {mins} phút, F&amp;B: {b.ServiceAmount:N0}đ)";
                }).ToList();

                string openSummary = openLines.Any()
                    ? string.Join("<br/>", openLines)
                    : "• Hiện không có hóa đơn nào đang mở trên bàn.";

                if (!canViewReports)
                {
                    return $"<strong>Hóa đơn đang mở bàn ({openBills.Count} bill):</strong><br/>{openSummary}<br/>" +
                           $"<span class='text-muted'>(Số liệu tổng thu toàn CLB yêu cầu quyền VIEW_REPORTS trong Ma trận Quyền)</span>";
                }

                var payMap936 = await _context.InvoicePayments.AsNoTracking()
                    .GroupBy(p => p.InvoiceId)
                    .Select(g => new { InvoiceId = g.Key, PaidAt = g.Max(p => p.PaymentTime) })
                    .ToDictionaryAsync(x => x.InvoiceId, x => x.PaidAt);
                var todayPaid = (await _context.Invoices.AsNoTracking().Where(i => i.Status == "Đã thanh toán").ToListAsync())
                    .Where(i => !CustomerCodeUtility.IsWalletTopUpInvoice(i.InvoiceCode)
                        && (payMap936.TryGetValue(i.Id, out var pt) ? pt : (i.EndTime ?? i.StartTime)) >= today)
                    .ToList();
                var todayPaidIds = todayPaid.Select(i => i.Id).ToHashSet();
                var pmNames = await _context.PaymentMethods.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name);
                var paysToday = todayPaidIds.Any()
                    ? await _context.InvoicePayments.AsNoTracking().Where(p => todayPaidIds.Contains(p.InvoiceId)).ToListAsync()
                    : new List<InvoicePayment>();

                decimal cashAmt = 0m, qrAmt = 0m, cardAmt = 0m, walletAmt = 0m;
                foreach (var p in paysToday)
                {
                    string nm = pmNames.TryGetValue(p.PaymentMethodId, out var m) ? m : "";
                    switch (CustomerCodeUtility.ClassifyPaymentMethodKey(nm))
                    {
                        case "cash": cashAmt += p.Amount; break;
                        case "qr": qrAmt += p.Amount; break;
                        case "wallet": walletAmt += p.Amount; break;
                        default: cardAmt += p.Amount; break;
                    }
                }
                int cancelledCount = await _context.Invoices.AsNoTracking().CountAsync(i => i.Status == "Đã hủy");

                return $"<strong>Thống kê Hóa đơn &amp; Thanh toán (SQL Live):</strong><br/>" +
                       $"• Bill đang mở ({openBills.Count} bàn):<br/>{openSummary}<br/>" +
                       $"• Đã thu hôm nay ({todayPaid.Count} bill): Tiền mặt <strong>{cashAmt:N0}đ</strong> | VietQR <strong>{qrAmt:N0}đ</strong> | Thẻ <strong>{cardAmt:N0}đ</strong> | Ví HV <strong>{walletAmt:N0}đ</strong>.<br/>" +
                       $"• Tổng hóa đơn đã hủy trong hệ thống: <strong>{cancelledCount} bill</strong>.";
            }

            // 3. DOANH THU, CHI PHÍ & LỢI NHUẬN
            if (HasAny("doanh thu", "loi nhuan", "bao cao", "tai chinh", "phieu chi", "chi phi", "thu chi", "tien gio", "lai"))
            {
                if (!canViewReports)
                {
                    return isWaiter
                        ? "Vai trò <strong>Phục vụ (Waiter)</strong> không có quyền xem doanh thu &amp; tài chính (<code>VIEW_REPORTS</code>). Bạn có thể hỏi về <strong>bàn trống</strong>, <strong>menu bán hàng</strong>, <strong>bảng giá bàn</strong> hoặc <strong>lịch trực cá nhân</strong>."
                        : "Tài khoản hiện tại chưa được cấp quyền <strong>VIEW_REPORTS</strong> trong Ma trận Quyền để xem thống kê doanh thu &amp; lợi nhuận.";
                }

                var monthStart = new DateTime(today.Year, today.Month, 1);
                var payMap976 = await _context.InvoicePayments.AsNoTracking()
                    .GroupBy(p => p.InvoiceId)
                    .Select(g => new { InvoiceId = g.Key, PaidAt = g.Max(p => p.PaymentTime) })
                    .ToDictionaryAsync(x => x.InvoiceId, x => x.PaidAt);
                DateTime EffPaid976(Invoice i) => payMap976.TryGetValue(i.Id, out var pt) ? pt : (i.EndTime ?? i.StartTime);
                var paidAll = (await _context.Invoices.AsNoTracking().Where(i => i.Status == "Đã thanh toán").ToListAsync())
                    .Where(i => !CustomerCodeUtility.IsWalletTopUpInvoice(i.InvoiceCode))
                    .ToList();
                var todayPaid = paidAll.Where(i => EffPaid976(i) >= today).ToList();
                var yestPaid = paidAll.Where(i => EffPaid976(i) >= today.AddDays(-1) && EffPaid976(i) < today).ToList();
                var monthPaid = paidAll.Where(i => EffPaid976(i) >= monthStart).ToList();
                decimal vouchersAll = await _context.PaymentVouchers.AsNoTracking().Where(v => !v.Code.StartsWith("PC-HC-")).SumAsync(v => (decimal?)v.Amount) ?? 0m;
                decimal vouchersToday = await _context.PaymentVouchers.AsNoTracking().Where(v => v.CreatedAt >= today && !v.Code.StartsWith("PC-HC-")).SumAsync(v => (decimal?)v.Amount) ?? 0m;

                decimal revToday = todayPaid.Sum(i => i.TotalPayment);
                decimal revYest = yestPaid.Sum(i => i.TotalPayment);
                decimal revMonth = monthPaid.Sum(i => i.TotalPayment);
                decimal totalAll = paidAll.Sum(i => i.TotalPayment);

                return $"<strong>Phân tích Doanh thu &amp; Lợi nhuận (SQL Live):</strong><br/>" +
                       $"• Hôm nay: <strong>{revToday:N0} đ</strong> ({todayPaid.Count} bill — Tiền bàn: {todayPaid.Sum(x => x.TableAmount):N0}đ, F&amp;B/Phí: {todayPaid.Sum(x => x.ServiceAmount):N0}đ | Chi trong ngày: {vouchersToday:N0}đ).<br/>" +
                       $"• Hôm qua: <strong>{revYest:N0} đ</strong> ({yestPaid.Count} bill) | Tháng {today.Month}/{today.Year}: <strong>{revMonth:N0} đ</strong> ({monthPaid.Count} bill).<br/>" +
                       $"• Lũy kế toàn hệ thống: Thu <strong>{totalAll:N0} đ</strong> − Phiếu chi <strong>{vouchersAll:N0} đ</strong> = Lợi nhuận gộp <strong>{(totalAll - vouchersAll):N0} đ</strong>.";
            }

            // 4. NHÂN SỰ, CA TRỰC, CHẤM CÔNG, LƯƠNG & PHÂN QUYỀN
            if (HasAny("nhan su", "nhan vien", "ca truc", "phan ca", "cham cong", "luong", "ma tran", "phan quyen", "ai dang truc", "lich truc"))
            {
                var shifts = await _context.Shifts.AsNoTracking().OrderBy(s => s.StartTime).ToListAsync();
                var shiftDict = shifts.ToDictionary(s => s.Id, s => s);
                var curShift = StaffOperationsUtility.ResolveCurrentShift(shifts, now.TimeOfDay);
                string shiftText = curShift != null ? $"{curShift.Name} ({curShift.StartTime:hh\\:mm}–{curShift.EndTime:hh\\:mm})" : "Ca hiện hành";
                var activePosShift = await StaffOperationsUtility.GetOpenPosShiftAsync(_context);

                if (!canHr)
                {
                    int curUid = GetCurrentUserId();
                    var mySched = await _context.WorkSchedules.AsNoTracking()
                        .Where(w => w.UserId == curUid && w.WorkDate >= today)
                        .OrderBy(w => w.WorkDate)
                        .Take(5)
                        .ToListAsync();
                    string mySchedStr = mySched.Any()
                        ? string.Join(", ", mySched.Select(w => $"{w.WorkDate:dd/MM} ({(shiftDict.TryGetValue(w.ShiftId, out var sh) ? sh.Name : $"Ca#{w.ShiftId}")})"))
                        : "Chưa có ca trực sắp tới";
                    string posLine = activePosShift != null
                        ? $"Quầy đang mở ca <strong>{activePosShift.ShiftName}</strong> bởi <strong>{activePosShift.StaffName}</strong>."
                        : "Quầy POS hiện chưa có Thu ngân mở ca.";

                    return $"<strong>Thông tin Ca trực &amp; Lịch cá nhân ({shiftText}):</strong><br/>" +
                           $"• Trạng thái két POS: {posLine}<br/>" +
                           $"• Lịch trực cá nhân của bạn: <strong>{mySchedStr}</strong> (Xem chi tiết tại <a href=\"/MySchedule\">Lịch trực &amp; Công cá nhân</a>).<br/>" +
                           $"<span class='text-muted'>(Dữ liệu nhân sự khác &amp; bảng lương toàn CLB yêu cầu quyền HR_MANAGEMENT)</span>";
                }

                var users = await _context.Users.AsNoTracking().ToListAsync();
                var userDict = users.ToDictionary(u => u.Id, u => u.FullName);
                var schedToday = await _context.WorkSchedules.AsNoTracking().Where(w => w.WorkDate == today).ToListAsync();
                var workingNow = await _context.Timekeepings.AsNoTracking().Where(t => t.WorkDate == today && t.CheckOutTime == null).ToListAsync();
                var monthPayrolls = await _context.Payrolls.AsNoTracking().Where(p => p.SalaryMonth == today.Month && p.SalaryYear == today.Year).ToListAsync();

                string schedNames = schedToday.Any()
                    ? string.Join(", ", schedToday.Select(w => userDict.TryGetValue(w.UserId, out var n) ? n : $"NV#{w.UserId}").Distinct().Take(5))
                    : "Chưa xếp lịch phân ca hôm nay";
                string activeWorkers = workingNow.Any()
                    ? string.Join(", ", workingNow.Select(t => $"{(userDict.TryGetValue(t.UserId, out var n) ? n : $"NV#{t.UserId}")} ({t.CheckInTime:HH:mm})"))
                    : "Chưa có ai Check-in đang trực";

                var allPosShifts = await StaffOperationsUtility.GetPosShiftSessionsAsync(_context);
                int pendingShortages = allPosShifts.Count(s => s.ReconciliationStatus == "Chờ duyệt hụt két");
                string posShiftLine = activePosShift != null
                    ? $"Đang mở bởi <strong>{activePosShift.StaffName}</strong> ({activePosShift.ShiftName} từ {activePosShift.OpenedAt:HH:mm})"
                    : "Chưa có ai mở ca POS hiện tại";

                return $"<strong>Nhân sự, Ca trực (Sáng/Tối) &amp; Bảng lương ({shiftText}):</strong><br/>" +
                       $"• Tổng tài khoản CLB: <strong>{users.Count}</strong> ({users.Count(u => u.IsActive)} hoạt động, {users.Count(u => !u.IsActive)} khóa).<br/>" +
                       $"• Trạng thái Ca POS: {posShiftLine}{(pendingShortages > 0 ? $" | <span class='text-danger'><strong>{pendingShortages} ca hụt két chờ duyệt</strong></span>" : "")}.<br/>" +
                       $"• Lịch phân ca hôm nay ({schedToday.Count}): {schedNames}.<br/>" +
                       $"• Đang Check-in chấm công ({workingNow.Count}): <strong>{activeWorkers}</strong>.<br/>" +
                       $"• Bảng lương T{today.Month}/{today.Year}: <strong>{monthPayrolls.Count} nhân viên</strong> đã chốt (Tổng quỹ: {monthPayrolls.Sum(p => p.NetSalary):N0}đ).";
            }

            // 5. BÀN BIDA, BÀN TRỐNG, ĐẶT TRƯỚC & BẢO TRÌ
            if (HasAny("bao tri", "ban trong", "ban dang choi", "ban bida", "so do ban", "trong", "dang choi", "dat truoc", "lich dat", "dat ban", "khu vuc", "tang 1", "tang 2", "cong suat", "thiet bi", "bàn"))
            {
                await BidaPricingUtility.SyncTableStatusesAsync(_context);
                var tables = await _context.BilliardTables.AsNoTracking().OrderBy(t => t.TableAreaId).ThenBy(t => t.Code).ToListAsync();
                var areas = await _context.TableAreas.AsNoTracking().ToListAsync();
                var activeRes = await _context.Reservations.AsNoTracking()
                    .Where(r => r.Status == "Chờ xác nhận" || r.Status == "Đã xác nhận" || r.Status == "Đã đặt cọc")
                    .OrderBy(r => r.ArrivalTime)
                    .ToListAsync();

                var areaSummary = string.Join(" | ", areas.Select(a =>
                {
                    var list = tables.Where(t => t.TableAreaId == a.Id).ToList();
                    return $"{a.Name.Split('-')[0].Trim()}: {list.Count(t => t.Status == "Trống")}/{list.Count} trống";
                }));
                string freeNames = string.Join(", ", tables.Where(t => t.Status == "Trống").Take(8).Select(t => t.Code));
                string maintTables = string.Join(", ", tables.Where(t => t.Status == "Bảo trì").Select(t => t.Name));

                if (isWaiter)
                {
                    return $"<strong>Tình trạng Bàn Bida Phục Vụ (Đồng bộ POS):</strong><br/>" +
                           $"• Đang chơi: <strong>{tables.Count(t => t.Status == "Đang chơi")}/{tables.Count} bàn</strong> | Bàn trống: <strong>{tables.Count(t => t.Status == "Trống")}</strong> ({freeNames}).<br/>" +
                           $"• Theo khu vực: {areaSummary}.<br/>" +
                           $"• Bàn đặt trước chờ khách: <strong>{activeRes.Count} bàn</strong> | Bàn bảo trì tạm khóa: <strong>{(string.IsNullOrEmpty(maintTables) ? "Không có (0)" : maintTables)}</strong>.";
                }

                var maints = await _context.TableMaintenances.AsNoTracking().OrderByDescending(m => m.MaintenanceDate).Take(3).ToListAsync();
                var custDict = await _context.Customers.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.FullName);
                var tblDict = tables.ToDictionary(t => t.Id, t => t.Name);
                string resLines = activeRes.Any()
                    ? string.Join("; ", activeRes.Take(4).Select(r => $"{(custDict.TryGetValue(r.CustomerId, out var cn) ? cn : "Khách")} &rarr; {(tblDict.TryGetValue(r.BilliardTableId, out var tn) ? tn : $"Bàn #{r.BilliardTableId}")} ({r.ArrivalTime:HH:mm dd/MM})"))
                    : "Chưa có lịch hẹn chờ Check-in";
                string maintLogs = maints.Any()
                    ? string.Join("; ", maints.Select(m => $"{(tblDict.TryGetValue(m.BilliardTableId, out var tn) ? tn : $"Bàn#{m.BilliardTableId}")}: {m.MaintenanceType}{(canViewReports ? $" ({m.Cost:N0}đ)" : "")}"))
                    : "Chưa có phiếu bảo trì";

                return $"<strong>Tình trạng Bàn, Đặt chỗ &amp; Bảo trì (Đồng bộ POS):</strong><br/>" +
                       $"• Đang chơi: <strong>{tables.Count(t => t.Status == "Đang chơi")}/{tables.Count} bàn</strong> | Bàn trống: <strong>{tables.Count(t => t.Status == "Trống")}</strong> ({freeNames}).<br/>" +
                       $"• Theo khu vực: {areaSummary}.<br/>" +
                       $"• Đặt bàn trước ({activeRes.Count}): {resLines}.<br/>" +
                       $"• Bàn bảo trì hiện tại: <strong>{(string.IsNullOrEmpty(maintTables) ? "Không có (0)" : maintTables)}</strong> | Gần nhất: {maintLogs}.";
            }

            // 6. KHO HÀNG, TỒN KHO, NHẬP HÀNG, THỰC ĐƠN & BÁN CHẠY
            if (HasAny("kho", "ton kho", "nhap hang", "phieu nhap", "nha cung cap", "het hang", "sap het", "gia von", "mac", "thuc don", "menu", "do uong", "ban chay", "mon", "bia", "nuoc", "phu kien", "combo"))
            {
                bool asksStockSecrets = HasAny("kho", "ton kho", "nhap hang", "phieu nhap", "nha cung cap", "gia von", "mac");
                if (!canStock && asksStockSecrets)
                {
                    return "Tài khoản hiện tại chưa được cấp quyền <strong>STOCK_IMPORT</strong> để xem tồn kho, phiếu nhập hàng, nhà cung cấp hay giá vốn MAC. Bạn có thể hỏi về <strong>thực đơn bán hàng</strong> và <strong>giá bán món F&amp;B</strong>.";
                }

                var items = await _context.ServiceItems.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.Name).ToListAsync();
                var itemDict = items.ToDictionary(s => s.Id, s => s);
                var topItems = await _context.InvoiceDetails.AsNoTracking()
                    .GroupBy(d => d.ServiceItemId)
                    .Select(g => new { Id = g.Key, Qty = g.Sum(x => x.Quantity) })
                    .OrderByDescending(x => x.Qty)
                    .Take(5)
                    .ToListAsync();
                string topStr = topItems.Any()
                    ? string.Join(", ", topItems.Select(t => $"{(itemDict.TryGetValue(t.Id, out var it) ? $"{it.Name} ({it.UnitPrice:N0}đ)" : $"SP#{t.Id}")} (x{t.Qty})"))
                    : "Chưa có dữ liệu gọi món";

                if (!canStock)
                {
                    string sampleMenu = string.Join(", ", items.Take(8).Select(i => $"{i.Name}: <strong>{i.UnitPrice:N0}đ/{i.Unit}</strong>"));
                    return $"<strong>Thực đơn F&amp;B &amp; Đồ uống đang phục vụ ({items.Count} món):</strong><br/>" +
                           $"• Top món khách gọi nhiều: <strong>{topStr}</strong>.<br/>" +
                           $"• Một số món tiêu biểu &amp; giá bán: {sampleMenu}.";
                }

                var invs = await _context.Inventories.AsNoTracking().ToListAsync();
                var lowInv = invs.Where(i => i.StockQuantity <= i.ReorderLevel).OrderBy(i => i.StockQuantity).ToList();
                var receipts = await _context.GoodsReceipts.AsNoTracking().OrderByDescending(g => g.ImportDate).Take(3).ToListAsync();
                int supCount = await _context.Suppliers.AsNoTracking().CountAsync();

                string lowStr = lowInv.Any()
                    ? string.Join(", ", lowInv.Take(6).Select(l => $"{(itemDict.TryGetValue(l.ServiceItemId, out var it) ? it.Name : $"SP#{l.ServiceItemId}")}: còn {l.StockQuantity}"))
                    : "100% mặt hàng đủ định mức an toàn";
                string recStr = receipts.Any()
                    ? string.Join("; ", receipts.Select(r => $"{r.Code} ({r.ImportDate:dd/MM}: {r.TotalImportAmount:N0}đ)"))
                    : "Chưa phát sinh phiếu nhập";

                return $"<strong>Phân tích Kho, Nhà cung cấp &amp; Thực đơn F&amp;B:</strong><br/>" +
                       $"• Tổng <strong>{items.Count} món</strong> đang kinh doanh từ <strong>{supCount} Nhà cung cấp</strong>.<br/>" +
                       $"• Top 5 món bán chạy: <strong>{topStr}</strong>.<br/>" +
                       $"• Cảnh báo sắp hết ({lowInv.Count} món): <span class='text-warning'>{lowStr}</span>.<br/>" +
                       $"• Phiếu nhập kho gần nhất: {recStr}.";
            }

            // 7. BẢNG GIÁ, KHUNG GIỜ & KHUYẾN MÃI
            if (HasAny("gia", "bieu phi", "khung gio", "gio mo cua", "khuyen mai", "voucher", "giam gia", "uu dai", "ma giam", "lam tron"))
            {
                var cfg = BidaPricingUtility.GetSettings(_context);
                var types = await _context.TableTypes.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
                var slots = await _context.TimeSlotPrices.AsNoTracking().OrderBy(s => s.TableTypeId).ThenBy(s => s.Id).ToListAsync();
                var promos = await _context.Promotions.AsNoTracking().Where(p => p.EndDate >= today).OrderBy(p => p.EndDate).ToListAsync();

                var priceLines = new List<string>();
                foreach (var tt in types.Where(t => _context.BilliardTables.Any(b => b.TableTypeId == t.Id)))
                {
                    var ts = slots.Where(s => s.TableTypeId == tt.Id).ToList();
                    priceLines.Add($"• <strong>{tt.Name}</strong>: {BidaPricingUtility.FormatTimeSlotsSummary(ts, tt.BasePrice)}");
                }
                string promoStr = promos.Any()
                    ? string.Join("<br/>", promos.Select(p => $"• <code>{p.Code}</code>: {p.Name} (HSD {p.EndDate:dd/MM})"))
                    : "• Hiện chưa có mã khuyến mãi đang hiệu lực.";

                return $"<strong>Bảng giá giờ bàn &amp; Khuyến mãi ({cfg.OpenTime} – {cfg.CloseTime}):</strong><br/>" +
                       string.Join("<br/>", priceLines) + "<br/>" +
                       $"<strong>Mã khuyến mãi đang chạy ({promos.Count}):</strong><br/>{promoStr}";
            }

            // 8. GIẢI ĐẤU & KIỆN TƯỚNG SOLO
            if (HasAny("giai", "giai dau", "vong loai", "tu ket", "ban ket", "chung ket", "kien tuong", "solo", "boc tham", "ty so", "bo1", "bo3", "bo5", "le phi"))
            {
                if (!isAdmin && !isManager)
                {
                    return "Mục <strong>Giải đấu giao lưu</strong> thuộc quyền điều hành của Quản lý / Admin (<code>AdminOrManager</code>). Vai trò của bạn không hiển thị dữ liệu nội bộ giải đấu tại đây.";
                }
                var allTours = (await _context.Tournaments.AsNoTracking().ToListAsync())
                    .OrderBy(t => TournamentUtility.GetWebStatusSortOrder(t.Status))
                    .ThenBy(t => t.Id)
                    .ToList();
                if (!allTours.Any()) return "Hiện chưa có giải đấu nào trong cơ sở dữ liệu.";
                var metas = TournamentUtility.GetAllMetas(_context, allTours.Select(t => t.Id));
                var lines = new List<string>();
                foreach (var tr in allTours)
                {
                    int pCnt = await _context.TournamentParticipants.AsNoTracking().CountAsync(p => p.TournamentId == tr.Id);
                    var mList = await _context.Matches.AsNoTracking().Where(m => m.TournamentId == tr.Id).ToListAsync();
                    int doneM = mList.Count(m => m.Status == "Đã kết thúc");
                    int mx = metas.TryGetValue(tr.Id, out var mt) ? mt.MaxParticipants : 40;
                    decimal collected = mt != null ? mt.ParticipantFees.Values.Where(v => v.IsPaid).Sum(v => v.AmountPaid) : 0m;
                    string feeTxt = tr.EntryFee <= 0 ? "0đ" : (canViewReports ? $"{tr.EntryFee:N0}đ (Đã thu {collected:N0}đ)" : $"{tr.EntryFee:N0}đ");
                    lines.Add($"• <strong>{tr.TournamentName}</strong> [{tr.Status}]: <strong>{pCnt}/{mx}</strong> cơ thủ | Quỹ thưởng {tr.TotalPrize:N0}đ | Lệ phí {feeTxt} | Trận: {doneM}/{mList.Count} xong.");
                }
                return "<strong>Tình hình tất cả Giải Đấu CLB (BO1 / BO3 / BO5 &amp; Solo Kiện Tướng):</strong><br/>" + string.Join("<br/>", lines);
            }

            // 9. HỘI VIÊN VIP, CƠ GỬI & TỦ ĐỒ LOCKER
            if (HasAny("hoi vien", "vip", "khach hang", "tich diem", "co gui", "gui co", "tu do", "locker", "gay", "hang the"))
            {
                if (isWaiter)
                {
                    return "Vai trò <strong>Phục vụ (Waiter)</strong> không có quyền xem danh sách Hội viên VIP, Điểm thưởng, Cơ gửi hay Hợp đồng tủ đồ (<code>CashierOrAbove</code>). Vui lòng hướng dẫn khách liên hệ Thu ngân tại quầy.";
                }
                var tiers = await _context.MembershipTiers.AsNoTracking().OrderBy(t => t.MinPoints).ToListAsync();
                var custs = await _context.Customers.AsNoTracking().ToListAsync();
                int cues = await _context.CustomerCues.AsNoTracking().CountAsync();
                int lockersActive = await _context.LockerRentals.AsNoTracking().CountAsync(l => l.Status == "Đang thuê");
                int goldMin = tiers.Count >= 3 ? tiers[2].MinPoints : 500;
                var membersOnly = custs.Where(c => !TournamentUtility.IsWalkInCustomer(c) && !TournamentUtility.IsMasterCustomerCode(c.Code)).ToList();
                var top3 = membersOnly.OrderByDescending(c => c.AccumulatedPoints).Take(3).ToList();
                string topStr = top3.Any()
                    ? string.Join(", ", top3.Select((c, i) => $"{i + 1}. <strong>{c.FullName}</strong> ({c.AccumulatedPoints:N0} pts)"))
                    : "Chưa có dữ liệu";
                string tierRules = string.Join(" | ", tiers.Select(t => $"{t.Name}: -{t.DiscountRate:0.#}%"));

                return $"<strong>Cộng đồng Hội viên VIP, Cơ gửi &amp; Tủ đồ:</strong><br/>" +
                       $"• Hội viên chính thức: <strong>{membersOnly.Count}</strong> ({membersOnly.Count(c => c.AccumulatedPoints >= goldMin)} VIP Vàng trở lên).<br/>" +
                       $"• Top tích điểm: {topStr}.<br/>" +
                       $"• Cơ gửi đang bảo quản: <strong>{cues} cây cơ</strong> | Tủ đồ Locker đang thuê: <strong>{lockersActive} tủ</strong>.<br/>" +
                       $"• Ưu đãi hạng thẻ: {tierRules}.";
            }

            // 10. TỔNG QUAN SỨC KHỎE CLB TOÀN DIỆN (THEO VAI TRÒ)
            if (HasAny("tong quan", "tinh hinh", "hom nay", "bao cao nhanh", "clb", "tat ca", "tom tat"))
            {
                await BidaPricingUtility.SyncTableStatusesAsync(_context);
                int playing = await _context.BilliardTables.AsNoTracking().CountAsync(t => t.Status == "Đang chơi");
                int free = await _context.BilliardTables.AsNoTracking().CountAsync(t => t.Status == "Trống");
                int resCnt = await _context.Reservations.AsNoTracking().CountAsync(r => r.Status == "Chờ xác nhận" || r.Status == "Đã xác nhận" || r.Status == "Đã đặt cọc");
                var activePosShift = await StaffOperationsUtility.GetOpenPosShiftAsync(_context);

                if (isWaiter)
                {
                    return $"<strong>Tổng quan Phục vụ Bàn (Waiter):</strong><br/>" +
                           $"• Bàn bida: <strong>{playing} bàn đang chơi</strong>, <strong>{free} bàn trống</strong> sẵn sàng.<br/>" +
                           $"• Ca POS quầy: {(activePosShift != null ? $"Đang mở bởi <strong>{activePosShift.StaffName}</strong> — Sẵn sàng mở bàn &amp; order." : "Chưa mở ca POS (Tạm khóa mở bàn).")}<br/>" +
                           $"• Lịch trực cá nhân: xem tại <a href=\"/MySchedule\">/MySchedule</a>.";
                }
                if (isCashier)
                {
                    int lockersActive = await _context.LockerRentals.AsNoTracking().CountAsync(l => l.Status == "Đang thuê");
                    return $"<strong>Tổng quan Thu ngân POS (Cashier):</strong><br/>" +
                           $"• Bàn bida: <strong>{playing} đang chơi</strong>, <strong>{free} bàn trống</strong>, <strong>{resCnt} lịch đặt chờ check-in</strong>.<br/>" +
                           $"• Tủ đồ đang thuê: <strong>{lockersActive} tủ</strong> | Ca POS: {(activePosShift != null ? $"{activePosShift.ShiftName} ({activePosShift.StaffName})" : "Chưa mở ca")}.";
                }

                int lowCnt = await _context.Inventories.AsNoTracking().CountAsync(i => i.StockQuantity <= i.ReorderLevel);
                int tourCnt = await _context.Tournaments.AsNoTracking().CountAsync(t => t.Status != "Đã kết thúc");

                string revPart = "";
                if (canViewReports)
                {
                    var payMap1251 = await _context.InvoicePayments.AsNoTracking()
                        .GroupBy(p => p.InvoiceId)
                        .Select(g => new { InvoiceId = g.Key, PaidAt = g.Max(p => p.PaymentTime) })
                        .ToDictionaryAsync(x => x.InvoiceId, x => x.PaidAt);
                    var revToday = (await _context.Invoices.AsNoTracking().Where(i => i.Status == "Đã thanh toán").ToListAsync())
                        .Where(i => !CustomerCodeUtility.IsWalletTopUpInvoice(i.InvoiceCode)
                            && (payMap1251.TryGetValue(i.Id, out var pt) ? pt : (i.EndTime ?? i.StartTime)) >= today)
                        .Sum(i => i.TotalPayment);
                    revPart = $"<br/>• Doanh thu hôm nay: <strong>{revToday:N0} đ</strong>.";
                }

                return $"<strong>Báo cáo Nhanh Toàn CLB (Thời gian thực):</strong><br/>" +
                       $"• Công suất bàn: <strong>{playing} đang chơi</strong>, <strong>{free} bàn trống</strong>, <strong>{resCnt} lịch đặt chờ</strong>.<br/>" +
                       $"• Cảnh báo tồn kho thấp: <strong>{lowCnt} mặt hàng</strong> | Giải đấu đang chạy/mở: <strong>{tourCnt} giải</strong>.{revPart}";
            }

            if (isWaiter)
            {
                return $"AI đã nhận câu hỏi \"<em>{System.Net.WebUtility.HtmlEncode(query)}</em>\" trong chế độ <strong>Phục vụ (Waiter)</strong>. Bạn có thể bấm <strong>Câu hỏi nhanh</strong> hoặc hỏi về:<br/>" +
                       $"• <strong>Bàn trống &amp; Khu vực</strong> (bàn trống, đang chơi, bảo trì)<br/>" +
                       $"• <strong>Menu &amp; Bảng giá</strong> (giá bán món F&amp;B, khung giờ bàn, khuyến mãi)<br/>" +
                       $"• <strong>Lịch trực cá nhân &amp; Quy trình Waiter</strong> (mở bàn, order món khi đã có ca POS)";
            }
            if (isCashier)
            {
                return $"AI đã nhận câu hỏi \"<em>{System.Net.WebUtility.HtmlEncode(query)}</em>\" trong chế độ <strong>Thu ngân (Cashier)</strong>. Bạn có thể hỏi về:<br/>" +
                       $"• <strong>Bàn &amp; Đặt chỗ</strong> (bàn trống, đặt bàn chờ check-in)<br/>" +
                       $"• <strong>Hóa đơn đang mở bàn &amp; Ca POS</strong> (mở/kết ca, thu/chi két)<br/>" +
                       $"• <strong>Menu bán hàng, Bảng giá &amp; Hội viên VIP / Tủ đồ</strong>";
            }

            return $"AI đã nhận câu hỏi \"<em>{System.Net.WebUtility.HtmlEncode(query)}</em>\" nhưng chưa khớp từ khóa nghiệp vụ cụ thể. Bạn có thể bấm <strong>Câu hỏi nhanh</strong> hoặc hỏi trực tiếp về:<br/>" +
                   $"• <strong>Bàn &amp; Đặt chỗ</strong> (bàn trống, đang chơi, bảo trì, lịch đặt)<br/>" +
                   (canViewReports ? $"• <strong>Doanh thu &amp; Hóa đơn</strong> (hôm nay, tháng này, VietQR/tiền mặt, bill đang mở)<br/>" : $"• <strong>Hóa đơn đang mở bàn &amp; Thanh toán</strong><br/>") +
                   $"• <strong>Kho, Menu &amp; Bảng giá</strong> (món bán chạy, sắp hết hàng, giá khung ngày/tối, khuyến mãi)<br/>" +
                   $"• <strong>Giải đấu, VIP &amp; Nhân sự</strong> (BO1/BO3/BO5, Kiện tướng, cơ gửi, ca trực, chấm công, quy trình POS)";
        }

        private int GetCurrentUserId()
        {
            return int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) && uid > 0 ? uid : 0;
        }
    }
}
