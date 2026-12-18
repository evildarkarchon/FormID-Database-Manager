using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Styling;
using Xunit;

namespace FormID_Database_Manager.Avalonia.Tests.Architecture;

public sealed class AvaloniaShellArchitectureTests
{
    private static readonly HashSet<string> ColorBrushPropertyNames = new(StringComparer.Ordinal)
    {
        "Background",
        "Foreground",
        "BorderBrush",
        "Fill"
    };

    /// <summary>
    ///     Guard 1: Verifies that Avalonia shell C# sources never resolve <c>LocalApplicationData</c> themselves,
    ///     leaving default database root resolution owned by Core's <c>UserWorkflow.Create</c> (ADR-0017).
    /// </summary>
    [Fact]
    public void AvaloniaShellSources_NeverReferenceLocalApplicationData()
    {
        var avaloniaProjectDirectory = GetAvaloniaProjectDirectory();
        var sourceFiles = Directory.EnumerateFiles(avaloniaProjectDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(static path => !IsBuildOutput(path))
            .ToArray();

        // Guard the guard: ensure real shell source files were discovered before asserting zero violations.
        Assert.NotEmpty(sourceFiles);
        Assert.Contains(
            sourceFiles,
            static path => string.Equals(Path.GetFileName(path), "MainWindow.axaml.cs", StringComparison.OrdinalIgnoreCase));

        var offendingFiles = sourceFiles
            .Where(static path => File.ReadAllText(path).Contains("LocalApplicationData", StringComparison.Ordinal))
            .Select(path => Path.GetRelativePath(avaloniaProjectDirectory, path))
            .ToArray();

        Assert.Empty(offendingFiles);
    }

    /// <summary>
    ///     Guard 2: Verifies that Avalonia AXAML files contain zero hardcoded <c>#</c> hex color literals on
    ///     <c>Background</c>, <c>Foreground</c>, <c>BorderBrush</c>, or <c>Fill</c>, and that <see cref="App" />
    ///     sets <c>RequestedThemeVariant="Default"</c> so the shell follows the OS Light/Dark theme.
    /// </summary>
    [Fact]
    public void AvaloniaShellAxaml_ContainsNoHardcodedHexBrushColorsAndUsesDefaultThemeVariant()
    {
        var avaloniaProjectDirectory = GetAvaloniaProjectDirectory();
        var axamlFiles = Directory.EnumerateFiles(avaloniaProjectDirectory, "*.axaml", SearchOption.AllDirectories)
            .Where(static path => !IsBuildOutput(path))
            .ToArray();

        // Guard the guard: verify all shell AXAML files are scanned.
        Assert.NotEmpty(axamlFiles);
        Assert.Contains(
            axamlFiles,
            static path => string.Equals(Path.GetFileName(path), "App.axaml", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(
            axamlFiles,
            static path => string.Equals(Path.GetFileName(path), "MainWindow.axaml", StringComparison.OrdinalIgnoreCase));

        var violations = new List<string>();
        foreach (var axamlFile in axamlFiles)
        {
            var relativePath = Path.GetRelativePath(avaloniaProjectDirectory, axamlFile);
            var document = XDocument.Load(axamlFile);

            foreach (var element in document.Descendants())
            {
                // Inspect direct brush attributes (e.g., Background="#...", Border.Background="#...").
                foreach (var attribute in element.Attributes())
                {
                    var localName = attribute.Name.LocalName;
                    var propertyName = localName.Contains('.', StringComparison.Ordinal)
                        ? localName[(localName.LastIndexOf('.') + 1)..]
                        : localName;
                    var trimmedValue = attribute.Value.Trim();

                    if (ColorBrushPropertyNames.Contains(propertyName) &&
                        IsHexColorLiteral(trimmedValue))
                    {
                        violations.Add($"{relativePath}: <{element.Name.LocalName} {localName}=\"{trimmedValue}\">");
                    }
                }

                // Inspect Style/ControlTheme <Setter Property="Background" Value="#..." /> declarations.
                if (string.Equals(element.Name.LocalName, "Setter", StringComparison.Ordinal))
                {
                    var propertyAttribute = element.Attribute("Property")?.Value.Trim() ?? string.Empty;
                    var propertyName = propertyAttribute.Contains('.', StringComparison.Ordinal)
                        ? propertyAttribute[(propertyAttribute.LastIndexOf('.') + 1)..]
                        : propertyAttribute;
                    var valueAttribute = element.Attribute("Value")?.Value.Trim() ?? string.Empty;

                    if (ColorBrushPropertyNames.Contains(propertyName) &&
                        IsHexColorLiteral(valueAttribute))
                    {
                        violations.Add($"{relativePath}: <Setter Property=\"{propertyAttribute}\" Value=\"{valueAttribute}\" />");
                    }

                    // Also catch <Setter Property="Background"><SolidColorBrush Color="#..." /></Setter>.
                    if (ColorBrushPropertyNames.Contains(propertyName))
                    {
                        foreach (var colorAttribute in element.Descendants().Select(static d => d.Attribute("Color")).Where(static a => a is not null))
                        {
                            var colorValue = colorAttribute!.Value.Trim();
                            if (IsHexColorLiteral(colorValue))
                            {
                                violations.Add($"{relativePath}: <Setter Property=\"{propertyAttribute}\"> ... Color=\"{colorValue}\"");
                            }
                        }
                    }
                }

                // Also catch property-element brush assignments (e.g., <Border.Background><SolidColorBrush Color="#..." /></Border.Background>).
                var elementLocalName = element.Name.LocalName;
                if (elementLocalName.Contains('.', StringComparison.Ordinal))
                {
                    var elementPropertyName = elementLocalName[(elementLocalName.LastIndexOf('.') + 1)..];
                    if (ColorBrushPropertyNames.Contains(elementPropertyName))
                    {
                        foreach (var colorAttribute in element.Descendants().Select(static d => d.Attribute("Color")).Where(static a => a is not null))
                        {
                            var colorValue = colorAttribute!.Value.Trim();
                            if (IsHexColorLiteral(colorValue))
                            {
                                violations.Add($"{relativePath}: <{elementLocalName}> ... Color=\"{colorValue}\"");
                            }
                        }
                    }
                }
            }
        }

        Assert.Empty(violations);

        var appAxamlPath = Path.Combine(avaloniaProjectDirectory, "App.axaml");
        var appDocument = XDocument.Load(appAxamlPath);
        Assert.Equal("Default", appDocument.Root?.Attribute("RequestedThemeVariant")?.Value);
        Assert.NotNull(Application.Current);
        Assert.Equal(ThemeVariant.Default, Application.Current.RequestedThemeVariant);
    }

    /// <summary>
    ///     Guard 3: Verifies that parameterless <c>public MainWindow()</c> composes <c>UserWorkflow.Create(...)</c>,
    ///     the Avalonia project enables compiled bindings by default and treats <c>CS1998</c> as an error, the Avalonia
    ///     assembly grants <c>InternalsVisibleTo</c> only to <c>FormID Database Manager.Avalonia.Tests</c>, and the
    ///     Avalonia test assembly disables test parallelization.
    /// </summary>
    [Fact]
    public void AvaloniaShell_CompositionBuildSettingsInternalsVisibleToAndTestParallelization_MatchContract()
    {
        var avaloniaProjectDirectory = GetAvaloniaProjectDirectory();

        // Parameterless public MainWindow() is the sole public constructor and delegates composition to UserWorkflow.Create(...).
        var publicConstructors = typeof(MainWindow).GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        var parameterlessConstructor = Assert.Single(publicConstructors);
        Assert.Empty(parameterlessConstructor.GetParameters());

        var mainWindowSourcePath = Path.Combine(avaloniaProjectDirectory, "MainWindow.axaml.cs");
        var mainWindowSource = File.ReadAllText(mainWindowSourcePath);
        var parameterlessConstructorBody = ExtractConstructorBody(mainWindowSource, "public MainWindow()");
        Assert.Contains("UserWorkflow.Create(", parameterlessConstructorBody, StringComparison.Ordinal);

        // Avalonia .csproj enables compiled bindings by default, treats CS1998 as an error, and pins InternalsVisibleTo.
        var avaloniaProjectPath = Path.Combine(avaloniaProjectDirectory, "FormID Database Manager.Avalonia.csproj");
        var avaloniaProject = XDocument.Load(avaloniaProjectPath);

        var compiledBindingsValues = avaloniaProject
            .Descendants("AvaloniaUseCompiledBindingsByDefault")
            .Select(static element => element.Value.Trim())
            .ToArray();
        Assert.Contains("true", compiledBindingsValues, StringComparer.OrdinalIgnoreCase);

        var warningsAsErrors = avaloniaProject
            .Descendants("WarningsAsErrors")
            .SelectMany(static element => element.Value.Split(
                ';',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToArray();
        Assert.Contains("CS1998", warningsAsErrors, StringComparer.Ordinal);

        string[] expectedInternalsVisibleTo = ["FormID Database Manager.Avalonia.Tests"];
        var projectInternalsVisibleTo = avaloniaProject
            .Descendants("InternalsVisibleTo")
            .Select(static element => element.Attribute("Include")?.Value ?? string.Empty)
            .OrderBy(static assemblyName => assemblyName, StringComparer.Ordinal)
            .ToArray();
        var assemblyInternalsVisibleTo = typeof(MainWindow).Assembly
            .GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(static attribute => attribute.AssemblyName)
            .OrderBy(static assemblyName => assemblyName, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expectedInternalsVisibleTo, projectInternalsVisibleTo);
        Assert.Equal(expectedInternalsVisibleTo, assemblyInternalsVisibleTo);

        // Avalonia test assembly disables test parallelization at the assembly level for deterministic headless UI runs.
        var collectionBehavior = typeof(AvaloniaShellArchitectureTests).Assembly
            .GetCustomAttribute<CollectionBehaviorAttribute>();
        Assert.NotNull(collectionBehavior);
        Assert.True(collectionBehavior.DisableTestParallelization);
    }

    private static bool IsHexColorLiteral(string value)
    {
        return value.StartsWith('#');
    }

    private static string ExtractConstructorBody(string source, string signature)
    {
        var signatureIndex = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(signatureIndex >= 0, $"Could not find '{signature}' in MainWindow.axaml.cs.");

        var openBraceIndex = source.IndexOf('{', signatureIndex + signature.Length);
        Assert.True(openBraceIndex >= 0, $"Could not find opening brace for '{signature}'.");

        var depth = 0;
        for (var index = openBraceIndex; index < source.Length; index++)
        {
            if (source[index] == '{')
            {
                depth++;
            }
            else if (source[index] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return source[(openBraceIndex + 1)..index];
                }
            }
        }

        throw new InvalidOperationException($"Could not find matching closing brace for '{signature}'.");
    }

    private static string GetAvaloniaProjectDirectory()
    {
        return Path.Combine(FindRepositoryRoot(), "FormID Database Manager.Avalonia");
    }

    private static bool IsBuildOutput(string path)
    {
        return path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
                   StringComparison.OrdinalIgnoreCase)
               || path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                   StringComparison.OrdinalIgnoreCase);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FormID Database Manager.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate repository root from the test output directory.");
    }
}
