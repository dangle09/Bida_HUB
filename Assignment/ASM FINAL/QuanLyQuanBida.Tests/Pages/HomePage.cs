using OpenQA.Selenium;

namespace QuanLyQuanBida.Tests.Pages;

public class HomePage : BasePage
{
    private readonly By _hiddenStaffDot = By.CssSelector("a.bolt-hidden-staff-dot");
    private readonly By _floatingZalo = By.CssSelector("a.floating-zalo");
    private readonly By _lookupInput = By.Id("lookupPhoneInput");
    private readonly By _lookupForm = By.Id("memberLookupForm");
    private readonly By _lookupSubmitBtn = By.CssSelector("#memberLookupForm button[type='submit']");
    private readonly By _lookupResultBox = By.Id("lookupResultBox");

    public HomePage(IWebDriver driver, int timeoutSeconds = 10) : base(driver, timeoutSeconds) { }

    public void Open(string baseUrl)
    {
        Driver.Navigate().GoToUrl(baseUrl);
        Wait.Until(d => d.FindElements(_hiddenStaffDot).Count > 0);
    }

    public string GetTitle() => Driver.Title;

    public string GetHiddenStaffDotHref()
        => Wait.Until(d => d.FindElement(_hiddenStaffDot)).GetAttribute("href") ?? string.Empty;

    public void ClickHiddenStaffDot() => Click(_hiddenStaffDot);

    public string GetFloatingZaloHref()
        => WaitVisible(_floatingZalo).GetAttribute("href") ?? string.Empty;

    public string LookupVipMember(string phone)
    {
        ScrollIntoView(_lookupForm);
        Type(_lookupInput, phone);
        ScrollIntoView(_lookupSubmitBtn);
        Click(_lookupSubmitBtn);

        return Wait.Until(d =>
        {
            var text = d.FindElement(_lookupResultBox).Text;
            return (text.Contains(phone, StringComparison.OrdinalIgnoreCase)
                || text.Contains("Hội viên", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Điểm", StringComparison.OrdinalIgnoreCase))
                && !text.Contains("Đang tra cứu", StringComparison.OrdinalIgnoreCase)
                ? text
                : null!;
        });
    }
}
