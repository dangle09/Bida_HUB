using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Hubs;
using QuanLyQuanBida.Models;
using QuanLyQuanBida.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace QuanLyQuanBida.Controllers
{
    // ===================================================================================
    // CONTROLLER: HỘI VIÊN & GIẢI ĐẤU - KHÁCH HÀNG VIP, GỬI CƠ & 200 TỦ ĐỒ (PHÂN TRANG 30/TRANG)
    // ===================================================================================
    [Authorize(Policy = "CashierOrAbove")]
    public class CustomersController : Controller
    {
        private readonly QuanLyQuanBidaContext _context;
        private readonly IHubContext<BidaHub> _hub;
        private const int DefaultPageSize = 30;

        public CustomersController(QuanLyQuanBidaContext context, IHubContext<BidaHub> hub)
        {
            _context = context;
            _hub = hub;
        }

        public async Task<IActionResult> Index(
            string? searchString,
            int? tierId,
            int page = 1,
            int lockerPage = 1,
            string? lockerSearch = null,
            string? lockerStatus = null,
            string tab = "hoivien",
            string customerGroup = "official")
        {
            ViewData["Title"] = "Khách hàng & VIP - BOLT BILLIARDS";

            string normGroup = (customerGroup ?? "official").Trim().ToLowerInvariant();
            if (normGroup != "official" && normGroup != "walkin" && normGroup != "all")
            {
                normGroup = "official";
            }

            var tiers = await _context.MembershipTiers.AsNoTracking().OrderBy(t => t.MinPoints).ToListAsync();
            var tierDict = tiers.ToDictionary(t => t.Id, t => t);

            var allDbCustomers = await _context.Customers.AsNoTracking().ToListAsync();
            var customers = Utilities.DropdownSortUtility.SortCustomersSmart(allDbCustomers, tierDict, includeWalkIns: true);
            var invoices = await _context.Invoices.AsNoTracking()
                .Where(i => i.CustomerId > 0 && i.Status == "Đã thanh toán" && !i.InvoiceCode.StartsWith("NAPVI-"))
                .ToListAsync();
            var spendByCustomer = invoices.GroupBy(i => i.CustomerId)
                .ToDictionary(g => g.Key, g => new { Total = g.Sum(x => x.TotalPayment), Count = g.Count() });

            var allMemberRows = customers.Select(c =>
            {
                bool isWalkIn = Utilities.TournamentUtility.IsWalkInCustomer(c);
                var tier = tierDict.ContainsKey(c.MembershipTierId) ? tierDict[c.MembershipTierId] : null;
                decimal spent = spendByCustomer.ContainsKey(c.Id) ? spendByCustomer[c.Id].Total : 0m;
                int invCount = spendByCustomer.ContainsKey(c.Id) ? spendByCustomer[c.Id].Count : 0;

                return new CustomerRowViewModel
                {
                    Id = c.Id,
                    Code = c.Code,
                    FullName = c.FullName,
                    PhoneNumber = c.PhoneNumber,
                    TierName = isWalkIn ? "Khách vãng lai" : (tier?.Name ?? "Hội viên Đồng"),
                    TierMinPoints = isWalkIn ? -1 : (tier?.MinPoints ?? 0),
                    DiscountRate = isWalkIn ? 0m : (tier?.DiscountRate ?? 0m),
                    IsWalkIn = isWalkIn,
                    AccumulatedPoints = c.AccumulatedPoints,
                    AccountBalance = c.AccountBalance,
                    TotalSpent = spent,
                    InvoiceCount = invCount,
                    CreatedAt = c.CreatedAt
                };
            }).ToList();

            var officialRows = allMemberRows.Where(r => !r.IsWalkIn).ToList();
            var walkInRows = allMemberRows.Where(r => r.IsWalkIn).ToList();

            var filteredMembers = normGroup switch
            {
                "walkin" => walkInRows.AsEnumerable(),
                "all" => allMemberRows.AsEnumerable(),
                _ => officialRows.AsEnumerable()
            };
            if (!string.IsNullOrWhiteSpace(searchString))
            {
                var kw = searchString.Trim().ToLower();
                filteredMembers = filteredMembers.Where(c => c.FullName.ToLower().Contains(kw) || (c.PhoneNumber ?? "").Contains(kw) || c.Code.ToLower().Contains(kw));
            }
            if (tierId.HasValue && tierId.Value > 0 && tierDict.ContainsKey(tierId.Value))
            {
                string tName = tierDict[tierId.Value].Name;
                filteredMembers = filteredMembers.Where(c => !c.IsWalkIn && c.TierName == tName);
            }

            var filteredMemberList = filteredMembers.ToList();
            int memberTotalPages = Math.Max(1, (int)Math.Ceiling(filteredMemberList.Count / (double)DefaultPageSize));
            page = Math.Clamp(page, 1, memberTotalPages);
            var pagedMembers = filteredMemberList.Skip((page - 1) * DefaultPageSize).Take(DefaultPageSize).ToList();

            // Tủ đồ cá nhân (200 tủ - Đang thuê lên đầu, Tủ thường trước Tủ VIP, số từ bé đến lớn)
            var allLockers = Utilities.CustomerCodeUtility.SortLockersSmart(
                await _context.Lockers.AsNoTracking().ToListAsync());
            var filteredLockers = allLockers.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(lockerSearch))
            {
                var lkw = lockerSearch.Trim().ToLower();
                filteredLockers = filteredLockers.Where(l => (l.LockerNumber != null && l.LockerNumber.ToLower().Contains(lkw)) || (l.Area != null && l.Area.ToLower().Contains(lkw)));
            }
            if (!string.IsNullOrWhiteSpace(lockerStatus))
            {
                filteredLockers = filteredLockers.Where(l => l.Status == lockerStatus);
            }
            var filteredLockerList = filteredLockers.ToList();
            int lockerTotalPages = Math.Max(1, (int)Math.Ceiling(filteredLockerList.Count / (double)DefaultPageSize));
            lockerPage = Math.Clamp(lockerPage, 1, lockerTotalPages);
            var pagedLockers = filteredLockerList.Skip((lockerPage - 1) * DefaultPageSize).Take(DefaultPageSize).ToList();

            var cues = await _context.CustomerCues.AsNoTracking().OrderByDescending(c => c.ReceivedDate).ThenByDescending(c => c.Id).ToListAsync();

            var vm = new CustomersPageViewModel
            {
                Customers = pagedMembers,
                AllCustomerDropdown = officialRows,
                Tiers = tiers,
                Cues = cues,
                CustomerNameDict = allDbCustomers.ToDictionary(c => c.Id, c => c.FullName),
                Lockers = pagedLockers,
                AvailableLockers = Utilities.CustomerCodeUtility.SortLockersSmart(allLockers.Where(l => l.Status == "Trống")),
                DiamondCount = officialRows.Count(r => r.TierName.Contains("Kim Cương")),
                GoldCount = officialRows.Count(r => r.TierName.Contains("Vàng")),
                TotalPoints = officialRows.Sum(r => r.AccumulatedPoints),
                PageSize = DefaultPageSize,
                MemberPage = page,
                MemberTotalCount = filteredMemberList.Count,
                LockerPage = lockerPage,
                LockerTotalCount = filteredLockerList.Count,
                LockerRentedCount = allLockers.Count(l => l.Status != "Trống"),
                ActiveTab = tab,
                CustomerGroup = normGroup,
                OfficialMemberCount = officialRows.Count,
                WalkInGuestCount = walkInRows.Count
            };

            ViewBag.SearchString = searchString;
            ViewBag.SelectedTierId = tierId;
            ViewBag.LockerSearch = lockerSearch;
            ViewBag.LockerStatus = lockerStatus;
            ViewBag.TotalCustomers = officialRows.Count;
            ViewBag.TotalAllLockers = allLockers.Count;

            // Lịch sử tích/đổi điểm (PointTransactions) & Hợp đồng thuê tủ (LockerRentals)
            var custDict = allDbCustomers.ToDictionary(c => c.Id, c => c);
            var lockerDict = allLockers.ToDictionary(l => l.Id, l => l);

            var pts = await _context.PointTransactions.AsNoTracking().OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).Take(40).ToListAsync();
            ViewBag.PointTransactions = pts.Select(p =>
            {
                custDict.TryGetValue(p.CustomerId, out var cu);
                return new PointTransactionRowViewModel
                {
                    Id = p.Id,
                    CustomerId = p.CustomerId,
                    CustomerCode = cu?.Code ?? "",
                    CustomerName = cu?.FullName ?? $"KH #{p.CustomerId}",
                    TransactionType = p.TransactionType,
                    Points = p.Points,
                    CreatedAt = p.CreatedAt,
                    Notes = p.Notes
                };
            }).ToList();

            var rentals = await _context.LockerRentals.AsNoTracking().ToListAsync();
            ViewBag.LockerRentals = rentals
                .OrderBy(r => r.Status == "Đang thuê" ? 0 : 1)
                .ThenBy(r => lockerDict.TryGetValue(r.LockerId, out var lk) && Utilities.CustomerCodeUtility.IsVipLocker(lk) ? 1 : 0)
                .ThenBy(r => lockerDict.TryGetValue(r.LockerId, out var lk) ? Utilities.CustomerCodeUtility.ExtractTrailingNumber(lk.LockerNumber) : int.MaxValue)
                .ThenByDescending(r => r.StartDate)
                .Select(r =>
            {
                custDict.TryGetValue(r.CustomerId, out var cu);
                lockerDict.TryGetValue(r.LockerId, out var lk);
                return new LockerRentalRowViewModel
                {
                    Id = r.Id,
                    LockerId = r.LockerId,
                    LockerNumber = lk?.LockerNumber ?? $"Tủ #{r.LockerId}",
                    Area = lk?.Area ?? "",
                    CustomerId = r.CustomerId,
                    CustomerName = cu?.FullName ?? $"KH #{r.CustomerId}",
                    CustomerPhone = cu?.PhoneNumber ?? "",
                    StartDate = r.StartDate,
                    EndDate = r.EndDate,
                    MonthlyRent = r.MonthlyRent,
                    Deposit = r.Deposit,
                    Status = r.Status
                };
            }).ToList();

            ViewBag.RedeemPackages = BuildStandardRedeemPackages();

            return View(vm);
        }

        private static List<PointRedeemPackageOption> BuildStandardRedeemPackages()
        {
            static PointRedeemPackageOption Pkg(string code, string cat, int pts, string title, string note)
                => new()
                {
                    Code = code,
                    Category = cat,
                    Points = pts,
                    EquivalentVnd = pts * Utilities.CustomerCodeUtility.PointsToWalletVndRate, // Quy chuẩn: 10 điểm = 5,000đ (1 điểm = 500đ) vào số dư Ví HV
                    Title = title,
                    RewardNote = note
                };

            return new List<PointRedeemPackageOption>
            {
                Pkg("WAL_10",   "Đổi điểm cộng trực tiếp vào Ví thành viên (10đ = 5,000đ)",  10,   "Cộng +5,000đ vào số dư Ví CLB",    "Đổi 10đ -> Cộng +5,000đ vào số dư Ví thành viên"),
                Pkg("WAL_20",   "Đổi điểm cộng trực tiếp vào Ví thành viên (10đ = 5,000đ)",  20,   "Cộng +10,000đ vào số dư Ví CLB",   "Đổi 20đ -> Cộng +10,000đ vào số dư Ví thành viên"),
                Pkg("WAL_50",   "Đổi điểm cộng trực tiếp vào Ví thành viên (10đ = 5,000đ)",  50,   "Cộng +25,000đ vào số dư Ví CLB",   "Đổi 50đ -> Cộng +25,000đ vào số dư Ví thành viên"),
                Pkg("WAL_100",  "Đổi điểm cộng trực tiếp vào Ví thành viên (10đ = 5,000đ)", 100,   "Cộng +50,000đ vào số dư Ví CLB",   "Đổi 100đ -> Cộng +50,000đ vào số dư Ví thành viên"),
                Pkg("WAL_200",  "Đổi điểm cộng trực tiếp vào Ví thành viên (10đ = 5,000đ)", 200,   "Cộng +100,000đ vào số dư Ví CLB",  "Đổi 200đ -> Cộng +100,000đ vào số dư Ví thành viên"),
                Pkg("WAL_500",  "Đổi điểm cộng trực tiếp vào Ví thành viên (10đ = 5,000đ)", 500,   "Cộng +250,000đ vào số dư Ví CLB",  "Đổi 500đ -> Cộng +250,000đ vào số dư Ví thành viên"),
                Pkg("WAL_1000", "Đổi điểm cộng trực tiếp vào Ví thành viên (10đ = 5,000đ)", 1000,  "Cộng +500,000đ vào số dư Ví CLB",  "Đổi 1,000đ -> Cộng +500,000đ vào số dư Ví thành viên")
            };
        }

        // POST: /Customers/Create — Đăng ký hội viên mới
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(string fullName, string phoneNumber, int membershipTierId, decimal accountBalance = 0)
        {
            string cleanName = Utilities.ValidationUtility.CleanText(fullName);
            string cleanPhone = Utilities.ValidationUtility.NormalizePhone(phoneNumber);
            if (string.IsNullOrWhiteSpace(cleanName) || !Utilities.ValidationUtility.IsValidPhone(cleanPhone))
            {
                TempData["ErrorMessage"] = "Vui lòng nhập đầy đủ họ tên và số điện thoại Việt Nam hợp lệ (10-11 số).";
                return RedirectToAction(nameof(Index));
            }

            var samePhoneList = await _context.Customers.AsNoTracking()
                .Where(c => c.PhoneNumber == cleanPhone)
                .ToListAsync();
            var existingOfficial = samePhoneList.FirstOrDefault(c =>
                !Utilities.CustomerCodeUtility.IsMasterCode(c.Code)
                && !Utilities.CustomerCodeUtility.IsSystemWalkInCode(c.Code)
                && !Utilities.CustomerCodeUtility.IsWalkInCode(c.Code));
            if (existingOfficial != null)
            {
                TempData["ErrorMessage"] = $"Số điện thoại {cleanPhone} đã thuộc hội viên [{existingOfficial.Code}] {existingOfficial.FullName}!";
                return RedirectToAction(nameof(Index));
            }

            var selectedTier = await _context.MembershipTiers.FindAsync(membershipTierId)
                               ?? await _context.MembershipTiers.OrderBy(t => t.MinPoints).FirstOrDefaultAsync();
            int effectiveTierId = selectedTier?.Id ?? membershipTierId;
            int initPts = Math.Max(20, selectedTier?.MinPoints ?? 0);

            string code = await Utilities.CustomerCodeUtility.GenerateNextCodeForTierAsync(_context, effectiveTierId);
            var newCust = new Customer
            {
                Code = code,
                FullName = Utilities.ValidationUtility.Truncate(cleanName, 100),
                PhoneNumber = cleanPhone,
                MembershipTierId = effectiveTierId,
                AccumulatedPoints = initPts,
                AccountBalance = Math.Max(0, accountBalance),
                CreatedAt = DateTime.Now
            };
            _context.Customers.Add(newCust);
            await _context.SaveChangesAsync();

            _context.PointTransactions.Add(new PointTransaction
            {
                CustomerId = newCust.Id,
                TransactionType = "EARN",
                Points = initPts,
                CreatedAt = DateTime.Now,
                Notes = Utilities.ValidationUtility.Truncate($"Điểm khởi tạo khi đăng ký {selectedTier?.Name ?? "Hội viên"} ({code})", 250)
            });
            await _context.SaveChangesAsync();

            if (accountBalance > 0m)
            {
                int uid = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsedUid) ? parsedUid : 1;
                await Utilities.CustomerCodeUtility.RecordCounterRevenueAsync(
                    _context, newCust.Id, uid, "NAPVI", "cash", accountBalance,
                    "TOPUP_ON_CREATE", $"Nạp ví khởi tạo khi đăng ký [{code}] {newCust.FullName}");
            }

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "CUSTOMER_UPDATED", title = "Thêm hội viên mới", message = $"[{code}] {newCust.FullName} ({cleanPhone})" });
            TempData["SuccessMessage"] = $"Đã đăng ký thành công hội viên mới: {newCust.FullName} ({code} • {selectedTier?.Name ?? "Hội viên"} • {initPts} điểm)!";
            return RedirectToAction(nameof(Index));
        }

        // GET: /Customers/CheckPhoneOwner — Kiểm tra SĐT trước khi nâng cấp KHL_ (gợi ý gộp lịch sử nếu SĐT đã tồn tại)
        [HttpGet]
        public async Task<IActionResult> CheckPhoneOwner(string? phone, int excludeId = 0)
        {
            string cleanPhone = Utilities.ValidationUtility.NormalizePhone(phone);
            if (!Utilities.ValidationUtility.IsValidPhone(cleanPhone))
            {
                return Json(new { valid = false, found = false });
            }

            var candidates = await _context.Customers.AsNoTracking()
                .Where(c => c.Id != excludeId && c.PhoneNumber == cleanPhone)
                .ToListAsync();

            var owner = candidates.FirstOrDefault(c =>
                !Utilities.CustomerCodeUtility.IsMasterCode(c.Code)
                && !Utilities.CustomerCodeUtility.IsSystemWalkInCode(c.Code)
                && !Utilities.CustomerCodeUtility.IsWalkInCode(c.Code))
                ?? candidates.FirstOrDefault(c => !Utilities.CustomerCodeUtility.IsMasterCode(c.Code) && !Utilities.CustomerCodeUtility.IsSystemWalkInCode(c.Code));

            if (owner == null)
            {
                return Json(new { valid = true, found = false });
            }

            var tier = await _context.MembershipTiers.AsNoTracking().FirstOrDefaultAsync(t => t.Id == owner.MembershipTierId);
            bool isOfficial = !Utilities.TournamentUtility.IsWalkInCustomer(owner);
            return Json(new
            {
                valid = true,
                found = true,
                isOfficial,
                id = owner.Id,
                code = owner.Code,
                fullName = owner.FullName,
                tierName = isOfficial ? (tier?.Name ?? "Hội viên Đồng") : "Khách vãng lai",
                points = owner.AccumulatedPoints
            });
        }

        // POST: /Customers/UpgradeToMember — Chuyển KHL_ lên Hội viên (hoặc Gộp lịch sử nếu SĐT đã có hội viên chính thức)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpgradeToMember(int id, string? phoneNumber = null, string? fullName = null, bool confirmMerge = false)
        {
            var cust = await _context.Customers.FindAsync(id);
            if (cust == null || Utilities.CustomerCodeUtility.IsMasterCode(cust.Code))
            {
                TempData["ErrorMessage"] = "Không tìm thấy khách hàng để nâng cấp hội viên.";
                return RedirectToAction(nameof(Index));
            }
            if (!Utilities.TournamentUtility.IsWalkInCustomer(cust))
            {
                TempData["SuccessMessage"] = $"{cust.FullName} ({cust.Code}) đã là Hội viên chính thức.";
                return RedirectToAction(nameof(Index));
            }
            if (Utilities.CustomerCodeUtility.IsSystemWalkInCode(cust.Code))
            {
                TempData["ErrorMessage"] = "Không thể nâng cấp tài khoản Khách vãng lai mặc định của hệ thống.";
                return RedirectToAction(nameof(Index), new { customerGroup = "walkin" });
            }

            string cleanPhone = Utilities.ValidationUtility.NormalizePhone(
                !string.IsNullOrWhiteSpace(phoneNumber) ? phoneNumber : cust.PhoneNumber);

            if (string.IsNullOrWhiteSpace(cleanPhone) || !Utilities.ValidationUtility.IsValidPhone(cleanPhone))
            {
                TempData["ErrorMessage"] = "Vui lòng nhập số điện thoại Việt Nam hợp lệ (10-11 số, bắt đầu bằng số 0) để đưa khách vào Hội viên chính thức!";
                return RedirectToAction(nameof(Index), new { customerGroup = "walkin" });
            }

            var samePhoneMatches = await _context.Customers
                .Where(c => c.Id != id && c.PhoneNumber == cleanPhone)
                .ToListAsync();
            var existingOfficial = samePhoneMatches.FirstOrDefault(c =>
                !Utilities.CustomerCodeUtility.IsMasterCode(c.Code)
                && !Utilities.CustomerCodeUtility.IsSystemWalkInCode(c.Code)
                && !Utilities.CustomerCodeUtility.IsWalkInCode(c.Code));
            var dupOtherWalkIn = samePhoneMatches.FirstOrDefault(c =>
                !Utilities.CustomerCodeUtility.IsMasterCode(c.Code)
                && !Utilities.CustomerCodeUtility.IsSystemWalkInCode(c.Code));

            var tiers = await _context.MembershipTiers.OrderBy(t => t.MinPoints).ToListAsync();
            int staffUserId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : 1;

            if (existingOfficial != null)
            {
                if (!confirmMerge)
                {
                    TempData["ErrorMessage"] = $"Số điện thoại {cleanPhone} đã thuộc Hội viên chính thức [{existingOfficial.Code}] {existingOfficial.FullName}. Hãy mở lại nút Lên Hội viên và xác nhận Gộp hóa đơn & lịch sử vào mã cũ!";
                    return RedirectToAction(nameof(Index), new { customerGroup = "walkin" });
                }

                // Gộp toàn bộ hóa đơn, đặt bàn, gửi cơ, thuê tủ từ hồ sơ KHL_ tạm sang Hội viên chính thức cũ
                var custInvoices = await _context.Invoices.Where(i => i.CustomerId == cust.Id).ToListAsync();
                var custReservations = await _context.Reservations.Where(r => r.CustomerId == cust.Id).ToListAsync();
                var custCues = await _context.CustomerCues.Where(c => c.CustomerId == cust.Id).ToListAsync();
                var custRentals = await _context.LockerRentals.Where(l => l.CustomerId == cust.Id).ToListAsync();
                var custPts = await _context.PointTransactions.Where(p => p.CustomerId == cust.Id).ToListAsync();

                decimal walkInPaidTotal = custInvoices.Where(i => i.Status == "Đã thanh toán").Sum(i => i.TotalPayment);
                int retroPts = walkInPaidTotal > 0m ? (int)(walkInPaidTotal / 10000m) : 0;

                foreach (var inv in custInvoices) inv.CustomerId = existingOfficial.Id;
                foreach (var res in custReservations) res.CustomerId = existingOfficial.Id;
                foreach (var cue in custCues) cue.CustomerId = existingOfficial.Id;
                foreach (var ren in custRentals) ren.CustomerId = existingOfficial.Id;
                foreach (var pt in custPts) pt.CustomerId = existingOfficial.Id;

                existingOfficial.AccountBalance += cust.AccountBalance;
                existingOfficial.AccumulatedPoints += cust.AccumulatedPoints + retroPts;
                Utilities.BidaPricingUtility.SyncCustomerTierByPoints(existingOfficial, tiers);
                await Utilities.CustomerCodeUtility.SyncMemberCodeWithTierAsync(_context, existingOfficial, tiers);

                if (retroPts > 0)
                {
                    _context.PointTransactions.Add(new PointTransaction
                    {
                        CustomerId = existingOfficial.Id,
                        TransactionType = "EARN",
                        Points = retroPts,
                        CreatedAt = DateTime.Now,
                        Notes = Utilities.ValidationUtility.Truncate($"Gộp {cust.Code} -> {existingOfficial.Code} (SĐT {cleanPhone}): +{retroPts}đ từ {custInvoices.Count(i => i.Status == "Đã thanh toán")} hóa đơn cũ", 250)
                    });
                }

                string mergedCode = cust.Code;
                _context.Customers.Remove(cust);

                string targetTierName = tiers.FirstOrDefault(t => t.Id == existingOfficial.MembershipTierId)?.Name ?? "Hội viên Đồng";
                _context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = staffUserId,
                    Action = "MERGE_WALKIN_TO_MEMBER",
                    TableName = "Customers",
                    RecordId = existingOfficial.Id,
                    Description = Utilities.ValidationUtility.Truncate(
                        $"Gộp {mergedCode} vào [{existingOfficial.Code}] {existingOfficial.FullName} ({cleanPhone}): chuyển {custInvoices.Count} HĐ, +{retroPts} điểm ({targetTierName}).", 250),
                    IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1",
                    CreatedAt = DateTime.Now
                });
                await _context.SaveChangesAsync();

                await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new
                {
                    eventType = "CUSTOMER_UPDATED",
                    title = "Gộp dữ liệu hội viên",
                    message = $"Đã gộp {mergedCode} vào [{existingOfficial.Code}] {existingOfficial.FullName} ({cleanPhone}).",
                    targetUrl = "/Customers"
                });

                TempData["SuccessMessage"] = $"Đã gộp toàn bộ {custInvoices.Count} hóa đơn & lịch sử từ {mergedCode} vào Hội viên [{existingOfficial.Code}] {existingOfficial.FullName} (Cộng +{retroPts} điểm • {targetTierName})!";
                return RedirectToAction(nameof(Index), new { customerGroup = "official" });
            }

            if (dupOtherWalkIn != null)
            {
                TempData["ErrorMessage"] = $"Số điện thoại {cleanPhone} đang gắn với hồ sơ [{dupOtherWalkIn.Code}] {dupOtherWalkIn.FullName}. Không thể đăng ký trùng số điện thoại!";
                return RedirectToAction(nameof(Index), new { customerGroup = "walkin" });
            }

            if (!string.IsNullOrWhiteSpace(fullName))
            {
                cust.FullName = Utilities.ValidationUtility.Truncate(Utilities.ValidationUtility.CleanText(fullName), 100);
            }
            cust.PhoneNumber = cleanPhone;

            var paidStats = await _context.Invoices.AsNoTracking()
                .Where(i => i.CustomerId == cust.Id && i.Status == "Đã thanh toán")
                .GroupBy(i => i.CustomerId)
                .Select(g => new { Count = g.Count(), Total = g.Sum(x => x.TotalPayment) })
                .FirstOrDefaultAsync();

            int addRetroPts = (paidStats != null && paidStats.Total > 0m && cust.AccumulatedPoints == 0)
                ? (int)(paidStats.Total / 10000m)
                : 0;
            int totalAddedPts = 20 + addRetroPts;
            cust.AccumulatedPoints += totalAddedPts;

            Utilities.BidaPricingUtility.SyncCustomerTierByPoints(cust, tiers);
            string tierName = tiers.FirstOrDefault(t => t.Id == cust.MembershipTierId)?.Name ?? "Hội viên Đồng";
            string newCode = await Utilities.CustomerCodeUtility.GenerateNextCodeForTierAsync(_context, cust.MembershipTierId);
            string oldCode = cust.Code;
            cust.Code = newCode;

            _context.PointTransactions.Add(new PointTransaction
            {
                CustomerId = cust.Id,
                TransactionType = "EARN",
                Points = totalAddedPts,
                CreatedAt = DateTime.Now,
                Notes = addRetroPts > 0
                    ? $"Nâng cấp {oldCode} -> {newCode} (SĐT {cleanPhone}): +20đ chào mừng & +{addRetroPts}đ quy đổi từ {paidStats!.Count} hóa đơn trước"
                    : $"Tặng +20 điểm chào mừng nâng cấp từ {oldCode} lên Hội viên {newCode} (SĐT {cleanPhone})"
            });

            int syncInvCount = await _context.Invoices.AsNoTracking().CountAsync(i => i.CustomerId == cust.Id);
            int syncResCount = await _context.Reservations.AsNoTracking().CountAsync(r => r.CustomerId == cust.Id);
            int syncCueCount = await _context.CustomerCues.AsNoTracking().CountAsync(c => c.CustomerId == cust.Id);
            int syncRentCount = await _context.LockerRentals.AsNoTracking().CountAsync(l => l.CustomerId == cust.Id);

            _context.ActivityLogs.Add(new ActivityLog
            {
                UserId = staffUserId,
                Action = "UPGRADE_MEMBER",
                TableName = "Customers",
                RecordId = cust.Id,
                Description = Utilities.ValidationUtility.Truncate(
                    $"Lên Hội viên {oldCode} -> {newCode} ({cust.FullName} • {cleanPhone} • {tierName} • +{totalAddedPts}đ). Đồng bộ {syncInvCount} HĐ, {syncResCount} lịch đặt, {syncCueCount} cơ, {syncRentCount} tủ.", 250),
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1",
                CreatedAt = DateTime.Now
            });

            await _context.SaveChangesAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new
            {
                eventType = "CUSTOMER_UPDATED",
                title = "Đồng bộ Hội viên mới",
                message = $"[{newCode}] {cust.FullName} ({cleanPhone}) đã vào Hội viên chính thức ({tierName}) và đồng bộ POS/Hóa đơn/Đặt bàn.",
                targetUrl = "/Customers"
            });

            TempData["SuccessMessage"] = $"Đã đưa \"{cust.FullName}\" ({cleanPhone}) vào Hội viên chính thức [{newCode} • {tierName}], +{totalAddedPts} điểm & đồng bộ toàn hệ thống (POS, Hóa đơn, Đặt bàn, Tra cứu VIP)!";
            return RedirectToAction(nameof(Index), new { customerGroup = "official" });
        }

        // POST: /Customers/EditCustomer — Chỉnh sửa thông tin Hội viên / Khách vãng lai & đồng bộ dữ liệu liên quan
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditCustomer(
            int id,
            string fullName,
            string? phoneNumber,
            int? membershipTierId = null,
            string customerGroup = "official")
        {
            var cust = await _context.Customers.FindAsync(id);
            if (cust == null || Utilities.CustomerCodeUtility.IsMasterCode(cust.Code) || Utilities.CustomerCodeUtility.IsSystemWalkInCode(cust.Code))
            {
                TempData["ErrorMessage"] = "Không tìm thấy hồ sơ khách hàng hợp lệ để chỉnh sửa.";
                return RedirectToAction(nameof(Index), new { customerGroup });
            }

            string cleanName = Utilities.ValidationUtility.CleanText(fullName);
            if (string.IsNullOrWhiteSpace(cleanName))
            {
                TempData["ErrorMessage"] = "Họ và tên không được để trống.";
                return RedirectToAction(nameof(Index), new { customerGroup });
            }

            bool isWalkIn = Utilities.TournamentUtility.IsWalkInCustomer(cust);
            string cleanPhone = Utilities.ValidationUtility.NormalizePhone(phoneNumber);
            if (!isWalkIn)
            {
                if (string.IsNullOrWhiteSpace(cleanPhone) || !Utilities.ValidationUtility.IsValidPhone(cleanPhone))
                {
                    TempData["ErrorMessage"] = "Hội viên chính thức phải có Số điện thoại Việt Nam hợp lệ (10-11 số).";
                    return RedirectToAction(nameof(Index), new { customerGroup });
                }
            }
            else if (!string.IsNullOrWhiteSpace(phoneNumber) && !Utilities.ValidationUtility.IsValidPhone(cleanPhone))
            {
                TempData["ErrorMessage"] = "Số điện thoại (nếu nhập) phải gồm 10-11 chữ số hợp lệ.";
                return RedirectToAction(nameof(Index), new { customerGroup });
            }

            if (!string.IsNullOrWhiteSpace(cleanPhone))
            {
                var dup = await _context.Customers.AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Id != id && c.PhoneNumber == cleanPhone && !c.Code.StartsWith("KT_") && c.Code != "KH_VANGLAI");
                if (dup != null)
                {
                    TempData["ErrorMessage"] = $"Số điện thoại {cleanPhone} đã thuộc khách hàng [{dup.Code}] {dup.FullName}!";
                    return RedirectToAction(nameof(Index), new { customerGroup });
                }
            }

            string oldSummary = $"[{cust.Code}] {cust.FullName} ({cust.PhoneNumber})";
            cust.FullName = Utilities.ValidationUtility.Truncate(cleanName, 100);
            cust.PhoneNumber = Utilities.ValidationUtility.Truncate(cleanPhone, 15);

            var tiers = await _context.MembershipTiers.OrderBy(t => t.MinPoints).ToListAsync();
            if (!isWalkIn && membershipTierId.HasValue && membershipTierId.Value > 0 && membershipTierId.Value != cust.MembershipTierId)
            {
                var targetTier = tiers.FirstOrDefault(t => t.Id == membershipTierId.Value);
                if (targetTier != null)
                {
                    cust.MembershipTierId = targetTier.Id;
                    if (cust.AccumulatedPoints < targetTier.MinPoints)
                    {
                        int delta = targetTier.MinPoints - cust.AccumulatedPoints;
                        cust.AccumulatedPoints = targetTier.MinPoints;
                        _context.PointTransactions.Add(new PointTransaction
                        {
                            CustomerId = cust.Id,
                            TransactionType = "EARN",
                            Points = delta,
                            CreatedAt = DateTime.Now,
                            Notes = Utilities.ValidationUtility.Truncate($"Điều chỉnh hạng lên {targetTier.Name} (+{delta} điểm sàn)", 250)
                        });
                    }
                    await Utilities.CustomerCodeUtility.SyncMemberCodeWithTierAsync(_context, cust, tiers);
                }
            }

            int uid = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsedUid) ? parsedUid : 1;
            _context.ActivityLogs.Add(new ActivityLog
            {
                UserId = uid,
                Action = "EDIT_CUSTOMER",
                TableName = "Customers",
                RecordId = cust.Id,
                Description = Utilities.ValidationUtility.Truncate($"Sửa thông tin: {oldSummary} -> [{cust.Code}] {cust.FullName} ({cust.PhoneNumber})", 250),
                CreatedAt = DateTime.Now
            });
            await _context.SaveChangesAsync();

            await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new
            {
                eventType = "CUSTOMER_UPDATED",
                title = "Cập nhật thông tin cơ thủ",
                message = $"Đã cập nhật [{cust.Code}] {cust.FullName} ({cust.PhoneNumber}) đồng bộ POS, Giải đấu & Tra cứu VIP."
            });

            TempData["SuccessMessage"] = $"Đã cập nhật thông tin [{cust.Code}] {cust.FullName} ({cust.PhoneNumber}) và đồng bộ toàn hệ thống!";
            return RedirectToAction(nameof(Index), new { customerGroup });
        }

        // POST: /Customers/CancelMembership — Hủy thẻ hội viên / Xóa khách vãng lai + Đối soát hoàn quỹ Ví (PC-HC-)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelMembership(int id, string customerGroup = "official", string refundMethod = "cash")
        {
            var cust = await _context.Customers.FindAsync(id);
            if (cust == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy hội viên cần hủy.";
                return RedirectToAction(nameof(Index), new { customerGroup });
            }

            if (Utilities.TournamentUtility.IsMasterCustomerCode(cust.Code)
                || cust.Code.Equals("KH_VANGLAI", StringComparison.OrdinalIgnoreCase))
            {
                TempData["ErrorMessage"] = "Không thể hủy bản ghi hệ thống mặc định!";
                return RedirectToAction(nameof(Index), new { customerGroup });
            }

            if (await _context.Invoices.AnyAsync(i => i.CustomerId == id && i.Status == "Đang chơi"))
            {
                TempData["ErrorMessage"] = $"Khách \"{cust.FullName}\" đang có bàn chơi chưa thanh toán. Vui lòng chốt thanh toán trước khi hủy!";
                return RedirectToAction(nameof(Index), new { customerGroup });
            }

            var custReservations = await _context.Reservations.Where(r => r.CustomerId == id).ToListAsync();
            if (custReservations.Any(r => Utilities.ReservationLedgerUtility.IsActiveHoldStatus(r.Status)))
            {
                TempData["ErrorMessage"] = $"Khách \"{cust.FullName}\" đang có lịch đặt bàn chưa hoàn tất. Vui lòng hủy/xử lý lịch đặt trước!";
                return RedirectToAction(nameof(Index), new { customerGroup });
            }

            if (await _context.CustomerCues.AnyAsync(c => c.CustomerId == id && c.Status == "Đang lưu kho"))
            {
                TempData["ErrorMessage"] = $"Hội viên \"{cust.FullName}\" đang có cơ bida lưu kho. Vui lòng trả cơ trước khi hủy hội viên!";
                return RedirectToAction(nameof(Index), new { customerGroup });
            }

            if (await _context.LockerRentals.AnyAsync(l => l.CustomerId == id && l.Status == "Đang thuê"))
            {
                TempData["ErrorMessage"] = $"Hội viên \"{cust.FullName}\" đang có tủ đồ đang thuê. Vui lòng trả tủ trước khi hủy hội viên!";
                return RedirectToAction(nameof(Index), new { customerGroup });
            }

            if (await _context.TournamentParticipants.AnyAsync(tp => tp.CustomerId == id))
            {
                TempData["ErrorMessage"] = $"Hội viên \"{cust.FullName}\" đang có hồ sơ thi đấu trong Giải đấu, không thể xóa trực tiếp!";
                return RedirectToAction(nameof(Index), new { customerGroup });
            }

            int staffUid = GetCurrentUserId();
            var now = DateTime.Now;
            decimal refundWalletAmt = Math.Max(0m, cust.AccountBalance);
            string refundSummary = "";
            if (refundWalletAmt > 0m)
            {
                bool isCashRefund = !string.Equals(refundMethod, "qr", StringComparison.OrdinalIgnoreCase)
                                 && !string.Equals(refundMethod, "transfer", StringComparison.OrdinalIgnoreCase);
                if (isCashRefund)
                {
                    var shiftCheck = await Utilities.StaffOperationsUtility.ValidateCounterShiftAsync(_context, staffUid);
                    if (!shiftCheck.Ok)
                    {
                        TempData["ErrorMessage"] = $"Hội viên còn {refundWalletAmt:N0}đ trong Ví. Cần mở ca POS để chi hoàn tiền mặt: {shiftCheck.ErrorMessage}";
                        return RedirectToAction(nameof(Index), new { customerGroup });
                    }
                }

                var refundExpType = await _context.ExpenseTypes
                    .FirstOrDefaultAsync(e => e.Name.Contains("Hoàn quỹ") || e.Name.Contains("Hoàn cọc"));
                if (refundExpType == null)
                {
                    refundExpType = new ExpenseType
                    {
                        Name = "Hoàn quỹ Ví hội viên / Cọc giữ hộ",
                        Description = "Hoàn số dư Ví khi hủy hội viên hoặc hoàn cọc (mã PC-HC-, tách khỏi chi phí vận hành)"
                    };
                    _context.ExpenseTypes.Add(refundExpType);
                    await _context.SaveChangesAsync();
                }

                string baseVoucher = $"PC-HC-{now:ddMMyyHHmmss}";
                string voucherCode = Utilities.ValidationUtility.Truncate(baseVoucher, 20);
                int vSeq = 2;
                while (await _context.PaymentVouchers.AsNoTracking().AnyAsync(v => v.Code == voucherCode))
                {
                    string sfx = $"-{vSeq++}";
                    voucherCode = Utilities.ValidationUtility.Truncate(baseVoucher, 20 - sfx.Length) + sfx;
                }

                string refundMethodLabel = isCashRefund ? "Tiền mặt (Trừ két POS)" : "Chuyển khoản ngân hàng";
                _context.PaymentVouchers.Add(new PaymentVoucher
                {
                    ExpenseTypeId = refundExpType.Id,
                    UserId = staffUid,
                    Code = voucherCode,
                    Amount = refundWalletAmt,
                    CreatedAt = now,
                    ExpensePurpose = Utilities.ValidationUtility.Truncate($"Hoàn số dư Ví khi hủy thẻ [{cust.Code}] {cust.FullName}", 250),
                    Notes = Utilities.ValidationUtility.Truncate($"Hình thức: {refundMethodLabel} • Số dư Ví trước hủy: {refundWalletAmt:N0}đ", 255)
                });
                await _context.SaveChangesAsync();

                if (isCashRefund)
                {
                    await RecordHeldDepositCashAsync("OUT", refundWalletAmt,
                        $"Hoàn quỹ Ví [{cust.Code}] {cust.FullName} khi hủy thẻ ({voucherCode})");
                }

                cust.AccountBalance = 0m;
                refundSummary = $" (Đã đối soát hoàn quỹ Ví {refundWalletAmt:N0}đ qua {refundMethodLabel} • Phiếu {voucherCode})";

                _context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = staffUid,
                    Action = "CANCEL_MEMBERSHIP_REFUND",
                    TableName = "Customers",
                    RecordId = cust.Id,
                    Description = Utilities.ValidationUtility.Truncate(
                        $"Hủy thẻ [{cust.Code}] {cust.FullName} & hoàn quỹ Ví {refundWalletAmt:N0}đ ({refundMethodLabel}, mã phiếu {voucherCode})",
                        250),
                    IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1",
                    CreatedAt = now
                });
            }

            // Bảo toàn lịch sử hóa đơn/đặt bàn cũ bằng cách chuyển về khách vãng lai mặc định KH_VANGLAI trước khi xóa
            var custInvoices = await _context.Invoices.Where(i => i.CustomerId == id).ToListAsync();
            var custCues = await _context.CustomerCues.Where(c => c.CustomerId == id).ToListAsync();
            var custRentals = await _context.LockerRentals.Where(l => l.CustomerId == id).ToListAsync();

            if (custInvoices.Any() || custReservations.Any() || custCues.Any() || custRentals.Any())
            {
                var fallbackWalkIn = await _context.Customers.FirstOrDefaultAsync(c => c.Code == "KH_VANGLAI");
                if (fallbackWalkIn == null)
                {
                    int bronzeTierId = await _context.MembershipTiers
                        .OrderBy(t => t.MinPoints)
                        .Select(t => t.Id)
                        .FirstOrDefaultAsync();
                    fallbackWalkIn = new Customer
                    {
                        Code = "KH_VANGLAI",
                        FullName = "Khách vãng lai",
                        PhoneNumber = "",
                        MembershipTierId = bronzeTierId > 0 ? bronzeTierId : 1,
                        AccumulatedPoints = 0,
                        AccountBalance = 0m,
                        CreatedAt = DateTime.Now
                    };
                    _context.Customers.Add(fallbackWalkIn);
                    await _context.SaveChangesAsync();
                }

                foreach (var inv in custInvoices) inv.CustomerId = fallbackWalkIn.Id;
                foreach (var res in custReservations) res.CustomerId = fallbackWalkIn.Id;
                foreach (var cue in custCues) cue.CustomerId = fallbackWalkIn.Id;
                foreach (var ren in custRentals) ren.CustomerId = fallbackWalkIn.Id;
            }

            var custPts = await _context.PointTransactions.Where(p => p.CustomerId == id).ToListAsync();
            if (custPts.Any()) _context.PointTransactions.RemoveRange(custPts);

            string deletedSummary = $"[{cust.Code}] {cust.FullName} ({cust.PhoneNumber})";
            _context.Customers.Remove(cust);
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Đã hủy & xóa khỏi danh sách: {deletedSummary}{refundSummary}{(custInvoices.Any() ? $" (giữ nguyên {custInvoices.Count} hóa đơn cũ cho báo cáo doanh thu)" : "")}!";
            return RedirectToAction(nameof(Index), new { customerGroup });
        }

        private int GetCurrentUserId()
            => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) && uid > 0 ? uid : 0;

        private async Task RecordHeldDepositCashAsync(string txType, decimal amount, string reason)
        {
            if (amount <= 0m) return;
            var openShift = await Utilities.StaffOperationsUtility.GetOpenPosShiftAsync(_context);
            if (openShift == null) return;
            int uid = GetCurrentUserId();
            var staffName = await _context.Users.AsNoTracking()
                .Where(u => u.Id == uid)
                .Select(u => u.FullName)
                .FirstOrDefaultAsync() ?? $"NV #{uid}";
            await Utilities.StaffOperationsUtility.AddShiftCashTransactionAsync(
                _context, openShift.Id, txType, amount, reason, staffName, uid);
        }

        private async Task<string> CompleteLockerRentalAsync(LockerRental rental, Locker? locker, bool forfeitDeposit, string refundMethod)
        {
            var now = DateTime.Now;
            rental.Status = forfeitDeposit ? "Đã thanh lý (Mất cọc)" : "Đã thanh lý / Hoàn cọc";
            rental.EndDate = DateTime.Today;
            if (locker != null) locker.Status = "Trống";
            await _context.SaveChangesAsync();

            var cust = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == rental.CustomerId);
            string custName = cust?.FullName ?? $"KH #{rental.CustomerId}";
            string lkNum = locker?.LockerNumber ?? $"Tủ #{rental.LockerId}";
            int uid = GetCurrentUserId();
            string staffName = Utilities.StaffOperationsUtility.StripRoleSuffix(
                await _context.Users.AsNoTracking()
                    .Where(u => u.Id == uid)
                    .Select(u => u.FullName)
                    .FirstOrDefaultAsync() ?? $"NV #{uid}");

            if (forfeitDeposit && rental.Deposit > 0m)
            {
                // Cọc tủ đã thu vào két/ngân hàng lúc ký hợp đồng -> KHÔNG cộng lại vào két POS ca hiện tại (skipShiftDrawerLink: true)
                var (inv, pmLabel) = await Utilities.CustomerCodeUtility.RecordCounterRevenueAsync(
                    _context, rental.CustomerId, uid, "COC-TU", "cash", rental.Deposit,
                    "FORFEIT_LOCKER_DEPOSIT",
                    $"{staffName} tịch thu cọc tủ {lkNum} của {custName} ({rental.Deposit:N0}đ)",
                    isOnlineChannel: false,
                    skipShiftDrawerLink: true);

                _context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = uid,
                    Action = "TERMINATE_LOCKER_FORFEIT",
                    TableName = "LockerRentals",
                    RecordId = rental.Id,
                    Description = Utilities.ValidationUtility.Truncate(
                        $"{staffName} thanh lý hợp đồng tủ {lkNum} của {custName} - Tịch thu cọc {rental.Deposit:N0}đ do vi phạm/mất chìa khóa (Ghi nhận doanh thu).",
                        250),
                    IpAddress = "127.0.0.1",
                    CreatedAt = now
                });
                await _context.SaveChangesAsync();
                return $"Đã thanh lý {lkNum} & tịch thu cọc {rental.Deposit:N0}đ sang Doanh thu khác ({inv.InvoiceCode}).";
            }

            bool isCashRefund = !string.Equals(refundMethod, "qr", StringComparison.OrdinalIgnoreCase)
                             && !string.Equals(refundMethod, "transfer", StringComparison.OrdinalIgnoreCase);
            if (rental.Deposit > 0m && isCashRefund)
            {
                await RecordHeldDepositCashAsync("OUT", rental.Deposit, $"Hoàn trả cọc tủ {lkNum} của {custName}");
            }

            string methodLabel = isCashRefund ? "Tiền mặt" : "Chuyển khoản";
            _context.ActivityLogs.Add(new ActivityLog
            {
                UserId = uid,
                Action = "TERMINATE_LOCKER_REFUND",
                TableName = "LockerRentals",
                RecordId = rental.Id,
                Description = Utilities.ValidationUtility.Truncate(
                    $"{staffName} thanh lý hợp đồng tủ {lkNum} của {custName} - Hoàn trả cọc {rental.Deposit:N0}đ ({methodLabel}).",
                    250),
                IpAddress = "127.0.0.1",
                CreatedAt = now
            });
            await _context.SaveChangesAsync();

            return $"Đã thanh lý hợp đồng {lkNum} ({rental.Status} {rental.Deposit:N0}đ - {methodLabel}) & mở trống tủ.";
        }

        // POST: /Customers/ReceiveCue — Nhận gửi cơ bida & thuê tủ đồ cá nhân
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReceiveCue(int customerId, string cueBrand, string shaftType, int? lockerId, string paymentMethod = "cash")
        {
            if (customerId <= 0 || string.IsNullOrWhiteSpace(cueBrand))
            {
                TempData["ErrorMessage"] = "Vui lòng chọn hội viên và nhập thương hiệu cơ cần gửi.";
                return RedirectToAction(nameof(Index), new { tab = "cogui" });
            }

            if (lockerId.HasValue && lockerId.Value > 0)
            {
                var shiftCheck = await Utilities.StaffOperationsUtility.ValidateCounterShiftAsync(_context, GetCurrentUserId());
                if (!shiftCheck.Ok)
                {
                    TempData["ErrorMessage"] = shiftCheck.ErrorMessage;
                    return RedirectToAction(nameof(Index), new { tab = "cogui" });
                }
            }

            int nextNum = await _context.CustomerCues.CountAsync() + 1;
            string code = $"GAY_{nextNum:000}";
            while (await _context.CustomerCues.AnyAsync(c => c.Code == code))
            {
                nextNum++;
                code = $"GAY_{nextNum:000}";
            }

            _context.CustomerCues.Add(new CustomerCue
            {
                CustomerId = customerId,
                Code = code,
                CueBrand = cueBrand.Trim(),
                ShaftType = string.IsNullOrWhiteSpace(shaftType) ? "Ngọn tiêu chuẩn" : shaftType.Trim(),
                ReceivedDate = DateTime.Now,
                Status = "Đang lưu kho"
            });

            string lockerMsg = "";
            Locker? assignedLocker = null;
            if (lockerId.HasValue && lockerId.Value > 0)
            {
                var locker = await _context.Lockers.FindAsync(lockerId.Value);
                if (locker != null && locker.Status == "Trống")
                {
                    locker.Status = "Đang thuê";
                    assignedLocker = locker;
                    _context.LockerRentals.Add(new LockerRental
                    {
                        LockerId = locker.Id,
                        CustomerId = customerId,
                        StartDate = DateTime.Today,
                        EndDate = DateTime.Today.AddMonths(1),
                        MonthlyRent = locker.MonthlyRent,
                        Deposit = 100000m,
                        Status = "Đang thuê"
                    });
                    lockerMsg = $" và gán tủ {locker.LockerNumber}";
                }
            }

            await _context.SaveChangesAsync();

            if (assignedLocker != null)
            {
                var cust = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId);
                string custName = cust?.FullName ?? $"KH #{customerId}";
                int uid = GetCurrentUserId();
                if (assignedLocker.MonthlyRent > 0m)
                {
                    if (string.Equals(paymentMethod, "wallet", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(paymentMethod, "vi", StringComparison.OrdinalIgnoreCase))
                    {
                        var deduct = await Utilities.CustomerCodeUtility.TryDeductWalletAsync(_context, customerId, assignedLocker.MonthlyRent);
                        if (!deduct.Ok)
                        {
                            TempData["ErrorMessage"] = deduct.ErrorMessage;
                            return RedirectToAction(nameof(Index), new { tab = "cogui" });
                        }
                    }
                    await Utilities.CustomerCodeUtility.RecordCounterRevenueAsync(
                        _context, customerId, uid, "TU", paymentMethod, assignedLocker.MonthlyRent,
                        "RENT_LOCKER", $"Thuê tủ {assignedLocker.LockerNumber} 1 tháng ({custName})");
                }
                if (string.Equals(paymentMethod, "cash", StringComparison.OrdinalIgnoreCase))
                {
                    await RecordHeldDepositCashAsync("IN", 100000m, $"Thu giữ hộ cọc tủ {assignedLocker.LockerNumber} ({custName})");
                }
            }

            TempData["SuccessMessage"] = $"Đã tiếp nhận gửi cơ '{cueBrand.Trim()}' (Mã {code}){lockerMsg} thành công!";
            return RedirectToAction(nameof(Index), new { tab = "cogui" });
        }

        // POST: /Customers/ReturnCue — Trả cơ cho khách
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReturnCue(int id)
        {
            var cue = await _context.CustomerCues.FindAsync(id);
            if (cue != null)
            {
                cue.Status = cue.Status == "Đang lưu kho" ? "Đã trả khách" : "Đang lưu kho";
                await _context.SaveChangesAsync();
                TempData["SuccessMessage"] = $"Đã cập nhật trạng thái cơ {cue.Code} sang '{cue.Status}'.";
            }
            return RedirectToAction(nameof(Index), new { tab = "cogui" });
        }

        // POST: /Customers/ToggleLocker — Cho thuê nhanh / Trả tủ cá nhân (đồng bộ LockerRentals + POS Shift + Doanh thu)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleLocker(int id, int lockerPage = 1, int? customerId = null, string paymentMethod = "cash", bool forfeitDeposit = false, string refundMethod = "cash")
        {
            var shiftCheck = await Utilities.StaffOperationsUtility.ValidateCounterShiftAsync(_context, GetCurrentUserId());
            if (!shiftCheck.Ok)
            {
                TempData["ErrorMessage"] = shiftCheck.ErrorMessage;
                return RedirectToAction(nameof(Index), new { tab = "cogui", lockerPage });
            }

            var locker = await _context.Lockers.FindAsync(id);
            if (locker != null)
            {
                if (locker.Status == "Trống")
                {
                    if (!customerId.HasValue || customerId.Value <= 0)
                    {
                        TempData["ErrorMessage"] = "Vui lòng chọn hội viên thuê tủ.";
                        return RedirectToAction(nameof(Index), new { tab = "cogui", lockerPage });
                    }
                    int cid = customerId.Value;
                    var custCheck = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid);
                    if (custCheck == null || Utilities.CustomerCodeUtility.IsSystemWalkInCode(custCheck.Code)
                        || Utilities.CustomerCodeUtility.IsWalkInCode(custCheck.Code) || Utilities.CustomerCodeUtility.IsMasterCode(custCheck.Code))
                    {
                        TempData["ErrorMessage"] = "Chỉ hội viên chính thức mới được thuê tủ đồ.";
                        return RedirectToAction(nameof(Index), new { tab = "cogui", lockerPage });
                    }
                    if (locker.MonthlyRent > 0m && (string.Equals(paymentMethod, "wallet", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(paymentMethod, "vi", StringComparison.OrdinalIgnoreCase)))
                    {
                        var deduct = await Utilities.CustomerCodeUtility.TryDeductWalletAsync(_context, cid, locker.MonthlyRent);
                        if (!deduct.Ok)
                        {
                            TempData["ErrorMessage"] = deduct.ErrorMessage;
                            return RedirectToAction(nameof(Index), new { tab = "cogui", lockerPage });
                        }
                    }

                    locker.Status = "Đang thuê";
                    if (cid > 0)
                    {
                        var rental = new LockerRental
                        {
                            LockerId = locker.Id,
                            CustomerId = cid,
                            StartDate = DateTime.Today,
                            EndDate = DateTime.Today.AddMonths(1),
                            MonthlyRent = locker.MonthlyRent,
                            Deposit = 100000m,
                            Status = "Đang thuê"
                        };
                        _context.LockerRentals.Add(rental);
                        await _context.SaveChangesAsync();

                        var cust = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid);
                        string custName = cust?.FullName ?? $"KH #{cid}";
                        int uid = GetCurrentUserId();
                        if (locker.MonthlyRent > 0m)
                        {
                            await Utilities.CustomerCodeUtility.RecordCounterRevenueAsync(
                                _context, cid, uid, "TU", paymentMethod, locker.MonthlyRent,
                                "RENT_LOCKER", $"Thuê nhanh tủ {locker.LockerNumber} 1 tháng ({custName})");
                        }
                        if (string.Equals(paymentMethod, "cash", StringComparison.OrdinalIgnoreCase))
                        {
                            await RecordHeldDepositCashAsync("IN", 100000m, $"Thu giữ hộ cọc tủ {locker.LockerNumber} ({custName})");
                        }
                        TempData["SuccessMessage"] = $"Đã cho thuê tủ {locker.LockerNumber} ({locker.MonthlyRent:N0}đ + cọc giữ hộ 100,000đ) và đồng bộ Ca POS / Doanh thu.";
                    }
                }
                else
                {
                    var activeRentals = await _context.LockerRentals
                        .Where(r => r.LockerId == locker.Id && r.Status == "Đang thuê")
                        .ToListAsync();
                    if (activeRentals.Any())
                    {
                        string msg = "";
                        foreach (var r in activeRentals)
                        {
                            msg = await CompleteLockerRentalAsync(r, locker, forfeitDeposit, refundMethod);
                        }
                        TempData["SuccessMessage"] = msg;
                    }
                    else
                    {
                        locker.Status = "Trống";
                        await _context.SaveChangesAsync();
                        TempData["SuccessMessage"] = $"Đã chuyển trạng thái tủ {locker.LockerNumber} sang 'Trống'.";
                    }
                }
            }
            return RedirectToAction(nameof(Index), new { tab = "cogui", lockerPage });
        }

        // POST: /Customers/TerminateLockerRental — Thu hồi / Thanh lý hợp đồng trực tiếp tại tab Hợp đồng thuê tủ
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TerminateLockerRental(int rentalId, bool forfeitDeposit = false, string refundMethod = "cash")
        {
            var shiftCheck = await Utilities.StaffOperationsUtility.ValidateCounterShiftAsync(_context, GetCurrentUserId());
            if (!shiftCheck.Ok)
            {
                TempData["ErrorMessage"] = shiftCheck.ErrorMessage;
                return RedirectToAction(nameof(Index), new { tab = "hopdong" });
            }

            var rental = await _context.LockerRentals.FindAsync(rentalId);
            if (rental == null || rental.Status != "Đang thuê")
            {
                TempData["ErrorMessage"] = "Hợp đồng thuê tủ không tồn tại hoặc đã thanh lý trước đó.";
                return RedirectToAction(nameof(Index), new { tab = "hopdong" });
            }

            var locker = await _context.Lockers.FindAsync(rental.LockerId);
            string msg = await CompleteLockerRentalAsync(rental, locker, forfeitDeposit, refundMethod);
            TempData["SuccessMessage"] = msg;
            return RedirectToAction(nameof(Index), new { tab = "hopdong" });
        }

        // POST: /Customers/RedeemPoints — Đổi điểm ra số dư Ví thành viên (10đ = 5,000đ -> cộng AccountBalance + cập nhật hạng VIP & mã thẻ)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RedeemPoints(int customerId, int points, string? notes)
        {
            var cust = await _context.Customers.FindAsync(customerId);
            if (cust == null || points <= 0 || points > cust.AccumulatedPoints)
            {
                TempData["ErrorMessage"] = "Số điểm đổi không hợp lệ hoặc vượt quá điểm hiện có của hội viên.";
                return RedirectToAction(nameof(Index), new { tab = "diem" });
            }

            if (!Utilities.DropdownSortUtility.IsOfficialMember(cust) || Utilities.TournamentUtility.IsWalkInCustomer(cust))
            {
                TempData["ErrorMessage"] = "Chỉ Hội viên chính thức mới có Ví thành viên để đổi điểm sang số dư Ví!";
                return RedirectToAction(nameof(Index), new { tab = "diem" });
            }

            decimal creditVnd = points * Utilities.CustomerCodeUtility.PointsToWalletVndRate;
            cust.AccumulatedPoints -= points;
            cust.AccountBalance += creditVnd;

            var tiers = await _context.MembershipTiers.OrderBy(t => t.MinPoints).ToListAsync();
            Utilities.BidaPricingUtility.SyncCustomerTierByPoints(cust, tiers);
            await Utilities.CustomerCodeUtility.SyncMemberCodeWithTierAsync(_context, cust, tiers);

            string reasonNote = string.IsNullOrWhiteSpace(notes)
                ? $"Đổi {points:N0} điểm -> Cộng +{creditVnd:N0}đ vào Ví thành viên"
                : Utilities.ValidationUtility.Truncate($"{notes.Trim()} (+{creditVnd:N0}đ vào Ví)", 255);

            _context.PointTransactions.Add(new PointTransaction
            {
                CustomerId = cust.Id,
                TransactionType = "REDEEM",
                Points = points,
                CreatedAt = DateTime.Now,
                Notes = reasonNote
            });

            _context.ActivityLogs.Add(new ActivityLog
            {
                UserId = GetCurrentUserId(),
                Action = "REDEEM_POINTS_TO_WALLET",
                TableName = "Customers",
                RecordId = cust.Id,
                Description = Utilities.ValidationUtility.Truncate(
                    $"Đổi {points:N0} điểm (+{creditVnd:N0}đ vào Ví HV) cho [{cust.Code}] {cust.FullName}. Ví mới: {cust.AccountBalance:N0}đ",
                    250),
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1",
                CreatedAt = DateTime.Now
            });

            await _context.SaveChangesAsync();
            TempData["SuccessMessage"] = $"Đã đổi {points:N0} điểm (+{creditVnd:N0}đ vào Ví thành viên) cho {cust.FullName} ({cust.Code}). Số dư Ví mới: {cust.AccountBalance:N0}đ • Điểm còn lại: {cust.AccumulatedPoints:N0} pts!";
            return RedirectToAction(nameof(Index), new { tab = "diem" });
        }

        // POST: /Customers/TopUpBalance — Nạp số dư ví CLB cho hội viên (đồng bộ Doanh thu & Ca POS)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TopUpBalance(int customerId, decimal amount, string paymentMethod = "cash")
        {
            var shiftCheck = await Utilities.StaffOperationsUtility.ValidateCounterShiftAsync(_context, GetCurrentUserId());
            if (!shiftCheck.Ok)
            {
                TempData["ErrorMessage"] = shiftCheck.ErrorMessage;
                return RedirectToAction(nameof(Index), new { tab = "diem" });
            }

            var cust = await _context.Customers.FindAsync(customerId);
            if (cust == null || amount <= 0)
            {
                TempData["ErrorMessage"] = "Số tiền nạp ví phải lớn hơn 0.";
                return RedirectToAction(nameof(Index), new { tab = "diem" });
            }
            if (Utilities.CustomerCodeUtility.IsSystemWalkInCode(cust.Code)
                || Utilities.CustomerCodeUtility.IsWalkInCode(cust.Code)
                || Utilities.CustomerCodeUtility.IsMasterCode(cust.Code))
            {
                TempData["ErrorMessage"] = "Chỉ hội viên chính thức mới được nạp Ví thành viên.";
                return RedirectToAction(nameof(Index), new { tab = "diem" });
            }
            if (string.Equals(paymentMethod, "wallet", StringComparison.OrdinalIgnoreCase)
                || string.Equals(paymentMethod, "vi", StringComparison.OrdinalIgnoreCase))
            {
                TempData["ErrorMessage"] = "Không thể dùng Ví thành viên để tự nạp tiền vào Ví. Vui lòng chọn Tiền mặt, VietQR hoặc Quẹt thẻ.";
                return RedirectToAction(nameof(Index), new { tab = "diem" });
            }

            await using var tx = await _context.Database.BeginTransactionAsync();
            await _context.Customers
                .Where(c => c.Id == cust.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.AccountBalance, c => c.AccountBalance + amount));
            await _context.Entry(cust).ReloadAsync();

            var (inv, pmLabel) = await Utilities.CustomerCodeUtility.RecordCounterRevenueAsync(
                _context, cust.Id, GetCurrentUserId(), "NAPVI", paymentMethod, amount,
                "TOPUP_BALANCE", $"Nạp ví hội viên [{cust.Code}] {cust.FullName}");
            await tx.CommitAsync();

            TempData["SuccessMessage"] = $"Đã nạp +{amount:N0}đ ({pmLabel}) vào ví '{cust.FullName}'. Số dư mới: {cust.AccountBalance:N0}đ (HĐ {inv.InvoiceCode} đã đồng bộ Ca POS & Doanh thu)!";
            return RedirectToAction(nameof(Index), new { tab = "diem" });
        }

        // POST: /Customers/ExtendLockerRental — Gia hạn hợp đồng thuê tủ +1 tháng (đồng bộ Doanh thu & Ca POS)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ExtendLockerRental(int rentalId, string paymentMethod = "cash")
        {
            var shiftCheck = await Utilities.StaffOperationsUtility.ValidateCounterShiftAsync(_context, GetCurrentUserId());
            if (!shiftCheck.Ok)
            {
                TempData["ErrorMessage"] = shiftCheck.ErrorMessage;
                return RedirectToAction(nameof(Index), new { tab = "hopdong" });
            }

            var r = await _context.LockerRentals.FindAsync(rentalId);
            if (r == null || r.Status != "Đang thuê")
            {
                TempData["ErrorMessage"] = "Không tìm thấy hợp đồng đang thuê để gia hạn.";
                return RedirectToAction(nameof(Index), new { tab = "hopdong" });
            }

            var locker = await _context.Lockers.AsNoTracking().FirstOrDefaultAsync(l => l.Id == r.LockerId);
            var cust = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == r.CustomerId);
            string lkNum = locker?.LockerNumber ?? $"Tủ #{r.LockerId}";

            if (r.MonthlyRent > 0m)
            {
                await using var tx = await _context.Database.BeginTransactionAsync();
                if (string.Equals(paymentMethod, "wallet", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(paymentMethod, "vi", StringComparison.OrdinalIgnoreCase))
                {
                    var deduct = await Utilities.CustomerCodeUtility.TryDeductWalletAsync(_context, r.CustomerId, r.MonthlyRent);
                    if (!deduct.Ok)
                    {
                        await tx.RollbackAsync();
                        TempData["ErrorMessage"] = deduct.ErrorMessage;
                        return RedirectToAction(nameof(Index), new { tab = "hopdong" });
                    }
                }
                r.EndDate = r.EndDate.AddMonths(1);
                await _context.SaveChangesAsync();

                var (inv, pmLabel) = await Utilities.CustomerCodeUtility.RecordCounterRevenueAsync(
                    _context, r.CustomerId, GetCurrentUserId(), "TU", paymentMethod, r.MonthlyRent,
                    "EXTEND_LOCKER", $"Gia hạn tủ {lkNum} +1 tháng ({cust?.FullName ?? $"KH #{r.CustomerId}"})");
                await tx.CommitAsync();
                TempData["SuccessMessage"] = $"Đã gia hạn tủ {lkNum} đến {r.EndDate:dd/MM/yyyy} • Thu {r.MonthlyRent:N0}đ ({pmLabel}, HĐ {inv.InvoiceCode}) đồng bộ Ca POS & Doanh thu.";
            }
            else
            {
                r.EndDate = r.EndDate.AddMonths(1);
                await _context.SaveChangesAsync();
                TempData["SuccessMessage"] = $"Đã gia hạn hợp đồng thuê tủ {lkNum} đến {r.EndDate:dd/MM/yyyy}.";
            }
            return RedirectToAction(nameof(Index), new { tab = "hopdong" });
        }
    }
}
