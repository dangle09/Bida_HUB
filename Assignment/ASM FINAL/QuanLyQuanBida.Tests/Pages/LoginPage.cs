using OpenQA.Selenium;

namespace QuanLyQuanBida.Tests.Pages;

public class LoginPage : BasePage
{
    private readonly By _emailInput = By.Id("inputEmail");
    private readonly By _passwordInput = By.Id("inputPassword");
    private readonly By _submitBtn = By.CssSelector("button[type='submit']");
    private readonly By _errorAlert = By.CssSelector(".alert-danger");
    private readonly By _quickAccessButtons = By.CssSelector("[data-quick-login], .quick-login-btn");

    public LoginPage(IWebDriver driver, int timeoutSeconds = 10) : base(driver, timeoutSeconds) { }

    public void Open(string baseUrl)
    {
        var url = baseUrl.TrimEnd('/') + "/Login/Login";
        Driver.Navigate().GoToUrl(url);
        WaitVisible(_emailInput);
    }

    public bool IsLoaded() => WaitUrlContains("/Login/Login") && IsDisplayed(_emailInput);

    public int CountQuickAccessButtons() => Driver.FindElements(_quickAccessButtons).Count;

    public void Login(string username, string password)
    {
        Type(_emailInput, username);
        Type(_passwordInput, password);
        Click(_submitBtn);
    }

    public void WaitUntilLeftLoginPage()
        => Wait.Until(d => !d.Url.Contains("/Login/Login", StringComparison.OrdinalIgnoreCase));

    public string GetErrorMessage() => GetText(_errorAlert);
}
