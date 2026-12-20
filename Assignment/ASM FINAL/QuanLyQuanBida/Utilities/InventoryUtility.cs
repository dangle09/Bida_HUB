using Microsoft.EntityFrameworkCore;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace QuanLyQuanBida.Utilities
{
    /// <summary>
    /// Quản lý Giá vốn trung bình di động (MAC - Moving Average Cost) cho từng mặt hàng kho
    /// thông qua bảng AiStates (INVENTORY_MAC_V1), đồng bộ giữa /Inventory và /Dashboard.
    /// </summary>
    public static class InventoryUtility
    {
        public const string InventoryMacStateKey = "INVENTORY_MAC_V1";
        private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

        public static async Task<Dictionary<int, decimal>> GetMacMapAsync(QuanLyQuanBidaContext context)
        {
            var row = await context.AiStates.AsNoTracking()
                .FirstOrDefaultAsync(s => s.AiSessionId == null && s.StateKey == InventoryMacStateKey);
            if (row == null || string.IsNullOrWhiteSpace(row.StateValue))
                return new Dictionary<int, decimal>();

            try
            {
                return JsonSerializer.Deserialize<Dictionary<int, decimal>>(row.StateValue, JsonOpts)
                    ?? new Dictionary<int, decimal>();
            }
            catch
            {
                return new Dictionary<int, decimal>();
            }
        }

        public static async Task SaveMacMapAsync(QuanLyQuanBidaContext context, Dictionary<int, decimal> macMap)
        {
            using var _ = await StateLockUtility.AcquireAsync(InventoryMacStateKey);
            var row = await context.AiStates
                .FirstOrDefaultAsync(s => s.AiSessionId == null && s.StateKey == InventoryMacStateKey);
            string json = JsonSerializer.Serialize(macMap, JsonOpts);
            if (row == null)
            {
                context.AiStates.Add(new AiState
                {
                    AiSessionId = null,
                    StateKey = InventoryMacStateKey,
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
        /// Tính đơn giá vốn bình quân gia quyền cho toàn bộ ServiceItems.
        /// Ưu tiên giá MAC đã lưu; nếu chưa có thì tính bình quân gia quyền từ GoodsReceiptDetails,
        /// cuối cùng fallback 58% giá bán.
        /// </summary>
        public static async Task<Dictionary<int, decimal>> GetCostDictionaryAsync(
            QuanLyQuanBidaContext context,
            IEnumerable<ServiceItem> items,
            IEnumerable<GoodsReceiptDetail> receiptDetails)
        {
            var savedMac = await GetMacMapAsync(context);
            var weightedReceiptMap = receiptDetails
                .Where(d => d.Quantity > 0)
                .GroupBy(d => d.ServiceItemId)
                .ToDictionary(g => g.Key, g =>
                {
                    decimal totalQty = g.Sum(x => (decimal)x.Quantity);
                    decimal totalCost = g.Sum(x => x.Quantity * x.ImportPrice);
                    return totalQty > 0m ? Math.Round(totalCost / totalQty, 0) : g.Average(x => x.ImportPrice);
                });

            var result = new Dictionary<int, decimal>();
            foreach (var item in items)
            {
                if (savedMac.TryGetValue(item.Id, out var mac) && mac >= 0m)
                {
                    result[item.Id] = mac;
                }
                else if (weightedReceiptMap.TryGetValue(item.Id, out var wCost))
                {
                    result[item.Id] = wCost;
                }
                else
                {
                    result[item.Id] = Math.Round(item.UnitPrice * 0.58m, 0);
                }
            }
            return result;
        }

        public static decimal ComputeNextMac(int oldStockQty, decimal oldMac, int addedQty, decimal importPrice)
        {
            int safeOld = Math.Max(0, oldStockQty);
            if (addedQty <= 0) return oldMac;
            int totalQty = safeOld + addedQty;
            return Math.Round(((safeOld * oldMac) + (addedQty * importPrice)) / totalQty, 0);
        }
    }
}
