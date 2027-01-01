using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FormID_Database_Manager.Services;
using Mutagen.Bethesda;
using Xunit;

namespace FormID_Database_Manager.Tests.Unit.Services;

public sealed class PluginIngestionContractTests
{
    /// <summary>
    ///     Requires reports to validate against the same public request accepted by Processing Run.
    /// </summary>
    [Fact]
    public void Report_Constructor_RequiresAuthoritativeProcessingRunRequest()
    {
        var constructor = Assert.Single(typeof(PluginIngestionReport).GetConstructors());
        Assert.Equal(typeof(PluginProcessingRunRequest), constructor.GetParameters()[0].ParameterType);
    }

    /// <summary>
    ///     Verifies the two operations Plugin Ingestion offers for one captured selection: doing the work, and saying
    ///     what doing it would come to.
    /// </summary>
    /// <remarks>
    ///     Issue #67 added the second. The parameter lists are pinned because their difference is the contract: doing
    ///     the work takes the Plugin-write Store role and reports progress, while planning takes neither — a plan opens
    ///     no database at all, and its output is terminal rather than transient.
    /// </remarks>
    [Fact]
    public void IPluginIngestion_TypeDefinition_IsInternalInterfaceWithOneIngestionAndOnePlanningOperation()
    {
        var interfaceType = typeof(IPluginIngestion);
        var pluginWriterType = typeof(IPluginFormIdRecordWriter);
        var ingestion = Assert.Single(interfaceType.GetMethods(), method => method.Name == "IngestAsync");
        var planning = Assert.Single(interfaceType.GetMethods(), method => method.Name == "PlanAsync");

        Assert.True(interfaceType.IsInterface);
        Assert.True(interfaceType.IsNotPublic);
        Assert.Equal(2, interfaceType.GetMethods().Length);
        Assert.Equal(typeof(Task<PluginIngestionReport>), ingestion.ReturnType);
        Assert.Collection(
            ingestion.GetParameters(),
            parameter => Assert.Equal(typeof(PluginProcessingRunRequest), parameter.ParameterType),
            parameter => Assert.Equal(pluginWriterType, parameter.ParameterType),
            parameter =>
            {
                Assert.Equal(typeof(IProgress<PluginIngestionProgress>), parameter.ParameterType);
                Assert.True(parameter.HasDefaultValue);
                Assert.Null(parameter.DefaultValue);
            },
            parameter =>
            {
                Assert.Equal(typeof(CancellationToken), parameter.ParameterType);
                Assert.True(parameter.HasDefaultValue);
            });

        Assert.Equal(typeof(Task<PluginIngestionPlan>), planning.ReturnType);
        Assert.Collection(
            planning.GetParameters(),
            parameter => Assert.Equal(typeof(PluginProcessingRunRequest), parameter.ParameterType),
            parameter =>
            {
                Assert.Equal(typeof(CancellationToken), parameter.ParameterType);
                Assert.True(parameter.HasDefaultValue);
            });
    }

    /// <summary>
    ///     Verifies Plugin Ingestion's consumer-owned Store role exposes one atomic Plugin write without carrying Store
    ///     lifetime or maintenance operations across the seam.
    /// </summary>
    [Fact]
    public void IPluginFormIdRecordWriter_TypeDefinition_IsInternalSingleOperationRoleInheritedByStoreSession()
    {
        var writerType = typeof(IPluginFormIdRecordWriter);
        var storeSessionType = typeof(IFormIdRecordStoreSession);
        var writeOperation = Assert.Single(writerType.GetMethods());

        Assert.True(writerType.IsInterface);
        Assert.True(writerType.IsNotPublic);
        Assert.Equal("WritePluginAsync", writeOperation.Name);
        Assert.Equal(typeof(Task<FormIdPluginWriteResult>), writeOperation.ReturnType);
        Assert.Collection(
            writeOperation.GetParameters(),
            parameter => Assert.Equal(typeof(string), parameter.ParameterType),
            parameter => Assert.Equal(typeof(IEnumerable<FormIdRecord>), parameter.ParameterType),
            parameter => Assert.Equal(typeof(UpdateMode), parameter.ParameterType),
            parameter =>
            {
                Assert.Equal(typeof(CancellationToken), parameter.ParameterType);
                Assert.True(parameter.HasDefaultValue);
            });
        Assert.False(typeof(IAsyncDisposable).IsAssignableFrom(writerType));
        Assert.Contains(writerType, storeSessionType.GetInterfaces());
        Assert.Contains(typeof(IAsyncDisposable), storeSessionType.GetInterfaces());
        Assert.DoesNotContain(
            storeSessionType.GetMethods(System.Reflection.BindingFlags.Instance |
                                        System.Reflection.BindingFlags.Public |
                                        System.Reflection.BindingFlags.DeclaredOnly),
            method => method.Name == "WritePluginAsync");
    }

