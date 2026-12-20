using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Utilities;
using QuanLyQuanBida.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Claims;
using System.Threading.Tasks;

namespace QuanLyQuanBida.Controllers
{
    // ===================================================================================
    // CONTROLLER: CÀI ĐẶT HỆ THỐNG (ĐỒNG BỘ 100% AI STATES + SHIFTS + WEB KHÁCH + IN BILL)
    // ===================================================================================
    [Authorize(Policy = "AdminOnly")]
    public class SettingsController : Controller
    {
        private readonly QuanLyQuanBidaContext _context;
        private readonly IWebHostEnvironment _env;
        private readonly IConfiguration _configuration;
        private readonly IHttpClientFactory _httpClientFactory;

        public SettingsController(
            QuanLyQuanBidaContext context,
            IWebHostEnvironment env,
            IConfiguration configuration,
            IHttpClientFactory httpClientFactory)
        {
            _context = context;
            _env = env;
            _configuration = configuration;
            _httpClientFactory = httpClientFactory;
        }

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<IActionResult> Index()
        {
            ViewData["Title"] = "Cài đặt hệ thống - BOLT BILLIARDS";
            var cfg = BidaPricingUtility.GetSettings(_context);
            var shifts = await _context.Shifts.AsNoTracking().OrderBy(s => s.StartTime).ToListAsync();
            var tiers = await _context.MembershipTiers.AsNoTracking().OrderByDescending(t => t.MinPoints).ToListAsync();
            var officialMembers = (await _context.Customers.AsNoTracking().ToListAsync())
                .Where(DropdownSortUtility.IsOfficialMember)
                .ToList();
            var custCountsByTier = officialMembers
                .GroupBy(c => c.MembershipTierId)
                .ToDictionary(g => g.Key, g => g.Count());

            var activeShift = StaffOperationsUtility.ResolveCurrentShift(shifts, DateTime.Now.TimeOfDay);

            var latestInvId = await _context.Invoices.AsNoTracking()
                .Where(i => i.Status == "Đã thanh toán")
                .OrderByDescending(i => i.Id)
                .Select(i => (int?)i.Id)
                .FirstOrDefaultAsync();

            var vm = new SettingsPageViewModel
            {
                Config = cfg,
                Shifts = shifts,
                TierSummaries = tiers.Select(t => new SettingsTierSummaryRow
                {
                    Id = t.Id,
                    Name = t.Name,
                    MinPoints = t.MinPoints,
                    DiscountRate = t.DiscountRate,
                    MemberCount = custCountsByTier.TryGetValue(t.Id, out var cnt) ? cnt : 0
                }).ToList(),
                TotalCustomers = officialMembers.Count,
                PaidInvoicesToday = await _context.Invoices.AsNoTracking().CountAsync(i => i.Status == "Đã thanh toán" && i.StartTime >= DateTime.Today),
                ActiveShift = activeShift,
                PreviewQrUrl = BidaPricingUtility.BuildVietQrImageUrl(cfg, 100000m, "BIDA TEST VIETQR")
            };
            ViewBag.SampleInvoiceId = latestInvId;

            var aiCfg = BoltAiService.GetEffectiveConfig(_context, _configuration);
            ViewBag.AiConfig = aiCfg;
            ViewBag.AiHasKey = BoltAiService.HasConfiguredKey(aiCfg);
            ViewBag.AiMaskedKey = BoltAiService.MaskApiKey(aiCfg.ApiKey);
            return View(vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveConfig(
            ClubSettingsModel input,
            IFormFile? logoFile,
            IFormFile? qrFile,
            bool aiEnableLlm = false,
            string? aiModel = null,
            string? aiBaseUrl = null,
            string? newGeminiApiKey = null,
            bool clearGeminiApiKey = false)
        {
            var current = BidaPricingUtility.GetSettings(_context);

            current.ClubName = string.IsNullOrWhiteSpace(input.ClubName) ? current.ClubName : input.ClubName.Trim();
            current.Hotline = string.IsNullOrWhiteSpace(input.Hotline) ? current.Hotline : input.Hotline.Trim();
            current.Address = string.IsNullOrWhiteSpace(input.Address) ? current.Address : input.Address.Trim();
            current.Email = string.IsNullOrWhiteSpace(input.Email) ? current.Email : input.Email.Trim();
            current.Slogan = input.Slogan?.Trim() ?? current.Slogan;
            current.OpenTime = string.IsNullOrWhiteSpace(input.OpenTime) ? current.OpenTime : input.OpenTime.Trim();
            current.CloseTime = string.IsNullOrWhiteSpace(input.CloseTime) ? current.CloseTime : input.CloseTime.Trim();

            current.PrinterName = string.IsNullOrWhiteSpace(input.PrinterName) ? current.PrinterName : input.PrinterName.Trim();
            current.PaperSize = input.PaperSize == "58" ? "58" : "80";
            current.ConnectionPort = input.ConnectionPort?.Trim() ?? current.ConnectionPort;
            current.PrinterFooter = input.PrinterFooter?.Trim() ?? current.PrinterFooter;
            current.AutoCut = input.AutoCut;
            current.PrintQR = input.PrintQR;
            current.CashDrawer = input.CashDrawer;
            current.PrintLogo = input.PrintLogo;

            current.BankCode = string.IsNullOrWhiteSpace(input.BankCode) ? current.BankCode : input.BankCode.Trim().ToUpperInvariant();
            current.BankName = string.IsNullOrWhiteSpace(input.BankName) ? current.BankName : input.BankName.Trim();
            current.AccountNumber = string.IsNullOrWhiteSpace(input.AccountNumber) ? current.AccountNumber : input.AccountNumber.Trim();
            current.AccountName = string.IsNullOrWhiteSpace(input.AccountName) ? current.AccountName : input.AccountName.Trim().ToUpperInvariant();
            current.TransferSyntax = string.IsNullOrWhiteSpace(input.TransferSyntax) ? current.TransferSyntax : input.TransferSyntax.Trim();

            current.RoundingMinutes = Math.Clamp(input.RoundingMinutes, 1, 60);
            current.WeekendSurchargePercent = Math.Clamp(input.WeekendSurchargePercent, 0m, 100m);

            var savedLogo = await SaveUploadedImageAsync(logoFile, "logo");
            if (savedLogo != null) current.LogoPath = savedLogo;
            var savedQr = await SaveUploadedImageAsync(qrFile, "vietqr");
            if (savedQr != null) current.CustomQrPath = savedQr;

            await BidaPricingUtility.SaveSettingsAsync(_context, current);

            // Lưu cấu hình Gemini AI + SQL RAG (AiStates AI_PROVIDER_CONFIG_V1 - không đổi ERD)
            var currentAi = BoltAiService.GetEffectiveConfig(_context, _configuration);
            currentAi.EnableLlm = aiEnableLlm;
            if (!string.IsNullOrWhiteSpace(aiModel)) currentAi.Model = aiModel.Trim();
            if (!string.IsNullOrWhiteSpace(aiBaseUrl))
            {
                var trimmedUrl = aiBaseUrl.Trim().TrimEnd('/');
                if (!Uri.TryCreate(trimmedUrl, UriKind.Absolute, out var parsedAiUri)
                    || parsedAiUri.Scheme != Uri.UriSchemeHttps
                    || (!parsedAiUri.Host.Equals("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase)
                        && !parsedAiUri.Host.EndsWith(".googleapis.com", StringComparison.OrdinalIgnoreCase)))
                {
                    TempData["ErrorMessage"] = "AI Base URL chỉ chấp nhận địa chỉ HTTPS hợp lệ thuộc *.googleapis.com.";
                    return RedirectToAction(nameof(Index), new { tab = "ai" });
                }
                currentAi.BaseUrl = trimmedUrl;
            }
            if (clearGeminiApiKey)
            {
                currentAi.ApiKey = "";
            }
            else if (!string.IsNullOrWhiteSpace(newGeminiApiKey))
            {
                currentAi.ApiKey = newGeminiApiKey.Trim();
            }
            await BoltAiService.SaveConfigAsync(_context, currentAi);

            int uid = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && id > 0 ? id : 1;
            _context.ActivityLogs.Add(new Models.ActivityLog
            {
                UserId = uid,
                Action = "UPDATE_SETTINGS",
                TableName = "AiStates",
                RecordId = 1,
                Description = ValidationUtility.Truncate($"Cập nhật cấu hình hệ thống: {current.ClubName} • VietQR {current.BankCode} {current.AccountNumber}", 250),
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1",
                CreatedAt = DateTime.Now
            });
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = "Đã lưu toàn bộ cấu hình hệ thống vào SQL Server! Web Khách, POS & Mẫu in K80 đã đồng bộ tức thì.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ClearCustomQr()
        {
            var current = BidaPricingUtility.GetSettings(_context);
            current.CustomQrPath = "";
            await BidaPricingUtility.SaveSettingsAsync(_context, current);
            TempData["SuccessMessage"] = "Đã chuyển về chế độ tạo mã VietQR động theo số tiền hóa đơn!";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateShift(int id, string name, string startTime, string endTime, decimal hourlyRate)
        {
            var sh = await _context.Shifts.FindAsync(id);
            if (sh == null || !TimeSpan.TryParse(startTime, out var tsS) || !TimeSpan.TryParse(endTime, out var tsE) || hourlyRate < 0)
            {
                TempData["ErrorMessage"] = "Thông tin ca làm việc không hợp lệ.";
                return RedirectToAction(nameof(Index));
            }
            sh.Name = ValidationUtility.Truncate(name, 50);
            sh.StartTime = tsS;
            sh.EndTime = tsE;
            sh.HourlyRate = hourlyRate;
            await _context.SaveChangesAsync();
            TempData["SuccessMessage"] = $"Đã cập nhật ca '{sh.Name}' ({tsS:hh\\:mm}–{tsE:hh\\:mm}, {hourlyRate:N0}đ/h) — đồng bộ ngay sang Lịch ca & Tính lương!";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TestAiConnection()
        {
            var aiCfg = BoltAiService.GetEffectiveConfig(_context, _configuration);
            if (!BoltAiService.HasConfiguredKey(aiCfg))
            {
                return Json(new
                {
                    ok = false,
                    message = "Chưa bật hoặc chưa nhập Gemini API Key. Hệ thống hiện chạy bằng SQL Rule Engine dự phòng."
                });
            }

            string rag = await BoltAiService.BuildGuestRagContextAsync(_context);
            string sys = BoltAiService.BuildGuestSystemInstruction(rag);
            var res = await BoltAiService.TryGenerateGeminiReplyAsync(
                _httpClientFactory,
                aiCfg,
                sys,
                new List<Models.AiMessage>(),
                "Hiện CLB còn bao nhiêu bàn trống?");

            if (!res.UsedLlm)
            {
                string detail = string.IsNullOrWhiteSpace(res.ErrorDetail) ? "" : $"<br/><span class=\"font-monospace text-warning\">Chi tiết Google: {res.ErrorDetail}</span>";
                return Json(new
                {
                    ok = false,
                    message = $"Không kết nối được {aiCfg.Model} tại {aiCfg.BaseUrl}. Website vẫn hoạt động bình thường bằng SQL Rule Engine!{detail}"
                });
            }

            return Json(new
            {
                ok = true,
                message = $"Kết nối {res.EngineLabel} + SQL RAG thành công!",
                sample = res.HtmlReply
            });
        }

        private async Task<string?> SaveUploadedImageAsync(IFormFile? file, string prefix)
        {
            var res = await BidaPricingUtility.SaveUploadedImageAsync(file, _env.WebRootPath, "images/uploads", prefix, maxSizeMb: 5);
            return res.Ok ? res.RelativePath : null;
        }
    }
}
