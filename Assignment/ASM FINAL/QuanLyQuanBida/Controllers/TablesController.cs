using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Hubs;
using QuanLyQuanBida.Models;
using QuanLyQuanBida.Utilities;
using QuanLyQuanBida.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace QuanLyQuanBida.Controllers
{
    // ===================================================================================
    // CONTROLLER: QUẢN LÝ HÀNG HÓA - QUẢN LÝ 20 BÀN BIDA & BIỂU PHÍ KHUNG GIỜ
    // - Đồng bộ 100% SQL Server & SignalR sang Sơ đồ bàn POS, Web Vãng Lai & AI Trợ lý!
    // ===================================================================================
    [Authorize(Policy = "AdminOrManager")]
    public class TablesController : Controller
    {
        private readonly QuanLyQuanBidaContext _context;
        private readonly IHubContext<BidaHub> _hub;

        public TablesController(QuanLyQuanBidaContext context, IHubContext<BidaHub> hub)
        {
            _context = context;
            _hub = hub;
        }

        public async Task<IActionResult> Index(int? areaId, string? tab = null)
        {
            ViewData["Title"] = "Quản lý Bàn & Giá - BOLT BILLIARDS";
            ViewBag.ActiveTab = string.IsNullOrWhiteSpace(tab) ? "dsban" : tab.Trim().ToLowerInvariant();

            await BidaPricingUtility.SyncTableStatusesAsync(_context);

            var areas = await _context.TableAreas.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
            var areaDict = areas.ToDictionary(a => a.Id, a => a);
            var types = await _context.TableTypes.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
            var typeDict = types.ToDictionary(t => t.Id, t => t);
            var tables = (await _context.BilliardTables.AsNoTracking().ToListAsync())
                .OrderBy(t => t.TableAreaId)
                .ThenBy(t => Utilities.DropdownSortUtility.NaturalSortKey(t.Code))
                .ThenBy(t => t.Id)
                .ToList();
            var slots = await _context.TimeSlotPrices.AsNoTracking().OrderBy(s => s.TableTypeId).ThenBy(s => s.Id).ToListAsync();
            var equipments = await _context.TableEquipments.AsNoTracking().OrderBy(e => e.BilliardTableId).ToListAsync();

            var slotsByType = slots.GroupBy(s => s.TableTypeId).ToDictionary(g => g.Key, g => g.OrderBy(x => x.Id).ToList());

            var rows = tables.Select(t =>
            {
                var typeSlots = slotsByType.ContainsKey(t.TableTypeId) ? slotsByType[t.TableTypeId] : new List<TimeSlotPrice>();
                decimal dayPrice = typeSlots.Count >= 1 ? typeSlots[0].SlotPrice : (typeDict.ContainsKey(t.TableTypeId) ? typeDict[t.TableTypeId].BasePrice : 59000m);
                return new PosTableCardViewModel
                {
                    Id = t.Id,
                    Code = t.Code,
                    Name = t.Name,
                    AreaId = t.TableAreaId,
                    AreaCode = areaDict.ContainsKey(t.TableAreaId) ? areaDict[t.TableAreaId].Code : "",
                    AreaName = areaDict.ContainsKey(t.TableAreaId) ? areaDict[t.TableAreaId].Name : "Khu vực",
                    TableTypeName = typeDict.ContainsKey(t.TableTypeId) ? typeDict[t.TableTypeId].Name : "Bàn Pool 9-Ball",
                    HourlyRate = dayPrice,
                    Status = t.Status
                };
            }).ToList();

            var vm = new TablesManageViewModel
            {
                Tables = areaId.HasValue && areaId.Value > 0 ? rows.Where(r => r.AreaId == areaId.Value).ToList() : rows,
                Areas = areas,
                TableTypes = types,
                TimeSlots = slots.Select(s => new TimeSlotRowViewModel
                {
                    Id = s.Id,
                    TableTypeId = s.TableTypeId,
                    TableTypeName = typeDict.ContainsKey(s.TableTypeId) ? typeDict[s.TableTypeId].Name : $"Loại #{s.TableTypeId}",
                    SlotStartTime = s.SlotStartTime,
                    SlotEndTime = s.SlotEndTime,
                    SlotPrice = s.SlotPrice
                }).ToList(),
                Equipments = equipments,
                TableNameDict = tables.ToDictionary(t => t.Id, t => $"{t.Code} — {t.Name}")
            };

            ViewBag.AllTables = rows;
            ViewBag.SelectedAreaId = areaId;
            ViewBag.SlotsByType = slotsByType;
            ViewBag.TablesById = tables.ToDictionary(t => t.Id, t => t);

            // Bảo trì bàn (TableMaintenances)
            var maintList = await _context.TableMaintenances.AsNoTracking().OrderByDescending(m => m.MaintenanceDate).ThenByDescending(m => m.Id).ToListAsync();
            var tblById = tables.ToDictionary(t => t.Id, t => t);
            ViewBag.Maintenances = maintList.Select(m => new TableMaintenanceRowViewModel
            {
                Id = m.Id,
                BilliardTableId = m.BilliardTableId,
                TableName = tblById.TryGetValue(m.BilliardTableId, out var tb) ? tb.Name : $"Bàn #{m.BilliardTableId}",
                TableStatus = tb?.Status ?? "",
                MaintenanceType = m.MaintenanceType,
                Cost = m.Cost,
                MaintenanceDate = m.MaintenanceDate,
                PerformedBy = m.PerformedBy,
                Notes = m.Notes
            }).ToList();

            // Khuyến mãi (Promotions)
            ViewBag.Promotions = await _context.Promotions.AsNoTracking().OrderByDescending(p => p.EndDate).ThenByDescending(p => p.Id).ToListAsync();

            // Lịch sử chuyển/gộp bàn (TableTransfers)
            var invDict = await _context.Invoices.AsNoTracking().ToDictionaryAsync(i => i.Id, i => i.InvoiceCode);
            var transfers = await _context.TableTransfers.AsNoTracking().OrderByDescending(t => t.TransferTime).Take(30).ToListAsync();
            ViewBag.Transfers = transfers.Select(tr => new TableTransferRowViewModel
            {
                Id = tr.Id,
                InvoiceId = tr.InvoiceId,
                InvoiceCode = invDict.TryGetValue(tr.InvoiceId, out var ic) ? ic : $"#{tr.InvoiceId}",
                FromTableName = tblById.TryGetValue(tr.FromTableId, out var ft) ? ft.Name : $"Bàn #{tr.FromTableId}",
                ToTableName = tblById.TryGetValue(tr.ToTableId, out var tt) ? tt.Name : $"Bàn #{tr.ToTableId}",
                TransferTime = tr.TransferTime,
                Notes = tr.Notes
            }).ToList();

            // Đặt bàn (Reservations)
            var custDict = await _context.Customers.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c);
            var reservations = await _context.Reservations.AsNoTracking().OrderByDescending(r => r.ArrivalTime).Take(30).ToListAsync();
            ViewBag.Reservations = reservations.Select(r =>
            {
                custDict.TryGetValue(r.CustomerId, out var cu);
                tblById.TryGetValue(r.BilliardTableId, out var bt);
                return new PosReservationRowViewModel
                {
                    Id = r.Id,
                    CustomerId = r.CustomerId,
                    CustomerName = cu?.FullName ?? "Khách vãng lai",
                    CustomerPhone = cu?.PhoneNumber ?? "",
                    BilliardTableId = r.BilliardTableId,
                    TableCode = bt?.Code ?? "",
                    TableName = bt?.Name ?? $"Bàn #{r.BilliardTableId}",
                    ArrivalTime = r.ArrivalTime,
                    GuestCount = r.GuestCount,
                    Deposit = r.Deposit,
                    Status = r.Status
                };
            }).ToList();

            return View(vm);
        }

        // POST: /Tables/CreateTimeSlot — Thêm mới khung giờ & đơn giá
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateTimeSlot(int tableTypeId, string startTime, string endTime, decimal slotPrice)
        {
            var (ok, msg) = await BidaPricingUtility.CreateTimeSlotAsync(_context, tableTypeId, startTime, endTime, slotPrice);
            if (ok) await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_STRUCTURE_UPDATED", title = "Thêm khung giờ giá", message = msg });
            TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index), new { tab = "banggia" });
        }

        // POST: /Tables/UpdateTimeSlot — Sửa khung giờ & đơn giá (lưu thẳng SQL Server, đồng bộ ngay sang POS)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateTimeSlot(int id, string startTime, string endTime, decimal slotPrice)
        {
            var (ok, msg) = await BidaPricingUtility.UpdateTimeSlotAsync(_context, id, startTime, endTime, slotPrice);
            if (ok) await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_STRUCTURE_UPDATED", title = "Cập nhật khung giờ giá", message = msg });
            TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index), new { tab = "banggia" });
        }

        // POST: /Tables/DeleteTimeSlot — Xóa khung giờ tính giá
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteTimeSlot(int id)
        {
            var (ok, msg) = await BidaPricingUtility.DeleteTimeSlotAsync(_context, id);
            if (ok) await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_STRUCTURE_UPDATED", title = "Xóa khung giờ giá", message = msg });
            TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index), new { tab = "banggia" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateTable(string code, string name, int tableAreaId, int tableTypeId)
        {
            var (ok, msg, _) = await BidaPricingUtility.CreateTableAsync(_context, code, name, tableAreaId, tableTypeId);
            if (ok) await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_STRUCTURE_UPDATED", title = "Thêm bàn mới", message = msg });
            TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index), new { tab = "dsban" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateTable(int id, string code, string name, int tableAreaId, int tableTypeId)
        {
            var (ok, msg) = await BidaPricingUtility.UpdateTableAsync(_context, id, code, name, tableAreaId, tableTypeId);
            if (ok) await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_STRUCTURE_UPDATED", title = "Cập nhật bàn", message = msg });
            TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index), new { tab = "dsban" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteTable(int id)
        {
            var (ok, msg) = await BidaPricingUtility.DeleteTableAsync(_context, id);
            if (ok) await _hub.Clients.All.SendAsync("ReceiveBidaEvent", new { eventType = "TABLE_STRUCTURE_UPDATED", title = "Xóa bàn", message = msg });
            TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index), new { tab = "dsban" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangeStatus(int id, string status)
        {
            await BidaPricingUtility.SyncTableStatusesAsync(_context);
            TempData["ErrorMessage"] = "Không hỗ trợ đổi trạng thái bàn thủ công tại đây. Vui lòng thao tác qua Sơ đồ bàn (POS) hoặc Phiếu Bảo trì để đảm bảo đồng bộ dữ liệu.";
            return RedirectToAction(nameof(Index));
        }

        // POST: /Tables/CreateMaintenance — Lập phiếu bảo trì bàn + Đồng bộ khóa bàn & Phiếu chi Báo cáo
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateMaintenance(int billiardTableId, string maintenanceType, decimal cost, string? performedBy, string? notes, bool lockTable = true, bool createVoucher = true)
        {
            var table = await _context.BilliardTables.FindAsync(billiardTableId);
            if (table == null || string.IsNullOrWhiteSpace(maintenanceType) || cost < 0)
            {
                TempData["ErrorMessage"] = "Vui lòng chọn bàn và nhập hạng mục bảo trì, chi phí hợp lệ.";
                return RedirectToAction(nameof(Index));
            }

            _context.TableMaintenances.Add(new TableMaintenance
            {
                BilliardTableId = table.Id,
                MaintenanceType = ValidationUtility.Truncate(maintenanceType, 100),
                Cost = cost,
                MaintenanceDate = DateTime.Now,
                PerformedBy = string.IsNullOrWhiteSpace(performedBy) ? "Đội kỹ thuật CLB" : ValidationUtility.Truncate(performedBy, 100),
                Notes = ValidationUtility.Truncate(notes, 255)
            });

            if (lockTable && table.Status != "Đang chơi")
            {
                table.Status = "Bảo trì";
                var eq = await _context.TableEquipments.FirstOrDefaultAsync(e => e.BilliardTableId == table.Id);
                if (eq != null) eq.Status = "Đang bảo trì";
            }

            int userId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) && uid > 0 ? uid : 1;
            if (createVoucher && cost > 0)
            {
                var expType = await _context.ExpenseTypes.FirstOrDefaultAsync(e => e.Name.Contains("bảo trì"))
                              ?? await _context.ExpenseTypes.FirstOrDefaultAsync();
                if (expType != null)
                {
                    _context.PaymentVouchers.Add(new PaymentVoucher
                    {
                        ExpenseTypeId = expType.Id,
                        UserId = userId,
                        Code = $"PC-BT-{DateTime.Now:MMddHHmm}",
                        Amount = cost,
                        CreatedAt = DateTime.Now,
                        ExpensePurpose = ValidationUtility.Truncate($"Bảo trì {table.Name}: {maintenanceType}", 255),
                        Notes = ValidationUtility.Truncate(performedBy, 255)
                    });
                }
            }

            await _context.SaveChangesAsync();
            TempData["SuccessMessage"] = $"Đã lập phiếu bảo trì '{maintenanceType}' cho {table.Name} ({cost:N0}đ){(createVoucher && cost > 0 ? " và đồng bộ sang Phiếu Chi Báo Cáo!" : ".")}";
            return RedirectToAction(nameof(Index), new { tab = "baotri" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CompleteMaintenance(int tableId)
        {
            var table = await _context.BilliardTables.FindAsync(tableId);
            if (table != null)
            {
                table.Status = "Trống";
                var eq = await _context.TableEquipments.FirstOrDefaultAsync(e => e.BilliardTableId == table.Id);
                if (eq != null) eq.Status = "Hoạt động tốt";
                await _context.SaveChangesAsync();
                await BidaPricingUtility.SyncTableStatusesAsync(_context);
                TempData["SuccessMessage"] = $"Đã hoàn tất bảo trì {table.Name} và đồng bộ trạng thái bàn trên POS!";
            }
            return RedirectToAction(nameof(Index), new { tab = "baotri" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateEquipment(int id, string name, int quantity, string status)
        {
            var eq = await _context.TableEquipments.FindAsync(id);
            if (eq != null && !string.IsNullOrWhiteSpace(name))
            {
                eq.Name = ValidationUtility.Truncate(name, 100);
                eq.Quantity = Math.Max(1, quantity);
                eq.Status = ValidationUtility.Truncate(status, 20);
                await _context.SaveChangesAsync();
                TempData["SuccessMessage"] = $"Đã cập nhật thiết bị '{eq.Name}'.";
            }
            return RedirectToAction(nameof(Index), new { tab = "thietbi" });
        }

        // POST: /Tables/CreatePromotion — Quản lý Khuyến mãi (đồng bộ Web Khách & POS)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreatePromotion(string code, string name, decimal? discountPercent, decimal? discountAmount, DateTime startDate, DateTime endDate)
        {
            var normCode = ValidationUtility.NormalizeCode(code, 20);
            if (string.IsNullOrWhiteSpace(normCode) || string.IsNullOrWhiteSpace(name))
            {
                TempData["ErrorMessage"] = "Vui lòng nhập mã và tên chương trình khuyến mãi.";
                return RedirectToAction(nameof(Index));
            }
            if (await _context.Promotions.AnyAsync(p => p.Code == normCode))
            {
                TempData["ErrorMessage"] = $"Mã khuyến mãi '{normCode}' đã tồn tại.";
                return RedirectToAction(nameof(Index), new { tab = "khuyenmai" });
            }
            if (discountPercent.HasValue && (discountPercent.Value < 0 || discountPercent.Value > 100))
            {
                TempData["ErrorMessage"] = "Phần trăm giảm giá phải nằm trong khoảng 0% đến 100%.";
                return RedirectToAction(nameof(Index), new { tab = "khuyenmai" });
            }
            if (discountAmount.HasValue && discountAmount.Value < 0)
            {
                TempData["ErrorMessage"] = "Số tiền giảm giá không được âm.";
                return RedirectToAction(nameof(Index), new { tab = "khuyenmai" });
            }
            if (endDate < startDate) endDate = startDate;

            _context.Promotions.Add(new Promotion
            {
                Code = normCode,
                Name = ValidationUtility.Truncate(name, 100),
                DiscountPercent = discountPercent > 0 ? discountPercent : null,
                DiscountAmount = discountAmount > 0 ? discountAmount : null,
                StartDate = startDate.Date,
                EndDate = endDate.Date
            });
            await _context.SaveChangesAsync();
            TempData["SuccessMessage"] = $"Đã tạo khuyến mãi '{normCode}' — đồng bộ ngay sang POS & Web Vãng Lai!";
            return RedirectToAction(nameof(Index), new { tab = "khuyenmai" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeletePromotion(int id)
        {
            var promo = await _context.Promotions.FindAsync(id);
            if (promo != null)
            {
                bool used = await _context.Invoices.AnyAsync(i => i.PromotionId == id);
                if (used)
                {
                    promo.EndDate = DateTime.Today.AddDays(-1);
                    await _context.SaveChangesAsync();
                    TempData["SuccessMessage"] = $"Mã '{promo.Code}' đã từng áp dụng cho hóa đơn nên hệ thống đã cho hết hạn để bảo toàn lịch sử.";
                }
                else
                {
                    _context.Promotions.Remove(promo);
                    await _context.SaveChangesAsync();
                    TempData["SuccessMessage"] = $"Đã xóa mã khuyến mãi '{promo.Code}'.";
                }
            }
            return RedirectToAction(nameof(Index), new { tab = "khuyenmai" });
        }
    }
}
