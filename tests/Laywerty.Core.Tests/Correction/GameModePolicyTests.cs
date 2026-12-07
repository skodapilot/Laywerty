using Laywerty.Core.Correction;
using static Laywerty.Core.Correction.GameEvidence;

namespace Laywerty.Core.Tests.Correction;

public class GameModePolicyTests
{
    private const string App = "example.app";
    private const string Other = "example.other";
    private static TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);

    private static GameModePolicy Activate(bool declared = false, bool terminal = false)
    {
        var policy = new GameModePolicy();
        policy.Activate(App, declared, terminal, At(0));
        return policy;
    }

    [Fact]
    public void DeclarationAloneEntersGameImmediately()
    {
        var policy = Activate(declared: true);

        Assert.True(policy.IsActive(App, At(0)));
        Assert.True(policy.IsActiveForFrontmost(At(0)));
        Assert.Equal(new[] { App }, policy.RecognizedGames(At(0)));
    }

    [Theory]
    [InlineData(LongRun)]
    [InlineData(HeldKeys)]
    public void OneClassifiedClueEntersGame(GameEvidence evidence)
    {
        var policy = Activate();
        Assert.False(policy.IsActiveForFrontmost(At(0)));

        policy.NoteEvidence(evidence, At(1));

        Assert.True(policy.IsActive(App, At(1)));
    }

    [Fact]
    public void TerminalVetoAppliesToBehaviorButNotDeclaration()
    {
        var policy = Activate(terminal: true);
        policy.NoteEvidence(HeldKeys, At(1));
        policy.NoteEvidence(LongRun, At(2));
        Assert.False(policy.IsActiveForFrontmost(At(2)));

        policy.Activate(App, isDeclaredGame: true, isTerminal: true, At(3));
        Assert.True(policy.IsActiveForFrontmost(At(3)));
    }

    [Theory]
    [InlineData(false, 4, false)]
    [InlineData(true, 3, false)]
    [InlineData(true, 4, true)]
    public void OnlyDictionaryWordsOfAtLeastFourLettersWithoutHeldKeysCount(
        bool dictionary, int length, bool held)
    {
        var policy = Activate();
        policy.NoteEvidence(LongRun, At(0));
        policy.NoteProseWord(dictionary, length, held, At(1));
        policy.NoteProseWord(true, 4, false, At(2));
        Assert.True(policy.IsActiveForFrontmost(At(2)));

        policy.NoteProseWord(true, 4, false, At(3));
        Assert.False(policy.IsActiveForFrontmost(At(3)));
    }

    [Theory]
    [InlineData(30, false)]
    [InlineData(30.001, true)]
    public void ProseWindowIncludesExactlyThirtySeconds(double secondWordAt, bool remainsActive)
    {
        // Заявленные игры не истекают из-за тишины, изолируя таймер прозаического текста.
        var policy = Activate(declared: true);
        policy.NoteProseWord(true, 4, false, At(0));
        Assert.True(policy.IsActiveForFrontmost(At(0)));

        policy.NoteProseWord(true, 5, false, At(secondWordAt));

        Assert.Equal(remainsActive, policy.IsActiveForFrontmost(At(secondWordAt)));
    }

    [Fact]
    public void EvidenceResetsProseAndReentersFromTyping()
    {
        var policy = Activate();
        policy.NoteEvidence(LongRun, At(0));
        policy.NoteProseWord(true, 4, false, At(1));
        policy.NoteEvidence(HeldKeys, At(2));
        policy.NoteProseWord(true, 4, false, At(3));
        Assert.True(policy.IsActiveForFrontmost(At(3)));
        policy.NoteProseWord(true, 4, false, At(4));
        Assert.False(policy.IsActiveForFrontmost(At(4)));

        policy.NoteEvidence(LongRun, At(5));
        Assert.True(policy.IsActiveForFrontmost(At(5)));
    }

    [Fact]
    public void DeactivationRetainsDeclaredVerdictUntilStrictThirtyMinuteTtl()
    {
        var policy = Activate(declared: true);
        policy.Activate(Other, false, false, At(1));

        Assert.True(policy.IsActive(App, At(1801)));
        Assert.False(policy.IsActive(App, At(1801.001)));
        policy.Activate(App, false, false, At(1802));
        Assert.False(policy.IsActiveForFrontmost(At(1802)));
        Assert.Empty(policy.RecognizedGames(At(1802)));
    }

    [Fact]
    public void ReactivationBeforeTtlClearsDeactivationClock()
    {
        var policy = Activate(declared: true);
        policy.Deactivate(App, At(10));
        Assert.False(policy.IsActiveForFrontmost(At(10)));
        policy.Activate(App, true, false, At(1700));

        Assert.True(policy.IsActiveForFrontmost(At(3600)));
    }

    [Fact]
    public void DeactivatedBehavioralVerdictWithinQuietWindowSurvivesReactivation()
    {
        var policy = Activate();
        policy.NoteEvidence(LongRun, At(0));
        policy.Activate(Other, false, false, At(1));
        Assert.False(policy.IsActiveForFrontmost(At(1)));
        policy.Activate(App, false, false, At(10));
        Assert.True(policy.IsActiveForFrontmost(At(10)));

        Assert.False(policy.IsActiveForFrontmost(At(20.001)));
    }

    [Fact]
    public void TerminationDropsSessionVerdictAndCurrentIdentity()
    {
        var policy = Activate();
        policy.NoteEvidence(LongRun, At(0));
        policy.Terminate(App);
        policy.NoteEvidence(HeldKeys, At(1));
        Assert.False(policy.IsActiveForFrontmost(At(1)));

        policy.Activate(App, false, false, At(2));
        Assert.False(policy.IsActiveForFrontmost(At(2)));
    }

    [Fact]
    public void DenialRemovesRecognitionAndSurvivesTerminationAndFreshSession()
    {
        var policy = Activate(declared: true);
        policy.Deny(App);
        Assert.False(policy.IsActiveForFrontmost(At(0)));
        Assert.Empty(policy.RecognizedGames(At(0)));
        policy.Terminate(App);
        policy.Activate(App, true, false, At(1));
        policy.NoteEvidence(LongRun, At(1));
        Assert.False(policy.IsActiveForFrontmost(At(1)));

        var restored = new GameModePolicy(policy.DeniedApps);
        restored.Activate(App, true, false, At(0));
        restored.NoteEvidence(HeldKeys, At(0));
        Assert.False(restored.IsActiveForFrontmost(At(0)));
        Assert.Equal(new[] { App }, restored.DeniedApps);
    }

    [Fact]
    public void ThreeCluesDoNotCreatePersistedRecognition()
    {
        var policy = Activate();
        policy.NoteEvidence(LongRun, At(0));
        policy.NoteEvidence(HeldKeys, At(1));
        policy.NoteEvidence(LongRun, At(2));
        policy.Activate(Other, false, false, At(3));
        Assert.Equal(new[] { App }, policy.RecognizedGames(At(3)));
        Assert.Empty(policy.DeniedApps);

        var restored = new GameModePolicy(policy.DeniedApps);
        restored.Activate(App, false, false, At(0));
        Assert.False(restored.IsActiveForFrontmost(At(0)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisabledPreferenceGatesQueriesButDoesNotStopTracking(bool declared)
    {
        var policy = new GameModePolicy { IsEnabled = false };
        policy.Activate(App, declared, false, At(0));
        policy.NoteEvidence(LongRun, At(1));
        Assert.False(policy.IsActive(App, At(1)));
        Assert.False(policy.IsActiveForFrontmost(At(1)));
        Assert.Equal(new[] { App }, policy.RecognizedGames(At(1)));

        policy.IsEnabled = true;
        Assert.True(policy.IsActiveForFrontmost(At(1)));
        policy.IsEnabled = false;
        policy.NoteProseWord(true, 4, false, At(2));
        policy.NoteProseWord(true, 4, false, At(3));
        policy.IsEnabled = true;
        Assert.False(policy.IsActiveForFrontmost(At(3)));
    }

    [Fact]
    public void DoubleShiftReleasesOnSecondGestureAtEightSeconds()
    {
        var policy = Activate();
        policy.NoteEvidence(LongRun, At(0));
        Assert.False(policy.NoteDoubleShiftWhileActive(At(1)));
        Assert.True(policy.IsActiveForFrontmost(At(1)));

        Assert.True(policy.NoteDoubleShiftWhileActive(At(9)));
        Assert.False(policy.IsActiveForFrontmost(At(9)));
        Assert.True(policy.NoteDoubleShiftWhileActive(At(10)));
        policy.NoteEvidence(HeldKeys, At(11));
        Assert.False(policy.NoteDoubleShiftWhileActive(At(12)));
    }

    [Fact]
    public void LateDoubleShiftBecomesNewFirstGesture()
    {
        var policy = Activate();
        policy.NoteEvidence(LongRun, At(0));
        Assert.False(policy.NoteDoubleShiftWhileActive(At(0)));
        Assert.False(policy.NoteDoubleShiftWhileActive(At(8.001)));
        Assert.True(policy.IsActiveForFrontmost(At(8.001)));

        Assert.True(policy.NoteDoubleShiftWhileActive(At(9)));
        Assert.False(policy.IsActiveForFrontmost(At(9)));
    }

    [Fact]
    public void DoubleShiftReleaseHatchIsPerApp()
    {
        var policy = Activate(declared: true);
        Assert.False(policy.NoteDoubleShiftWhileActive(At(0)));
        policy.Activate(Other, true, false, At(1));
        Assert.False(policy.NoteDoubleShiftWhileActive(At(1)));
        policy.Activate(App, true, false, At(2));

        Assert.True(policy.NoteDoubleShiftWhileActive(At(2)));
        Assert.False(policy.IsActive(App, At(2)));
        Assert.True(policy.IsActive(Other, At(2)));
    }

    [Fact]
    public void DoubleShiftOutsideGameIsNeverBlockedByThisPolicy()
    {
        var policy = Activate();
        Assert.True(policy.NoteDoubleShiftWhileActive(At(0)));
        policy.Deny(App);
        Assert.True(policy.NoteDoubleShiftWhileActive(At(1)));
        policy.Deactivate(App, At(2));
        Assert.True(policy.NoteDoubleShiftWhileActive(At(2)));
    }

    [Fact]
    public void BehavioralVerdictLapsesStrictlyAfterTwentySecondsAndReentersOnClue()
    {
        var policy = Activate();
        policy.NoteEvidence(HeldKeys, At(0));
        Assert.True(policy.IsActiveForFrontmost(At(20)));
        Assert.Empty(policy.RecognizedGames(At(20.001)));
        Assert.False(policy.IsActiveForFrontmost(At(20.001)));

        policy.NoteEvidence(HeldKeys, At(21));
        Assert.True(policy.IsActiveForFrontmost(At(21)));
    }

    [Fact]
    public void HeldKeyRefreshesQuietClockButDoesNotResetProse()
    {
        var policy = Activate();
        policy.NoteEvidence(LongRun, At(0));
        policy.NoteProseWord(true, 4, false, At(5));
        policy.NoteHeldKey(At(15));
        Assert.True(policy.IsActiveForFrontmost(At(30)));

        policy.NoteProseWord(true, 4, false, At(30));
        Assert.False(policy.IsActiveForFrontmost(At(30)));
        policy.NoteEvidence(LongRun, At(31));
        policy.NoteHeldKey(At(46));
        Assert.True(policy.IsActiveForFrontmost(At(66)));
        Assert.False(policy.IsActiveForFrontmost(At(66.001)));
    }

    [Fact]
    public void HeldKeyAloneNeverEntersOrRevivesLapsedGame()
    {
        var policy = Activate();
        policy.NoteHeldKey(At(0));
        Assert.False(policy.IsActiveForFrontmost(At(0)));
        policy.NoteEvidence(HeldKeys, At(1));
        policy.NoteHeldKey(At(22));
        Assert.False(policy.IsActiveForFrontmost(At(22)));
    }

    [Fact]
    public void DeclaredGameNeverLapsesEvenAfterProseExitAndBehavioralReentry()
    {
        var policy = Activate(declared: true);
        Assert.True(policy.IsActiveForFrontmost(At(600)));
        policy.NoteProseWord(true, 4, false, At(601));
        policy.NoteProseWord(true, 4, false, At(602));
        Assert.False(policy.IsActiveForFrontmost(At(602)));

        policy.NoteEvidence(HeldKeys, At(603));
        Assert.True(policy.IsActiveForFrontmost(At(663)));
    }

    [Fact]
    public void ReleaseClearsBlockedGestureWithoutCreatingDenial()
    {
        var policy = Activate();
        policy.NoteEvidence(LongRun, At(0));
        Assert.False(policy.NoteDoubleShiftWhileActive(At(1)));
        policy.ReleaseFrontmost();
        Assert.False(policy.IsActiveForFrontmost(At(2)));
        Assert.Empty(policy.DeniedApps);

        policy.NoteEvidence(HeldKeys, At(3));
        Assert.True(policy.IsActiveForFrontmost(At(3)));
        Assert.False(policy.NoteDoubleShiftWhileActive(At(4)));
    }

    [Fact]
    public void ProseExitPreservesUpstreamBlockedGestureWindowAcrossImmediateReentry()
    {
        var policy = Activate();
        policy.NoteEvidence(LongRun, At(0));
        Assert.False(policy.NoteDoubleShiftWhileActive(At(1)));
        policy.NoteProseWord(true, 4, false, At(2));
        policy.NoteProseWord(true, 4, false, At(3));
        Assert.False(policy.IsActiveForFrontmost(At(3)));
        policy.NoteEvidence(HeldKeys, At(4));
        Assert.True(policy.IsActiveForFrontmost(At(4)));

        Assert.True(policy.NoteDoubleShiftWhileActive(At(5)));
        Assert.False(policy.IsActiveForFrontmost(At(5)));
    }

    [Fact]
    public void ProseAfterQuietExpiryCannotCarryBlockedGestureIntoNewGame()
    {
        var policy = Activate();
        policy.NoteEvidence(LongRun, At(0));
        Assert.True(policy.IsActiveForFrontmost(At(19)));
        Assert.False(policy.NoteDoubleShiftWhileActive(At(19)));

        policy.NoteProseWord(true, 4, false, At(21));
        policy.NoteProseWord(true, 4, false, At(22));
        policy.NoteEvidence(HeldKeys, At(23));
        Assert.True(policy.IsActiveForFrontmost(At(23)));

        Assert.False(policy.NoteDoubleShiftWhileActive(At(24)));
        Assert.True(policy.IsActiveForFrontmost(At(24)));
        Assert.True(policy.NoteDoubleShiftWhileActive(At(25)));
        Assert.False(policy.IsActiveForFrontmost(At(25)));
    }

    [Fact]
    public void RedeclaringReleasedGameOnActivationEntersAgain()
    {
        var policy = Activate(declared: true);
        policy.ReleaseFrontmost();
        Assert.False(policy.IsActiveForFrontmost(At(0)));
        policy.Activate(Other, false, false, At(1));
        policy.Activate(App, true, false, At(2));

        Assert.True(policy.IsActiveForFrontmost(At(2)));
    }

    [Fact]
    public void RecognizedGamesAreSortedAndExcludeQuietBehavioralVerdicts()
    {
        var policy = new GameModePolicy();
        policy.Activate("z", true, false, At(0));
        policy.Activate("a", true, false, At(1));
        policy.Activate("b", false, false, At(2));
        policy.NoteEvidence(LongRun, At(2));

        Assert.Equal(new[] { "a", "b", "z" }, policy.RecognizedGames(At(2)));
        Assert.Equal(new[] { "a", "z" }, policy.RecognizedGames(At(23)));
    }
}
