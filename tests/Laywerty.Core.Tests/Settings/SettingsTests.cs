using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Laywerty.Core.Correction;
using Laywerty.Core.Settings;
using Laywerty.Core.Detection;

namespace Laywerty.Core.Tests.Settings;

public class SettingsTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"Laywerty-Settings-{Guid.NewGuid():N}");
    private string SettingsPath => Path.Combine(directory, "settings.json");

    [Fact]
    public void BuiltInCorrectionDefaultsSurviveMissingFieldsAndExplicitFalse()
    {
        var json = JsonSerializer.SerializeToNode(new SwitcherSettings())!.AsObject();
        foreach (string name in new[] { "IsNumericCorrectionEnabled", "IsShortWordCorrectionEnabled", "IsStructuredCorrectionEnabled" })
        {
            Assert.True(json[name]!.GetValue<bool>());
            json.Remove(name);
        }
        var restored = json.Deserialize<SwitcherSettings>()!;
        var roundTrip = JsonSerializer.SerializeToNode(restored)!.AsObject();
        foreach (string name in new[] { "IsNumericCorrectionEnabled", "IsShortWordCorrectionEnabled", "IsStructuredCorrectionEnabled" })
        {
            Assert.True(roundTrip[name]!.GetValue<bool>());
            roundTrip[name] = false;
        }
        var disabled = JsonSerializer.SerializeToNode(roundTrip.Deserialize<SwitcherSettings>())!.AsObject();
        Assert.False(disabled["IsNumericCorrectionEnabled"]!.GetValue<bool>());
        Assert.False(disabled["IsShortWordCorrectionEnabled"]!.GetValue<bool>());
        Assert.False(disabled["IsStructuredCorrectionEnabled"]!.GetValue<bool>());
    }

    [Fact]
    public void DetachedCopyRoundTripsTheWholeContractAndSharesStatistics()
    {
        var source = new SwitcherSettings
        {
            IsAutoSwitchEnabled = false,
            ActiveLayoutIds = ["windows:us", "windows:ru"],
            ThemePreference = ThemePreference.Dark,
            UseTechnicalVocabulary = true,
            WordExceptions = ["привет"],
            GameModeDeniedApps = ImmutableHashSet.Create("editor")
        };

        var copy = SettingsStore.DetachedCopy(source);

        Assert.NotSame(source, copy);
        Assert.Same(source.Statistics, copy.Statistics);
        Assert.Equal(JsonSerializer.Serialize(source), JsonSerializer.Serialize(copy));

        copy.IsAutoSwitchEnabled = true;
        copy.ActiveLayoutIds[0] = "windows:gb";
        copy.WordExceptions.Clear();
        copy.GameModeDeniedApps = copy.GameModeDeniedApps.Clear();
        Assert.False(source.IsAutoSwitchEnabled);
        Assert.Equal("windows:us", source.ActiveLayoutIds[0]);
        Assert.Contains("привет", source.WordExceptions);
        Assert.Contains("editor", source.GameModeDeniedApps);
    }

    [Fact]
    public void OwnedRuntimeDefaultsOffEvenThoughUpstreamFeaturesDefaultOn()
    {
        var settings = new SettingsStore(SettingsPath).Load();

        Assert.False(settings.IsRuntimeEnabled);
        Assert.False(settings.IsAutoStartEnabled);
        Assert.True(settings.IsAutoSwitchEnabled);
        Assert.True(settings.IsInstantCorrectionEnabled);
        Assert.True(settings.IsSoundEnabled);
        Assert.True(settings.IsLayoutSoundEnabled);
        Assert.Equal("Pop", settings.LayoutSoundName);
        Assert.True(settings.IsSplitShiftEnabled);
        Assert.True(settings.IsSingleShiftEnabled);
        Assert.True(settings.IsDoubleShiftEnabled);
        Assert.True(settings.IsPasteNoFormatEnabled);
        Assert.True(settings.IsLearningEnabled);
        Assert.True(settings.IsGameModeEnabled);
        Assert.True(settings.IsIslandInTerminalsEnabled);
        Assert.False(settings.IsSmartCaseEnabled);
        Assert.False(settings.IsYoficatorEnabled);
        Assert.False(settings.IsVerboseLogEnabled);
        Assert.False(settings.IsPerAppLayoutEnabled);
        Assert.False(settings.UpdatesAutoCheck);
        Assert.False(settings.UpdatesAutoInstall);
        Assert.False(settings.UpdatesPromptSeen);
        Assert.Equal(0, settings.UpdatesLastSeenBuild);
        Assert.Null(settings.UpdatesLastCheckAt);
        Assert.Null(settings.UpdatesLastFailureAt);
        Assert.Null(settings.UpdatesFeedUrl);
        Assert.Equal(ThemePreference.System, settings.ThemePreference);
        Assert.Empty(settings.ActiveLayoutIds);
        Assert.Empty(settings.AppProfiles);
        Assert.Empty(settings.WordExceptions);
        Assert.Empty(settings.AutoLearned);
        Assert.Empty(settings.ManualLayoutOverrides);
        Assert.Empty(settings.RememberedLayouts);
        Assert.Empty(settings.GameModeDeniedApps);
        Assert.Null(settings.ResumeAt);
        Assert.False(File.Exists(SettingsPath));

        settings.IsRuntimeEnabled = true;
        Assert.True(settings.IsAutoSwitchEnabled);
        Assert.False(settings.IsAutoStartEnabled);
        Assert.False(settings.UpdatesAutoCheck);
    }

    [Fact]
    public void RemovedCapsLockPreferenceIsNotPartOfSettingsContract()
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new SwitcherSettings());
        var document = JsonNode.Parse(File.ReadAllText(SettingsPath))!;
        Assert.False(document["settings"]!.AsObject().ContainsKey("isCapsLockSwitchEnabled"));
    }

    [Fact]
    public void LegacySnippetFieldsAreReadAndDiscardedOnSave()
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new SwitcherSettings { ThemePreference = ThemePreference.Dark });
        var document = JsonNode.Parse(File.ReadAllText(SettingsPath))!;
        document["settings"]!["isSnippetExpansionEnabled"] = true;
        document["settings"]!["snippets"] = JsonNode.Parse("""{"addr":"Example"}""");
        File.WriteAllText(SettingsPath, document.ToJsonString());

        var loaded = store.Load();
        Assert.Equal(ThemePreference.Dark, loaded.ThemePreference);
        store.Save(loaded);
        var saved = JsonNode.Parse(File.ReadAllText(SettingsPath))!["settings"]!.AsObject();
        Assert.False(saved.ContainsKey("isSnippetExpansionEnabled"));
        Assert.False(saved.ContainsKey("snippets"));
    }

    [Fact]
    public void TypoCorrectionDefaultsOffInOldSettings()
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new SwitcherSettings { UseSpellingEvidence = true });
        var document = JsonNode.Parse(File.ReadAllText(SettingsPath))!;
        document["settings"]!.AsObject().Remove("isTypoCorrectionEnabled");
        File.WriteAllText(SettingsPath, document.ToJsonString());

        Assert.False(store.Load().IsTypoCorrectionEnabled);
    }

    [Fact]
    public void TypoCorrectionRoundTripsThroughSettings()
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new SwitcherSettings { IsTypoCorrectionEnabled = true });

        var loaded = store.Load();
        Assert.True(loaded.IsTypoCorrectionEnabled);
        Assert.True(SettingsStore.DetachedCopy(loaded).IsTypoCorrectionEnabled);
        loaded.IsTypoCorrectionEnabled = false;
        store.Save(loaded);
        Assert.False(store.Load().IsTypoCorrectionEnabled);
    }

    [Fact]
    public void SaveRoundTripsPreferencesExplicitMapsAndConsent()
    {
        var store = new SettingsStore(SettingsPath);
        var settings = store.Load();
        settings.IsRuntimeEnabled = true;
        settings.IsAutoStartEnabled = true;
        settings.IsAutoSwitchEnabled = false;
        settings.IsInstantCorrectionEnabled = false;
        settings.UseTechnicalVocabulary = true;
        settings.UseSpellingEvidence = true;
        settings.IsLayoutSoundEnabled = false;
        settings.LayoutSoundName = "Glass";
        settings.IsSplitShiftEnabled = false;
        settings.IsSingleShiftEnabled = false;
        settings.IsDoubleShiftEnabled = false;
        settings.IsPasteNoFormatEnabled = false;
        settings.IsLearningEnabled = false;
        settings.IsGameModeEnabled = false;
        settings.IsIslandInTerminalsEnabled = false;
        settings.IsSmartCaseEnabled = true;
        settings.IsYoficatorEnabled = true;
        settings.IsVerboseLogEnabled = true;
        settings.IsPerAppLayoutEnabled = true;
        settings.UpdatesAutoCheck = true;
        settings.UpdatesPromptSeen = true;
        settings.UpdatesLastSeenBuild = 12;
        settings.UpdatesLastCheckAt = DateTimeOffset.UnixEpoch;
        settings.UpdatesLastFailureAt = DateTimeOffset.UnixEpoch.AddHours(1);
        settings.UpdatesFeedUrl = "https://updates.example.invalid/windows.json";
        settings.ThemePreference = ThemePreference.Dark;
        settings.ActiveLayoutIds = ["layout.en", "layout.ru"];
        new ExceptionsService(settings).AddWordException(" Привет ");
        new ExceptionsService(settings).LearnException("ASD", "ФЫВ");
        new ExceptionsService(settings).SetProfile("editor", new ApplicationProfile(false, true, false) { Mode = CorrectionMode.Contextual });
        new ExceptionsService(settings).SetProfile("mode-only", new ApplicationProfile(false, false, false) { Mode = CorrectionMode.ManualOnly });
        var layouts = new PerAppLayoutService(settings);
        layouts.SetOverride("editor", "layout.ru");
        layouts.RememberCurrentLayout("editor", "layout.en", settings.ActiveLayoutIds);
        settings.Statistics.RecordAutoSwitch();
        settings.Statistics.RecordTypoFix();
        settings.Statistics.RecordShiftSwitch();
        settings.Statistics.RecordOptionSwitch();
        settings.Statistics.FirstLaunchDate = DateTimeOffset.UnixEpoch;

        store.Save(settings);
        var loaded = new SettingsStore(SettingsPath).Load();

        Assert.True(loaded.IsRuntimeEnabled);
        Assert.True(loaded.IsAutoStartEnabled);
        Assert.False(loaded.IsAutoSwitchEnabled);
        Assert.False(loaded.IsInstantCorrectionEnabled);
        Assert.True(loaded.UseTechnicalVocabulary);
        Assert.True(loaded.UseSpellingEvidence);
        Assert.True(loaded.IsSoundEnabled);
        Assert.False(loaded.IsLayoutSoundEnabled);
        Assert.Equal("Glass", loaded.LayoutSoundName);
        Assert.False(loaded.IsSplitShiftEnabled);
        Assert.False(loaded.IsSingleShiftEnabled);
        Assert.False(loaded.IsDoubleShiftEnabled);
        Assert.False(loaded.IsPasteNoFormatEnabled);
        Assert.False(loaded.IsLearningEnabled);
        Assert.False(loaded.IsGameModeEnabled);
        Assert.False(loaded.IsIslandInTerminalsEnabled);
        Assert.True(loaded.IsSmartCaseEnabled);
        Assert.True(loaded.IsYoficatorEnabled);
        Assert.True(loaded.IsVerboseLogEnabled);
        Assert.True(loaded.IsPerAppLayoutEnabled);
        Assert.True(loaded.UpdatesAutoCheck);
        Assert.False(loaded.UpdatesAutoInstall);
        Assert.True(loaded.UpdatesPromptSeen);
        Assert.Equal(12, loaded.UpdatesLastSeenBuild);
        Assert.Equal(DateTimeOffset.UnixEpoch, loaded.UpdatesLastCheckAt);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddHours(1), loaded.UpdatesLastFailureAt);
        Assert.Equal("https://updates.example.invalid/windows.json", loaded.UpdatesFeedUrl);
        Assert.Equal(ThemePreference.Dark, loaded.ThemePreference);
        Assert.Equal(new[] { "layout.en", "layout.ru" }, loaded.ActiveLayoutIds);
        Assert.Equal(new[] { "привет" }, loaded.WordExceptions);
        Assert.Equal("фыв", loaded.AutoLearned["asd"]);
        Assert.Equal(new ApplicationProfile(false, true, false) { Mode = CorrectionMode.Contextual }, loaded.AppProfiles["editor"]);
        Assert.Equal(new ApplicationProfile(false, false, false) { Mode = CorrectionMode.ManualOnly }, loaded.AppProfiles["mode-only"]);
        Assert.Equal("layout.ru", loaded.ManualLayoutOverrides["editor"]);
        Assert.Equal("layout.en", loaded.RememberedLayouts["editor"]);
        Assert.Equal(1, loaded.Statistics.AutoSwitchCount);
        Assert.Equal(1, loaded.Statistics.TypoFixCount);
        Assert.Equal(1, loaded.Statistics.ShiftSwitchCount);
        Assert.Equal(1, loaded.Statistics.OptionSwitchCount);
        Assert.Equal(DateTimeOffset.UnixEpoch, loaded.Statistics.FirstLaunchDate);
    }

    [Fact]
    public void UpdateInstallationAndAutostartAreIndependentOfCheckingAndRuntimeConsent()
    {
        var store = new SettingsStore(SettingsPath);
        var settings = store.Load();
        settings.UpdatesAutoInstall = true;
        settings.IsAutoStartEnabled = true;
        store.Save(settings);

        var loaded = store.Load();
        Assert.True(loaded.UpdatesAutoInstall);
        Assert.False(loaded.UpdatesAutoCheck);
        Assert.True(loaded.IsAutoStartEnabled);
        Assert.False(loaded.IsRuntimeEnabled);
    }

    [Fact]
    public void PlatformProfileSeedIsCopiedAndNeverReappliedToExistingSettings()
    {
        var seed = new Dictionary<string, ApplicationProfile> { ["terminal"] = new() };
        var store = new SettingsStore(SettingsPath, seed);
        var settings = store.Load();
        seed.Clear();
        Assert.True(new ExceptionsService(settings).BlocksAutoSwitch("terminal"));
        new ExceptionsService(settings).RemoveAppException("terminal");
        store.Save(settings);

        var loaded = new SettingsStore(SettingsPath,
            new Dictionary<string, ApplicationProfile> { ["terminal"] = new(), ["other"] = new() }).Load();

        Assert.Empty(loaded.AppProfiles);
    }

    [Fact]
    public void OnlyPermanentDenialsAreSavedAcrossGameModeSessions()
    {
        var policy = new GameModePolicy();
        policy.Deny("denied");
        policy.Activate("transient", true, false, TimeSpan.Zero);
        Assert.True(policy.IsActiveForFrontmost(TimeSpan.Zero));
        var settings = new SwitcherSettings { GameModeDeniedApps = policy.DeniedApps };
        var store = new SettingsStore(SettingsPath);
        store.Save(settings);
        var loaded = store.Load();
        var restored = new GameModePolicy(loaded.GameModeDeniedApps);
        restored.Activate("denied", true, false, TimeSpan.Zero);
        Assert.False(restored.IsActiveForFrontmost(TimeSpan.Zero));
        restored.Activate("transient", false, false, TimeSpan.Zero);
        Assert.False(restored.IsActiveForFrontmost(TimeSpan.Zero));
        Assert.Equal(new[] { "denied" }, loaded.GameModeDeniedApps);
        Assert.DoesNotContain("transient", File.ReadAllText(SettingsPath));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"formatVersion":1,"settings":null}""")]
    [InlineData("""{"formatVersion":1,"settings":{}}""")]
    [InlineData("""{"formatVersion":1,"formatVersion":1,"settings":{}}""")]
    public void MalformedFileIsRejectedAndNeverSilentlyReplaced(string json)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(SettingsPath, json);
        var store = new SettingsStore(SettingsPath);

        Assert.Throws<InvalidDataException>(() => store.Load());
        Assert.Throws<InvalidDataException>(() => store.Save(new SwitcherSettings()));
        Assert.Equal(json, File.ReadAllText(SettingsPath));
    }

    [Fact]
    public void NewerVersionIsRejectedEvenWithUnknownFieldsAndPreserved()
    {
        const string json = """{"formatVersion":99,"newFormat":true}""";
        Directory.CreateDirectory(directory);
        File.WriteAllText(SettingsPath, json);
        var store = new SettingsStore(SettingsPath);

        Assert.Throws<NotSupportedException>(() => store.Load());
        Assert.Throws<NotSupportedException>(() => store.Save(new SwitcherSettings()));
        Assert.Equal(json, File.ReadAllText(SettingsPath));
    }

    [Fact]
    public void StoredPauseDeadlineIsIgnoredAndPreferenceKept()
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new SwitcherSettings(isAutoSwitchEnabled: false));
        var document = JsonNode.Parse(File.ReadAllText(SettingsPath))!;
        document["settings"]!["resumeAt"] = "2026-12-05T12:34:56+00:00";
        File.WriteAllText(SettingsPath, document.ToJsonString());

        var loaded = store.Load();

        Assert.Null(loaded.ResumeAt);
        Assert.False(loaded.IsAutoSwitchEnabled);
    }

    [Fact]
    public void SavedSettingsKeepNullResumeAtForStrictReaders()
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new SwitcherSettings());

        // JSON null — это ссылка на нулевой узел, поэтому проверяйте наличие и значение отдельно.
        var saved = JsonNode.Parse(File.ReadAllText(SettingsPath))!["settings"]!.AsObject();

        Assert.True(saved.ContainsKey("resumeAt"));
        Assert.Null(saved["resumeAt"]);
    }

    [Theory]
    [InlineData("wordExceptions", """["abc","ABC"]""")]
    [InlineData("appProfiles", """{"editor":null}""")]
    [InlineData("appProfiles", """{"editor":{"blockAutoSwitch":true,"blockInstantCorrection":false,"blockHotkeys":false,"mode":99}}""")]
    [InlineData("useTechnicalVocabulary", "null")]
    [InlineData("useSpellingEvidence", "null")]
    [InlineData("activeLayoutIds", """["en","ru","third"]""")]
    [InlineData("activeLayoutIds", """["en","en"]""")]
    [InlineData("themePreference", "\"unknown\"")]
    [InlineData("statistics", "null")]
    [InlineData("statistics", """{"autoSwitchCount":-1,"typoFixCount":0,"shiftSwitchCount":0,"optionSwitchCount":0,"firstLaunchDate":null}""")]
    [InlineData("gameModeDeniedApps", """[" "]""")]
    [InlineData("autoLearned", """{"UPPER":"lower"}""")]
    [InlineData("autoLearned", """{"key":""}""")]
    public void InvalidValuesInOtherwiseValidDocumentAreRejected(string field, string value)
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new SwitcherSettings());
        var document = JsonNode.Parse(File.ReadAllText(SettingsPath))!;
        document["settings"]![field] = JsonNode.Parse(value);
        File.WriteAllText(SettingsPath, document.ToJsonString());

        Assert.Throws<InvalidDataException>(() => store.Load());
    }

    [Fact]
    public void LegacySettingsWithoutModeAndVocabularyUseDefaults()
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new SwitcherSettings { AppProfiles = new() { ["editor"] = new() } });
        var document = JsonNode.Parse(File.ReadAllText(SettingsPath))!;
        Assert.False(document["settings"]!.AsObject().ContainsKey("useTechnicalVocabulary"));
        Assert.False(document["settings"]!.AsObject().ContainsKey("useSpellingEvidence"));
        Assert.False(document["settings"]!["appProfiles"]!["editor"]!.AsObject().ContainsKey("mode"));

        var loaded = store.Load();
        Assert.False(loaded.UseTechnicalVocabulary);
        Assert.False(loaded.UseSpellingEvidence);
        Assert.Equal(new ApplicationProfile(), loaded.AppProfiles["editor"]);
    }

    [Theory]
    [InlineData("\"system, light\"")]
    [InlineData("\"system, dark\"")]
    [InlineData("\"System\"")]
    [InlineData("\" light \"")]
    [InlineData("\"2\"")]
    [InlineData("2")]
    public void ThemeNameMustBeAnExactSupportedString(string value)
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new SwitcherSettings());
        var document = JsonNode.Parse(File.ReadAllText(SettingsPath))!;
        document["settings"]!["themePreference"] = JsonNode.Parse(value);
        File.WriteAllText(SettingsPath, document.ToJsonString());

        Assert.Throws<InvalidDataException>(() => store.Load());
    }

    [Theory]
    [InlineData(ThemePreference.System, "system")]
    [InlineData(ThemePreference.Light, "light")]
    [InlineData(ThemePreference.Dark, "dark")]
    public void SupportedThemeNamesRoundTripExactly(ThemePreference theme, string name)
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new SwitcherSettings { ThemePreference = theme });
        var document = JsonNode.Parse(File.ReadAllText(SettingsPath))!;
        Assert.Equal(name, document["settings"]!["themePreference"]!.GetValue<string>());
        Assert.Equal(theme, store.Load().ThemePreference);
    }

    [Theory]
    [InlineData("resumeAt", "2026-01-01")]
    [InlineData("resumeAt", "2026-01-01T00:00:00")]
    [InlineData("updatesLastCheckAt", "2026-01-01")]
    [InlineData("updatesLastCheckAt", "2026-01-01T00:00:00")]
    [InlineData("updatesLastFailureAt", "2026-01-01")]
    [InlineData("updatesLastFailureAt", "2026-01-01T00:00:00")]
    [InlineData("firstLaunchDate", "2026-01-01")]
    [InlineData("firstLaunchDate", "2026-01-01T00:00:00")]
    public void PersistedTimestampsRequireAnExplicitOffset(string field, string value)
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new SwitcherSettings(isAutoSwitchEnabled: false));
        var document = JsonNode.Parse(File.ReadAllText(SettingsPath))!;
        var settings = document["settings"]!;
        var owner = field == "firstLaunchDate" ? settings["statistics"]! : settings;
        owner[field] = value;
        string json = document.ToJsonString();
        File.WriteAllText(SettingsPath, json);

        Assert.Throws<InvalidDataException>(() => store.Load());
        Assert.Throws<InvalidDataException>(() => store.Save(new SwitcherSettings()));
        Assert.Equal(json, File.ReadAllText(SettingsPath));
    }

    [Theory]
    [InlineData("2026-01-01T00:00:00Z", 0)]
    [InlineData("2026-01-01T00:00:00+05:30", 330)]
    [InlineData("2026-01-01T00:00:00-03:30", -210)]
    public void ExplicitTimestampOffsetsSurviveLoadingAndSaving(string timestamp, int offsetMinutes)
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new SwitcherSettings(isAutoSwitchEnabled: false));
        var document = JsonNode.Parse(File.ReadAllText(SettingsPath))!;
        var settings = document["settings"]!;
        settings["updatesLastCheckAt"] = timestamp;
        settings["updatesLastFailureAt"] = timestamp;
        settings["statistics"]!["firstLaunchDate"] = timestamp;
        File.WriteAllText(SettingsPath, document.ToJsonString());

        var expected = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromMinutes(offsetMinutes));
        var loaded = store.Load();
        AssertTimestamps(loaded);
        store.Save(loaded);
        AssertTimestamps(store.Load());

        void AssertTimestamps(SwitcherSettings snapshot)
        {
            Assert.True(expected.EqualsExact(snapshot.UpdatesLastCheckAt!.Value));
            Assert.True(expected.EqualsExact(snapshot.UpdatesLastFailureAt!.Value));
            Assert.True(expected.EqualsExact(snapshot.Statistics.FirstLaunchDate!.Value));
        }
    }

    [Theory]
    [InlineData(false, """{"formatVersion":1,"settings":{},"format\uD800ersion":1}""")]
    [InlineData(true, """{"formatVersion":1,"settings":{},"format\uD800ersion":1}""")]
    [InlineData(false, """{"private\uDC00text":1,"formatVersion":99,"settings":{}}""")]
    [InlineData(true, """{"private\uDC00text":1,"formatVersion":99,"settings":{}}""")]
    public void MalformedUnicodeEnvelopeKeyIsRejectedWithSanitizedError(bool saving, string json)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(SettingsPath, json);
        byte[] original = File.ReadAllBytes(SettingsPath);
        var store = new SettingsStore(SettingsPath);

        var error = Assert.Throws<InvalidDataException>(() =>
        {
            if (saving)
                store.Save(new SwitcherSettings());
            else
                store.Load();
        });

        Assert.Equal("Settings document contains invalid JSON or fields.", error.Message);
        Assert.Null(error.InnerException);
        Assert.Equal(original, File.ReadAllBytes(SettingsPath));
    }

    [Fact]
    public void ReplacedIdentityCollectionsHaveSameExactSemanticsBeforeAndAfterReload()
    {
        var settings = new SwitcherSettings
        {
            IsPerAppLayoutEnabled = true,
            AppProfiles = new(StringComparer.OrdinalIgnoreCase) { ["App"] = new() },
            ManualLayoutOverrides = new(StringComparer.OrdinalIgnoreCase) { ["App"] = "ru" },
            RememberedLayouts = new(StringComparer.OrdinalIgnoreCase) { ["App"] = "en" },
            GameModeDeniedApps = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "App")
        };
        var store = new SettingsStore(SettingsPath);
        AssertExactIdentities(settings);
        store.Save(settings);
        AssertExactIdentities(store.Load());

        static void AssertExactIdentities(SwitcherSettings snapshot)
        {
            var exceptions = new ExceptionsService(snapshot);
            var layouts = new PerAppLayoutService(snapshot);
            Assert.True(exceptions.BlocksAutoSwitch("App"));
            Assert.False(exceptions.BlocksAutoSwitch("app"));
            Assert.Equal("ru", layouts.ResolveLayout("App", ["en", "ru"]));
            Assert.Null(layouts.ResolveLayout("app", ["en", "ru"]));
            Assert.Equal("en", layouts.ResolveLayout("App", ["en"]));
            Assert.Null(layouts.ResolveLayout("app", ["en"]));
            Assert.Contains("App", snapshot.GameModeDeniedApps);
            Assert.DoesNotContain("app", snapshot.GameModeDeniedApps, snapshot.GameModeDeniedApps.KeyComparer);
            Assert.Equal(2, snapshot.GameModeDeniedApps.Add("app").Count);
        }
    }

    [Fact]
    public void ReplacedGameDenialsKeepOrdinalIdentity()
    {
        var settings = new SwitcherSettings
        {
            GameModeDeniedApps = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "App")
        };
        Assert.DoesNotContain("app", settings.GameModeDeniedApps, settings.GameModeDeniedApps.KeyComparer);
        settings.GameModeDeniedApps = settings.GameModeDeniedApps.Add("app");

        var store = new SettingsStore(SettingsPath);
        store.Save(settings);
        Assert.Equal(2, store.Load().GameModeDeniedApps.Count);
    }

    [Fact]
    public void ReplacedWordCollectionsKeepNormalizedKeysAndDoNotAliasInput()
    {
        var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "hello" };
        var pairs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["asd"] = "фыв" };
        var settings = new SwitcherSettings { WordExceptions = words, AutoLearned = pairs };
        words.Clear();
        pairs.Clear();
        AssertNormalizedMaps(settings);
        var store = new SettingsStore(SettingsPath);
        store.Save(settings);
        AssertNormalizedMaps(store.Load());

        static void AssertNormalizedMaps(SwitcherSettings snapshot)
        {
            var exceptions = new ExceptionsService(snapshot);
            Assert.True(exceptions.IsWordExcepted("HELLO"));
            Assert.True(exceptions.IsAutoLearned("ASD"));
            Assert.Equal("фыв", snapshot.AutoLearned["asd"]);
            Assert.DoesNotContain("HELLO", snapshot.WordExceptions, snapshot.WordExceptions.Comparer);
            Assert.False(snapshot.AutoLearned.ContainsKey("ASD"));
        }
    }

    [Fact]
    public void MissingConsentFieldIsNotSilentlyDefaulted()
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new SwitcherSettings { IsRuntimeEnabled = true });
        var document = JsonNode.Parse(File.ReadAllText(SettingsPath))!;
        document["settings"]!.AsObject().Remove("isRuntimeEnabled");
        File.WriteAllText(SettingsPath, document.ToJsonString());
        Assert.Throws<InvalidDataException>(() => store.Load());
    }

    [Fact]
    public void DuplicateMapKeysAreRejectedRatherThanOverwritingAChoice()
    {
        var store = new SettingsStore(SettingsPath);
        store.Save(new SwitcherSettings());
        string json = File.ReadAllText(SettingsPath).Replace(
            "\"autoLearned\": {}", """ "autoLearned":{"asd":"фыв","asd":"йцу"} """);
        File.WriteAllText(SettingsPath, json);
        Assert.Throws<InvalidDataException>(() => store.Load());
    }

    [Fact]
    public void InvalidUnicodeInExplicitExceptionCannotBeSilentlyReplaced()
    {
        var store = new SettingsStore(SettingsPath);
        var settings = store.Load();
        store.Save(settings);
        byte[] original = File.ReadAllBytes(SettingsPath);
        settings.WordExceptions.Add("word\uD800");

        Assert.Throws<InvalidDataException>(() => store.Save(settings));
        Assert.Equal(original, File.ReadAllBytes(SettingsPath));
    }

    [Fact]
    public void InvalidSavePreservesPreviousDocumentAndValidReplacementWorks()
    {
        var store = new SettingsStore(SettingsPath);
        var settings = new SwitcherSettings { ThemePreference = ThemePreference.Light };
        store.Save(settings);
        byte[] original = File.ReadAllBytes(SettingsPath);
        settings.WordExceptions.Add("invalid/path");
        Assert.Throws<InvalidDataException>(() => store.Save(settings));
        Assert.Equal(original, File.ReadAllBytes(SettingsPath));
        Assert.Equal(ThemePreference.Light, store.Load().ThemePreference);

        settings.WordExceptions.Clear();
        settings.ThemePreference = ThemePreference.Dark;
        store.Save(settings);
        Assert.Equal(ThemePreference.Dark, store.Load().ThemePreference);
        Assert.Single(Directory.GetFiles(directory));
        using var json = JsonDocument.Parse(File.ReadAllText(SettingsPath));
        Assert.Equal(1, json.RootElement.GetProperty("formatVersion").GetInt32());
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}
