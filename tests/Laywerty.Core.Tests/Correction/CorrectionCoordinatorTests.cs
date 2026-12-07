using Laywerty.Core.Correction;
using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Tests.Detection;
using System.Collections.Immutable;

namespace Laywerty.Core.Tests.Correction;

public class CorrectionCoordinatorTests
{
    private static readonly EditContext Initial = new("field", 1, true, false);
    private const Language En = Language.English;
    private const Language Ru = Language.Russian;

    private static CorrectionRequest Request(EditContext context) =>
        new(context, "ghbdtn?", "привет,", En, Ru)
        {
            OriginalLayoutId = "en-custom",
            TargetLayoutId = "ru-custom"
        };

    [Fact]
    public async Task CorrectionAndUndoRestoreLiteralTextAndExactLayouts()
    {
        var target = new MemoryTarget("before ghbdtn?", Initial);
        var coordinator = new CorrectionCoordinator(target);

        Assert.True(await coordinator.TryApplyAsync(Request(Initial), default));
        Assert.Equal("before привет,", target.Text);
        Assert.Equal("ru-custom", target.LayoutId);
        Assert.True(await coordinator.TryUndoAsync(default));
        Assert.Equal("before ghbdtn?", target.Text);
        Assert.Equal("en-custom", target.LayoutId);
        Assert.Equal(Ru, target.Requests[1].OriginalLanguage);
        Assert.Equal(En, target.Requests[1].TargetLanguage);
        Assert.Equal("ru-custom", target.Requests[1].OriginalLayoutId);
        Assert.False(await coordinator.TryUndoAsync(default));
        Assert.Equal(2, target.Requests.Count);
    }

