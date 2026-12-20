using NUnit.Framework;
using QuanLyQuanBida.Models;
using QuanLyQuanBida.Tests.TestData;
using QuanLyQuanBida.Utilities;

namespace QuanLyQuanBida.Tests.Tests.Unit;

[TestFixture]
[Category("Unit")]
[Parallelizable(ParallelScope.All)]
public class CoreLogicUnitTests
{
    private static List<TimeSlotPrice> BuildStandardSlots() => new()
    {
        new TimeSlotPrice { Id = 1, SlotStartTime = new TimeSpan(8, 0, 0), SlotEndTime = new TimeSpan(17, 0, 0), SlotPrice = 45000m },
        new TimeSlotPrice { Id = 2, SlotStartTime = new TimeSpan(17, 0, 0), SlotEndTime = new TimeSpan(23, 0, 0), SlotPrice = 60000m },
        new TimeSlotPrice { Id = 3, SlotStartTime = new TimeSpan(23, 0, 0), SlotEndTime = new TimeSpan(8, 0, 0), SlotPrice = 70000m }
    };

    [TestCaseSource(typeof(PricingCase), nameof(PricingCase.LoadCases))]
    public void CalculateTableFee_ShouldMatchExpectedFee(PricingCase data)
    {
        var slots = data.UseSlots ? BuildStandardSlots() : new List<TimeSlotPrice>();

        var actual = BidaPricingUtility.CalculateTableFee(
            data.Start,
            data.End,
            slots,
            data.FallbackRate,
            data.RoundingBlockMinutes,
            data.SurchargePercent);

        Assert.That(actual, Is.EqualTo(data.ExpectedFee), $"Case '{data.CaseName}' mismatch.");
    }

    [TestCase(10, 10000, 10, 14000, 12000)]
    [TestCase(0, 10000, 5, 18000, 18000)]
    [TestCase(-3, 10000, 4, 15000, 15000)]
    [TestCase(10, 12000, 0, 20000, 12000)]
    public void ComputeNextMac_ShouldCalculateWeightedAverage(
        int oldQty, decimal oldMac, int addedQty, decimal importPrice, decimal expected)
    {
        var actual = InventoryUtility.ComputeNextMac(oldQty, oldMac, addedQty, importPrice);
        Assert.That(actual, Is.EqualTo(expected));
    }

    [Test]
    public void CalculatePromotionDiscount_ShouldRespectPercentFixedAndCap()
    {
        var promoPercent = new Promotion { DiscountPercent = 10m };
        Assert.That(BidaPricingUtility.CalculatePromotionDiscount(100000m, 50000m, promoPercent), Is.EqualTo(10000m));

        var promoFixedOverflow = new Promotion { DiscountAmount = 500000m };
        Assert.That(BidaPricingUtility.CalculatePromotionDiscount(100000m, 50000m, promoFixedOverflow), Is.EqualTo(150000m));

        Assert.That(BidaPricingUtility.CalculatePromotionDiscount(100000m, 50000m, null), Is.EqualTo(0m));
    }

    [TestCase("+84 347 987 360", "0347987360", true)]
    [TestCase("84912345678", "0912345678", true)]
    [TestCase("123", "123", false)]
    public void ValidationUtility_PhoneNormalizationAndCheck(string raw, string expectedNorm, bool expectedValid)
    {
        Assert.Multiple(() =>
        {
            Assert.That(ValidationUtility.NormalizePhone(raw), Is.EqualTo(expectedNorm));
            Assert.That(ValidationUtility.IsValidPhone(raw), Is.EqualTo(expectedValid));
        });
    }

