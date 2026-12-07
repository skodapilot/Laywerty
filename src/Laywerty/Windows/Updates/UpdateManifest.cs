namespace Laywerty.Windows.Updates;

public sealed record UpdateManifest(
    int SchemaVersion,
    string Product,
    string Platform,
    string Channel,
    long Build,
    string Version,
    Version MinimumWindowsVersion,
    DateTimeOffset PublishedAt,
    DateTimeOffset ValidUntil,
    Uri PackageUri,
    long Size,
    string Sha256);

/// <summary>Аутентифицированные метаданные, отличные от простого описания релиза.</summary>
public sealed class VerifiedUpdateManifest
{
    private readonly byte[] envelope;

    internal VerifiedUpdateManifest(UpdateManifest manifest, byte[] envelope)
    {
        Manifest = manifest;
        this.envelope = envelope;
    }

    public UpdateManifest Manifest { get; }

    /// <summary>Возвращает копию подписанного конверта для самостоятельной проверки при передаче.</summary>
    public byte[] GetSignedEnvelope() => (byte[])envelope.Clone();
}
