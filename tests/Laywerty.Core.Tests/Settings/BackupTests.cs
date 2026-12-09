using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Personalization;
using Laywerty.Core.Settings;
using Laywerty.Core.Detection;

namespace Laywerty.Core.Tests.Settings;

public class BackupTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 5, 12, 34, 56, TimeSpan.FromHours(3));
    private static readonly IWordDictionary Dictionary =
        WordDictionary.Load(new StringReader("clear\nhello\nnovela\nnovelb\nnovelc\nnoveld\nnovele\nnovelf\nnovelg\nnovelh\n"),
            new StringReader("привет\n"));

    private const string UpstreamJson = """
        {
          "formatVersion": 1,
          "createdAt": 1000,
          "preferences": {
            "autoSwitchEnabled": false,
            "soundEnabled": false,
            "layoutSoundEnabled": false,
            "layoutSoundName": "Glass",
            "yoficatorEnabled": true,
            "splitShiftEnabled": false,
            "pasteNoFormatEnabled": false,
            "singleShiftEnabled": false,
            "doubleShiftEnabled": false,
            "instantCorrectionEnabled": false,
            "snippetExpansionEnabled": false,
            "smartCaseEnabled": true,
            "verboseLogEnabled": true,
            "activeLayoutIDs": ["com.apple.keylayout.US", "com.apple.keylayout.Russian"],
            "themePreference": "dark"
          },
          "wordExceptions": ["qwerty", "привет"],
          "appProfiles": {
            "com.app.editor": {"blockAutoSwitch": false, "blockInstantCorrection": true, "blockHotkeys": false}
          },
          "autoLearned": {",e,ty": "бубен"},
          "snippets": {"addr": "Владивосток"},
          "perAppLayoutEnabled": true,
          "manualLayoutOverrides": {"com.app.editor": "com.apple.keylayout.Russian"},
          "rememberedLayouts": {"com.app.terminal": "com.apple.keylayout.US"},
          "learnedWords": [
            {"lang": "en", "word": "clear", "count": 2, "firstConfirmed": 2000, "lastConfirmed": 3458000,
             "originApp": "com.app.terminal", "promotedAt": 88400},
            {"lang": "ru", "word": "бубен", "count": 1, "firstConfirmed": 2000, "lastConfirmed": 2000},
            {"lang": "en", "word": "oldfmt", "count": 2, "firstConfirmed": 2000, "lastConfirmed": 88400},
            {"lang": "en", "word": "spanold", "count": 3, "firstConfirmed": 2000, "lastConfirmed": 3458000}
          ]
        }
        """;

    [Fact]
    public void BackupImportDropsStoredDeadline()
    {
        var source = new SwitcherSettings { IsAutoSwitchEnabled = false };
        string export = new SettingsBackupService(source, new LearnedWordsStore(source, Dictionary)).Export(Start);
        var root = JsonNode.Parse(export)!;
        root["resumeAt"] = "2026-12-05T12:34:56+03:00"; // Дедлайн, который мог записать более ранняя версия.
        var destination = new SwitcherSettings();
        var destinationWords = new LearnedWordsStore(destination, Dictionary);

        var result = new SettingsBackupService(destination, destinationWords).Import(root.ToJsonString());

        Assert.Equal(BackupSource.Windows, result.Source);
        Assert.Null(destination.ResumeAt);
        Assert.False(destination.IsAutoSwitchEnabled);
    }

    [Fact]
    public void RemovedCapsLockPreferenceIsNotPartOfBackupContract()
    {
        var settings = new SwitcherSettings();
        var service = new SettingsBackupService(settings, new LearnedWordsStore(settings, Dictionary));
        var backup = JsonNode.Parse(service.Export(Start))!;
        Assert.False(backup["preferences"]!.AsObject().ContainsKey("capsLockSwitchEnabled"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LegacySnippetFieldsAreDiscardedOnBackupImport(bool upstream)
    {
        var settings = new SwitcherSettings();
        var service = new SettingsBackupService(settings, new LearnedWordsStore(settings, Dictionary));
        var backup = JsonNode.Parse(upstream ? UpstreamJson : service.Export(Start))!;
        backup["preferences"]!["snippetExpansionEnabled"] = true;
        backup["preferences"]!["smartCaseEnabled"] = true;
        backup["snippets"] = JsonNode.Parse("""{"addr":"Example"}""");

        service.Import(backup.ToJsonString());

        Assert.True(settings.IsSmartCaseEnabled);
        var exported = JsonNode.Parse(service.Export(Start))!;
        Assert.False(exported.AsObject().ContainsKey("snippets"));
        Assert.False(exported["preferences"]!.AsObject().ContainsKey("snippetExpansionEnabled"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TypoCorrectionRoundTripsThroughBackup(bool enabled)
    {
        var source = new SwitcherSettings { IsTypoCorrectionEnabled = enabled };
        string backup = new SettingsBackupService(source, new(source, Dictionary)).Export(Start);
        var destination = new SwitcherSettings { IsTypoCorrectionEnabled = !enabled };

        new SettingsBackupService(destination, new(destination, Dictionary)).Import(backup);

        Assert.Equal(enabled, destination.IsTypoCorrectionEnabled);
    }

    [Fact]
    public void UpstreamBackupKeepsLocalTypoCorrectionPreference()
    {
        var settings = new SwitcherSettings { IsTypoCorrectionEnabled = true };

        new SettingsBackupService(settings, new(settings, Dictionary)).Import(UpstreamJson);

        Assert.True(settings.IsTypoCorrectionEnabled);
    }

    [Fact]
    public void RoundTripPreservesAllWindowsSettings()
    {
        var source = PopulatedSettings();
        var sourceWords = PopulatedWords(source);
        var export = new SettingsBackupService(source, sourceWords).Export(Start);
        var destination = new SwitcherSettings
        {
            UpdatesLastSeenBuild = 900,
            UpdatesFeedUrl = "https://destination.example/feed",
            UpdatesLastCheckAt = Start.AddDays(1),
            UpdatesLastFailureAt = Start.AddDays(2)
        };
        var destinationWords = new LearnedWordsStore(destination, Dictionary);
        var exceptions = new ExceptionsService(destination);
        var layouts = new PerAppLayoutService(destination);
        var service = new SettingsBackupService(destination, destinationWords);

        var result = service.Import(export);

        Assert.Equal(BackupSource.Windows, result.Source);
        Assert.True(Start.EqualsExact(result.CreatedAt));
        Assert.Empty(result.IncompatibleIdentifiers);
        Assert.Equal("windows", JsonNode.Parse(export)!["platform"]!.GetValue<string>());
        Assert.False(source.IsLearningEnabled);
        Assert.False(destination.IsLearningEnabled);
        Assert.Equal(sourceWords.GetSnapshot().Entries.ToArray(), destinationWords.GetSnapshot().Entries.ToArray());
        Assert.Empty(destinationWords.ActiveKeys(Language.English));
        Assert.True(exceptions.BlocksInstantCorrection("C:\\Apps\\Editor.exe"));
        Assert.True(destination.UseTechnicalVocabulary);
        Assert.True(destination.UseSpellingEvidence);
        Assert.Equal(CorrectionMode.Conservative, exceptions.ModeFor("C:\\Apps\\Editor.exe"));
        Assert.Equal(new ApplicationProfile(false, false, false) { Mode = CorrectionMode.Contextual },
            exceptions.ProfileFor("mode-only"));
        Assert.Equal("ru", layouts.ResolveLayout("C:\\Apps\\Editor.exe", ["en", "ru"]));
        Assert.True(exceptions.IsWordExcepted("ПРИВЕТ"));
        Assert.True(source.Statistics.FirstLaunchDate!.Value.EqualsExact(destination.Statistics.FirstLaunchDate!.Value));
        Assert.True(sourceWords.GetSnapshot().Entries[0].FirstConfirmed.EqualsExact(
            destinationWords.GetSnapshot().Entries[0].FirstConfirmed));

        // Сравните полную модель независимо от резервной проекции, позволяя только отличаться согласию
        // локального назначения и учёту обновлений.
        source.IsRuntimeEnabled = false;
        source.IsAutoStartEnabled = false;
        source.UpdatesAutoCheck = false;
        source.UpdatesAutoInstall = false;
        source.UpdatesPromptSeen = false;
        source.UpdatesLastSeenBuild = 900;
        source.UpdatesFeedUrl = "https://destination.example/feed";
        source.UpdatesLastCheckAt = Start.AddDays(1);
        source.UpdatesLastFailureAt = Start.AddDays(2);
        Assert.Equivalent(source, destination, strict: true);
        destination.IsLearningEnabled = true;
        Assert.True(destinationWords.IsActive("clear", Language.English));
    }

    [Fact]
    public void LegacyWindowsBackupDefaultsAbsentPolicyFields()
    {
        var source = new SwitcherSettings { AppProfiles = new() { ["editor"] = new() } };
        var backup = JsonNode.Parse(new SettingsBackupService(source, new LearnedWordsStore(source, Dictionary)).Export(Start))!;
        Assert.False(backup["preferences"]!.AsObject().ContainsKey("useTechnicalVocabulary"));
        Assert.False(backup["preferences"]!.AsObject().ContainsKey("useSpellingEvidence"));
        Assert.False(backup["appProfiles"]!["editor"]!.AsObject().ContainsKey("mode"));

        var destination = new SwitcherSettings { UseTechnicalVocabulary = true, UseSpellingEvidence = true };
        new SettingsBackupService(destination, new LearnedWordsStore(destination, Dictionary)).Import(backup.ToJsonString());
        Assert.False(destination.UseTechnicalVocabulary);
        Assert.False(destination.UseSpellingEvidence);
        Assert.Equal(new ApplicationProfile(), destination.AppProfiles["editor"]);
    }

    [Fact]
    public void BuiltInCorrectionBackupRestoresExplicitFalseAndPreservesLocalChoiceForMissingFields()
    {
        var source = new SwitcherSettings
        {
            IsNumericCorrectionEnabled = false,
            IsShortWordCorrectionEnabled = false,
            IsStructuredCorrectionEnabled = false
        };
        var backup = JsonNode.Parse(new SettingsBackupService(source, new LearnedWordsStore(source, Dictionary)).Export(Start))!;
        var destination = new SwitcherSettings();
        var service = new SettingsBackupService(destination, new LearnedWordsStore(destination, Dictionary));
        service.Import(backup.ToJsonString());
        Assert.False(destination.IsNumericCorrectionEnabled);
        Assert.False(destination.IsShortWordCorrectionEnabled);
        Assert.False(destination.IsStructuredCorrectionEnabled);
        foreach (string name in new[] { "numericCorrectionEnabled", "shortWordCorrectionEnabled", "structuredCorrectionEnabled" })
            Assert.True(backup["preferences"]!.AsObject().Remove(name));
        destination.IsShortWordCorrectionEnabled = true;
        service.Import(backup.ToJsonString());
        Assert.False(destination.IsNumericCorrectionEnabled);
        Assert.True(destination.IsShortWordCorrectionEnabled);
        Assert.False(destination.IsStructuredCorrectionEnabled);
    }

    [Fact]
    public void RoundTripPreservesValidWindowsCollectionsBeyondUpstreamCaps()
    {
        var source = LargeWindowsSettings();
        string directory = Path.Combine(Path.GetTempPath(), $"Laywerty-Backup-{Guid.NewGuid():N}");
        try
        {
            var localStore = new SettingsStore(Path.Combine(directory, "settings.json"));
            localStore.Save(source);
            var loaded = localStore.Load();
            string backup = new SettingsBackupService(loaded, new(loaded, Dictionary)).Export(Start);
            var destination = new SwitcherSettings();
            new SettingsBackupService(destination, new(destination, Dictionary)).Import(backup);

            Assert.True(source.WordExceptions.SetEquals(destination.WordExceptions));
            Assert.Equal(source.AutoLearned.OrderBy(pair => pair.Key), destination.AutoLearned.OrderBy(pair => pair.Key));
            Assert.Equal(source.AppProfiles.OrderBy(pair => pair.Key), destination.AppProfiles.OrderBy(pair => pair.Key));
            Assert.Equal(source.ManualLayoutOverrides.OrderBy(pair => pair.Key), destination.ManualLayoutOverrides.OrderBy(pair => pair.Key));
            Assert.Equal(source.RememberedLayouts.OrderBy(pair => pair.Key), destination.RememberedLayouts.OrderBy(pair => pair.Key));
            Assert.True(source.GameModeDeniedApps.SetEquals(destination.GameModeDeniedApps));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ImportNeverChangesExistingLocalConsentOrUpdateMetadata()
    {
        var source = new SwitcherSettings();
        var destination = PopulatedSettings();
        var destinationWords = PopulatedWords(destination);
        var service = new SettingsBackupService(destination, destinationWords);

        service.Import(new SettingsBackupService(source, new(source, Dictionary)).Export(Start));

        Assert.True(destination.IsRuntimeEnabled);
        Assert.True(destination.IsAutoStartEnabled);
        Assert.True(destination.UpdatesAutoCheck);
        Assert.True(destination.UpdatesAutoInstall);
        Assert.True(destination.UpdatesPromptSeen);
        Assert.Equal("https://source.example/feed", destination.UpdatesFeedUrl);
        Assert.Equal(42, destination.UpdatesLastSeenBuild);
        Assert.Equal(Start, destination.UpdatesLastCheckAt);
        Assert.Equal(Start.AddDays(-1), destination.UpdatesLastFailureAt);
        Assert.Empty(destinationWords.GetSnapshot().Entries);
        Assert.Empty(destination.AppProfiles);
        Assert.Empty(destination.WordExceptions);
        Assert.Empty(destination.AutoLearned);
        Assert.Empty(destination.ActiveLayoutIds);
        Assert.Empty(destination.ManualLayoutOverrides);
        Assert.Empty(destination.RememberedLayouts);
        Assert.Empty(destination.GameModeDeniedApps);
        Assert.Null(destination.ResumeAt);
    }

    [Fact]
    public void InvalidBackupDoesNotModifyExistingSettings()
    {
        var invalid = WindowsDocument();
        invalid["preferences"]!["soundEnabled"] = true;
        invalid["learnedWords"]![1]!["count"] = 0;

        AssertRejectedWithoutModification(invalid.ToJsonString());
    }

    [Fact]
    public void Utf8ImportRejectsMalformedBytesAndAcceptsUnicode()
    {
        var settings = PopulatedSettings();
        var words = PopulatedWords(settings);
        var service = new SettingsBackupService(settings, words);
        string before = JsonSerializer.Serialize(settings);
        var entriesBefore = words.GetSnapshot().Entries.ToArray();
        // Недопустимый байт UTF-8 внутри замены сниппета не должен превращаться в обычный символ U+FFFD,
        // который принимается проверкой снимка.
        string fixture = UpstreamJson.Replace("Владивосток", "INVALID");
        var bytes = Encoding.UTF8.GetBytes(fixture);
        int invalidIndex = fixture.IndexOf("INVALID", StringComparison.Ordinal);
        bytes[Encoding.UTF8.GetByteCount(fixture[..invalidIndex])] = 0xFF;

        var error = Assert.Throws<InvalidDataException>(() => service.Import(bytes));

        Assert.Null(error.InnerException);
        Assert.Equal(before, JsonSerializer.Serialize(settings));
        Assert.Equal(entriesBefore, words.GetSnapshot().Entries.ToArray());
        service.Import(Encoding.UTF8.GetBytes(UpstreamJson));
    }

    [Fact]
    public void UnknownBackupPlatformIsRejectedWithoutDisclosingItsValue()
    {
        var json = WindowsDocument();
        json["platform"] = "private-platform";
        var settings = PopulatedSettings();
        var words = PopulatedWords(settings);
        var service = new SettingsBackupService(settings, words);
        string before = JsonSerializer.Serialize(settings);
        var entriesBefore = words.GetSnapshot().Entries.ToArray();

        var error = Assert.Throws<NotSupportedException>(() => service.Import(json.ToJsonString()));

        Assert.DoesNotContain("private-platform", error.Message);
        Assert.Null(error.InnerException);
        Assert.Equal(before, JsonSerializer.Serialize(settings));
        Assert.Equal(entriesBefore, words.GetSnapshot().Entries.ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnknownBackupVersionIsRejected(bool windows)
    {
        var json = windows ? WindowsDocument() : JsonNode.Parse(UpstreamJson)!;
        json["formatVersion"] = 99;
        var settings = PopulatedSettings();
        var words = PopulatedWords(settings);
        var service = new SettingsBackupService(settings, words);
        string before = JsonSerializer.Serialize(settings);
        var entriesBefore = words.GetSnapshot().Entries.ToArray();

        var error = Assert.Throws<NotSupportedException>(() => service.Import(json.ToJsonString()));

        Assert.Null(error.InnerException);
        Assert.Equal(before, JsonSerializer.Serialize(settings));
        Assert.Equal(entriesBefore, words.GetSnapshot().Entries.ToArray());
    }

    [Fact]
    public void BackupExcludesPersonalFrequencyAndLocalOperationalData()
    {
        var settings = PopulatedSettings();
        settings.IsLearningEnabled = true;
        var manual = PopulatedWords(settings);
        var frequency = new PersonalFrequencyStore(settings, Dictionary, manual);
        Assert.False(Dictionary.Contains(Language.English, "novel"));
        for (int i = 0; i < 5; i++)
            Assert.Equal(i == 4 ? BumpOutcome.Promoted : BumpOutcome.Bumped,
                frequency.Bump(new("novel", Language.English), null, Start.AddDays(i)));
        Assert.True(frequency.IsPromoted("novel", Language.English));
        var service = new SettingsBackupService(settings, manual);

        string exported = service.Export(Start);

        Assert.DoesNotContain("novel", exported);
        Assert.DoesNotContain("personalFrequency", exported);
        Assert.DoesNotContain("isRuntimeEnabled", exported);
        Assert.DoesNotContain("isAutoStartEnabled", exported);
        Assert.DoesNotContain("updates", exported, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("source.example", exported);
        Assert.DoesNotContain("diagnostics", exported);
        Assert.Equal(2, JsonNode.Parse(exported)!["learnedWords"]!.AsArray().Count);
        service.Import(exported);
        Assert.True(frequency.IsPromoted("novel", Language.English));
    }

    [Fact]
    public void PortableUpstreamImportPreservesWindowsIdentifiersAndReportsIncompatibleSourceIdentifiers()
    {
        var settings = PopulatedSettings();
        settings.IsLearningEnabled = true;
        settings.IsPerAppLayoutEnabled = false;
        settings.IsIslandInTerminalsEnabled = false;
        settings.ThemePreference = ThemePreference.Light;
        settings.WordExceptions.Clear();
        settings.AutoLearned.Clear();
        var words = PopulatedWords(settings);
        var profiles = settings.AppProfiles.ToArray();
        var overrides = settings.ManualLayoutOverrides.ToArray();
        var remembered = settings.RememberedLayouts.ToArray();
        var activeLayouts = settings.ActiveLayoutIds.ToArray();
        var denials = settings.GameModeDeniedApps;
        var localStatistics = settings.Statistics;
        var statistics = JsonSerializer.Serialize(localStatistics);

        var result = new SettingsBackupService(settings, words).Import(UpstreamJson);

        Assert.Equal(BackupSource.UpstreamV1, result.Source);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1000), result.CreatedAt);
        Assert.Equal(ThemePreference.Dark, settings.ThemePreference);
        Assert.False(settings.IsAutoSwitchEnabled);
        Assert.Null(settings.ResumeAt);
        Assert.False(settings.IsSoundEnabled);
        Assert.Equal("Glass", settings.LayoutSoundName);
        Assert.True(settings.IsYoficatorEnabled);
        Assert.False(settings.IsIslandInTerminalsEnabled); // Отсутствует в более старых резервных копиях оригинального проекта.
        Assert.True(settings.UseTechnicalVocabulary); // В оригинальном проекте нет настройки, заменяющей явное локальное согласие.
        Assert.True(settings.UseSpellingEvidence);
        Assert.True(settings.IsLearningEnabled);
        Assert.False(settings.IsGameModeEnabled);
        Assert.True(settings.IsPerAppLayoutEnabled);
        Assert.True(settings.WordExceptions.SetEquals(["qwerty", "привет"]));
        Assert.Equal("бубен", settings.AutoLearned[",e,ty"]);
        Assert.Equal(profiles, settings.AppProfiles.ToArray());
        Assert.Equal(overrides, settings.ManualLayoutOverrides.ToArray());
        Assert.Equal(remembered, settings.RememberedLayouts.ToArray());
        Assert.Equal(activeLayouts, settings.ActiveLayoutIds);
        Assert.True(denials.SetEquals(settings.GameModeDeniedApps));
        Assert.Equal(statistics, JsonSerializer.Serialize(settings.Statistics));
        Assert.Same(localStatistics, settings.Statistics);
        long previousShiftCount = localStatistics.ShiftSwitchCount;
        localStatistics.RecordShiftSwitch();
        Assert.Equal(previousShiftCount + 1, settings.Statistics.ShiftSwitchCount);
        Assert.True(settings.IsRuntimeEnabled);
        Assert.True(settings.UpdatesAutoInstall);
        Assert.Equal("https://source.example/feed", settings.UpdatesFeedUrl);
        Assert.Contains(result.IncompatibleIdentifiers, item =>
            item.Kind == BackupIdentifierKind.AppProfile && item.Identifier == "com.app.editor");
        Assert.Contains(result.IncompatibleIdentifiers, item =>
            item.Kind == BackupIdentifierKind.ActiveLayout && item.Identifier == "com.apple.keylayout.US");
        Assert.Contains(result.IncompatibleIdentifiers, item =>
            item.Kind == BackupIdentifierKind.ManualLayoutApplication && item.Identifier == "com.app.editor");
        Assert.Contains(result.IncompatibleIdentifiers, item =>
            item.Kind == BackupIdentifierKind.ManualLayout && item.Identifier == "com.apple.keylayout.Russian");
        Assert.Contains(result.IncompatibleIdentifiers, item =>
            item.Kind == BackupIdentifierKind.RememberedLayoutApplication && item.Identifier == "com.app.terminal");
        Assert.Contains(result.IncompatibleIdentifiers, item =>
            item.Kind == BackupIdentifierKind.RememberedLayout && item.Identifier == "com.apple.keylayout.US");
        Assert.Contains(result.IncompatibleIdentifiers, item =>
            item.Kind == BackupIdentifierKind.LearnedWordOriginApp && item.Identifier == "com.app.terminal");
        Assert.Equal(8, result.IncompatibleIdentifiers.Length);
        var entries = words.GetSnapshot().Entries;
        Assert.Equal(4, entries.Length);
        var clear = Assert.Single(entries, item => item.Word == "clear");
        Assert.Equal(2, clear.Count);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(2000), clear.FirstConfirmed);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(3458000), clear.LastConfirmed);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(88400), clear.PromotedAt);
        Assert.Null(clear.OriginApp);
        Assert.True(words.IsActive("clear", Language.English));
        Assert.False(words.IsActive("бубен", Language.Russian));
        Assert.True(words.IsActive("oldfmt", Language.English));
        Assert.True(words.IsActive("spanold", Language.English));
        var oldSpan = Assert.Single(entries, item => item.Word == "spanold");
        Assert.Equal(oldSpan.FirstConfirmed.AddDays(30), oldSpan.PromotedAt);
    }

    [Fact]
    public void UpstreamImportRestoresVocabularyEvenWithLearningDisabled()
    {
        var settings = PopulatedSettings();
        var words = PopulatedWords(settings);
        var upstream = JsonNode.Parse(UpstreamJson)!;
        upstream["preferences"]!["islandInTerminalsEnabled"] = false;
        new SettingsBackupService(settings, words).Import(upstream.ToJsonString());

        Assert.False(settings.IsLearningEnabled);
        Assert.False(settings.IsIslandInTerminalsEnabled);
        Assert.Empty(words.ActiveKeys(Language.English));
        Assert.Equal(4, words.GetSnapshot().Entries.Length);
    }

    [Fact]
    public void UpstreamImportPreservesLargeWindowsIdentifierCollections()
    {
        var settings = LargeWindowsSettings();
        var profiles = settings.AppProfiles.ToArray();
        var overrides = settings.ManualLayoutOverrides.ToArray();
        var remembered = settings.RememberedLayouts.ToArray();
        var denials = settings.GameModeDeniedApps;
        var words = new LearnedWordsStore(settings, Dictionary);

        new SettingsBackupService(settings, words).Import(UpstreamJson);

        Assert.Equal(profiles, settings.AppProfiles.ToArray());
        Assert.Equal(overrides, settings.ManualLayoutOverrides.ToArray());
        Assert.Equal(remembered, settings.RememberedLayouts.ToArray());
        Assert.True(denials.SetEquals(settings.GameModeDeniedApps));
        Assert.True(settings.WordExceptions.SetEquals(["qwerty", "привет"]));
    }

    [Fact]
    public void UpstreamReExportOfLegacyPromotionNormalizesToReviewedWindow()
    {
        // ServicesTests.swift восстанавливает spanold с count, равным трём, и promotedAt, совпадающим с
        // последним подтверждением на 40-й день; последующий экспорт Swift v1 явно сохраняет вычисленное
        // время продвижения.
        var upstream = JsonNode.Parse(UpstreamJson)!;
        upstream["learnedWords"] = JsonNode.Parse("""
            [{"lang":"en","word":"spanold","count":3,"firstConfirmed":10000,
              "lastConfirmed":3466000,"promotedAt":3466000}]
            """);
        var settings = new SwitcherSettings();
        var words = new LearnedWordsStore(settings, Dictionary);
        var service = new SettingsBackupService(settings, words);

        service.Import(upstream.ToJsonString());

        var entry = Assert.Single(words.GetSnapshot().Entries);
        Assert.Equal("spanold", entry.Word);
        Assert.Equal(3, entry.Count);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(10000), entry.FirstConfirmed);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(3466000), entry.LastConfirmed);
        Assert.Equal(entry.FirstConfirmed.AddDays(30), entry.PromotedAt);
        Assert.True(words.IsActive("spanold", Language.English));
        string windowsBackup = service.Export(Start);
        words.RemoveAll();
        service.Import(windowsBackup);
        Assert.Equal(entry, Assert.Single(words.GetSnapshot().Entries));
    }

    [Fact]
    public void WindowsPromotionOutsideWindowIsRejectedEvenWhenEqualToLastConfirmation()
    {
        var json = WindowsDocument();
        var entry = json["learnedWords"]![0]!;
        entry["promotedAt"] = entry["lastConfirmed"]!.DeepClone();
        AssertRejectedWithoutModification(json.ToJsonString());
    }

    [Theory]
    [InlineData("formatVersion", null)]
    [InlineData("platform", null)]
    [InlineData("createdAt", "\"2026-12-05T12:34:56\"")]
    [InlineData("createdAt", "\"2026-12-05\"")]
    [InlineData("resumeAt", "\"2026-12-05T12:34:56\"")]
    [InlineData("gameModeDeniedApps", "[\"app\", \"app\"]")]
    [InlineData("wordExceptions", "[\"qwerty\", \"qwerty\"]")]
    [InlineData("wordExceptions", "[\"Qwerty\"]")]
    [InlineData("wordExceptions", "[null]")]
    [InlineData("wordExceptions", "null")]
    [InlineData("preferences", "null")]
    [InlineData("appProfiles", "{\"private-app\":null}")]
    [InlineData("appProfiles", "null")]
    [InlineData("appProfiles", "{\"private-app\":{\"blockAutoSwitch\":false,\"blockInstantCorrection\":false,\"blockHotkeys\":false}}")]
    [InlineData("appProfiles", "{\"private-app\":{\"blockAutoSwitch\":true,\"blockInstantCorrection\":false,\"blockHotkeys\":false,\"isEmpty\":false}}")]
    [InlineData("appProfiles", "{\"private-app\":{\"blockAutoSwitch\":true}}")]
    [InlineData("appProfiles", "{\"private-app\":{\"blockAutoSwitch\":true,\"blockInstantCorrection\":false,\"blockHotkeys\":false,\"mode\":99}}")]
    [InlineData("autoLearned", "{\"Original\":\"corrected\"}")]
    [InlineData("autoLearned", "{\"original\":\"Corrected\"}")]
    [InlineData("manualLayoutOverrides", "{\"private-app\":\"\"}")]
    [InlineData("rememberedLayouts", "{\"private-app\":null}")]
    [InlineData("statistics", null)]
    [InlineData("statistics", "{\"firstLaunchDate\":null,\"autoSwitchCount\":-1,\"typoFixCount\":0,\"shiftSwitchCount\":0,\"optionSwitchCount\":0}")]
    [InlineData("statistics", "{\"firstLaunchDate\":\"2026-12-05T12:34:56\",\"autoSwitchCount\":0,\"typoFixCount\":0,\"shiftSwitchCount\":0,\"optionSwitchCount\":0}")]
    [InlineData("statistics", "{\"firstLaunchDate\":null,\"autoSwitchCount\":0,\"typoFixCount\":0,\"shiftSwitchCount\":0,\"optionSwitchCount\":0,\"autoSwitchHours\":0}")]
    [InlineData("learnedWords", "[null]")]
    [InlineData("learnedWords", "null")]
    [InlineData("personalFrequency", "[]")]
    [InlineData("isRuntimeEnabled", "true")]
    [InlineData("updatesFeedUrl", "\"https://private-value.example/\"")]
    public void MalformedWindowsFieldsRejectTheEntireImport(string field, string? value)
    {
        var json = WindowsDocument().AsObject();
        if (value is null)
            json.Remove(field);
        else
        {
            // Вставьте необработанный JSON, чтобы неправильно сформированные фикстуры с
            // эскейп-последовательностями достигали реального парсера.
            json.Remove(field);
            string raw = json.ToJsonString();
            AssertRejectedWithoutModification(raw[..^1] + $",\"{field}\":{value}}}");
            return;
        }
        AssertRejectedWithoutModification(json.ToJsonString());
    }

    [Theory]
    [InlineData("themePreference", "\"Dark\"")]
    [InlineData("themePreference", "\"System, Light\"")]
    [InlineData("themePreference", "1")]
    [InlineData("themePreference", "\" dark\"")]
    [InlineData("soundEnabled", null)]
    [InlineData("islandInTerminalsEnabled", null)]
    [InlineData("islandInTerminalsEnabled", "null")]
    [InlineData("activeLayoutIDs", "[\"en\", \"en\"]")]
    [InlineData("activeLayoutIDs", "[\"en\", \"ru\", \"third\"]")]
    public void MalformedWindowsPreferencesRejectTheEntireImport(string field, string? value)
    {
        var json = WindowsDocument();
        var preferences = json["preferences"]!.AsObject();
        if (value is null)
            preferences.Remove(field);
        else
            preferences[field] = JsonNode.Parse(value);
        AssertRejectedWithoutModification(json.ToJsonString());
    }

    [Theory]
    [InlineData("language", "\"English\"")]
    [InlineData("language", "2")]
    [InlineData("word", "\"Clear\"")]
    [InlineData("word", "\"two words\"")]
    [InlineData("word", "\"vs\"")]
    [InlineData("count", "0")]
    [InlineData("count", "1")]
    [InlineData("firstConfirmed", "\"2026-12-05T12:34:56\"")]
    [InlineData("lastConfirmed", "\"1900-01-01T00:00:00Z\"")]
    [InlineData("promotedAt", "\"1900-01-01T00:00:00Z\"")]
    [InlineData("originApp", "\"\\u0000\"")]
    public void LearnedWordRecordsUseReviewedSnapshotValidation(string field, string value)
    {
        var json = WindowsDocument();
        json["learnedWords"]![0]![field] = JsonNode.Parse(value);
        AssertRejectedWithoutModification(json.ToJsonString());
    }

    [Theory]
    [InlineData("wordExceptions", "[\"Qwerty\"]")]
    [InlineData("appProfiles", "{\"private app\":{\"blockAutoSwitch\":true,\"blockInstantCorrection\":false,\"blockHotkeys\":false}}")]
    [InlineData("appProfiles", "{\"com.app.editor\":{\"blockAutoSwitch\":true,\"blockInstantCorrection\":false,\"blockHotkeys\":false,\"mode\":99}}")]
    [InlineData("manualLayoutOverrides", "{\"com.example\":\"\"}")]
    [InlineData("rememberedLayouts", "{\"private/app\":\"layout.en\"}")]
    [InlineData("createdAt", "9223372036854775807")]
    [InlineData("createdAt", "\"2026-12-05T12:34:56Z\"")]
    [InlineData("learnedWords", "[{\"lang\":\"EN\",\"word\":\"clear\",\"count\":1,\"firstConfirmed\":0,\"lastConfirmed\":1}]")]
    [InlineData("learnedWords", "[{\"lang\":\"en\",\"word\":\"clear\",\"count\":101,\"firstConfirmed\":0,\"lastConfirmed\":1}]")]
    [InlineData("learnedWords", "[{\"lang\":\"en\",\"word\":\"clear\",\"count\":2,\"firstConfirmed\":0,\"lastConfirmed\":1,\"promotedAt\":2}]")]
    [InlineData("learnedWords", "[{\"lang\":\"en\",\"word\":\"clear\",\"count\":1,\"firstConfirmed\":0,\"lastConfirmed\":1,\"promotedAt\":1}]")]
    [InlineData("learnedWords", "[{\"lang\":\"en\",\"word\":\"spanold\",\"count\":3,\"firstConfirmed\":10000,\"lastConfirmed\":3466000,\"promotedAt\":9999}]")]
    [InlineData("learnedWords", "[{\"lang\":\"en\",\"word\":\"spanold\",\"count\":3,\"firstConfirmed\":10000,\"lastConfirmed\":3466000,\"promotedAt\":3466001}]")]
    [InlineData("learnedWords", "[{\"lang\":\"en\",\"word\":\"spanold\",\"count\":3,\"firstConfirmed\":10000,\"lastConfirmed\":3466000,\"promotedAt\":2688400}]")]
    [InlineData("learnedWords", "[{\"lang\":\"en\",\"word\":\"spanold\",\"count\":1,\"firstConfirmed\":10000,\"lastConfirmed\":3466000,\"promotedAt\":3466000}]")]
    [InlineData("learnedWords", "[{\"lang\":\"en\",\"word\":\"spanold\",\"count\":3,\"firstConfirmed\":3466001,\"lastConfirmed\":3466000,\"promotedAt\":3466000}]")]
    [InlineData("learnedWords", "[{\"lang\":\"en\",\"word\":\"clear\",\"count\":1,\"firstConfirmed\":0,\"lastConfirmed\":1,\"originApp\":\"private app\"}]")]
    [InlineData("learnedWords", "[{\"lang\":\"en\",\"word\":\"clear\",\"count\":1,\"firstConfirmed\":0,\"lastConfirmed\":1,\"private-key\":true}]")]
    public void InvalidUpstreamFieldsRejectEvenWhenNotApplied(string field, string value)
    {
        var json = JsonNode.Parse(UpstreamJson)!;
        json[field] = JsonNode.Parse(value);
        AssertRejectedWithoutModification(json.ToJsonString());
    }

    [Fact]
    public void DuplicateKeysAndMalformedUnicodeAreRejectedWithSanitizedErrors()
    {
        string json = WindowsDocument().ToJsonString();
        AssertRejectedWithoutModification(json.Replace("\"formatVersion\":1", "\"formatVersion\":1,\"formatVersion\":1"));
        AssertRejectedWithoutModification(json.Replace("\"soundEnabled\":false", "\"soundEnabled\":false,\"soundEnabled\":true"));
        AssertRejectedWithoutModification(json.Replace("\"qwerty\":", "\"\\u0071werty\":\"private-value\",\"qwerty\":"));
        AssertRejectedWithoutModification(json[..^1] + ",\"\\uD800\":1}");
        AssertRejectedWithoutModification(json[..^1] + ",\"private-value\":\"\uD800\"}");
        AssertRejectedWithoutModification(UpstreamJson.Replace("\"formatVersion\": 1", "\"formatVersion\": 1, \"formatVersion\": 1"));
    }

    [Fact]
    public void CollectionCapsAndDuplicateLearnedKeysAreEnforced()
    {
        var json = WindowsDocument();
        var learned = json["learnedWords"]!.AsArray();
        learned.Add(learned[0]!.DeepClone());
        AssertRejectedWithoutModification(json.ToJsonString());

        json = WindowsDocument();
        learned = json["learnedWords"]!.AsArray();
        var template = learned[0]!.DeepClone();
        learned.Clear();
        for (int i = 0; i <= LearnedWordsStore.Capacity; i++)
        {
            var entry = template.DeepClone();
            entry["word"] = $"word{(char)('a' + i / 26)}{(char)('a' + i % 26)}";
            learned.Add(entry);
        }
        AssertRejectedWithoutModification(json.ToJsonString());

        json = WindowsDocument();
        var learnedPairs = json["autoLearned"]!.AsObject();
        for (int i = 0; i <= ExceptionsService.MaxAutoLearnedEntries; i++)
            learnedPairs[$"pair{i}"] = "corrected";
        AssertRejectedWithoutModification(json.ToJsonString());
    }

    [Theory]
    [InlineData("wordExceptions")]
    [InlineData("appProfiles")]
    [InlineData("manualLayoutOverrides")]
    [InlineData("rememberedLayouts")]
    public void UpstreamCollectionCapsRejectOversizedSource(string field)
    {
        var json = JsonNode.Parse(UpstreamJson)!;
        if (field == "wordExceptions")
        {
            var exceptions = json[field]!.AsArray();
            exceptions.Clear();
            for (int i = 0; i <= 10_000; i++)
                exceptions.Add($"exception{i}");
        }
        else
        {
            var map = json[field]!.AsObject();
            var value = map.First().Value!.DeepClone();
            map.Clear();
            for (int i = 0; i <= 2_000; i++)
            {
                map[$"com.app.{i}"] = value.DeepClone();
            }
        }
        AssertRejectedWithoutModification(json.ToJsonString());
    }

    [Fact]
    public void ImportDoesNotWriteLocalFilesUntilOwnerExplicitlySaves()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"Laywerty-Backup-{Guid.NewGuid():N}");
        try
        {
            string settingsPath = Path.Combine(directory, "settings.json");
            string wordsPath = Path.Combine(directory, "words.json");
            var settings = new SwitcherSettings();
            var store = new SettingsStore(settingsPath);
            var words = new LearnedWordsStore(settings, Dictionary, wordsPath);
            words.RestoreSnapshot(new([new("hello", Language.English, 1, Start, Start, null, null)]));
            store.Save(settings);
            words.Save();
            byte[] settingsBefore = File.ReadAllBytes(settingsPath);
            byte[] wordsBefore = File.ReadAllBytes(wordsPath);
            var service = new SettingsBackupService(settings, words);

            service.Import(WindowsDocument().ToJsonString());

            Assert.Equal(settingsBefore, File.ReadAllBytes(settingsPath));
            Assert.Equal(wordsBefore, File.ReadAllBytes(wordsPath));
            store.Save(settings);
            words.Save();
            var reloaded = store.Load();
            Assert.False(reloaded.IsLearningEnabled);
            Assert.Equivalent(settings, reloaded, strict: true);
            Assert.Equal(words.GetSnapshot().Entries.ToArray(),
                new LearnedWordsStore(reloaded, Dictionary, wordsPath).GetSnapshot().Entries.ToArray());
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static JsonNode WindowsDocument()
    {
        var settings = PopulatedSettings();
        return JsonNode.Parse(new SettingsBackupService(settings, PopulatedWords(settings)).Export(Start))!;
    }

    private static void AssertRejectedWithoutModification(string json)
    {
        var settings = PopulatedSettings();
        var words = PopulatedWords(settings);
        var service = new SettingsBackupService(settings, words);
        string before = JsonSerializer.Serialize(settings);
        var entriesBefore = words.GetSnapshot().Entries.ToArray();

        var error = Assert.Throws<InvalidDataException>(() => service.Import(json));

        Assert.Null(error.InnerException);
        Assert.DoesNotContain("private", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, JsonSerializer.Serialize(settings));
        Assert.Equal(entriesBefore, words.GetSnapshot().Entries.ToArray());
    }

    private static SwitcherSettings PopulatedSettings() => new(false, Start.AddHours(1))
    {
        IsRuntimeEnabled = true,
        IsAutoStartEnabled = true,
        IsInstantCorrectionEnabled = false,
        IsSoundEnabled = false,
        IsLayoutSoundEnabled = false,
        LayoutSoundName = "Glass",
        IsYoficatorEnabled = true,
        IsSplitShiftEnabled = false,
        IsPasteNoFormatEnabled = false,
        IsSingleShiftEnabled = false,
        IsDoubleShiftEnabled = false,
        IsSmartCaseEnabled = true,
        IsVerboseLogEnabled = true,
        IsIslandInTerminalsEnabled = false,
        IsLearningEnabled = false,
        UseTechnicalVocabulary = true,
        UseSpellingEvidence = true,
        IsGameModeEnabled = false,
        ThemePreference = ThemePreference.Dark,
        UpdatesAutoCheck = true,
        UpdatesAutoInstall = true,
        UpdatesPromptSeen = true,
        UpdatesLastCheckAt = Start,
        UpdatesLastFailureAt = Start.AddDays(-1),
        UpdatesLastSeenBuild = 42,
        UpdatesFeedUrl = "https://source.example/feed",
        ActiveLayoutIds = ["en", "ru"],
        IsPerAppLayoutEnabled = true,
        AppProfiles = new()
        {
            ["C:\\Apps\\Editor.exe"] = new(false, true, true) { Mode = CorrectionMode.Conservative },
            ["mode-only"] = new(false, false, false) { Mode = CorrectionMode.Contextual }
        },
        WordExceptions = ["qwerty", "привет"],
        AutoLearned = new() { ["qwerty"] = "йцукен" },
        ManualLayoutOverrides = new() { ["C:\\Apps\\Editor.exe"] = "ru" },
        RememberedLayouts = new() { ["C:\\Apps\\Editor.exe"] = "en" },
        GameModeDeniedApps = ImmutableHashSet.Create("C:\\Games\\Game.exe"),
        Statistics = new()
        {
            FirstLaunchDate = Start.AddYears(-1),
            AutoSwitchCount = 901,
            TypoFixCount = 1801,
            ShiftSwitchCount = 3601,
            OptionSwitchCount = 902
        }
    };

    private static SwitcherSettings LargeWindowsSettings()
    {
        var ids = Enumerable.Range(0, 2_001).Select(i => $"app.{i}").ToArray();
        return new SwitcherSettings
        {
            WordExceptions = Enumerable.Range(0, 10_001).Select(i => $"exception{i}").ToHashSet(),
            AppProfiles = ids.ToDictionary(id => id, _ => new ApplicationProfile()),
            ManualLayoutOverrides = ids.ToDictionary(id => id, _ => "en"),
            RememberedLayouts = ids.ToDictionary(id => id, _ => "ru"),
            GameModeDeniedApps = ids.ToImmutableHashSet(),
            AutoLearned = Enumerable.Range(0, ExceptionsService.MaxAutoLearnedEntries)
                .ToDictionary(i => $"pair{i}", _ => "corrected")
        };
    }


    private static LearnedWordsStore PopulatedWords(SwitcherSettings settings)
    {
        var words = new LearnedWordsStore(settings, Dictionary);
        words.RestoreSnapshot(new([
            new("clear", Language.English, 2, Start.AddDays(-50), Start,
                "C:\\Apps\\Editor.exe", Start.AddDays(-49)),
            new("бубен", Language.Russian, 1, Start, Start, null, null)
        ]));
        return words;
    }
}
