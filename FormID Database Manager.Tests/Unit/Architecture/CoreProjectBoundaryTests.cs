using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FormID_Database_Manager.Models;
using FormID_Database_Manager.Services;
using FormID_Database_Manager.ViewModels;
using Xunit;

namespace FormID_Database_Manager.Tests.Unit.Architecture;

public class CoreProjectBoundaryTests
{
    /// <summary>
    ///     Supplies the eight non-Presentation workflow, run, and ingestion files and their closed sets of permitted
    ///     non-exception string literals (ADR-0007, ADR-0010, ADR-0012, ADR-0013, ADR-0017).
    /// </summary>
    public static TheoryData<string, string[], bool> NonPresentationStringLiteralAllowlists => new()
    {
        { "ProcessingRunControl.cs", [], true },
        { "GameContext.cs", [], true },
        { "ProcessingRun.cs", [], true },
        { "FormIdTextIngestion.cs", [], false },
        { "ViewModelProcessingRunControlSink.cs", [], false },
        { "ViewModelGameContextSink.cs", [], false },
        { "ProcessingRunAdmission.cs", ["FormID Database Manager", "Databases", ".db"], true },
        {
            "UserWorkflow.cs",
            ["Error selecting database", "Error selecting FormID list file", ": ", "Unexpected error: "],
            false
        }
    };

    /// <summary>
    ///     Verifies that the solution contains the UI-neutral core project shared by desktop shells.
    /// </summary>
    [Fact]
    public void Solution_IncludesCoreProject()
    {
        var repositoryRoot = FindRepositoryRoot();
        var solutionPath = Path.Combine(repositoryRoot, "FormID Database Manager.slnx");

        var solutionContent = File.ReadAllText(solutionPath);

        Assert.Contains(
            "FormID Database Manager.Core/FormID Database Manager.Core.csproj",
            solutionContent,
            StringComparison.Ordinal);
    }

