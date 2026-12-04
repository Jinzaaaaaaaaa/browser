using Microsoft.Web.WebView2.Core;
using SearchBrowser.Models;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class PermissionServiceTests
{
    [Theory]
    [InlineData(CoreWebView2PermissionKind.Camera, false, true, true)]
    [InlineData(CoreWebView2PermissionKind.Microphone, false, true, true)]
    [InlineData(CoreWebView2PermissionKind.Autoplay, false, true, true)]
    [InlineData(CoreWebView2PermissionKind.Notifications, false, true, false)]
    [InlineData(CoreWebView2PermissionKind.Geolocation, false, true, false)]
    [InlineData(CoreWebView2PermissionKind.Notifications, true, true, true)]
    [InlineData(CoreWebView2PermissionKind.Camera, true, false, false)]
    [InlineData(CoreWebView2PermissionKind.Microphone, false, false, false)]
    [InlineData(CoreWebView2PermissionKind.Autoplay, true, false, false)]
    public void RequestEligibility_RequiresForegroundAndLimitsGestureException(
        CoreWebView2PermissionKind kind, bool gesture, bool foreground, bool expected)
    {
        Assert.Equal(expected, WebView2PermissionService.CanRequestPermission(
            "https://call.example/device", "https://call.example/room", kind, gesture, foreground));
    }

    [Theory]
    [InlineData("https://frame.example", "https://call.example")]
    [InlineData("http://call.example", "https://call.example")]
    [InlineData("https://call.example:8443", "https://call.example")]
    [InlineData("https://call.example", "about:blank")]
    [InlineData("file:///C:/test.html", "file:///C:/test.html")]
    [InlineData(null, "https://call.example")]
    public void RequestEligibility_RejectsOtherOriginsAndInvalidUris(string? request, string? topLevel)
    {
        Assert.False(WebView2PermissionService.CanRequestPermission(request, topLevel,
            CoreWebView2PermissionKind.Camera, true, true));
    }

    [Fact]
    public void Decisions_AreScopedToExactOriginAndSpace()
    {
        var settings = new AppSettings();

        PermissionService.SetDecision("https://Meet.Example.com:443/path", "Camera", "Allow", settings, "work");
        PermissionService.SetDecision("https://meet.example.com", "Microphone", "Deny", settings, "work");

        Assert.Equal("Allow", PermissionService.GetDecision("https://meet.example.com/other", "Camera", settings, "work"));
        Assert.Equal("Deny", PermissionService.GetDecision("https://meet.example.com", "Microphone", settings, "work"));
        Assert.Null(PermissionService.GetDecision("https://meet.example.com", "Camera", settings, "personal"));
        Assert.Null(PermissionService.GetDecision("https://www.meet.example.com", "Camera", settings, "work"));
        Assert.Null(PermissionService.GetDecision("http://meet.example.com", "Camera", settings, "work"));
        Assert.Null(PermissionService.GetDecision("https://meet.example.com:8443", "Camera", settings, "work"));
        Assert.Null(PermissionService.GetDecision("meet.example.com", "Camera", settings, "work"));
        Assert.Null(PermissionService.GetDecision("https://meet.example.com", "Camera", settings));

        var rules = PermissionService.GetAllRules(settings);
        Assert.Equal(2, rules.Count);
        Assert.All(rules, rule =>
        {
            Assert.Equal("https://meet.example.com", rule.Host);
            Assert.Equal("work", rule.SpaceId);
            Assert.False(rule.IsLegacy);
        });

        PermissionService.SetDecision("https://meet.example.com", "Camera", null, settings, "work");
        PermissionService.SetDecision("https://meet.example.com", "Microphone", null, settings, "work");
        Assert.Empty(settings.SitePermissions);
    }

    [Fact]
    public void LegacyHostRule_IsVisibleAndRemovableButNeverGrants()
    {
        var settings = new AppSettings();
        settings.SitePermissions["meet.example.com"] = new Dictionary<string, string>
        {
            ["Camera"] = "Allow"
        };

        Assert.Null(PermissionService.GetDecision("https://meet.example.com", "Camera", settings, "work"));
        var rule = Assert.Single(PermissionService.GetAllRules(settings));
        Assert.Equal("meet.example.com", rule.Host);
        Assert.Null(rule.SpaceId);
        Assert.True(rule.IsLegacy);

        PermissionService.SetDecision(rule.Host, rule.PermissionKind, null, settings);
        Assert.Empty(settings.SitePermissions);

        PermissionService.SetDecision("meet.example.com", "Camera", "Allow", settings);
        Assert.Empty(settings.SitePermissions);
    }
}