    [TestCase("Kim Cương", "VIPDIAMOND_")]
    [TestCase("Vàng", "VIPGOLD_")]
    [TestCase("Bạc", "VIPSIL_")]
    [TestCase("Đồng", "VIPBRZ_")]
    public void CustomerCodeUtility_TierPrefixAndNextCode(string tierName, string expectedPrefix)
    {
        var prefix = CustomerCodeUtility.GetTierCodePrefix(tierName);
        var next = CustomerCodeUtility.GenerateNextCodeForTier(new[] { $"{expectedPrefix}01", $"{expectedPrefix}02" }, tierName);

        Assert.Multiple(() =>
        {
            Assert.That(prefix, Is.EqualTo(expectedPrefix));
            Assert.That(next, Is.EqualTo($"{expectedPrefix}03"));
        });
    }

    [Test]
    public void GetRateForMinute_GapBetweenSlots_ShouldUseFallbackRate()
    {
        var slots = new List<TimeSlotPrice>
        {
            new() { Id = 1, SlotStartTime = new TimeSpan(8, 0, 0), SlotEndTime = new TimeSpan(14, 0, 0), SlotPrice = 45000m },
            new() { Id = 2, SlotStartTime = new TimeSpan(18, 0, 0), SlotEndTime = new TimeSpan(23, 0, 0), SlotPrice = 60000m }
        };

        var actual = BidaPricingUtility.GetRateForMinute(15 * 60, slots, 59000m);
        Assert.That(actual, Is.EqualTo(59000m));

        // Đảm bảo 2 khung 08:00-16:00 & 16:00-08:00 nối khít [start, end), không hở 15:59/23:59 và giữ giá tối qua 00:00
        var continuousSlots = new List<TimeSlotPrice>
        {
            new() { Id = 4, SlotStartTime = new TimeSpan(8, 0, 0), SlotEndTime = new TimeSpan(16, 0, 0), SlotPrice = 59000m },
            new() { Id = 5, SlotStartTime = new TimeSpan(16, 0, 0), SlotEndTime = new TimeSpan(8, 0, 0), SlotPrice = 69000m }
        };
        Assert.Multiple(() =>
        {
            Assert.That(BidaPricingUtility.GetRateForMinute(15 * 60 + 59, continuousSlots, 50000m), Is.EqualTo(59000m));
            Assert.That(BidaPricingUtility.GetRateForMinute(16 * 60, continuousSlots, 50000m), Is.EqualTo(69000m));
            Assert.That(BidaPricingUtility.GetRateForMinute(23 * 60 + 59, continuousSlots, 50000m), Is.EqualTo(69000m));
            Assert.That(BidaPricingUtility.GetRateForMinute(0, continuousSlots, 50000m), Is.EqualTo(69000m));
            Assert.That(BidaPricingUtility.GetRateForMinute(7 * 60 + 59, continuousSlots, 50000m), Is.EqualTo(69000m));
            Assert.That(BidaPricingUtility.GetRateForMinute(8 * 60, continuousSlots, 50000m), Is.EqualTo(59000m));
            // 15:30 -> 17:00 = 30p*59k + 60p*69k = 98,500 -> 99,000đ
            Assert.That(BidaPricingUtility.CalculateTableFee(new DateTime(2026, 12, 20, 15, 30, 0), new DateTime(2026, 12, 20, 17, 0, 0), continuousSlots, 50000m), Is.EqualTo(99000m));
            // 23:30 -> 01:00 = 90p*69k = 103,500 -> 104,000đ (không tụt về giá sáng sau 00:00)
            Assert.That(BidaPricingUtility.CalculateTableFee(new DateTime(2026, 12, 20, 23, 30, 0), new DateTime(2026, 12, 21, 1, 0, 0), continuousSlots, 50000m), Is.EqualTo(104000m));
        });
    }

    [TestCase("=1+1", "'=1+1")]
    [TestCase("+SUM(A1)", "'+SUM(A1)")]
    [TestCase("-10", "'-10")]
    [TestCase("@cmd", "'@cmd")]
    [TestCase("Bình thường", "Bình thường")]
    public void CsvEscape_ShouldNeutralizeFormulaInjection(string raw, string expected)
    {
        Assert.That(ValidationUtility.CsvEscape(raw), Is.EqualTo(expected));
    }

