using System.Collections.Immutable;
using Laywerty.Core;
using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Personalization;
using Laywerty.Core.Settings;
using Laywerty.Windows.Layouts;
using Laywerty.Windows.SystemInput;

namespace Laywerty.Windows.Tests.SystemInput;

public class SystemInputCoordinatorTests
{
    [Fact]
    public void AutomaticReplacementIsSkippedWhenNewerInputArrivesBeforeApplying()
    {
        var fixture = new Fixture();
        fixture.Settings.IsInstantCorrectionEnabled = false;
        fixture.Coordinator.Start();
        TypeWords(fixture, "ghbdtn");
        int checks = 0;
        fixture.Coordinator.HasNewerInput = timestamp =>
        {
            Assert.Equal(42, timestamp);
            return ++checks >= 2;
        };

        fixture.Coordinator.OnEvent(Boundary() with { HookTimestamp = 42 });

        Assert.Empty(fixture.Platform.Applied);
        Assert.Equal(2, checks);
        Assert.Equal(0, fixture.Settings.Statistics.AutoSwitchCount);
    }

    [Fact]
    public void QueueOverflowDiscardsTheWordUntilTheNextObservedSpace()
    {
        var fixture = new Fixture();
        fixture.Settings.IsInstantCorrectionEnabled = false;
        fixture.Coordinator.Start();
        fixture.Type('x');
        var queue = new SystemInputQueue(capacity: 7);
        queue.Enqueue(Text('x')); // Вытеснится при заполнении очереди следующим словом с пробелом.
        foreach (char character in "ghbdtn")
            queue.Enqueue(Text(character));
        queue.Enqueue(Boundary());

        bool sawGap = false;
        while (queue.TryRead(out var e, out bool gap))
        {
            if (gap)
            {
                sawGap = true;
                fixture.Coordinator.OnInputGap();
            }
            // Часы тестового координатора не связаны с системными часами очереди.
            fixture.Coordinator.OnEvent(e with { HookTimestamp = null });
        }

        Assert.True(sawGap);
        Assert.Empty(fixture.Platform.Applied);
        TypeWords(fixture, "ghbdtn ");
        Assert.Single(fixture.Platform.Applied);
    }

    [Fact]
    public void IdleMaintenanceDoesNotInspectForegroundWithoutAPendingGesture()
    {
        var fixture = new Fixture();
        fixture.Coordinator.Start();
        fixture.Platform.OnContextRead = () => throw new InvalidOperationException("Unexpected foreground read.");

        Assert.Null(fixture.Coordinator.TimeUntilMaintenance());
        fixture.Coordinator.AdvanceGestures();
    }

    [Theory]
    [InlineData("f", "vj;yj", "а можно")]
    [InlineData("ns", "ult", "ты где")]
    public void ShortWordCorrectionUsesFollowingWordAndOneReplacement(string first, string second, string expected)
    {
        var fixture = new Fixture();
        fixture.Coordinator.Start();
        foreach (char c in first)
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Empty(fixture.Platform.Applied);
        foreach (char c in second)
            fixture.Type(c);
        var applied = Assert.Single(fixture.Platform.Applied);
        Assert.Equal(expected, applied.Plan.Replacement);
        Assert.Equal(first.Length + second.Length + 1, applied.Plan.BackspaceCount);
        Assert.Equal(LayoutProjection.RussianId, applied.Target);
        Assert.Equal(expected.Split(' ')[1], fixture.Coordinator.Buffer.Word);
    }

    [Theory]
    [InlineData("usb", "ты usb где")]
    [InlineData("USB", "ты USB где")]
    [InlineData("2", "ты 2 где")]
    public void ShortWordCorrectionSkipsCommonLatinTerm(string gap, string expected)
    {
        var fixture = new Fixture();
        fixture.Coordinator.Start();
        foreach (char c in "ns " + gap + " ult")
        {
            if (c == ' ')
                fixture.Coordinator.OnEvent(Boundary());
            else
                fixture.Type(c);
        }
        var applied = Assert.Single(fixture.Platform.Applied);
        Assert.Equal(expected, applied.Plan.Replacement);
        Assert.Equal(expected.Length, applied.Plan.BackspaceCount);
        Assert.Equal(LayoutProjection.RussianId, applied.Target);
        Assert.Equal("где", fixture.Coordinator.Buffer.Word);
    }

    [Fact]
    public void ShortWordBeforeLatinTermUsesRussianPhraseAfterManualSwitch()
    {
        var fixture = new Fixture();
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        TypeWords(fixture, "привет ");
        fixture.Coordinator.OnEvent(Chord());
        fixture.Platform.Next = Context(layoutHandle: UsHandle);
        TypeWords(fixture, "lawicel, b vcds, b vcp ");
        Assert.Equal(new[] { "и vcds,", "и vcp" }, fixture.Platform.Applied.Select(input => input.Plan.Replacement));
        Assert.All(fixture.Platform.Applied, input =>
        {
            Assert.Null(input.Target);
            Assert.False(input.Plan.SwitchLayout);
            Assert.True(input.Plan.TrailingSpace);
        });
        Assert.Equal(8, fixture.Platform.Applied[0].Plan.BackspaceCount);
    }

    [Theory]
    [InlineData("osotec yf vps", "на vps")]
    [InlineData("osotec yf VPS", "на VPS")]
    [InlineData("osotec gj vpn", "по vpn")]
    public void PrepositionBeforeKnownAbbreviationCanBeCorrectedInNeutralPhrase(string typed, string replacement)
    {
        var fixture = new Fixture();
        fixture.Coordinator.Start();
        TypeWords(fixture, typed);

        Assert.Empty(fixture.Platform.Applied);
        fixture.Coordinator.OnEvent(Boundary());

        var applied = Assert.Single(fixture.Platform.Applied);
        Assert.Equal(replacement, applied.Plan.Replacement);
        Assert.Equal(7, applied.Plan.BackspaceCount);
        Assert.True(applied.Plan.TrailingSpace);
        Assert.False(applied.Plan.SwitchLayout);
        Assert.Null(applied.Target);
    }

    [Theory]
    [InlineData("hello osotec yf vps ")]
    [InlineData("osotec vs vps ")]
    [InlineData("osotec on vps ")]
    [InlineData("osotec yf qzprobe ")]
    public void ShortWordBeforeLatinTermPreservesEnglishAndAmbiguousInput(string typed)
    {
        var fixture = new Fixture();
        fixture.Coordinator.Start();

        TypeWords(fixture, typed);

        Assert.Empty(fixture.Platform.Applied);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LatinAbbreviationDoesNotEraseRussianPhraseBeforeAnotherPreposition(bool correctAbbreviation)
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        TypeWords(fixture, "форуме на ");

        if (correctAbbreviation)
        {
            TypeWords(fixture, "мзы ");
            var abbreviation = Assert.Single(fixture.Platform.Applied);
            Assert.Equal("vps", abbreviation.Plan.Replacement);
            Assert.Equal(LayoutProjection.UsId, abbreviation.Target);
        }

        fixture.Platform.Next = Context(layoutHandle: UsHandle);
        if (!correctAbbreviation)
            TypeWords(fixture, "vps ");
        TypeWords(fixture, "yf alabtross");
        Assert.Equal(correctAbbreviation ? 1 : 0, fixture.Platform.Applied.Count);

        fixture.Coordinator.OnEvent(Boundary());

        var applied = Assert.Single(fixture.Platform.Applied.Skip(correctAbbreviation ? 1 : 0));
        Assert.Equal("на alabtross", applied.Plan.Replacement);
        Assert.Equal(13, applied.Plan.BackspaceCount);
        Assert.True(applied.Plan.TrailingSpace);
        Assert.False(applied.Plan.SwitchLayout);
        Assert.Null(applied.Target);
    }

    [Fact]
    public void OrdinaryEnglishWordCanStillEstablishEnglishPhraseAfterLayoutChange()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        TypeWords(fixture, "форуме ");
        fixture.Platform.Next = Context(layoutHandle: UsHandle);

        TypeWords(fixture, "hello vps yf alabtross ");