    /// <summary>
    ///     Verifies the skip-reason hierarchy is a closed two-level union where only the two pre-enumeration reasons
    ///     can appear in a plan and <see cref="ZeroFormIdRecords" /> cannot.
    /// </summary>
    /// <remarks>
    ///     Zero FormID records cannot be known without doing the enumeration a dry run refuses to do, so the type
    ///     system excludes <see cref="ZeroFormIdRecords" /> from <see cref="PreEnumerationPluginSkipReason" />
    ///     (issue #67).
    /// </remarks>
    [Fact]
    public void PluginSkipReason_TypeDefinition_IsClosedTwoLevelInternalHierarchy()
    {
        AssertClosedInternalHierarchy(
            typeof(PluginSkipReason),
            [
                nameof(PreEnumerationPluginSkipReason),
                nameof(PluginNotPresentInLoadOrder),
                nameof(PluginFileUnavailable),
                nameof(ZeroFormIdRecords)
            ],
            typeof(PreEnumerationPluginSkipReason));
        AssertClosedInternalHierarchy(
            typeof(PreEnumerationPluginSkipReason),
            [nameof(PluginNotPresentInLoadOrder), nameof(PluginFileUnavailable)]);
        Assert.Equal(typeof(PluginSkipReason), typeof(PreEnumerationPluginSkipReason).BaseType);
        Assert.Equal(typeof(PluginSkipReason), typeof(ZeroFormIdRecords).BaseType);
        Assert.False(typeof(PreEnumerationPluginSkipReason).IsAssignableFrom(typeof(ZeroFormIdRecords)));
    }

    /// <summary>
    ///     Verifies <see cref="PluginFileUnavailable" /> retains the resolved Plugin path owned by Plugin Ingestion.
    /// </summary>
    [Fact]
    public void PluginFileUnavailable_ValidPath_PreservesResolvedPluginPath()
    {
        var pluginPath = Path.Combine(Path.GetTempPath(), "Skyrim", "Data", "Missing.esp");

        var reason = new PluginFileUnavailable(pluginPath);

        Assert.Equal(pluginPath, reason.ResolvedPluginPath);
    }

    /// <summary>
    ///     Verifies <see cref="PluginFileUnavailable" /> rejects null or blank resolved Plugin paths.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void PluginFileUnavailable_BlankResolvedPath_ThrowsArgumentException(string? resolvedPluginPath)
    {
        var exception = Assert.ThrowsAny<ArgumentException>(() => new PluginFileUnavailable(resolvedPluginPath!));

        Assert.Equal("resolvedPluginPath", exception.ParamName);
    }

    /// <summary>
    ///     Verifies a planned skip carries its typed pre-enumeration reason directly without a separate path property.
    /// </summary>
    [Fact]
    public void PlannedPluginSkip_PreEnumerationReasons_PreservesReasonWithoutResolvedPathProperty()
    {
        var pluginPath = Path.Combine(Path.GetTempPath(), "Skyrim", "Data", "Missing.esp");
        var notListed = new PluginNotPresentInLoadOrder();
        var unavailable = new PluginFileUnavailable(pluginPath);

        var absentSkip = new PlannedPluginSkip("Absent.esp", notListed);
        var unavailableSkip = new PlannedPluginSkip("Missing.esp", unavailable);

        Assert.Equal(notListed, absentSkip.Reason);
        Assert.Equal(unavailable, unavailableSkip.Reason);
        Assert.Null(typeof(PlannedPluginSkip).GetProperty("ResolvedPluginPath"));
    }

    /// <summary>
    ///     Verifies a planned skip rejects a null reason.
    /// </summary>
    [Fact]
    public void PlannedPluginSkip_NullReason_ThrowsArgumentNullException()
    {
        var exception = Assert.Throws<ArgumentNullException>(() => new PlannedPluginSkip("Absent.esp", null!));

        Assert.Equal("reason", exception.ParamName);
    }

