using NUnit.Framework;
using NUnit.Framework.Interfaces;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using QuanLyQuanBida.Tests.Config;

namespace QuanLyQuanBida.Tests.Tests;

public abstract class BaseTest
{
    protected IWebDriver Driver = null!;
    protected TestSettings Settings = null!;

    [SetUp]
    public void BaseSetUp()
    {
        Settings = TestSettings.Load();

        if (!Settings.Browser.Equals("Chrome", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException($"Browser '{Settings.Browser}' chưa được hỗ trợ.");
        }

        var options = new ChromeOptions();
        options.PageLoadStrategy = PageLoadStrategy.Eager;
        if (Settings.Headless)
        {
            options.AddArgument("--headless=new");
        }

        options.AddArgument($"--window-size={Settings.WindowSize}");
        options.AddArgument("--incognito");
        options.AddArgument("--disable-features=PasswordLeakDetection");
        options.AddUserProfilePreference("credentials_enable_service", false);
        options.AddUserProfilePreference("profile.password_manager_enabled", false);
        options.AddUserProfilePreference("profile.password_manager_leak_detection", false);
        options.AddArgument("--no-sandbox");
        options.AddArgument("--disable-dev-shm-usage");

        Driver = new ChromeDriver(options);
        Driver.Manage().Timeouts().PageLoad = TimeSpan.FromSeconds(Math.Max(Settings.TimeoutSeconds, 45));
        TestContext.Progress.WriteLine($"[START] {TestContext.CurrentContext.Test.Name} | BaseUrl={Settings.BaseUrl} | Headless={Settings.Headless}");
    }

    [TearDown]
    public void BaseTearDown()
    {
        var outcome = TestContext.CurrentContext.Result.Outcome.Status;
        TestContext.Progress.WriteLine($"[END]   {TestContext.CurrentContext.Test.Name} | Status={outcome}");

        try
        {
            if (outcome == TestStatus.Failed && Driver is ITakesScreenshot ts)
            {
                var dir = ResolveScreenshotsDirectory();
                Directory.CreateDirectory(dir);
                var safeName = string.Concat(TestContext.CurrentContext.Test.Name.Split(Path.GetInvalidFileNameChars()));
                var filePath = Path.Combine(dir, $"FAIL_{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                ts.GetScreenshot().SaveAsFile(filePath);
                TestContext.AddTestAttachment(filePath);
                TestContext.Progress.WriteLine($"[SCREENSHOT] {filePath}");
            }
        }
        catch (Exception ex)
        {
            TestContext.Progress.WriteLine($"[WARN] Screenshot failed: {ex.Message}");
        }
        finally
        {
            Driver?.Quit();
            Driver?.Dispose();
        }
    }

    private static string ResolveScreenshotsDirectory()
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "QuanLyQuanBida.Tests.csproj")))
            {
                return Path.Combine(dir.FullName, "screenshots");
            }
            dir = dir.Parent;
        }
        return Path.Combine(TestContext.CurrentContext.WorkDirectory, "screenshots");
    }
}
