using Laywerty.Core.Correction;

namespace Laywerty.Core.Tests.Correction;

public class UndoStateTests
{
    private static readonly EditContext Original = new("field", 10, true, false);
    private static readonly EditContext Confirmed = Original with { Revision = 11 };

    private static UndoState Record() => new(
        new CorrectionRequest(Original, "ghbdtn?", "привет,", Language.English, Language.Russian)
        {
            OriginalLayoutId = "en-custom",
            TargetLayoutId = "ru-custom"
        }, Confirmed);

    [Fact]
    public void ReverseRequestUsesConfirmedRevisionAndExactLiteralDirection()
    {
        var reverse = Record().Request;
        Assert.Equal(Confirmed, reverse.Context);
        Assert.Equal("привет,", reverse.Original);
        Assert.Equal("ghbdtn?", reverse.Replacement);
        Assert.Equal(Language.Russian, reverse.OriginalLanguage);
        Assert.Equal(Language.English, reverse.TargetLanguage);
        Assert.Equal("ru-custom", reverse.OriginalLayoutId);
        Assert.Equal("en-custom", reverse.TargetLayoutId);
    }

    [Fact]
    public void SpaceExtensionRetainsBothLiteralTrailsAndCanOnlyBeUsedOnce()
    {
        var record = Record();
        var after = Confirmed with { Revision = 12 };
        var extended = record.ExtendAcrossSpace(Confirmed, after, " ")!;

        Assert.Equal("привет, ", extended.Request.Original);
        Assert.Equal("ghbdtn? ", extended.Request.Replacement);
        Assert.Equal(after, extended.Request.Context);
        Assert.Equal("en-custom", extended.Request.TargetLayoutId);
        Assert.Null(extended.ExtendAcrossSpace(after, after with { Revision = 13 }, " "));
    }

    [Theory]
    [InlineData("field", 12, true, false, "\t")]
    [InlineData("field", 12, true, false, "  ")]
    [InlineData("field", 12, true, false, "\u00a0")]
    [InlineData("field", 12, true, false, ",")]
    [InlineData("field", 11, true, false, " ")]
    [InlineData("other", 12, true, false, " ")]
    [InlineData("field", 12, false, false, " ")]
    [InlineData("field", 12, true, true, " ")]
    public void ExtensionRequiresOnePlainSpaceAndSameEditableNewRevision(
        string identity, long revision, bool editable, bool protectedInput, string literal)
    {
        Assert.Null(Record().ExtendAcrossSpace(Confirmed, new(identity, revision, editable, protectedInput), literal));
    }

    [Fact]
    public void SpaceAfterUnrelatedRevisionCannotExtendRecord()
    {
        Assert.Null(Record().ExtendAcrossSpace(Confirmed with { Revision = 12 },
            Confirmed with { Revision = 13 }, " "));
    }
}