    /// <summary>
    ///     Verifies a plan preserves its planned outcomes in order after the source collection is mutated.
    /// </summary>
    [Fact]
    public void PluginIngestionPlan_CallerMutatesSource_PreservesPlannedOrder()
    {
        var planned = new List<PlannedPlugin>
        {
            new PlannedPluginIngestion("First.esp"),
            new PlannedPluginSkip("Absent.esp", new PluginNotPresentInLoadOrder())
        };

        var plan = new PluginIngestionPlan(CreatePlanRequest("First.esp", "Absent.esp"), planned);
        planned.Reverse();

        Assert.Collection(
            plan.Plugins,
            entry => Assert.Equal("First.esp", entry.PluginName),
            entry => Assert.Equal("Absent.esp", entry.PluginName));
    }

    /// <summary>
    ///     Rejects plans that lose, add, rename, recase, or reorder the authoritative selection.
    /// </summary>
    [Theory]
    [InlineData()]
    [InlineData("First.esp")]
    [InlineData("First.esp", "Second.ESP", "Extra.esp")]
    [InlineData("Renamed.esp", "Second.ESP")]
    [InlineData("first.esp", "Second.ESP")]
    [InlineData("Second.ESP", "First.esp")]
    public void PluginIngestionPlan_EntriesDifferFromSelection_RejectsPlan(params string[] names)
    {
        var planned = names.Select(name => new PlannedPluginIngestion(name));

        var exception = Assert.Throws<ArgumentException>(() =>
            new PluginIngestionPlan(CreatePlanRequest("First.esp", "Second.ESP"), planned));

        Assert.Equal("plugins", exception.ParamName);
    }

    /// <summary>
    ///     Requires both the authoritative request and a non-null planned entry for each selection.
    /// </summary>
    [Fact]
    public void PluginIngestionPlan_NullInputs_RejectsMissingRequestCollectionOrEntry()
    {
        var request = CreatePlanRequest("First.esp");

        Assert.Equal("request", Assert.Throws<ArgumentNullException>(() =>
            new PluginIngestionPlan(null!, [new PlannedPluginIngestion("First.esp")])).ParamName);
        Assert.Equal("plugins", Assert.Throws<ArgumentNullException>(() =>
            new PluginIngestionPlan(request, null!)).ParamName);
        Assert.Equal("plugins", Assert.Throws<ArgumentException>(() =>
            new PluginIngestionPlan(request, [null!])).ParamName);
    }

    /// <summary>
    ///     Keeps only ordered planned entries after validation, so Store paths and other run facts cannot leak into a plan.
    /// </summary>
    [Fact]
    public void PluginIngestionPlan_TypeDefinition_RetainsAndExposesOnlyPlannedEntries()
    {
        var type = typeof(PluginIngestionPlan);
        var fields = type.GetFields(System.Reflection.BindingFlags.Instance |
                                    System.Reflection.BindingFlags.Public |
                                    System.Reflection.BindingFlags.NonPublic);

        Assert.Equal(typeof(System.Collections.Immutable.ImmutableArray<PlannedPlugin>), Assert.Single(fields).FieldType);
        Assert.Equal(nameof(PluginIngestionPlan.Plugins), Assert.Single(type.GetProperties()).Name);
    }

    /// <summary>
    ///     Verifies <see cref="ProcessingRunPlan" /> is a closed internal hierarchy whose Plugin plan case is
    ///     <see cref="PluginIngestionPlan" /> directly without a wrapper record.
    /// </summary>
    [Fact]
    public void ProcessingRunPlan_TypeDefinition_IsClosedInternalHierarchyWithDirectPluginIngestionPlan()
    {
        AssertClosedInternalHierarchy(
            typeof(ProcessingRunPlan),
            [nameof(FormIdTextRunPlan), nameof(PluginIngestionPlan)]);
        Assert.Equal(typeof(ProcessingRunPlan), typeof(PluginIngestionPlan).BaseType);
        Assert.Null(typeof(ProcessingRunPlan).Assembly.GetType("FormID_Database_Manager.Services.PluginRunPlan"));
    }

