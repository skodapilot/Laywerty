using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Laywerty.Windows.Updates;

/// <summary>
/// Проверяет подписанный контракт MSI версии 2 с ECDSA P-256/SHA-256 и подписью IEEE P1363.
/// Хост предоставляет доверенный открытый ключ, ID ключа, продукт, стабильный канал и HTTPS источники.
/// </summary>
public sealed class UpdateManifestVerifier
{
    public const int MaximumEnvelopeBytes = 65_536;
    public const int MaximumPayloadBytes = 32_768;
    public const long MaximumPackageBytes = 512L * 1024 * 1024;

    private readonly string product;
    private readonly string channel;
    private readonly string keyId;
    private readonly byte[] publicKey;
    private readonly Uri[] packageOrigins;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public UpdateManifestVerifier(string product, string channel, Uri feedUri,
        IEnumerable<Uri> allowedPackageOrigins, string keyId, ReadOnlySpan<byte> publicKey)
        : this(product, channel, feedUri, allowedPackageOrigins, keyId, publicKey, WindowsReleaseTarget.X64)
    {
    }

    internal UpdateManifestVerifier(string product, string channel, Uri feedUri,
        IEnumerable<Uri> allowedPackageOrigins, string keyId, ReadOnlySpan<byte> publicKey, WindowsReleaseTarget releaseTarget)
    {
        if (string.IsNullOrWhiteSpace(product) || product.Length > 128)
            throw new ArgumentException("A bounded product identity is required.", nameof(product));
        if (channel != "stable")
            throw new ArgumentException("Only the stable Windows release channel is supported.", nameof(channel));
        if (string.IsNullOrWhiteSpace(keyId) || keyId.Length > 128)
            throw new ArgumentException("A bounded trusted key ID is required.", nameof(keyId));
        if (!IsHttpsUri(feedUri))
            throw new ArgumentException("The feed must be an absolute HTTPS URI.", nameof(feedUri));
        ArgumentNullException.ThrowIfNull(allowedPackageOrigins);
        packageOrigins = allowedPackageOrigins.ToArray();
        if (packageOrigins.Length == 0 || packageOrigins.Any(origin => !IsHttpsUri(origin) ||
            origin.AbsolutePath != "/" || origin.OriginalString.Contains('?')))
        {
            throw new ArgumentException("Package origins must be absolute HTTPS origins.", nameof(allowedPackageOrigins));
        }

        this.product = product;
        this.channel = channel;
        this.keyId = keyId;
        this.publicKey = publicKey.ToArray();
        FeedUri = feedUri;
        ReleaseTarget = releaseTarget;

        using var key = ECDsa.Create();
        ImportTrustedKey(key);
    }

    public Uri FeedUri { get; }
    internal WindowsReleaseTarget ReleaseTarget { get; }

