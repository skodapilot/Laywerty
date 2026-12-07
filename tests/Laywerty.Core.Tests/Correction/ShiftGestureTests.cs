using Laywerty.Core.Correction;
using static Laywerty.Core.Correction.ShiftGestureAction;
using static Laywerty.Core.Correction.ShiftGestureEventKind;

namespace Laywerty.Core.Tests.Correction;

public class ShiftGestureTests
{
    private static readonly ShiftGestureOptions Defaults = new();
    private static readonly ShiftGestureContext Editable =
        new(new EditContext("field", 1, true, false), CanSwitchLayout: true);

    private sealed class Replay
    {
        public GameModePolicy Game { get; } = new();
        public ShiftGestureState State { get; }
        public ShiftGestureOptions Options { get; set; } = Defaults;
        public ShiftGestureContext Context { get; set; } = Editable;

        public Replay() => State = new(Game);

        public ShiftGestureAction[] Send(ShiftGestureEventKind kind, int ms, bool modifier = false) =>
            State.Process(new(kind, modifier), TimeSpan.FromMilliseconds(ms), Options, Context).ToArray();

        public ShiftGestureAction[] Tap(int down, int up)
        {
            Assert.Empty(Send(LeftShiftDown, down));
            return Send(LeftShiftUp, up);
        }

        public ShiftGestureAction[] Expire(int ms) =>
            State.AdvanceTime(TimeSpan.FromMilliseconds(ms), Options, Context).ToArray();

        public ShiftGestureAction[] DoubleTap(int start)
        {
            Assert.Empty(Tap(start, start + 50));
            return Tap(start + 100, start + 150);
        }
    }

    [Theory]
    [InlineData(399, SwitchLayout)]
    [InlineData(400, None)]
    [InlineData(401, None)]
    public void BareTapHoldMustBeStrictlyLessThanFourHundredMilliseconds(int duration, ShiftGestureAction expected)
    {
        var replay = new Replay { Options = Defaults with { DoubleShiftEnabled = false } };
        var actions = replay.Tap(0, duration);
        if (expected == None)
            Assert.Empty(actions);
        else
            Assert.Equal(new[] { expected }, actions);
    }

    [Theory]
    [InlineData(599)]
    [InlineData(600)]
    public void SecondReleaseWithinSixHundredMillisecondsResolvesDoubleEvenWithoutSingle(int gap)
    {
        var replay = new Replay { Options = Defaults with { SingleShiftEnabled = false } };
        Assert.Empty(replay.Tap(0, 50));
        Assert.Equal(TimeSpan.FromMilliseconds(650), replay.State.PendingTapDeadline);
        Assert.Empty(replay.Send(RightShiftDown, gap));

        Assert.Equal(new[] { ConvertText }, replay.Send(RightShiftUp, 50 + gap));
        Assert.Null(replay.State.PendingTapDeadline);
        Assert.Empty(replay.Expire(1000));
    }

    [Fact]
    public void FirstTapExpiresExactlyOnceAtDeadline()
    {
        var replay = new Replay();
        Assert.Empty(replay.Tap(0, 50));
        Assert.Empty(replay.Expire(649));

        Assert.Equal(new[] { SwitchLayout }, replay.Expire(650));
        Assert.Null(replay.State.PendingTapDeadline);
        Assert.Empty(replay.Expire(651));
    }

    [Fact]
    public void LateSecondTapCannotResolveExpiredFirstTap()
    {
        var replay = new Replay();
        Assert.Empty(replay.Tap(0, 50));
        Assert.Empty(replay.Send(LeftShiftDown, 600));

        Assert.Equal(new[] { SwitchLayout }, replay.Send(LeftShiftUp, 651));
        Assert.Equal(TimeSpan.FromMilliseconds(1251), replay.State.PendingTapDeadline);
        Assert.Empty(replay.Expire(1100)); // Старый таймер не может потреблять новый ожидающий нажатия.
        Assert.Equal(new[] { SwitchLayout }, replay.Expire(1251));
    }

