namespace Laywerty.Core.Correction;

/// <summary>
/// Идентификатор без текстовых данных для явно доступного контекста редактирования. Цель не должна повторно
/// использовать пару идентификатор/ревизия после изменения текста, выделения, фокуса или защиты.
/// Ревизии увеличиваются в пределах идентификатора, в том числе при успешных заменах.
/// </summary>
public sealed record EditContext(string Identity, long Revision, bool IsEditable, bool IsProtected)
{
    internal bool CanEdit => IsEditable && !IsProtected && !string.IsNullOrWhiteSpace(Identity);

    internal bool IsSuccessorOf(EditContext previous) =>
        CanEdit && previous.CanEdit && Identity == previous.Identity && Revision > previous.Revision;
}

/// <summary>
/// Разрешённая вызывающей стороной буквальная замена, включая начальные и завершающие символы.
/// Идентификаторы раскладок необязательны, но при их передаче должны точно соблюдаться.
/// </summary>
public sealed record CorrectionRequest(
    EditContext Context, string Original, string Replacement, Language OriginalLanguage, Language TargetLanguage)
{
    public string? OriginalLayoutId { get; init; }
    public string? TargetLayoutId { get; init; }

    public override string ToString() => nameof(CorrectionRequest);
}

public enum EditStatus
{
    Applied,
    Unchanged,
    ContextChanged,
    Indeterminate
}

/// <summary>
/// Applied подтверждает полную буквальную замену и запрошенное переключение раскладки.
/// Unchanged подтверждает отсутствие изменений. В обоих случаях для сохранения отмены требуется совпадающий
/// подтверждённый контекст.
/// ContextChanged и Indeterminate не позволяют создать действительную запись отмены.
/// </summary>
public sealed record EditOutcome(EditStatus Status, EditContext? ConfirmedContext);

/// <summary>Точный успешный запрос и его проверенный контекст после редактирования.</summary>
public sealed record CorrectionTransactionResult(CorrectionRequest Request, EditContext ConfirmedContext)
{
    public override string ToString() => nameof(CorrectionTransactionResult);
}

/// <summary>Явно предоставленная, защищенная цель редактирования.</summary>
public interface IEditTarget
{
    /// <summary>Вернуть null, если текущий контекст не может быть установлен.</summary>
    ValueTask<EditContext?> GetContextAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Проверить запрошенный контекст и точный исходный текст в момент фиксации замены.
    /// Никогда не перенаправлять редактирование. Вернуть Applied только после подтверждения
    /// всего изменения в том же контексте на новой версии. Если отмена или ошибка прерывают операцию и
    /// результат
    /// не может быть установлен, не сообщать Unchanged.
    /// </summary>
    ValueTask<EditOutcome> TryReplaceAsync(CorrectionRequest request, CancellationToken cancellationToken);
}
