using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using FormID_Database_Manager.Avalonia;
using FormID_Database_Manager.Avalonia.Tests;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]
[assembly: AvaloniaTestFramework]
[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerTest)]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace FormID_Database_Manager.Avalonia.Tests;

/// <summary>
///     Configures the headless Avalonia <see cref="App" /> instance used by the Avalonia UI test suite.
/// </summary>
public sealed class TestAppBuilder
{
    /// <summary>
    ///     Builds the headless Avalonia application with headless drawing enabled and Inter fonts registered.
    /// </summary>
    /// <returns>An <see cref="AppBuilder" /> configured for deterministic headless testing.</returns>
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = true
            });
    }
}