    [Fact]
    public void SingleDisabledDiscardsExpiredFirstTap()
    {
        var replay = new Replay { Options = Defaults with { SingleShiftEnabled = false } };
        Assert.Empty(replay.Tap(0, 50));
        Assert.Empty(replay.Expire(650));
        Assert.Null(replay.State.PendingTapDeadline);
    }

    [Fact]
    public void PendingTapUsesLiveSinglePreferenceWhenItExpires()
    {
        var replay = new Replay();
        Assert.Empty(replay.Tap(0, 50));
        replay.Options = Defaults with { SingleShiftEnabled = false };
        Assert.Empty(replay.Expire(650));
        Assert.Null(replay.State.PendingTapDeadline);
    }

    [Fact]
    public void DisablingDoubleShiftBetweenTapsConsumesPendingTapWithoutDoubleAction()
    {
        var replay = new Replay();
        Assert.Empty(replay.Tap(0, 50));
        replay.Options = Defaults with { DoubleShiftEnabled = false };

        Assert.Equal(new[] { SwitchLayout }, replay.Tap(100, 150));
        Assert.Null(replay.State.PendingTapDeadline);
        Assert.Empty(replay.Expire(650));
    }

    [Fact]
    public void TypingBetweenTapsCancelsPendingTap()
    {
        var replay = new Replay();
        Assert.Empty(replay.Tap(0, 50));
        Assert.Empty(replay.Send(KeyPressed, 100));
        Assert.Null(replay.State.PendingTapDeadline);
        Assert.Empty(replay.Tap(150, 200));

        Assert.Empty(replay.Expire(650));
        Assert.Equal(new[] { SwitchLayout }, replay.Expire(800));
    }

    [Theory]
    [InlineData(KeyPressed)]
    [InlineData(OtherModifier)]
    [InlineData(SuppressBareTap)]
    public void TypingModifierOrExplicitBareTapSuppressionDuringHoldDisqualifiesRelease(ShiftGestureEventKind cancellation)
    {
        var replay = new Replay();
        Assert.Empty(replay.Send(LeftShiftDown, 0));
        Assert.Empty(replay.Send(cancellation, 20));
        Assert.Empty(replay.Send(LeftShiftUp, 50));
        Assert.Empty(replay.Expire(650));
        Assert.Empty(replay.Tap(700, 750));

        Assert.Equal(new[] { SwitchLayout }, replay.Expire(1350));
    }

    [Fact]
    public void PreheldModifierDisqualifiesFreshShiftWithoutPoisoningNextTap()
    {
        var replay = new Replay();
        Assert.Empty(replay.Send(LeftShiftDown, 0, modifier: true));
        Assert.Empty(replay.Send(LeftShiftUp, 50));
        Assert.Empty(replay.Expire(650));
        Assert.Empty(replay.Send(OtherModifier, 700)); // Клавиша Shift не удерживается.
        Assert.Empty(replay.Tap(750, 800));

        Assert.Equal(new[] { SwitchLayout }, replay.Expire(1400));
    }

    [Fact]
    public void ModifierBetweenTapsWithoutShiftHeldDoesNotDisqualifyNextBareTap()
    {
        var replay = new Replay();
        Assert.Empty(replay.Tap(0, 50));
        Assert.Empty(replay.Send(OtherModifier, 100));

        Assert.Equal(new[] { ConvertText }, replay.Tap(150, 200));
    }

