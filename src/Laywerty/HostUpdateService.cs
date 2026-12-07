using System.Security.Cryptography;
using Laywerty.Services;
using Laywerty.Core.Platform;
using Laywerty.Installation;
using Laywerty.Windows.Updates;

namespace Laywerty;

/// <summary>
/// Жизненный цикл операции обновления, управляемый приложением. Обычные вызовы поступают из отслеживаемых
/// команд интерфейса. Проверенный пакет передаётся Windows Installer после завершения интерфейса.
/// </summary>
internal sealed class HostUpdateService : IDisposable
{
    private readonly SettingsOwner owner;
    private readonly Func<UpdateEligibility?> eligibility;
    private readonly Func<ValueTask<bool>> persist;
    private readonly TimeProvider clock;
    private readonly DateTimeOffset startedAt;
    private readonly object gate = new();
    private CancellationTokenSource? operation;
    private HttpsUpdateTransport? network;
    private UpdateService? service;
    private MsiUpdateHandoff? msiHandoff;
    private Func<InstalledRelease?>? readMsiInstallation;
    private Version? msiWindowsVersion;
    private string? msiPlatform;
    private StagedUpdate? pendingMsi;
    private VerifiedUpdateManifest? offer;
    private bool disposed;
    private volatile bool ownerCancellationRequested;
    private UpdateStatus status;

    private HostUpdateService(SettingsOwner owner, Func<UpdateEligibility?> eligibility,
        Func<ValueTask<bool>> persist, TimeProvider clock)
    {
        this.owner = owner;
        this.eligibility = eligibility;
        this.persist = persist;
        this.clock = clock;
        startedAt = clock.GetUtcNow();
    }

    public event Action? Changed;
    public UpdateStatus Status
    {
        get => status;
        private set
        {
            status = value;
            Changed?.Invoke();
        }
    }
    public InstalledRelease? Running { get; private set; }
    public InstalledRelease? Current { get; private set; }
    public string? OfferedVersion => offer?.Manifest.Version;
    public string? OfferId => offer is { } release ? Convert.ToHexString(SHA256.HashData(release.GetSignedEnvelope())) : null;
    public bool CanCheck => !disposed && service is not null &&
        Status is not (UpdateStatus.Unavailable or UpdateStatus.RestartRequired or UpdateStatus.ReadyToInstall);
    public bool CanInstall
    {
        get
        {
            DateTimeOffset now = clock.GetUtcNow();
            return CanCheck && offer is { } release && now >= release.Manifest.PublishedAt && now < release.Manifest.ValidUntil;
        }
    }

    public static HostUpdateService Create(HostOptions options, SettingsOwner owner, string? runningPath,
        Func<UpdateEligibility?> eligibility, Func<ValueTask<bool>> persist,
        IUpdateTransport? transport = null, TimeProvider? clock = null, HostMsiFixture? msiFixture = null)
    {
        var updates = new HostUpdateService(owner, eligibility, persist, clock ?? TimeProvider.System);
        if (runningPath is null)
            return updates;
        try
        {
            if (msiFixture is not null && (!options.IsIsolated || transport is null))
                throw new ArgumentException("An MSI test fixture requires an isolated host and transport.");
            Func<InstalledRelease?> readInstalled = msiFixture?.ReadInstalled ?? (() => MsiInstallation.Read(runningPath));
            if (options.IsIsolated && msiFixture is null || readInstalled() is not { } installed ||
                (msiFixture?.Trust ?? HostUpdateTrust.ReadMsi()) is not { } trust)
                return updates;
            updates.readMsiInstallation = readInstalled;
            updates.msiWindowsVersion = msiFixture?.WindowsVersion ?? Environment.OSVersion.Version;
            updates.msiPlatform = trust.Verifier.ReleaseTarget.Platform;
            updates.Current = updates.Running = installed;
            if (transport is null)
                transport = updates.network = new HttpsUpdateTransport(trust.Verifier.FeedUri, trust.Verifier.ReleaseTarget);
            updates.service = new UpdateService(trust.Verifier, new UpdateStager(trust.StagingDirectory), transport, updates.clock);
            updates.msiHandoff = new MsiUpdateHandoff(trust.Verifier, updates.clock,
                readInstalled, msiFixture?.Launch ?? (start =>
                {
                    using var process = System.Diagnostics.Process.Start(start);
                    return process is not null;
                }), updates.msiWindowsVersion, msiFixture?.VerifyPackage);
            updates.Status = UpdateStatus.Ready;
        }
        catch (Exception)
        {
            updates.network?.Dispose();
            updates.network = null;
        }
        return updates;
    }

