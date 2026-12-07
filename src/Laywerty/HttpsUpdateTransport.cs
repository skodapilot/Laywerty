using System.Net;
using System.Text.RegularExpressions;
using Laywerty.Windows.Updates;

namespace Laywerty;

/// <summary>
/// HTTPS-транспорт выпусков GitHub с ограниченными перенаправлениями на хранилище файлов выпуска.
/// Без учётных данных, cookies и автоматической распаковки.
/// </summary>
internal sealed class HttpsUpdateTransport : IUpdateTransport, IDisposable
{
    private readonly Uri feed;
    private readonly HttpClient client;
    private readonly WindowsReleaseTarget releaseTarget;
    private const string ReleasePath = "/skodapilot/Laywerty/releases/download/";
    private const string VersionPattern = @"(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)";

    public HttpsUpdateTransport(Uri feed, WindowsReleaseTarget? target = null) : this(feed, new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        MaxResponseHeadersLength = 16,
        MaxResponseDrainSize = 0
    }, target) { }

    internal HttpsUpdateTransport(Uri feed, HttpMessageHandler handler, WindowsReleaseTarget? target = null)
    {
        this.feed = feed;
        releaseTarget = target ?? WindowsReleaseTarget.X64;
        client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
    }

    public async ValueTask<UpdateTransportResponse> OpenAsync(Uri uri, CancellationToken cancellationToken)
    {
        if (!uri.IsAbsoluteUri || !uri.IsWellFormedOriginalString() || uri.Scheme != Uri.UriSchemeHttps ||
            uri.Port != feed.Port || !string.Equals(uri.IdnHost, feed.IdnHost, StringComparison.OrdinalIgnoreCase) ||
            uri.UserInfo.Length != 0 || uri.OriginalString.Contains('#') || uri.OriginalString.Contains('\\') ||
            uri.OriginalString.Any(char.IsWhiteSpace))
            throw new InvalidDataException("Update request is outside the trusted HTTPS origin.");
        bool manifest = uri.AbsoluteUri == feed.AbsoluteUri;
        if (!manifest && feed.IdnHost == "github.com" &&
            (uri.Query.Length != 0 || !Regex.IsMatch(uri.AbsolutePath,
                 "^" + ReleasePath + "v(?<version>" + VersionPattern + @")/Laywerty-\k<version>" +
                 Regex.Escape(releaseTarget.PackageSuffix) + @"\.msi$",
                RegexOptions.CultureInvariant)))
            throw new InvalidDataException("Update request is outside the release repository.");
        Uri current = uri;
        HttpResponseMessage response = await SendAsync(current, cancellationToken).ConfigureAwait(false);
        try
        {
            for (int redirects = 0; IsRedirect(response.StatusCode); redirects++)
            {
                if (redirects >= 2 || response.Headers.Location is not { } location)
                    throw new InvalidDataException("Unexpected update redirect.");
                Uri next = new(current, location);
                if (!IsAllowedRedirect(current, next, manifest))
                    throw new InvalidDataException("Update redirect is outside the trusted release hosts.");
                response.Dispose();
                current = next;
                response = await SendAsync(current, cancellationToken).ConfigureAwait(false);
            }
            if (manifest && current == uri &&
                response.StatusCode == HttpStatusCode.NoContent &&
                response.Content.Headers.ContentLength is null or 0 &&
                response.Content.Headers.ContentEncoding.Count == 0)
            {
                response.Dispose();
                return new(uri, Stream.Null, NoRelease: true);
            }
            long maximum = manifest
                ? UpdateManifestVerifier.MaximumEnvelopeBytes : UpdateManifestVerifier.MaximumPackageBytes;
            if (response.StatusCode != HttpStatusCode.OK ||
                response.Content.Headers.ContentLength is { } length && (length <= 0 || length > maximum) ||
                response.Content.Headers.ContentEncoding.Count != 0)
                throw new InvalidDataException("Unexpected update response.");
            Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return new(uri, new ResponseStream(stream, response));
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(Uri uri, CancellationToken token)
    {
        var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.RequestMessage?.RequestUri != uri)
        {
            response.Dispose();
            throw new InvalidDataException("Unexpected update response URI.");
        }
        return response;
    }

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or
            HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private bool IsAllowedRedirect(Uri current, Uri next, bool manifest)
    {
        if (current.IdnHost != "github.com" ||
            next.Scheme != Uri.UriSchemeHttps || !next.IsDefaultPort || next.UserInfo.Length != 0 ||
            !next.IsWellFormedOriginalString() || next.Fragment.Length != 0 ||
            next.OriginalString.Contains('\\') || next.OriginalString.Any(char.IsWhiteSpace))
            return false;

        if (next.IdnHost == "release-assets.githubusercontent.com")
            return next.AbsolutePath.StartsWith("/github-production-release-asset", StringComparison.Ordinal);

        return manifest && next.IdnHost == "github.com" && next.Query.Length == 0 &&
            Regex.IsMatch(next.AbsolutePath,
                 "^" + ReleasePath + "v" + VersionPattern + "/" + Regex.Escape(releaseTarget.ManifestName) + "$",
                RegexOptions.CultureInvariant);
    }

    public void Dispose() => client.Dispose();

    private sealed class ResponseStream(Stream inner, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                response.Dispose();
            base.Dispose(disposing);
        }
    }
}