    [Fact]
    public void DuplicateDownAndUnmatchedOrStaleReleaseCannotCreateTap()
    {
        var replay = new Replay { Options = Defaults with { DoubleShiftEnabled = false } };
        Assert.Empty(replay.Send(LeftShiftUp, 0));
        Assert.Empty(replay.Send(LeftShiftDown, 10));
        Assert.Empty(replay.Send(LeftShiftDown, 350));
        Assert.Empty(replay.Send(LeftShiftUp, 410)); // Исходное удержание составляло 400 мс.
        Assert.Empty(replay.Send(LeftShiftUp, 411));
        Assert.Empty(replay.Send(RightShiftDown, 500));
        Assert.Empty(replay.Send(RightShiftUp, 499)); // Вне порядка.

        Assert.Equal(new[] { SwitchLayout }, replay.Send(RightShiftUp, 550));
        Assert.Empty(replay.Send(RightShiftUp, 551));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TwoShiftChordTogglesOnceOnlyAfterBothReleases(bool rightFirst, bool rightReleasedFirst)
    {
        var replay = new Replay();
        Assert.Empty(replay.Send(rightFirst ? RightShiftDown : LeftShiftDown, 0));
        Assert.Empty(replay.Send(rightFirst ? LeftShiftDown : RightShiftDown, 500));
        Assert.Empty(replay.Send(rightReleasedFirst ? RightShiftUp : LeftShiftUp, 550));

        Assert.Equal(new[] { ToggleAutoSwitch }, replay.Send(rightReleasedFirst ? LeftShiftUp : RightShiftUp, 600));
        Assert.Empty(replay.Send(LeftShiftUp, 610));
        Assert.Empty(replay.Send(RightShiftUp, 620));
        Assert.Empty(replay.Expire(2000));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void TypingAtAnyPointBeforeChordCompletionCancelsChord(int insertion)
    {
        var replay = new Replay();
        var events = new[] { LeftShiftDown, RightShiftDown, RightShiftUp, LeftShiftUp };
        for (int i = 0; i < events.Length; i++)
        {
            if (i == insertion)
                Assert.Empty(replay.Send(KeyPressed, i * 50 - 1));
            Assert.Empty(replay.Send(events[i], i * 50));
        }

        Assert.Empty(replay.Expire(800));
        Assert.Empty(replay.Send(LeftShiftDown, 900));
        Assert.Empty(replay.Send(RightShiftDown, 950));
        Assert.Empty(replay.Send(RightShiftUp, 1000));
        Assert.Equal(new[] { ToggleAutoSwitch }, replay.Send(LeftShiftUp, 1050));
    }

    [Fact]
    public void ModifierEventDuringChordCancelsToggle()
    {
        var replay = new Replay();
        Assert.Empty(replay.Send(LeftShiftDown, 0));
        Assert.Empty(replay.Send(RightShiftDown, 50));
        Assert.Empty(replay.Send(OtherModifier, 100));
        Assert.Empty(replay.Send(RightShiftUp, 150));
        Assert.Empty(replay.Send(LeftShiftUp, 200));
        Assert.Empty(replay.Expire(1000));
    }

    [Fact]
    public void PreheldModifierOrModifierOnReleaseDisqualifiesChord()
    {
        var replay = new Replay();
        Assert.Empty(replay.Send(LeftShiftDown, 0, modifier: true));
        Assert.Empty(replay.Send(RightShiftDown, 50));
        Assert.Empty(replay.Send(RightShiftUp, 100));
        Assert.Empty(replay.Send(LeftShiftUp, 150));
        Assert.Empty(replay.Send(LeftShiftDown, 200));
        Assert.Empty(replay.Send(RightShiftDown, 250));
        Assert.Empty(replay.Send(LeftShiftUp, 300));
        Assert.Empty(replay.Send(RightShiftUp, 350, modifier: true));
        Assert.Empty(replay.Expire(1000));
    }

    [Fact]
    public void NarrowBareTapSuppressionDoesNotCancelChord()
    {
        var replay = new Replay();
        Assert.Empty(replay.Send(LeftShiftDown, 0));
        Assert.Empty(replay.Send(SuppressBareTap, 30));
        Assert.Empty(replay.Send(RightShiftDown, 50));
        Assert.Empty(replay.Send(RightShiftUp, 100));

        Assert.Equal(new[] { ToggleAutoSwitch }, replay.Send(LeftShiftUp, 150));
    }

    [Fact]
    public void StaleFirstShiftAndRejectedChordCannotGenerateGhostTaps()
    {
        var replay = new Replay();
        Assert.Empty(replay.Send(LeftShiftDown, 0));
        Assert.Empty(replay.Send(RightShiftDown, 501));
        Assert.Empty(replay.Send(RightShiftUp, 550));
        Assert.Empty(replay.Send(LeftShiftUp, 600));
        Assert.Empty(replay.Expire(1300));

        Assert.Equal(new[] { ConvertText }, replay.DoubleTap(1400));
    }

    [Fact]
    public void ChordCancelsOlderPendingSingleTap()
    {
        var replay = new Replay();
        Assert.Empty(replay.Tap(0, 50));
        Assert.Empty(replay.Send(LeftShiftDown, 100));
        Assert.Empty(replay.Send(RightShiftDown, 150));
        Assert.Null(replay.State.PendingTapDeadline);
        Assert.Empty(replay.Send(RightShiftUp, 200));
        Assert.Equal(new[] { ToggleAutoSwitch }, replay.Send(LeftShiftUp, 250));
        Assert.Empty(replay.Expire(650));
    }

    [Fact]
    public void RepressBeforeBothChordReleasesCannotGenerateAnotherGesture()
    {
        var replay = new Replay();
        Assert.Empty(replay.Send(LeftShiftDown, 0));
        Assert.Empty(replay.Send(RightShiftDown, 50));
        Assert.Empty(replay.Send(RightShiftUp, 100));
        Assert.Empty(replay.Send(RightShiftDown, 150));
        Assert.Empty(replay.Send(LeftShiftUp, 200));
        Assert.Empty(replay.Send(RightShiftUp, 250));
        Assert.Empty(replay.Expire(850));

        Assert.Equal(new[] { ConvertText }, replay.DoubleTap(900));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SplitShiftDisableBeforeSecondPressOrBeforeReleasePreventsToggle(bool disableAfterSecondPress)
    {
        var replay = new Replay();
        Assert.Empty(replay.Send(LeftShiftDown, 0));
        if (!disableAfterSecondPress)
            replay.Options = Defaults with { SplitShiftEnabled = false };
        Assert.Empty(replay.Send(RightShiftDown, 50));
        replay.Options = Defaults with { SplitShiftEnabled = false };
        Assert.Empty(replay.Send(RightShiftUp, 100));
        Assert.Empty(replay.Send(LeftShiftUp, 150));
        Assert.Empty(replay.Expire(800));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ProfileAndGameBlockSingleShiftAndChord(bool profileBlocked, bool gameActive)
    {
        var replay = new Replay
        {
            Context = Editable with { ProfileBlocksHotkeys = profileBlocked },
            Options = Defaults with { DoubleShiftEnabled = false }
        };
        replay.Game.Activate("app", gameActive, false, TimeSpan.Zero);
        Assert.Empty(replay.Tap(0, 50));
        Assert.Empty(replay.Send(LeftShiftDown, 200));
        Assert.Empty(replay.Send(RightShiftDown, 250));
        Assert.Empty(replay.Send(RightShiftUp, 300));
        Assert.Empty(replay.Send(LeftShiftUp, 350));
        Assert.Empty(replay.Expire(1000));
    }

    [Fact]
    public void BlockersAreRecheckedAtPendingTapExpiryAndChordRelease()
    {
        var replay = new Replay();
        Assert.Empty(replay.Tap(0, 50));
        replay.Context = Editable with { ProfileBlocksHotkeys = true };
        Assert.Empty(replay.Expire(650));
        replay.Context = Editable;
        Assert.Empty(replay.Send(LeftShiftDown, 700));
        Assert.Empty(replay.Send(RightShiftDown, 750));
        replay.Game.Activate("game", true, false, TimeSpan.FromMilliseconds(760));
        Assert.Empty(replay.Send(RightShiftUp, 800));
        Assert.Empty(replay.Send(LeftShiftUp, 850));
    }

    [Fact]
    public void ChordBlockedWhenSecondShiftPressedDoesNotBecomeEligibleBeforeRelease()
    {
        var replay = new Replay { Context = Editable with { ProfileBlocksHotkeys = true } };
        Assert.Empty(replay.Send(LeftShiftDown, 0));
        Assert.Empty(replay.Send(RightShiftDown, 50));
        replay.Context = Editable;
        Assert.Empty(replay.Send(RightShiftUp, 100));
        Assert.Empty(replay.Send(LeftShiftUp, 150));
        Assert.Empty(replay.Expire(1000));
    }

    [Fact]
    public void DoubleShiftProfileBlockDoesNotArmGameReleaseHatch()
    {
        var replay = new Replay { Context = Editable with { ProfileBlocksHotkeys = true } };
        replay.Game.Activate("game", true, false, TimeSpan.Zero);
        Assert.Empty(replay.DoubleTap(0));
        replay.Context = Editable;

        Assert.Equal(new[] { DoubleShiftBlockedByGame }, replay.DoubleTap(1000));
        Assert.True(replay.Game.IsActiveForFrontmost(TimeSpan.FromSeconds(2)));
        Assert.Equal(new[] { ConvertText }, replay.DoubleTap(3000));
        Assert.False(replay.Game.IsActiveForFrontmost(TimeSpan.FromSeconds(4)));
    }

    [Fact]
    public void GameReleaseWorksWithoutEditableContextButCannotAuthorizeAnEdit()
    {
        var replay = new Replay { Context = new(null, CanSwitchLayout: false) };
        replay.Game.Activate("game", true, false, TimeSpan.Zero);

        Assert.Equal(new[] { DoubleShiftBlockedByGame }, replay.DoubleTap(0));
        Assert.Empty(replay.DoubleTap(1000));
        Assert.False(replay.Game.IsActiveForFrontmost(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void DisabledGameModeDoesNotBlockManualActionsOrChangeTrackedVerdict()
    {
        var replay = new Replay();
        replay.Game.Activate("game", true, false, TimeSpan.Zero);
        replay.Game.IsEnabled = false;
        Assert.Equal(new[] { ConvertText }, replay.DoubleTap(0));
        replay.Game.IsEnabled = true;

        Assert.Equal(new[] { DoubleShiftBlockedByGame }, replay.DoubleTap(1000));
    }

    [Fact]
    public void PausedCorrectionBlocksLayoutAndManualConversionButNotToggle()
    {
        var replay = new Replay
        {
            Context = Editable with { IsCorrectionPaused = true }
        };
        Assert.Empty(replay.Tap(0, 50));
        Assert.Empty(replay.Expire(650));
        Assert.Empty(replay.DoubleTap(800));
        Assert.Empty(replay.Send(LeftShiftDown, 1000));
        Assert.Empty(replay.Send(RightShiftDown, 1050));
        Assert.Empty(replay.Send(LeftShiftUp, 1100));
        Assert.Equal(new[] { ToggleAutoSwitch }, replay.Send(RightShiftUp, 1150));
    }

    [Theory]
    [InlineData(false, false, "field")]
    [InlineData(true, true, "field")]
    [InlineData(true, false, "")]
    public void ManualConversionRequiresKnownEditableUnprotectedContext(bool editable, bool protectedInput, string identity)
    {
        var replay = new Replay
        {
            Context = new(new EditContext(identity, 1, editable, protectedInput), CanSwitchLayout: true)
        };
        Assert.Empty(replay.DoubleTap(0));
        Assert.Null(replay.State.PendingTapDeadline);
        replay.Context = Editable;
        Assert.Equal(new[] { ConvertText }, replay.DoubleTap(1000));
    }

    [Fact]
    public void LayoutSwitchRequiresCallerConfirmedAvailability()
    {
        var replay = new Replay
        {
            Context = Editable with { CanSwitchLayout = false },
            Options = Defaults with { DoubleShiftEnabled = false }
        };
        Assert.Empty(replay.Tap(0, 50));
        replay.Context = Editable;
        Assert.Equal(new[] { SwitchLayout }, replay.Tap(200, 250));
    }

    [Fact]
    public void ExplicitResetDiscardsPendingTapAndIncompleteChord()
    {
        var replay = new Replay();
        Assert.Empty(replay.Tap(0, 50));
        replay.State.Reset();
        Assert.Empty(replay.Expire(650));
        Assert.Empty(replay.Send(LeftShiftDown, 700));
        Assert.Empty(replay.Send(RightShiftDown, 750));
        replay.State.Reset();
        Assert.Empty(replay.Send(RightShiftUp, 800));
        Assert.Empty(replay.Send(LeftShiftUp, 850));
        Assert.Empty(replay.Expire(1450));
        Assert.Equal(new[] { ConvertText }, replay.DoubleTap(1500));
    }
}
