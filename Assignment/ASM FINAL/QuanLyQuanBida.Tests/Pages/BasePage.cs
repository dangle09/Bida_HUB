using OpenQA.Selenium;
using OpenQA.Selenium.Support.UI;

namespace QuanLyQuanBida.Tests.Pages;

public abstract class BasePage
{
    protected readonly IWebDriver Driver;
    protected readonly WebDriverWait Wait;

    protected BasePage(IWebDriver driver, int timeoutSeconds = 10)
    {
        Driver = driver;
        Wait = new WebDriverWait(driver, TimeSpan.FromSeconds(timeoutSeconds));
        Wait.IgnoreExceptionTypes(typeof(NoSuchElementException), typeof(StaleElementReferenceException));
    }

    protected IWebElement WaitVisible(By locator)
    {
        return Wait.Until(d =>
        {
            var el = d.FindElement(locator);
            return el.Displayed ? el : null!;
        });
    }

    protected IWebElement WaitClickable(By locator)
    {
        return Wait.Until(d =>
        {
            var el = d.FindElement(locator);
            return (el.Displayed && el.Enabled) ? el : null!;
        });
    }

    protected bool WaitUrlContains(string text)
        => Wait.Until(d => d.Url.Contains(text, StringComparison.OrdinalIgnoreCase));

    protected void Click(By locator) => WaitClickable(locator).Click();

    protected void Type(By locator, string text)
    {
        var el = WaitVisible(locator);
        el.Clear();
        el.SendKeys(text);
    }

    protected string GetText(By locator) => WaitVisible(locator).Text;

    protected bool IsDisplayed(By locator)
    {
        var els = Driver.FindElements(locator);
        return els.Count > 0 && els[0].Displayed;
    }

    protected void ScrollIntoView(By locator)
    {
        var el = Wait.Until(d => d.FindElement(locator));
        ((IJavaScriptExecutor)Driver).ExecuteScript(
            "arguments[0].scrollIntoView({block:'center', behavior:'instant'});", el);
    }
}