        Assert.Empty(fixture.Platform.Applied);
    }

    [Theory]
    [InlineData("b vcds ")]
    [InlineData("hello b vcds ")]
    [InlineData("привет. b vcds ")]
    public void ShortWordBeforeLatinTermNeedsRussianPhrase(string english)
    {
        var fixture = new Fixture();
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        if (english.StartsWith("привет", StringComparison.Ordinal))
        {
            TypeWords(fixture, "привет. ");
            english = english["привет. ".Length..];
        }
        fixture.Platform.Next = Context(layoutHandle: UsHandle);
        TypeWords(fixture, english);
        Assert.DoesNotContain(fixture.Platform.Applied, input => input.Plan.Replacement.StartsWith('и'));
    }

    [Fact]
    public void ShortWordBeforeLatinTermForgetsPhraseAfterNavigation()
    {
        var fixture = new Fixture();
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        TypeWords(fixture, "привет ");
        fixture.Coordinator.OnEvent(Text('x') with { VirtualKey = 0x25, Text = null });
        fixture.Platform.Next = Context(layoutHandle: UsHandle);
        TypeWords(fixture, "b vcds ");
        Assert.Empty(fixture.Platform.Applied);
    }

    private static void TypeWords(Fixture fixture, string text)
    {
        foreach (char c in text)
        {
            if (c == ' ')
                fixture.Coordinator.OnEvent(Boundary());
            else
                fixture.Type(c);
        }
    }

    [Fact]
    public void ShortWordCorrectionDoesNotSkipOrdinaryEnglishWord()
    {
        var fixture = new Fixture();
        fixture.Coordinator.Start();
        foreach (char c in "ns hello ult")
        {
            if (c == ' ')
                fixture.Coordinator.OnEvent(Boundary());
            else
                fixture.Type(c);
        }
        Assert.DoesNotContain(fixture.Platform.Applied, input => input.Plan.Replacement.Contains("ты"));
    }

    [Fact]
    public void NumericCorrectionContinuesAfterFirstSeparatorWithoutSwitching()
    {
        var fixture = new Fixture();
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        foreach (char c in "1ю5ю3")
            fixture.Type(c);
        Assert.Equal(new[] { ".5", ".3" },
            fixture.Platform.Applied.Select(input => input.Plan.Replacement));
        Assert.All(fixture.Platform.Applied, input => Assert.Equal(2, input.Plan.BackspaceCount));
        Assert.Equal("1.5.3", fixture.Coordinator.Buffer.Word);
        Assert.All(fixture.Platform.Applied, input => Assert.Null(input.Target));
        Assert.Equal(0, fixture.Settings.Statistics.AutoSwitchCount);
    }

    [Theory]
    [InlineData(0x08)]
    [InlineData(0x25)]
    [InlineData(0x24)]
    public void NumericCorrectionWorksAfterUnknownWordStart(int key)
    {
        var fixture = new Fixture();
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        TypeWords(fixture, "привет ");
        if (key == 0x08)
            for (int i = 0; i < 8; i++)
                fixture.Coordinator.OnEvent(Text('x') with { VirtualKey = key, Text = null, Backspace = true });
        else
            fixture.Coordinator.OnEvent(Text('x') with { VirtualKey = key, Text = null });
        foreach (char c in "192ю168ю1")
            fixture.Type(c);
        Assert.Equal(new[] { ".1", ".1" }, fixture.Platform.Applied.Select(input => input.Plan.Replacement));
        Assert.Equal("192.168.1", fixture.Coordinator.Buffer.Word);
        fixture.Type('ю');
        fixture.Coordinator.OnEvent(Boundary());
        var terminal = fixture.Platform.Applied[^1];
        Assert.Equal("192.168.1.", terminal.Plan.Replacement);
        Assert.Equal(11, terminal.Plan.BackspaceCount);
        Assert.True(terminal.Plan.TrailingSpace);
    }

    [Fact]
    public void UnknownWordStartAllowsOnlyNumericCorrection()
    {
        var fixture = new Fixture();
        fixture.Coordinator.Start();
        TypeWords(fixture, "hello ");
        fixture.Coordinator.OnEvent(Text('x') with { VirtualKey = 0x25, Text = null });
        foreach (char c in "1ghbdtn")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        fixture.Coordinator.OnEvent(Text('x') with { VirtualKey = 0x25, Text = null });
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Empty(fixture.Platform.Applied);
    }

    [Fact]
    public void DeleteKeyKeepsWordBeforeCaret()
    {
        var fixture = new Fixture();
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        TypeWords(fixture, "привет ");
        fixture.Type('1');
        fixture.Coordinator.OnEvent(Text('x') with { VirtualKey = 0x2E, Text = null });
        Assert.False(fixture.Coordinator.Buffer.Rejected);
        foreach (char c in "92ю1")
            fixture.Type(c);
        Assert.Equal("192.1", fixture.Coordinator.Buffer.Word);
        Assert.Equal(2, Assert.Single(fixture.Platform.Applied).Plan.BackspaceCount);
    }

    [Fact]
    public void NumericCorrectionDoesNotUseTextBeforePointerMovement()
    {
        var fixture = new Fixture();
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        fixture.Type('1');
        fixture.Type('ю');
        fixture.Coordinator.OnEvent(Text('x') with { IsPointerAction = true });
        fixture.Type('5');
        Assert.Empty(fixture.Platform.Applied);
        Assert.Equal("5", fixture.Coordinator.Buffer.Word);
    }

    [Fact]
    public void AddressCorrectionAtBoundaryPreservesPreviousLanguage()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        foreach (char c in "привет")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        foreach (char c in "еюьу")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        fixture.Platform.Next = Context(layoutHandle: UsHandle);
        fixture.Type('h');
        Assert.Equal(Language.Russian, fixture.Coordinator.PreviousLanguage);
    }

    [Fact]
    public void AddressInParenthesesSurvivesShiftedInputAtBoundary()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        foreach (char c in "(нфюкг)")
            fixture.Coordinator.OnEvent(Text(c) with { Shift = c is '(' or ')' });
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Equal("(ya.ru)", Assert.Single(fixture.Platform.Applied).Plan.Replacement);
    }

    [Fact]
    public void NumericAndAddressCorrectionsDoNotTrainWordDictionary()
    {
        var fixture = new Fixture();
        var feedback = new List<BackgroundLearningFeedback>();
        fixture.Coordinator.LearningSink = item => { feedback.Add(item); return true; };
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        foreach (char c in "1ю5ю3")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        foreach (char c in "еюьу")
            fixture.Type(c);
        fixture.Platform.Next = Context(layoutHandle: UsHandle);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Equal(3, fixture.Platform.Applied.Count);
        Assert.Empty(feedback);
        Assert.Null(fixture.Coordinator.PreviousLanguage);
    }

    [Fact]
    public void StructuredCorrectionRetainsShiftedEmailSeparatorAndSkipsCapitalization()
    {
        var fixture = new Fixture();
        fixture.Settings.IsSmartCaseEnabled = true;
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Platform.InputStartLength = 15;
        fixture.Coordinator.Start();
        foreach (char c in "гыук\"учфьздуюсщ")
            fixture.Coordinator.OnEvent(Text(c) with { Shift = c == '"' });
        var applied = Assert.Single(fixture.Platform.Applied);
        Assert.Equal("user@example.co", applied.Plan.Replacement);
        Assert.Equal(LayoutProjection.UsId, applied.Target);
        fixture.Platform.Next = Context(layoutHandle: UsHandle);
        fixture.Type('m');
        Assert.Equal("user@example.com", fixture.Coordinator.Buffer.Word);
        Assert.Single(fixture.Platform.Applied);
    }

    [Theory]
    [InlineData("plan", "B", false)]
    [InlineData("5", "шт", true)]
    public void ShortWordCorrectionPreservesIntentionalTokens(string first, string second, bool russian)
    {
        var fixture = new Fixture();
        fixture.Platform.Next = Context(layoutHandle: russian ? RussianHandle : UsHandle);
        fixture.Coordinator.Start();
        foreach (char c in first)
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        foreach (char c in second)
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Empty(fixture.Platform.Applied);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShortWordCorrectionDoesNotRewriteAcrossPointerAction(bool afterSpace)
    {
        var fixture = new Fixture();
        fixture.Coordinator.Start();
        fixture.Type('f');
        if (afterSpace)
            fixture.Coordinator.OnEvent(Boundary());
        fixture.Coordinator.OnEvent(Text('x') with { IsPointerAction = true });
        if (!afterSpace)
            fixture.Coordinator.OnEvent(Boundary());
        foreach (char c in "vj;yj")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.DoesNotContain(fixture.Platform.Applied, input => input.Plan.Replacement.Contains(' '));
    }

    [Theory]
    [InlineData("ult", "ты где")]
    [InlineData("ult!", "ты где!")]
    [InlineData("ult.", "ты где.")]
    public void ShortWordCorrectionUsesBoundaryWhenInstantDisabled(string second, string expected)
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Coordinator.Start();
        fixture.Type('n');
        fixture.Type('s');
        fixture.Coordinator.OnEvent(Boundary());
        foreach (char c in second)
            fixture.Type(c);
        Assert.Empty(fixture.Platform.Applied);
        fixture.Coordinator.OnEvent(Boundary());
        var applied = Assert.Single(fixture.Platform.Applied);
        Assert.Equal(expected, applied.Plan.Replacement);
        Assert.True(applied.Plan.TrailingSpace);
        Assert.Equal(4 + second.Length, applied.Plan.BackspaceCount);
    }

    [Fact]
    public void IgnoresOwnInjectedMarker()
    {
        var fixture = new Fixture();

        fixture.Coordinator.Start();
        fixture.Type('h');
        fixture.Coordinator.OnEvent(new SystemInputEvent(0, IsDown: true, IsInjected: true,
            Control: false, Alt: false, Win: false, Shift: false, CapsLock: false,
            Backspace: false, Space: false, Enter: false, Tab: false, Text: 'x'));

        Assert.Equal("h", fixture.Coordinator.Buffer.Word);
        Assert.Empty(fixture.Platform.Applied);
    }

    [Fact]
    public void StaleRevisionDoesNotInject()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };

        fixture.Coordinator.Start();
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        // Чистый ctrl/alt хорд продвигает ревизию без очистки буфера, поэтому записанная ревизия буферного
        // слова теперь устарела. (Ветка изменения идентичности покрыта через
        // FocusLayoutChangeInvalidatesBuffer и ForegroundChangeResetsPreviousLanguage.)
        fixture.Coordinator.OnEvent(Chord());
        // Пробел на границе слова доходит до TryDecide, где условие revision != bufferRevision отклоняет
        // устаревшее решение до любой подстановки.
        fixture.Coordinator.OnEvent(Boundary());

        Assert.Empty(fixture.Platform.Applied);
    }

    [Fact]
    public void ProtectedOrExcludedContextDeclines()
    {
        AssertDeclines(Context(passwordField: true));
        AssertDeclines(Context(elevated: true));
        AssertDeclines(Context(sameProcess: true));
    }

    [Theory]
    [InlineData("game.exe", "game.exe")]
    [InlineData(@"C:\Games\Game.EXE", "game.exe")]
    [InlineData("Game", "Game.exe")]
    public void DeniedAppDeclines(string deniedApp, string executable)
    {
        var denied = new Fixture();
        denied.DeniedApps = [deniedApp];
        denied.Coordinator.Start();
        denied.Platform.Next = Context(executable: executable);
        denied.Type('h');
        denied.Coordinator.OnEvent(Boundary());
        Assert.Empty(denied.Platform.Applied);
        Assert.Equal("", denied.Coordinator.Buffer.Word);
    }

    [Fact]
    public void FocusLayoutChangeInvalidatesBuffer()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };

        fixture.Coordinator.Start();
        fixture.Type('h');
        // Дескриптор раскладки клавиатуры переднего плана меняется между событиями.
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Type('i');

        Assert.Equal("i", fixture.Coordinator.Buffer.Word);
    }

    [Fact]
    public void BoundaryWordInjectsAndRecordsStatistic()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };

        fixture.Coordinator.Start();
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());

        CorrectedWord? expected = fixture.Decision.EvaluateBoundary("ghbdtn", fixture.Us, fixture.Ru, previousLanguage: null);
        Assert.NotNull(expected);

        var applied = Assert.Single(fixture.Platform.Applied);
        Assert.Equal(expected.Value.Replacement, applied.Plan.Replacement);
        Assert.True(applied.Plan.SwitchLayout);
        Assert.Equal(LayoutProjection.RussianId, applied.Target);
        Assert.Equal(1, fixture.Settings.Statistics.AutoSwitchCount);
        Assert.Equal(0, fixture.Settings.Statistics.TypoFixCount);
        Assert.Equal(expected.Value.Replacement, fixture.Coordinator.Buffer.Word);
    }

    [Fact]
    public void SmartCaseCorrectsLateShiftAtWordBoundary()
    {
        var fixture = new Fixture();
        fixture.Settings.IsSmartCaseEnabled = true;
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        fixture.Coordinator.OnEvent(ShiftDown());
        foreach (char c in "ПР")
            fixture.Coordinator.OnEvent(Text(c) with { Shift = true });
        fixture.Coordinator.OnEvent(ShiftUp());
        foreach (char c in "ивет")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Equal("Привет", Assert.Single(fixture.Platform.Applied).Plan.Replacement);
    }

    [Fact]
    public void SmartCaseCorrectsLateCapitalizationWhenCapsLockChangesDuringWord()
    {
        var fixture = new Fixture();
        fixture.Settings.IsSmartCaseEnabled = true;
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        fixture.Coordinator.OnEvent(Text('P') with { VirtualKey = 0x14, Text = null, CapsLock = true });
        foreach (char c in "ПР")
            fixture.Coordinator.OnEvent(Text(c) with { CapsLock = true });
        fixture.Coordinator.OnEvent(Text('P') with { VirtualKey = 0x14, Text = null });
        foreach (char c in "ивет")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Equal("Привет", Assert.Single(fixture.Platform.Applied).Plan.Replacement);
    }

    [Theory]
    [InlineData('.', false)]
    [InlineData('!', true)]
    [InlineData('?', true)]
    public void SmartCaseCapitalizesOnlyFirstWordAfterSentenceBoundary(char punctuation, bool shifted)
    {
        var fixture = new Fixture();
        fixture.Settings.IsSmartCaseEnabled = true;
        fixture.Coordinator.Start();
        foreach (char c in "hello")
            fixture.Type(c);
        if (shifted)
            fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(Text(punctuation) with { Shift = shifted });
        if (shifted)
            fixture.Coordinator.OnEvent(ShiftUp());
        fixture.Coordinator.OnEvent(Boundary());
        fixture.Coordinator.OnEvent(Boundary());
        foreach (char c in "hello")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        foreach (char c in "hello")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        var applied = Assert.Single(fixture.Platform.Applied);
        Assert.Equal("Hello", applied.Plan.Replacement);
        Assert.False(applied.Plan.SwitchLayout);
    }

    [Fact]
    public void SmartCaseCapitalizesRussianSentenceAndPreservesTrailingPunctuation()
    {
        var fixture = new Fixture();
        fixture.Settings.IsSmartCaseEnabled = true;
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        foreach (char c in "привет.")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        foreach (char c in "привет,")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Equal("Привет,", Assert.Single(fixture.Platform.Applied).Plan.Replacement);
    }

    [Fact]
    public void SmartCaseDoesNotCarrySentenceStartIntoNewWindow()
    {
        var fixture = new Fixture();
        fixture.Settings.IsSmartCaseEnabled = true;
        fixture.Coordinator.Start();
        foreach (char c in "hello.")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        fixture.Platform.Next = Context(window: 0x2000);
        foreach (char c in "hello")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Empty(fixture.Platform.Applied);
    }

    [Fact]
    public void SmartCaseKeepsSentenceStartWhileEditingFirstWord()
    {
        var fixture = new Fixture();
        fixture.Settings.IsSmartCaseEnabled = true;
        fixture.Coordinator.Start();
        foreach (char c in "hello.")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        foreach (char c in "helx")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Text('x') with { VirtualKey = 0x08, Text = null, Backspace = true });
        foreach (char c in "lo")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Equal("Hello", Assert.Single(fixture.Platform.Applied).Plan.Replacement);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    public void SmartCaseCapitalizesFirstWordWhenStartOfInputIsConfirmed(int inputLength)
    {
        var fixture = new Fixture();
        fixture.Settings.IsSmartCaseEnabled = true;
        fixture.Platform.InputStartLength = inputLength;
        fixture.Coordinator.Start();
        foreach (char c in "hello")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Equal("Hello", Assert.Single(fixture.Platform.Applied).Plan.Replacement);
    }

    [Fact]
    public void SmartCaseRecognizesNewInputAfterEnterWithoutChangingFocus()
    {
        var fixture = new Fixture();
        fixture.Settings.IsSmartCaseEnabled = true;
        fixture.Coordinator.Start();
        foreach (char c in "hello")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        fixture.Coordinator.OnEvent(Text('x') with { VirtualKey = 0x0D, Text = null, Enter = true });
        fixture.Platform.InputStartLength = 6;
        foreach (char c in "hello")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Equal("Hello", Assert.Single(fixture.Platform.Applied).Plan.Replacement);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(null, false)]
    public void SmartCaseRecoversFromRejectedBufferOnlyAtConfirmedInputStart(int? inputLength, bool confirmed)
    {
        var fixture = new Fixture();
        fixture.Settings.IsSmartCaseEnabled = true;
        fixture.Coordinator.Start();
        foreach (char c in "hello")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        fixture.Coordinator.OnEvent(Text('a') with { Control = true });
        fixture.Platform.InputStartLength = inputLength;
        fixture.Type('h');
        foreach (char c in "ello")
            fixture.Type(c);
        fixture.Platform.InputStartLength = 6;
        fixture.Coordinator.OnEvent(Boundary());
        if (confirmed)
            Assert.Equal("Hello", Assert.Single(fixture.Platform.Applied).Plan.Replacement);
        else
            Assert.Empty(fixture.Platform.Applied);
    }

    [Fact]
    public void SmartCaseCapitalizesInstantCorrectionAtConfirmedInputStart()
    {
        var fixture = new Fixture();
        fixture.Settings.IsSmartCaseEnabled = true;
        fixture.Platform.InputStartLength = 4;
        fixture.Coordinator.Start();
        foreach (char c in "ghbd")
            fixture.Type(c);
        Assert.Equal("Прив", Assert.Single(fixture.Platform.Applied).Plan.Replacement);
    }

    [Fact]
    public void SmartCaseKeepsSentenceStartAfterOwnCorrectionEvents()
    {
        var fixture = new Fixture();
        fixture.Settings.IsSmartCaseEnabled = true;
        fixture.Coordinator.Start();
        foreach (char c in "HEllo.")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Equal("Hello.", Assert.Single(fixture.Platform.Applied).Plan.Replacement);
        fixture.Coordinator.OnEvent(Text('x') with { IsInjected = true, IsOwnCorrection = true });
        foreach (char c in "hello")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Equal(new[] { "Hello.", "Hello" }, fixture.Platform.Applied.Select(input => input.Plan.Replacement));
    }

    [Fact]
    public void SmartCaseCapitalizesConsecutiveSentencesWithoutAssumingFirstWordIsStart()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Settings.IsSmartCaseEnabled = true;
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        foreach (char c in "нет первое слово не подходит. кстати даже после точки. начало предложения. ")
        {
            if (c == ' ')
                fixture.Coordinator.OnEvent(Boundary());
            else
                fixture.Type(c);
        }
        Assert.Equal(new[] { "Кстати", "Начало" }, fixture.Platform.Applied.Select(input => input.Plan.Replacement));
    }

    [Fact]
    public void SmartCaseDoesNotPreemptLayoutCorrectionAtSentenceStart()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Settings.IsSmartCaseEnabled = true;
        fixture.Coordinator.Start();
        foreach (char c in "hello.")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        var applied = Assert.Single(fixture.Platform.Applied);
        Assert.Equal("Привет", applied.Plan.Replacement);
        Assert.True(applied.Plan.SwitchLayout);
    }

    [Fact]
    public void SmartCaseCapitalizesInstantLayoutCorrectionAtSentenceStart()
    {
        var fixture = new Fixture();
        fixture.Settings.IsSmartCaseEnabled = true;
        fixture.Coordinator.Start();
        foreach (char c in "hello.")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        foreach (char c in "ghbd")
            fixture.Type(c);
        var applied = Assert.Single(fixture.Platform.Applied);
        Assert.Equal("Прив", applied.Plan.Replacement);
        Assert.True(applied.Plan.SwitchLayout);
        Assert.False(applied.Plan.TrailingSpace);
    }

    [Fact]
    public void TypoCorrectionRecordsSameLanguageStatistic()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Settings.IsTypoCorrectionEnabled = true;
        fixture.Coordinator.Start();
        foreach (char c in "teh")
            fixture.Type(c);
        Assert.Empty(fixture.Platform.Applied);
        fixture.Coordinator.OnEvent(Boundary());

        var applied = Assert.Single(fixture.Platform.Applied);
        Assert.Equal("the", applied.Plan.Replacement);
        Assert.False(applied.Plan.SwitchLayout);
        Assert.Null(applied.Target);
        Assert.Equal(1, fixture.Settings.Statistics.TypoFixCount);
        Assert.Equal(0, fixture.Settings.Statistics.AutoSwitchCount);
    }

    [Fact]
    public void UndoImmediatelyAfterTypoCorrectionReportsOriginalWord()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Settings.IsLearningEnabled = true;
        fixture.Settings.IsTypoCorrectionEnabled = true;
        var feedback = new List<BackgroundLearningFeedback>();
        fixture.Coordinator.LearningSink = item => { feedback.Add(item); return true; };
        fixture.Coordinator.Start();
        foreach (char c in "teh")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        fixture.Coordinator.OnEvent(Chord());
        fixture.Coordinator.OnEvent(Text('z') with { VirtualKey = 0x5A, Control = true });

        var undo = Assert.Single(feedback, item => item.Kind == BackgroundLearningKind.RevertedCorrection);
        Assert.Equal(new LayoutCandidate("teh", Language.English), undo.Original);
        Assert.Equal(new LayoutCandidate("the", Language.English), undo.Corrected);
    }

    [Fact]
    public void UndoAfterTypingAnotherWordDoesNotLearnPriorCorrection()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Settings.IsLearningEnabled = true;
        fixture.Settings.IsTypoCorrectionEnabled = true;
        var feedback = new List<BackgroundLearningFeedback>();
        fixture.Coordinator.LearningSink = item => { feedback.Add(item); return true; };
        fixture.Coordinator.Start();
        foreach (char c in "teh")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        fixture.Type('x');
        fixture.Coordinator.OnEvent(Text('z') with { VirtualKey = 0x5A, Control = true });

        Assert.DoesNotContain(feedback, item => item.Kind == BackgroundLearningKind.RevertedCorrection);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UndoRequiresSameVerifiedField(bool pointerChanged)
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Settings.IsLearningEnabled = true;
        fixture.Settings.IsTypoCorrectionEnabled = true;
        var feedback = new List<BackgroundLearningFeedback>();
        fixture.Coordinator.LearningSink = item => { feedback.Add(item); return true; };
        fixture.Coordinator.Start();
        foreach (char c in "teh")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        if (pointerChanged)
            fixture.Coordinator.OnEvent(Text('x') with { IsPointerAction = true });
        else
            fixture.Platform.Next = Context(window: 0x2000);
        fixture.Coordinator.OnEvent(Text('z') with { VirtualKey = 0x5A, Control = true });

        Assert.DoesNotContain(feedback, item => item.Kind == BackgroundLearningKind.RevertedCorrection);
    }

    [Fact]
    public void FullDeletionAndRetypeLearnsInsteadOfCorrectingAgain()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Settings.IsLearningEnabled = true;
        fixture.Settings.IsTypoCorrectionEnabled = true;
        var feedback = new List<BackgroundLearningFeedback>();
        fixture.Coordinator.LearningSink = item => { feedback.Add(item); return true; };
        fixture.Coordinator.Start();
        foreach (char c in "teh")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        for (int i = 0; i < 4; i++)
            fixture.Coordinator.OnEvent(Text('\b') with { VirtualKey = 8, Backspace = true, Text = null });
        foreach (char c in "teh")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());

        Assert.Single(fixture.Platform.Applied);
        Assert.Equal("teh", fixture.Coordinator.Buffer.Word);
        Assert.Equal(new LayoutCandidate("teh", Language.English),
            Assert.Single(feedback, item => item.Kind == BackgroundLearningKind.RevertedCorrection).Original);
    }

    [Fact]
    public void RetypeCanReturnToOriginalLayoutAfterDeletingCorrection()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Settings.IsLearningEnabled = true;
        var feedback = new List<BackgroundLearningFeedback>();
        fixture.Coordinator.LearningSink = item => { feedback.Add(item); return true; };
        fixture.Coordinator.Start();
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Equal("привет", Assert.Single(fixture.Platform.Applied).Plan.Replacement);
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        for (int i = 0; i < 7; i++)
            fixture.Coordinator.OnEvent(Text('\b') with { VirtualKey = 8, Backspace = true, Text = null });
        fixture.Platform.Next = Context(layoutHandle: UsHandle);
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());

        Assert.Single(fixture.Platform.Applied);
        Assert.Equal("ghbdtn", fixture.Coordinator.Buffer.Word);
        Assert.Equal(new LayoutCandidate("ghbdtn", Language.English),
            Assert.Single(feedback, item => item.Kind == BackgroundLearningKind.RevertedCorrection).Original);
    }

    [Fact]
    public void DisablingAndEnablingLearningInvalidatesPendingUndo()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Settings.IsLearningEnabled = true;
        fixture.Settings.IsTypoCorrectionEnabled = true;
        var feedback = new List<BackgroundLearningFeedback>();
        fixture.Coordinator.LearningSink = item => { feedback.Add(item); return true; };
        fixture.Coordinator.Start();
        foreach (char c in "teh")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());

        var disabled = SettingsStore.DetachedCopy(fixture.Settings);
        disabled.IsLearningEnabled = false;
        fixture.Coordinator.UpdateSnapshot(new(disabled, Fixture.CreateDecision(disabled)));
        fixture.Coordinator.UpdateSnapshot(new(fixture.Settings, fixture.Decision));
        fixture.Coordinator.OnEvent(Text('z') with { VirtualKey = 0x5A, Control = true });

        Assert.DoesNotContain(feedback, item => item.Kind == BackgroundLearningKind.RevertedCorrection);
    }

    [Fact]
    public void ManualConversionReportsConfirmedCorrection()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false, AutoSwitchEnabled = false };
        fixture.Settings.IsLearningEnabled = true;
        var feedback = new List<BackgroundLearningFeedback>();
        fixture.Coordinator.LearningSink = item => { feedback.Add(item); return true; };
        fixture.Coordinator.Start();
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());

        var manual = Assert.Single(feedback, item => item.Kind == BackgroundLearningKind.ManualCorrection);
        Assert.Equal(new LayoutCandidate("ghbdtn", Language.English), manual.Original);
        Assert.Equal(new LayoutCandidate("привет", Language.Russian), manual.Corrected);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void LearningOfCompletedWordRequiresConsentAndVerifiedField(bool enabled, bool verified)
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Settings.IsLearningEnabled = enabled;
        fixture.Platform.LearningFieldVerified = verified;
        var feedback = new List<BackgroundLearningFeedback>();
        fixture.Coordinator.LearningSink = item => { feedback.Add(item); return true; };
        fixture.Coordinator.Start();
        fixture.Coordinator.OnEvent(Boundary());
        foreach (char c in "hello")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());

        Assert.Equal(enabled && verified ? 1 : 0,
            feedback.Count(item => item.Kind == BackgroundLearningKind.CompletedWord));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OwnInstantLayoutSwitchPreservesWholeWordForTypoCorrection(bool observeDuringIdle)
    {
        var fixture = new Fixture();
        fixture.Settings.IsTypoCorrectionEnabled = true;
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();

        foreach (char c in "цштв")
            fixture.Type(c);
        Assert.Equal("wind", Assert.Single(fixture.Platform.Applied).Plan.Replacement);

        fixture.Platform.Next = Context(layoutHandle: UsHandle);
        if (observeDuringIdle)
            fixture.Coordinator.AdvanceGestures();

        foreach (char c in "ows")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());

        Assert.Single(fixture.Platform.Applied);
        Assert.Equal("windows", fixture.Coordinator.Buffer.Word);
        Assert.Equal(0, fixture.Settings.Statistics.TypoFixCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SentencePeriodAfterInstantEnglishWordRestoresRussianLayout(bool smartCase)
    {
        var fixture = new Fixture();
        fixture.Settings.IsSmartCaseEnabled = smartCase;
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        TypeWords(fixture, "Слить в ьфшт");
        var word = Assert.Single(fixture.Platform.Applied);
        Assert.Equal("main", word.Plan.Replacement);
        Assert.Equal(LayoutProjection.UsId, word.Target);

        fixture.Platform.Next = Context(layoutHandle: UsHandle);
        fixture.Type('/');
        Assert.Single(fixture.Platform.Applied);
        fixture.Coordinator.OnEvent(Boundary());

        var period = Assert.Single(fixture.Platform.Applied.Skip(1));
        Assert.Equal("main.", period.Plan.Replacement);
        Assert.Equal(6, period.Plan.BackspaceCount);
        Assert.True(period.Plan.TrailingSpace);
        Assert.Equal(LayoutProjection.RussianId, period.Target);

        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        TypeWords(fixture, "удалить ");
        if (smartCase)
            Assert.Equal("Удалить", Assert.Single(fixture.Platform.Applied.Skip(2)).Plan.Replacement);
        else
            Assert.Equal(2, fixture.Platform.Applied.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CommaAndConjunctionAreRestoredAfterAutomaticSwitch(bool smartCase)
    {
        var fixture = new Fixture();
        fixture.Settings.IsSmartCaseEnabled = smartCase;
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        TypeWords(fixture, "Слить в мвщу");
        Assert.Equal("vdoe", Assert.Single(fixture.Platform.Applied).Plan.Replacement);

        fixture.Platform.Next = Context(layoutHandle: UsHandle);
        TypeWords(fixture, "ditor? ");
        Assert.Equal("vdoeditor?", fixture.Coordinator.Buffer.Word);
        Assert.Single(fixture.Platform.Applied);
        TypeWords(fixture, "yj ");
        var comma = Assert.Single(fixture.Platform.Applied.Skip(1));
        Assert.Equal(", но", comma.Plan.Replacement);
        Assert.Equal(5, comma.Plan.BackspaceCount);
        Assert.True(comma.Plan.TrailingSpace);
        Assert.Equal(LayoutProjection.RussianId, comma.Target);

        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        TypeWords(fixture, "и для других проектов ");
        Assert.Equal(2, fixture.Platform.Applied.Count);
    }

    [Fact]
    public void CommaAndConjunctionAreRestoredAfterUnknownLatinName()
    {
        var fixture = new Fixture();
        fixture.Coordinator.Start();

        TypeWords(fixture, "vdoeditor? yj ");

        var comma = Assert.Single(fixture.Platform.Applied);
        Assert.Equal(", но", comma.Plan.Replacement);
        Assert.Equal(5, comma.Plan.BackspaceCount);
        Assert.True(comma.Plan.TrailingSpace);
        Assert.Equal(LayoutProjection.RussianId, comma.Target);
    }

    [Theory]
    [InlineData("vdoeditor? ")]
    [InlineData("vdoeditor? hello ")]
    [InlineData("hello vdoeditor? yj ")]
    [InlineData("main? yj ")]
    [InlineData("vdoeditor?  yj ")]
    [InlineData("vdoeditor.com? yj ")]
    public void QuestionMarkIsPreservedWithoutEvidenceOfRussianComma(string typed)
    {
        var fixture = new Fixture();
        fixture.Coordinator.Start();

        TypeWords(fixture, typed);

        Assert.Empty(fixture.Platform.Applied);
    }

    [Theory]
    [InlineData("Слить в ", "main/ ", false)]
    [InlineData("Слить в ", "/feature ", true)]
    [InlineData("", "/ ", true)]
    public void KeepsSlashWithoutAutomaticSwitchInsideRussianProse(string context, string suffix, bool switched)
    {
        var fixture = new Fixture();
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();
        TypeWords(fixture, context);
        if (switched)
        {
            TypeWords(fixture, "ьфшт");
            Assert.Equal("main", Assert.Single(fixture.Platform.Applied).Plan.Replacement);
        }

        fixture.Platform.Next = Context(layoutHandle: UsHandle);
        TypeWords(fixture, suffix);

        Assert.Equal(switched ? 1 : 0, fixture.Platform.Applied.Count);
    }

    [Fact]
    public void OwnInstantLayoutSwitchDoesNotCarryWordIntoAnotherWindow()
    {
        var fixture = new Fixture();
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.Start();

        foreach (char c in "цштв")
            fixture.Type(c);
        Assert.Equal("wind", Assert.Single(fixture.Platform.Applied).Plan.Replacement);

        fixture.Platform.Next = Context(window: 0x2000, layoutHandle: UsHandle);
        fixture.Type('h');

        Assert.Equal("h", fixture.Coordinator.Buffer.Word);
        Assert.Null(fixture.Coordinator.PreviousLanguage);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void LayoutShortcutAfterObservedLayoutChangeKeepsTrackingNextWord(bool winSpace, bool retype)
    {
        var fixture = new Fixture(new ManualClock()) { InstantCorrectionEnabled = !retype };
        fixture.Coordinator.Start();
        TypeWords(fixture, "It ");
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Coordinator.AdvanceGestures();

        if (winSpace)
        {
            fixture.Coordinator.OnEvent(Text('x') with { VirtualKey = 0x5B, Text = null, Win = true });
            fixture.Coordinator.OnEvent(Boundary() with { Win = true });
        }
        else
            fixture.Coordinator.OnEvent(Text('x') with { VirtualKey = 0xA4, Text = null, Alt = true, Shift = true });

        if (retype)
        {
            const string wrong = "ыууьы";
            TypeWords(fixture, wrong);
            for (int i = 0; i < wrong.Length; i++)
                fixture.Coordinator.OnEvent(Text('x') with { VirtualKey = 0x08, Text = null, Backspace = true });
            fixture.InstantCorrectionEnabled = true;
        }

        TypeWords(fixture, "ыууь");
        var applied = Assert.Single(fixture.Platform.Applied);
        Assert.Equal("seem", applied.Plan.Replacement);
        Assert.Equal(4, applied.Plan.BackspaceCount);
        Assert.Equal(LayoutProjection.UsId, applied.Target);

        fixture.Platform.Next = Context(layoutHandle: UsHandle);
        TypeWords(fixture, "s ");
        Assert.Single(fixture.Platform.Applied);
        Assert.Equal("seems", fixture.Coordinator.Buffer.Word);
    }

    [Fact]
    public void TypoCorrectionHandlesConsecutiveCompletedWordsAndDisabling()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Settings.IsTypoCorrectionEnabled = true;
        fixture.Coordinator.Start();
        for (int i = 0; i < 3; i++)
        {
            foreach (char c in "teh")
                fixture.Type(c);
            fixture.Coordinator.OnEvent(Boundary());
        }
        Assert.Equal(3, fixture.Platform.Applied.Count);
        Assert.All(fixture.Platform.Applied, item => Assert.Equal("the", item.Plan.Replacement));
        Assert.Equal(3, fixture.Settings.Statistics.TypoFixCount);

        fixture.Settings.IsTypoCorrectionEnabled = false;
        fixture.Coordinator.UpdateSnapshot(new SystemInputSnapshot(fixture.Settings, Fixture.CreateDecision(fixture.Settings)));
        foreach (char c in "teh")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Equal(3, fixture.Platform.Applied.Count);
    }

    [Fact]
    public void TypoCorrectionRespectsExcludedContext()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Settings.IsTypoCorrectionEnabled = true;
        fixture.Platform.Next = Context(passwordField: true);
        fixture.Coordinator.Start();
        foreach (char c in "teh")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Empty(fixture.Platform.Applied);
        Assert.Equal(0, fixture.Settings.Statistics.TypoFixCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void YoficatorRestoresCompletedRussianWordWithoutSwitchingLayout(bool instant)
    {
        var fixture = new Fixture { InstantCorrectionEnabled = instant };
        fixture.Settings.IsYoficatorEnabled = true;
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);

        fixture.Coordinator.Start();
        foreach (char c in "ежик")
            fixture.Type(c);
        Assert.Empty(fixture.Platform.Applied);

        fixture.Coordinator.OnEvent(Boundary());

        var applied = Assert.Single(fixture.Platform.Applied);
        Assert.Equal("ёжик", applied.Plan.Replacement);
        Assert.False(applied.Plan.SwitchLayout);
        Assert.Null(applied.Target);
        Assert.Equal(1, fixture.Settings.Statistics.TypoFixCount);
        Assert.Equal("ёжик", fixture.Coordinator.Buffer.Word);
    }

    [Theory]
    [InlineData(LeftShift, false)]
    [InlineData(RightShift, true)]
    public void YoficatorRestoresCapitalizedWordTypedWithShift(int shiftKey, bool instant)
    {
        var clock = new ManualClock();
        var fixture = new Fixture(clock) { InstantCorrectionEnabled = instant };
        fixture.Settings.IsYoficatorEnabled = true;
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);

        fixture.Coordinator.Start();
        fixture.Coordinator.OnEvent(ShiftDown(shiftKey) with { Shift = true });
        fixture.Coordinator.OnEvent(Text('Е') with { VirtualKey = 0x54, Shift = true });
        fixture.Coordinator.OnEvent(ShiftUp(shiftKey));
        fixture.Coordinator.OnEvent(Text('л') with { VirtualKey = 0x4B });
        fixture.Coordinator.OnEvent(Text('к') with { VirtualKey = 0x52 });
        fixture.Coordinator.OnEvent(Text('а') with { VirtualKey = 0x46 });

        Assert.Equal("Елка", fixture.Coordinator.Buffer.Word);
        Assert.Empty(fixture.Platform.Applied);
        fixture.Coordinator.OnEvent(Boundary());

        var applied = Assert.Single(fixture.Platform.Applied);
        Assert.Equal("Ёлка", applied.Plan.Replacement);
        Assert.False(applied.Plan.SwitchLayout);
        Assert.Null(applied.Target);
        Assert.Equal(1, fixture.Settings.Statistics.TypoFixCount);
        clock.Advance(TimeSpan.FromMilliseconds(700));
        fixture.Coordinator.AdvanceGestures();
        Assert.Empty(fixture.Platform.LayoutSwitchRequests);
    }

    [Fact]
    public void ForegroundChangeResetsPreviousLanguage()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };

        fixture.Coordinator.Start();
        // Переключение на неправильную раскладку устанавливает контекст русского языка.
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Equal(Language.Russian, fixture.Coordinator.PreviousLanguage!.Value);

        // Изменение идентичности переднего плана очищает контекст языка.
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Type('i');
        Assert.Null(fixture.Coordinator.PreviousLanguage);
    }

    [Fact]
    public void BoundaryAndInstantHonorGatingFlags()
    {
        // Гейтинг по границе.
        var boundary = new Fixture { InstantCorrectionEnabled = false, AutoSwitchEnabled = false };
        boundary.Coordinator.Start();
        foreach (char c in "ghbdtn")
            boundary.Type(c);
        boundary.Coordinator.OnEvent(Boundary());
        Assert.Empty(boundary.Platform.Applied);

        // Мгновенный гейтинг.
        var instant = new Fixture { InstantCorrectionEnabled = false };
        instant.Coordinator.Start();
        foreach (char c in "ghbdtn")
            instant.Type(c);
        Assert.Empty(instant.Platform.Applied);
    }

    [Fact]
    public void AutomaticSwitchingOffStopsInstantCorrection()
    {
        var fixture = new Fixture { AutoSwitchEnabled = false };

        fixture.Coordinator.Start();
        foreach (char c in "ghbdtn")
            fixture.Type(c);

        Assert.Empty(fixture.Platform.Applied);
        Assert.Equal("ghbdtn", fixture.Coordinator.Buffer.Word);
    }

    [Fact]
    public void ManualGesturesWorkWithAutomaticSwitchingOff()
    {
        var fixture = new Fixture(new ManualClock()) { AutoSwitchEnabled = false };

        fixture.Coordinator.Start();
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());

        Assert.Equal("привет", Assert.Single(fixture.Platform.Applied).Plan.Replacement);
    }

    [Fact]
    public void SingleShiftSwitchesLayout()
    {
        var fixture = new Fixture(new ManualClock()) { DoubleShiftEnabled = false, AutoSwitchEnabled = false };

        fixture.Coordinator.Start();
        fixture.Type('h'); // установить отслеживание и разрешенную пару раскладок
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());

        Assert.Equal(LayoutProjection.RussianId, Assert.Single(fixture.Platform.LayoutSwitchRequests));
        Assert.Equal(1, fixture.Settings.Statistics.ShiftSwitchCount);
        Assert.Equal("", fixture.Coordinator.Buffer.Word);
    }

    [Fact]
    public void DoubleShiftConvertsBufferedWord()
    {
        var fixture = new Fixture(new ManualClock()) { InstantCorrectionEnabled = false };

        fixture.Coordinator.Start();
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());

        var applied = Assert.Single(fixture.Platform.Applied);
        Assert.Equal("привет", applied.Plan.Replacement);
        Assert.True(applied.Plan.SwitchLayout);
        Assert.Equal(LayoutProjection.RussianId, applied.Target);
        Assert.Equal(1, fixture.Settings.Statistics.OptionSwitchCount);
        Assert.Equal("привет", fixture.Coordinator.Buffer.Word);
        Assert.Empty(fixture.Platform.LayoutSwitchRequests);
    }

    [Theory]
    [InlineData(0x24, false, false)]
    [InlineData(0x25, true, false)]
    [InlineData(0x23, false, true)]
    public void DoubleShiftConvertsOnlyTheTextTypedAfterNavigation(int key, bool control, bool trailingSpace)
    {
        var fixture = new Fixture(new ManualClock()) { AutoSwitchEnabled = false };
        fixture.Coordinator.Start();
        TypeWords(fixture, "hello");
        fixture.Coordinator.OnEvent(Text('x') with { VirtualKey = key, Text = null, Control = control });

        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        Assert.Empty(fixture.Platform.Applied);

        TypeWords(fixture, trailingSpace ? "ghbdtn " : "ghbdtn");
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());

        var applied = Assert.Single(fixture.Platform.Applied);
        Assert.Equal("привет", applied.Plan.Replacement);
        Assert.Equal(trailingSpace ? 7 : 6, applied.Plan.BackspaceCount);
        Assert.Equal(trailingSpace, applied.Plan.TrailingSpace);
        Assert.Equal(LayoutProjection.RussianId, applied.Target);
    }

    [Theory]
    [InlineData(120, 0, true)]
    [InlineData(720, 750, false)]
    public void DoubleShiftUsesHookTimingEvenWhenTheWorkerFallsBehind(int secondRelease,
        int firstProcessingDelay, bool converts)
    {
        var clock = new ManualClock();
        var fixture = new Fixture(clock) { AutoSwitchEnabled = false, SingleShiftEnabled = false };
        fixture.Platform.SelectedText = "cjpdexyjt";
        fixture.Coordinator.Start();

        clock.Advance(TimeSpan.FromMilliseconds(firstProcessingDelay));
        fixture.Coordinator.OnEvent(ShiftDown() with { HookTimestamp = 0 });
        clock.Advance(TimeSpan.FromMilliseconds(20));
        fixture.Coordinator.OnEvent(ShiftUp() with { HookTimestamp = TimeSpan.FromMilliseconds(20).Ticks });
        clock.Advance(TimeSpan.FromMilliseconds(750 - firstProcessingDelay));
        fixture.Coordinator.OnEvent(ShiftDown() with { HookTimestamp = TimeSpan.FromMilliseconds(secondRelease - 20).Ticks });
        fixture.Coordinator.OnEvent(ShiftUp() with { HookTimestamp = TimeSpan.FromMilliseconds(secondRelease).Ticks });

        Assert.Equal(converts ? "созвучное" : "cjpdexyjt", fixture.Platform.SelectedText);
        Assert.Empty(fixture.Platform.LayoutSwitchRequests);
    }

    [Fact]
    public void DoubleShiftDoesNotConvertInTheFieldFocusedAfterTheEventsWereQueued()
    {
        var fixture = new Fixture(new ManualClock()) { AutoSwitchEnabled = false };
        fixture.Platform.Next = Context() with { FocusWindow = 0x2000 };
        fixture.Platform.SelectedText = "cjpdexyjt";
        fixture.Coordinator.Start();
        var originalFocus = ((nint)0x1000, (nint)0x1000);

        fixture.Coordinator.OnEvent(ShiftDown() with { HookShiftTarget = originalFocus });
        fixture.Coordinator.OnEvent(ShiftUp() with { HookShiftTarget = originalFocus });
        fixture.Coordinator.OnEvent(ShiftDown() with { HookShiftTarget = originalFocus });
        fixture.Coordinator.OnEvent(ShiftUp() with { HookShiftTarget = originalFocus });

        Assert.Equal("cjpdexyjt", fixture.Platform.SelectedText);
        Assert.Equal(0, fixture.Platform.SelectionReads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DoubleShiftDoesNotReplaceTextAfterNewerInputArrives(bool selection)
    {
        var fixture = new Fixture(new ManualClock()) { AutoSwitchEnabled = false };
        bool newerInput = false;
        fixture.Coordinator.HasNewerInput = _ => newerInput;
        fixture.Coordinator.Start();
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        fixture.Platform.SelectedText = selection ? "cjpdexyjt" : null;
        fixture.Platform.OnSelectionRead = () => newerInput = true;

        fixture.Coordinator.OnEvent(ShiftDown() with { HookTimestamp = 0 });
        fixture.Coordinator.OnEvent(ShiftUp() with { HookTimestamp = 0 });
        fixture.Coordinator.OnEvent(ShiftDown() with { HookTimestamp = 0 });
        fixture.Coordinator.OnEvent(ShiftUp() with { HookTimestamp = 0 });

        Assert.Equal(selection ? "cjpdexyjt" : null, fixture.Platform.SelectedText);
        Assert.Empty(fixture.Platform.Applied);
        Assert.Equal(0, fixture.Settings.Statistics.OptionSwitchCount);
    }

    [Fact]
    public void DoubleShiftCanRetryBufferedWordAfterUncertainSelection()
    {
        var fixture = new Fixture(new ManualClock()) { AutoSwitchEnabled = false };
        fixture.Coordinator.Start();
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        fixture.Platform.SelectionUncertain = true;

        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());

        Assert.Empty(fixture.Platform.Applied);
        Assert.Equal("ghbdtn", fixture.Coordinator.Buffer.Word);

        fixture.Platform.SelectionUncertain = false;
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());

        Assert.Equal("привет", Assert.Single(fixture.Platform.Applied).Plan.Replacement);
    }

    [Fact]
    public void DoubleShiftConvertsSelectionWithoutGuessingAmbiguousPunctuation()
    {
        var fixture = new Fixture(new ManualClock()) { AutoSwitchEnabled = false };
        fixture.LayoutPlatform.Installed = [new(103, 0x0809,
            "`1234567890-=qwertyuiop[]asdfghjkl;'#zxcvbnm,./\\ ",
            "¬!\"£$%^&*()_+QWERTYUIOP{}ASDFGHJKL:@~ZXCVBNM<>?| ",
            "`1234567890-=QWERTYUIOP[]ASDFGHJKL;'#ZXCVBNM,./\\ ",
            "¬!\"£$%^&*()_+qwertyuiop{}asdfghjkl:@~zxcvbnm<>?| "), Russian(RussianHandle)];
        fixture.Platform.Next = Context(layoutHandle: RussianHandle);
        fixture.Platform.SelectedText = "привет / мир";
        fixture.Coordinator.Start();

        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());

        Assert.Equal("ghbdtn / vbh", fixture.Platform.SelectedText);
        Assert.Equal(LayoutProjection.UkId, fixture.Platform.SelectionTarget);
    }

    [Theory]
    [InlineData("cjpdexyjt", "созвучное", false, false)]
    [InlineData("ghbdtn vbh", "привет мир", false, true)]
    [InlineData("созвучное", "cjpdexyjt", true, true)]
    public void DoubleShiftConvertsSelectionBeforeBufferedWord(string source, string replacement,
        bool russian, bool hasBufferedWord)
    {
        var fixture = new Fixture(new ManualClock()) { AutoSwitchEnabled = false };
        fixture.Platform.Next = Context(layoutHandle: russian ? RussianHandle : UsHandle);
        fixture.Platform.SelectedText = source;
        fixture.Coordinator.Start();
        if (hasBufferedWord)
            fixture.Type(russian ? 'ф' : 'a');

        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        Assert.Equal(source, fixture.Platform.SelectedText);
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());

        Assert.Equal(replacement, fixture.Platform.SelectedText);
        Assert.Equal(russian ? LayoutProjection.UsId : LayoutProjection.RussianId,
            fixture.Platform.SelectionTarget);
        Assert.Empty(fixture.Platform.Applied);
        Assert.Equal(1, fixture.Settings.Statistics.OptionSwitchCount);
        Assert.Equal("", fixture.Coordinator.Buffer.Word);
    }

    [Theory]
    [InlineData("cjpdexyjt", true, null)]
    [InlineData("123", false, null)]
    [InlineData("cjpdexyjt", false, "denied")]
    [InlineData("cjpdexyjt", false, "password")]
    public void DoubleShiftDoesNotRewriteBufferedWordWhenSelectionCannotBeReplaced(
        string selection, bool rejectsReplacement, string? protection)
    {
        var fixture = new Fixture(new ManualClock()) { AutoSwitchEnabled = false, DeniedApps = ["blocked.exe"] };
        fixture.Coordinator.Start();
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        fixture.Platform.SelectedText = selection;
        fixture.Platform.RejectSelectionReplacement = rejectsReplacement;
        fixture.Platform.Next = protection switch
        {
            "denied" => Context(executable: "blocked.exe"),
            "password" => Context(passwordField: true),
            _ => fixture.Platform.Next
        };

        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());

        Assert.Equal(protection is null ? 1 : 0, fixture.Platform.SelectionReads);
        Assert.Equal(selection, fixture.Platform.SelectedText);
        Assert.Empty(fixture.Platform.Applied);
        Assert.Empty(fixture.Platform.LayoutSwitchRequests);
        Assert.Equal(0, fixture.Settings.Statistics.OptionSwitchCount);
    }

    [Fact]
    public void DoubleShiftDoesNotReadSelectionAfterFocusChangesDuringGestureDispatch()
    {
        var fixture = new Fixture(new ManualClock()) { AutoSwitchEnabled = false };
        fixture.Platform.SelectedText = "cjpdexyjt";
        fixture.Coordinator.Start();
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Platform.OnContextRead = () => fixture.Platform.OnContextRead =
            () => fixture.Platform.Next = Context() with { FocusWindow = 0x2000 };

        fixture.Coordinator.OnEvent(ShiftUp());

        Assert.Equal(0, fixture.Platform.SelectionReads);
        Assert.Equal("cjpdexyjt", fixture.Platform.SelectedText);
        Assert.Empty(fixture.Platform.Applied);
        Assert.Equal(0, fixture.Settings.Statistics.OptionSwitchCount);
    }

    [Theory]
    [InlineData('.', 'ю', false, false, false)]
    [InlineData('/', '.', false, false, false)]
    [InlineData('d', 'в', false, false, false)]
    [InlineData('в', 'd', true, false, false)]
    [InlineData('.', '/', true, false, false)]
    [InlineData('в', 'd', true, true, false)]
    [InlineData('.', 'ю', false, false, true)]
    [InlineData('/', '.', false, false, true)]
    [InlineData('в', 'd', true, false, true)]
    [InlineData('в', 'd', true, true, true)]
    public void DoubleShiftConvertsSingleBufferedCharacter(char source, char replacement, bool russian,
        bool afterSpace, bool autoSwitch)
    {
        var fixture = new Fixture(new ManualClock()) { AutoSwitchEnabled = autoSwitch };
        fixture.Platform.Next = Context(layoutHandle: russian ? RussianHandle : UsHandle);
        fixture.Coordinator.Start();
        fixture.Type(source);
        if (afterSpace)
            fixture.Coordinator.OnEvent(Boundary());
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());

        var applied = Assert.Single(fixture.Platform.Applied);
        Assert.Equal(new SystemInputPlan(afterSpace ? 2 : 1, replacement.ToString(), afterSpace, true), applied.Plan);
        Assert.Equal(russian ? LayoutProjection.UsId : LayoutProjection.RussianId, applied.Target);
        Assert.Equal(replacement.ToString(), fixture.Coordinator.Buffer.Word);
        Assert.Equal(1, fixture.Settings.Statistics.OptionSwitchCount);
        Assert.Empty(fixture.Platform.LayoutSwitchRequests);
    }

    [Fact]
    public void AdvanceGesturesFiresLoneSingleShift()
    {
        var clock = new ManualClock();
        var fixture = new Fixture(clock);

        fixture.Coordinator.Start();
        fixture.Type('h'); // установить отслеживание, чтобы переключение могло разрешиться
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp()); // ожидание одиночного нажатия

        Assert.Empty(fixture.Platform.LayoutSwitchRequests);

        clock.Advance(TimeSpan.FromMilliseconds(700));
        fixture.Coordinator.AdvanceGestures();

        Assert.Equal(LayoutProjection.RussianId, Assert.Single(fixture.Platform.LayoutSwitchRequests));
    }

    [Fact]
    public async Task HostWorkerExpiresSingleShiftWithoutFurtherInput()
    {
        var fixture = new Fixture();
        var queue = new SystemInputQueue();
        using var cancellation = new CancellationTokenSource();
        var switched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Coordinator.StatisticsChanged += (_, _) => switched.TrySetResult();
        fixture.Coordinator.Start();

        var worker = HostSession.DrainSystemInputAsync(queue, fixture.Coordinator, cancellation.Token);
        try
        {
            queue.Enqueue(ShiftDown());
            queue.Enqueue(ShiftUp());

            await switched.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(LayoutProjection.RussianId, Assert.Single(fixture.Platform.LayoutSwitchRequests));
        }
        finally
        {
            cancellation.Cancel();
            await worker;
        }
    }

    [Fact]
    public void DoubleShiftWithoutWordDoesNotConvert()
    {
        var fixture = new Fixture();

        fixture.Coordinator.Start();
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());

        Assert.Empty(fixture.Platform.Applied);
        Assert.Empty(fixture.Platform.LayoutSwitchRequests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ChordRequestsToggleInsteadOfWritingSettings(bool enabled)
    {
        var fixture = new Fixture(new ManualClock()) { AutoSwitchEnabled = enabled };
        int requests = 0;
        fixture.Coordinator.ToggleAutoSwitchRequested += (_, _) => requests++;

        fixture.Coordinator.Start();
        fixture.Coordinator.OnEvent(ShiftDown(LeftShift));
        fixture.Coordinator.OnEvent(ShiftDown(RightShift));
        fixture.Coordinator.OnEvent(ShiftUp(LeftShift));
        fixture.Coordinator.OnEvent(ShiftUp(RightShift));

        Assert.Equal(1, requests);
        Assert.Equal(enabled, fixture.Settings.IsAutoSwitchEnabled);
    }

    [Theory]
    [InlineData("password")]
    [InlineData("elevated")]
    [InlineData("same process")]
    [InlineData("denied")]
    [InlineData("unresolved")]
    public void ChordInDeclinedContextRequestsNothing(string context)
    {
        var fixture = new Fixture(new ManualClock()) { DeniedApps = ["game.exe"] };
        int requests = 0;
        fixture.Coordinator.ToggleAutoSwitchRequested += (_, _) => requests++;
        fixture.Coordinator.Start();
        fixture.Type('h');
        fixture.Platform.Next = context switch
        {
            "password" => Context(passwordField: true),
            "elevated" => Context(elevated: true),
            "same process" => Context(sameProcess: true),
            "denied" => Context(executable: "game.exe"),
            "unresolved" => Context(layoutHandle: 999),
            _ => throw new ArgumentOutOfRangeException(nameof(context))
        };
        fixture.Coordinator.OnEvent(ShiftDown(LeftShift));
        fixture.Coordinator.OnEvent(ShiftDown(RightShift));
        fixture.Coordinator.OnEvent(ShiftUp(LeftShift));
        fixture.Coordinator.OnEvent(ShiftUp(RightShift));

        Assert.Equal(0, requests);
        Assert.True(fixture.Settings.IsAutoSwitchEnabled);
    }

    [Fact]
    public void UpdateSnapshotAppliesNewSettingsWithoutRestart()
    {
        var fixture = new Fixture { InstantCorrectionEnabled = false };
        fixture.Coordinator.Start();
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        Assert.Single(fixture.Platform.Applied);

        var updated = SettingsStore.DetachedCopy(fixture.Settings);
        updated.IsAutoSwitchEnabled = false;
        fixture.Coordinator.UpdateSnapshot(new SystemInputSnapshot(updated, Fixture.CreateDecision(updated)));
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());

        Assert.Single(fixture.Platform.Applied);
    }

    [Fact]
    public void UpdateSnapshotInvalidatesCachedLayoutPair()
    {
        var fixture = new Fixture(new ManualClock()) { DoubleShiftEnabled = false };
        fixture.Coordinator.Start();
        fixture.Type('h');

        var updated = SettingsStore.DetachedCopy(fixture.Settings);
        updated.ActiveLayoutIds = [LayoutProjection.UsId];
        var installed = fixture.LayoutPlatform.Installed;
        fixture.LayoutPlatform.Installed = [Us(UsHandle)];
        fixture.Coordinator.UpdateSnapshot(new SystemInputSnapshot(updated, Fixture.CreateDecision(updated)));
        int requests = 0;
        fixture.Coordinator.ToggleAutoSwitchRequested += (_, _) => requests++;
        fixture.Coordinator.OnEvent(ShiftDown(LeftShift));
        fixture.Coordinator.OnEvent(ShiftDown(RightShift));
        fixture.Coordinator.OnEvent(ShiftUp(LeftShift));
        fixture.Coordinator.OnEvent(ShiftUp(RightShift));
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());

        Assert.Equal(0, requests);
        Assert.Empty(fixture.Platform.LayoutSwitchRequests);

        fixture.LayoutPlatform.Installed = installed;
        var automatic = SettingsStore.DetachedCopy(fixture.Settings);
        automatic.ActiveLayoutIds = [];
        fixture.Coordinator.UpdateSnapshot(new SystemInputSnapshot(automatic, Fixture.CreateDecision(automatic)));
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        Assert.Equal(LayoutProjection.RussianId, Assert.Single(fixture.Platform.LayoutSwitchRequests));
    }

    [Fact]
    public void UpdateSnapshotAppliesGestureAndDeniedApplicationPreferences()
    {
        var fixture = new Fixture(new ManualClock()) { DoubleShiftEnabled = false };
        fixture.Coordinator.Start();
        fixture.Type('h');
        int requests = 0;
        fixture.Coordinator.ToggleAutoSwitchRequested += (_, _) => requests++;

        var updated = SettingsStore.DetachedCopy(fixture.Settings);
        updated.IsSingleShiftEnabled = false;
        updated.GameModeDeniedApps = ["notepad.exe"];
        fixture.Coordinator.UpdateSnapshot(new SystemInputSnapshot(updated, Fixture.CreateDecision(updated)));
        fixture.Coordinator.OnEvent(ShiftDown(LeftShift));
        fixture.Coordinator.OnEvent(ShiftDown(RightShift));
        fixture.Coordinator.OnEvent(ShiftUp(LeftShift));
        fixture.Coordinator.OnEvent(ShiftUp(RightShift));
        Assert.Equal(0, requests);

        fixture.Platform.Next = Context(executable: "other.exe");
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        Assert.Empty(fixture.Platform.LayoutSwitchRequests);
    }

    [Fact]
    public void StatisticsChangedIsRaisedAfterBackgroundActions()
    {
        var fixture = new Fixture(new ManualClock()) { InstantCorrectionEnabled = false, DoubleShiftEnabled = false };
        var observed = new List<(long Auto, long Shift, long Option, long Typo)>();
        fixture.Coordinator.StatisticsChanged += (_, _) =>
        {
            var stats = fixture.Settings.Statistics;
            observed.Add((stats.AutoSwitchCount, stats.ShiftSwitchCount, stats.OptionSwitchCount, stats.TypoFixCount));
        };
        fixture.Coordinator.Start();
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(Boundary());
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        var updated = SettingsStore.DetachedCopy(fixture.Settings);
        updated.IsDoubleShiftEnabled = true;
        fixture.Coordinator.UpdateSnapshot(new SystemInputSnapshot(updated, Fixture.CreateDecision(updated)));
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());

        Assert.Equal(new (long, long, long, long)[] { (1, 0, 0, 0), (1, 1, 0, 0), (1, 1, 1, 0) }, observed);
    }

    [Fact]
    public void InjectedEventDoesNotDisqualifyTap()
    {
        var clock = new ManualClock();
        var fixture = new Fixture(clock);

        fixture.Coordinator.Start();
        fixture.Type('h'); // установить отслеживание
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp()); // ожидание одиночного нажатия

        // Внедренное наблюдение не относится к жесту и не должно прерывать нажатие.
        fixture.Coordinator.OnEvent(new SystemInputEvent(0x41, IsDown: true, IsInjected: true,
            Control: false, Alt: false, Win: false, Shift: false, CapsLock: false,
            Backspace: false, Space: false, Enter: false, Tab: false, Text: 'x'));

        clock.Advance(TimeSpan.FromMilliseconds(700));
        fixture.Coordinator.AdvanceGestures();

        Assert.Equal(LayoutProjection.RussianId, Assert.Single(fixture.Platform.LayoutSwitchRequests));
    }

    [Fact]
    public void KeyPressedCancelsPendingTap()
    {
        var clock = new ManualClock();
        var fixture = new Fixture(clock);

        fixture.Coordinator.Start();
        fixture.Type('h'); // установить отслеживание
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp()); // ожидание одиночного нажатия
        fixture.Type('i'); // позднее нажатие клавиши отменяет ожидающее нажатие

        clock.Advance(TimeSpan.FromMilliseconds(700));
        fixture.Coordinator.AdvanceGestures();

        Assert.Empty(fixture.Platform.LayoutSwitchRequests);
    }

    [Fact]
    public void LayoutSwitchActionInvalidatesBufferAndPair()
    {
        var fixture = new Fixture { DoubleShiftEnabled = false, InstantCorrectionEnabled = false };

        fixture.Coordinator.Start();
        foreach (char c in "ghbdtn")
            fixture.Type(c);
        Assert.Equal("ghbdtn", fixture.Coordinator.Buffer.Word);

        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());

        Assert.Equal(LayoutProjection.RussianId, Assert.Single(fixture.Platform.LayoutSwitchRequests));
        Assert.Equal("", fixture.Coordinator.Buffer.Word);
        Assert.Equal(1, fixture.Settings.Statistics.ShiftSwitchCount);

        // Кэш удаленных пар заставляет следующий жест заново разрешить активные раскладки.
        int readsBefore = fixture.LayoutPlatform.InstalledReads;
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp());
        Assert.Equal(2, fixture.Platform.LayoutSwitchRequests.Count);
        Assert.True(fixture.LayoutPlatform.InstalledReads > readsBefore);
    }

    [Fact]
    public void ForegroundChangeDiscardsPendingTap()
    {
        var clock = new ManualClock();
        var fixture = new Fixture(clock);

        fixture.Coordinator.Start();
        fixture.Type('h'); // установить отслеживание в первом окне
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp()); // ожидание одиночного нажатия

        fixture.Platform.Next = Context(window: 0x2000); // переход в другое окно

        clock.Advance(TimeSpan.FromMilliseconds(700));
        fixture.Coordinator.AdvanceGestures();

        Assert.Empty(fixture.Platform.LayoutSwitchRequests);
    }

    [Fact]
    public void ShiftTapInNewWindowDoesNotFoldIntoTap()
    {
        var clock = new ManualClock();
        var fixture = new Fixture(clock);

        fixture.Coordinator.Start();
        fixture.Type('h'); // установить отслеживание и разрешенную пару в окне A
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp()); // ожидаемое нажатие в A

        fixture.Platform.Next = Context(window: 0x2000); // Alt-Tab к окну B
        fixture.Coordinator.OnEvent(ShiftDown());        // второе нажатие, без промежуточного истечения срока действия
        fixture.Coordinator.OnEvent(ShiftUp());

        clock.Advance(TimeSpan.FromMilliseconds(700));
        fixture.Coordinator.AdvanceGestures();

        // Ожидаемое нажатие в A было отменено при изменении идентичности; нажатие B разрешилось
        // как собственное одиночное переключение, а не как продолжение двойного нажатия A.
        Assert.Empty(fixture.Platform.Applied);
        Assert.Equal(LayoutProjection.RussianId, Assert.Single(fixture.Platform.LayoutSwitchRequests));
    }

    [Fact]
    public void RestartDropsPendingTap()
    {
        var clock = new ManualClock();
        var fixture = new Fixture(clock);

        fixture.Coordinator.Start();
        fixture.Type('h'); // установить отслеживание
        fixture.Coordinator.OnEvent(ShiftDown());
        fixture.Coordinator.OnEvent(ShiftUp()); // ожидание одиночного нажатия

        fixture.Coordinator.Stop();
        fixture.Coordinator.Start();

        clock.Advance(TimeSpan.FromMilliseconds(700));
        fixture.Coordinator.AdvanceGestures();

        Assert.Empty(fixture.Platform.LayoutSwitchRequests);
    }

    private const int LeftShift = 0xA0;
    private const int RightShift = 0xA1;

    private const nint UsHandle = 101;
    private const nint RussianHandle = 102;

    private static void AssertDeclines(ForegroundContext context)
    {
        var fixture = new Fixture();
        fixture.Coordinator.Start();
        fixture.Platform.Next = context;
        fixture.Type('h');
        fixture.Coordinator.OnEvent(Boundary());

        Assert.Empty(fixture.Platform.Applied);
        Assert.Equal("", fixture.Coordinator.Buffer.Word);
    }

    private static ForegroundContext Context(
        nint window = 0x1000,
        nint layoutHandle = UsHandle,
        uint processId = 1234,
        string? executable = "notepad.exe",
        bool passwordField = false,
        bool elevated = false,
        bool sameProcess = false) =>
        new(window, processId, executable, window, layoutHandle, passwordField, elevated, sameProcess);

    private static SystemInputEvent Text(char c) =>
        new((int)c, IsDown: true, IsInjected: false, Control: false, Alt: false, Win: false, Shift: false,
            CapsLock: false, Backspace: false, Space: false, Enter: false, Tab: false, Text: c);

    private static SystemInputEvent Chord() =>
        new(0xA2, IsDown: true, IsInjected: false, Control: false, Alt: false, Win: false, Shift: false,
            CapsLock: false, Backspace: false, Space: false, Enter: false, Tab: false, Text: null);

    private static SystemInputEvent Boundary() =>
        new(0x20, IsDown: true, IsInjected: false, Control: false, Alt: false, Win: false, Shift: false,
            CapsLock: false, Backspace: false, Space: true, Enter: false, Tab: false, Text: null);

    private static SystemInputEvent ShiftDown(int virtualKey = LeftShift) =>
        new(virtualKey, IsDown: true, IsInjected: false, Control: false, Alt: false, Win: false, Shift: false,
            CapsLock: false, Backspace: false, Space: false, Enter: false, Tab: false, Text: null);

    private static SystemInputEvent ShiftUp(int virtualKey = LeftShift) =>
        new(virtualKey, IsDown: false, IsInjected: false, Control: false, Alt: false, Win: false, Shift: false,
            CapsLock: false, Backspace: false, Space: false, Enter: false, Tab: false, Text: null);

    private static KeyboardLayoutSnapshot Us(nint handle) => new(handle, 0x0409,
        "`1234567890-=qwertyuiop[]asdfghjkl;'\\zxcvbnm,./\\ ",
        "~!@#$%^&*()_+QWERTYUIOP{}ASDFGHJKL:\"|ZXCVBNM<>?| ",
        "`1234567890-=QWERTYUIOP[]ASDFGHJKL;'\\ZXCVBNM,./\\ ",
        "~!@#$%^&*()_+qwertyuiop{}asdfghjkl:\"|zxcvbnm<>?| ");

    private static KeyboardLayoutSnapshot Russian(nint handle) => new(handle, 0x0419,
        "ё1234567890-=йцукенгшщзхъфывапролджэ\\ячсмитьбю.\\ ",
        "Ё!\"№;%:?*()_+ЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭ/ЯЧСМИТЬБЮ,/ ",
        "Ё1234567890-=ЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭ\\ЯЧСМИТЬБЮ.\\ ",
        "ё!\"№;%:?*()_+йцукенгшщзхъфывапролджэ/ячсмитьбю,/ ");

    private sealed class Fixture
    {
        public ManualClock? Clock { get; }

        public FakePlatform Platform { get; } = new();

        public FakeLayoutPlatform LayoutPlatform { get; }

        public SwitcherSettings Settings { get; } = new()
        {
            ActiveLayoutIds = [LayoutProjection.UsId, LayoutProjection.RussianId]
        };

        public LayoutDescriptor Us { get; } = new(
            LayoutProjection.UsId, "English (US QWERTY)", Language.English, LayoutSupport.Supported);

        public LayoutDescriptor Ru { get; } = new(
            LayoutProjection.RussianId, "Russian (ЙЦУКЕН)", Language.Russian, LayoutSupport.Supported);

        public SystemInputDecision Decision { get; }

        public SystemInputCoordinator Coordinator { get; }

        public bool InstantCorrectionEnabled
        {
            set => Settings.IsInstantCorrectionEnabled = value;
        }

        public bool AutoSwitchEnabled
        {
            set => Settings.IsAutoSwitchEnabled = value;
        }

        public bool SingleShiftEnabled
        {
            set => Settings.IsSingleShiftEnabled = value;
        }

        public bool DoubleShiftEnabled
        {
            set => Settings.IsDoubleShiftEnabled = value;
        }

        public bool SplitShiftEnabled
        {
            set => Settings.IsSplitShiftEnabled = value;
        }

        public string[] DeniedApps
        {
            set => Settings.GameModeDeniedApps = value.ToImmutableHashSet(StringComparer.Ordinal);
        }

        public Fixture(ManualClock? clock = null)
        {
            Clock = clock;
            Decision = CreateDecision(Settings);
            LayoutPlatform = new FakeLayoutPlatform
            {
                Installed = [Us(UsHandle), Russian(RussianHandle)]
            };
            var layouts = new WindowsLayoutService(LayoutPlatform);
            Coordinator = new SystemInputCoordinator(Platform, layouts, new SystemInputSnapshot(Settings, Decision), clock);
            Platform.Next = Context();
        }

        public static SystemInputDecision CreateDecision(SwitcherSettings settings)
        {
            var dictionary = new DictionaryFixture();
            return new SystemInputDecision(new LanguageDetector(dictionary), new InstantCorrectionAnalyzer(dictionary),
                new ExceptionsService(settings), settings, dictionary,
                new TypoCorrector(new TestTypoLexicon(), dictionary));
        }

        public void Type(char c) => Coordinator.OnEvent(Text(c));
    }

    private sealed class FakePlatform : ISystemInputPlatform
    {
        public ForegroundContext? Next { get; set; }
        public int? InputStartLength { get; set; }
        public bool LearningFieldVerified { get; set; } = true;

        public bool CanLearn(ForegroundContext context) =>
            LearningFieldVerified && Next == context && !context.IsPasswordField && !context.IsElevated && !context.IsSameProcess;

        public bool IsAtInputStart(ForegroundContext context, int typedLength, bool allowBeforeLastCharacter = false) =>
            Next == context && (InputStartLength == typedLength ||
                (allowBeforeLastCharacter && InputStartLength == typedLength - 1));

        public List<AppliedInput> Applied { get; } = [];

        public List<string> LayoutSwitchRequests { get; } = [];

        public bool SwitchResult { get; set; } = true;
        public string? SelectedText { get; set; }
        public string? SelectionTarget { get; private set; }
        public int SelectionReads { get; private set; }
        public bool RejectSelectionReplacement { get; set; }
        public bool SelectionUncertain { get; set; }
        public Action? OnSelectionRead { get; set; }

        public Action? OnContextRead { get; set; }

        public ForegroundContext? GetForegroundContext()
        {
            var callback = OnContextRead;
            OnContextRead = null;
            callback?.Invoke();
            return Next;
        }

        public bool TryApplyInput(SystemInputPlan plan, string? targetLayoutId)
        {
            Applied.Add(new AppliedInput(plan, targetLayoutId));
            return true;
        }

        SelectionConversionResult ISystemInputPlatform.ConvertSelection(ForegroundContext context,
            string targetLayoutId, Func<string, string?> convert, Func<bool> canApply)
        {
            SelectionReads++;
            OnSelectionRead?.Invoke();
            if (SelectionUncertain)
                return SelectionConversionResult.SelectionUncertain;
            if (SelectedText is not { } selected)
                return SelectionConversionResult.NoSelection;
            if (RejectSelectionReplacement || convert(selected) is not { } replacement || !canApply())
                return SelectionConversionResult.NotConverted;
            SelectedText = replacement;
            SelectionTarget = targetLayoutId;
            return SelectionConversionResult.Converted;
        }

        public bool TrySwitchLayout(string targetLayoutId)
        {
            LayoutSwitchRequests.Add(targetLayoutId);
            return SwitchResult;
        }
    }

    private readonly record struct AppliedInput(SystemInputPlan Plan, string? Target);

    private sealed class FakeLayoutPlatform : IWindowsLayoutPlatform
    {
        public IReadOnlyList<KeyboardLayoutSnapshot>? Installed { get; set; } = [];

        public int InstalledReads { get; private set; }

        public IReadOnlyList<KeyboardLayoutSnapshot>? GetInstalledLayouts()
        {
            InstalledReads++;
            return Installed;
        }

        public nint GetCurrentLayout() => 0;

        public bool TryActivateLayout(nint handle) =>
            throw new NotSupportedException("Not used by coordinator tests.");
    }

    private sealed class ManualClock : TimeProvider
    {
        private long ticks;

        public void Advance(TimeSpan amount) => ticks += amount.Ticks;

        public override long GetTimestamp() => ticks;

        // Одна единица временной метки равна одному такту 100 нс, поэтому необработанная разница —
        // это прошедший TimeSpan без зависимости от Stopwatch.Frequency.
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private sealed class DictionaryFixture : IWordDictionary
    {
        public bool Contains(Language language, string word) =>
            language == Language.Russian && word is "привет" or "мир" or "можно" or "где" or "слить" or "удалить" or "форуме" ||
            language == Language.English && word is
                "hello" or "wind" or "windows" or "plan" or "main" or "f" or "ns" or "vps" or "vdoe" or "seem" or "seems";

        public bool HasPrefix(Language language, string prefix) =>
            language == Language.Russian && "привет".StartsWith(prefix, StringComparison.Ordinal);

        public IReadOnlySet<string> GetPossibleBigrams(Language language) => ImmutableHashSet<string>.Empty;

        public IReadOnlySet<string> GetPlausibleBigrams(Language language) => language == Language.English
            ? ImmutableHashSet.Create("no", "ov", "ve", "el", "he", "ll", "lo")
            : ImmutableHashSet<string>.Empty;
    }
}
