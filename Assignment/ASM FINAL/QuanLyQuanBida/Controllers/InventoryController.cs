using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyQuanBida.Data;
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
    // CONTROLLER: QUẢN LÝ HÀNG HÓA - KHO & NHẬP HÀNG (ĐỒNG BỘ 100% SQL SERVER QUA EF CORE)
    // - Đồng bộ trực tiếp với Thực đơn (/Menu): chung bảng ServiceItems & Inventories
    // - Khi lập phiếu nhập hàng hoặc kiểm kê kho -> tự động cập nhật ngay sang /Menu
    // ===================================================================================
    [Authorize(Policy = "Perm_STOCK_IMPORT")]
    public class InventoryController : Controller
    {
        private readonly QuanLyQuanBidaContext _context;
        private readonly IWebHostEnvironment _env;

        public InventoryController(QuanLyQuanBidaContext context, IWebHostEnvironment env)
        {
            _context = context;
            _env = env;
        }

        public async Task<IActionResult> Index(string? searchString, string? status, int? quickImportId = null, string tab = "tonkho")
        {
            ViewData["Title"] = "Kho & Nhập hàng - BOLT BILLIARDS";

            var items = await _context.ServiceItems.AsNoTracking().OrderBy(s => s.CategoryId).ThenBy(s => s.Id).ToListAsync();
            var categories = await _context.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name);
            var inventories = await _context.Inventories.AsNoTracking()
                .GroupBy(i => i.ServiceItemId)
                .ToDictionaryAsync(g => g.Key, g => new
                {
                    Stock = g.Sum(x => x.StockQuantity),
                    Reorder = g.First().ReorderLevel
                });

            var receiptDetails = await _context.GoodsReceiptDetails.AsNoTracking().ToListAsync();
            var avgPriceByItem = await InventoryUtility.GetCostDictionaryAsync(_context, items, receiptDetails);

            var rows = items.Select(item =>
            {
                int stock = inventories.ContainsKey(item.Id) ? inventories[item.Id].Stock : 0;
                int reorder = inventories.ContainsKey(item.Id) ? inventories[item.Id].Reorder : 10;
                decimal avgCost = avgPriceByItem.ContainsKey(item.Id) ? avgPriceByItem[item.Id] : Math.Round(item.UnitPrice * 0.58m, 0);

                return new InventoryItemRow
                {
                    ServiceItemId = item.Id,
                    Code = item.Code,
                    Name = item.Name,
                    CategoryName = categories.ContainsKey(item.CategoryId) ? categories[item.CategoryId] : "Khác",
                    Unit = item.Unit,
                    Image = item.Image,
                    StockQuantity = stock,
                    ReorderLevel = reorder,
                    AvgImportPrice = avgCost,
                    UnitPrice = item.UnitPrice,
                    IsActive = item.IsActive
                };
            }).ToList();

            var vm = new InventoryDashboardViewModel
            {
                TotalInventoryValue = rows.Sum(r => r.StockQuantity * r.AvgImportPrice),
                LowStockCount = rows.Count(r => r.StockQuantity <= r.ReorderLevel)
            };

            // Lọc tìm kiếm nếu có
            var filteredRows = rows.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(searchString))
            {
                var kw = searchString.Trim().ToLower();
                filteredRows = filteredRows.Where(r => r.Name.ToLower().Contains(kw) || r.Code.ToLower().Contains(kw) || r.CategoryName.ToLower().Contains(kw));
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                filteredRows = filteredRows.Where(r => r.StatusKey == status);
            }
            vm.Items = filteredRows
                .OrderBy(r => r.StockQuantity <= r.ReorderLevel ? 0 : 1)
                .ThenBy(r => r.CategoryName)
                .ThenBy(r => r.Name)
                .ToList();

            // Lịch sử phiếu nhập thật từ SQL Server
            var suppliers = await _context.Suppliers.AsNoTracking().OrderBy(s => s.Name).ThenBy(s => s.Id).ToListAsync();
            var supDict = suppliers.ToDictionary(s => s.Id, s => s.Name);
            var userDict = await _context.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.FullName);
            var itemDict = items.ToDictionary(i => i.Id, i => i.Name);

            var receipts = await _context.GoodsReceipts.AsNoTracking().OrderByDescending(g => g.ImportDate).ToListAsync();
            var detailsByReceipt = receiptDetails.GroupBy(d => d.GoodsReceiptId).ToDictionary(g => g.Key, g => g.ToList());

            vm.Receipts = receipts.Select(r =>
            {
                var lines = detailsByReceipt.ContainsKey(r.Id) ? detailsByReceipt[r.Id] : new List<GoodsReceiptDetail>();
                var summary = lines.Any()
                    ? string.Join(", ", lines.Take(3).Select(l => $"{(itemDict.ContainsKey(l.ServiceItemId) ? itemDict[l.ServiceItemId] : $"SP #{l.ServiceItemId}")} (x{l.Quantity})"))
                    : "Phiếu nhập hàng tổng hợp";

                return new GoodsReceiptRow
                {
                    Id = r.Id,
                    UserId = r.UserId,
                    Code = r.Code,
                    SupplierName = supDict.ContainsKey(r.SupplierId) ? supDict[r.SupplierId] : "Nhà cung cấp",
                    StaffName = userDict.ContainsKey(r.UserId) ? userDict[r.UserId] : "Quản trị viên",
                    ImportDate = r.ImportDate,
                    TotalImportAmount = r.TotalImportAmount,
                    ItemsSummary = summary,
                    LineCount = lines.Count,
                    ReceiptImageUrl = r.ReceiptImageUrl
                };
            }).ToList();

            vm.TotalImportedAmount = receipts.Sum(r => r.TotalImportAmount);
            vm.Suppliers = suppliers;

            ViewBag.AllItems = rows.OrderBy(r => r.CategoryName).ThenBy(r => r.Name).ToList();
            ViewBag.SearchString = searchString;
            ViewBag.SelectedStatus = status;
            ViewBag.QuickImportId = quickImportId;
            ViewBag.ActiveTab = string.IsNullOrWhiteSpace(tab) ? "tonkho" : tab.Trim().ToLowerInvariant();

            var audits = await _context.InventoryAudits.AsNoTracking()
                .OrderByDescending(a => a.AuditDate)
                .ThenByDescending(a => a.Id)
                .ToListAsync();
            ViewBag.Audits = audits.Select(a => new InventoryAuditRowViewModel
            {
                Id = a.Id,
                Code = a.Code,
                StaffName = userDict.ContainsKey(a.UserId) ? userDict[a.UserId] : $"NV #{a.UserId}",
                AuditDate = a.AuditDate,
                Notes = a.Notes
            }).ToList();

            return View(vm);
        }

        // POST: /Inventory/ImportStock — Nhập kho nhiều mặt hàng (Multi-item), cập nhật Giá vốn MAC & tự lập Phiếu chi (nếu chọn)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ImportStock(
            int supplierId,
            int[]? serviceItemIds = null,
            int[]? quantities = null,
            decimal[]? importPrices = null,
            bool createPaymentVoucher = false,
            int? serviceItemId = null,
            int? quantity = null,
            decimal? importPrice = null,
            IFormFile? receiptImage = null)
        {
            var rawLines = new List<(int ItemId, int Qty, decimal Price)>();
            if (serviceItemIds != null && serviceItemIds.Length > 0)
            {
                for (int i = 0; i < serviceItemIds.Length; i++)
                {
                    int sid = serviceItemIds[i];
                    int qty = (quantities != null && i < quantities.Length) ? quantities[i] : 0;
                    decimal pr = (importPrices != null && i < importPrices.Length) ? importPrices[i] : 0m;
                    if (sid > 0 && qty > 0 && pr >= 0m)
                    {
                        rawLines.Add((sid, qty, pr));
                    }
                }
            }
            else if (serviceItemId.HasValue && serviceItemId.Value > 0 && quantity.HasValue && quantity.Value > 0 && (importPrice ?? 0m) >= 0m)
            {
                rawLines.Add((serviceItemId.Value, quantity.Value, importPrice ?? 0m));
            }

            if (!rawLines.Any())
            {
                TempData["ErrorMessage"] = "Vui lòng chọn ít nhất 1 mặt hàng hợp lệ (số lượng > 0, đơn giá >= 0).";
                return RedirectToAction(nameof(Index));
            }

            var itemIds = rawLines.Select(x => x.ItemId).Distinct().ToList();
            var dbItems = await _context.ServiceItems.AsNoTracking().Where(s => itemIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s);
            var validLines = rawLines.Where(x => dbItems.ContainsKey(x.ItemId)).ToList();
            if (!validLines.Any())
            {
                TempData["ErrorMessage"] = "Không tìm thấy mặt hàng hợp lệ để nhập kho.";
                return RedirectToAction(nameof(Index));
            }

            var supplier = await _context.Suppliers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == supplierId);
            if (supplier == null)
            {
                TempData["ErrorMessage"] = "Nhà cung cấp được chọn không hợp lệ.";
                return RedirectToAction(nameof(Index));
            }

            var vatRes = await BidaPricingUtility.SaveUploadedImageAsync(receiptImage, _env.WebRootPath, "uploads/invoices", "vat_nk", maxSizeMb: 10);
            if (!vatRes.Ok)
            {
                TempData["ErrorMessage"] = vatRes.ErrorMessage;
                return RedirectToAction(nameof(Index));
            }

            int userId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : 1;
            var now = DateTime.Now;
            string code = $"PN-{now:yyMM}-{now:HHmmss}";
            while (await _context.GoodsReceipts.AnyAsync(g => g.Code == code))
            {
                code = $"PN-{now:yyMM}-{now:HHmmss}-{Guid.NewGuid().ToString("N")[..3]}";
            }
            decimal total = validLines.Sum(x => x.Qty * x.Price);

            var receipt = new GoodsReceipt
            {
                SupplierId = supplierId,
                UserId = userId,
                Code = ValidationUtility.Truncate(code, 20),
                ImportDate = now,
                TotalImportAmount = total,
                ReceiptImageUrl = vatRes.RelativePath
            };
            _context.GoodsReceipts.Add(receipt);
            await _context.SaveChangesAsync();

            var allItems = await _context.ServiceItems.AsNoTracking().ToListAsync();
            var allReceiptDetails = await _context.GoodsReceiptDetails.AsNoTracking().ToListAsync();
            var macMap = await InventoryUtility.GetMacMapAsync(_context);
            var curCostDict = await InventoryUtility.GetCostDictionaryAsync(_context, allItems, allReceiptDetails);
            var invDict = await _context.Inventories.Where(i => itemIds.Contains(i.ServiceItemId)).ToDictionaryAsync(i => i.ServiceItemId, i => i);

            var descParts = new List<string>();
            foreach (var line in validLines)
            {
                var item = dbItems[line.ItemId];
                _context.GoodsReceiptDetails.Add(new GoodsReceiptDetail
                {
                    GoodsReceiptId = receipt.Id,
                    ServiceItemId = line.ItemId,
                    Quantity = line.Qty,
                    ImportPrice = line.Price
                });

                invDict.TryGetValue(line.ItemId, out var inv);
                int oldQty = inv?.StockQuantity ?? 0;
                decimal oldMac = macMap.TryGetValue(line.ItemId, out var savedMac)
                    ? savedMac
                    : curCostDict.GetValueOrDefault(line.ItemId, Math.Round(item.UnitPrice * 0.58m, 0));
                decimal nextMac = InventoryUtility.ComputeNextMac(oldQty, oldMac, line.Qty, line.Price);
                macMap[line.ItemId] = nextMac;

                if (inv == null)
                {
                    inv = new Inventory { ServiceItemId = line.ItemId, StockQuantity = line.Qty, ReorderLevel = 10 };
                    _context.Inventories.Add(inv);
                    invDict[line.ItemId] = inv;
                }
                else
                {
                    inv.StockQuantity += line.Qty;
                }

                descParts.Add($"+{line.Qty} {item.Unit} {item.Name} ({line.Price:N0}đ)");
            }

            string? createdVoucherCode = null;
            if (createPaymentVoucher && total > 0m)
            {
                const string stockExpName = "Chi nhập hàng hóa / Kho F&B";
                var expType = await _context.ExpenseTypes.FirstOrDefaultAsync(e =>
                    e.Name == stockExpName || e.Name.Contains("nhập hàng"));
                if (expType == null)
                {
                    expType = new ExpenseType
                    {
                        Name = stockExpName,
                        Description = "Chi phí nhập hàng từ nhà cung cấp vào kho (tự động đồng bộ sang Báo cáo tài chính)"
                    };
                    _context.ExpenseTypes.Add(expType);
                    await _context.SaveChangesAsync();
                }

                string vBase = $"PC-NK-{now:ddHHmmss}";
                createdVoucherCode = ValidationUtility.Truncate(vBase, 20);
                int vIdx = 1;
                while (await _context.PaymentVouchers.AnyAsync(v => v.Code == createdVoucherCode))
                {
                    string suffixStr = $"-{vIdx++}";
                    createdVoucherCode = ValidationUtility.Truncate(vBase, 20 - suffixStr.Length) + suffixStr;
                }

                _context.PaymentVouchers.Add(new PaymentVoucher
                {
                    ExpenseTypeId = expType.Id,
                    UserId = userId,
                    Code = createdVoucherCode,
                    Amount = total,
                    CreatedAt = now,
                    ExpensePurpose = ValidationUtility.Truncate($"Chi nhập kho phiếu {receipt.Code} ({supplier.Name})", 255),
                    Notes = ValidationUtility.Truncate(string.Join(", ", descParts), 255),
                    ReceiptImageUrl = vatRes.RelativePath
                });
            }

            _context.ActivityLogs.Add(new ActivityLog
            {
                UserId = userId,
                Action = "IMPORT_STOCK",
                TableName = "GoodsReceipts",
                RecordId = receipt.Id,
                Description = ValidationUtility.Truncate($"Nhập kho {receipt.Code} ({supplier.Name}): {string.Join(", ", descParts)} • Tổng {total:N0}đ{(createdVoucherCode != null ? $" [Phiếu chi {createdVoucherCode}]" : "")}", 250),
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1",
                CreatedAt = now
            });

            await _context.SaveChangesAsync();
            await InventoryUtility.SaveMacMapAsync(_context, macMap);

            TempData["SuccessMessage"] = $"Đã nhập kho phiếu {receipt.Code} ({validLines.Count} mặt hàng, tổng {total:N0}đ) & cập nhật Giá vốn MAC!{(createdVoucherCode != null ? $" Tự động lập Phiếu chi {createdVoucherCode} sang Báo cáo." : "")}";
            return RedirectToAction(nameof(Index));
        }

        // POST: /Inventory/UpdateAudit — Kiểm kê điều chỉnh tồn kho thực tế (hiển thị chênh lệch)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateAudit(int serviceItemId, int actualQuantity, int reorderLevel, string? notes)
        {
            var item = await _context.ServiceItems.FindAsync(serviceItemId);
            if (item == null) return RedirectToAction(nameof(Index));

            if (actualQuantity < 0)
            {
                TempData["ErrorMessage"] = "Số lượng tồn thực tế kiểm kê không được âm.";
                return RedirectToAction(nameof(Index));
            }
            var inv = await _context.Inventories.FirstOrDefaultAsync(i => i.ServiceItemId == serviceItemId);
            int oldQty = inv?.StockQuantity ?? 0;
            int safeActual = actualQuantity;
            int safeReorder = Math.Max(1, reorderLevel);
            int diff = safeActual - oldQty;
            string diffTag = diff == 0 ? "Khớp sổ sách (0)" : diff > 0 ? $"Thừa +{diff} {item.Unit}" : $"Thiếu {diff} {item.Unit}";

            if (inv == null)
            {
                _context.Inventories.Add(new Inventory
                {
                    ServiceItemId = serviceItemId,
                    StockQuantity = safeActual,
                    ReorderLevel = safeReorder
                });
            }
            else
            {
                inv.StockQuantity = safeActual;
                inv.ReorderLevel = safeReorder;
            }

            int userId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : 1;
            string auditNote = string.IsNullOrWhiteSpace(notes)
                ? $"Kiểm kê '{item.Name}': Sổ sách {oldQty} -> Thực tế {safeActual} {item.Unit} ({diffTag})"
                : $"Kiểm kê '{item.Name}': {oldQty} -> {safeActual} {item.Unit} ({diffTag}) • Ghi chú: {notes.Trim()}";

            _context.InventoryAudits.Add(new InventoryAudit
            {
                UserId = userId,
                Code = $"KK_{DateTime.Now:yyMMddHHmmss}",
                AuditDate = DateTime.Now,
                Notes = ValidationUtility.Truncate(auditNote, 255)
            });

            await _context.SaveChangesAsync();
            TempData["SuccessMessage"] = $"Đã lưu kiểm kê '{item.Name}': Sổ sách {oldQty} → Thực tế {safeActual} {item.Unit} ({diffTag} • Định mức {safeReorder}).";
            return RedirectToAction(nameof(Index));
        }

        // POST: /Inventory/DisposeStock — Phiếu xuất hủy / Hàng hỏng hết hạn (trừ kho không tính doanh thu)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DisposeStock(int serviceItemId, int quantity, string reason, bool createLossVoucher = false)
        {
            if (quantity <= 0 || string.IsNullOrWhiteSpace(reason))
            {
                TempData["ErrorMessage"] = "Vui lòng nhập số lượng hủy > 0 và ghi rõ lý do xuất hủy.";
                return RedirectToAction(nameof(Index));
            }

            var item = await _context.ServiceItems.FindAsync(serviceItemId);
            var inv = await _context.Inventories.FirstOrDefaultAsync(i => i.ServiceItemId == serviceItemId);
            if (item == null || inv == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy mặt hàng trong kho.";
                return RedirectToAction(nameof(Index));
            }
            if (inv.StockQuantity < quantity)
            {
                TempData["ErrorMessage"] = $"Không đủ tồn kho để xuất hủy '{item.Name}' (Sổ sách còn {inv.StockQuantity} {item.Unit}).";
                return RedirectToAction(nameof(Index));
            }

            var allItems = await _context.ServiceItems.AsNoTracking().ToListAsync();
            var receiptDetails = await _context.GoodsReceiptDetails.AsNoTracking().ToListAsync();
            var costDict = await InventoryUtility.GetCostDictionaryAsync(_context, allItems, receiptDetails);
            decimal unitCost = costDict.GetValueOrDefault(item.Id, Math.Round(item.UnitPrice * 0.58m, 0));
            decimal lossAmount = Math.Round(quantity * unitCost, 0);

            int oldQty = inv.StockQuantity;
            inv.StockQuantity -= quantity;

            int userId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : 1;
            var now = DateTime.Now;
            string disposeCode = $"XH_{now:yyMMddHHmmss}";
            string cleanReason = reason.Trim();

            string? lossVoucherCode = null;
            if (createLossVoucher && lossAmount > 0m)
            {
                const string lossExpName = "Chi phí xuất hủy / Hao hụt kho";
                var expType = await _context.ExpenseTypes.FirstOrDefaultAsync(e =>
                    e.Name == lossExpName || e.Name.Contains("xuất hủy") || e.Name.Contains("hao hụt"));
                if (expType == null)
                {
                    expType = new ExpenseType
                    {
                        Name = lossExpName,
                        Description = "Giá trị thiệt hại hàng hỏng / hết hạn xuất hủy từ kho"
                    };
                    _context.ExpenseTypes.Add(expType);
                    await _context.SaveChangesAsync();
                }

                lossVoucherCode = ValidationUtility.Truncate($"PC-XH-{now:ddHHmmss}", 20);
                _context.PaymentVouchers.Add(new PaymentVoucher
                {
                    ExpenseTypeId = expType.Id,
                    UserId = userId,
                    Code = lossVoucherCode,
                    Amount = lossAmount,
                    CreatedAt = now,
                    ExpensePurpose = ValidationUtility.Truncate($"Xuất hủy kho -{quantity} {item.Unit} '{item.Name}'", 255),
                    Notes = ValidationUtility.Truncate($"Lý do: {cleanReason} (Giá vốn MAC ~{unitCost:N0}đ)", 255)
                });
            }

            _context.InventoryAudits.Add(new InventoryAudit
            {
                UserId = userId,
                Code = ValidationUtility.Truncate(disposeCode, 20),
                AuditDate = now,
                Notes = ValidationUtility.Truncate($"XUẤT HỦY: -{quantity} {item.Unit} '{item.Name}' (Tồn {oldQty} -> {inv.StockQuantity} • Thiệt hại ~{lossAmount:N0}đ). Lý do: {cleanReason}", 255)
            });

            _context.ActivityLogs.Add(new ActivityLog
            {
                UserId = userId,
                Action = "DISPOSE_STOCK",
                TableName = "Inventories",
                RecordId = inv.Id,
                Description = ValidationUtility.Truncate($"Xuất hủy -{quantity} {item.Unit} '{item.Name}' (~{lossAmount:N0}đ): {cleanReason}", 250),
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1",
                CreatedAt = now
            });

            await _context.SaveChangesAsync();
            TempData["SuccessMessage"] = $"Đã xuất hủy -{quantity} {item.Unit} '{item.Name}' (không tính doanh thu • tồn mới: {inv.StockQuantity} {item.Unit}).{(lossVoucherCode != null ? $" Đã lập Phiếu chi hao hụt {lossVoucherCode} ({lossAmount:N0}đ)." : "")}";
            return RedirectToAction(nameof(Index));
        }

        // CRUD Nhà Cung Cấp (Suppliers)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateSupplier(string name, string phoneNumber, string? address)
        {
            var cleanPhone = Utilities.ValidationUtility.NormalizePhone(phoneNumber);
            if (string.IsNullOrWhiteSpace(name) || !Utilities.ValidationUtility.IsValidPhone(cleanPhone))
            {
                TempData["ErrorMessage"] = "Vui lòng nhập tên nhà cung cấp và số điện thoại hợp lệ.";
                return RedirectToAction(nameof(Index));
            }
            var normSupName = name.Trim().ToLower();
            var existingSups = await _context.Suppliers.AsNoTracking()
                .Select(s => new { s.Name, s.PhoneNumber })
                .ToListAsync();
            if (existingSups.Any(s => (s.Name ?? "").Trim().ToLower() == normSupName))
            {
                TempData["ErrorMessage"] = $"Nhà cung cấp '{name.Trim()}' đã tồn tại.";
                return RedirectToAction(nameof(Index));
            }
            if (existingSups.Any(s => Utilities.ValidationUtility.NormalizePhone(s.PhoneNumber) == cleanPhone))
            {
                TempData["ErrorMessage"] = $"Số điện thoại '{cleanPhone}' đã được đăng ký cho nhà cung cấp khác.";
                return RedirectToAction(nameof(Index));
            }
            _context.Suppliers.Add(new Supplier
            {
                Name = Utilities.ValidationUtility.Truncate(name, 100),
                PhoneNumber = cleanPhone,
                Address = Utilities.ValidationUtility.Truncate(address, 200)
            });
            await _context.SaveChangesAsync();
            TempData["SuccessMessage"] = $"Đã thêm nhà cung cấp '{name.Trim()}'.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteSupplier(int id)
        {
            var sup = await _context.Suppliers.FindAsync(id);
            if (sup != null)
            {
                if (await _context.GoodsReceipts.AnyAsync(g => g.SupplierId == id))
                {
                    TempData["ErrorMessage"] = $"Không thể xóa '{sup.Name}' vì đã có phiếu nhập hàng liên kết!";
                    return RedirectToAction(nameof(Index));
                }
                _context.Suppliers.Remove(sup);
                await _context.SaveChangesAsync();
                TempData["SuccessMessage"] = $"Đã xóa nhà cung cấp '{sup.Name}'.";
            }
            return RedirectToAction(nameof(Index));
        }
    }
}
