using Avalonia;

namespace FormID_Database_Manager.Avalonia;

/// <summary>
///     Application entry point for the Avalonia desktop shell.
/// </summary>
internal static class Program
{
    /// <summary>
    ///     Starts the Avalonia desktop application with classic desktop lifetime.
    /// </summary>
    /// <param name="args">Command-line arguments passed to the process.</param>
    [STAThread]
    public static void Main(string[] args)
    {
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>
    ///     Configures the Avalonia application builder used by desktop startup and headless test harnesses.
    /// </summary>
    /// <returns>The configured <see cref="AppBuilder" />.</returns>
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
    }
}
