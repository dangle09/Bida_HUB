using Microsoft.Extensions.Configuration;
using NUnit.Framework;

namespace QuanLyQuanBida.Tests.Config;

public class TestSettings
{
    public string BaseUrl { get; set; } = "http://localhost:5080/";
    public string Browser { get; set; } = "Chrome";
    public bool Headless { get; set; } = true;
    public int TimeoutSeconds { get; set; } = 10;
    public string WindowSize { get; set; } = "1920,1080";
    public string AdminUsername { get; set; } = string.Empty;
    public string AdminPassword { get; set; } = string.Empty;
    public string CashierUsername { get; set; } = string.Empty;
    public string CashierPassword { get; set; } = string.Empty;
    public string WaiterUsername { get; set; } = string.Empty;
    public string WaiterPassword { get; set; } = string.Empty;
    public string VipLookupPhone { get; set; } = "0347987360";

    public static TestSettings Load()
    {
        var config = new ConfigurationBuilder()
            .SetBasePath(TestContext.CurrentContext.TestDirectory)
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
            .Build();

        var settings = new TestSettings();
        config.Bind(settings);

        var envBaseUrl = Environment.GetEnvironmentVariable("BASE_URL");
        if (!string.IsNullOrWhiteSpace(envBaseUrl))
        {
            settings.BaseUrl = envBaseUrl.Trim();
        }

        var envHeadless = Environment.GetEnvironmentVariable("HEADLESS");
        if (bool.TryParse(envHeadless, out var isHeadless))
        {
            settings.Headless = isHeadless;
        }

        return settings;
    }
}