    /// <summary>
    ///     Verifies Processing Run construction does not expose Plugin Ingestion's Game Load Orders or Plugin reader
    ///     dependencies without pinning unrelated constructor evolution.
    /// </summary>
    [Fact]
    public void ProcessingRunExecutor_Construction_ExposesNoPluginIngestionAdapters()
    {
        var dependencyTypes = typeof(ProcessingRunExecutor)
            .GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .SelectMany(constructor => constructor.GetParameters())
            .Select(parameter => parameter.ParameterType)
            .ToArray();

        // Guards the guard: constructor inspection must see real parameters rather than passing on an empty list.
        Assert.NotEmpty(dependencyTypes);
        Assert.DoesNotContain(typeof(IGameLoadOrders), dependencyTypes);
        Assert.DoesNotContain(typeof(IPluginReader), dependencyTypes);
    }

    /// <summary>
    ///     Verifies <see cref="PluginIngestionProgress" /> is a closed internal hierarchy of exactly two cases:
    ///     preparing the load order and ingesting a selected Plugin.
    /// </summary>
    [Fact]
    public void PluginIngestionProgress_TypeDefinition_IsClosedInternalHierarchyOfTwoCases()
    {
        AssertClosedInternalHierarchy(
            typeof(PluginIngestionProgress),
            [nameof(PluginIngestionPreparingLoadOrder), nameof(PluginIngestionIngestingPlugin)]);
    }

    [Fact]
    public void PluginIngestionProgress_ValidFacts_CreatesStructuredPreparationAndCurrentPluginProgress()
    {
        var preparing = new PluginIngestionPreparingLoadOrder(3);
        var current = new PluginIngestionIngestingPlugin("Second.esp", 2, 3);

        Assert.Equal(3, preparing.TotalPluginCount);
        Assert.Equal("Second.esp", current.PluginName);
        Assert.Equal(2, current.PluginPosition);
        Assert.Equal(3, current.TotalPluginCount);
    }

