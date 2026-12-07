using Laywerty.Core.Correction;
using Laywerty.Core.Detection;
using Laywerty.Core.Tests.Detection;
using System.Collections.Immutable;

namespace Laywerty.Core.Tests.Correction;

public class InputBufferTests
{
    private static readonly WordLayout Layout = new(Language.English, Language.Russian, "en-custom", "ru-custom");
    private static readonly LanguageDetector ManualDetector = DetectionFixtures.WithWords();
    private static EditContext At(long revision) => new("field", revision, true, false);

    [Fact]
    public void BufferRetainsOnlyNewest64ExplicitUnitsAndSupportsRemoval()
    {
        var buffer = new InputBuffer();
        for (int i = 0; i < 80; i++)
            buffer.Append(new($"[{i}]", "а", InputUnitKind.Letter), At(i + 1), Layout);

        Assert.Equal(64, buffer.Count);
        Assert.Equal("[16]", buffer.CurrentWord!.Units[0].Original);
        Assert.Equal("[79]", buffer.CurrentWord.Units[^1].Original);
        buffer.RemoveLast(At(81));
        Assert.Equal(63, buffer.Count);
        Assert.Equal("[78]", buffer.CurrentWord!.Units[^1].Original);
        buffer.Reset();
        buffer.RemoveLast(At(82));
        Assert.True(buffer.IsEmpty);
        Assert.Null(buffer.CurrentWord);
    }

    [Fact]
    public void AmbiguousUnitAndLeadingSymbolPreserveExplicitReadingsForDetectorAndManualEdit()
    {
        var buffer = new InputBuffer();
        buffer.Append(new("/", ".", InputUnitKind.LeadingSymbol), At(1), Layout);
        Assert.Null(buffer.CurrentWord);
        buffer.Append(new("G", "П", InputUnitKind.Letter, Shifted: true), At(2), Layout);
        buffer.Append(new(".", "ю", InputUnitKind.AlphabetAmbiguous), At(3), Layout);

        var word = buffer.CurrentWord!;
        var request = word.CreateDetectionRequest(new DetectionContext());
        Assert.Equal("G.", request.Current.Text);
        Assert.Equal("Пю", request.Alternative.Text);
        Assert.Equal(2, request.BufferedKeyCount);
        Assert.True(request.FirstKeyShifted);
        var correction = word.CreateManualCorrection(ManualDetector, new())!;
        Assert.Equal("/G.", correction.Original);
        Assert.Equal(".Пю", correction.Replacement);
        Assert.Equal("en-custom", correction.OriginalLayoutId);
        Assert.Equal(At(3), correction.Context);
        Assert.Null(word.CreateCorrection(new(false, Language.English, "G.")));
        Assert.Equal(".П.", word.CreateCorrection(new(true, Language.Russian, "П."))!.Replacement);
    }

    [Fact]
    public void CapsLockEvidenceDoesNotMasqueradeAsFirstKeyShift()
    {
        var buffer = new InputBuffer();
        buffer.Append(new("B", "И", InputUnitKind.Letter, CapsLocked: true), At(1), Layout);

        var word = buffer.CurrentWord!;
        Assert.True(word.Units[0].CapsLocked);
        Assert.False(word.CreateDetectionRequest(new DetectionContext()).FirstKeyShifted);
        Assert.Equal("И", word.CreateManualCorrection(ManualDetector, new())!.Replacement);
    }

    [Fact]
    public void NonalignedUnitsProvideExplicitPeeledHeadEvenWhenOwnHeadRenderedNothing()
    {
        var buffer = new InputBuffer();
        buffer.Append(new("", "и", InputUnitKind.AlphabetAmbiguous), At(1), Layout);
        buffer.Append(new(".", "ю", InputUnitKind.AlphabetAmbiguous), At(2), Layout);

        var request = buffer.CurrentWord!.CreateDetectionRequest(new DetectionContext());
        Assert.Equal(".", request.Current.Text);
        Assert.Equal("ию", request.Alternative.Text);
        Assert.Equal("", request.Current.TextWithoutTrailingKeys);
        Assert.Equal("и", request.Alternative.TextWithoutTrailingKeys);
    }

    [Fact]
    public void NonalignedTrailingUnitKeepsEntireAlternativeHead()
    {
        var buffer = new InputBuffer();
        buffer.Append(new("a", "аб", InputUnitKind.Letter), At(1), Layout);
        buffer.Append(new(".", "ю", InputUnitKind.AlphabetAmbiguous), At(2), Layout);

        var request = buffer.CurrentWord!.CreateDetectionRequest(new DetectionContext());
        Assert.Equal("a", request.Current.TextWithoutTrailingKeys);
        Assert.Equal("аб", request.Alternative.TextWithoutTrailingKeys);
    }

