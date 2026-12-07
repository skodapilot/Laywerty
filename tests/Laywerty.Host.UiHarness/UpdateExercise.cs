using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Laywerty.Services;
using Laywerty.Views;
using Laywerty.Core.Settings;
using Laywerty.Installation;
using Laywerty.Windows.Updates;
using HostProgram = Laywerty.Program;

namespace Laywerty.Host.UiHarness;

internal static class UpdateExercise
{
    private static readonly Uri Feed = new("https://release.example.test/skodapilot/Laywerty/releases/latest/download/Laywerty-update-x64.json");

    public static int Run(string[] args)
    {
        bool cancel = args[4] == "updates-cancel";
        bool competing = args[4] == "updates-competing";
        bool installNow = args[4] == "updates-now";
        string root = Directory.CreateDirectory(Path.Combine(args[0], Guid.NewGuid().ToString("N"))).FullName;
        string app = Directory.CreateDirectory(Path.Combine(root, "app")).FullName;
        string stage = Directory.CreateDirectory(Path.Combine(root, "stage")).FullName;
        string data = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
        var store = new SettingsStore(Path.Combine(data, "settings.json"));
        store.Save(new SwitcherSettings { ThemePreference = Enum.Parse<ThemePreference>(args[3]), UpdatesAutoInstall = true });
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var verifier = new UpdateManifestVerifier("Laywerty", "stable", Feed,
            [new Uri(Feed.GetLeftPart(UriPartial.Authority))], "local-gui", key.ExportSubjectPublicKeyInfo());
        var first = new InstalledRelease(786432, "0.12.0", Path.Combine(app, "Laywerty.exe"));
        var current = first;
        var second = first with { Build = 786433, Version = "0.12.1" };
        var offered = competing ? first with { Build = 786434, Version = "0.12.2" } : second;
        var (packageUri, package, envelope) = CreatePackage(key, offered);
        var transport = new FixtureTransport(packageUri, envelope, package, cancel,
            competing ? () => { current = second; return Task.CompletedTask; } : null);
        ProcessStartInfo? launched = null;
        var fixture = new HostMsiFixture(new HostUpdateTrust(verifier, stage), () => current, start =>
        {
            Assert.Equal(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), start.FileName);
            Assert.Equal(package, File.ReadAllBytes(start.ArgumentList[1]));
            Assert.False(store.Load().IsRuntimeEnabled);
            launched = start;
            current = offered;
            return true;
        }, (_, _) => { }, new Version(10, 0, 19044));
        string[] hostArgs = ["--data-directory", data, "--dictionary-directory", args[1], "--culture", args[2],
            "--no-system-input"];
        int result = HostProgram.Run(hostArgs, async host =>
        {
            try
            {
                await VerifyAsync(host, transport, store, root, first, cancel, competing, installNow);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                throw;
            }
        }, new HostUpdateFixture(first.ExecutablePath, transport, fixture), soundPlayer: _ => true);
        if (result == 0)
        {
            Assert.Equal(cancel ? first : second, current);
            Assert.Equal(!cancel && !competing, launched is not null);
            Assert.False(store.Load().IsRuntimeEnabled);
            Assert.Equal(cancel || competing ? 0 : 1, Directory.GetFiles(stage, "*.msi").Length);
            using var lease = Laywerty.Windows.Lifetime.SingleInstance.TryAcquire(HostOptions.Parse(hostArgs).InstanceName);
            Assert.NotNull(lease);
            Console.WriteLine($"Actual configured host update ({args[2]}, {args[3]}, now={installNow}, cancel={cancel}, competing={competing}): " +
                $"verified MSI build {current.Build}; owner saved and lease released; path {current.ExecutablePath}");
        }
        return result;
    }

    private static async Task VerifyAsync(HostSession host, FixtureTransport transport, SettingsStore store,
        string root, InstalledRelease first, bool cancel, bool competing, bool installNow)
    {
        var model = host.Model;
        var commands = host.Presentation.Commands;
        Assert.True(model.CanCheckForUpdates);
        Assert.False(model.CanInstallUpdate);
        Assert.Null(host.Presentation.CurrentSettingsWindow);
        host.Presentation.ShowSettings(SettingsPage.Updates);
        var settings = host.Presentation.CurrentSettingsWindow!;
        settings.Activate();
        await SettleAsync();
        Assert.True(settings.IsActive);
        Assert.False(settings.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "InstallUpdate").IsVisible);

        Click(settings, "CheckUpdates");
        await SettleAsync();
        await commands.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(model.CanInstallUpdate);
        Assert.Contains(competing ? "0.12.2" : "0.12.1", model.UpdatesStatus);
        Assert.DoesNotContain("(786", model.UpdatesStatus);
        Assert.NotNull(store.Load().UpdatesLastCheckAt);
        Assert.Single(transport.Requests);
        await commands.RunAsync(model.RunAutomaticUpdatesAsync); // Проверка: явное согласие равно false, сведения о простое и игре неизвестны.
        Assert.Single(transport.Requests);
        Assert.True(model.CanInstallUpdate);
        await ScrollAndCaptureAsync(settings, root, "available");

        Click(settings, "InstallUpdate");
        if (cancel)
        {
            await transport.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await SettleAsync();
            Assert.True(settings.GetVisualDescendants().OfType<ProgressBar>().Single(bar => bar.Name == "UpdateProgress").IsEffectivelyVisible);
            Assert.False(settings.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "CheckUpdates").IsVisible);
            Assert.False(settings.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "InstallUpdate").IsVisible);
            Assert.False(settings.FindControl<ProgressBar>("BusyProgress")!.IsVisible);
            await ScrollAndCaptureAsync(settings, root, "downloading");
            Assert.True(await host.RequestExitAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            return;
        }
        await SettleAsync();
        await commands.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(20));
        await SettleAsync();
        var desktop = Assert.IsAssignableFrom<IClassicDesktopStyleApplicationLifetime>(Application.Current!.ApplicationLifetime);
        Assert.True(competing ? model.UpdateRestartRequired : model.UpdateReadyToInstall);
        Assert.False(model.CanCheckForUpdates);
        Assert.False(model.CanInstallUpdate);
        Assert.Contains("0.12.0", model.UpdatesStatus);
        if (competing)
            Assert.Contains("0.12.1", model.UpdatesStatus);
        Assert.DoesNotContain("(786", model.UpdatesStatus);
        Assert.DoesNotContain(first.ExecutablePath, model.UpdatesStatus);
        Assert.Equal(2, transport.Requests.Count);
        if (competing)
            Assert.DoesNotContain(desktop.Windows, window => window.Name == "UpdateInstallConfirmationDialog");
        else
        {
            var confirmation = Assert.Single(desktop.Windows, window => window.Name == "UpdateInstallConfirmationDialog");
            Assert.Contains(confirmation.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == model.Strings.Get("InstallUpdateConfirmation"));
            await ScrollAndCaptureAsync(confirmation, root, "install-confirmation");
            Click(confirmation, installNow ? "InstallUpdateNow" : "InstallUpdateLater");
            if (installNow)
                return; // Само действие в диалоге должно завершить хост и запустить MSI.
            await SettleAsync();
            Assert.False(host.IsFinished);
            Assert.DoesNotContain(desktop.Windows, window => window.Name == "UpdateInstallConfirmationDialog");
            Assert.Contains(model.Strings.Get("UpdatePrepared"), model.UpdatesStatus);
        }
        Assert.Equal(model.Strings.Get(competing ? "ExitToRestart" : "Exit"),
            AutomationProperties.GetName(settings.FindControl<Button>("Exit")!));
        await ScrollAndCaptureAsync(settings, root, "restart-required");
        if (!competing)
        {
            string settingsPath = Path.Combine(root, "data", "settings.json");
            byte[] saved = File.ReadAllBytes(settingsPath);
            File.WriteAllText(settingsPath, "Invalid settings fixture");
            try
            {
                Assert.False(await host.RequestExitAsync().WaitAsync(TimeSpan.FromSeconds(20)));
                Assert.False(host.IsFinished);
                Assert.True(model.UpdateReadyToInstall);
            }
            finally { File.WriteAllBytes(settingsPath, saved); }
        }
        Assert.True(await host.RequestExitAsync().WaitAsync(TimeSpan.FromSeconds(20)));
    }

    private static void Click(Window window, string name)
    {
        var button = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);
        Assert.True(button.IsEnabled);
        ((IInvokeProvider)ControlAutomationPeer.CreatePeerForElement(button)).Invoke();
    }

    private static async Task SettleAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        await Task.Delay(80);
    }

    private static async Task ScrollAndCaptureAsync(Window window, string root, string name)
    {
        var scroll = window.GetVisualDescendants().OfType<ScrollViewer>()
            .FirstOrDefault(viewer => viewer.IsVisible && viewer.Extent.Height > viewer.Viewport.Height);
        if (scroll is not null)
            scroll.Offset = new Vector(0, 430);
        await SettleAsync();
        using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(window.ClientSize, 1), new Vector(96, 96));
        bitmap.Render(window);
        bitmap.Save(Path.Combine(root, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    private static (Uri Uri, byte[] Package, byte[] Envelope) CreatePackage(ECDsa key, InstalledRelease release)
    {
        byte[] package = System.Text.Encoding.UTF8.GetBytes($"Fixture for GUI lifecycle {release.Version}");
        Uri packageUri = new(Feed, $"/skodapilot/Laywerty/releases/download/v{release.Version}/Laywerty-{release.Version}-x64.msi");
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 2, product = "Laywerty", platform = "windows-x64", channel = "stable",
            packageFormat = "msi", build = release.Build, version = release.Version, minimumWindowsVersion = "10.0.19044",
            publishedAt = DateTimeOffset.UtcNow.AddMinutes(-1).ToString("yyyy-MM-ddTHH:mm:ssZ"),
            validUntil = DateTimeOffset.UtcNow.AddHours(1).ToString("yyyy-MM-ddTHH:mm:ssZ"),
            packageUri = packageUri.AbsoluteUri, size = package.Length,
            sha256 = Convert.ToHexString(SHA256.HashData(package))
        });
        return (packageUri, package, JsonSerializer.SerializeToUtf8Bytes(new
        {
            keyId = "local-gui", manifestBase64 = Convert.ToBase64String(payload),
            signature = Convert.ToBase64String(key.SignData(payload, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
        }));
    }

    private sealed class FixtureTransport(Uri packageUri, byte[] envelope, byte[] package, bool cancel,
        Func<Task>? beforePackageOpen) : IUpdateTransport
    {
        public List<Uri> Requests { get; } = [];
        public TaskCompletionSource Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async ValueTask<UpdateTransportResponse> OpenAsync(Uri uri, CancellationToken cancellationToken)
        {
            Requests.Add(uri);
            if (uri == Feed)
                return new(uri, new MemoryStream(envelope));
            Assert.Equal(packageUri, uri);
            if (beforePackageOpen is not null)
                await beforePackageOpen();
            if (cancel)
            {
                Blocked.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            return new(uri, new MemoryStream(package));
        }
    }
}
