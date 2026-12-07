namespace Laywerty.Core.Correction;

/// <summary>
/// Сериализует операции и хранит одну временную запись отмены для цели.
/// Весь текст поступает из явно переданных запросов.
/// </summary>
public sealed class CorrectionCoordinator(IEditTarget target)
{
    private readonly SemaphoreSlim transaction = new(1, 1);
    private UndoState? undo;

    public async ValueTask<bool> TryApplyAsync(CorrectionRequest request, CancellationToken cancellationToken) =>
        await TryApplyWithResultAsync(request, cancellationToken).ConfigureAwait(false) is not null;

    public async ValueTask<bool> TryUndoAsync(CancellationToken cancellationToken) =>
        await TryUndoWithResultAsync(cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>
    /// Возвращает проверенный результат транзакции или null при сбое. Отмена передаётся вызывающей стороне
    /// без результата.
    /// Используйте результат для обновления модели после редактирования.
    /// </summary>
    public ValueTask<CorrectionTransactionResult?> TryApplyWithResultAsync(
        CorrectionRequest request, CancellationToken cancellationToken) =>
        TransactAsync(request, undoing: false, cancellationToken);

    /// <summary>Возвращает точную подтверждённую обратную транзакцию или null, если отмена не
    /// удалась.</summary>
    public ValueTask<CorrectionTransactionResult?> TryUndoWithResultAsync(CancellationToken cancellationToken) =>
        TransactAsync(null, undoing: true, cancellationToken);

    private async ValueTask<CorrectionTransactionResult?> TransactAsync(
        CorrectionRequest? request, bool undoing, CancellationToken cancellationToken)
    {
        await transaction.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Удаляем предыдущую запись перед любым await, который может завершиться ошибкой.
            // Восстанавливаем её только при наличии подтверждения, что попытка редактирования ничего не
            // изменила.
            UndoState? previous = undo;
            undo = null;
            if (undoing)
                request = previous?.Request;

            cancellationToken.ThrowIfCancellationRequested();
            if (request is null || !request.Context.CanEdit ||
                string.IsNullOrEmpty(request.Original) || string.IsNullOrEmpty(request.Replacement))
                return null;

            EditContext? current = await target.GetContextAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (current != request.Context)
                return null;

            EditOutcome outcome = await target.TryReplaceAsync(request, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            EditContext? confirmed = outcome.ConfirmedContext;
            bool applied = outcome.Status == EditStatus.Applied && confirmed?.IsSuccessorOf(request.Context) == true;
            bool unchanged = outcome.Status == EditStatus.Unchanged && confirmed == request.Context;
            if (!applied && !unchanged)
                return null;

            // Даже сообщение об успехе может устареть к моменту возврата управления.
            current = await target.GetContextAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (current != confirmed)
                return null;

            if (applied)
            {
                if (!undoing)
                    undo = new UndoState(request, confirmed!);
                return new CorrectionTransactionResult(request, confirmed!);
            }

            if (previous?.Request.Context == confirmed)
                undo = previous;
            return null;
        }
        finally
        {
            transaction.Release();
        }
    }

    /// <summary>
    /// Вызывающая сторона подтверждает, что единственным промежуточным изменением была вставка одного
    /// обычного пробела непосредственно после исправленного текста.
    /// Цель должна дополнительно подтвердить полученную ревизию. Любое другое изменение аннулирует запись.
    /// </summary>
    public async ValueTask<bool> TryExtendUndoAcrossSpaceAsync(
        EditContext before, EditContext after, string literal, CancellationToken cancellationToken)
    {
        await transaction.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            UndoState? extended = undo?.ExtendAcrossSpace(before, after, literal);
            undo = null;
            cancellationToken.ThrowIfCancellationRequested();
            if (extended is null)
                return false;

            EditContext? current = await target.GetContextAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (current != after)
                return false;

            undo = extended;
            return true;
        }
        finally
        {
            transaction.Release();
        }
    }

    /// <summary>Применяет часть явного сброса контекста, связанную с отменой, даже при отмене
    /// операции.</summary>
    public async ValueTask ResetAsync(ContextResetReason reason)
    {
        if (!ContextResetPolicy.ScopeFor(reason).HasFlag(ContextResetScope.UndoRecord))
            return;

        await transaction.WaitAsync().ConfigureAwait(false);
        try
        {
            undo = null;
        }
        finally
        {
            transaction.Release();
        }
    }
}
