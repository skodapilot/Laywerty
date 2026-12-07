using System.Text.Json.Nodes;
using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Personalization;
using Laywerty.Core.Settings;

namespace Laywerty.Core.Tests.Personalization;

public class LearningTests : IDisposable
{
    private const Language En = Language.English;
    private const Language Ru = Language.Russian;
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch.AddYears(30);
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"Laywerty-Learning-{Guid.NewGuid():N}");
    private readonly SwitcherSettings settings = new();
    private readonly IWordDictionary dictionary = WordDictionary.Load(new StringReader("clear\nhello\n"), new StringReader("привет\n"));

    private LearnedWordsStore Manual(string? path = null) => new(settings, dictionary, path);
    private PersonalFrequencyStore Frequency(LearnedWordsStore manual, string? path = null) =>
        new(settings, new FrequencyDictionary(), manual, path);

    private static RecordOutcome Confirm(LearnedWordsStore store, string word, DateTimeOffset at) =>
        store.RecordManualFix(new(word, En), new("ыыы", Ru), at);

    [Fact]
    public void ManualPromotionIsPermanentUntilRevokedBelowThreshold()
    {
        var store = Manual();
        Assert.Equal(RecordOutcome.Recorded, Confirm(store, "ClEar!", Start));
        Assert.False(store.IsActive("clear", En));
        Assert.Equal(RecordOutcome.Promoted, Confirm(store, "clear", Start.AddDays(30)));
        Assert.True(store.IsActive("clear", En));
        Assert.False(store.IsActive("clear", Ru));
        Assert.Equal(RecordOutcome.Recorded, Confirm(store, "clear", Start.AddDays(40)));
        Assert.Equal(3, Assert.Single(store.GetSnapshot().Entries).Count);
        store.RevokeRecord("clear", En);
        Assert.True(store.IsActive("clear", En));
        store.RevokeRecord("clear", En);
        Assert.False(store.IsActive("clear", En));
        Assert.Equal(RecordOutcome.Recorded, Confirm(store, "clear", Start.AddDays(41)));
        Assert.Equal(1, Assert.Single(store.GetSnapshot().Entries).Count);
        store.RevokeRecord("clear", En);
        store.RevokeRecord("clear", En);
        Assert.Empty(store.GetSnapshot().Entries);
    }

    [Theory]
    [InlineData("hh", "рр", false, true)]
    [InlineData("sc", "ыс", false, true)]
    [InlineData("bsc", "он", false, true)]
    [InlineData("jy", "он", false, false)]
    [InlineData("vs", "мы", false, false)]
    [InlineData("q", "й", false, false)]
    [InlineData("hh", "123", false, false)]
    [InlineData("hр", "ыы", false, false)]
    [InlineData("hello world", "ыыы", false, false)]
    [InlineData("hh", "рр", true, false)]
    public void ShortTokenGateUsesExplicitOriginalDictionaryEvidence(
        string target, string original, bool resynced, bool accepted)
    {
        var store = Manual();
        store.RecordManualFix(new(target, En), new(original, Ru), Start, resynced);
        Assert.Equal(accepted ? 1 : 0, store.GetSnapshot().Entries.Length);
    }

    [Fact]
    public void BoundaryEvidenceIncludesManualAndNonDictionaryFrequencyButInstantOnlyManual()
    {
        var manual = Manual();
        var frequency = Frequency(manual);
        Confirm(manual, "bsc", Start);
        Confirm(manual, "bsc", Start.AddDays(1));
        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(i == 4 ? BumpOutcome.Promoted : BumpOutcome.Bumped,
                frequency.Bump(new("novel", En), new("ыыы", Ru), Start.AddDays(i)));
            frequency.Bump(new("clear", En), new("ыыы", Ru), Start.AddDays(i));
        }
        var evidence = manual.GetEvidence(frequency);
        Assert.True(evidence.LearnedWords[En].SetEquals(["bsc", "novel"]));
        Assert.True(evidence.InstantLearnedWords[En].SetEquals(["bsc"]));
        Assert.True(frequency.IsPromoted("clear", En));
        Assert.Empty(evidence.LearnedWords[Ru]);
        Assert.True(LanguageDetector.LearnedHitApplies("bsc", En, evidence.LearnedWords));

        new ExceptionsService(settings).LearnException("novel", "тщмуд");
        Assert.False(manual.GetEvidence(frequency).LearnedWords[En].Contains("novel"));
        Assert.Equal("тщмуд", manual.GetEvidence(frequency).LearnedExceptions["novel"]);
        settings.IsLearningEnabled = false;
        Assert.Empty(manual.GetEvidence(frequency).LearnedWords[En]);
        Assert.Empty(manual.GetEvidence(frequency).InstantLearnedWords[En]);
        Assert.Empty(manual.GetEvidence(frequency).LearnedExceptions);
        Assert.Equal(RecordOutcome.Rejected, Confirm(manual, "newword", Start));
        Assert.Equal(BumpOutcome.Rejected, frequency.Bump(new("newword", En), null, Start));
        Assert.True(evidence.LearnedWords[En].SetEquals(["bsc", "novel"])); // отсоединённый неизменяемый снимок
        settings.IsLearningEnabled = true;
        Assert.True(manual.IsActive("bsc", En));
        Assert.False(manual.IsActive("newword", En));
    }

    [Fact]
    public void FrequencyRejectsJunkShortMixedAndDictionaryOrManualProjection()
    {
        var manual = Manual();
        var frequency = Frequency(manual);
        Confirm(manual, "bsc", Start);
        Confirm(manual, "bsc", Start.AddDays(1));
        Assert.Equal(BumpOutcome.Rejected, frequency.Bump(new("сдуфк", Ru), new("clear", En), Start));
        Assert.Equal(BumpOutcome.Rejected, frequency.Bump(new("иыс", Ru), new("bsc", En), Start));
        Assert.Equal(BumpOutcome.Rejected, frequency.Bump(new("bsc", En), null, Start));
        Assert.Equal(BumpOutcome.Rejected, frequency.Bump(new("an", En), null, Start));
        Assert.Equal(BumpOutcome.Rejected, frequency.Bump(new("aнa", En), null, Start));
        Assert.Equal(0, frequency.Count);
        Assert.Equal(BumpOutcome.Bumped, frequency.Bump(new("Novel!", En), new("тщмуд", Ru), Start));
        Assert.Equal(1, frequency.Count);
    }

    [Fact]
    public void MalformedExplicitReadingsCannotCreateVocabularyOrBypassProjectionCheck()
    {
        var manual = Manual();
        var frequency = Frequency(manual);
        Assert.Equal(RecordOutcome.Rejected, manual.RecordManualFix(new("clear", En), new("ы\0ы", Ru), Start));
        Assert.Equal(BumpOutcome.Rejected, frequency.Bump(new("clear", En), new("\0", Ru), Start));
        Assert.Equal(RecordOutcome.Rejected, manual.RecordManualFix(new("cle\ud800ar", En), new("ыыы", Ru), Start));
        Assert.Equal(BumpOutcome.Rejected, frequency.Bump(new("cle\ud800ar", En), null, Start));
        Assert.Empty(manual.GetSnapshot().Entries);
        Assert.Equal(0, frequency.Count);
    }

    [Fact]
    public void DetectorUsesLearnedEvidenceWithoutOverridingTheNativeIncumbent()
    {
        var manual = Manual();
        var frequency = Frequency(manual);
        var detector = new LanguageDetector(dictionary);
        var request = new DetectionRequest(new("иыс", Ru), new("bsc", En), En);
        Assert.False(detector.Detect(request).ShouldSwitch);
        Confirm(manual, "bsc", Start);
        Confirm(manual, "bsc", Start.AddDays(1));
        var evidence = manual.GetEvidence(frequency);
        var result = detector.Detect(request with { LearnedWords = evidence.LearnedWords });
        Assert.True(result.ShouldSwitch);
        Assert.Equal("bsc", result.Replacement);

        // Явно восстановленные записи A не могут обойти независимую воротную систему кандидата детектора.
        var restored = new LearnedWordsSnapshot([new("jy", En, 2, Start, Start.AddDays(1), null, Start.AddDays(1))]);
        Assert.True(manual.RestoreSnapshot(restored));
        evidence = manual.GetEvidence(frequency);
        Assert.True(evidence.LearnedWords[En].Contains("jy"));
        Assert.False(detector.Detect(new DetectionRequest(new("он", Ru), new("jy", En), Ru)
        {
            LearnedWords = evidence.LearnedWords
        }).ShouldSwitch);
    }

    [Fact]
    public void LateUnpromotedConfirmationRestartsWindowAndOldActiveEntrySurvives()
    {
        var manual = Manual();
        Confirm(manual, "bsc", Start);
        Assert.Equal(RecordOutcome.Recorded, Confirm(manual, "bsc", Start.AddDays(31)));
        Assert.False(manual.IsActive("bsc", En));
        Assert.Equal(Start.AddDays(31), Assert.Single(manual.GetSnapshot().Entries).FirstConfirmed);

        var old = new LearnedWordsSnapshot([new("clear", En, 2, Start, Start.AddDays(1), null, null)]);
        Assert.True(manual.RestoreSnapshot(old));
        Assert.True(manual.IsActive("clear", En));
        Assert.Equal(RecordOutcome.Recorded, Confirm(manual, "clear", Start.AddDays(60)));
        var entry = Assert.Single(manual.GetSnapshot().Entries);
        Assert.Equal(Start.AddDays(1), entry.PromotedAt);
        Assert.Equal(3, entry.Count);
    }

    [Fact]
    public void StoresEvictOldestSingletonFirstIncludingNewcomerIfAllOthersRepeated()
    {
        var manual = Manual();
        for (int i = 0; i < LearnedWordsStore.Capacity - 1; i++)
        {
            Confirm(manual, Word(i), Start.AddMinutes(i));
            Confirm(manual, Word(i), Start.AddMinutes(i + 1));
        }
        Confirm(manual, "oldweak", Start.AddDays(1));
        Assert.Equal(RecordOutcome.Capped, Confirm(manual, "newweak", Start.AddDays(2)));
        Assert.DoesNotContain(manual.GetSnapshot().Entries, entry => entry.Word == "oldweak");
        Confirm(manual, "newweak", Start.AddDays(3));
        Assert.Equal(RecordOutcome.Capped, Confirm(manual, "loner", Start.AddDays(4)));
        Assert.DoesNotContain(manual.GetSnapshot().Entries, entry => entry.Word == "loner");
        Assert.Equal(LearnedWordsStore.Capacity, manual.GetSnapshot().Entries.Length);

        var frequency = Frequency(manual);
        for (int i = 0; i < PersonalFrequencyStore.Capacity - 1; i++)
            for (int count = 0; count < 2; count++)
                frequency.Bump(new(Word(i), En), null, Start.AddMinutes(i + count));
        frequency.Bump(new("oldweak", En), null, Start.AddDays(2));
        Assert.Equal(BumpOutcome.Capped, frequency.Bump(new("newweak", En), null, Start.AddDays(3)));
        Assert.Equal(PersonalFrequencyStore.Capacity, frequency.Count);
        // Ещё четыре подтверждения повысят выжившего синглтона.
        for (int i = 0; i < 4; i++)
            frequency.Bump(new("oldweak", En), null, Start.AddDays(4 + i));
        Assert.False(frequency.IsPromoted("oldweak", En));
    }

    [Fact]
    public void ManualSnapshotAndLocalFilePreserveCountsDatesAndDeletion()
    {
        string path = Path.Combine(directory, "manual.json");
        var manual = Manual(path);
        manual.RecordManualFix(new("clear", En), new("сдуфк", Ru), Start, originApp: "editor");
        manual.RecordManualFix(new("clear", En), new("сдуфк", Ru), Start.AddDays(1), originApp: "editor");
        manual.RecordManualFix(new("clear", En), new("сдуфк", Ru), Start.AddDays(40), originApp: "editor");
        Confirm(manual, "bsc", Start);
        var snapshot = manual.GetSnapshot();
        manual.Save();
        var reader = Manual(path);
        Assert.Equal(snapshot.Entries.ToArray(), reader.GetSnapshot().Entries.ToArray());
        Assert.Equal(Start.AddDays(1), snapshot.Entries.Single(x => x.Word == "clear").PromotedAt);
        Assert.True(reader.IsActive("clear", En));
        Assert.False(reader.IsActive("bsc", En));
        var restored = Manual();
        Assert.True(restored.RestoreSnapshot(snapshot));
        Assert.Equal(snapshot.Entries.ToArray(), restored.GetSnapshot().Entries.ToArray());
        Assert.Throws<InvalidDataException>(() => new LearnedWordsSnapshot([snapshot.Entries[0], snapshot.Entries[0]]));
        Assert.Throws<InvalidDataException>(() => new LearnedWordsSnapshot([snapshot.Entries[0] with { Count = 0 }]));
        settings.IsLearningEnabled = false;
        Assert.True(restored.RestoreSnapshot(new LearnedWordsSnapshot([])));
        Assert.Empty(restored.GetSnapshot().Entries);
        reader.RemoveAll();
        reader.Save();
        Assert.Empty(Manual(path).GetSnapshot().Entries);
        Assert.Equal(2, snapshot.Entries.Length);
    }

    [Fact]
    public void ExplicitSnapshotRestoreRoundTripsWhileLearningIsDisabledWithoutExposingEvidence()
    {
        var source = Manual();
        Confirm(source, "clear", Start);
        Confirm(source, "clear", Start.AddDays(1));
        Confirm(source, "bsc", Start);
        var snapshot = source.GetSnapshot();

        settings.IsLearningEnabled = false;
        string path = Path.Combine(directory, "restored.json");
        var restored = Manual(path);
        Assert.True(restored.RestoreSnapshot(snapshot));
        Assert.False(settings.IsLearningEnabled);
        Assert.Equal(snapshot.Entries.ToArray(), restored.GetSnapshot().Entries.ToArray());
        Assert.Equal(RecordOutcome.Rejected, Confirm(restored, "bsc", Start.AddDays(1)));
        Assert.False(restored.IsActive("clear", En));
        Assert.Empty(restored.ActiveKeys(En));
        Assert.Empty(restored.GetEvidence(Frequency(restored)).InstantLearnedWords[En]);

        restored.Save();
        var reloaded = Manual(path);
        Assert.Equal(snapshot.Entries.ToArray(), reloaded.GetSnapshot().Entries.ToArray());
        Assert.False(reloaded.IsActive("clear", En));
        Assert.Empty(reloaded.GetEvidence(Frequency(reloaded)).LearnedWords[En]);

        settings.IsLearningEnabled = true;
        Assert.True(reloaded.IsActive("clear", En));
        Assert.False(reloaded.IsActive("bsc", En));
        Assert.Equal(RecordOutcome.Promoted, Confirm(reloaded, "bsc", Start.AddDays(1)));
    }

    [Fact]
    public void SnapshotValidationRejectsInvalidWordsLanguagesAndTimestampOrder()
    {
        var entry = new LearnedWordEntry("clear", En, 2, Start, Start.AddDays(5), null, Start.AddDays(5));
        Assert.Throws<InvalidDataException>(() => new LearnedWordsSnapshot([entry with { Word = "Clear" }]));
        Assert.Throws<InvalidDataException>(() => new LearnedWordsSnapshot([entry with { Word = "test word" }]));
        Assert.Throws<InvalidDataException>(() => new LearnedWordsSnapshot([entry with { Word = "abcд" }]));
        Assert.Throws<InvalidDataException>(() => new LearnedWordsSnapshot([entry with { Language = (Language)99 }]));
        Assert.Throws<InvalidDataException>(() => new LearnedWordsSnapshot([entry with { LastConfirmed = Start.AddDays(-1) }]));
        Assert.Throws<InvalidDataException>(() => new LearnedWordsSnapshot([entry with { PromotedAt = Start.AddDays(6) }]));
        Assert.Throws<InvalidDataException>(() => new LearnedWordsSnapshot([entry with { Count = 1 }]));
        Assert.Throws<InvalidDataException>(() => new LearnedWordsSnapshot([entry with { OriginApp = "a\0b" }]));
    }

    [Fact]
    public void FrequencyPersistenceHonorsDifferentThresholdsAndClearsDeletedEntries()
    {
        string path = Path.Combine(directory, "frequency.json");
        var manual = Manual();
        var frequency = Frequency(manual, path);
        frequency.Bump(new("single", En), null, Start);
        for (int i = 0; i < 2; i++)
        {
            frequency.Bump(new("clear", En), null, Start.AddDays(i));
            frequency.Bump(new("novel", En), null, Start.AddDays(i));
        }
        frequency.Save();
        Assert.Equal(1, Frequency(manual, path).Count);
        frequency.Bump(new("novel", En), null, Start.AddDays(2));
        frequency.Save();
        Assert.Equal(2, Frequency(manual, path).Count);
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal(2, json["entries"]!.AsArray().Count);
        Assert.DoesNotContain("single", File.ReadAllText(path));
        settings.IsLearningEnabled = false;
        frequency.Unlearn("clear", En);
        frequency.Save();
        Assert.Equal(1, Frequency(manual, path).Count);
        frequency.RemoveAll();
        frequency.Save();
        Assert.Equal(0, Frequency(manual, path).Count);
    }

    [Theory]
    [InlineData("bsc")]
    [InlineData("aqz")]
    public void FrequencyStorageRejectsCoresThatCannotBeConfirmed(string impossible)
    {
        string path = Path.Combine(directory, "frequency.json");
        var manual = Manual();
        var dictionary = new FrequencyDictionary("qz");
        PersonalFrequencyStore Open() => new(settings, dictionary, manual, path);
        var frequency = Open();
        Assert.Equal(BumpOutcome.Rejected, frequency.Bump(new(impossible, En), null, Start));
        for (int i = 0; i < 5; i++)
            frequency.Bump(new("novel", En), null, Start.AddDays(i));
        frequency.Save();
        Assert.True(Open().IsPromoted("novel", En));

        var json = JsonNode.Parse(File.ReadAllText(path))!;
        json["entries"]![0]!["word"] = impossible;
        string invalid = json.ToJsonString();
        File.WriteAllText(path, invalid);
        var error = Assert.Throws<InvalidDataException>(() => Open());
        Assert.DoesNotContain(impossible, error.Message);
        frequency.Bump(new("novel", En), null, Start.AddDays(5));
        Assert.Throws<InvalidDataException>(frequency.Save);
        Assert.Equal(invalid, File.ReadAllText(path));
    }

    [Fact]
    public void FrequencyLoadPreservesEligibleHistoricalDictionaryClassifications()
    {
        string path = Path.Combine(directory, "frequency.json");
        var manual = Manual();
        var frequency = Frequency(manual, path);
        for (int i = 0; i < 2; i++)
            frequency.Bump(new("clear", En), null, Start.AddDays(i));
        for (int i = 0; i < 5; i++)
            frequency.Bump(new("novel", En), null, Start.AddDays(i));
        frequency.Save();

        // Симуляция изменения членства словаря с момента предыдущих подтверждений.
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        var entries = json["entries"]!.AsArray();
        entries.Single(entry => entry!["word"]!.GetValue<string>() == "clear")!["word"] = "former";
        entries.Single(entry => entry!["word"]!.GetValue<string>() == "novel")!["word"] = "clear";
        File.WriteAllText(path, json.ToJsonString());

        var reloaded = Frequency(manual, path);
        Assert.Equal(2, reloaded.Count);
        Assert.True(reloaded.IsPromoted("clear", En));
        Assert.Contains("clear", reloaded.PromotedNonDictionaryKeys(En));
        Assert.False(reloaded.IsPromoted("former", En));
        Assert.Equal(BumpOutcome.Bumped, reloaded.Bump(new("clear", En), null, Start.AddDays(5)));
        Assert.DoesNotContain("clear", reloaded.PromotedNonDictionaryKeys(En));
        reloaded.Save();
        Assert.Equal(2, Frequency(manual, path).Count);
    }

    [Theory]
    [InlineData("formatVersion", "2", true)]
    [InlineData("formatVersion", "\"1\"", false)]
    [InlineData("storeKind", "\"personalFrequency\"", false)]
    [InlineData("entries", "null", false)]
    public void UnsupportedOrInvalidStorageCannotBeOverwritten(string property, string replacement, bool unsupported)
    {
        string path = Path.Combine(directory, "manual.json");
        var manual = Manual(path);
        Confirm(manual, "clear", Start);
        manual.Save();
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        json[property] = JsonNode.Parse(replacement);
        string invalid = json.ToJsonString();
        File.WriteAllText(path, invalid);
        Type exception = unsupported ? typeof(NotSupportedException) : typeof(InvalidDataException);
        Assert.Throws(exception, () => Manual(path));
        Confirm(manual, "world", Start);
        Assert.Throws(exception, manual.Save);
        Assert.Equal(invalid, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("\"lastConfirmed\":\"2000-01-01T00:00:00\"", false)]
    [InlineData("\"lastConfirmed\":\"2000-01-01\"", false)]
    [InlineData("\"count\":0", false)]
    [InlineData("\"unknown\":true", true)]
    [InlineData("\"word\":\"PRIVATE\",\"word\":\"clear\"", true)]
    public void LocalStorageRejectsMalformedEntryFieldsWithoutRevealingVocabulary(string field, bool append)
    {
        string path = Path.Combine(directory, "manual.json");
        var manual = Manual(path);
        Confirm(manual, "clear", Start);
        manual.Save();
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        var entry = json["entries"]![0]!.AsObject();
        string invalid;
        if (append)
            invalid = json.ToJsonString().Replace("\"word\":\"clear\"", "\"word\":\"clear\"," + field);
        else
        {
            var property = JsonNode.Parse("{" + field + "}")!.AsObject().First();
            entry[property.Key] = property.Value!.DeepClone();
            invalid = json.ToJsonString();
        }
        File.WriteAllText(path, invalid);
        var failure = Assert.Throws<InvalidDataException>(() => Manual(path));
        Assert.DoesNotContain("clear", failure.Message);
        Assert.DoesNotContain("PRIVATE", failure.Message);
        Assert.Null(failure.InnerException);
    }

    [Fact]
    public void ExplicitDeletionWorksWhenLearningDisabledAndSaveIsRetryable()
    {
        string path = Path.Combine(directory, "manual.json");
        var manual = Manual(path);
        Confirm(manual, "clear", Start);
        manual.Save();
        string previous = File.ReadAllText(path);
        Confirm(manual, "clear", Start.AddDays(1));
        // Windows не позволяет атоменную замену, пока другой дескриптор запрещает совместное использование
        // удаления.
        if (OperatingSystem.IsWindows())
        {
            using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var error = Record.Exception(manual.Save);
            Assert.True(error is IOException or UnauthorizedAccessException);
            Assert.Equal(previous, File.ReadAllText(path));
            Assert.Single(Directory.GetFiles(directory));
        }
        manual.Save();
        Assert.True(Manual(path).IsActive("clear", En));
        settings.IsLearningEnabled = false;
        manual.DeleteLocalData();
        Assert.False(File.Exists(path));
        Assert.Empty(manual.GetSnapshot().Entries);
        var frequency = Frequency(manual, Path.Combine(directory, "frequency.json"));
        settings.IsLearningEnabled = true;
        frequency.Bump(new("clear", En), null, Start);
        frequency.Bump(new("clear", En), null, Start.AddDays(1));
        frequency.Save();
        settings.IsLearningEnabled = false;
        frequency.DeleteLocalData();
        Assert.Empty(Directory.GetFiles(directory));
        Assert.Equal(0, frequency.Count);
    }

    [Fact]
    public void FeedbackAppliesOneShotRevertToggleAndRevertOfRevert()
    {
        var manual = Manual();
        var frequency = Frequency(manual);
        var feedback = new CorrectionFeedbackTracker(settings, manual, frequency);
        var original = new LayoutCandidate("руддщ", Ru);
        var corrected = new LayoutCandidate("hello", En);
        Assert.Equal(FeedbackVerdict.ManualFix, feedback.ConfirmManualFix(original, corrected, Start));
        Assert.Equal(FeedbackVerdict.ToggleOfManualFix, feedback.ConfirmManualFix(corrected, original, Start.AddSeconds(10)));
        Assert.Empty(manual.GetSnapshot().Entries);
        Assert.Equal(FeedbackVerdict.ManualFix, feedback.ConfirmManualFix(original, corrected, Start.AddSeconds(11)));
        Assert.Equal(FeedbackVerdict.ManualFix, feedback.ConfirmManualFix(original, corrected, Start.AddSeconds(12)));
        Assert.True(manual.IsActive("hello", En));
        for (int i = 0; i < 5; i++)
            frequency.Bump(corrected, original, Start.AddSeconds(i));
        Assert.True(frequency.IsPromoted("hello", En));
        feedback.RecordAutoCorrection(original, corrected, wasLearned: true, Start.AddSeconds(20));
        Assert.Equal(FeedbackVerdict.RevertOfAutoCorrection,
            feedback.ConfirmManualFix(new("HELLO", En), original, Start.AddSeconds(28)));
        Assert.False(manual.IsActive("hello", En));
        Assert.False(frequency.IsPromoted("hello", En));
        Assert.Equal("hello", settings.AutoLearned["руддщ"]);
        Assert.Equal(FeedbackVerdict.RevertOfRevert,
            feedback.ConfirmManualFix(original, corrected, Start.AddSeconds(43)));
        Assert.Empty(settings.AutoLearned);
        Assert.Equal(FeedbackVerdict.ManualFix, feedback.ConfirmManualFix(original, corrected, Start.AddSeconds(44)));
    }

    [Fact]
    public void FeedbackRespectsWindowsResetAndOptOut()
    {
        var manual = Manual();
        var feedback = new CorrectionFeedbackTracker(settings, manual, Frequency(manual));
        var original = new LayoutCandidate("руддщ", Ru);
        var corrected = new LayoutCandidate("hello", En);
        feedback.RecordAutoCorrection(original, corrected, false, Start);
        Assert.Equal(FeedbackVerdict.ManualFix, feedback.ConfirmManualFix(corrected, original, Start.AddSeconds(9), resynced: true));
        feedback.RecordAutoCorrection(original, corrected, false, Start);
        feedback.Reset();
        Assert.Equal(FeedbackVerdict.ManualFix, feedback.ConfirmManualFix(corrected, original, Start, resynced: true));
        settings.IsLearningEnabled = false;
        feedback.RecordAutoCorrection(original, corrected, false, Start);
        Assert.Equal(FeedbackVerdict.Disabled, feedback.ConfirmManualFix(corrected, original, Start));
        settings.IsLearningEnabled = true;
        Assert.Equal(FeedbackVerdict.ManualFix, feedback.ConfirmManualFix(corrected, original, Start, resynced: true));
        Assert.Empty(settings.AutoLearned);
        Assert.Empty(manual.GetSnapshot().Entries);
    }

    [Fact]
    public void ConfirmedUndoClearsContextAndRepeatedUndoDoesNotAddFeedback()
    {
        var manual = Manual();
        var frequency = Frequency(manual);
        var feedback = new CorrectionFeedbackTracker(settings, manual, frequency);
        var original = new LayoutCandidate("руддщ", Ru);
        var corrected = new LayoutCandidate("hello", En);
        var context = new DetectionContext();
        feedback.ConfirmManualFix(original, corrected, Start);
        Assert.Equal(1, Assert.Single(manual.GetSnapshot().Entries).Count);

        context.RecordLandedWord(En, false, replacingLast: false);
        context.RecordLandedWord(En, true, replacingLast: false);
        context.SetContextLanguage(En); // Намеренный выбор языка — это не обратная связь
        var detector = new LanguageDetector(dictionary);
        Assert.False(detector.Detect(new DetectionRequest(corrected, original, En)).ShouldSwitch); // обычное воздержание
        Assert.Empty(settings.AutoLearned);
        Assert.Equal(1, Assert.Single(manual.GetSnapshot().Entries).Count);
        Assert.Equal(0, frequency.Count);

        feedback.ConfirmManualFix(original, corrected, Start.AddSeconds(1));
        Assert.True(manual.IsActive("hello", En));
        Assert.True(feedback.ConfirmUndo(original, corrected, Start.AddSeconds(2), context));
        Assert.Empty(context.ContextSlots);
        Assert.Null(context.PreviousLanguage);
        Assert.Empty(manual.GetSnapshot().Entries);
        Assert.Equal("hello", Assert.Single(settings.AutoLearned).Value);

        feedback.ConfirmUndo(original, corrected, Start.AddSeconds(2), context);
        Assert.Empty(manual.GetSnapshot().Entries);
        Assert.Equal("hello", Assert.Single(settings.AutoLearned).Value);
        Assert.Equal(0, frequency.Count);
    }

    [Fact]
    public void ConfirmedUndoClearsContextEvenWhenLearningIsDisabled()
    {
        settings.IsLearningEnabled = false;
        var manual = Manual();
        var feedback = new CorrectionFeedbackTracker(settings, manual, Frequency(manual));
        var context = new DetectionContext();
        context.SetContextLanguage(En);
        context.RecordLandedWord(En, true, replacingLast: false);
        Assert.False(feedback.ConfirmUndo(new("руддщ", Ru), new("hello", En), Start, context));
        Assert.Empty(context.ContextSlots);
        Assert.Null(context.PreviousLanguage);
        Assert.Empty(settings.AutoLearned);
    }

    [Fact]
    public void ExplicitUndoOfLearnedCorrectionUnlearnsBothStoresAndSupportsRevertOfRevert()
    {
        var manual = Manual();
        var frequency = Frequency(manual);
        var feedback = new CorrectionFeedbackTracker(settings, manual, frequency);
        var original = new LayoutCandidate("руддщ", Ru);
        var corrected = new LayoutCandidate("hello", En);
        for (int i = 0; i < 5; i++)
            frequency.Bump(corrected, original, Start.AddSeconds(i));
        // Ожидаемое подтверждение удаляется также, когда C был повышен.
        Confirm(manual, "hello", Start);
        Assert.True(frequency.IsPromoted("hello", En));
        settings.IsLearningEnabled = false;
        Assert.False(feedback.ConfirmUndo(original, corrected, Start.AddMinutes(1)));
        settings.IsLearningEnabled = true;
        Assert.Single(manual.GetSnapshot().Entries);
        Assert.True(frequency.IsPromoted("hello", En));
        Assert.True(feedback.ConfirmUndo(original, corrected, Start.AddMinutes(2)));
        Assert.Empty(manual.GetSnapshot().Entries);
        Assert.Equal(0, frequency.Count);
        Assert.Equal("hello", settings.AutoLearned["руддщ"]);
        Assert.Equal(FeedbackVerdict.RevertOfRevert,
            feedback.ConfirmManualFix(original, corrected, Start.AddMinutes(2).AddSeconds(1)));
        Assert.Empty(settings.AutoLearned);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PunctuationBearingReadingSupportsManualConfirmationAndReversion(bool explicitUndo)
    {
        var manual = Manual();
        var frequency = Frequency(manual);
        var feedback = new CorrectionFeedbackTracker(settings, manual, frequency);
        var original = new LayoutCandidate(",e,ty", En);
        var corrected = new LayoutCandidate("бубен", Ru);
        Assert.Equal("бубен", manual.NormalizedLearnableCore(corrected, original));
        Assert.Equal(FeedbackVerdict.ManualFix, feedback.ConfirmManualFix(original, corrected, Start));
        Assert.Equal(1, Assert.Single(manual.GetSnapshot().Entries).Count);
        Assert.Equal(FeedbackVerdict.ToggleOfManualFix, feedback.ConfirmManualFix(corrected, original, Start.AddSeconds(10)));
        Assert.Empty(manual.GetSnapshot().Entries);
        Assert.Equal(FeedbackVerdict.ManualFix, feedback.ConfirmManualFix(original, corrected, Start.AddSeconds(11)));
        Assert.Equal(FeedbackVerdict.ManualFix, feedback.ConfirmManualFix(original, corrected, Start.AddSeconds(12)));
        Assert.True(manual.IsActive("бубен", Ru));
        for (int i = 0; i < 5; i++)
            frequency.Bump(corrected, original, Start.AddSeconds(i));
        Assert.True(frequency.IsPromoted("бубен", Ru));

        if (explicitUndo)
            Assert.True(feedback.ConfirmUndo(original, corrected, Start.AddSeconds(20)));
        else
        {
            feedback.RecordAutoCorrection(original, corrected, wasLearned: true, Start.AddSeconds(20));
            Assert.Equal(FeedbackVerdict.RevertOfAutoCorrection,
                feedback.ConfirmManualFix(corrected, original, Start.AddSeconds(28)));
        }
        Assert.Empty(manual.GetSnapshot().Entries);
        Assert.Equal(0, frequency.Count);
        Assert.Equal("бубен", settings.AutoLearned[",e,ty"]);
        Assert.Equal(FeedbackVerdict.RevertOfRevert,
            feedback.ConfirmManualFix(original, corrected, Start.AddSeconds(30)));
        Assert.Empty(settings.AutoLearned);
    }

    [Theory]
    [InlineData("hello 123")]
    [InlineData(" hello")]
    [InlineData("hello ")]
    [InlineData("hello\t123")]
    [InlineData("hello\u00a0123")]
    [InlineData("hello\n123")]
    public void MultiTokenReadingsAreRejectedAtBothLearningStoreBoundaries(string invalid)
    {
        var manual = Manual();
        var frequency = Frequency(manual);
        Assert.Equal(RecordOutcome.Rejected, manual.RecordManualFix(new(invalid, En), new("ыыы", Ru), Start));
        Assert.Equal(RecordOutcome.Rejected, manual.RecordManualFix(new("бубен", Ru), new(invalid, En), Start));
        Assert.Equal(BumpOutcome.Rejected, frequency.Bump(new(invalid, En), null, Start));
        Assert.Equal(BumpOutcome.Rejected, frequency.Bump(new("бубен", Ru), new(invalid, En), Start));
        Assert.Empty(manual.GetSnapshot().Entries);
        Assert.Equal(0, frequency.Count);
    }

    [Theory]
    [InlineData("hello 123")]
    [InlineData(" hello")]
    [InlineData("hello ")]
    [InlineData("hello\t123")]
    [InlineData("hello\u00a0123")]
    public void MultiTokenFeedbackCannotRecordOrRevertAuthorizedVocabulary(string invalid)
    {
        var manual = Manual();
        var frequency = Frequency(manual);
        var feedback = new CorrectionFeedbackTracker(settings, manual, frequency);
        var invalidReading = new LayoutCandidate(invalid, En);
        var corrected = new LayoutCandidate("бубен", Ru);
        Assert.Equal(FeedbackVerdict.ManualFix, feedback.ConfirmManualFix(invalidReading, corrected, Start));
        Assert.Equal(FeedbackVerdict.ManualFix, feedback.ConfirmManualFix(corrected, invalidReading, Start));
        Assert.Empty(manual.GetSnapshot().Entries);

        var validOriginal = new LayoutCandidate(",e,ty", En);
        manual.RecordManualFix(corrected, validOriginal, Start);
        manual.RecordManualFix(corrected, validOriginal, Start.AddDays(1));
        Assert.True(manual.IsActive("бубен", Ru));
        feedback.RecordAutoCorrection(invalidReading, corrected, wasLearned: true, Start.AddDays(1));
        Assert.Equal(FeedbackVerdict.ManualFix, feedback.ConfirmManualFix(corrected, validOriginal, Start.AddDays(1), resynced: true));
        Assert.False(feedback.ConfirmUndo(invalidReading, corrected, Start.AddDays(1)));
        Assert.False(feedback.ConfirmUndo(corrected, invalidReading, Start.AddDays(1)));
        Assert.True(manual.IsActive("бубен", Ru));
        Assert.Empty(settings.AutoLearned);
    }

    [Theory]
    [InlineData("123", "456")]
    [InlineData("[].", "!?/")]
    [InlineData("123", "!?/")]
    [InlineData("１２３", "٤٥٦")]
    [InlineData("—!?", "...")]
    public void CorrectionFeedbackRejectsPairsWithoutAWordBearingReading(string originalText, string correctedText)
    {
        var manual = Manual();
        var frequency = Frequency(manual);
        var feedback = new CorrectionFeedbackTracker(settings, manual, frequency);
        var original = new LayoutCandidate(originalText, En);
        var corrected = new LayoutCandidate(correctedText, Ru);

        feedback.RecordAutoCorrection(original, corrected, wasLearned: false, Start);
        // Даже допустимая последующая пара обратной связи не должна совпадать с недопустимым ожидающим
        // исправлением.
        Assert.Equal(FeedbackVerdict.ManualFix,
            feedback.ConfirmManualFix(corrected, new("hello", En), Start.AddSeconds(1), resynced: true));
        feedback.RecordAutoCorrection(original, corrected, wasLearned: false, Start.AddSeconds(2));
        Assert.Equal(FeedbackVerdict.ManualFix,
            feedback.ConfirmManualFix(corrected, original, Start.AddSeconds(3)));
        Assert.False(feedback.ConfirmUndo(original, corrected, Start.AddSeconds(4)));
        Assert.Empty(settings.AutoLearned);
        Assert.Empty(manual.GetSnapshot().Entries);
        Assert.Equal(0, frequency.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CorrectionFeedbackAcceptsPurePunctuationCounterpartOfWord(bool reversed)
    {
        var manual = Manual();
        var feedback = new CorrectionFeedbackTracker(settings, manual, Frequency(manual));
        var punctuation = new LayoutCandidate("[];", En);
        var word = new LayoutCandidate("хъж", Ru);
        var original = reversed ? word : punctuation;
        var corrected = reversed ? punctuation : word;

        feedback.RecordAutoCorrection(original, corrected, wasLearned: false, Start);
        Assert.Equal(FeedbackVerdict.RevertOfAutoCorrection,
            feedback.ConfirmManualFix(corrected, original, Start.AddSeconds(1)));
        Assert.Equal(corrected.Text, settings.AutoLearned[original.Text]);
        Assert.Equal(FeedbackVerdict.RevertOfRevert,
            feedback.ConfirmManualFix(original, corrected, Start.AddSeconds(2)));
        Assert.Empty(settings.AutoLearned);
        Assert.True(feedback.ConfirmUndo(original, corrected, Start.AddSeconds(3)));
        Assert.Equal(corrected.Text, settings.AutoLearned[original.Text]);
    }

    [Theory]
    [InlineData(5, "руддщ", " ", false)]
    [InlineData(6, "РУДДЩ", " ", true)]
    [InlineData(6, "другое", " ", false)]
    [InlineData(6, "руддщ", ".", false)]
    [InlineData(7, "руддщ", " ", false)]
    public void RetypeFeedbackRequiresEntireCorrectionAndExactOriginal(int removed, string word, string trailing, bool learned)
    {
        var tracker = new AutoLearnTracker(settings);
        tracker.RecordCorrection("руддщ", "hello", " ");
        Assert.Equal(learned, tracker.ConfirmRetype(removed, word, trailing));
        Assert.Equal(learned, settings.AutoLearned.ContainsKey("руддщ"));
        Assert.False(tracker.ConfirmRetype(6, "руддщ", " "));
        tracker.RecordCorrection("руддщ", "hello", " ");
        tracker.Cancel();
        Assert.False(tracker.ConfirmRetype(6, "руддщ", " "));
    }

    [Fact]
    public void RetypeFeedbackDoesNotStoreMultiwordTextOrLearnWhileDisabled()
    {
        var tracker = new AutoLearnTracker(settings);
        tracker.RecordCorrection("private phrase", "other phrase", " ");
        Assert.False(tracker.ConfirmRetype(13, "private phrase", " "));
        tracker.RecordCorrection("руддщ", "hello", " ");
        settings.IsLearningEnabled = false;
        Assert.False(tracker.ConfirmRetype(6, "руддщ", " "));
        tracker.RecordCorrection("руддщ", "hello", " ");
        settings.IsLearningEnabled = true;
        Assert.False(tracker.ConfirmRetype(6, "руддщ", " "));
        Assert.Empty(settings.AutoLearned);
    }

    [Theory]
    [InlineData(",e,ty", "бубен")]
    [InlineData("бубен", ",e,ty")]
    [InlineData("[];", "хъж")]
    [InlineData("хъж", "[];")]
    [InlineData("123", "é")]
    [InlineData("é", "123")]
    [InlineData("[];", "𐐨")]
    [InlineData("𐐨", "[];")]
    public void RetypeFeedbackAcceptsPunctuationBearingSingleTokenReadings(string original, string corrected)
    {
        var tracker = new AutoLearnTracker(settings);
        tracker.RecordCorrection(original, corrected, " ");
        int removed = new System.Globalization.StringInfo(corrected).LengthInTextElements + 1;
        Assert.True(tracker.ConfirmRetype(removed, original, " "));
        Assert.Equal(corrected, settings.AutoLearned[original]);
    }

    [Theory]
    [InlineData("123", "456")]
    [InlineData("[].", "!?/")]
    [InlineData("123", "!?/")]
    [InlineData("１２３", "٤٥٦")]
    [InlineData("—!?", "...")]
    public void RetypeFeedbackRejectsPairsWithoutAWordBearingReading(string original, string corrected)
    {
        var tracker = new AutoLearnTracker(settings);
        tracker.RecordCorrection(original, corrected, " ");
        Assert.False(tracker.ConfirmRetype(corrected.Length + 1, original, " "));
        Assert.Empty(settings.AutoLearned);
    }

    [Theory]
    [InlineData("hello 123")]
    [InlineData(" hello")]
    [InlineData("hello ")]
    [InlineData("hello\t123")]
    [InlineData("hello\u00a0123")]
    public void RetypeFeedbackRejectsWhitespaceInEitherReading(string invalid)
    {
        var tracker = new AutoLearnTracker(settings);
        tracker.RecordCorrection(invalid, "бубен", " ");
        Assert.False(tracker.ConfirmRetype(6, invalid, " "));
        tracker.RecordCorrection("бубен", invalid, " ");
        Assert.False(tracker.ConfirmRetype(invalid.Length + 1, "бубен", " "));
        Assert.Empty(settings.AutoLearned);
    }

    private static string Word(int index) =>
        $"alpha{(char)('a' + index / 676)}{(char)('a' + index / 26 % 26)}{(char)('a' + index % 26)}";

    // Контролируемое доказательство изолирует политику пригодности от содержания корпуса.
    private sealed class FrequencyDictionary(string? excludedBigram = null) : IWordDictionary
    {
        private static readonly HashSet<string> Bigrams =
            (from a in "abcdefghijklmnopqrstuvwxyzабвгдеёжзийклмнопрстуфхцчшщъыьэюя"
             from b in "abcdefghijklmnopqrstuvwxyzабвгдеёжзийклмнопрстуфхцчшщъыьэюя"
             select $"{a}{b}").ToHashSet(StringComparer.Ordinal);

        private readonly IReadOnlySet<string> plausibleBigrams = excludedBigram is null
            ? Bigrams
            : Bigrams.Where(bigram => bigram != excludedBigram).ToHashSet(StringComparer.Ordinal);

        public bool Contains(Language language, string word) => language == En && word == "clear";
        public bool HasPrefix(Language language, string prefix) => false;
        public IReadOnlySet<string> GetPossibleBigrams(Language language) => Bigrams;
        public IReadOnlySet<string> GetPlausibleBigrams(Language language) => plausibleBigrams;
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}