    public ValueTask<bool> CheckAsync() => RunAsync(token => CheckCoreAsync(UpdateRequest.Manual, token));
    public ValueTask<bool> InstallAsync() => RunAsync(InstallCoreAsync);

    public bool NeedsAutomaticWork(SettingsSnapshot settings) => CanCheck &&
        (UpdatePolicy.ShouldCheck(UpdateRequest.Automatic, Schedule(settings), clock.GetUtcNow()) ||
         (offer is not null && !CanInstall));

    public ValueTask<bool> RunAutomaticAsync() => RunAsync(token => CheckCoreAsync(UpdateRequest.Automatic, token));

    private async ValueTask<bool> RunAsync(Func<CancellationToken, ValueTask<bool>> action)
    {
        CancellationTokenSource cancellation;
        lock (gate)
        {
            if (disposed || !CanCheck || operation is not null)
                return false;
            ownerCancellationRequested = false;
            operation = cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        }
        try
        {
            return await action(cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            offer = null;
            if (CanCheck)
                Status = UpdateStatus.Cancelled;
            return false;
        }
        catch (Exception)
        {
            offer = null;
            if (CanCheck)
                Status = UpdateStatus.Failed;
            return false;
        }
        finally
        {
            lock (gate)
            {
                operation = null;
                cancellation.Dispose();
            }
        }
    }

    private async ValueTask<UpdateInstallationState> VerifyRunningAsync(CancellationToken token)
    {
        (InstalledRelease? Current, UpdateInstallationState State) verified;
        try
        {
            verified = await ReadInstallationAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // Неудачная локальная верификация не может авторизовать ранее запущенный чек, даже если транспорт
            // еще не был открыт.
            await ReconcileCurrentAsync(null);
            throw;
        }
        if (verified.Current != Running)
        {
            await ReconcileCurrentAsync(verified.Current);
            throw new InvalidDataException("The running version is no longer the verified current installation.");
        }
        return verified.State;
    }

    private async ValueTask ReconcileCurrentAsync(InstalledRelease? current)
    {
        Current = current;
        if (current == Running)
            return;

        offer = null;
        Status = current is null ? UpdateStatus.Unavailable : UpdateStatus.RestartRequired;
        await persist();
    }

    private async ValueTask ReconcileRejectedInstallAsync()
    {
        InstalledRelease? current;
        try
        {
            // После отклонённой или отменённой подготовки проверяем текущую регистрацию MSI
            // перед тем, как показывать дальнейшие действия обновления.
            var verified = await ReadInstallationAsync(CancellationToken.None);
            current = verified.Current;
        }
        catch (Exception)
        {
            current = null;
        }
        await ReconcileCurrentAsync(current);
    }

    private Task<(InstalledRelease? Current, UpdateInstallationState State)> ReadInstallationAsync(CancellationToken token)
    {
        return Task.Run(() =>
        {
            InstalledRelease? installed = readMsiInstallation!();
            return (installed, new UpdateInstallationState(installed?.Build, installed?.Build,
                 msiPlatform, msiWindowsVersion));
        }, token);
    }

    private async ValueTask<bool> CheckCoreAsync(UpdateRequest request, CancellationToken token)
    {
        var settings = await owner.GetSettingsSnapshotAsync();
        var schedule = Schedule(settings);
        if (!UpdatePolicy.ShouldCheck(request, schedule, clock.GetUtcNow()))
        {
            if (offer is not null && !CanInstall)
            {
                offer = null;
                Status = UpdateStatus.Rejected;
            }
            return false;
        }
        offer = null;
        Status = UpdateStatus.Checking;
        UpdateCheckResult result;
        UpdateInstallationState state = await VerifyRunningAsync(token);
        try
        {
            result = await service!.CheckAsync(request, schedule, state, token);
        }
        catch (OperationCanceledException) when (ownerCancellationRequested) { throw; }
        catch (Exception error)
        {
            if (CanCheck)
                await RecordCheckAsync(success: false);
            throw new IOException("Update check failed.", error);
        }
        if (result.Outcome is UpdateCheckOutcome.NotDue or UpdateCheckOutcome.Busy)
        {
            Status = UpdateStatus.Ready;
            return false;
        }
        bool success = result.Outcome is UpdateCheckOutcome.Available or UpdateCheckOutcome.CurrentOrRollback;
        if (!await RecordCheckAsync(success))
        {
            Status = UpdateStatus.Failed;
            return false;
        }
        token.ThrowIfCancellationRequested();
        if (result.Release is { } release && UpdatePolicy.Evaluate(release, state, clock.GetUtcNow()) != UpdateCheckOutcome.Available)
        {
            Status = UpdateStatus.Rejected;
            return false;
        }
        offer = result.Release;
        Status = result.Outcome switch
        {
            UpdateCheckOutcome.Available => UpdateStatus.Available,
            UpdateCheckOutcome.CurrentOrRollback => UpdateStatus.NoNewerRelease,
            _ => UpdateStatus.Rejected
        };
        return success;
    }

    private async ValueTask<bool> RecordCheckAsync(bool success)
    {
        var now = clock.GetUtcNow();
        await owner.UpdateSettingsAsync(settings =>
        {
            if (success)
            {
                settings.UpdatesLastCheckAt = now;
                settings.UpdatesLastFailureAt = null;
            }
            else
                settings.UpdatesLastFailureAt = now;
        });
        return await persist();
    }

    private UpdateCheckSchedule Schedule(SettingsSnapshot settings) => new(settings.UpdatesAutoCheck, startedAt,
        settings.UpdatesLastCheckAt, settings.UpdatesLastFailureAt);

    private async ValueTask<bool> InstallCoreAsync(CancellationToken token)
    {
        bool prepared = false;
        try
        {
            prepared = await InstallOfferAsync(token);
            return prepared;
        }
        finally
        {
            if (!prepared && CanCheck)
                await ReconcileRejectedInstallAsync();
        }
    }

    private async ValueTask<bool> InstallOfferAsync(CancellationToken token)
    {
        if (!CanInstall || !UpdatePolicy.ShouldInstallNow(UpdateRequest.Manual, false, eligibility()))
        {
            offer = null;
            Status = UpdateStatus.Rejected;
            return false;
        }
        var release = offer!;
        offer = null;
        Status = UpdateStatus.Installing;
        var state = await VerifyRunningAsync(token);
        var stage = await service!.StageAsync(release, UpdateRequest.Manual, false, state, token);
        try
        {
            token.ThrowIfCancellationRequested();
            if (!await persist())
            {
                Status = UpdateStatus.Failed;
                return false;
            }
            token.ThrowIfCancellationRequested();
            await VerifyRunningAsync(token);
            token.ThrowIfCancellationRequested();
            pendingMsi = stage;
            Status = UpdateStatus.ReadyToInstall;
            return true;
        }
        finally
        {
            try
            {
                if (pendingMsi != stage)
                    File.Delete(HostPath.InspectFile(stage.PackagePath).FullPath);
            }
            catch (IOException)
            {
                // Неудавшаяся очистка не меняет результат проверки пакета.
            }
        }
    }

    // Вызывается после остановки фоновой обработки и окончательного успешного сохранения владельцем.
    internal async Task<bool> StartPreparedMsiAsync()
    {
        if (pendingMsi is not { } stage)
            return true;
        pendingMsi = null;
        try
        {
            if (await msiHandoff!.StartAsync(stage, Running!).ConfigureAwait(false))
                return true;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Laywerty: MSI update handoff failed ({error.GetType().Name}).");
        }
        try { File.Delete(stage.PackagePath); }
        catch (IOException) { }
        return false;
    }

    public void CancelPending()
    {
        lock (gate)
        {
            ownerCancellationRequested = true;
            operation?.Cancel();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            ownerCancellationRequested = true;
            operation?.Cancel();
            network?.Dispose();
        }
    }
}
