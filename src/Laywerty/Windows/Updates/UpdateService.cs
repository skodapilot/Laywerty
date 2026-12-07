namespace Laywerty.Windows.Updates;

/// <summary>
/// Транспорт должен открывать точный запрошенный адрес, проверять допустимость любых перенаправлений
/// до обращения к ним, возвращать исходный адрес проверенного ресурса и учитывать отмену.
/// </summary>
public interface IUpdateTransport
{
    ValueTask<UpdateTransportResponse> OpenAsync(Uri uri, CancellationToken cancellationToken);
}

public sealed record UpdateTransportResponse(Uri EffectiveUri, Stream Content, bool NoRelease = false);

public sealed record UpdateCheckResult(UpdateCheckOutcome Outcome, VerifiedUpdateManifest? Release);

/// <summary>
/// Координирует независимые проверки и подготовку пакета. Владелец предоставляет текущее расписание,
/// историю установок и согласие, а также сериализует передачу установщика.
/// </summary>
public sealed class UpdateService
{
    private readonly UpdateManifestVerifier verifier;
    private readonly UpdateStager stager;
    private readonly IUpdateTransport transport;
    private readonly TimeProvider clock;
    private int busy;

    public UpdateService(UpdateManifestVerifier verifier, UpdateStager stager, IUpdateTransport transport, TimeProvider clock)
    {
        this.verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        this.stager = stager ?? throw new ArgumentNullException(nameof(stager));
        this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public async Task<UpdateCheckResult> CheckAsync(UpdateRequest request, UpdateCheckSchedule schedule,
        UpdateInstallationState installation, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!UpdatePolicy.ShouldCheck(request, schedule, clock.GetUtcNow()))
            return new(UpdateCheckOutcome.NotDue, null);
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
            return new(UpdateCheckOutcome.Busy, null);

        try
        {
            byte[] envelope;
            var response = await OpenAsync(verifier.FeedUri, cancellationToken).ConfigureAwait(false);
            await using (Stream content = response.Content)
            {
                if (response.NoRelease)
                    return new(UpdateCheckOutcome.CurrentOrRollback, null);
                envelope = await ReadEnvelopeAsync(content, cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            VerifiedUpdateManifest release = verifier.Verify(envelope);
            UpdateCheckOutcome outcome = UpdatePolicy.Evaluate(release, installation, clock.GetUtcNow());
            cancellationToken.ThrowIfCancellationRequested();
            return new(outcome, outcome == UpdateCheckOutcome.Available ? release : null);
        }
        finally
        {
            Volatile.Write(ref busy, 0);
        }
    }

    public async Task<StagedUpdate> StageAsync(VerifiedUpdateManifest release, UpdateRequest request, bool automaticInstallEnabled,
        UpdateInstallationState installation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        cancellationToken.ThrowIfCancellationRequested();
        if (!UpdatePolicy.CanStage(request, automaticInstallEnabled))
            throw new InvalidOperationException("Update staging is not authorized.");
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
            throw new InvalidOperationException("An update operation is already in progress.");

        StagedUpdate? stage = null;
        try
        {
            // Повторная аутентификация с использованием собственной настроенной доверия этого сервиса, даже
            // если
            // другой верификатор ранее проверил оболочку.
            VerifiedUpdateManifest verified = verifier.Verify(release.GetSignedEnvelope());
            EnsureAvailable(verified, installation);
            var response = await OpenAsync(verified.Manifest.PackageUri, cancellationToken).ConfigureAwait(false);
            await using (Stream content = response.Content)
                stage = await stager.StageAsync(verified, content, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            EnsureAvailable(verified, installation);
            cancellationToken.ThrowIfCancellationRequested();
            return stage;
        }
        catch
        {
            // Включает отмену, истечение или ошибку при разрушении транспорта после подготовки.
            if (stage is not null)
                File.Delete(stage.PackagePath);
            throw;
        }
        finally
        {
            Volatile.Write(ref busy, 0);
        }
    }

    private void EnsureAvailable(VerifiedUpdateManifest release, UpdateInstallationState installation)
    {
        UpdateCheckOutcome outcome = UpdatePolicy.Evaluate(release, installation, clock.GetUtcNow());
        if (outcome != UpdateCheckOutcome.Available)
            throw new InvalidOperationException($"The signed update is not available: {outcome}.");
    }

    private async ValueTask<UpdateTransportResponse> OpenAsync(Uri requested, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        UpdateTransportResponse response = await transport.OpenAsync(requested, cancellationToken).ConfigureAwait(false);
        Stream content = response?.Content ?? throw new InvalidDataException("Missing update transport content.");
        try
        {
            // Транспорт отвечает за проверку перенаправлений и идентичности ресурса.
            if (response.EffectiveUri is not { IsAbsoluteUri: true } ||
                response.EffectiveUri.AbsoluteUri != requested.AbsoluteUri ||
                response.NoRelease && requested != verifier.FeedUri ||
                !content.CanRead || (content.CanSeek && content.Position != 0))
            {
                throw new InvalidDataException("Unexpected update transport response.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            return response;
        }
        catch
        {
            await content.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<byte[]> ReadEnvelopeAsync(Stream content, CancellationToken cancellationToken)
    {
        using var envelope = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int remaining = UpdateManifestVerifier.MaximumEnvelopeBytes - (int)envelope.Length;
            int count = await content.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining + 1)), cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (count == 0)
                return envelope.ToArray();
            if (count > remaining)
                throw new InvalidDataException("Update envelope exceeds the size limit.");
            envelope.Write(buffer, 0, count);
        }
    }
}