    /// <summary>
    ///     Verifies <see cref="PluginIngestionPreparingLoadOrder" /> rejects non-positive total Plugin counts.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void PluginIngestionPreparingLoadOrder_NonPositiveTotalPluginCount_ThrowsArgumentOutOfRangeException(
        int totalPluginCount)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PluginIngestionPreparingLoadOrder(totalPluginCount));

        Assert.Equal("totalPluginCount", exception.ParamName);
    }

    /// <summary>
    ///     Verifies <see cref="PluginIngestionIngestingPlugin" /> rejects non-positive total Plugin counts.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void PluginIngestionIngestingPlugin_NonPositiveTotalPluginCount_ThrowsArgumentOutOfRangeException(
        int totalPluginCount)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PluginIngestionIngestingPlugin("First.esp", 1, totalPluginCount));

        Assert.Equal("totalPluginCount", exception.ParamName);
    }

    /// <summary>
    ///     Verifies <see cref="PluginIngestionIngestingPlugin" /> rejects null or blank Plugin names.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void PluginIngestionIngestingPlugin_BlankPluginName_ThrowsArgumentException(string? pluginName)
    {
        var exception = Assert.ThrowsAny<ArgumentException>(() =>
            new PluginIngestionIngestingPlugin(pluginName!, 1, 2));

        Assert.Equal("pluginName", exception.ParamName);
    }

    /// <summary>
    ///     Verifies <see cref="PluginIngestionIngestingPlugin" /> rejects one-based positions outside the selected count.
    /// </summary>
    [Theory]
    [InlineData(0, 2)]
    [InlineData(-1, 2)]
    [InlineData(3, 2)]
    public void PluginIngestionIngestingPlugin_OutOfRangePluginPosition_ThrowsArgumentOutOfRangeException(
        int pluginPosition,
        int totalPluginCount)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PluginIngestionIngestingPlugin("First.esp", pluginPosition, totalPluginCount));

        Assert.Equal("pluginPosition", exception.ParamName);
    }

    /// <summary>
    ///     Verifies <see cref="PluginIngestionOutcome" /> is a closed internal hierarchy of exactly three cases.
    /// </summary>
    [Fact]
    public void PluginIngestionOutcome_TypeDefinition_IsClosedInternalHierarchyOfThreeCases()
    {
        AssertClosedInternalHierarchy(
            typeof(PluginIngestionOutcome),
            [nameof(IngestedPlugin), nameof(SkippedPlugin), nameof(FailedPlugin)]);
        Assert.Null(typeof(FailedPlugin).GetProperty("Reason"));
    }

    [Fact]
    public void PluginOutcomes_ValidFacts_PreserveTypedClassificationAndBoundedDiagnostics()
    {
        var diagnosticDetails = new List<string>
        {
            "detail 1",
            "detail 2",
            "detail 3",
            "detail 4",
            "detail 5",
            "detail 6",
            "detail 7"
        };
        var unavailablePath = Path.Combine(Path.GetTempPath(), "Skyrim", "Data", "Skipped.esp");
        var warning = new ProcessingWarning(7, diagnosticDetails);
        var ingested = new IngestedPlugin("Ingested.esp", 42, warning);
        var skipped = new SkippedPlugin("Skipped.esp", new PluginFileUnavailable(unavailablePath));
        var failed = new FailedPlugin(
            "Failed.esp",
            new PluginReadDiagnostic(PluginReadPhase.ReadingRecords, "Invalid record data."));

        diagnosticDetails[0] = "changed";

        Assert.Equal(42, ingested.FormIdCount);
        Assert.Same(warning, ingested.Warning);
        Assert.Equal(7, warning.TotalIssueCount);
        Assert.Equal(["detail 1", "detail 2", "detail 3", "detail 4", "detail 5"], warning.DiagnosticDetails);
        Assert.Equal(2, warning.OmittedDetailCount);
        Assert.Equal(new PluginFileUnavailable(unavailablePath), skipped.Reason);
        Assert.Equal(PluginReadPhase.ReadingRecords, failed.Diagnostic.Phase);
        Assert.Equal("Invalid record data.", failed.Diagnostic.Message);
    }

    /// <summary>
    ///     Verifies <see cref="SkippedPlugin" /> accepts all three skip reasons directly and exposes no separate
    ///     resolved-path property.
    /// </summary>
    [Fact]
    public void SkippedPlugin_SkipReasons_PreservesReasonWithoutResolvedPathProperty()
    {
        var pluginPath = Path.Combine(Path.GetTempPath(), "Skyrim", "Data", "Missing.esp");
        var notListed = new PluginNotPresentInLoadOrder();
        var unavailable = new PluginFileUnavailable(pluginPath);
        var zeroRecords = new ZeroFormIdRecords();

        var absentSkip = new SkippedPlugin("Absent.esp", notListed);
        var unavailableSkip = new SkippedPlugin("Missing.esp", unavailable);
        var zeroSkip = new SkippedPlugin("Empty.esp", zeroRecords);

        Assert.Equal(notListed, absentSkip.Reason);
        Assert.Equal(unavailable, unavailableSkip.Reason);
        Assert.Equal(zeroRecords, zeroSkip.Reason);
        Assert.Null(typeof(SkippedPlugin).GetProperty("ResolvedPluginPath"));
    }

    /// <summary>
    ///     Verifies <see cref="SkippedPlugin" /> rejects a null skip reason.
    /// </summary>
    [Fact]
    public void SkippedPlugin_NullReason_ThrowsArgumentNullException()
    {
        var exception = Assert.Throws<ArgumentNullException>(() => new SkippedPlugin("Missing.esp", null!));

        Assert.Equal("reason", exception.ParamName);
    }

    [Fact]
    public void IngestedPlugin_NonPositiveFormIdCount_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new IngestedPlugin("Empty.esp", 0));
    }

    [Fact]
    public void ProcessingWarning_DiagnosticCountExceedsTotal_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new ProcessingWarning(1, ["first", "second"]));
    }

    /// <summary>
    ///     Verifies <see cref="PluginReadException" /> exposes its diagnostic through <see cref="Exception.Message" />
    ///     without a duplicate property and preserves its phase and inner exception.
    /// </summary>
    [Fact]
    public void PluginReadException_ValidFacts_ExposesPhaseMessageAndInnerException()
    {
        var inner = new IOException("Underlying read error.");

        var exception = new PluginReadException(PluginReadPhase.OpeningPlugin, "Unreadable header.", inner);

        Assert.Equal(PluginReadPhase.OpeningPlugin, exception.Phase);
        Assert.Equal("Unreadable header.", exception.Message);
        Assert.Same(inner, exception.InnerException);
        Assert.Null(typeof(PluginReadException).GetProperty("DiagnosticMessage"));
    }

    /// <summary>
    ///     Verifies <see cref="PluginReadException" /> rejects undefined phases through
    ///     <see cref="PluginReadPhaseGuard" />.
    /// </summary>
    [Fact]
    public void PluginReadException_UndefinedPhase_ThrowsArgumentOutOfRangeViaGuard()
    {
        const PluginReadPhase undefinedPhase = (PluginReadPhase)999;

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PluginReadException(undefinedPhase, "Unreadable header."));

        Assert.Equal("phase", exception.ParamName);
        Assert.Equal(undefinedPhase, exception.ActualValue);
        Assert.StartsWith(PluginReadPhaseGuard.UnsupportedPhaseMessage, exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Verifies <see cref="PluginReadException" /> rejects null or blank diagnostic messages.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void PluginReadException_BlankDiagnosticMessage_ThrowsArgumentException(string? diagnosticMessage)
    {
        var exception = Assert.ThrowsAny<ArgumentException>(() =>
            new PluginReadException(PluginReadPhase.OpeningPlugin, diagnosticMessage!));

        Assert.Equal("diagnosticMessage", exception.ParamName);
    }

    /// <summary>
    ///     Verifies <see cref="PluginReadDiagnostic" /> rejects undefined phases through
    ///     <see cref="PluginReadPhaseGuard" /> with its shared message.
    /// </summary>
    [Fact]
    public void PluginReadDiagnostic_UndefinedPhase_ThrowsArgumentOutOfRangeViaGuard()
    {
        const PluginReadPhase undefinedPhase = (PluginReadPhase)999;

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PluginReadDiagnostic(undefinedPhase, "Unreadable header."));

        Assert.Equal("phase", exception.ParamName);
        Assert.Equal(undefinedPhase, exception.ActualValue);
        Assert.StartsWith(PluginReadPhaseGuard.UnsupportedPhaseMessage, exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Verifies <see cref="UnrecognizedPluginReadFailureException" /> rejects null or blank diagnostic messages.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void UnrecognizedPluginReadFailureException_BlankDiagnosticMessage_ThrowsArgumentException(
        string? diagnosticMessage)
    {
        var inner = new InvalidOperationException("Defect.");

        var exception = Assert.ThrowsAny<ArgumentException>(() =>
            new UnrecognizedPluginReadFailureException(
                "Broken.esp",
                PluginReadPhase.ReadingRecords,
                diagnosticMessage!,
                inner));

        Assert.Equal("diagnosticMessage", exception.ParamName);
    }

    [Fact]
    public void Report_MatchingRequest_PreservesTypedOutcomeOrderAfterSourceMutation()
    {
        var request = CreateSelectionRequest("Ingested.esp", "Skipped.esp", "Failed.esp");
        var ingested = new IngestedPlugin("Ingested.esp", 3);
        var skipped = new SkippedPlugin("Skipped.esp", new ZeroFormIdRecords());
        var failed = new FailedPlugin(
            "Failed.esp",
            new PluginReadDiagnostic(PluginReadPhase.OpeningPlugin, "Unreadable header."));
        var outcomes = new List<PluginIngestionOutcome> { ingested, skipped, failed };

        var report = new PluginIngestionReport(request, outcomes);
        outcomes.Reverse();

        Assert.Collection(
            report.Outcomes,
            outcome => Assert.Same(ingested, outcome),
            outcome => Assert.Same(skipped, outcome),
            outcome => Assert.Same(failed, outcome));
    }

    [Fact]
    public void Report_OutcomeCountDiffersFromRequest_ThrowsArgumentException()
    {
        var request = CreateSelectionRequest("First.esp", "Second.esp");

        Assert.Throws<ArgumentException>(() => new PluginIngestionReport(
            request,
            [new IngestedPlugin("First.esp", 1)]));
    }

    [Fact]
    public void Report_OutcomeOrderDiffersFromRequest_ThrowsArgumentException()
    {
        var request = CreateSelectionRequest("First.esp", "Second.esp");

        Assert.Throws<ArgumentException>(() => new PluginIngestionReport(
            request,
            [
                new IngestedPlugin("Second.esp", 1),
                new IngestedPlugin("First.esp", 1)
            ]));
    }

    /// <summary>
    ///     Rejects names that could otherwise silently change the authoritative selection, including casing alone.
    /// </summary>
    [Theory]
    [InlineData("Renamed.esp")]
    [InlineData("FIRST.ESP")]
    public void Report_OutcomeNameDiffersFromRequest_ThrowsArgumentException(string outcomeName)
    {
        Assert.Throws<ArgumentException>(() => new PluginIngestionReport(
            CreateSelectionRequest("First.esp"), [new IngestedPlugin(outcomeName, 1)]));
    }

    /// <summary>
    ///     Rejects extra outcomes instead of silently extending the accepted selection.
    /// </summary>
    [Fact]
    public void Report_ExtraOutcome_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new PluginIngestionReport(
            CreateSelectionRequest("First.esp"),
            [new IngestedPlugin("First.esp", 1), new IngestedPlugin("Extra.esp", 1)]));
    }

    /// <summary>
    ///     Requires an authoritative request and a non-null outcome for every selected Plugin.
    /// </summary>
    [Fact]
    public void Report_NullInputs_ThrowsArgumentExceptions()
    {
        var request = CreateSelectionRequest("First.esp");
        Assert.Throws<ArgumentNullException>(() => new PluginIngestionReport(null!, []));
        Assert.Throws<ArgumentNullException>(() => new PluginIngestionReport(request, null!));
        Assert.Throws<ArgumentException>(() => new PluginIngestionReport(request, [null!]));
    }

    /// <summary>
    ///     Keeps completed reports limited to their outcomes instead of retaining unrelated Processing Run facts.
    /// </summary>
    [Fact]
    public void Report_TypeDefinition_RetainsOnlyOutcomeSnapshot()
    {
        var property = Assert.Single(typeof(PluginIngestionReport).GetProperties());
        Assert.Equal(nameof(PluginIngestionReport.Outcomes), property.Name);
        var field = Assert.Single(typeof(PluginIngestionReport).GetFields(
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Public));
        Assert.Equal(typeof(System.Collections.Immutable.ImmutableArray<PluginIngestionOutcome>), field.FieldType);
    }

    /// <summary>
    ///     Creates the authoritative real-run selection used to correlate report outcomes.
    /// </summary>
    private static PluginProcessingRunRequest CreateSelectionRequest(params string[] pluginNames)
    {
        return new PluginProcessingRunRequest(
            PluginListSource.Create(GameRelease.SkyrimSE, @"C:\Games\Skyrim"),
            "report.db",
            pluginNames,
            UpdateMode.Append);
    }
    /// <summary>
    ///     Creates an authoritative dry-run selection without requiring a Store path.
    /// </summary>
    private static PluginProcessingRunRequest CreatePlanRequest(params string[] names)
    {
        return new PluginProcessingRunRequest(
            PluginListSource.Create(GameRelease.SkyrimSE, @"C:\Games\Skyrim"),
            string.Empty, names, UpdateMode.Append, dryRun: true);
    }

    /// <summary>
    ///     Verifies that an abstract record is internal, closes its hierarchy with <c>private protected</c> non-copy
    ///     constructors, and exposes only the expected subtypes in its assembly.
    /// </summary>
    private static void AssertClosedInternalHierarchy(
        Type baseType,
        string[] expectedSubtypeNames,
        params Type[] allowedAbstractSubtypes)
    {
        var subtypes = baseType.Assembly
            .GetTypes()
            .Where(type => type != baseType && baseType.IsAssignableFrom(type))
            .ToArray();
        // A record's compiler-generated copy constructor is always protected, so the closing constructor(s) are the
        // non-copy instance constructors, which must be private protected.
        var nonCopyConstructors = baseType
            .GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(constructor =>
                constructor.GetParameters() is not [var parameter] || parameter.ParameterType != baseType)
            .ToArray();

        Assert.True(baseType.IsAbstract);
        Assert.True(baseType.IsNotPublic);
        Assert.NotEmpty(nonCopyConstructors);
        Assert.All(nonCopyConstructors, constructor => Assert.True(constructor.IsFamilyAndAssembly));
        Assert.Equal(
            expectedSubtypeNames.Order(StringComparer.Ordinal),
            subtypes.Select(static type => type.Name).Order(StringComparer.Ordinal));
        Assert.All(subtypes, type =>
        {
            Assert.True(type.IsNotPublic);
            if (allowedAbstractSubtypes.Contains(type))
            {
                Assert.True(type.IsAbstract);
            }
            else
            {
                Assert.True(type.IsSealed);
            }
        });
    }
}