    [Theory]
    [InlineData(false, false, "ghbdtn.")]
    [InlineData(true, true, "привет.")]
    public void EqualGraphemeCountDoesNotProveASeparateTrailingUnit(
        bool separatePunctuation, bool shouldSwitch, string expected)
    {
        var buffer = new InputBuffer();
        const string originalHead = "ghbdt";
        const string alternativeHead = "приве";
        for (int i = 0; i < originalHead.Length; i++)
            buffer.Append(new(originalHead[i].ToString(), alternativeHead[i].ToString(), InputUnitKind.Letter),
                At(i + 1), Layout);

        if (separatePunctuation)
        {
            buffer.Append(new("n", "т", InputUnitKind.Letter), At(6), Layout);
            buffer.Append(new(".", "ю", InputUnitKind.AlphabetAmbiguous), At(7), Layout);
        }
        else
        {
            buffer.Append(new("n.", "тю", InputUnitKind.Letter), At(6), Layout);
        }

        var input = buffer.CurrentWord!.CreateDetectionRequest(new DetectionContext(), isTerminal: true);
        var detector = DetectionFixtures.WithWords(russian: "привет");
        // Запросы только с текстом по-прежнему поддерживают проверенный резервный вариант выравнивания
        // графем.
        DetectionFixtures.Expect(detector, new(new("ghbdtn.", Language.English),
            new("приветю", Language.Russian), null, IsTerminal: true), true, "привет.");
        DetectionFixtures.Expect(detector, input, shouldSwitch, expected);
        Assert.Equal(separatePunctuation ? "привет." : "приветю", detector.SwapTarget(input)!.Text);
        DetectionFixtures.Expect(DetectionFixtures.WithWords(russian: "приветю"), input, true, "приветю");
    }

