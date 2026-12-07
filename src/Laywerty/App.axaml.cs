using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Laywerty;

public partial class App : Application
{
    /// <summary>
    /// Необязательная настройка приложения, вызываемая в потоке интерфейса после получения жизненного цикла
    /// настольного приложения. Приложение может выбрать явное завершение и запустить асинхронную
    /// инициализацию в Startup.
    /// </summary>
    public Action<IClassicDesktopStyleApplicationLifetime>? ConfigureDesktop { get; set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (ConfigureDesktop is { } configure)
                configure(desktop);
            else if (!Avalonia.Controls.Design.IsDesignMode)
                throw new InvalidOperationException("The desktop application must be configured by its entry point.");
        }

        base.OnFrameworkInitializationCompleted();
    }
}