    /// <summary>
    ///     Verifies that Core remains free of desktop UI framework dependencies across Avalonia, WinUI, WPF, and
    ///     WinForms in its project file, source imports, and compiled assembly references (ADR-0017).
    /// </summary>
    [Fact]
    public void CoreProject_RemainsFreeOfDesktopUiDependencies()
    {
        var coreProjectDirectory = GetCoreProjectDirectory();
        var projectPath = Path.Combine(coreProjectDirectory, "FormID Database Manager.Core.csproj");
        string[] forbiddenDesktopUiPrefixes =
        [
            "Avalonia",
            "Microsoft.WindowsAppSDK",
            "Microsoft.UI",
            "PresentationFramework",
            "System.Windows",
            "System.Windows.Forms"
        ];

        Assert.True(File.Exists(projectPath), $"Core project file was not found at {projectPath}.");

        var project = XDocument.Load(projectPath);
        var packageReferences = project
            .Descendants("PackageReference")
            .Select(static element => element.Attribute("Include")?.Value ?? string.Empty)
            .ToArray();
        var frameworkReferences = project
            .Descendants("FrameworkReference")
            .Select(static element => element.Attribute("Include")?.Value ?? string.Empty)
            .ToArray();
        var assemblyReferences = project
            .Descendants("Reference")
            .Select(static element => (element.Attribute("Include")?.Value ?? string.Empty).Split(',')[0].Trim())
            .ToArray();
        var projectReferences = project
            .Descendants("ProjectReference")
            .Select(static element => element.Attribute("Include")?.Value ?? string.Empty)
            .ToArray();

        // Guards the guard: Core's own non-UI package list must be readable so the checks below cannot pass vacuously.
        Assert.Contains("CommunityToolkit.Mvvm", packageReferences, StringComparer.OrdinalIgnoreCase);

        foreach (var reference in packageReferences.Concat(frameworkReferences).Concat(assemblyReferences))
        {
            Assert.DoesNotContain(
                forbiddenDesktopUiPrefixes,
                prefix => MatchesNamespaceOrAssemblyPrefix(reference, prefix));
        }

        foreach (var projectReference in projectReferences)
        {
            Assert.DoesNotContain(
                forbiddenDesktopUiPrefixes.Append("WinUI"),
                forbidden => projectReference.Contains(forbidden, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var uiPropertyName in new[] { "UseWPF", "UseWindowsForms" })
        {
            Assert.DoesNotContain(
                project.Descendants(uiPropertyName),
                static element => string.Equals(element.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase));
        }

        var sourceFiles = Directory.EnumerateFiles(coreProjectDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .ToArray();
        Assert.NotEmpty(sourceFiles);

        var usingDirectiveRegex = new Regex(
            @"^\s*(?:global\s+)?using\s+(?:static\s+)?(?:[A-Za-z_]\w*\s*=\s*)?(?:global::)?(?<target>[A-Za-z_][\w.]*)\s*;",
            RegexOptions.Multiline | RegexOptions.CultureInvariant);

        foreach (var sourceFile in sourceFiles)
        {
            var source = File.ReadAllText(sourceFile);
            foreach (Match match in usingDirectiveRegex.Matches(source))
            {
                var target = match.Groups["target"].Value;
                Assert.DoesNotContain(
                    forbiddenDesktopUiPrefixes,
                    prefix => MatchesNamespaceOrAssemblyPrefix(target, prefix));
            }
        }

        var referencedAssemblyNames = typeof(UserWorkflow).Assembly
            .GetReferencedAssemblies()
            .Select(static assemblyName => assemblyName.Name ?? string.Empty)
            .ToArray();

        // Guards the guard: Core must report its compiled references before we assert none are desktop UI assemblies.
        Assert.Contains("CommunityToolkit.Mvvm", referencedAssemblyNames, StringComparer.OrdinalIgnoreCase);
        foreach (var assemblyName in referencedAssemblyNames)
        {
            Assert.DoesNotContain(
                forbiddenDesktopUiPrefixes,
                prefix => MatchesNamespaceOrAssemblyPrefix(assemblyName, prefix));
        }
    }

    /// <summary>
    ///     Verifies that Core's <c>public</c> surface is the exact closed set of seven types desktop shells need and
    ///     that Core grants <c>InternalsVisibleTo</c> only to test assemblies (never to any production shell), letting
    ///     the compiler enforce the Core-to-shell seam (ADR-0017).
    /// </summary>
    [Fact]
    public void CoreProject_PublicSurfaceAndInternalsVisibleTo_EnforceShellSeam()
    {
        var coreAssembly = typeof(UserWorkflow).Assembly;
        Type[] expectedPublicTypes =
        [
            typeof(FileDialogResult),
            typeof(FileDialogResultKind),
            typeof(IFileDialogService),
            typeof(IThreadDispatcher),
            typeof(MainWindowViewModel),
            typeof(PluginListItem),
            typeof(UserWorkflow)
        ];
        var actualPublicTypes = coreAssembly
            .GetExportedTypes()
            .OrderBy(static type => type.Name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expectedPublicTypes, actualPublicTypes);

        var projectPath = Path.Combine(GetCoreProjectDirectory(), "FormID Database Manager.Core.csproj");
        var project = XDocument.Load(projectPath);
        var projectInternalsVisibleTo = project
            .Descendants("InternalsVisibleTo")
            .Select(static element => element.Attribute("Include")?.Value ?? string.Empty)
            .OrderBy(static assemblyName => assemblyName, StringComparer.Ordinal)
            .ToArray();
        var assemblyInternalsVisibleTo = coreAssembly
            .GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(static attribute => attribute.AssemblyName)
            .OrderBy(static assemblyName => assemblyName, StringComparer.Ordinal)
            .ToArray();

        string[] expectedInternalsVisibleTo =
        [
            "FormID Database Manager.Avalonia.Tests",
            "FormID Database Manager.TestUtilities",
            "FormID Database Manager.Tests"
        ];
        Assert.Equal(expectedInternalsVisibleTo, projectInternalsVisibleTo);
        Assert.Equal(expectedInternalsVisibleTo, assemblyInternalsVisibleTo);
    }

    /// <summary>
    ///     Verifies that desktop shells can only read the complete Game Context projection, its stable directory
    ///     collection, the filtered Plugin collection, and the Workflow Activity channel derived from the two projected
    ///     activity facts.
    /// </summary>
    /// <param name="propertyName">The projected property whose public shape is verified.</param>
    /// <remarks>
    ///     The progress properties are pinned here for the same reason the Game Context ones are: a public setter would
    ///     let a third writer back onto the progress channel and reintroduce the collision the precedence rule removes.
    ///     The Message Lists are pinned because the ViewModel owns them (ADR-0014): a setter would let a consumer replace
    ///     a list and bypass <c>AddMessage</c> and <c>ClearMessageLists</c>.
    /// </remarks>
    [Theory]
    [InlineData(nameof(MainWindowViewModel.SelectedGame))]
    [InlineData(nameof(MainWindowViewModel.GameDirectory))]
    [InlineData(nameof(MainWindowViewModel.SelectedDetectedDirectory))]
    [InlineData(nameof(MainWindowViewModel.AdvancedMode))]
    [InlineData(nameof(MainWindowViewModel.DetectedDirectories))]
    [InlineData(nameof(MainWindowViewModel.FilteredPlugins))]
    [InlineData(nameof(MainWindowViewModel.ProgressStatus))]
    [InlineData(nameof(MainWindowViewModel.ProgressValue))]
    [InlineData(nameof(MainWindowViewModel.IsProgressVisible))]
    [InlineData(nameof(MainWindowViewModel.ProcessButtonText))]
    [InlineData(nameof(MainWindowViewModel.ErrorMessages))]
    [InlineData(nameof(MainWindowViewModel.WarningMessages))]
    [InlineData(nameof(MainWindowViewModel.InformationMessages))]
    public void ProjectedProperties_PublicContract_ExposeGettersWithoutConsumerAccessibleSetters(string propertyName)
    {
        var property = Assert.Single(
            typeof(MainWindowViewModel).GetProperties(),
            candidate => candidate.Name == propertyName);

        Assert.NotNull(property.GetMethod);
        Assert.True(property.GetMethod.IsPublic);
        // Reflection includes private accessors, which let the ViewModel apply projections without exposing a writer.
        Assert.True(property.SetMethod is null or { IsPrivate: true });
    }

    /// <summary>
    ///     Verifies that <see cref="MainWindowViewModel" /> exposes public setters strictly for its closed set of
    ///     interactive run-input properties (<see cref="MainWindowViewModel.DryRun" />,
    ///     <see cref="MainWindowViewModel.PluginFilter" />, and <see cref="MainWindowViewModel.UpdateMode" />), while
    ///     <see cref="MainWindowViewModel.DatabasePath" /> and <see cref="MainWindowViewModel.FormIdListPath" /> expose
    ///     public getters with <c>internal</c> setters so desktop shells can only read and bind them one-way (ADR-0017).
    /// </summary>
    [Fact]
    public void MainWindowViewModel_WritableShellSeam_AllowsOnlyInteractiveInputPublicSettersAndInternalPathSetters()
    {
        var publicProperties = typeof(MainWindowViewModel)
            .GetProperties(BindingFlags.Instance | BindingFlags.Public);

        var publicSettableProperties = publicProperties
            .Where(static property => property.SetMethod is { IsPublic: true })
            .Select(static property => property.Name)
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();

        string[] expectedPublicSettableProperties =
        [
            nameof(MainWindowViewModel.DryRun),
            nameof(MainWindowViewModel.PluginFilter),
            nameof(MainWindowViewModel.UpdateMode)
        ];
        Assert.Equal(expectedPublicSettableProperties, publicSettableProperties);

        string[] expectedInternalSetterPathProperties =
        [
            nameof(MainWindowViewModel.DatabasePath),
            nameof(MainWindowViewModel.FormIdListPath)
        ];
        foreach (var propertyName in expectedInternalSetterPathProperties)
        {
            var property = Assert.Single(publicProperties, candidate => candidate.Name == propertyName);
            Assert.NotNull(property.GetMethod);
            Assert.True(property.GetMethod.IsPublic);
            Assert.NotNull(property.SetMethod);
            Assert.True(property.SetMethod.IsAssembly);
        }
    }

    /// <summary>
    ///     Verifies that consumer-bound <see cref="PluginListItem" /> properties expose public getters without
    ///     consumer-accessible setters, so compiled bindings reject accidental two-way writes at compile time while
    ///     preserving <see cref="PluginListItem.MembershipVersion" />'s <c>init</c>-only contract (ADR-0017).
    /// </summary>
    /// <param name="propertyName">The projected item property whose public shape is verified.</param>
    [Theory]
    [InlineData(nameof(PluginListItem.Name))]
    [InlineData(nameof(PluginListItem.IsSelected))]
    public void PluginListItemProjectedProperties_PublicContract_ExposeGettersWithoutConsumerAccessibleSetters(
        string propertyName)
    {
        var property = Assert.Single(
            typeof(PluginListItem).GetProperties(),
            candidate => candidate.Name == propertyName);

        Assert.NotNull(property.GetMethod);
        Assert.True(property.GetMethod.IsPublic);
        // Internal setters let Core and test assemblies project items while desktop shells can only read them.
        Assert.True(property.SetMethod is null or { IsPublic: false });
    }

    /// <summary>
    ///     Verifies that <see cref="PluginListItem.MembershipVersion" /> keeps its public <c>long</c> getter and
    ///     <c>init</c>-only setter (ADR-0017).
    /// </summary>
    [Fact]
    public void PluginListItemMembershipVersion_PublicContract_PreservesInitOnlyLongProperty()
    {
        var property = Assert.Single(
            typeof(PluginListItem).GetProperties(),
            candidate => candidate.Name == nameof(PluginListItem.MembershipVersion));

        Assert.Equal(typeof(long), property.PropertyType);
        Assert.NotNull(property.GetMethod);
        Assert.True(property.GetMethod.IsPublic);
        Assert.NotNull(property.SetMethod);
        Assert.True(property.SetMethod.IsPublic);
        Assert.Contains(typeof(IsExternalInit), property.SetMethod.ReturnParameter.GetRequiredCustomModifiers());
    }

    /// <summary>
    ///     Verifies that each Message List is exposed as a read-only collection, so no consumer can append to, clear, or
    ///     replace it except through the ViewModel's Message List operations (ADR-0014).
    /// </summary>
    /// <param name="propertyName">The Message List property whose public type is verified.</param>
    [Theory]
    [InlineData(nameof(MainWindowViewModel.ErrorMessages))]
    [InlineData(nameof(MainWindowViewModel.WarningMessages))]
    [InlineData(nameof(MainWindowViewModel.InformationMessages))]
    public void MessageLists_PublicContract_AreReadOnlyObservableCollectionsOfString(string propertyName)
    {
        var property = Assert.Single(
            typeof(MainWindowViewModel).GetProperties(),
            candidate => candidate.Name == propertyName);

        Assert.Equal(typeof(ReadOnlyObservableCollection<string>), property.PropertyType);
    }

    /// <summary>
    ///     Verifies that production SQLite ownership remains inside the FormID Record Store.
    /// </summary>
    [Fact]
    public void ProductionSources_SqliteOwnership_RemainsInsideFormIdRecordStore()
    {
        var repositoryRoot = FindRepositoryRoot();

        var productionSqliteOwners = GetProductionProjectDirectories(repositoryRoot)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            .Where(path => !IsBuildOutput(path))
            .Where(path => File.ReadAllText(path).Contains("Microsoft.Data.Sqlite", StringComparison.Ordinal))
            .Select(path => Path.GetRelativePath(repositoryRoot, path))
            .OrderBy(static path => path, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[] { Path.Combine("FormID Database Manager.Core", "Services", "FormIdRecordStore.cs") },
            productionSqliteOwners);
    }

    /// <summary>
    ///     Verifies that the User Workflow's production composition is the only Core source that reads the local
    ///     application data directory, so the default database root is resolved once and injected everywhere else.
    /// </summary>
    [Fact]
    public void CoreSources_DefaultDatabaseRoot_IsResolvedOnlyByUserWorkflowComposition()
    {
        var coreProjectDirectory = GetCoreProjectDirectory();

        var localApplicationDataReaders = Directory
            .EnumerateFiles(coreProjectDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .Where(path => File.ReadAllText(path).Contains("LocalApplicationData", StringComparison.Ordinal))
            .Select(path => Path.GetRelativePath(coreProjectDirectory, path))
            .ToArray();

        Assert.Equal(new[] { Path.Combine("Services", "UserWorkflow.cs") }, localApplicationDataReaders);
    }

    /// <summary>
    ///     Verifies that the Processing Run progress vocabulary is the exact closed six-case set — with no failure case
    ///     and with <see cref="OpeningFormIdText" /> as an explicit case alongside <see cref="ImportingFormIdText" />'s
    ///     counter fields (ADR-0007).
    /// </summary>
    [Fact]
    public void ProcessingRunProgress_ClosedVocabulary_ContainsOnlyTheSixLiveCases()
    {
        var progressCases = typeof(ProcessingRunProgress).Assembly.GetTypes()
            .Where(static type => type.IsSubclassOf(typeof(ProcessingRunProgress)))
            .Select(static type => type.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var importingParameters = typeof(ImportingFormIdText).GetConstructors()
            .Select(static constructor => constructor.GetParameters())
            .Single(static parameters => parameters.All(static parameter => parameter.ParameterType == typeof(long)))
            .Select(static parameter => parameter.Name!)
            .ToArray();

        Assert.Equal(
            [
                nameof(ImportedFormIdText),
                nameof(ImportingFormIdText),
                nameof(ImportingFormIdTextPlugin),
                nameof(IngestingPlugin),
                nameof(OpeningFormIdText),
                nameof(PreparingLoadOrder)
            ],
            progressCases);
        Assert.Equal(["RecordCount", "BytesRead", "TotalBytes"], importingParameters);
        Assert.DoesNotContain(
            typeof(OpeningFormIdText).GetProperties(),
            static property => property.DeclaringType == typeof(OpeningFormIdText));
    }

    /// <summary>
    ///     Verifies that neither the User Workflow, its run sink adapter, nor Processing Run Control catches
    ///     <see cref="UnresolvableMasterException" /> separately: <c>ProcessingRunPresentation</c> alone decides which
    ///     run failure is rendered unwrapped (ADR-0006, ADR-0012).
    /// </summary>
    /// <param name="sourceFileName">The Core service source that reports run failures.</param>
    [Theory]
    [InlineData("UserWorkflow.cs")]
    [InlineData("ViewModelProcessingRunControlSink.cs")]
    [InlineData("ProcessingRunControl.cs")]
    public void RunReporters_UnresolvableMasterFailure_IsNotCaughtOutsideProcessingRunPresentation(string sourceFileName)
    {
        var source = File.ReadAllText(Path.Combine(GetCoreProjectDirectory(), "Services", sourceFileName));

        Assert.DoesNotMatch(@"catch\s*\(\s*UnresolvableMasterException\b", source);
    }

    /// <summary>
    ///     Verifies that non-Presentation workflow, run, and ingestion sources contain no unexpected string literals
    ///     outside exception constructors and each file's closed allowlist (ADR-0007, ADR-0010, ADR-0012, ADR-0013,
    ///     ADR-0017).
    /// </summary>
    /// <param name="sourceFileName">The Core service source file to scan.</param>
    /// <param name="permittedLiterals">The closed set of non-exception string literals permitted in that file.</param>
    /// <param name="hasExceptionDiagnostics">
    ///     Whether the file contains at least one exception-constructor diagnostic literal to guard the scanner.
    /// </param>
    /// <remarks>
    ///     Closing the permitted set per file replaces retired-sentence denylists: any new literal fails until a
    ///     reviewer decides whether it is user-facing wording (which belongs in Presentation) or earns a place in the
    ///     file's allowlist. Literals passed straight to exception constructors are diagnostic text for programming
    ///     errors rather than user-facing prose.
    /// </remarks>
    [Theory]
    [MemberData(nameof(NonPresentationStringLiteralAllowlists))]
    public void NonPresentationWorkflowSources_StringLiterals_StayWithinClosedAllowlist(
        string sourceFileName,
        string[] permittedLiterals,
        bool hasExceptionDiagnostics)
    {
        var source = File.ReadAllText(Path.Combine(GetCoreProjectDirectory(), "Services", sourceFileName));

        var literals = SourceStringLiterals.Extract(source);
        var unexpectedLiterals = literals
            .Where(static literal => !literal.IsExceptionArgument)
            .Select(static literal => literal.Text)
            .Where(text => !permittedLiterals.Contains(text, StringComparer.Ordinal))
            .ToArray();

        if (hasExceptionDiagnostics)
        {
            // Guards the guard: the module's own exception diagnostics prove the scanner still reads this file.
            Assert.Contains(literals, static literal => literal.IsExceptionArgument);
        }

        Assert.Empty(unexpectedLiterals);
    }

    /// <summary>
    ///     Verifies the literal scanner the closed-allowlist guard depends on, so that guard cannot pass because the
    ///     scanner stopped seeing literals.
    /// </summary>
    [Fact]
    public void SourceStringLiterals_MixedSource_FindsEveryLiteralOutsideComments()
    {
        const string source =
            "// \"in a line comment\"\n" +
            "/* \"in a block comment\" */\n" +
            "private const string Folder = \"Databases\";\n" +
            "var quote = '\"';\n" +
            "var path = $\"{Table(\"inner\")}.db\";\n" +
            "var verbatim = @\"C:\\Games \"\"quoted\"\"\";\n" +
            "var refusal = \"No plugins selected\";\n" +
            "throw new ArgumentException(\"Bad directory.\", nameof(path));\n";

        var literals = SourceStringLiterals.Extract(source);

        Assert.Equal(
            [
                ("Databases", false),
                ("inner", false),
                (".db", false),
                (@"C:\Games ""quoted""", false),
                ("No plugins selected", false),
                ("Bad directory.", true)
            ],
            literals.Select(static literal => (literal.Text, literal.IsExceptionArgument)));
    }

    /// <summary>
    ///     Verifies that Processing Run Control reads no Game Context, Plugin List, or ViewModel: it takes inputs the
    ///     User Workflow already captured and reports through its sink (ADR-0012).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Issue #105, under parent #102. Two checks, because either alone has a gap. Reflection over every field of
    ///         the module and its nested types shows it holds none of them. The source text, comments included, shows it
    ///         names none of them, so it cannot reach one through a parameter or a static either.
    ///     </para>
    ///     <para>
    ///         The text search is on whole type names. The captured inputs legitimately carry a
    ///         <c>PluginListConfirmation</c>, which is a value answered from one Plugin List snapshot, so "PluginList"
    ///         as a prefix cannot be forbidden; <see cref="ActivityProjection" /> lives in
    ///         <c>FormID_Database_Manager.Services</c>, so the <c>ViewModels</c> namespace is forbidden too.
    ///     </para>
    /// </remarks>
    [Fact]
    public void ProcessingRunControl_References_NoGameContextPluginListOrViewModel()
    {
        Type[] forbiddenTypes =
        [
            typeof(GameContext),
            typeof(PluginList),
            typeof(PluginListPresentationAdapter),
            typeof(MainWindowViewModel),
            typeof(UserWorkflow)
        ];
        const BindingFlags allFields = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                                       BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var fieldTypes = new[] { typeof(ProcessingRunControl) }
            .Concat(typeof(ProcessingRunControl).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            .SelectMany(type => type.GetFields(allFields))
            .Select(static field => field.FieldType)
            .ToArray();
        var controlSource = File.ReadAllText(
            Path.Combine(GetCoreProjectDirectory(), "Services", "ProcessingRunControl.cs"));
        var viewModelNamespace = typeof(MainWindowViewModel).Namespace!;

        // Guards the guard: if reflection stopped finding fields, the field assertion would pass vacuously.
        Assert.Contains(typeof(IProcessingRunExecutor), fieldTypes);
        Assert.Empty(fieldTypes.Intersect(forbiddenTypes));
        var namedTypes = forbiddenTypes
            .Select(static type => type.Name)
            .Append(viewModelNamespace.Split('.')[^1])
            .Where(name => Regex.IsMatch(controlSource, $@"\b{Regex.Escape(name)}\b"))
            .ToArray();
        Assert.Empty(namedTypes);
        Assert.DoesNotContain(viewModelNamespace, controlSource, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Verifies that neither Processing Run Control nor Processing Run Presentation references the
    ///     <c>FormID_Database_Manager.ViewModels</c> namespace or <see cref="MainWindowViewModel" /> now that
    ///     <see cref="ActivityProjection" /> lives in <c>FormID_Database_Manager.Services</c> (ADR-0007, ADR-0012).
    /// </summary>
    /// <param name="sourceFileName">The Core service source that must remain free of ViewModels references.</param>
    [Theory]
    [InlineData("ProcessingRunControl.cs")]
    [InlineData("ProcessingRunPresentation.cs")]
    public void ProcessingRunControlAndPresentation_ViewModelsNamespace_IsNotReferenced(string sourceFileName)
    {
        var source = File.ReadAllText(Path.Combine(GetCoreProjectDirectory(), "Services", sourceFileName));
        var viewModelNamespace = typeof(MainWindowViewModel).Namespace!;
        var forbiddenNames = new[] { nameof(MainWindowViewModel), viewModelNamespace.Split('.')[^1] };

        Assert.Equal("ViewModels", forbiddenNames[1]);
        Assert.Equal(typeof(ProcessingRunPresentation).Namespace, typeof(ActivityProjection).Namespace);
        Assert.DoesNotContain(viewModelNamespace, source, StringComparison.Ordinal);
        var referencedNames = forbiddenNames
            .Where(name => Regex.IsMatch(source, $@"\b{Regex.Escape(name)}\b"))
            .ToArray();

        Assert.Empty(referencedNames);
    }

    /// <summary>
    ///     Verifies that the User Workflow reaches Game Installation resolution only through the Game Context it
    ///     composes: it keeps no reference to <c>GameInstallations</c> and calls none of its members (ADR-0011).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The pin is semantic rather than a bare text search for the type name. The User Workflow constructs the
    ///         Game Context, so its internal constructor still receives <c>GameInstallations</c> and <c>Create</c>
    ///         still builds the production one, and both hand it straight to <c>new GameContext(...)</c>. What would
    ///         put resolution back in the workflow is holding the module or calling into it, so that is what is
    ///         forbidden: no instance field of that type, checked by reflection, and no call to detection, location or
    ///         canonicalization, checked in the source text.
    ///     </para>
    ///     <para>
    ///         Taking a pre-built Game Context instead would have changed where the Game Context is constructed, and
    ///         taking only the installation probe would have hidden the dependency without removing it.
    ///     </para>
    /// </remarks>
    [Fact]
    public void UserWorkflow_GameInstallationResolution_IsReachedOnlyThroughTheGameContext()
    {
        const BindingFlags instanceFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var fieldTypes = typeof(UserWorkflow).GetFields(instanceFields).Select(static field => field.FieldType).ToArray();
        var userWorkflowSource = File.ReadAllText(Path.Combine(GetCoreProjectDirectory(), "Services", "UserWorkflow.cs"));

        Assert.DoesNotContain(typeof(GameInstallations), fieldTypes);
        Assert.Contains(typeof(GameContext), fieldTypes);
        foreach (var resolutionCall in new[] { ".Detect(", ".GetInstalledDirectories(", "CanonicalizeDataDirectory(" })
        {
            Assert.DoesNotContain(resolutionCall, userWorkflowSource, StringComparison.Ordinal);
        }
    }

    /// <summary>
    ///     Verifies that the Game Context references no Processing Run type: it decides which Plugin List can be loaded,
    ///     and the User Workflow alone captures that for Processing Run Control, which admits and runs (ADR-0011,
    ///     ADR-0012).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The run types are not listed by hand. Every Core type whose name contains the word "Run" — a "Run"
    ///         followed by an upper-case letter or nothing, so <c>ProcessingRunAdmission</c>, <c>AdmittedRun</c> and
    ///         <c>ProcessingRunControl</c> count — is found by reflection, so a new run type is covered the day it is
    ///         added.
    ///     </para>
    ///     <para>
    ///         The check is on raw source text, comments included, because a <c>cref</c> in a doc comment is a
    ///         reference too. The Game Context's own <c>Task.Run</c> is a method, not a type, and is not matched.
    ///     </para>
    /// </remarks>
    [Fact]
    public void GameContextSource_ProcessingRunTypes_AreNotReferenced()
    {
        var runTypeNames = typeof(GameContext).Assembly.GetTypes()
            .Select(static type => type.Name.Split('`')[0])
            .Where(static name => !name.Contains('<', StringComparison.Ordinal))
            .Where(static name => Regex.IsMatch(name, "Run(?![a-z])"))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var gameContextSource = File.ReadAllText(Path.Combine(GetCoreProjectDirectory(), "Services", "GameContext.cs"));

        // Guards the guard: if reflection stopped finding run types, the assertion below would pass vacuously.
        Assert.Contains(nameof(ProcessingRunAdmission), runTypeNames);
        Assert.Contains(nameof(ProcessingRunControl), runTypeNames);
        var referencedRunTypes = runTypeNames
            .Where(name => Regex.IsMatch(gameContextSource, $@"\b{Regex.Escape(name)}\b"))
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(referencedRunTypes);
    }

    /// <summary>
    ///     Verifies that the Game Context sink adapter is the only Core writer of the ViewModel's Game Context
    ///     projection: the Game Context reports its state to a sink, and the adapter the User Workflow composes writes
    ///     it (ADR-0013, ADR-0014).
    /// </summary>
    /// <remarks>
    ///     The ViewModel's own file defines the member and is the other legitimate mention. Tests call it directly to
    ///     exercise the ViewModel, which is why only Core sources are scanned. Issue #116, under parent #114, moved the
    ///     write out of <c>GameContext.cs</c>, and issue #120, under parent #118, moved the adapter out of
    ///     <c>UserWorkflow.cs</c> into its own file.
    /// </remarks>
    [Fact]
    public void CoreSources_GameContextProjection_IsWrittenOnlyByTheGameContextSinkAdapter()
    {
        var projectionWriters = Directory
            .EnumerateFiles(GetCoreProjectDirectory(), "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .Where(path => File.ReadAllText(path).Contains("ApplyGameContextProjection(", StringComparison.Ordinal))
            .Select(path => Path.GetFileName(path))
            .OrderBy(static fileName => fileName, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["MainWindowViewModel.cs", "ViewModelGameContextSink.cs"], projectionWriters);
    }

    /// <summary>
    ///     Verifies that the Game Context references neither <see cref="MainWindowViewModel" /> nor the ViewModels
    ///     namespace: it reports to a sink whose adapter the User Workflow composes, and writes nothing itself
    ///     (ADR-0013, ADR-0014).
    /// </summary>
    /// <remarks>
    ///     Issue #116, under parent #114. The check is on raw source text, comments included, as
    ///     <see cref="GameContextSource_ProcessingRunTypes_AreNotReferenced" /> is, because a <c>cref</c> or a
    ///     <c>using</c> directive is a reference too. Both names are matched as whole words, so the module's prose may
    ///     still say "ViewModel" when it explains what the sink's adapter does with a report.
    /// </remarks>
    [Fact]
    public void GameContextSource_ViewModel_IsNotReferenced()
    {
        var gameContextSource = File.ReadAllText(Path.Combine(GetCoreProjectDirectory(), "Services", "GameContext.cs"));
        var viewModelNamespace = typeof(MainWindowViewModel).Namespace!;
        var forbiddenNames = new[] { nameof(MainWindowViewModel), viewModelNamespace.Split('.')[^1] };

        // Guards the guard: the names are taken from the type, so a rename cannot leave this test searching for a ghost.
        Assert.Equal("ViewModels", forbiddenNames[1]);
        var referencedNames = forbiddenNames
            .Where(name => Regex.IsMatch(gameContextSource, $@"\b{Regex.Escape(name)}\b"))
            .ToArray();

        Assert.Empty(referencedNames);
    }

    /// <summary>
    ///     Verifies that the game-root-or-Data rule reaches a Processing Run only through the Plugin List Source.
    /// </summary>
    /// <remarks>
    ///     ADR-0002, as amended by ADR-0010 and ADR-0011. <c>GameInstallations</c> owns the rule and calls it from
    ///     detection, and <c>PluginListSource.Create</c> is the one place a run's Data directory is decided. The Game
    ///     Context makes that decision when it adopts a directory, as pinned by
    ///     <see cref="ProductionSources_PluginListSourceCreation_HappensOnlyInTheGameContext" />. Admission, the
    ///     executor, the run and Plugin Ingestion read <c>PluginListSource.DataDirectory</c> from the captured source
    ///     and the request instead of deciding it again, so a second caller anywhere in Core is a second place the run's
    ///     Data directory could diverge.
    /// </remarks>
    [Fact]
    public void CoreSources_GameRootOrDataRule_ReachesARunOnlyThroughThePluginListSource()
    {
        var canonicalizationCallers = Directory
            .EnumerateFiles(GetCoreProjectDirectory(), "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .Where(path => File.ReadAllText(path).Contains("CanonicalizeDataDirectory(", StringComparison.Ordinal))
            .Select(path => Path.GetFileName(path))
            .OrderBy(static fileName => fileName, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["GameInstallations.cs", "PluginListSource.cs"], canonicalizationCallers);
    }

    /// <summary>
    ///     Verifies that the Game Context is the only production code that builds a Plugin List Source, so there is one
    ///     notion of "same directory" and an unusable directory is refused at the one moment it is picked (ADR-0011).
    /// </summary>
    /// <remarks>
    ///     Processing Run Admission used to build a second source from a captured raw directory, which gave it an
    ///     exception mode for a malformed one. It now compares the Game Context's own source, so any other production
    ///     caller would bring that second, later validation back. Tests build sources directly and are not scanned.
    /// </remarks>
    [Fact]
    public void ProductionSources_PluginListSourceCreation_HappensOnlyInTheGameContext()
    {
        var repositoryRoot = FindRepositoryRoot();
        var sourceCreators = GetProductionProjectDirectories(repositoryRoot)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            .Where(path => !IsBuildOutput(path))
            .Where(path => File.ReadAllText(path).Contains("PluginListSource.Create(", StringComparison.Ordinal))
            .Select(path => Path.GetRelativePath(repositoryRoot, path))
            .OrderBy(static path => path, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal([Path.Combine("FormID Database Manager.Core", "Services", "GameContext.cs")], sourceCreators);
    }

    /// <summary>
    ///     Verifies the selected-Plugin dependency direction: Processing Run owns the complete Store session, while
    ///     Plugin Ingestion borrows only Plugin-write behavior and owns its read-side adapters.
    /// </summary>
    [Fact]
    public void CoreServices_SelectedPluginOwnership_KeepsAdaptersAndStoreLifecycleOnTheirOwningSides()
    {
        var servicesDirectory = Path.Combine(GetCoreProjectDirectory(), "Services");
        var processingRunSource = File.ReadAllText(Path.Combine(servicesDirectory, "ProcessingRun.cs"));
        var pluginIngestionSource = File.ReadAllText(Path.Combine(servicesDirectory, "PluginIngestion.cs"));
        var ingestionMethods = typeof(IPluginIngestion).GetMethods();
        var ingestionOperation = Assert.Single(
            ingestionMethods,
            method => method.Name == nameof(IPluginIngestion.IngestAsync));
        var planningOperation = Assert.Single(
            ingestionMethods,
            method => method.Name == nameof(IPluginIngestion.PlanAsync));
        var pluginWriterType = typeof(IPluginFormIdRecordWriter);

        Assert.All(ingestionMethods, method =>
            Assert.Equal(typeof(PluginProcessingRunRequest), method.GetParameters()[0].ParameterType));
        Assert.Contains(
            ingestionOperation.GetParameters(),
            parameter => parameter.ParameterType == pluginWriterType);
        Assert.DoesNotContain(
            ingestionOperation.GetParameters(),
            parameter => parameter.ParameterType == typeof(IFormIdRecordStoreSession));
        Assert.DoesNotContain(
            planningOperation.GetParameters(),
            parameter => parameter.ParameterType == typeof(IFormIdRecordStoreSession));

        Assert.DoesNotContain("IGameLoadOrders", processingRunSource, StringComparison.Ordinal);
        Assert.DoesNotContain("GameLoadOrders", processingRunSource, StringComparison.Ordinal);
        Assert.DoesNotContain("IPluginReader", processingRunSource, StringComparison.Ordinal);
        Assert.DoesNotContain("MutagenPluginReader", processingRunSource, StringComparison.Ordinal);
        Assert.DoesNotContain("CanonicalizeDataDirectory", processingRunSource, StringComparison.Ordinal);

        Assert.DoesNotContain("BinaryReadParameters", pluginIngestionSource, StringComparison.Ordinal);
        Assert.DoesNotContain("File.Exists", pluginIngestionSource, StringComparison.Ordinal);
        Assert.DoesNotContain("FormIdRecordStore.OpenAsync", pluginIngestionSource, StringComparison.Ordinal);
        Assert.DoesNotContain("OptimizeAsync(", pluginIngestionSource, StringComparison.Ordinal);
        Assert.DoesNotContain("DisposeAsync(", pluginIngestionSource, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Verifies that only the six designated Core adapter files may reference Mutagen sub-namespaces beyond
    ///     <c>Mutagen.Bethesda</c> (<c>GameRelease</c>) or <c>Loqui</c> (ADR-0015, ADR-0017).
    /// </summary>
    [Fact]
    public void CoreSources_MutagenSubNamespacesAndLoqui_AreRestrictedToAdapterAllowlist()
    {
        var coreProjectDirectory = GetCoreProjectDirectory();
        string[] allowedFiles =
        [
            Path.Combine("Services", "EntryExtraction.cs"),
            Path.Combine("Services", "GameInstallationProbe.cs"),
            Path.Combine("Services", "GameLoadOrderEnvironment.cs"),
            Path.Combine("Services", "MutagenPluginReader.cs"),
            Path.Combine("Services", "PluginReadFailureClassifier.cs"),
            Path.Combine("Services", "SupportedGameReleases.cs")
        ];

        var matchingFiles = Directory
            .EnumerateFiles(coreProjectDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .Where(path => Regex.IsMatch(
                File.ReadAllText(path),
                @"\bMutagen\.Bethesda\.\w+|\bMutagen\.(?!Bethesda\b)\w+|\bLoqui\b",
                RegexOptions.CultureInvariant))
            .Select(path => Path.GetRelativePath(coreProjectDirectory, path))
            .OrderBy(static path => path, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(allowedFiles, matchingFiles);
    }

    /// <summary>
    ///     Verifies that Plugin Ingestion, its contracts, and the Plugin reader contract do not reference the
    ///     application's read-side helpers that live behind <see cref="IPluginReader" /> (ADR-0015, ADR-0017).
    /// </summary>
    /// <param name="sourceFileName">A Plugin Ingestion or Plugin reader contract source file.</param>
    [Theory]
    [InlineData("PluginIngestion.cs")]
    [InlineData("PluginIngestionContracts.cs")]
    [InlineData("IPluginReader.cs")]
    public void PluginReadSeamSources_BehindTheSeamHelpers_AreNotReferenced(string sourceFileName)
    {
        var source = File.ReadAllText(Path.Combine(GetCoreProjectDirectory(), "Services", sourceFileName));

        Assert.DoesNotMatch(@"\bEntryExtraction\b", source);
        Assert.DoesNotMatch(@"\bPluginReadFailureClassifier\b", source);
    }

    /// <summary>
    ///     Verifies FormID Text Ingestion has one implementation, constructed only by the User Workflow's production
    ///     composition, and that the Processing Run does not read FormID text files itself (ADR-0001).
    /// </summary>
    [Fact]
    public void CoreServices_FormIdTextIngestion_IsComposedByUserWorkflowAndOwnsTextFileReading()
    {
        var repositoryRoot = FindRepositoryRoot();
        var coreProjectDirectory = GetCoreProjectDirectory();
        var implementations = typeof(FormIdTextIngestion).Assembly
            .GetTypes()
            .Where(type => !type.IsAbstract && typeof(IFormIdTextIngestion).IsAssignableFrom(type))
            .ToArray();
        var constructingSources = GetProductionProjectDirectories(repositoryRoot)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            .Where(path => !IsBuildOutput(path))
            .Where(path => File.ReadAllText(path).Contains("new FormIdTextIngestion(", StringComparison.Ordinal))
            .Select(path => Path.GetRelativePath(repositoryRoot, path))
            .OrderBy(static path => path, StringComparer.Ordinal)
            .ToArray();
        var processingRunSource =
            File.ReadAllText(Path.Combine(coreProjectDirectory, "Services", "ProcessingRun.cs"));

        Assert.Equal([typeof(FormIdTextIngestion)], implementations);
        Assert.Equal(
            [Path.Combine("FormID Database Manager.Core", "Services", "UserWorkflow.cs")],
            constructingSources);
        Assert.All(
            ["FileInfo", "FileStream", "StreamReader"],
            fileReadingMember =>
                Assert.DoesNotContain(fileReadingMember, processingRunSource, StringComparison.Ordinal));
    }

    /// <summary>
    ///     Verifies that <see cref="UserWorkflow.Create" /> is the sole production site constructing
    ///     <see cref="ProcessingRunExecutor" /> and <see cref="PluginIngestion" /> (ADR-0017).
    /// </summary>
    /// <param name="constructionExpression">The collaborator construction call scanned across production sources.</param>
    [Theory]
    [InlineData("new ProcessingRunExecutor(")]
    [InlineData("new PluginIngestion(")]
    public void ProductionSources_ProcessingRunAndPluginIngestionComposition_HappensOnlyInUserWorkflow(
        string constructionExpression)
    {
        var repositoryRoot = FindRepositoryRoot();
        var constructingSources = GetProductionProjectDirectories(repositoryRoot)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            .Where(path => !IsBuildOutput(path))
            .Where(path => File.ReadAllText(path).Contains(constructionExpression, StringComparison.Ordinal))
            .Select(path => Path.GetRelativePath(repositoryRoot, path))
            .OrderBy(static path => path, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            [Path.Combine("FormID Database Manager.Core", "Services", "UserWorkflow.cs")],
            constructingSources);
    }

    /// <summary>
    ///     Pins <see cref="ProcessingRunExecutor" /> to its single internal three-dependency constructor, ensuring no
    ///     test-only parameterless constructor bypasses <see cref="UserWorkflow.Create" /> composition (ADR-0001,
    ///     ADR-0017).
    /// </summary>
    [Fact]
    public void ProcessingRunExecutor_Constructors_HasSingleInternalDependencyConstructor()
    {
        var constructors = typeof(ProcessingRunExecutor).GetConstructors(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        var constructor = Assert.Single(constructors);

        Assert.True(constructor.IsAssembly);
        Assert.Equal(
            [
                typeof(IPluginIngestion),
                typeof(IFormIdTextIngestion),
                typeof(IFormIdRecordStoreSessionOpener)
            ],
            constructor.GetParameters().Select(static parameter => parameter.ParameterType).ToArray());
    }

    /// <summary>
    ///     Verifies that FormID text file reading stays outside the FormID Record Store's sources: FormID Text
    ///     Ingestion reads the file and hands rows to the Store (ADR-0001).
    /// </summary>
    [Fact]
    public void FormIdRecordStore_FileReading_RemainsOutsideStoreSources()
    {
        var servicesDirectory = Path.Combine(GetCoreProjectDirectory(), "Services");
        string[] storeSources =
        [
            File.ReadAllText(Path.Combine(servicesDirectory, "FormIdRecordStore.cs")),
            File.ReadAllText(Path.Combine(servicesDirectory, "FormIdRecordStoreSession.cs"))
        ];

        Assert.All(storeSources, source =>
            Assert.All(
                ["FileInfo", "FileStream", "StreamReader"],
                fileReadingMember => Assert.DoesNotContain(fileReadingMember, source, StringComparison.Ordinal)));
    }

    /// <summary>
    ///     Verifies that <see cref="FormIdRecordStore" /> exposes no non-private instance surface outside
    ///     <see cref="IFormIdRecordStoreSession" /> (keeping <see cref="IFormIdTextRowWriter.WriteTextRowsAsync" />
    ///     explicit), restricts non-private static methods strictly to <see cref="FormIdRecordStore.OpenAsync" /> and
    ///     <see cref="FormIdRecordStore.RunGuardedTransactionAsync{TResult}" />, and that Core contains neither
    ///     <c>FormIdStoredRecord</c> nor <c>FormIdRecordQuery</c> (ADR-0001).
    /// </summary>
    [Fact]
    public void FormIdRecordStore_Surface_MatchesSessionInterfaceAndAllowedStaticMethods()
    {
        var storeType = typeof(FormIdRecordStore);
        var sessionType = typeof(IFormIdRecordStoreSession);
        var sessionInterfaces = new[] { sessionType }
            .Concat(sessionType.GetInterfaces())
            .Distinct()
            .OrderBy(static iface => iface.FullName, StringComparer.Ordinal)
            .ToArray();
        var implementedInterfaces = storeType
            .GetInterfaces()
            .OrderBy(static iface => iface.FullName, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(sessionInterfaces, implementedInterfaces);

        var sessionTargetMethods = sessionInterfaces
            .SelectMany(iface => storeType.GetInterfaceMap(iface).TargetMethods)
            .Distinct()
            .ToArray();
        var expectedNonPrivateInstanceMethods = sessionTargetMethods
            .Where(static method => !method.IsPrivate)
            .OrderBy(static method => method.Name, StringComparer.Ordinal)
            .ThenBy(static method => method.ToString(), StringComparer.Ordinal)
            .ToArray();
        var actualNonPrivateInstanceMethods = storeType
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(static method => !method.IsPrivate)
            .OrderBy(static method => method.Name, StringComparer.Ordinal)
            .ThenBy(static method => method.ToString(), StringComparer.Ordinal)
            .ToArray();

        // Guards the guard: confirm the session hierarchy still maps the expected write and lifecycle methods.
        Assert.Equal(
            [
                nameof(IAsyncDisposable.DisposeAsync),
                nameof(IFormIdRecordStoreSession.OptimizeAsync),
                nameof(IPluginFormIdRecordWriter.WritePluginAsync)
            ],
            expectedNonPrivateInstanceMethods.Select(static method => method.Name).ToArray());
        Assert.Equal(expectedNonPrivateInstanceMethods, actualNonPrivateInstanceMethods);

        // Explicit interface implementation compiles as private so callers reach text-row writes only via the role.
        var textRowWriterTarget = Assert.Single(storeType.GetInterfaceMap(typeof(IFormIdTextRowWriter)).TargetMethods);
        Assert.True(textRowWriterTarget.IsPrivate);

        const BindingFlags allDeclaredMembers = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                                                BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        Assert.DoesNotContain(storeType.GetConstructors(allDeclaredMembers), static ctor => !ctor.IsPrivate);
        Assert.DoesNotContain(
            storeType.GetProperties(allDeclaredMembers),
            static prop => prop.GetMethod is { IsPrivate: false } || prop.SetMethod is { IsPrivate: false });
        Assert.DoesNotContain(
            storeType.GetEvents(allDeclaredMembers),
            static evt => evt.AddMethod is { IsPrivate: false } || evt.RemoveMethod is { IsPrivate: false });
        Assert.DoesNotContain(storeType.GetFields(allDeclaredMembers), static field => !field.IsPrivate);

        var nonPrivateStaticMethods = storeType
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(static method => !method.IsPrivate)
            .OrderBy(static method => method.Name, StringComparer.Ordinal)
            .ThenBy(static method => method.ToString(), StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            [
                nameof(FormIdRecordStore.OpenAsync),
                nameof(FormIdRecordStore.RunGuardedTransactionAsync)
            ],
            nonPrivateStaticMethods.Select(static method => method.Name).ToArray());
        Assert.True(nonPrivateStaticMethods[0].IsPublic);
        Assert.True(nonPrivateStaticMethods[1].IsAssembly);

        // Narrow Store-boundary exception to ADR-0017's retired-tombstone rule (ADR-0001, #186).
        Assert.DoesNotContain(
            storeType.Assembly.GetTypes(),
            static type => type.Name is "FormIdStoredRecord" or "FormIdRecordQuery");
    }

    /// <summary>
    ///     Verifies the Core assembly exposes only the single aggregate Plugin Ingestion implementation.
    /// </summary>
    [Fact]
    public void CoreAssembly_PluginIngestionContract_HasOneProductionImplementation()
    {
        var coreAssembly = typeof(PluginIngestion).Assembly;
        var contractType = typeof(IPluginIngestion);
        var implementations = coreAssembly
            .GetTypes()
            .Where(type => !type.IsAbstract && contractType.IsAssignableFrom(type))
            .ToArray();

        Assert.Equal([typeof(PluginIngestion)], implementations);
    }

    /// <summary>
    ///     Verifies <see cref="MainWindowViewModel.FilteredPlugins" /> is the sole public read-only Plugin collection
    ///     (without a consumer-accessible setter), <see cref="MainWindowViewModel.Plugins" /> is an internal read-only
    ///     collection, and no public method accepts a mutable plugin collection (ADR-0017).
    /// </summary>
    [Fact]
    public void MainWindowViewModel_PluginsContract_ExposesOnlyReadOnlyCollection()
    {
        var filteredPluginsProperty = typeof(MainWindowViewModel)
            .GetProperty(nameof(MainWindowViewModel.FilteredPlugins), BindingFlags.Instance | BindingFlags.Public);
        Assert.NotNull(filteredPluginsProperty);
        Assert.Equal(typeof(ReadOnlyObservableCollection<PluginListItem>), filteredPluginsProperty.PropertyType);
        Assert.NotNull(filteredPluginsProperty.GetMethod);
        Assert.True(filteredPluginsProperty.GetMethod.IsPublic);
        Assert.True(filteredPluginsProperty.SetMethod is null or { IsPrivate: true });

        Assert.Null(typeof(MainWindowViewModel)
            .GetProperty(nameof(MainWindowViewModel.Plugins), BindingFlags.Instance | BindingFlags.Public));

        var pluginsProperty = typeof(MainWindowViewModel)
            .GetProperty(nameof(MainWindowViewModel.Plugins), BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(pluginsProperty);
        Assert.Equal(typeof(IReadOnlyList<PluginListItem>), pluginsProperty.PropertyType);
        Assert.NotNull(pluginsProperty.GetMethod);
        Assert.True(pluginsProperty.GetMethod.IsAssembly);
        Assert.True(pluginsProperty.SetMethod is null or { IsPrivate: true });

        var publicMethodsWithMutablePluginCollections = typeof(MainWindowViewModel)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Where(method => method.GetParameters().Any(parameter =>
                parameter.ParameterType == typeof(ObservableCollection<PluginListItem>)))
            .Select(method => method.Name)
            .ToArray();

        Assert.Empty(publicMethodsWithMutablePluginCollections);
    }

    private static bool IsBuildOutput(string path)
    {
        return path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
                   StringComparison.OrdinalIgnoreCase)
               || path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                   StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesNamespaceOrAssemblyPrefix(string candidate, string prefix)
    {
        return candidate.Equals(prefix, StringComparison.OrdinalIgnoreCase)
               || candidate.StartsWith(prefix + ".", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Discovers every production project directory declared in <c>FormID Database Manager.slnx</c>, excluding
    ///     <c>*.Tests</c> and <c>*.TestUtilities</c> projects, so ownership scans automatically cover every desktop shell
    ///     alongside Core (ADR-0017).
    /// </summary>
    /// <param name="repositoryRoot">The repository root directory containing the solution file.</param>
    /// <returns>The normalized full directory paths of all production projects declared in the solution.</returns>
    private static string[] GetProductionProjectDirectories(string repositoryRoot)
    {
        var solutionPath = Path.Combine(repositoryRoot, "FormID Database Manager.slnx");
        var solution = XDocument.Load(solutionPath);
        var coreProjectDirectory = Path.GetFullPath(GetCoreProjectDirectory());

        var productionDirectories = solution
            .Descendants("Project")
            .Select(static element => element.Attribute("Path")?.Value)
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(static path => path!)
            .Where(static path =>
            {
                var projectName = Path.GetFileNameWithoutExtension(path);
                return !projectName.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase)
                       && !projectName.EndsWith(".TestUtilities", StringComparison.OrdinalIgnoreCase);
            })
            .Select(path => Path.GetFullPath(Path.Combine(repositoryRoot, Path.GetDirectoryName(path)!)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static directory => directory, StringComparer.Ordinal)
            .ToArray();

        Assert.Contains(
            productionDirectories,
            directory => string.Equals(directory, coreProjectDirectory, StringComparison.OrdinalIgnoreCase));
        Assert.True(
            productionDirectories.Length >= 2,
            $"Expected Core plus at least one desktop shell in {solutionPath}, but found {productionDirectories.Length}.");
        Assert.All(productionDirectories, directory => Assert.True(
            Directory.Exists(directory),
            $"Production project directory declared in {solutionPath} was not found at {directory}."));

        return productionDirectories;
    }

    private static string GetCoreProjectDirectory()
    {
        return Path.Combine(FindRepositoryRoot(), "FormID Database Manager.Core");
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

    /// <summary>
    ///     One string literal found in C# source text.
    /// </summary>
    /// <param name="Text">
    ///     The literal's text as written, with verbatim doubled quotes collapsed and interpolation holes removed.
    /// </param>
    /// <param name="IsExceptionArgument">
    ///     Whether the literal appears in the argument list of an exception constructor in its statement.
    /// </param>
    private readonly record struct SourceStringLiteral(string Text, bool IsExceptionArgument);

    /// <summary>
    ///     A deliberately small C# scanner that finds string literals outside comments, for source-text guards that
    ///     have to tell wording from code.
    /// </summary>
    /// <remarks>
    ///     It understands line and block comments, character literals, and regular, verbatim and interpolated strings,
    ///     including literals nested in an interpolation hole. It does not reduce raw string literals: their whole
    ///     content is reported as written, which can only make a guard stricter, never let wording slip past it.
    /// </remarks>
    private static class SourceStringLiterals
    {
        private static readonly Regex ExceptionConstruction = new(
            @"new\s+[\w.]*Exception\s*\(",
            RegexOptions.CultureInvariant);

        /// <summary>
        ///     Finds every string literal in <paramref name="source" />, in source order, with a nested literal
        ///     reported before the interpolated literal that contains it.
        /// </summary>
        /// <param name="source">The C# source text to scan.</param>
        /// <returns>The literals found outside comments.</returns>
        internal static IReadOnlyList<SourceStringLiteral> Extract(string source)
        {
            var literals = new List<SourceStringLiteral>();
            // The code of the current statement so far, which decides whether a literal is an exception argument.
            var statement = new StringBuilder();
            var index = 0;
            while (index < source.Length)
            {
                var current = source[index];
                var next = index + 1 < source.Length ? source[index + 1] : '\0';
                if (current == '/' && next == '/')
                {
                    var lineEnd = source.IndexOf('\n', index);
                    index = lineEnd < 0 ? source.Length : lineEnd + 1;
                }
                else if (current == '/' && next == '*')
                {
                    var commentEnd = source.IndexOf("*/", index + 2, StringComparison.Ordinal);
                    index = commentEnd < 0 ? source.Length : commentEnd + 2;
                }
                else if (current == '\'')
                {
                    index = SkipCharLiteral(source, index);
                }
                else if (TryFindStringStart(source, index, out var quoteIndex, out var interpolated, out var verbatim))
                {
                    var isExceptionArgument = ExceptionConstruction.IsMatch(statement.ToString());
                    index = ReadString(source, quoteIndex, interpolated, verbatim, isExceptionArgument, literals);
                }
                else
                {
                    if (current is ';' or '{' or '}')
                    {
                        statement.Clear();
                    }
                    else
                    {
                        statement.Append(current);
                    }

                    index++;
                }
            }

            return literals;
        }

        /// <summary>
        ///     Recognises a string literal's opening, including any <c>$</c> and <c>@</c> prefix, at
        ///     <paramref name="index" />.
        /// </summary>
        private static bool TryFindStringStart(
            string source,
            int index,
            out int quoteIndex,
            out bool interpolated,
            out bool verbatim)
        {
            interpolated = false;
            verbatim = false;
            quoteIndex = index;
            while (quoteIndex < source.Length && source[quoteIndex] is '$' or '@')
            {
                interpolated |= source[quoteIndex] == '$';
                verbatim |= source[quoteIndex] == '@';
                quoteIndex++;
            }

            return quoteIndex < source.Length && source[quoteIndex] == '"';
        }

        /// <summary>
        ///     Reads one string literal whose opening quote is at <paramref name="quoteIndex" /> and records it, after
        ///     any literal nested in one of its interpolation holes.
        /// </summary>
        /// <returns>The index just past the literal's closing quote.</returns>
        private static int ReadString(
            string source,
            int quoteIndex,
            bool interpolated,
            bool verbatim,
            bool isExceptionArgument,
            List<SourceStringLiteral> literals)
        {
            if (source.AsSpan(quoteIndex).StartsWith("\"\"\""))
            {
                return ReadRawString(source, quoteIndex, isExceptionArgument, literals);
            }

            var text = new StringBuilder();
            var index = quoteIndex + 1;
            while (index < source.Length)
            {
                var current = source[index];
                var next = index + 1 < source.Length ? source[index + 1] : '\0';
                if (current == '"' && verbatim && next == '"')
                {
                    text.Append('"');
                    index += 2;
                }
                else if (current == '"')
                {
                    index++;
                    break;
                }
                else if (current == '\\' && !verbatim)
                {
                    // An escape is kept as written; only its second character must not end the literal.
                    text.Append(current).Append(next);
                    index += 2;
                }
                else if (interpolated && current is '{' or '}' && next == current)
                {
                    text.Append(current);
                    index += 2;
                }
                else if (interpolated && current == '{')
                {
                    index = SkipInterpolationHole(source, index + 1, isExceptionArgument, literals);
                }
                else
                {
                    text.Append(current);
                    index++;
                }
            }

            literals.Add(new SourceStringLiteral(text.ToString(), isExceptionArgument));
            return index;
        }

        /// <summary>
        ///     Reads a raw string literal opened by three or more quotes and records its content as written.
        /// </summary>
        /// <returns>The index just past the closing quote run.</returns>
        private static int ReadRawString(
            string source,
            int quoteIndex,
            bool isExceptionArgument,
            List<SourceStringLiteral> literals)
        {
            var quoteCount = 0;
            while (quoteIndex + quoteCount < source.Length && source[quoteIndex + quoteCount] == '"')
            {
                quoteCount++;
            }

            var delimiter = new string('"', quoteCount);
            var contentStart = quoteIndex + quoteCount;
            var contentEnd = source.IndexOf(delimiter, contentStart, StringComparison.Ordinal);
            if (contentEnd < 0)
            {
                contentEnd = source.Length;
            }

            literals.Add(new SourceStringLiteral(source[contentStart..contentEnd], isExceptionArgument));
            return Math.Min(source.Length, contentEnd + quoteCount);
        }

        /// <summary>
        ///     Skips one interpolation hole starting just after its opening brace, recording any literal inside it.
        /// </summary>
        /// <returns>The index just past the hole's closing brace.</returns>
        private static int SkipInterpolationHole(
            string source,
            int index,
            bool isExceptionArgument,
            List<SourceStringLiteral> literals)
        {
            var depth = 1;
            while (index < source.Length)
            {
                var current = source[index];
                if (current == '\'')
                {
                    index = SkipCharLiteral(source, index);
                }
                else if (TryFindStringStart(source, index, out var quoteIndex, out var interpolated, out var verbatim))
                {
                    index = ReadString(source, quoteIndex, interpolated, verbatim, isExceptionArgument, literals);
                }
                else
                {
                    depth += current switch
                    {
                        '{' => 1,
                        '}' => -1,
                        _ => 0
                    };
                    index++;
                    if (depth == 0)
                    {
                        break;
                    }
                }
            }

            return index;
        }

        /// <summary>
        ///     Skips one character literal, so a quote character written as <c>'"'</c> does not open a string.
        /// </summary>
        /// <returns>The index just past the closing apostrophe.</returns>
        private static int SkipCharLiteral(string source, int index)
        {
            index++;
            while (index < source.Length && source[index] != '\'')
            {
                index += source[index] == '\\' ? 2 : 1;
            }

            return index + 1;
        }
    }
}