    /// <summary>Аутентифицирует точные раскодированные байты полезной нагрузки перед анализом JSON.</summary>
    public VerifiedUpdateManifest Verify(ReadOnlySpan<byte> envelope)
    {
        if (envelope.IsEmpty || envelope.Length > MaximumEnvelopeBytes)
            throw new InvalidDataException("Invalid update envelope length.");

        // Собираем байты до разбора/проверки, включая копию, сохранённую для передачи.
        byte[] envelopeBytes = envelope.ToArray();
        using JsonDocument document = ParseJson(envelopeBytes);
        var fields = ReadFields(document.RootElement, "keyId", "manifestBase64", "signature");
        if (ReadString(fields, "keyId") != keyId)
            throw new InvalidDataException("Unknown update signing key.");

        byte[] payload = ReadBase64(fields, "manifestBase64", MaximumPayloadBytes);
        byte[] signature = ReadBase64(fields, "signature", 64);
        if (signature.Length != 64)
            throw new InvalidDataException("Invalid update signature length.");

        using var key = ECDsa.Create();
        ImportTrustedKey(key);
        if (!key.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new InvalidDataException("Invalid update signature.");

        return new VerifiedUpdateManifest(ParseManifest(payload), envelopeBytes);
    }

    private void ImportTrustedKey(ECDsa key)
    {
        key.ImportSubjectPublicKeyInfo(publicKey, out int bytesRead);
        if (bytesRead != publicKey.Length || key.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
            throw new ArgumentException("The update public key must be a single P-256 SubjectPublicKeyInfo.");
    }

    private UpdateManifest ParseManifest(byte[] payload)
    {
        using JsonDocument document = ParseJson(payload);
        string[] expectedFields = ["schemaVersion", "product", "platform", "channel", "packageFormat",
            "build", "version", "minimumWindowsVersion", "publishedAt", "validUntil", "packageUri", "size", "sha256"];
        var fields = ReadFields(document.RootElement, expectedFields);

        if (ReadInteger(fields, "schemaVersion") != 2)
            throw new InvalidDataException("Unsupported update manifest schema.");
        if (ReadString(fields, "product") != product || ReadString(fields, "platform") != ReleaseTarget.Platform ||
            ReadString(fields, "channel") != channel)
        {
            throw new InvalidDataException("Update manifest identity does not match the trusted release channel.");
        }

        long build = ReadInteger(fields, "build");
        long size = ReadInteger(fields, "size");
        if (build <= 0 || size <= 0 || size > MaximumPackageBytes)
            throw new InvalidDataException("Invalid update build or package size.");

        Version version = ReadVersion(fields, "version");
        Version minimumVersion = ReadVersion(fields, "minimumWindowsVersion");
        DateTimeOffset published = ReadDate(fields, "publishedAt");
        DateTimeOffset expires = ReadDate(fields, "validUntil");
        if (expires <= published)
            throw new InvalidDataException("The update validity interval is invalid.");

        string hash = ReadString(fields, "sha256");
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Invalid update SHA-256 digest.");

        string rawUri = ReadString(fields, "packageUri");
        if (rawUri.Length > 2048 || !Uri.TryCreate(rawUri, UriKind.Absolute, out Uri? packageUri) ||
            !IsHttpsUri(packageUri) || !packageOrigins.Any(origin => SameOrigin(origin, packageUri)))
        {
            throw new InvalidDataException("Update package URI is outside the trusted HTTPS origins.");
        }

        if (ReadString(fields, "packageFormat") != "msi" || build != MsiReleaseVersion.BuildNumber(version) ||
            rawUri != new Uri(FeedUri, $"/skodapilot/Laywerty/releases/download/v{version}/Laywerty-{version}{ReleaseTarget.PackageSuffix}.msi").AbsoluteUri)
            throw new InvalidDataException("MSI release version or package identity does not match.");

        return new UpdateManifest(2, product, ReleaseTarget.Platform, channel, build, version.ToString(),
            minimumVersion, published, expires, packageUri, size, hash.ToUpperInvariant());
    }

    private static bool IsHttpsUri(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri || !uri.IsWellFormedOriginalString() ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.OriginalString.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.OriginalString.Contains('#') ||
            uri.OriginalString.Contains('\\') || uri.OriginalString.Any(char.IsWhiteSpace))
        {
            return false;
        }

        // Некоторые синтаксический анализатор URI представляют пустую информацию о пользователе как пустую
        // строку.
        ReadOnlySpan<char> authority = uri.OriginalString.AsSpan("https://".Length);
        int end = authority.IndexOfAny('/', '?');
        if (end >= 0)
            authority = authority[..end];
        return !authority.Contains('@');
    }

    private static bool SameOrigin(Uri left, Uri right) =>
        left.Port == right.Port && string.Equals(left.IdnHost, right.IdnHost, StringComparison.OrdinalIgnoreCase);

    private static JsonDocument ParseJson(byte[] bytes)
    {
        try
        {
            // Отклонять недопустимый UTF-8 даже в именах свойств/строковых значениях, которые в противном
            // случае были бы пропущены.
            StrictUtf8.GetCharCount(bytes);
            return JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 });
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException)
        {
            throw new InvalidDataException("Malformed update JSON.", error);
        }
    }

    private static Dictionary<string, JsonElement> ReadFields(JsonElement root, params string[] expected)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Update JSON must be an object.");

        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (JsonProperty property in root.EnumerateObject())
        {
            string name;
            try
            {
                name = property.Name;
            }
            catch (InvalidOperationException error)
            {
                throw new InvalidDataException("Invalid update property name.", error);
            }
            if (!expected.Contains(name, StringComparer.Ordinal) || !fields.TryAdd(name, property.Value))
                throw new InvalidDataException("Unknown or duplicate update field.");
        }
        if (fields.Count != expected.Length)
            throw new InvalidDataException("Missing required update field.");
        return fields;
    }

    private static string ReadString(Dictionary<string, JsonElement> fields, string name)
    {
        if (fields[name].ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"Invalid update field: {name}.");
        try
        {
            return fields[name].GetString()!;
        }
        catch (InvalidOperationException error)
        {
            throw new InvalidDataException($"Invalid update field: {name}.", error);
        }
    }

    private static long ReadInteger(Dictionary<string, JsonElement> fields, string name)
    {
        if (fields[name].ValueKind != JsonValueKind.Number || !fields[name].TryGetInt64(out long value))
            throw new InvalidDataException($"Invalid update integer: {name}.");
        return value;
    }

    private static byte[] ReadBase64(Dictionary<string, JsonElement> fields, string name, int maximumBytes)
    {
        string text = ReadString(fields, name);
        if (text.Length == 0 || text.Length > (maximumBytes + 2) / 3 * 4)
            throw new InvalidDataException($"Invalid update field length: {name}.");
        var bytes = new byte[maximumBytes];
        if (!Convert.TryFromBase64String(text, bytes, out int count) ||
            Convert.ToBase64String(bytes, 0, count) != text)
        {
            throw new InvalidDataException($"Invalid update Base64 field: {name}.");
        }
        return bytes[..count];
    }

    private static Version ReadVersion(Dictionary<string, JsonElement> fields, string name)
    {
        string text = ReadString(fields, name);
        if (text.Length > 64 || !Version.TryParse(text, out Version? version) ||
            version.Build < 0 || version.Revision != -1 || version.ToString() != text)
        {
            throw new InvalidDataException($"Invalid update version: {name}.");
        }
        return version;
    }

    private static DateTimeOffset ReadDate(Dictionary<string, JsonElement> fields, string name)
    {
        if (!DateTimeOffset.TryParseExact(ReadString(fields, name), "yyyy-MM-dd'T'HH:mm:ss'Z'",
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date))
        {
            throw new InvalidDataException($"Invalid update UTC timestamp: {name}.");
        }
        return date;
    }
}
