using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Models;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

// ===================================================================================
// CONTROLLER CỦA WEB QUẢN LÝ (TAB 1: QUẢN LÝ DANH MỤC HÀNG HÓA & DỊCH VỤ)
// - Route chính: http://localhost:PORT/Categories hoặc /Categories/Index
// - Quản lý các View trong thư mục: Views/Categories/ (Index, Create, Edit, Details, Delete)
// - Sử dụng khung giao diện chung: Views/Shared/_AdminLayout.cshtml
// - Phân quyền:
//     + ManagementAccess (Admin, Manager, Cashier): Được xem Index, Details
//     + AdminOrManager (Admin, Manager): Được Thêm (Create), Sửa (Edit), Xóa (Delete)
// ===================================================================================
namespace QuanLyQuanBida.Controllers
{
    /// <summary>
    /// Controller Quản lý Danh mục Đồ uống & Dịch vụ (Chuẩn kiến trúc ASP.NET Core MVC + Entity Framework Core)
    /// </summary>
    public class CategoriesController : Controller
    {
        private readonly QuanLyQuanBidaContext _context;
        private readonly IWebHostEnvironment _env;

        public CategoriesController(QuanLyQuanBidaContext context, IWebHostEnvironment env)
        {
            _context = context;
            _env = env;
        }

        // =========================================================================
        // 1. GET: /Categories/Index (Admin & Manager)
        // =========================================================================
        [Authorize(Policy = "AdminOrManager")]
        public async Task<IActionResult> Index()
        {
            ViewData["Title"] = "Quản lý danh mục đồ uống & dịch vụ";
            var categories = await _context.Categories.AsNoTracking().ToListAsync();

            // Đếm số lượng sản phẩm/dịch vụ thuộc từng danh mục
            var counts = await _context.ServiceItems
                .GroupBy(s => s.CategoryId)
                .Select(g => new { CategoryId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.CategoryId, x => x.Count);

            ViewBag.ItemCounts = counts;
            return View(categories);
        }

        // =========================================================================
        // 2. GET: /Categories/Details/5 (Admin & Manager)
        // =========================================================================
        [Authorize(Policy = "AdminOrManager")]
        public async Task<IActionResult> Details(int? id)
        {
            if (id == null)
            {
                return NotFound();
            }

            var category = await _context.Categories.FirstOrDefaultAsync(m => m.Id == id);
            if (category == null)
            {
                return NotFound();
            }

            // Danh sách các món ăn / đồ uống / dụng cụ thuộc danh mục (khớp 100% web vãng lai)
            var items = await _context.ServiceItems.AsNoTracking()
                .Where(s => s.CategoryId == id)
                .OrderBy(s => s.UnitPrice)
                .ToListAsync();

            var itemIds = items.Select(i => i.Id).ToList();
            var stockDict = await _context.Inventories.AsNoTracking()
                .Where(inv => itemIds.Contains(inv.ServiceItemId))
                .GroupBy(inv => inv.ServiceItemId)
                .ToDictionaryAsync(g => g.Key, g => g.Sum(x => x.StockQuantity));

            ViewBag.Items = items;
            ViewBag.StockDict = stockDict;
            ViewBag.TotalStock = stockDict.Values.Sum();
            ViewBag.ActiveCount = items.Count(x => x.IsActive);
            return View(category);
        }

        // =========================================================================
        // 3. GET: /Categories/Create (Policy: AdminOrManager - Cả Admin và Manager)
        // =========================================================================
        [Authorize(Policy = "AdminOrManager")]
        public IActionResult Create()
        {
            ViewData["Title"] = "Thêm mới danh mục";
            return View();
        }

        // POST: /Categories/Create
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Policy = "AdminOrManager")]
        public async Task<IActionResult> Create([Bind("Code,Name,Image")] Category category, IFormFile? ImageFile)
        {
            if (string.IsNullOrWhiteSpace(category.Code))
            {
                ModelState.AddModelError("Code", "Mã danh mục không được để trống.");
            }
            if (string.IsNullOrWhiteSpace(category.Name))
            {
                ModelState.AddModelError("Name", "Tên danh mục không được để trống.");
            }
            if (!string.IsNullOrWhiteSpace(category.Code))
            {
                var normCode = category.Code.Trim().ToUpper();
                if (await _context.Categories.AnyAsync(c => c.Code.ToUpper() == normCode))
                {
                    ModelState.AddModelError("Code", $"Mã danh mục '{normCode}' đã tồn tại.");
                }
            }
            if (!string.IsNullOrWhiteSpace(category.Name))
            {
                var normName = category.Name.Trim().ToLower();
                if (await _context.Categories.AnyAsync(c => c.Name.ToLower() == normName))
                {
                    ModelState.AddModelError("Name", $"Tên danh mục '{category.Name.Trim()}' đã tồn tại.");
                }
            }

            if (ModelState.IsValid)
            {
                // Xử lý upload ảnh đại diện sản phẩm / danh mục
                if (ImageFile != null && ImageFile.Length > 0)
                {
                    var uploadRes = await Utilities.BidaPricingUtility.SaveUploadedImageAsync(ImageFile, _env.WebRootPath, "images/categories", "cat", maxSizeMb: 5);
                    if (!uploadRes.Ok)
                    {
                        ModelState.AddModelError("Image", uploadRes.ErrorMessage);
                        return View(category);
                    }
                    category.Image = uploadRes.RelativePath;
                }

                category.Code = category.Code.Trim().ToUpper();
                category.Name = category.Name.Trim();

                _context.Add(category);
                await _context.SaveChangesAsync();

                TempData["SuccessMessage"] = $"Đã thêm thành công danh mục: {category.Name} ({category.Code})";
                return RedirectToAction(nameof(Index));
            }

            return View(category);
        }

