using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using QuanLyQuanBida.Data;
using QuanLyQuanBida.Utilities;

// BOLT BILLIARDS MANAGEMENT SYSTEM - FPT POLYTECHNIC TÂY NGUYÊN (NET108)

var builder = WebApplication.CreateBuilder(args);

// Cấu hình kết nối SQL Server và DbContext chuẩn kiến trúc ASP.NET Core MVC + Entity Framework Core
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
builder.Services.AddDbContext<QuanLyQuanBidaContext>(options =>
    options.UseSqlServer(connectionString));

// Đăng ký dịch vụ MVC (Controllers with Views), MemoryCache (OTP 5 phút), SignalR & HttpClient cho Gemini AI RAG
builder.Services.AddControllersWithViews();
builder.Services.AddMemoryCache();
builder.Services.AddSignalR();
builder.Services.AddHttpClient();

// =========================================================================
// PHẦN I: PHÂN QUYỀN VÀ ĐĂNG NHẬP (BÀI 1 - 4 ĐIỂM)
// =========================================================================

// 1. Xác thực dựa trên Cookie Authentication
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Login/Login";
        options.AccessDeniedPath = "/Home/AccessDenied";
        // Xác định thời gian tồn tại của cookie là 24 giờ
        options.ExpireTimeSpan = TimeSpan.FromHours(24);
        options.SlidingExpiration = true;
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.Events = new CookieAuthenticationEvents
        {
            OnValidatePrincipal = async context =>
            {
                var idClaim = context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                if (!int.TryParse(idClaim, out int uid) || uid <= 0)
                {
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    return;
                }

                var db = context.HttpContext.RequestServices.GetRequiredService<QuanLyQuanBidaContext>();
                var userState = await db.Users.AsNoTracking()
                    .Where(u => u.Id == uid)
                    .Select(u => new { u.IsActive, u.PasswordHash })
                    .FirstOrDefaultAsync();

                if (userState == null || !userState.IsActive)
                {
                    context.HttpContext.Items["AccountLockedForceOut"] = true;
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    return;
                }

                var cookieStamp = context.Principal?.FindFirst(PasswordSecurityUtility.PasswordStampClaimType)?.Value;
                var currentStamp = PasswordSecurityUtility.ComputePasswordStamp(userState.PasswordHash);
                if (string.IsNullOrEmpty(cookieStamp) ||
                    !PasswordSecurityUtility.FixedTimeEqualsText(cookieStamp, currentStamp))
                {
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                }
            },
            OnRedirectToLogin = context =>
            {
                string redirectUri = context.RedirectUri;
                if (context.HttpContext.Items.ContainsKey("AccountLockedForceOut"))
                {
                    string sep = redirectUri.Contains('?') ? "&" : "?";
                    redirectUri = $"{redirectUri}{sep}locked=1";
                }
                context.Response.Redirect(redirectUri);
                return Task.CompletedTask;
            }
        };
    });

// 2. Phân quyền: Cấu hình các Policy vai trò theo yêu cầu phân quyền Admin / Manager / Cashier
builder.Services.AddAuthorization(options =>
{
    // Policy cho phép truy cập khu vực Vận hành tối thiểu (POS & Thực đơn: Admin, Manager, Cashier, Waiter)
    options.AddPolicy("ManagementAccess", policy =>
        policy.RequireRole("Admin", "Manager", "Cashier", "Waiter"));

    // Policy từ Thu ngân trở lên (Admin, Manager, Cashier — chặn Waiter khỏi Hóa đơn, Khách hàng, Danh mục, Trang chủ)
    options.AddPolicy("CashierOrAbove", policy =>
        policy.RequireRole("Admin", "Manager", "Cashier"));

    // Tương thích ngược với policy cũ
    options.AddPolicy("EmployeeOrManager", policy =>
        policy.RequireRole("Admin", "Manager", "Cashier", "Waiter"));

    // Policy cho phép Thêm, Sửa, Xóa danh mục (Admin và Manager đều làm được)
    options.AddPolicy("AdminOrManager", policy =>
        policy.RequireRole("Admin", "Manager"));

    // Tương thích ngược với policy cũ
    options.AddPolicy("ManagerOnly", policy =>
        policy.RequireRole("Admin", "Manager"));

    // Policy chỉ dành riêng cho Quản trị viên cấp cao (Admin / Chủ quán): Nhân sự & Cài đặt hệ thống
    options.AddPolicy("AdminOnly", policy =>
        policy.RequireRole("Admin"));

    // Các Policy động đọc trực tiếp từ Ma trận Quyền (Roles & RolePermissions trong SQL Server)
    options.AddPolicy("Perm_VIEW_REPORTS", policy =>
        policy.AddRequirements(new PermissionRequirement(PermissionUtility.ViewReports)));
    options.AddPolicy("Perm_POS_SALES", policy =>
        policy.AddRequirements(new PermissionRequirement(PermissionUtility.PosSales)));
    options.AddPolicy("Perm_POS_CASHIER", policy =>
        policy.AddRequirements(new PermissionRequirement(PermissionUtility.PosCashier)));
    options.AddPolicy("Perm_CANCEL_INVOICE", policy =>
        policy.AddRequirements(new PermissionRequirement(PermissionUtility.CancelInvoice)));
    options.AddPolicy("Perm_STOCK_IMPORT", policy =>
        policy.AddRequirements(new PermissionRequirement(PermissionUtility.StockImport)));
    options.AddPolicy("Perm_HR_MANAGEMENT", policy =>
        policy.AddRequirements(new PermissionRequirement(PermissionUtility.HrManagement)));
    options.AddPolicy("Perm_AI_MANAGE_SESSIONS", policy =>
        policy.AddRequirements(new PermissionRequirement(PermissionUtility.AiManageSessions)));
});

builder.Services.AddScoped<IAuthorizationHandler, DynamicPermissionHandler>();

var app = builder.Build();

// Tự động khởi tạo cơ sở dữ liệu và nạp dữ liệu mẫu qua EF Core DbContext
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    try
    {
        var context = services.GetRequiredService<QuanLyQuanBidaContext>();
        DbInitializer.Initialize(context);
    }
    catch (Exception ex)
    {
        var logger = services.GetRequiredService<ILogger<Program>>();
        logger.LogError(ex, "Lỗi xảy ra trong quá trình khởi tạo dữ liệu mẫu.");
    }
}

// Cấu hình HTTP request pipeline
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
}

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();

// QUAN TRỌNG: Xác thực (Authentication) phải được gọi trước Phân quyền (Authorization)
app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.MapHub<QuanLyQuanBida.Hubs.BidaHub>("/bidahub");

app.Run();
