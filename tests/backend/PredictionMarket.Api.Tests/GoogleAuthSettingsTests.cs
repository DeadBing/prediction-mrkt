using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace PredictionMarket.Api.Tests;

public sealed class GoogleAuthSettingsTests
{
    [Fact]
    public void Empty_credentials_disable_google_authentication()
    {
        var settings = GoogleAuthSettings.FromConfiguration(Configuration());

        Assert.False(settings.Enabled);
        Assert.Null(settings.PublicOrigin);
    }

    [Fact]
    public void Partial_credentials_are_rejected()
    {
        var configuration = Configuration(("Auth:Google:ClientId", "client-id"));

        Assert.Throws<InvalidOperationException>(() => GoogleAuthSettings.FromConfiguration(configuration));
    }

    [Fact]
    public void Enabled_google_authentication_requires_an_explicit_public_origin()
    {
        var configuration = Configuration(
            ("Auth:Google:ClientId", "client-id"),
            ("Auth:Google:ClientSecret", "client-secret"));

        Assert.Throws<InvalidOperationException>(() => GoogleAuthSettings.FromConfiguration(configuration));
    }

    [Theory]
    [InlineData("http://premarex.example")]
    [InlineData("https://premarex.example/path")]
    [InlineData("https://user@premarex.example")]
    public void Enabled_google_authentication_requires_a_safe_public_origin(string publicUrl)
    {
        var configuration = EnabledConfiguration(publicUrl);

        Assert.Throws<InvalidOperationException>(() => GoogleAuthSettings.FromConfiguration(configuration));
    }

    [Fact]
    public void Canonical_public_origin_preserves_the_local_development_port()
    {
        var settings = GoogleAuthSettings.FromConfiguration(EnabledConfiguration("http://localhost:8080"));
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("attacker.example");

        settings.ApplyPublicOrigin(context);

        Assert.True(settings.Enabled);
        Assert.Equal("http", context.Request.Scheme);
        Assert.Equal("localhost:8080", context.Request.Host.Value);
    }

    private static IConfiguration EnabledConfiguration(string publicUrl) => Configuration(
        ("Auth:Google:ClientId", "client-id"),
        ("Auth:Google:ClientSecret", "client-secret"),
        ("Auth:PublicUrl", publicUrl));

    private static IConfiguration Configuration(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(x => x.Key, x => x.Value)).Build();
}