        // =========================================================================
        // 4. GET: /Categories/Edit/5 (Policy: AdminOrManager - Cả Admin và Manager)
        // =========================================================================
        [Authorize(Policy = "AdminOrManager")]
        public async Task<IActionResult> Edit(int? id)
        {
            if (id == null)
            {
                return NotFound();
            }

            var category = await _context.Categories.FindAsync(id);
            if (category == null)
            {
                return NotFound();
            }

            ViewData["Title"] = "Chỉnh sửa danh mục";
            return View(category);
        }

        // POST: /Categories/Edit/5
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Policy = "AdminOrManager")]
        public async Task<IActionResult> Edit(int id, [Bind("Id,Code,Name,Image")] Category category, IFormFile? ImageFile, string? ExistingImage)
        {
            if (id != category.Id)
            {
                return NotFound();
            }

            if (string.IsNullOrWhiteSpace(category.Code))
            {
                ModelState.AddModelError("Code", "Mã danh mục không được để trống.");
            }
            if (string.IsNullOrWhiteSpace(category.Name))
            {
                ModelState.AddModelError("Name", "Tên danh mục không được để trống.");
            }
            if (!string.IsNullOrWhiteSpace(category.Code))
            {
                var normCode = category.Code.Trim().ToUpper();
                if (await _context.Categories.AnyAsync(c => c.Id != id && c.Code.ToUpper() == normCode))
                {
                    ModelState.AddModelError("Code", $"Mã danh mục '{normCode}' đã thuộc về danh mục khác.");
                }
            }
            if (!string.IsNullOrWhiteSpace(category.Name))
            {
                var normName = category.Name.Trim().ToLower();
                if (await _context.Categories.AnyAsync(c => c.Id != id && c.Name.ToLower() == normName))
                {
                    ModelState.AddModelError("Name", $"Tên danh mục '{category.Name.Trim()}' đã tồn tại.");
                }
            }

            if (ModelState.IsValid)
            {
                try
                {
                    // Xử lý cập nhật ảnh mới hoặc giữ ảnh cũ
                    if (ImageFile != null && ImageFile.Length > 0)
                    {
                        var uploadRes = await Utilities.BidaPricingUtility.SaveUploadedImageAsync(ImageFile, _env.WebRootPath, "images/categories", "cat", maxSizeMb: 5);
                        if (!uploadRes.Ok)
                        {
                            ModelState.AddModelError("Image", uploadRes.ErrorMessage);
                            return View(category);
                        }
                        category.Image = uploadRes.RelativePath;
                    }
                    else if (string.IsNullOrWhiteSpace(category.Image) && !string.IsNullOrWhiteSpace(ExistingImage))
                    {
                        category.Image = ExistingImage;
                    }

                    category.Code = category.Code.Trim().ToUpper();
                    category.Name = category.Name.Trim();

                    _context.Update(category);
                    await _context.SaveChangesAsync();

                    TempData["SuccessMessage"] = $"Đã cập nhật danh mục: {category.Name} ({category.Code})";
                    return RedirectToAction(nameof(Index));
                }
                catch (DbUpdateConcurrencyException)
                {
                    if (!await CategoryExists(category.Id))
                    {
                        return NotFound();
                    }
                    else
                    {
                        throw;
                    }
                }
            }

            return View(category);
        }

        // =========================================================================
        // 5. GET: /Categories/Delete/5 (Policy: AdminOrManager - Cả Admin và Manager)
        // =========================================================================
        [Authorize(Policy = "AdminOrManager")]
        public async Task<IActionResult> Delete(int? id)
        {
            if (id == null)
            {
                return NotFound();
            }

            var category = await _context.Categories.FirstOrDefaultAsync(m => m.Id == id);
            if (category == null)
            {
                return NotFound();
            }

            var itemCount = await _context.ServiceItems.CountAsync(s => s.CategoryId == id);
            ViewBag.ItemCount = itemCount;

            ViewData["Title"] = "Xác nhận xóa danh mục";
            return View(category);
        }

        // POST: /Categories/Delete/5
        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        [Authorize(Policy = "AdminOrManager")]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            var category = await _context.Categories.FindAsync(id);
            if (category != null)
            {
                // Xóa tuần tự các bản ghi liên kết khóa ngoại qua EF Core DbContext (chuẩn MVC thuần)
                var itemIds = await _context.ServiceItems
                    .Where(s => s.CategoryId == id)
                    .Select(s => s.Id)
                    .ToListAsync();

                if (itemIds.Any())
                {
                    bool hasHistory = await _context.InvoiceDetails.AnyAsync(d => itemIds.Contains(d.ServiceItemId))
                        || await _context.GoodsReceiptDetails.AnyAsync(r => itemIds.Contains(r.ServiceItemId));
                    if (hasHistory)
                    {
                        TempData["ErrorMessage"] = $"Không thể xóa danh mục '{category.Name}' vì các món bên trong đã phát sinh hóa đơn hoặc phiếu nhập (bảo toàn lịch sử doanh thu). Vui lòng chuyển các món sang Tạm ngưng bán.";
                        return RedirectToAction(nameof(Index));
                    }

                    var inventories = await _context.Inventories
                        .Where(i => itemIds.Contains(i.ServiceItemId))
                        .ToListAsync();
                    if (inventories.Any()) _context.Inventories.RemoveRange(inventories);

                    var items = await _context.ServiceItems
                        .Where(s => s.CategoryId == id)
                        .ToListAsync();
                    _context.ServiceItems.RemoveRange(items);
                }

                _context.Categories.Remove(category);
                await _context.SaveChangesAsync();

                TempData["SuccessMessage"] = itemIds.Any()
                    ? $"Đã xóa thành công danh mục '{category.Name}' cùng {itemIds.Count} món/dụng cụ liên kết."
                    : $"Đã xóa thành công danh mục '{category.Name}'.";
            }

            return RedirectToAction(nameof(Index));
        }

        private async Task<bool> CategoryExists(int id)
        {
            return await _context.Categories.AnyAsync(e => e.Id == id);
        }
    }
}