    [Test]
    public void BuildVietQrImageUrl_ShouldEscapeBankAndAccount()
    {
        var cfg = new ClubSettingsModel { BankCode = "MB/1", AccountNumber = "0347 987", AccountName = "DAO NGOC GIANG" };
        var url = BidaPricingUtility.BuildVietQrImageUrl(cfg, 50000m, "TEST 1");
        Assert.That(url, Does.Contain("MB%2F1-0347%20987-compact2.png"));
    }

    [Test]
    public void FormatAndSanitizeLlmHtml_ShouldStripDangerousPayloads()
    {
        var dirty = "<img/onerror=alert(1) src=x><a href=\"javascript:alert(1)\">click</a><script>alert(2)</script>**ok**";
        var clean = BoltAiService.FormatAndSanitizeLlmHtml(dirty);
        Assert.Multiple(() =>
        {
            Assert.That(clean, Does.Not.Contain("onerror").IgnoreCase);
            Assert.That(clean, Does.Not.Contain("javascript:").IgnoreCase);
            Assert.That(clean, Does.Not.Contain("<script").IgnoreCase);
            Assert.That(clean, Does.Contain("<strong>ok</strong>"));
        });
    }

    [Test]
    public void PasswordSecurityUtility_Pbkdf2AndLegacySha256Upgrade()
    {
        var hash1 = PasswordSecurityUtility.HashPassword("Bolt@2026");
        var hash2 = PasswordSecurityUtility.HashPassword("Bolt@2026");

        Assert.Multiple(() =>
        {
            Assert.That(hash1, Does.StartWith("AQAAAA"));
            Assert.That(hash1, Is.Not.EqualTo(hash2), "PBKDF2 must use unique random salt per hash.");
            Assert.That(PasswordSecurityUtility.VerifyPassword(hash1, "Bolt@2026", out var rehashNew), Is.True);
            Assert.That(rehashNew, Is.False);
            Assert.That(PasswordSecurityUtility.VerifyPassword(hash1, "WrongPass", out _), Is.False);
            Assert.That(PasswordSecurityUtility.ComputePasswordStamp(hash1), Is.Not.EqualTo(PasswordSecurityUtility.ComputePasswordStamp(hash2)));
        });

        var legacySha = ValidationUtility.HashSha256("dngiang@123");
        Assert.Multiple(() =>
        {
            Assert.That(PasswordSecurityUtility.VerifyPassword(legacySha, "dngiang@123", out var rehashLegacy), Is.True);
            Assert.That(rehashLegacy, Is.True, "Legacy SHA-256 hash should trigger transparent PBKDF2 upgrade.");
            Assert.That(PasswordSecurityUtility.VerifyPassword("plain_password", "plain_password", out _), Is.False, "Plaintext fallback must be rejected.");
        });
    }

    [TestCase("https://generativelanguage.googleapis.com/v1beta", true)]
    [TestCase("https://us-central1-aiplatform.googleapis.com/v1", true)]
    [TestCase("http://generativelanguage.googleapis.com/v1beta", false)]
    [TestCase("https://evil.example.com/v1beta", false)]
    [TestCase("https://googleapis.com.evil.com/v1beta", false)]
    [TestCase("http://127.0.0.1:8080/internal", false)]
    public void IsAllowedGoogleAiBaseUrl_ShouldPreventSsrf(string url, bool expected)
    {
        Assert.That(BoltAiService.IsAllowedGoogleAiBaseUrl(url), Is.EqualTo(expected));
    }

    [Test]
    public void StateLockUtility_ShouldSerializeConcurrentWriters()
    {
        int counter = 0;
        var tasks = Enumerable.Range(0, 20).Select(async _ =>
        {
            using var __ = await StateLockUtility.AcquireAsync("UNIT_LOCK_TEST");
            int snapshot = counter;
            await Task.Yield();
            counter = snapshot + 1;
        });

        Assert.DoesNotThrowAsync(async () => await Task.WhenAll(tasks));
        Assert.That(counter, Is.EqualTo(20));
    }
}
