using QuanLyQuanBida.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace QuanLyQuanBida.Utilities
{
    /// <summary>
    /// Chuẩn hóa sắp xếp thông minh và định dạng đầy đủ thông tin cho toàn bộ dropdown (select/ViewBag) trong hệ thống.
    /// </summary>
    public static class DropdownSortUtility
    {
        public static bool IsOfficialMember(Customer? c)
            => c != null
               && !CustomerCodeUtility.IsMasterCode(c.Code)
               && !CustomerCodeUtility.IsSystemWalkInCode(c.Code)
               && !CustomerCodeUtility.IsWalkInCode(c.Code);

        public static string NaturalSortKey(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            return Regex.Replace(value.Trim().ToUpperInvariant(), @"\d+", m => m.Value.PadLeft(6, '0'));
        }

        public static List<Customer> SortCustomersSmart(
            IEnumerable<Customer> customers,
            Dictionary<int, MembershipTier> tierById,
            bool includeWalkIns = false)
        {
            return customers
                .Where(c => !CustomerCodeUtility.IsMasterCode(c.Code)
                            && !CustomerCodeUtility.IsSystemWalkInCode(c.Code))
                .Where(c => includeWalkIns || !TournamentUtility.IsWalkInCustomer(c))
                .OrderBy(c => TournamentUtility.IsWalkInCustomer(c) ? 1 : 0)
                .ThenByDescending(c =>
                {
                    if (TournamentUtility.IsWalkInCustomer(c)) return -1;
                    return tierById.TryGetValue(c.MembershipTierId, out var t) ? t.MinPoints : 0;
                })
                .ThenBy(c => TournamentUtility.IsWalkInCustomer(c) ? "ZZZZZZ" : NaturalSortKey(c.Code))
                .ThenByDescending(c => TournamentUtility.IsWalkInCustomer(c) ? 0 : c.AccumulatedPoints)
                .ThenByDescending(c => TournamentUtility.IsWalkInCustomer(c) ? c.CreatedAt : DateTime.MinValue)
                .ThenBy(c => c.FullName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        public static string FormatCustomerOptionLabel(
            Customer c,
            MembershipTier? tier,
            bool includeBalance = false)
        {
            string phone = string.IsNullOrWhiteSpace(c.PhoneNumber) ? "Chưa có SĐT" : c.PhoneNumber.Trim();
            if (TournamentUtility.IsWalkInCustomer(c))
            {
                return $"[{c.Code}] {c.FullName} (Khách vãng lai) • {phone}";
            }

            string tierName = tier?.Name ?? "Hội viên Đồng";
            decimal disc = tier?.DiscountRate ?? 0m;
            string discTag = disc > 0m ? $" (-{disc:0}%)" : "";
            string balTag = includeBalance ? $" • Ví {c.AccountBalance:N0}đ" : "";
            return $"[{c.Code}] {c.FullName} • {tierName}{discTag} • {c.AccumulatedPoints:N0} pts • {phone}{balTag}";
        }

        public static string FormatCustomerSearchAttr(Customer c, MembershipTier? tier)
        {
            string tierName = TournamentUtility.IsWalkInCustomer(c) ? "vang lai" : (tier?.Name ?? "");
            return $"{c.Code} {c.FullName} {c.PhoneNumber} {tierName}".ToLowerInvariant();
        }

        public static int GetTableStatusSortWeight(string? status)
        {
            return (status ?? "").Trim() switch
            {
                "Trống" => 0,
                "Đã đặt trước" => 1,
                "Đang chơi" => 2,
                "Bảo trì" => 3,
                _ => 4
            };
        }

        public static List<BilliardTable> SortTablesSmart(IEnumerable<BilliardTable> tables, bool prioritizeAvailable = true)
        {
            return (prioritizeAvailable
                    ? tables.OrderBy(t => GetTableStatusSortWeight(t.Status)).ThenBy(t => NaturalSortKey(t.Code))
                    : tables.OrderBy(t => t.TableAreaId).ThenBy(t => NaturalSortKey(t.Code)))
                .ThenBy(t => t.Id)
                .ToList();
        }

        public static List<ServiceItem> SortServiceItemsSmart(IEnumerable<ServiceItem> items, Dictionary<int, int> stockById)
        {
            return items
                .OrderBy(i => i.CategoryId)
                .ThenBy(i => (stockById.TryGetValue(i.Id, out int st) && st > 0) ? 0 : 1)
                .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        public static int GetRoleSortWeight(string? roleName)
        {
            return (roleName ?? "").Trim().ToUpperInvariant() switch
            {
                "ADMIN" => 0,
                "MANAGER" => 1,
                "CASHIER" => 2,
                "WAITER" => 3,
                _ => 4
            };
        }
    }
}