    [Theory]
    [InlineData(false, false, "ghbdtn.", "привет.")]
    [InlineData(true, false, "ghbdtn.?", "привет.,")]
    [InlineData(false, true, "ghbdtn.", "приветю")]
    [InlineData(true, true, "ghbdtn.?", "приветю,")]
    public void ManualConversionUsesScoredPunctuationProjectionForCurrentAndCompletedWord(
        bool completed, bool keepIncumbent, string original, string replacement)
    {
        var buffer = new InputBuffer();
        const string word = "ghbdtn.";
        const string alternative = "приветю";
        for (int i = 0; i < word.Length; i++)
            buffer.Append(new(word[i].ToString(), alternative[i].ToString(),
                word[i] == '.' ? InputUnitKind.AlphabetAmbiguous : InputUnitKind.Letter), At(i + 1), Layout);

        var detector = DetectionFixtures.WithWords(english: keepIncumbent ? "ghbdtn" : "", russian: "привет");
        var context = new DetectionContext();
        if (keepIncumbent)
            context.SetContextLanguage(Language.English);
        Assert.Equal(!keepIncumbent, detector.Detect(buffer.CurrentWord!.CreateDetectionRequest(context)).ShouldSwitch);

        CorrectionRequest? request;
        if (completed)
        {
            buffer.CompleteWord(At(8), new(WordBoundaryKind.Literal, "?", ","));
            request = buffer.LastCompletedWord!.CreateManualCorrection(detector, context);
        }
        else
        {
            request = buffer.CurrentWord!.CreateManualCorrection(detector, context);
        }

        Assert.NotNull(request);
        Assert.Equal(original, request.Original);
        Assert.Equal(replacement, request.Replacement);
        Assert.Equal(At(completed ? 8 : 7), request.Context);
        Assert.Equal("en-custom", request.OriginalLayoutId);
        Assert.Equal("ru-custom", request.TargetLayoutId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManualConversionReturnsNoRequestForUnavailableAlternative(bool completed)
    {
        var buffer = new InputBuffer();
        buffer.Append(new("b", "", InputUnitKind.Letter), At(1), Layout);
        if (completed)
        {
            buffer.CompleteWord(At(2), new(WordBoundaryKind.PlainSpace, " ", " "));
            Assert.Null(buffer.LastCompletedWord!.CreateManualCorrection(ManualDetector, new()));
        }
        else
        {
            Assert.Null(buffer.CurrentWord!.CreateManualCorrection(ManualDetector, new()));
        }
    }

    [Fact]
    public void LatestCompletedWordRetainsTypedLayoutAndLiteralTrailAndNewWordInvalidatesIt()
    {
        var buffer = new InputBuffer();
        buffer.Append(new("b", "и", InputUnitKind.Letter), At(1), Layout);
        buffer.CompleteWord(At(2), new(WordBoundaryKind.Literal, "?", ","));
        var history = buffer.LastCompletedWord!;

        Assert.Null(buffer.CurrentWord);
        var correction = history.CreateManualCorrection(ManualDetector, new())!;
        Assert.Equal("b?", correction.Original);
        Assert.Equal("и,", correction.Replacement);
        Assert.Equal("en-custom", correction.OriginalLayoutId);
        Assert.Equal(At(2), correction.Context);
        buffer.Append(new("a", "ф", InputUnitKind.Letter), At(3), Layout);
        Assert.Null(buffer.LastCompletedWord);
        Assert.Equal("a", buffer.CurrentWord!.CreateManualCorrection(ManualDetector, new())!.Original);
        buffer.CompleteWord(At(4), new(WordBoundaryKind.PlainSpace, " ", " "));
        Assert.Equal("a ", buffer.LastCompletedWord!.CreateManualCorrection(ManualDetector, new())!.Original);
        Assert.Equal("b?", history.CreateManualCorrection(ManualDetector, new())!.Original); // Неизменяемое захваченное значение.
    }

    [Fact]
    public void StartingSymbolInvalidatesOldHistoryAndCannotBecomeWordAlone()
    {
        var buffer = new InputBuffer();
        buffer.Append(new("b", "и", InputUnitKind.Letter), At(1), Layout);
        buffer.CompleteWord(At(2), new(WordBoundaryKind.PlainSpace, " ", " "));
        buffer.Append(new("3", "3", InputUnitKind.LeadingSymbol), At(3), Layout);

        Assert.Null(buffer.LastCompletedWord);
        Assert.Null(buffer.CurrentWord);
        buffer.CompleteWord(At(4), new(WordBoundaryKind.PlainSpace, " ", " "));
        Assert.Null(buffer.LastCompletedWord);
        Assert.True(buffer.IsEmpty);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\t")]
    [InlineData("")]
    public void UnsafeBoundaryClearsWordWithoutHistory(string literal)
    {
        var buffer = new InputBuffer();
        buffer.Append(new("b", "и", InputUnitKind.Letter), At(1), Layout);

        buffer.CompleteWord(At(2), new(WordBoundaryKind.ContextEnding, literal, literal));

        Assert.True(buffer.IsEmpty);
        Assert.Null(buffer.LastCompletedWord);
    }

    [Fact]
    public void PlainSpaceIsTheOnlyAutomaticallyCorrectableWordBoundary()
    {
        Assert.True(new WordBoundary(WordBoundaryKind.PlainSpace, " ", " ").IsCorrectableBoundary);
        Assert.False(new WordBoundary(WordBoundaryKind.PlainSpace, "\t", "\t").IsCorrectableBoundary);
        Assert.False(new WordBoundary(WordBoundaryKind.ContextEnding, "\n", "\n").IsCorrectableBoundary);
        Assert.False(new WordBoundary(WordBoundaryKind.Literal, "?", ",").IsCorrectableBoundary);
    }

    [Fact]
    public void NextEmptyBoundaryInvalidatesHistoryUnlessItExtendsRearmedWordOnce()
    {
        var buffer = new InputBuffer();
        buffer.Append(new("b", "и", InputUnitKind.Letter), At(1), Layout);
        buffer.CompleteWord(At(1), null); // Явно завершено вручную без завершающего символа.
        Assert.Equal("b", buffer.LastCompletedWord!.CreateManualCorrection(ManualDetector, new())!.Original);
        buffer.CompleteWord(At(2), new(WordBoundaryKind.PlainSpace, " ", " "));
        Assert.Equal("b ", buffer.LastCompletedWord!.CreateManualCorrection(ManualDetector, new())!.Original);
        buffer.CompleteWord(At(3), new(WordBoundaryKind.PlainSpace, " ", " "));
        Assert.Null(buffer.LastCompletedWord);
    }

    [Theory]
    [InlineData("field", 1, false, 1)]
    [InlineData("other", 2, false, 1)]
    [InlineData("field", 2, true, 1)]
    [InlineData("field", 2, false, 65)]
    [InlineData("field", 2, false, 0)]
    public void RearmRequiresBoundedConfirmedNewWordInSameEditableContext(
        string identity, long revision, bool protectedInput, int count)
    {
        var buffer = new InputBuffer();
        buffer.Append(new("a", "ф", InputUnitKind.Letter), At(1), Layout);
        var confirmed = new WordSnapshot(new(identity, revision, true, protectedInput), Layout,
            Enumerable.Repeat(new BufferedUnit("a", "ф", InputUnitKind.Letter), count).ToImmutableArray());

        Assert.False(buffer.RearmCompletedWord(new(confirmed, null, null)));
        Assert.Null(buffer.CurrentWord);
        Assert.Null(buffer.LastCompletedWord);
    }

    [Fact]
    public void BoundaryWithReplacementStartedDoesNotLeaveOldHistory()
    {
        var buffer = new InputBuffer();
        buffer.Append(new("b", "и", InputUnitKind.Letter), At(1), Layout);
        buffer.CompleteWord(At(2), new(WordBoundaryKind.PlainSpace, " ", " "), replacementStarted: true);

        Assert.Null(buffer.LastCompletedWord);
        Assert.True(buffer.IsEmpty);
    }

    [Fact]
    public void HistoryOwnsDetectorSlotOnlyWhenItsBoundaryWroteTheCurrentLastSlot()
    {
        var detection = new DetectionContext();
        detection.RecordLandedWord(Language.English, false, replacingLast: false);
        var buffer = new InputBuffer();
        buffer.Append(new("b", "и", InputUnitKind.Letter), At(1), Layout);
        buffer.CompleteWord(At(2), new(WordBoundaryKind.PlainSpace, " ", " "));
        Assert.False(buffer.LastCompletedWord!.OwnsLastSlot(detection));
        buffer.Append(new("a", "ф", InputUnitKind.Letter), At(3), Layout);
        detection.RecordLandedWord(Language.English, false, replacingLast: false);
        buffer.CompleteWord(At(4), new(WordBoundaryKind.PlainSpace, " ", " "), detection.RingWriteCount);
        Assert.True(buffer.LastCompletedWord!.OwnsLastSlot(detection));
        detection.RecordLandedWord(Language.Russian, true, replacingLast: false);
        Assert.False(buffer.LastCompletedWord.OwnsLastSlot(detection));
    }

    [Fact]
    public void ContextAndLayoutChangesDoNotCombineSeparateWords()
    {
        var buffer = new InputBuffer();
        buffer.Append(new("b", "и", InputUnitKind.Letter), At(1), Layout);
        buffer.Append(new("a", "ф", InputUnitKind.Letter), new("other", 2, true, false), Layout);
        Assert.Equal("a", buffer.CurrentWord!.CreateManualCorrection(ManualDetector, new())!.Original);
        var reverseLayout = new WordLayout(Language.Russian, Language.English, "ru-custom", "en-custom");
        buffer.Append(new("и", "b", InputUnitKind.Letter), new("other", 3, true, false), reverseLayout);
        var correction = buffer.CurrentWord!.CreateManualCorrection(ManualDetector, new())!;
        Assert.Equal("и", correction.Original);
        Assert.Equal("ru-custom", correction.OriginalLayoutId);
    }

    [Fact]
    public void StaleRevisionCannotExtendCurrentWordOrCompleteIt()
    {
        var buffer = new InputBuffer();
        buffer.Append(new("a", "ф", InputUnitKind.Letter), At(2), Layout);
        buffer.Append(new("b", "и", InputUnitKind.Letter), At(1), Layout);
        Assert.True(buffer.IsEmpty);
        buffer.Append(new("a", "ф", InputUnitKind.Letter), At(3), Layout);
        buffer.CompleteWord(At(3), new(WordBoundaryKind.PlainSpace, " ", " "));

        Assert.True(buffer.IsEmpty);
        Assert.Null(buffer.LastCompletedWord);
    }

    [Fact]
    public void BoundaryInDifferentContextDoesNotRearmOldWord()
    {
        var buffer = new InputBuffer();
        buffer.Append(new("a", "ф", InputUnitKind.Letter), At(1), Layout);
        buffer.CompleteWord(new("other", 2, true, false), new(WordBoundaryKind.PlainSpace, " ", " "));

        Assert.Null(buffer.LastCompletedWord);
        Assert.True(buffer.IsEmpty);
    }

    [Fact]
    public void ProtectedOrUneditableInputClearsCurrentAndCompletedWord()
    {
        var buffer = new InputBuffer();
        buffer.Append(new("b", "и", InputUnitKind.Letter), At(1), Layout);
        buffer.CompleteWord(At(2), new(WordBoundaryKind.PlainSpace, " ", " "));
        buffer.Append(new("a", "ф", InputUnitKind.Letter), At(3) with { IsProtected = true }, Layout);
        Assert.True(buffer.IsEmpty);
        Assert.Null(buffer.LastCompletedWord);
        buffer.Append(new("b", "и", InputUnitKind.Letter), At(4), Layout);
        buffer.Append(new("a", "ф", InputUnitKind.Letter), At(5) with { IsEditable = false }, Layout);
        Assert.True(buffer.IsEmpty);
        Assert.Null(buffer.CurrentWord);
    }
}
