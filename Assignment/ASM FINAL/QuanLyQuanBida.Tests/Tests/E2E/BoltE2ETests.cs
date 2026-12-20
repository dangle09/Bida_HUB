using NUnit.Framework;
using QuanLyQuanBida.Tests.Pages;

namespace QuanLyQuanBida.Tests.Tests.E2E;

[TestFixture]
[Category("E2E")]
[Parallelizable(ParallelScope.Fixtures)]
public class BoltE2ETests : BaseTest
{
    [Test]
    public void PublicHome_ShouldLoadWithZaloAndHiddenAdminDot()
    {
        var home = new HomePage(Driver, Settings.TimeoutSeconds);
        home.Open(Settings.BaseUrl);

        Assert.Multiple(() =>
        {
            Assert.That(home.GetTitle(), Does.Contain("BOLT").IgnoreCase);
            Assert.That(home.GetFloatingZaloHref(), Is.EqualTo("https://zalo.me/0347987360"));
            Assert.That(home.GetHiddenStaffDotHref(), Does.Contain("/Login/Login").IgnoreCase);
        });
    }

    [Test]
    public void PublicHome_VipLookup_ShouldReturnRealMemberInfo()
    {
        var home = new HomePage(Driver, Settings.TimeoutSeconds);
        home.Open(Settings.BaseUrl);

        var result = home.LookupVipMember(Settings.VipLookupPhone);
        Assert.That(result, Does.Contain("Đào Ngọc Giang").Or.Contain("VIP").Or.Contain("Điểm"));
    }

    [TestCase("/Dashboard")]
    [TestCase("/Pos")]
    [TestCase("/Tables")]
    [TestCase("/Categories")]
    [TestCase("/Menu")]
    [TestCase("/Inventory")]
    [TestCase("/Invoices")]
    [TestCase("/Customers")]
    [TestCase("/Tournaments")]
    [TestCase("/Reports")]
    [TestCase("/Staff")]
    [TestCase("/Settings")]
    [TestCase("/AiAssistant")]
    [TestCase("/MySchedule")]
    public void AuthGuard_AnonymousUser_ShouldRedirectToLogin(string route)
    {
        Driver.Navigate().GoToUrl(Settings.BaseUrl.TrimEnd('/') + route);
        Assert.That(Driver.Url, Does.Contain("/Login/Login").IgnoreCase,
            $"Route '{route}' did not redirect anonymous user to /Login/Login.");
    }

    [Test]
    public void Login_InvalidPassword_ShouldShowErrorAndNoQuickButtons()
    {
        var login = new LoginPage(Driver, Settings.TimeoutSeconds);
        login.Open(Settings.BaseUrl);

        Assert.That(login.CountQuickAccessButtons(), Is.EqualTo(0), "Quick access buttons should stay removed in ASM FINAL.");

        login.Login(Settings.AdminUsername, "wrong_pass_999");
        Assert.Multiple(() =>
        {
            Assert.That(Driver.Url, Does.Contain("/Login/Login").IgnoreCase);
            Assert.That(login.GetErrorMessage(), Is.Not.Empty);
        });
    }

    [Test]
    public void Admin_AllMainPages_ShouldLoadWithoutServerError()
    {
        var login = new LoginPage(Driver, Settings.TimeoutSeconds);
        login.Open(Settings.BaseUrl);
        login.Login(Settings.AdminUsername, Settings.AdminPassword);
        login.WaitUntilLeftLoginPage();

        var routes = new[]
        {
            "/Dashboard", "/Pos", "/Tables", "/Categories", "/Menu",
            "/Inventory", "/Invoices", "/Customers", "/Tournaments",
            "/Reports", "/Staff", "/Settings", "/AiAssistant", "/MySchedule"
        };

        var errors = new List<string>();
        foreach (var route in routes)
        {
            Driver.Navigate().GoToUrl(Settings.BaseUrl.TrimEnd('/') + route);
            var bodyText = Driver.PageSource;
            if (Driver.Url.Contains("/Login/Login", StringComparison.OrdinalIgnoreCase)
                || Driver.Url.Contains("/Home/AccessDenied", StringComparison.OrdinalIgnoreCase)
                || bodyText.Contains("An unhandled exception occurred", StringComparison.OrdinalIgnoreCase)
                || bodyText.Contains("NullReferenceException", StringComparison.OrdinalIgnoreCase)
                || bodyText.Contains("SqlException", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"{route} -> {Driver.Url}");
            }
            TestContext.Progress.WriteLine($"[ROUTE OK] {route} -> {Driver.Url}");
        }

        Assert.That(errors, Is.Empty, "Failed routes: " + string.Join("; ", errors));
    }

    [Test]
    public void Cashier_ShouldBeDeniedFromAdminOnlyPages()
    {
        var login = new LoginPage(Driver, Settings.TimeoutSeconds);
        login.Open(Settings.BaseUrl);
        login.Login(Settings.CashierUsername, Settings.CashierPassword);
        login.WaitUntilLeftLoginPage();

        foreach (var route in new[] { "/Settings", "/Staff/Create" })
        {
            Driver.Navigate().GoToUrl(Settings.BaseUrl.TrimEnd('/') + route);
            Assert.That(Driver.Url, Does.Contain("/Home/AccessDenied").IgnoreCase,
                $"Cashier should be denied from '{route}' but landed on '{Driver.Url}'.");
        }
    }

    [Test]
    public void Waiter_ShouldBeDeniedFromCashierAndAdminPages()
    {
        var login = new LoginPage(Driver, Settings.TimeoutSeconds);
        login.Open(Settings.BaseUrl);
        login.Login(Settings.WaiterUsername, Settings.WaiterPassword);
        login.WaitUntilLeftLoginPage();

        foreach (var route in new[] { "/Dashboard", "/Invoices", "/Customers", "/Settings" })
        {
            Driver.Navigate().GoToUrl(Settings.BaseUrl.TrimEnd('/') + route);
            Assert.That(Driver.Url, Does.Contain("/Home/AccessDenied").IgnoreCase,
                $"Waiter should be denied from '{route}' but landed on '{Driver.Url}'.");
        }
    }
}
