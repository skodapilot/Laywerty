namespace Laywerty.Core.Correction;

/// <summary>Обратная сторона одного подтвержденного исправления, связанного с его контекстом после
/// редактирования.</summary>
public sealed class UndoState
{
    public UndoState(CorrectionRequest correction, EditContext confirmedContext)
    {
        if (!confirmedContext.IsSuccessorOf(correction.Context))
            throw new ArgumentException("Undo requires a confirmed post-edit context.", nameof(confirmedContext));

        Request = new CorrectionRequest(confirmedContext, correction.Replacement, correction.Original,
            correction.TargetLanguage, correction.OriginalLanguage)
        {
            OriginalLayoutId = correction.TargetLayoutId,
            TargetLayoutId = correction.OriginalLayoutId
        };
    }

    private UndoState(CorrectionRequest request)
    {
        Request = request;
        ExtendedAcrossSpace = true;
    }

    public CorrectionRequest Request { get; }
    public bool ExtendedAcrossSpace { get; }

    public UndoState? ExtendAcrossSpace(EditContext before, EditContext after, string literal)
    {
        if (ExtendedAcrossSpace || literal != " " || before != Request.Context || !after.IsSuccessorOf(before))
            return null;

        return new UndoState(Request with
        {
            Context = after,
            Original = Request.Original + " ",
            Replacement = Request.Replacement + " "
        });
    }
}
