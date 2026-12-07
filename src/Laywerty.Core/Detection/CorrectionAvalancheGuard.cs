namespace Laywerty.Core.Detection;

/// <summary>Заменяет последовательные автоматические исправления без реального физического события
/// ввода.</summary>
public sealed class CorrectionAvalancheGuard(int limit = 3)
{
    public int Limit { get; } = limit;
    public int ConsecutiveWithoutPhysicalInput { get; private set; }
    public bool CanFire => ConsecutiveWithoutPhysicalInput < Limit;

    /// <summary>Сброс только при реальном физическом вводе, а не воспроизведении или синтетических
    /// событиях.</summary>
    public void RegisterPhysicalEvent() => ConsecutiveWithoutPhysicalInput = 0;

    /// <summary>Записать исправление, когда вызывающая сторона подтверждает его выполнение.</summary>
    public void RecordFired() => ConsecutiveWithoutPhysicalInput++;
}
