using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class ElementZapperServiceTests
{
    [Fact]
    public void SanitizeSelectors_FiltersUnsafeAndDuplicates()
    {
        var cleaned = ElementZapperService.SanitizeSelectors(
        [
            "  #cookie-banner  ",
            "",
            "#cookie-banner",
            "div.bad { color: red }",
            ".newsletter-modal"
        ]);

        Assert.Equal(2, cleaned.Count);
        Assert.Equal("#cookie-banner", cleaned[0]);
        Assert.Equal(".newsletter-modal", cleaned[1]);
    }

    [Fact]
    public void GetApplyHiddenSelectorsScript_IncludesSelectorsAndHandlesEmpty()
    {
        var withSelectors = ElementZapperService.GetApplyHiddenSelectorsScript(["#ad-top", ".nag"]);
        Assert.Contains("#ad-top, .nag { display: none !important; }", withSelectors);

        var empty = ElementZapperService.GetApplyHiddenSelectorsScript([]);
        Assert.Contains("el.remove()", empty);
    }
}
