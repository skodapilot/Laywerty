using System.Globalization;
using Laywerty.Resources;
using Laywerty.Services;
using Laywerty.ViewModels;
using Laywerty.Core.Settings;
using Laywerty.Windows.Layouts;
using Laywerty.Windows.Lifetime;
using Laywerty.Core;
using Laywerty.Core.Detection;
using Laywerty.Windows.SystemInput;
using Microsoft.Win32;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;

namespace Laywerty.Host.Tests;

public sealed class HostTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "Laywerty.HostTests", Guid.NewGuid().ToString("N"));
    private string DefaultFixtureRoot => directory + "-default";

    private HostOptions ParseOptions(string[] args) => HostOptions.Parse(args, DefaultFixtureRoot);

    [Fact]
    public void DefaultDataDirectoryUsesOsotecFolder()
    {
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "osoTEC", "Laywerty"), HostOptions.DefaultDataDirectory);
    }

    [Fact]
    public void SystemInputIsOnByDefaultAndTheLastSwitchWins()
    {
        Assert.True(ParseOptions([]).EnableSystemInput);
        Assert.True(ParseOptions(["--system-input"]).EnableSystemInput);
        Assert.False(ParseOptions(["--no-system-input"]).EnableSystemInput);
        Assert.False(ParseOptions(["--system-input", "--no-system-input"]).EnableSystemInput);
        Assert.True(ParseOptions(["--no-system-input", "--system-input"]).EnableSystemInput);
        Assert.Throws<ArgumentException>(() => ParseOptions(["--system-input=no"]));
    }

    [Theory]
    [InlineData(true, false, true, true)]
    [InlineData(false, false, true, false)]
    [InlineData(true, true, true, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, null, true, false)]
    public void BackgroundInputArmsOnlyWhenEnabledForARegularInteractiveUser(bool enabled, bool? elevated,
        bool interactive, bool expected)
    {
        Assert.Equal(expected, HostSession.ArmsBackgroundInput(enabled, elevated, interactive));
    }

    private HostOptions Options()
    {
        Directory.CreateDirectory(directory);
        DictionaryPackFixture.WriteBase(directory);
        return ParseOptions(["--data-directory", directory, "--dictionary-directory", directory, "--culture", "ru-RU"]);
    }

    [Fact]
    public void ExplicitDataDirectoryIsIsolatedAndCultureIsSelected()
    {
        var options = Options();
        Assert.Equal(directory, options.DataDirectory);
        Assert.Equal(directory, options.DictionaryDirectory);
        Assert.Equal("ru-RU", options.Culture.Name);
        Assert.True(options.IsIsolated);
        Assert.Throws<ArgumentException>(() => ParseOptions(["--unknown"]));
        Assert.Throws<ArgumentException>(() => ParseOptions(["--data-directory", "relative"]));
    }

    [Fact]
    public void PackagedDictionariesAreUsedOnlyWhenTheUserPackIsAbsent()
    {
        Directory.CreateDirectory(directory);
        string supplied = Path.Combine(directory, "installed", "Dictionaries");
        Directory.CreateDirectory(supplied);
        DictionaryPackFixture.WriteBase(supplied);
        string data = Path.Combine(directory, "data");
        string personal = Path.Combine(data, "Dictionaries");

        var installed = HostOptions.Parse([], data, supplied);
        Assert.Equal(supplied, installed.DictionaryDirectory);
        Assert.True(installed.UsesStandardDictionaryLocation);
        Assert.False(HostOptions.Parse([], data, supplied, installed: false).UsesStandardDictionaryLocation);

        Directory.CreateDirectory(personal);
        File.WriteAllText(Path.Combine(personal, "base.lwdpack"), "invalid");
        // Пользовательский пакет проверяется первым, даже если повреждён.
        Assert.Equal(personal, HostOptions.Parse([], data, supplied).DictionaryDirectory);
        DictionaryPackFixture.WriteBase(personal, "custom\n", "слово\n");
        Assert.Equal(personal, HostOptions.Parse([], data, supplied).DictionaryDirectory);
        Assert.Equal(supplied, HostOptions.Parse(["--dictionary-directory", supplied], data,
            supplied).DictionaryDirectory);

        string isolated = Path.Combine(directory, "isolated");
        var testHost = HostOptions.Parse(["--data-directory", isolated], data, supplied);
        Assert.Equal(Path.Combine(isolated, "Dictionaries"), testHost.DictionaryDirectory);
        Assert.False(testHost.UsesStandardDictionaryLocation);
    }

    [Fact]
    public async Task DamagedUserDictionaryFallsBackToPackagedDictionary()
    {
        string packaged = Directory.CreateDirectory(Path.Combine(directory, "installed")).FullName;
        DictionaryPackFixture.WriteBase(packaged);
        string data = Path.Combine(directory, "data");
        string personal = Directory.CreateDirectory(Path.Combine(data, "Dictionaries")).FullName;
        string path = Path.Combine(personal, "base.lwdpack");
        File.WriteAllText(path, "invalid");
        var options = HostOptions.Parse([], data, packaged);

        var owner = await HostData.LoadAsync(options);

        Assert.True(owner.HasBaseDictionary);
        Assert.Equal("invalid", File.ReadAllText(path));
        var us = new LayoutDescriptor(LayoutProjection.UsId, "English", Language.English, LayoutSupport.Supported);
        var ru = new LayoutDescriptor(LayoutProjection.RussianId, "Russian", Language.Russian, LayoutSupport.Supported);
        Assert.Equal(new CorrectedWord("привет", ru.Id, true, false),
            owner.PublishedInput.Decision.EvaluateBoundary("ghbdtn", us, ru, null));
    }

    [Fact]
    public void EquivalentNormalPathSpellingsUseTheSameLease()
    {
        var options = Options();
        var equivalent = ParseOptions(["--data-directory", directory.ToUpperInvariant() + "\\.\\",
            "--dictionary-directory", directory.Replace('\\', '/')]);
        Assert.Equal(options.InstanceName, equivalent.InstanceName);
        using var lease = SingleInstance.TryAcquire(options.InstanceName);
        Assert.NotNull(lease);
        Assert.Null(SingleInstance.TryAcquire(equivalent.InstanceName));
        var distinct = ParseOptions(["--data-directory", Path.Combine(directory, "another"),
            "--dictionary-directory", directory]);
        using var otherLease = SingleInstance.TryAcquire(distinct.InstanceName);
        Assert.NotNull(otherLease);
    }

    [Fact]
    public void StartupRejectsReparsePointInDataDirectory()
    {
        Options();
        string alias = CreateJunction();
        try
        {
            Assert.Throws<IOException>(() => ParseOptions(["--data-directory", Path.Combine(alias, "child"),
                "--dictionary-directory", directory]));
        }
        finally { Directory.Delete(alias); }
    }

    [Fact]
    public void StartupRejectsReparsePointInDictionaryDirectory()
    {
        Options();
        string alias = CreateJunction();
        try
        {
            Assert.Throws<IOException>(() => ParseOptions(["--data-directory", directory,
                "--dictionary-directory", alias]));
        }
        finally { Directory.Delete(alias); }
    }

    [Fact]
    public async Task TransferRejectsReparseDirectoryWithoutChangingOwnedFiles()
    {
        Options();
        string alias = CreateJunction();
        try
        {
            var options = ParseOptions(["--data-directory", Path.Combine(directory, "owned"),
                "--dictionary-directory", directory]);
            string owned = Path.Combine(options.DataDirectory, "settings.json");
            File.WriteAllText(owned, "original");
            var files = new HostFiles(options, (_, _) => ValueTask.FromResult<string?>(Path.Combine(alias, "settings.json")));
            await Assert.ThrowsAsync<IOException>(async () => await files.WriteBackupAsync("{}"));
            Assert.Equal("original", File.ReadAllText(owned));
        }
        finally { Directory.Delete(alias); }
    }

    [Fact]
    public void IsolatedRootsCannotOverlapDefaultFixtureRoot()
    {
        Directory.CreateDirectory(directory);
        string defaultRoot = Path.Combine(directory, "default");
        string corpus = Path.Combine(directory, "corpus");
        string isolated = Path.Combine(directory, "isolated");
        Directory.CreateDirectory(defaultRoot);
        Directory.CreateDirectory(corpus);
        var normal = HostOptions.Parse([], defaultRoot);
        Assert.False(normal.IsIsolated);
        Assert.Equal("Desktop", normal.InstanceName);
        Assert.Equal(defaultRoot, normal.DataDirectory);
        Assert.Throws<ArgumentException>(() => HostOptions.Parse(["--data-directory", defaultRoot.ToUpperInvariant() + "\\.",
            "--dictionary-directory", corpus], defaultRoot));
        Assert.Throws<ArgumentException>(() => HostOptions.Parse(["--data-directory", Path.Combine(defaultRoot, "child"),
            "--dictionary-directory", corpus], defaultRoot));
        Assert.Throws<ArgumentException>(() => HostOptions.Parse(["--data-directory", directory,
            "--dictionary-directory", corpus], defaultRoot));
        Assert.Throws<ArgumentException>(() => HostOptions.Parse(["--data-directory", isolated,
            "--dictionary-directory", defaultRoot], defaultRoot));
        var options = HostOptions.Parse(["--data-directory", isolated, "--dictionary-directory", corpus], defaultRoot);
        Directory.CreateDirectory(isolated);
        options.VerifyDirectories();
        Assert.Equal(options.InstanceName, HostOptions.Parse(["--data-directory", isolated.ToUpperInvariant(),
            "--dictionary-directory", corpus], defaultRoot).InstanceName);
    }

    [Theory]
    [InlineData("child.")]
    [InlineData("child ")]
    public void AmbiguousDirectoryComponentsAreRejected(string component)
    {
        Options();
        Assert.Throws<IOException>(() => ParseOptions(["--data-directory", Path.Combine(directory, component),
            "--dictionary-directory", directory]));
    }

    [Fact]
    public async Task ReparseDirectoryIntroducedAfterParsingPreventsLoad()
    {
        Options();
        string link = Path.Combine(directory, "linked");
        var options = ParseOptions(["--data-directory", link, "--dictionary-directory", directory]);
        Assert.Equal(link, CreateJunction());
        try
        {
            await Assert.ThrowsAsync<IOException>(() => HostData.LoadAsync(options));
            Assert.False(File.Exists(Path.Combine(directory, "owned", "settings.json")));
        }
        finally { Directory.Delete(link); }
    }

    private string CreateJunction()
    {
        // Используется только временный каталог самого теста. Для создания соединений каталогов Windows не
        // требуется включать режим разработчика.
        string target = Path.Combine(directory, "owned");
        Directory.CreateDirectory(target);
        string link = Path.Combine(directory, "linked");
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        Assert.True(process.WaitForExit(10_000));
        Assert.Equal(0, process.ExitCode);
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
        return link;
    }

    [Fact]
    public async Task StartupIgnoresStoredPauseAndLeavesTheFileUntouched()
    {
        var options = Options();
        var path = Path.Combine(directory, "settings.json");
        var store = new SettingsStore(path);
        store.Save(new SwitcherSettings(isAutoSwitchEnabled: false)
        {
            IsRuntimeEnabled = true,
            UseTechnicalVocabulary = true,
            UseSpellingEvidence = true,
            IsManualLayoutInProtectedFieldsEnabled = true,
            IsPerAppLayoutEnabled = true,
            AppProfiles = new() { ["editor.exe"] = new(true, false, false) },
            ManualLayoutOverrides = new() { ["editor.exe"] = "windows:us" },
            UpdatesAutoCheck = true,
            IsAutoStartEnabled = true
        });
        var document = JsonNode.Parse(File.ReadAllText(path))!;
        document["settings"]!["resumeAt"] = "2026-12-05T12:34:56+00:00";
        File.WriteAllText(path, document.ToJsonString());
        byte[] before = File.ReadAllBytes(path);

        var owner = await HostData.LoadAsync(options);
        Assert.False(owner.IsAutoSwitchEnabled);
        Assert.True(owner.PublishedSettings.UseTechnicalVocabulary);
        Assert.False(owner.PublishedSettings.UseSpellingEvidence);
        Assert.False(owner.PublishedSettings.IsManualLayoutInProtectedFieldsEnabled);
        Assert.False(owner.PublishedSettings.IsPerAppLayoutEnabled);
        Assert.Empty(owner.PublishedSettings.AppProfiles);
        Assert.Empty(owner.PublishedSettings.ManualLayoutOverrides);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Null(store.Load().ResumeAt);
        await owner.SaveAsync();
        Assert.False(store.Load().IsRuntimeEnabled);
        Assert.Empty(store.Load().AppProfiles);
        Assert.True(store.Load().UpdatesAutoCheck);
    }

    [Theory]
    [InlineData("settings.json")]
    [InlineData("learned-words.json")]
    [InlineData("personal-frequency.json")]
    public async Task RejectedLocalDataIsPreservedAndStartupCanSave(string name)
    {
        var options = Options();
        string path = Path.Combine(directory, name);
        byte[] original = [1, 2, 3];
        File.WriteAllBytes(path, original);
        var owner = await HostData.LoadAsync(options);
        Assert.True(owner.RecoveredLocalData);
        Assert.False(owner.HasSessionOnlyData);
        string preserved = Assert.Single(Directory.GetFiles(directory, name + ".*.recovery"));
        Assert.Equal(original, File.ReadAllBytes(preserved));
        await owner.UpdateSettingsAsync(settings => settings.IsAutoSwitchEnabled = false);
        await owner.SaveAsync();
        Assert.False((await HostData.LoadAsync(options)).IsAutoSwitchEnabled);
        Assert.Equal(original, File.ReadAllBytes(preserved));
    }

    [Theory]
    [InlineData("settings.json")]
    [InlineData("learned-words.json")]
    [InlineData("personal-frequency.json")]
    public async Task UnsupportedLocalDataIsPreserved(string name)
    {
        var options = Options();
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, """{"formatVersion":999}""");
        byte[] original = File.ReadAllBytes(path);

        var owner = await HostData.LoadAsync(options);

        Assert.True(owner.RecoveredLocalData);
        Assert.Equal(original, File.ReadAllBytes(Assert.Single(Directory.GetFiles(directory, name + ".*.recovery"))));
        await owner.SaveAsync();
    }

    [Fact]
    public async Task LockedSettingsAllowSessionAndExitWithoutChangingOriginal()
    {
        var options = Options();
        string path = Path.Combine(directory, "settings.json");
        new SettingsStore(path).Save(new SwitcherSettings(false));
        byte[] original = File.ReadAllBytes(path);
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var owner = await HostData.LoadAsync(options);
            Assert.True(owner.HasSessionOnlyData);
            Assert.False(owner.PublishedSettings.IsLearningEnabled);
            Assert.True(owner.IsAutoSwitchEnabled);
            using var model = new SettingsViewModel(owner, new WindowsApplicationServices(new WindowsLayoutService(), null),
                new NoFiles(), new InlineDispatcher(), new UiStrings(CultureInfo.GetCultureInfo("en")));
            Assert.True(await model.RefreshAsync());
            Assert.False(await model.SetToggleAsync(SettingToggle.AutoSwitch, false));
            Assert.Equal(model.Strings.Get("LocalDataSessionOnly"), model.Message);
            Assert.True(await model.StopAsync());
        }
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(directory, "settings.json.*.recovery"));
    }

    [Fact]
    public async Task HostKeepsRuntimeAvailableWhenSpellingDataMissing()
    {
        var owner = await HostData.LoadAsync(Options());
        await owner.UpdateSettingsAsync(settings => settings.IsTypoCorrectionEnabled = true);
        var snapshot = await owner.GetSettingsSnapshotAsync();
        Assert.True(snapshot.IsTypoCorrectionEnabled);
        Assert.False(snapshot.IsEnglishTypoCorrectionAvailable);
        Assert.False(snapshot.IsRussianTypoCorrectionAvailable);
    }

    [Fact]
    public async Task LearningRequiresConsentAndPersistsCorrectionException()
    {
        var options = Options();
        var owner = await HostData.LoadAsync(options);
        var undo = new BackgroundLearningFeedback(BackgroundLearningKind.RevertedCorrection,
            new("teh", Language.English), new("the", Language.English));
        Assert.False(owner.PublishedSettings.IsLearningEnabled);
        Assert.False(owner.ApplyLearningFeedback(undo));
        Assert.Empty(owner.PublishedSettings.AutoLearned);

        await owner.UpdateSettingsAsync(settings => settings.IsLearningEnabled = true);
        Assert.True(owner.ApplyLearningFeedback(undo));
        Assert.Equal("the", owner.PublishedSettings.AutoLearned["teh"]);
        await owner.SaveAsync();

        var reloaded = await HostData.LoadAsync(options);
        Assert.True(reloaded.PublishedSettings.IsLearningEnabled);
        Assert.Equal("the", reloaded.PublishedSettings.AutoLearned["teh"]);
    }

    [Fact]
    public async Task LearningUsesManualAndFrequencyStores()
    {
        var options = Options();
        DictionaryPackFixture.WriteBase(directory,
            "hello\nhellos\nhelloing\nhelloed\nhelloer\nhelloish\nhelloworld\nhelloster\nworld\n");
        var owner = await HostData.LoadAsync(options);
        await owner.UpdateSettingsAsync(settings => settings.IsLearningEnabled = true);
        var manual = new BackgroundLearningFeedback(BackgroundLearningKind.ManualCorrection,
            new("руддщ", Language.Russian), new("hello", Language.English));
        Assert.True(owner.ApplyLearningFeedback(manual));
        Assert.True(owner.ApplyLearningFeedback(manual));

        var use = new BackgroundLearningFeedback(BackgroundLearningKind.CompletedWord,
            new("helllo", Language.English), new("рудддщ", Language.Russian));
        for (int i = 0; i < 5; i++)
            owner.ApplyLearningFeedback(use);

        var vocabulary = (await owner.GetSettingsSnapshotAsync()).Vocabulary;
        Assert.Equal(2, Assert.Single(vocabulary, row => row.Word == "hello").ManualCount);
        Assert.Equal(5, Assert.Single(vocabulary, row => row.Word == "helllo").AutomaticCount);
        var us = new LayoutDescriptor(LayoutProjection.UsId, "English", Language.English, LayoutSupport.Supported);
        var ru = new LayoutDescriptor(LayoutProjection.RussianId, "Russian", Language.Russian, LayoutSupport.Supported);
        Assert.Equal(new CorrectedWord("helllo", us.Id, true, true),
            owner.PublishedInput.Decision.EvaluateBoundary("рудддщ", ru, us, null));
    }

    [Fact]
    public async Task PromotedManualWordIsAvailableForInstantDecisions()
    {
        var owner = await HostData.LoadAsync(Options());
        await owner.UpdateSettingsAsync(settings => settings.IsLearningEnabled = true);
        var manual = new BackgroundLearningFeedback(BackgroundLearningKind.ManualCorrection,
            new("тщмуд", Language.Russian), new("novel", Language.English));
        var us = new LayoutDescriptor(LayoutProjection.UsId, "English", Language.English, LayoutSupport.Supported);
        var ru = new LayoutDescriptor(LayoutProjection.RussianId, "Russian", Language.Russian, LayoutSupport.Supported);
        Assert.Null(owner.PublishedInput.Decision.EvaluateInstant("тщмуд", ru, us, null, 5));
        Assert.True(owner.ApplyLearningFeedback(manual));
        Assert.Null(owner.PublishedInput.Decision.EvaluateInstant("тщмуд", ru, us, null, 5));
        Assert.True(owner.ApplyLearningFeedback(manual));
        var result = owner.PublishedInput.Decision.EvaluateInstant("тщмуд", ru, us, null, 5);

        Assert.Equal(new CorrectedWord("novel", us.Id, true, true), result);
        await owner.UpdateSettingsAsync(settings => settings.IsLearningEnabled = false);
        Assert.Null(owner.PublishedInput.Decision.EvaluateInstant("тщмуд", ru, us, null, 5));
    }

    [Fact]
    public async Task HostKeepsOtherLanguageWhenSpellingFileIsNotOrdinary()
    {
        var options = Options();
        string spelling = Directory.CreateDirectory(Path.Combine(directory, "Spelling")).FullName;
        foreach (string file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Spelling")))
        {
            if (Path.GetFileName(file) != "en_GB.aff")
                File.Copy(file, Path.Combine(spelling, Path.GetFileName(file)));
        }
        Directory.CreateDirectory(Path.Combine(spelling, "en_GB.aff"));

        var owner = await HostData.LoadAsync(options);
        var snapshot = await owner.GetSettingsSnapshotAsync();
        Assert.False(snapshot.IsEnglishTypoCorrectionAvailable);
        Assert.True(snapshot.IsRussianTypoCorrectionAvailable);
    }

    [Fact]
    public async Task HostPublishesTypoCorrectionChangesWithoutRestart()
    {
        var options = Options();
        if (Environment.GetEnvironmentVariable("LAYWERTY_DICTIONARY_DIRECTORY") is { } baseDictionaries)
        {
            DictionaryPackFixture.WriteBase(directory,
                File.ReadAllText(Path.Combine(baseDictionaries, "en_US.txt")),
                File.ReadAllText(Path.Combine(baseDictionaries, "ru_RU.txt")));
        }
        string spelling = Directory.CreateDirectory(Path.Combine(directory, "Spelling")).FullName;
        foreach (string file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Spelling")))
            File.Copy(file, Path.Combine(spelling, Path.GetFileName(file)));

        var owner = await HostData.LoadAsync(options);
        var us = new LayoutDescriptor(LayoutProjection.UsId, "English", Language.English, LayoutSupport.Supported);
        var ru = new LayoutDescriptor(LayoutProjection.RussianId, "Russian", Language.Russian, LayoutSupport.Supported);
        var snapshot = await owner.GetSettingsSnapshotAsync();
        Assert.True(snapshot.IsEnglishTypoCorrectionAvailable);
        Assert.True(snapshot.IsRussianTypoCorrectionAvailable);
        Assert.Null(owner.CreateSystemInputDecision(owner.PublishedSettings)
            .EvaluateBoundary("teh", us, ru, Language.English));

        await owner.UpdateSettingsAsync(settings => settings.IsTypoCorrectionEnabled = true);
        var decision = owner.CreateSystemInputDecision(owner.PublishedSettings);
        Assert.Equal(new CorrectedWord("the", us.Id, false, false),
            decision.EvaluateBoundary("teh", us, ru, Language.English));
        Assert.Equal(new CorrectedWord("привет", ru.Id, false, false),
            decision.EvaluateBoundary("првиет", ru, us, Language.Russian));
        Assert.Equal(new CorrectedWord("пожалуйста", ru.Id, false, false),
            decision.EvaluateBoundary("пожалуста", ru, us, Language.Russian));
        Assert.Equal(new CorrectedWord("сегодня", ru.Id, false, false),
            decision.EvaluateBoundary("севодня", ru, us, Language.Russian));
        Assert.Equal(new CorrectedWord("receive", us.Id, false, false),
            decision.EvaluateBoundary("recieve", us, ru, Language.English));

        await owner.UpdateSettingsAsync(settings => settings.IsTypoCorrectionEnabled = false);
        Assert.Null(owner.CreateSystemInputDecision(owner.PublishedSettings)
            .EvaluateBoundary("teh", us, ru, Language.English));
    }

    [Fact]
    public async Task ExplicitAutoSwitchToggleAndPreviewUseLiveIndependentPreferences()
    {
        var options = Options();
        var layouts = new WindowsLayoutService();
        var owner = await HostData.LoadAsync(options);
        var calls = new List<string>();
        using var sound = new WindowsSoundService(alias => { calls.Add(alias); return true; });
        var services = new WindowsApplicationServices(layouts, null, sound: sound);
        var files = new HostFiles(options, (_, _) => ValueTask.FromResult<string?>(Path.Combine(directory, "sound-backup.json")));
        using var model = new SettingsViewModel(owner, services, files, new InlineDispatcher(),
            new UiStrings(CultureInfo.GetCultureInfo("ru")));
        Assert.True(await model.RefreshAsync());
        Assert.Empty(calls);
        Assert.True(await model.SetSoundAsync("Glass"));
        Assert.True(await model.SetToggleAsync(SettingToggle.AutoSwitch, false));
        await sound.PendingPlayback;
        Assert.Equal(["SystemAsterisk"], calls);
        Assert.True(await model.SetToggleAsync(SettingToggle.AutoSwitch, false));
        await sound.PendingPlayback;
        Assert.Single(calls);
        Assert.True(await model.SetToggleAsync(SettingToggle.Sound, false));
        Assert.True(await model.SetToggleAsync(SettingToggle.AutoSwitch, true));
        await sound.PendingPlayback;
        Assert.Single(calls);
        Assert.True(await model.PreviewSoundAsync("OldSound"));
        Assert.Equal(["SystemAsterisk", "SystemDefault"], calls);
        Assert.True(await model.PreviewSoundAsync("None"));
        Assert.Equal(model.Strings.Get("SoundPreviewSilent"), model.Message);
        Assert.Equal(2, calls.Count);
        Assert.Equal("Glass", model.Settings!.LayoutSoundName);
        Assert.Equal("Glass", new SettingsStore(Path.Combine(directory, "settings.json")).Load().LayoutSoundName);

        // Реальный импорт и изменения состояния внутреннего режима не являются явным переключением
        // автокоррекции и не воспроизводят звук.
        Assert.True(await model.SetToggleAsync(SettingToggle.Sound, true));
        Assert.True(await model.ExportBackupAsync(true));
        Assert.True(await model.SetToggleAsync(SettingToggle.AutoSwitch, false));
        await sound.PendingPlayback;
        Assert.Equal(["SystemAsterisk", "SystemDefault", "SystemAsterisk"], calls);
        Assert.True(await model.ImportBackupAsync(true));
        Assert.True(model.IsAutoSwitchEnabled);
        Assert.True(await model.StopAsync());
        await sound.PendingPlayback;
        Assert.Equal(3, calls.Count);
        // Неудачное сохранение не должно сообщать об успешном явном переключении или звуке.
        File.WriteAllBytes(Path.Combine(directory, "settings.json"), [255, 1, 2]);
        Assert.False(await model.SetToggleAsync(SettingToggle.AutoSwitch, false));
        await sound.PendingPlayback;
        Assert.Equal(3, calls.Count);
    }

    [Fact]
    public async Task ExplicitRegistrationMustBeConfirmedBeforeSavingPreference()
    {
        var options = Options();
        var layouts = new WindowsLayoutService();
        var owner = await HostData.LoadAsync(options);
        var registration = new Registration();
        var services = new WindowsApplicationServices(layouts,
            new AutoStartService(Path.Combine(directory, "app.exe"), registration));
        using var model = new SettingsViewModel(owner, services, new NoFiles(), new InlineDispatcher(),
            new UiStrings(CultureInfo.GetCultureInfo("en")));
        await model.RefreshAsync();
        Assert.Equal(0, registration.Writes);
        registration.Reject = true;
        Assert.False(await model.SetToggleAsync(SettingToggle.AutoStart, true));
        Assert.False((await owner.GetSettingsSnapshotAsync()).IsAutoStartEnabled);
        registration.Reject = false;
        Assert.True(await model.SetToggleAsync(SettingToggle.AutoStart, true));
        Assert.True(new SettingsStore(Path.Combine(directory, "settings.json")).Load().IsAutoStartEnabled);
        Assert.True(await model.SetToggleAsync(SettingToggle.AutoStart, false));
        Assert.False(new SettingsStore(Path.Combine(directory, "settings.json")).Load().IsAutoStartEnabled);
        Assert.Null(registration.Value);
        registration.FailRead = true;
        Assert.False(await model.SetToggleAsync(SettingToggle.AutoStart, true));
        Assert.Equal(AutoStartRegistrationState.Unknown, model.AutoStartState);
        Assert.False(new SettingsStore(Path.Combine(directory, "settings.json")).Load().IsAutoStartEnabled);
        Assert.Equal(model.Strings.Get("OperationFailed"), model.Message);
    }

    [Fact]
    public async Task MissingBasePackLeavesSettingsAvailable()
    {
        var options = Options();
        var path = Path.Combine(directory, "settings.json");
        var store = new SettingsStore(path);
        store.Save(new SwitcherSettings(isAutoSwitchEnabled: false));
        byte[] before = File.ReadAllBytes(path);
        File.Delete(Path.Combine(directory, "base.lwdpack"));
        File.WriteAllText(Path.Combine(directory, "en_US.txt"), "hello\n");
        File.WriteAllText(Path.Combine(directory, "ru_RU.txt"), "привет\n");
        var owner = await HostData.LoadAsync(options);
        Assert.False(owner.HasBaseDictionary);
        Assert.False(owner.IsAutoSwitchEnabled);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.False(store.Load().IsAutoSwitchEnabled);
    }

    [Theory]
    [InlineData("привет\nмир\n", "hello\nworld\n")]
    [InlineData("1234\n!@#$\n", "привет\nмир\n")]
    [InlineData("hello\nworld\n", "1234\n!@#$\n")]
    [InlineData("hеllo\nwоrld\n", "привет\nмир\n")]
    public async Task UnusableDictionaryEvidenceLeavesSettingsAvailable(string english, string russian)
    {
        var options = Options();
        var store = new SettingsStore(Path.Combine(directory, "settings.json"));
        store.Save(new SwitcherSettings(false, DateTimeOffset.UtcNow.AddMinutes(-1)));
        byte[] original = File.ReadAllBytes(Path.Combine(directory, "settings.json"));
        DictionaryPackFixture.WriteBase(directory, english, russian);
        var owner = await HostData.LoadAsync(options);
        Assert.False(owner.HasBaseDictionary);
        Assert.False(owner.IsAutoSwitchEnabled);
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(directory, "settings.json")));
    }

    [Fact]
    public async Task NormalizedLanguageEvidenceAcceptsLocalDictionariesWithOtherCorpusEntries()
    {
        var options = Options();
        DictionaryPackFixture.WriteBase(directory, "  HELLO  \n1234\n", "  ПРИВЕТ  \n1234\n");
        var owner = await HostData.LoadAsync(options);
        Assert.True(owner.IsAutoSwitchEnabled);
    }

    [Fact]
    public async Task TechnicalPackChangesBoundaryOnlyAndPublishesWithoutRestart()
    {
        var options = Options();
        DictionaryPackFixture.WriteTechnical(directory, "nullability", "архитектура", "async");
        var owner = await HostData.LoadAsync(options);
        var us = new LayoutDescriptor(LayoutProjection.UsId, "English", Language.English, LayoutSupport.Supported);
        var ru = new LayoutDescriptor(LayoutProjection.RussianId, "Russian", Language.Russian, LayoutSupport.Supported);
        var before = owner.PublishedInput.Decision;
        Assert.True((await owner.GetSettingsSnapshotAsync()).IsTechnicalVocabularyAvailable);
        const string input = "fh[bntrnehf";
        Assert.Null(before.EvaluateBoundary(input, us, ru, Language.English));

        await owner.UpdateSettingsAsync(settings => settings.UseTechnicalVocabulary = true);
        var after = owner.PublishedInput.Decision;
        Assert.Null(before.EvaluateBoundary(input, us, ru, Language.English));
        Assert.Equal(new CorrectedWord("архитектура", ru.Id, true, false),
            after.EvaluateBoundary(input, us, ru, Language.English));
        Assert.Equal(before.EvaluateInstant(input, us, ru, null, input.Length),
            after.EvaluateInstant(input, us, ru, null, input.Length));
        Assert.Equal(before.EvaluateManual(input, us, ru, null), after.EvaluateManual(input, us, ru, null));
        await owner.SaveAsync();
        Assert.True((await HostData.LoadAsync(options)).PublishedSettings.UseTechnicalVocabulary);
    }

    [Fact]
    public async Task DamagedTechnicalPackLeavesBaseCorrectionAvailable()
    {
        var options = Options();
        File.WriteAllText(Path.Combine(directory, "technical.lwdpack"), "invalid");
        var owner = await HostData.LoadAsync(options);
        await owner.UpdateSettingsAsync(settings => settings.UseTechnicalVocabulary = true);
        Assert.False((await owner.GetSettingsSnapshotAsync()).IsTechnicalVocabularyAvailable);
        var us = new LayoutDescriptor(LayoutProjection.UsId, "English", Language.English, LayoutSupport.Supported);
        var ru = new LayoutDescriptor(LayoutProjection.RussianId, "Russian", Language.Russian, LayoutSupport.Supported);
        Assert.Equal(new CorrectedWord("привет", ru.Id, true, false),
            owner.PublishedInput.Decision.EvaluateBoundary("ghbdtn", us, ru, null));
        Assert.Null(owner.PublishedInput.Decision.EvaluateBoundary("fh[bntrnehf", us, ru, Language.English));
    }

    [Fact]
    public async Task SuppliedTechnicalPackIsLoadedByHost()
    {
        var options = Options();
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Dictionaries", "technical.lwdpack"),
            Path.Combine(directory, "technical.lwdpack"));
        var owner = await HostData.LoadAsync(options);
        await owner.UpdateSettingsAsync(settings => settings.UseTechnicalVocabulary = true);
        Assert.True((await owner.GetSettingsSnapshotAsync()).IsTechnicalVocabularyAvailable);
        var us = new LayoutDescriptor(LayoutProjection.UsId, "English", Language.English, LayoutSupport.Supported);
        var ru = new LayoutDescriptor(LayoutProjection.RussianId, "Russian", Language.Russian, LayoutSupport.Supported);
        Assert.Equal(new CorrectedWord("архитектура", ru.Id, true, false),
            owner.PublishedInput.Decision.EvaluateBoundary("fh[bntrnehf", us, ru, Language.English));
    }

    [Fact]
    public async Task CorruptionAfterStartupFailsSaveWithoutReplacingData()
    {
        var options = Options();
        var layouts = new WindowsLayoutService();
        var owner = await HostData.LoadAsync(options);
        using var model = new SettingsViewModel(owner, new WindowsApplicationServices(layouts, null),
            new NoFiles(), new InlineDispatcher(), new UiStrings(CultureInfo.GetCultureInfo("en")));
        await model.RefreshAsync();
        string path = Path.Combine(directory, "settings.json");
        byte[] damaged = [255, 1, 2];
        File.WriteAllBytes(path, damaged);
        Assert.False(await model.SetToggleAsync(SettingToggle.UpdatesAutoCheck, true));
        Assert.Equal(model.Strings.Get("SaveFailed"), model.Message);
        Assert.True(model.HasUnsavedChanges);
        Assert.Equal(damaged, File.ReadAllBytes(path));
        Assert.False(await model.StopAsync());
        Assert.Equal(damaged, File.ReadAllBytes(path));
        // Оповещение о собственном активном окне/раскладке может прийти после того, как неудачный выход
        // откроет поверхность повторной попытки.
        Assert.True(await model.RefreshAsync(preserveMessage: true));
        Assert.Equal(model.Strings.Get("SaveFailed"), model.Message);
        Assert.True(model.HasUnsavedChanges);
    }

    [Fact]
    public async Task ActualOwnerAndSelectedFileContractsPreserveLocalConsent()
    {
        var options = Options();
        var layouts = new WindowsLayoutService();
        var owner = await HostData.LoadAsync(options);
        string path = Path.Combine(directory, "backup.json");
        var files = new HostFiles(options, (_, _) => ValueTask.FromResult<string?>(path));
        var registration = new Registration();
        var services = new WindowsApplicationServices(layouts,
            new AutoStartService(Path.Combine(directory, "app.exe"), registration));
        using var model = new SettingsViewModel(owner, services, files, new InlineDispatcher(),
            new UiStrings(CultureInfo.GetCultureInfo("en")));
        Assert.True(await model.RefreshAsync());
        Assert.True(await model.AddWordExceptionAsync("example"));
        Assert.True(await model.SetToggleAsync(SettingToggle.UpdatesAutoCheck, true));
        Assert.True(await model.SetToggleAsync(SettingToggle.AutoStart, true));
        Assert.False(await model.ExportBackupAsync(false));
        Assert.False(File.Exists(path));
        Assert.True(await model.ExportBackupAsync(true));
        Assert.True(await model.RemoveWordExceptionAsync("example"));
        Assert.True(await model.ImportBackupAsync(true));
        Assert.True(model.Settings!.IsAutoStartEnabled);
        Assert.True(model.Settings.UpdatesAutoCheck);
        Assert.Contains("example", model.Settings.WordExceptions);
        Assert.Equal(1, registration.Writes);
        Assert.True(await model.StopAsync());
        Assert.False(new SettingsStore(Path.Combine(directory, "settings.json")).Load().IsRuntimeEnabled);
    }

    [Fact]
    public async Task FileTransferPreservesBytesAndRejectsLiveStoreDestination()
    {
        var options = Options();
        string path = Path.Combine(directory, "backup.json");
        var files = new HostFiles(options, (_, _) => ValueTask.FromResult<string?>(path));
        Assert.True(await files.WriteBackupAsync("{\"word\":\"привет\"}"));
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes("{\"word\":\"привет\"}"),
            (await files.ReadBackupAsync())!.Value.ToArray());
        path = Path.Combine(directory, "settings.json");
        File.WriteAllText(path, "original");
        await Assert.ThrowsAsync<IOException>(async () => await files.WriteBackupAsync("{}"));
        Assert.Equal("original", File.ReadAllText(path));
        path = Path.Combine(directory.ToUpperInvariant(), ".", "SETTINGS.JSON");
        await Assert.ThrowsAsync<IOException>(async () => await files.WriteBackupAsync("{}"));
        Assert.Equal("original", File.ReadAllText(Path.Combine(directory, "settings.json")));
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, true);
    }

    private sealed class Registration : IAutoStartRegistration
    {
        public AutoStartRegistrationValue? Value { get; private set; }
        public int Writes { get; private set; }
        public bool Reject { get; set; }
        public bool FailRead { get; set; }
        public AutoStartRegistrationValue? ReadValue() => FailRead ? throw new IOException("private registry failure") : Value;
        public void WriteCommand(string command)
        {
            Writes++;
            if (!Reject)
                Value = new(RegistryValueKind.String, command);
        }
        public void RemoveValue() => Value = null;
    }

    private sealed class NoFiles : ISettingsFiles
    {
        public ValueTask<ReadOnlyMemory<byte>?> ReadBackupAsync() => ValueTask.FromResult<ReadOnlyMemory<byte>?>(null);
        public ValueTask<bool> WriteBackupAsync(string json) => ValueTask.FromResult(false);
    }

    private sealed class InlineDispatcher : IUiDispatcher
    {
        public void Post(Action action) => action();
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
