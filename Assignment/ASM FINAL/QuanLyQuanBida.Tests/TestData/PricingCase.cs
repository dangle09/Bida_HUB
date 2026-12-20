using System.Text.Json;
using NUnit.Framework;

namespace QuanLyQuanBida.Tests.TestData;

public class PricingCase
{
    public string CaseName { get; set; } = string.Empty;
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public int RoundingBlockMinutes { get; set; } = 1;
    public decimal SurchargePercent { get; set; } = 0m;
    public decimal FallbackRate { get; set; } = 59000m;
    public bool UseSlots { get; set; } = true;
    public decimal ExpectedFee { get; set; }

    public static IEnumerable<TestCaseData> LoadCases()
    {
        var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "TestData", "pricing_cases.json");
        var json = File.ReadAllText(path);
        var cases = JsonSerializer.Deserialize<List<PricingCase>>(json) ?? new();

        foreach (var c in cases)
        {
            yield return new TestCaseData(c).SetName($"TableFee_{c.CaseName}");
        }
    }
}
