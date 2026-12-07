using System.Net;
using System.Runtime.InteropServices;
using Laywerty.Windows.Updates;

namespace Laywerty.Host.Tests;

public sealed class GithubReleaseTransportTests
{
    private static readonly Uri Feed = new("https://github.com/skodapilot/Laywerty/releases/latest/download/Laywerty-update-x64.json");
    private static readonly Uri Tagged = new("https://github.com/skodapilot/Laywerty/releases/download/v0.12.18/Laywerty-update-x64.json");
    private static readonly Uri Package = new("https://github.com/skodapilot/Laywerty/releases/download/v0.12.18/Laywerty-0.12.18-x64.msi");
    private static readonly Uri Asset = new("https://release-assets.githubusercontent.com/github-production-release-asset/example");

    [Fact]
    public async Task LatestManifestFollowsOnlyReleaseAssetRedirects()
    {
        using var handler = new FixtureHandler(
            Redirect(Tagged), Redirect(Asset), new(HttpStatusCode.OK) { Content = new StringContent("manifest") });
        using var transport = new HttpsUpdateTransport(Feed, handler);
        var response = await transport.OpenAsync(Feed, default);
        using var reader = new StreamReader(response.Content);
        Assert.Equal("manifest", await reader.ReadToEndAsync());
        Assert.Equal(Feed, response.EffectiveUri);
        Assert.Equal(new[] { Feed, Tagged, Asset }, handler.Requests);
    }

    [Fact]
    public async Task VersionedPackageFollowsReleaseAssetRedirect()
    {
        using var handler = new FixtureHandler(Redirect(Asset),
            new(HttpStatusCode.OK) { Content = new StringContent("package") });
        using var transport = new HttpsUpdateTransport(Feed, handler);
        var response = await transport.OpenAsync(Package, default);
        using var reader = new StreamReader(response.Content);
        Assert.Equal("package", await reader.ReadToEndAsync());
        Assert.Equal(Package, response.EffectiveUri);
        Assert.Equal(new[] { Package, Asset }, handler.Requests);
    }

    [Theory]
    [InlineData(Architecture.Arm64, "arm64")]
    [InlineData(Architecture.X86, "x86")]
    public async Task TransportUsesArchitectureSpecificManifestAndPackage(Architecture architecture, string suffix)
    {
        var feed = new Uri($"https://github.com/skodapilot/Laywerty/releases/latest/download/Laywerty-update-{suffix}.json");
        var tagged = new Uri($"https://github.com/skodapilot/Laywerty/releases/download/v0.12.18/Laywerty-update-{suffix}.json");
        var package = new Uri($"https://github.com/skodapilot/Laywerty/releases/download/v0.12.18/Laywerty-0.12.18-{suffix}.msi");
        using var handler = new FixtureHandler(Redirect(tagged), Redirect(Asset),
            new(HttpStatusCode.OK) { Content = new StringContent("manifest") }, Redirect(Asset),
            new(HttpStatusCode.OK) { Content = new StringContent("package") });
        using var transport = new HttpsUpdateTransport(feed, handler, WindowsReleaseTarget.ForArchitecture(architecture));
        using var manifest = (await transport.OpenAsync(feed, default)).Content;
        using var payload = (await transport.OpenAsync(package, default)).Content;
        Assert.Equal(new[] { feed, tagged, Asset, package, Asset }, handler.Requests);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await transport.OpenAsync(Package, default));
        Assert.Equal(5, handler.Requests.Count);
    }

    [Fact]
    public async Task DirectRequestOutsideReleaseRepositoryIsRejected()
    {
        using var handler = new FixtureHandler();
        using var transport = new HttpsUpdateTransport(Feed, handler);
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await transport.OpenAsync(new Uri("https://github.com/other/project/releases/download/v0.12.18/Laywerty-0.12.18-x64.msi"), default));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("https://github.com/other/project/releases/download/v0.12.18/Laywerty-update-x64.json")]
    [InlineData("http://release-assets.githubusercontent.com/example")]
    [InlineData("https://untrusted.example.test/example")]
    public async Task UntrustedRedirectIsRejectedBeforeRequest(string url)
    {
        using var handler = new FixtureHandler(Redirect(new Uri(url)));
        using var transport = new HttpsUpdateTransport(Feed, handler);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await transport.OpenAsync(Feed, default));
        Assert.Equal(new[] { Feed }, handler.Requests);
    }

    private static HttpResponseMessage Redirect(Uri target)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = target;
        return response;
    }

    private sealed class FixtureHandler(params HttpResponseMessage[] responses) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            var response = responses[Requests.Count - 1];
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }
}
