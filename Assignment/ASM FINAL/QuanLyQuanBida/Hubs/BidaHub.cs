using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using System.Threading.Tasks;

namespace QuanLyQuanBida.Hubs
{
    /// <summary>
    /// SignalR Hub đồng bộ trạng thái Bàn POS, Đặt bàn Online, Giải đấu Live &amp; Thông báo thời gian thực (Y4 - Công nghệ mới).
    /// </summary>
    public class BidaHub : Hub
    {
        [Authorize(Policy = "ManagementAccess")]
        public async Task BroadcastEvent(string eventType, string title, string message, string? targetUrl = null)
        {
            await Clients.All.SendAsync("ReceiveBidaEvent", new
            {
                eventType,
                title,
                message,
                targetUrl
            });
        }
    }
}