    [Fact]
    public async Task ExplicitSelectionReplacesOnlySelectedSpanAndRestoresIt()
    {
        var target = new MemoryTarget("prefix ghbdtn? rfr ltkf& suffix", Initial)
        {
            SelectionStart = 7
        };
        var coordinator = new CorrectionCoordinator(target);
        var request = new CorrectionRequest(Initial, "ghbdtn? rfr ltkf&", "привет, как дела?", En, Ru);

        Assert.True(await coordinator.TryApplyAsync(request, default));
        Assert.Equal("prefix привет, как дела? suffix", target.Text);
        Assert.True(await coordinator.TryUndoAsync(default));
        Assert.Equal("prefix ghbdtn? rfr ltkf& suffix", target.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CurrentOrCompletedWordUsesReviewedDetectorResult(bool completed)
    {
        var buffer = new InputBuffer();
        var layout = new WordLayout(En, Ru, "en-custom", "ru-custom");
        const string original = "ghbdtn";
        const string alternative = "привет";
        for (int i = 0; i < original.Length; i++)
            buffer.Append(new(original[i].ToString(), alternative[i].ToString(), InputUnitKind.Letter),
                Initial with { Revision = i + 1 }, layout);

        var context = Initial with { Revision = 6 };
        var detector = new LanguageDetector(
            WordDictionary.Load(new StringReader("hello"), new StringReader("привет")));
        var detection = detector.Detect(buffer.CurrentWord!.CreateDetectionRequest(new DetectionContext()));
        Assert.True(detection.ShouldSwitch);
        CorrectionRequest request;
        if (completed)
        {
            context = context with { Revision = 7 };
            buffer.CompleteWord(context, new(WordBoundaryKind.Literal, "?", ","));
            request = buffer.LastCompletedWord!.CreateCorrection(detection)!;
        }
        else
        {
            request = buffer.CurrentWord!.CreateCorrection(detection)!;
        }

        var target = new MemoryTarget(completed ? "ghbdtn?" : "ghbdtn", context);
        var coordinator = new CorrectionCoordinator(target);
        Assert.True(await coordinator.TryApplyAsync(request, default));
        Assert.Equal(completed ? "привет," : "привет", target.Text);
        Assert.True(await coordinator.TryUndoAsync(default));
        Assert.Equal(completed ? "ghbdtn?" : "ghbdtn", target.Text);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task DeniedOriginalContextNeverDispatches(bool editable, bool protectedInput)
    {
        var denied = Initial with { IsEditable = editable, IsProtected = protectedInput };
        var target = new MemoryTarget("ghbdtn?", denied);
        var coordinator = new CorrectionCoordinator(target);

        Assert.False(await coordinator.TryApplyAsync(Request(denied), default));
        Assert.Empty(target.Requests);
        Assert.Equal("ghbdtn?", target.Text);
    }

    [Theory]
    [InlineData("another-field", 1)]
    [InlineData("field", 2)]
    public async Task FocusOrRevisionChangeBeforeDispatchRejectsStaleRequest(string identity, long revision)
    {
        var target = new MemoryTarget("ghbdtn?", Initial with { Identity = identity, Revision = revision });
        var coordinator = new CorrectionCoordinator(target);

        Assert.Null(await coordinator.TryApplyWithResultAsync(Request(Initial), default));
        Assert.Empty(target.Requests);
        Assert.Equal("ghbdtn?", target.Text);
    }

    [Fact]
    public async Task UnknownContextCannotDispatch()
    {
        var target = new MemoryTarget("ghbdtn?", null);
        var coordinator = new CorrectionCoordinator(target);

        Assert.False(await coordinator.TryApplyAsync(Request(Initial), default));
        Assert.Empty(target.Requests);
    }

    [Fact]
    public async Task EmptyContextIdentityCannotDispatchEvenWhenTargetReturnsSameContext()
    {
        var unknown = Initial with { Identity = "" };
        var target = new MemoryTarget("ghbdtn?", unknown);
        var coordinator = new CorrectionCoordinator(target);

        Assert.False(await coordinator.TryApplyAsync(Request(unknown), default));
        Assert.Empty(target.Requests);
    }

    [Theory]
    [InlineData("other", 1, false)]
    [InlineData("field", 2, false)]
    [InlineData("field", 2, true)]
    public async Task TargetGuardRejectsChangesBetweenCheckAndCommit(string identity, long revision, bool protectedInput)
    {
        var target = new MemoryTarget("ghbdtn?", Initial);
        target.BeforeReplace = _ =>
        {
            target.Context = new(identity, revision, true, protectedInput);
            return Task.CompletedTask;
        };
        var coordinator = new CorrectionCoordinator(target);

        Assert.False(await coordinator.TryApplyAsync(Request(Initial), default));
        Assert.False(await coordinator.TryUndoAsync(default));
        Assert.Equal("ghbdtn?", target.Text);
        Assert.Single(target.Requests);
    }

    [Theory]
    [InlineData(EditStatus.Unchanged)]
    [InlineData(EditStatus.ContextChanged)]
    [InlineData(EditStatus.Indeterminate)]
    public async Task FailureDoesNotArmUndo(EditStatus status)
    {
        var target = new MemoryTarget("ghbdtn?", Initial)
        {
            ForcedOutcome = new(status, Initial)
        };
        var coordinator = new CorrectionCoordinator(target);

        Assert.Null(await coordinator.TryApplyWithResultAsync(Request(Initial), default));
        Assert.Null(await coordinator.TryUndoWithResultAsync(default));
        Assert.Single(target.Requests);
        Assert.Equal("ghbdtn?", target.Text);
    }

    [Theory]
    [InlineData(null, 2, true, false)]
    [InlineData("other", 2, true, false)]
    [InlineData("field", 1, true, false)]
    [InlineData("field", 2, false, false)]
    [InlineData("field", 2, true, true)]
    public async Task AppliedWithoutValidPostContextDoesNotArmUndo(
        string? identity, long revision, bool editable, bool protectedInput)
    {
        EditContext? confirmed = identity is null ? null : new(identity, revision, editable, protectedInput);
        var target = new MemoryTarget("ghbdtn?", Initial)
        {
            ForcedOutcome = new(EditStatus.Applied, confirmed)
        };
        var coordinator = new CorrectionCoordinator(target);

        Assert.Null(await coordinator.TryApplyWithResultAsync(Request(Initial), default));
        Assert.False(await coordinator.TryUndoAsync(default));
        Assert.Single(target.Requests);
    }

    [Theory]
    [InlineData("other", 1, false)]
    [InlineData("field", 3, false)]
    [InlineData("field", 2, true)]
    public async Task ContextChangeAfterAppliedButBeforeConfirmationDoesNotArmUndo(
        string identity, long revision, bool protectedInput)
    {
        var target = new MemoryTarget("ghbdtn?", Initial);
        target.AfterReplace = () => target.Context = new(identity, revision, true, protectedInput);
        var coordinator = new CorrectionCoordinator(target);

        Assert.Null(await coordinator.TryApplyWithResultAsync(Request(Initial), default));
        Assert.False(await coordinator.TryUndoAsync(default));
        Assert.Single(target.Requests);
        Assert.Equal("привет,", target.Text);
    }

    [Fact]
    public async Task ExactOriginalMismatchCannotEditAnUnrelatedSpan()
    {
        var target = new MemoryTarget("other word", Initial);
        var coordinator = new CorrectionCoordinator(target);

        Assert.False(await coordinator.TryApplyAsync(Request(Initial), default));
        Assert.Equal("other word", target.Text);
        Assert.False(await coordinator.TryUndoAsync(default));
        Assert.Single(target.Requests);
    }

    [Fact]
    public async Task NewSuccessfulCorrectionReplacesPreviousUndo()
    {
        var target = new MemoryTarget("ghbdtn?", Initial);
        var coordinator = new CorrectionCoordinator(target);
        Assert.True(await coordinator.TryApplyAsync(Request(Initial), default));
        Assert.True(await coordinator.TryApplyAsync(new(target.Context!, "привет,", "hello.", Ru, En), default));

        Assert.True(await coordinator.TryUndoAsync(default));
        Assert.Equal("привет,", target.Text);
        Assert.False(await coordinator.TryUndoAsync(default));
        Assert.Equal(3, target.Requests.Count);
    }

    [Fact]
    public async Task ConfirmedManualConversionCanRearmTheLatestWordForAnotherExplicitConversion()
    {
        var buffer = new InputBuffer();
        var layout = new WordLayout(En, Ru, "en-custom", "ru-custom");
        buffer.Append(new("b", "и", InputUnitKind.Letter), Initial, layout);
        var before = Initial with { Revision = 2 };
        buffer.Append(new("a", "ф", InputUnitKind.Letter), before, layout);
        var target = new MemoryTarget("ba", before);
        var coordinator = new CorrectionCoordinator(target);
        var detector = DetectionFixtures.WithWords();
        var context = new DetectionContext();

        var request = buffer.CurrentWord!.CreateManualCorrection(detector, context)!;
        var result = await coordinator.TryApplyWithResultAsync(request, default);
        Assert.NotNull(result);
        Assert.Equal(request, result.Request);
        Assert.Equal(before with { Revision = 3 }, result.ConfirmedContext);
        var landed = new WordSnapshot(result.ConfirmedContext, new(Ru, En, "ru-custom", "en-custom"),
            ImmutableArray.Create(new BufferedUnit("и", "b", InputUnitKind.Letter),
                new BufferedUnit("ф", "a", InputUnitKind.Letter)));
        Assert.True(buffer.RearmCompletedWord(new(landed, null, null)));
        Assert.Null(buffer.CurrentWord);
        Assert.True(await coordinator.TryApplyAsync(buffer.LastCompletedWord!.CreateManualCorrection(detector, context)!, default));
        Assert.Equal("ba", target.Text);
        Assert.Equal("en-custom", target.LayoutId);
    }

    [Fact]
    public async Task ApplyAndUndoResultsContainTheirExactRequestsAndConfirmedPostContexts()
    {
        var target = new MemoryTarget("ghbdtn?", Initial);
        var coordinator = new CorrectionCoordinator(target);
        var request = Request(Initial);

        var applied = await coordinator.TryApplyWithResultAsync(request, default);
        Assert.NotNull(applied);
        Assert.Equal(request, applied.Request);
        Assert.Equal(Initial with { Revision = 2 }, applied.ConfirmedContext);

        var undone = await coordinator.TryUndoWithResultAsync(default);
        Assert.NotNull(undone);
        Assert.Equal(new CorrectionRequest(Initial with { Revision = 2 }, "привет,", "ghbdtn?", Ru, En)
        {
            OriginalLayoutId = "ru-custom",
            TargetLayoutId = "en-custom"
        }, undone.Request);
        Assert.Equal(Initial with { Revision = 3 }, undone.ConfirmedContext);
        Assert.Equal(Initial with { Revision = 2 }, applied.ConfirmedContext);
        Assert.Equal("ghbdtn?", target.Text);
        Assert.Null(await coordinator.TryUndoWithResultAsync(default));
    }

    [Theory]
    [InlineData("other", 2, true, false)]
    [InlineData("field", 3, true, false)]
    [InlineData("field", 2, true, true)]
    [InlineData("field", 2, false, false)]
    public async Task StaleOrProtectedUndoIsDiscardedEvenIfOldContextReturns(
        string identity, long revision, bool editable, bool protectedInput)
    {
        var target = new MemoryTarget("ghbdtn?", Initial);
        var coordinator = new CorrectionCoordinator(target);
        Assert.True(await coordinator.TryApplyAsync(Request(Initial), default));
        var post = target.Context;
        target.Context = new(identity, revision, editable, protectedInput);

        Assert.Null(await coordinator.TryUndoWithResultAsync(default));
        target.Context = post;
        Assert.False(await coordinator.TryUndoAsync(default));
        Assert.Single(target.Requests);
    }

    [Theory]
    [InlineData(EditStatus.Unchanged, true, true)]
    [InlineData(EditStatus.Unchanged, false, false)]
    [InlineData(EditStatus.Indeterminate, true, false)]
    [InlineData(EditStatus.ContextChanged, true, false)]
    public async Task FailedUndoPreservesRecordOnlyForConfirmedUnchanged(
        EditStatus status, bool confirmed, bool retryAllowed)
    {
        var target = new MemoryTarget("ghbdtn?", Initial);
        var coordinator = new CorrectionCoordinator(target);
        Assert.True(await coordinator.TryApplyAsync(Request(Initial), default));
        target.ForcedOutcome = new(status, confirmed ? target.Context : null);

        Assert.Null(await coordinator.TryUndoWithResultAsync(default));
        target.ForcedOutcome = null;
        Assert.Equal(retryAllowed, await coordinator.TryUndoAsync(default));
        Assert.Equal(retryAllowed ? "ghbdtn?" : "привет,", target.Text);
    }

    [Theory]
    [InlineData(EditStatus.Unchanged, true)]
    [InlineData(EditStatus.ContextChanged, false)]
    [InlineData(EditStatus.Indeterminate, false)]
    public async Task FailedNewCorrectionKeepsOnlyConfirmedUnchangedPriorUndo(EditStatus status, bool retained)
    {
        var target = new MemoryTarget("ghbdtn?", Initial);
        var coordinator = new CorrectionCoordinator(target);
        Assert.True(await coordinator.TryApplyAsync(Request(Initial), default));
        var context = target.Context!;
        target.ForcedOutcome = new(status, context);

        Assert.Null(await coordinator.TryApplyWithResultAsync(new(context, "привет,", "hello", Ru, En), default));
        target.ForcedOutcome = null;
        Assert.Equal(retained, await coordinator.TryUndoAsync(default));
        Assert.Equal(retained ? "ghbdtn?" : "привет,", target.Text);
    }

    [Fact]
    public async Task UnchangedOutcomeWithChangedLiveContextCannotPreserveUndo()
    {
        var target = new MemoryTarget("ghbdtn?", Initial);
        var coordinator = new CorrectionCoordinator(target);
        Assert.True(await coordinator.TryApplyAsync(Request(Initial), default));
        var post = target.Context!;
        target.ForcedOutcome = new(EditStatus.Unchanged, post);
        target.AfterReplace = () => target.Context = post with { Revision = 3 };

        Assert.False(await coordinator.TryUndoAsync(default));
        target.Context = post;
        target.ForcedOutcome = null;
        target.AfterReplace = null;
        Assert.False(await coordinator.TryUndoAsync(default));
        Assert.Equal(2, target.Requests.Count);
    }

    [Fact]
    public async Task ConcurrentRequestsAreSerializedAndStaleSecondRequestClearsUndo()
    {
        var target = new MemoryTarget("ghbdtn?", Initial);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        target.BeforeReplace = async _ =>
        {
            entered.TrySetResult();
            await release.Task;
        };
        var coordinator = new CorrectionCoordinator(target);
        var first = coordinator.TryApplyWithResultAsync(Request(Initial), default).AsTask();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = coordinator.TryApplyWithResultAsync(Request(Initial), default).AsTask();
        try
        {
            Assert.False(second.IsCompleted);
            Assert.Single(target.Requests);
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.Null(await second);
        var result = await first;
        Assert.NotNull(result);
        Assert.Equal(Initial with { Revision = 2 }, result.ConfirmedContext);
        Assert.False(await coordinator.TryUndoAsync(default));
        Assert.Single(target.Requests);
        Assert.Equal("привет,", target.Text);
    }

    [Fact]
    public async Task ConcurrentSuccessfulOperationsReturnTheirOwnConfirmedRevisions()
    {
        var target = new MemoryTarget("ghbdtn?", Initial);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        target.BeforeReplace = async _ =>
        {
            entered.TrySetResult();
            await release.Task;
        };
        var coordinator = new CorrectionCoordinator(target);
        var first = coordinator.TryApplyWithResultAsync(Request(Initial), default).AsTask();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var secondRequest = new CorrectionRequest(Initial with { Revision = 2 }, "привет,", "hello.", Ru, En);
        var second = coordinator.TryApplyWithResultAsync(secondRequest, default).AsTask();
        try
        {
            Assert.False(second.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }

        var secondResult = await second;
        var firstResult = await first;
        Assert.NotNull(firstResult);
        Assert.NotNull(secondResult);
        Assert.Equal(Initial with { Revision = 2 }, firstResult.ConfirmedContext);
        Assert.Equal(Initial with { Revision = 3 }, secondResult.ConfirmedContext);
        Assert.Equal(secondRequest, secondResult.Request);
        Assert.Equal("hello.", target.Text);
    }

    [Fact]
    public async Task CancellationAfterDispatchCannotArmUndoEvenIfTargetReportsApplied()
    {
        using var cancellation = new CancellationTokenSource();
        var target = new MemoryTarget("ghbdtn?", Initial);
        target.AfterReplace = cancellation.Cancel;
        var coordinator = new CorrectionCoordinator(target);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => coordinator.TryApplyWithResultAsync(Request(Initial), cancellation.Token).AsTask());
        Assert.Equal("привет,", target.Text);
        Assert.False(await coordinator.TryUndoAsync(default));
        Assert.Single(target.Requests);
    }

    [Fact]
    public async Task CancellationWhileWaitingDoesNotDispatchOrCorruptConfirmedCorrection()
    {
        using var cancellation = new CancellationTokenSource();
        var target = new MemoryTarget("ghbdtn?", Initial);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        target.BeforeReplace = async _ =>
        {
            entered.TrySetResult();
            await release.Task;
        };
        var coordinator = new CorrectionCoordinator(target);
        var first = coordinator.TryApplyAsync(Request(Initial), default).AsTask();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var waiting = coordinator.TryUndoWithResultAsync(cancellation.Token).AsTask();
        try
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.True(await first);
        target.BeforeReplace = null;
        Assert.True(await coordinator.TryUndoAsync(default));
        Assert.Equal("ghbdtn?", target.Text);
        Assert.Equal(2, target.Requests.Count);
    }

    [Fact]
    public async Task CancellationInUndoDiscardsRecord()
    {
        using var cancellation = new CancellationTokenSource();
        var target = new MemoryTarget("ghbdtn?", Initial);
        var coordinator = new CorrectionCoordinator(target);
        Assert.True(await coordinator.TryApplyAsync(Request(Initial), default));
        target.BeforeReplace = token =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => coordinator.TryUndoWithResultAsync(cancellation.Token).AsTask());
        Assert.False(await coordinator.TryUndoAsync(default));
        Assert.Equal("привет,", target.Text);
        Assert.Equal(2, target.Requests.Count);
    }

    [Fact]
    public async Task VerifiedPlainSpaceExtendsUndoWithExactLiteralPunctuation()
    {
        var target = new MemoryTarget("ghbdtn?", Initial);
        var coordinator = new CorrectionCoordinator(target);
        Assert.True(await coordinator.TryApplyAsync(Request(Initial), default));
        var before = target.Context!;
        target.Text += " ";
        var after = before with { Revision = before.Revision + 1 };
        target.Context = after;

        Assert.True(await coordinator.TryExtendUndoAcrossSpaceAsync(before, after, " ", default));
        Assert.True(await coordinator.TryUndoAsync(default));
        Assert.Equal("ghbdtn? ", target.Text);
        Assert.Equal("en-custom", target.LayoutId);
    }

    [Fact]
    public async Task UnconfirmedSpaceExtensionDiscardsUndo()
    {
        var target = new MemoryTarget("ghbdtn?", Initial);
        var coordinator = new CorrectionCoordinator(target);
        Assert.True(await coordinator.TryApplyAsync(Request(Initial), default));
        var before = target.Context!;
        var after = before with { Revision = before.Revision + 1 };

        Assert.False(await coordinator.TryExtendUndoAcrossSpaceAsync(before, after, " ", default));
        Assert.False(await coordinator.TryUndoAsync(default));
        Assert.Single(target.Requests);
    }

    [Fact]
    public async Task SecondSpaceInvalidatesUndo()
    {
        var target = new MemoryTarget("ghbdtn?", Initial);
        var coordinator = new CorrectionCoordinator(target);
        Assert.True(await coordinator.TryApplyAsync(Request(Initial), default));
        var before = target.Context!;
        var after = before with { Revision = before.Revision + 1 };
        target.Context = after;
        target.Text += " ";
        Assert.True(await coordinator.TryExtendUndoAcrossSpaceAsync(before, after, " ", default));
        target.Context = after with { Revision = after.Revision + 1 };
        target.Text += " ";

        Assert.False(await coordinator.TryExtendUndoAcrossSpaceAsync(after, target.Context, " ", default));
        Assert.False(await coordinator.TryUndoAsync(default));
        Assert.Equal("привет,  ", target.Text);
    }

    [Fact]
    public async Task ProtectedResetDiscardsUndoEvenWithoutAnotherEdit()
    {
        var target = new MemoryTarget("ghbdtn?", Initial);
        var coordinator = new CorrectionCoordinator(target);
        Assert.True(await coordinator.TryApplyAsync(Request(Initial), default));

        await coordinator.ResetAsync(ContextResetReason.SecureInput);

        Assert.False(await coordinator.TryUndoAsync(default));
        Assert.Single(target.Requests);
    }

    [Fact]
    public async Task ProtectedResetClearsCompletedWordUndoAndDetectorContextTogether()
    {
        var target = new MemoryTarget("ghbdtn?", Initial);
        var coordinator = new CorrectionCoordinator(target);
        var result = await coordinator.TryApplyWithResultAsync(Request(Initial), default);
        Assert.NotNull(result);
        var buffer = new InputBuffer();
        buffer.Append(new("привет,", "ghbdtn?", InputUnitKind.Letter), result.ConfirmedContext, new(Ru, En));
        buffer.CompleteWord(result.ConfirmedContext, null);
        Assert.NotNull(buffer.LastCompletedWord);
        var detection = new DetectionContext();
        detection.RecordLandedWord(Ru, true, replacingLast: false);

        await ContextResetPolicy.ApplyAsync(ContextResetReason.SecureInput, buffer, detection,
            new InstantCorrectionGate(), coordinator);

        Assert.Null(buffer.LastCompletedWord);
        Assert.Null(buffer.CurrentWord);
        Assert.Empty(detection.ContextSlots);
        Assert.False(await coordinator.TryUndoAsync(default));
        Assert.Single(target.Requests);
    }

    [Fact]
    public async Task ProtectedResetWhileCorrectionIsInFlightCannotLeaveUndoArmed()
    {
        var target = new MemoryTarget("ghbdtn?", Initial);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        target.BeforeReplace = async _ =>
        {
            entered.TrySetResult();
            await release.Task;
        };
        var coordinator = new CorrectionCoordinator(target);
        var applying = coordinator.TryApplyAsync(Request(Initial), default).AsTask();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var resetting = coordinator.ResetAsync(ContextResetReason.SecureInput).AsTask();
        try
        {
            Assert.False(resetting.IsCompleted);
            target.Context = Initial with { IsProtected = true, Revision = 2 };
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.False(await applying);
        await resetting;
        Assert.False(await coordinator.TryUndoAsync(default));
        Assert.Equal("ghbdtn?", target.Text);
        Assert.Single(target.Requests);
    }

    private sealed class MemoryTarget(string text, EditContext? context) : IEditTarget
    {
        public string Text { get; set; } = text;
        public EditContext? Context { get; set; } = context;
        public int? SelectionStart { get; init; }
        public string? LayoutId { get; private set; }
        public List<CorrectionRequest> Requests { get; } = [];
        public Func<CancellationToken, Task>? BeforeReplace { get; set; }
        public Action? AfterReplace { get; set; }
        public EditOutcome? ForcedOutcome { get; set; }

        public ValueTask<EditContext?> GetContextAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Context);
        }

        public async ValueTask<EditOutcome> TryReplaceAsync(CorrectionRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (BeforeReplace is not null)
                await BeforeReplace(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (Context != request.Context || Context is not { IsEditable: true, IsProtected: false })
                return new(EditStatus.ContextChanged, Context);
            if (ForcedOutcome is not null)
            {
                AfterReplace?.Invoke();
                return ForcedOutcome;
            }

            int start = SelectionStart ?? Text.Length - request.Original.Length;
            if (start < 0 || start + request.Original.Length > Text.Length ||
                !Text.AsSpan(start, request.Original.Length).SequenceEqual(request.Original))
                return new(EditStatus.Unchanged, Context);

            Text = Text[..start] + request.Replacement + Text[(start + request.Original.Length)..];
            LayoutId = request.TargetLayoutId;
            var confirmed = Context with { Revision = Context.Revision + 1 };
            Context = confirmed;
            AfterReplace?.Invoke();
            return new(EditStatus.Applied, confirmed);
        }
    }
}
