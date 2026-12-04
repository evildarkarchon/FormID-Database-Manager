using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace FormID_Database_Manager.Services;

/// <summary>
///     Consumer-owned FormID Record Store role for one atomic Plugin write during Plugin Ingestion.
/// </summary>
/// <remarks>
///     <para>
///         The surrounding Processing Run owns the complete Store session and its lifetime. Plugin Ingestion borrows
///         this role only while ingesting a selection; it does not open, optimize, import through, or dispose the Store.
///     </para>
///     <para>
///         Calls do not overlap. The supplied lazy records are enumerated exactly once during the operation and are not
///         retained after it completes. Each call is one Plugin-scoped transaction: append mode stores every enumerated
///         record or none, while replace mode matches the Plugin name case-insensitively and performs deletion and
///         insertion atomically. A zero-record replacement preserves existing rows.
///     </para>
/// </remarks>
internal interface IPluginFormIdRecordWriter
{
    /// <summary>
    ///     Writes one Plugin's lazy FormID record sequence using the requested Update Mode.
    /// </summary>
    /// <param name="pluginName">The selected Plugin name stored with each FormID record.</param>
    /// <param name="records">The lazy records consumed exactly once before this operation completes.</param>
    /// <param name="updateMode">Whether to append records or atomically replace this Plugin's existing records.</param>
    /// <param name="cancellationToken">Stops enumeration or the transactional write.</param>
    /// <returns>The Store-confirmed count of records written by the completed transaction.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken" /> requests cancellation.</exception>
    /// <exception cref="Exception">
    ///     Record enumeration or Store persistence fails. The Plugin transaction is rolled back and the failure
    ///     propagates unchanged.
    /// </exception>
    Task<FormIdPluginWriteResult> WritePluginAsync(
        string pluginName,
        IEnumerable<FormIdRecord> records,
        UpdateMode updateMode,
        CancellationToken cancellationToken = default);
}

/// <summary>
///     Defines the complete selected-Plugin phase used by a Processing Run.
/// </summary>
internal interface IPluginIngestion
{
    /// <summary>
    ///     Ingests the captured selection through the borrowed Plugin-write role of the already-open Store session.
    /// </summary>
    /// <param name="request">The immutable selected-Plugin request.</param>
    /// <param name="recordStore">The Plugin-write Store role borrowed from the surrounding Processing Run.</param>
    /// <param name="progress">Optional transient preparation and current-Plugin facts.</param>
    /// <param name="cancellationToken">Stops the selected set without returning a completed report.</param>
    /// <returns>The authoritative ordered outcome report for the complete selection.</returns>
    /// <remarks>
    ///     Plugin-specific read failures may become typed outcomes. Cancellation and infrastructure failures propagate
    ///     without a report; Store optimization and disposal remain the surrounding Processing Run's responsibility.
    /// </remarks>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken" /> requests cancellation.</exception>
    /// <exception cref="UnresolvableMasterException">
    ///     A selected Plugin declares a master the Data directory cannot supply, which fails the whole run rather than
    ///     one Plugin (ADR-0006).
    /// </exception>
    /// <exception cref="UnrecognizedPluginReadFailureException">
    ///     Reading a selected Plugin failed for a reason the application does not recognise. It fails the whole run
    ///     and names that Plugin, rather than becoming a Failed Plugin (ADR-0016).
    /// </exception>
    Task<PluginIngestionReport> IngestAsync(
        PluginProcessingRunRequest request,
        IPluginFormIdRecordWriter recordStore,
        IProgress<PluginIngestionProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Plans the captured selection: reads the source's Data path, prepares the load order, and opens every selected
    ///     Plugin's overlay without enumerating a single record.
    /// </summary>
    /// <param name="request">The immutable selected-Plugin request.</param>
    /// <param name="cancellationToken">Stops planning without returning a plan.</param>
    /// <returns>One planned outcome for every selected Plugin, in selection order.</returns>
    /// <remarks>
    ///     <para>
    ///         Planning takes no Store session and opens no database, which is the whole point: it answers what a run
    ///         would do without doing any of it. It reports no progress either, because the plan is the dry run's
    ///         entire output and is terminal — the run's transient channel is handed back as the run ends.
    ///     </para>
    ///     <para>
    ///         Opening overlays is what makes a plan substantive rather than an echo of the selection, and it is also
    ///         what reaches the ADR-0006 condition: a selected Plugin declaring a master the Data directory cannot
    ///         supply fails the whole plan exactly as it fails a whole run, so the user sees it before committing.
    ///     </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="request" /> is <see langword="null" />.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken" /> requests cancellation.</exception>
    /// <exception cref="UnresolvableMasterException">
    ///     A selected Plugin declares a master the Data directory cannot supply, which fails the whole plan rather than
    ///     one Plugin (ADR-0006).
    /// </exception>
    /// <exception cref="UnrecognizedPluginReadFailureException">
    ///     Opening a selected Plugin failed for a reason the application does not recognise. It fails the whole plan
    ///     and names that Plugin, rather than becoming a Failed Plugin (ADR-0016).
    /// </exception>
    Task<PluginIngestionPlan> PlanAsync(
        PluginProcessingRunRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
///     Structured transient progress for load-order preparation or the current selected Plugin.
/// </summary>
/// <remarks>
///     Derivation is closed to this assembly: the two cases are <see cref="PluginIngestionPreparingLoadOrder" /> and
///     <see cref="PluginIngestionIngestingPlugin" />.
/// </remarks>
internal abstract record PluginIngestionProgress
{
    /// <summary>
    ///     Captures the positive selected Plugin count shared by every progress case.
    /// </summary>
    /// <param name="totalPluginCount">The positive selected Plugin count.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="totalPluginCount" /> is not positive.</exception>
    private protected PluginIngestionProgress(int totalPluginCount)
    {
        if (totalPluginCount <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(totalPluginCount),
                "Plugin Ingestion progress requires at least one selected Plugin.");
        }

        TotalPluginCount = totalPluginCount;
    }

    /// <summary>
    ///     The total selected Plugin count.
    /// </summary>
    public int TotalPluginCount { get; }
}

/// <summary>
///     Load-order preparation is active and no selected Plugin has started.
/// </summary>
internal sealed record PluginIngestionPreparingLoadOrder : PluginIngestionProgress
{
    /// <summary>
    ///     Creates load-order preparation progress for the captured selection.
    /// </summary>
    /// <param name="totalPluginCount">The positive selected Plugin count.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="totalPluginCount" /> is not positive.</exception>
    public PluginIngestionPreparingLoadOrder(int totalPluginCount)
        : base(totalPluginCount)
    {
    }
}

/// <summary>
///     One selected Plugin is the current ingestion attempt at a one-based selection position.
/// </summary>
internal sealed record PluginIngestionIngestingPlugin : PluginIngestionProgress
{
    /// <summary>
    ///     Creates current-Plugin progress at a one-based selection position.
    /// </summary>
    /// <param name="pluginName">The current selected Plugin.</param>
    /// <param name="pluginPosition">The one-based position in the captured selection.</param>
    /// <param name="totalPluginCount">The positive selected Plugin count.</param>
    /// <exception cref="ArgumentException"><paramref name="pluginName" /> is blank.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     The total is not positive, or the position falls outside the selected Plugin count.
    /// </exception>
    public PluginIngestionIngestingPlugin(
        string pluginName,
        int pluginPosition,
        int totalPluginCount)
        : base(totalPluginCount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginName);
        if (pluginPosition <= 0 || pluginPosition > totalPluginCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pluginPosition),
                "Plugin position must fall within the selected Plugin count.");
        }

        PluginName = pluginName;
        PluginPosition = pluginPosition;
    }

    /// <summary>
    ///     The current selected Plugin.
    /// </summary>
    public string PluginName { get; }

    /// <summary>
    ///     The one-based position in the captured selection.
    /// </summary>
    public int PluginPosition { get; }
}

/// <summary>
///     Shared selection-alignment validation for ordered selected-Plugin result containers.
/// </summary>
internal static class SelectedPluginSequenceValidation
{
    /// <summary>
    ///     Copies a sequence of per-Plugin entries and verifies that it contains no nulls and matches the request's
    ///     selected Plugins exactly in count, name, casing, and order.
    /// </summary>
    /// <typeparam name="TEntry">The per-Plugin entry type.</typeparam>
    /// <param name="request">The immutable selected-Plugin request.</param>
    /// <param name="entries">The ordered entries corresponding to the request.</param>
    /// <param name="getPluginName">Extracts the Plugin name from one non-null entry.</param>
    /// <param name="entriesParamName">The caller's parameter name reported in thrown exceptions.</param>
    /// <returns>An immutable snapshot of the validated entries in selection order.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="request" /> or <paramref name="entries" /> is <see langword="null" />.
    /// </exception>
    /// <exception cref="ArgumentException">
    ///     <paramref name="entries" /> contains a null entry or differs from the request in count, name, casing, or
    ///     order.
    /// </exception>
    internal static ImmutableArray<TEntry> CaptureMatchingSelection<TEntry>(
        PluginProcessingRunRequest request,
        IEnumerable<TEntry> entries,
        Func<TEntry, string> getPluginName,
        string entriesParamName)
        where TEntry : class
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(entries, entriesParamName);

        var snapshot = ImmutableArray.CreateRange(entries);
        if (snapshot.Any(static entry => entry is null))
        {
            throw new ArgumentException("Selected Plugin entries must not contain null entries.", entriesParamName);
        }

        if (snapshot.Length != request.PluginNames.Count)
        {
            throw new ArgumentException(
                "Entries must match the selected Plugins exactly in count, name, casing, and order.",
                entriesParamName);
        }

        for (var index = 0; index < snapshot.Length; index++)
        {
            // Validate rather than reorder because each position maps back to the authoritative selection.
            if (!string.Equals(
                    request.PluginNames[index],
                    getPluginName(snapshot[index]),
                    StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "Entries must match the selected Plugins exactly in count, name, casing, and order.",
                    entriesParamName);
            }
        }

        return snapshot;
    }
}

/// <summary>
///     Authoritative ordered outcomes for one complete selected-Plugin operation.
/// </summary>
internal sealed record PluginIngestionReport
{
    /// <summary>
    ///     Creates a report whose outcome cardinality and order agree with the captured request.
    /// </summary>
    /// <param name="request">The immutable selected-Plugin request.</param>
    /// <param name="outcomes">One outcome for every selected Plugin in request order.</param>
    /// <exception cref="ArgumentNullException">Either argument is <see langword="null" />.</exception>
    /// <exception cref="ArgumentException">
    ///     Outcomes contain a null entry or disagree with the request cardinality, names, casing, or order.
    /// </exception>
    public PluginIngestionReport(
        PluginProcessingRunRequest request,
        IEnumerable<PluginIngestionOutcome> outcomes)
    {
        Outcomes = SelectedPluginSequenceValidation.CaptureMatchingSelection(
            request,
            outcomes,
            static outcome => outcome.PluginName,
            nameof(outcomes));
    }

    /// <summary>
    ///     The immutable typed outcomes in selected-Plugin order.
    /// </summary>
    public ImmutableArray<PluginIngestionOutcome> Outcomes { get; }
}

/// <summary>
///     A typed outcome for one selected Plugin at its authoritative report position.
/// </summary>
internal abstract record PluginIngestionOutcome
{
    /// <summary>
    ///     Creates an outcome for the selected Plugin name retained by the request.
    /// </summary>
    /// <param name="pluginName">The selected Plugin name.</param>
    /// <exception cref="ArgumentException"><paramref name="pluginName" /> is blank.</exception>
    private protected PluginIngestionOutcome(string pluginName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginName);
        PluginName = pluginName;
    }

    /// <summary>
    ///     The selected Plugin name represented by this outcome.
    /// </summary>
    public string PluginName { get; }
}

/// <summary>
///     A selected Plugin for which one or more FormID records were stored.
/// </summary>
internal sealed record IngestedPlugin : PluginIngestionOutcome
{
    /// <summary>
    ///     Creates an Ingested Plugin with its Store-confirmed count and optional warning facts.
    /// </summary>
    /// <param name="pluginName">The selected Plugin name.</param>
    /// <param name="formIdCount">The positive number of stored FormID records.</param>
    /// <param name="warning">Optional recoverable Processing Warning facts.</param>
    /// <exception cref="ArgumentException"><paramref name="pluginName" /> is blank.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="formIdCount" /> is not positive.</exception>
    public IngestedPlugin(string pluginName, int formIdCount, ProcessingWarning? warning = null)
        : base(pluginName)
    {
        if (formIdCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(formIdCount),
                "An Ingested Plugin must store at least one FormID record.");
        }

        FormIdCount = formIdCount;
        Warning = warning;
    }

    /// <summary>
    ///     The number of FormID records stored for the Plugin.
    /// </summary>
    public int FormIdCount { get; }

    /// <summary>
    ///     Recoverable Processing Warning facts, when record issues occurred.
    /// </summary>
    public ProcessingWarning? Warning { get; }
}

/// <summary>
///     The closed set of reasons a selected Plugin can be skipped without failing Plugin Ingestion.
/// </summary>
/// <remarks>
///     Derivation is closed to this assembly and split into two levels: reasons predictable before reading records
///     derive from <see cref="PreEnumerationPluginSkipReason" />, while <see cref="ZeroFormIdRecords" /> derives
///     directly from this base because only record enumeration can establish it.
/// </remarks>
internal abstract record PluginSkipReason
{
    private protected PluginSkipReason()
    {
    }
}

/// <summary>
///     A skip reason that Plugin Ingestion can determine before opening a Plugin or enumerating its records.
/// </summary>
/// <remarks>
///     Shared directly by <see cref="SkippedPlugin" /> and <see cref="PlannedPluginSkip" />: a dry-run plan accepts
///     only this subset, so the type system prevents a plan from claiming <see cref="ZeroFormIdRecords" /> without
///     enumerating records.
/// </remarks>
internal abstract record PreEnumerationPluginSkipReason : PluginSkipReason
{
    private protected PreEnumerationPluginSkipReason()
    {
    }
}

/// <summary>
///     Game Load Orders prepared the selected Plugin as not listed.
/// </summary>
internal sealed record PluginNotPresentInLoadOrder : PreEnumerationPluginSkipReason;

/// <summary>
///     The selected Plugin's file was unavailable in the resolved Data directory.
/// </summary>
internal sealed record PluginFileUnavailable : PreEnumerationPluginSkipReason
{
    /// <summary>
    ///     Creates an unavailable-file skip reason carrying the resolved path that was missing.
    /// </summary>
    /// <param name="resolvedPluginPath">The resolved unavailable Plugin file path.</param>
    /// <exception cref="ArgumentException"><paramref name="resolvedPluginPath" /> is blank.</exception>
    public PluginFileUnavailable(string resolvedPluginPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resolvedPluginPath);
        ResolvedPluginPath = resolvedPluginPath;
    }

    /// <summary>
    ///     The resolved unavailable Plugin file path.
    /// </summary>
    public string ResolvedPluginPath { get; }
}

/// <summary>
///     The selected Plugin opened and enumerated without producing any FormID records.
/// </summary>
internal sealed record ZeroFormIdRecords : PluginSkipReason;

/// <summary>
///     A selected Plugin that stored no records for one typed nonfatal reason.
/// </summary>
internal sealed record SkippedPlugin : PluginIngestionOutcome
{
    /// <summary>
    ///     Creates a Skipped Plugin outcome for one typed skip reason.
    /// </summary>
    /// <param name="pluginName">The selected Plugin name.</param>
    /// <param name="reason">The typed reason no records were stored.</param>
    /// <exception cref="ArgumentException"><paramref name="pluginName" /> is blank.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="reason" /> is <see langword="null" />.</exception>
    public SkippedPlugin(string pluginName, PluginSkipReason reason)
        : base(pluginName)
    {
        Reason = reason ?? throw new ArgumentNullException(nameof(reason));
    }

    /// <summary>
    ///     The typed reason no records were stored.
    /// </summary>
    public PluginSkipReason Reason { get; }
}

/// <summary>
///     The internal Plugin-read phase retained for diagnostic reporting.
/// </summary>
internal enum PluginReadPhase
{
    /// <summary>
    ///     Plugin opening failed before records could be read.
    /// </summary>
    OpeningPlugin,

    /// <summary>
    ///     Record enumeration or extraction failed after the Plugin opened.
    /// </summary>
    ReadingRecords
}

/// <summary>
///     The one rejection of a <see cref="PluginReadPhase" /> value the enum does not define, shared by every module
///     that stores or switches on a phase so each refuses it the same way.
/// </summary>
internal static class PluginReadPhaseGuard
{
    /// <summary>
    ///     The diagnostic carried by every rejection of an undefined phase.
    /// </summary>
    internal const string UnsupportedPhaseMessage = "Unsupported Plugin-read phase.";

    /// <summary>
    ///     Creates the rejection of a phase a switch has no arm for, for the switch's default arm to throw.
    /// </summary>
    /// <param name="paramName">The parameter the phase was reached through.</param>
    /// <param name="phase">The unsupported phase value.</param>
    /// <returns>The exception to throw.</returns>
    internal static ArgumentOutOfRangeException Unsupported(string paramName, PluginReadPhase phase)
    {
        return new ArgumentOutOfRangeException(paramName, phase, UnsupportedPhaseMessage);
    }

    /// <summary>
    ///     Throws when <paramref name="phase" /> is not a value the enum defines.
    /// </summary>
    /// <param name="phase">The phase to check.</param>
    /// <param name="paramName">The caller's parameter name, supplied by the compiler.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="phase" /> is not defined.</exception>
    internal static void ThrowIfUndefined(
        PluginReadPhase phase,
        [CallerArgumentExpression(nameof(phase))] string paramName = "")
    {
        if (!Enum.IsDefined(phase))
        {
            throw Unsupported(paramName, phase);
        }
    }
}

/// <summary>
///     Diagnostic facts retained for a Plugin-specific read failure.
/// </summary>
internal sealed record PluginReadDiagnostic
{
    /// <summary>
    ///     Creates diagnostic facts without promoting internal phases into stable failure reasons.
    /// </summary>
    /// <param name="phase">The internal read phase that failed.</param>
    /// <param name="message">The underlying failure message.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="phase" /> is not defined.</exception>
    /// <exception cref="ArgumentException"><paramref name="message" /> is blank.</exception>
    public PluginReadDiagnostic(PluginReadPhase phase, string message)
    {
        PluginReadPhaseGuard.ThrowIfUndefined(phase);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Phase = phase;
        Message = message;
    }

    /// <summary>
    ///     The internal Plugin-read phase that failed.
    /// </summary>
    public PluginReadPhase Phase { get; }

    /// <summary>
    ///     The underlying failure message retained as diagnostics rather than presentation wording.
    /// </summary>
    public string Message { get; }
}

/// <summary>
///     A selected Plugin whose Plugin-specific read could not complete.
/// </summary>
internal sealed record FailedPlugin : PluginIngestionOutcome
{
    /// <summary>
    ///     Creates a Failed Plugin from the internal Plugin-read diagnostics observed while reading it.
    /// </summary>
    /// <param name="pluginName">The selected Plugin name.</param>
    /// <param name="diagnostic">The internal phase and underlying failure message.</param>
    /// <exception cref="ArgumentException"><paramref name="pluginName" /> is blank.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="diagnostic" /> is <see langword="null" />.</exception>
    public FailedPlugin(string pluginName, PluginReadDiagnostic diagnostic)
        : base(pluginName)
    {
        Diagnostic = diagnostic ?? throw new ArgumentNullException(nameof(diagnostic));
    }

    /// <summary>
    ///     Internal Plugin-read diagnostics for the failure.
    /// </summary>
    public PluginReadDiagnostic Diagnostic { get; }
}

/// <summary>
///     What Plugin Ingestion would do to the complete captured selection, in selection order.
/// </summary>
/// <remarks>
///     The plan mirrors <see cref="PluginIngestionReport" /> in shape and order but not in authority: a report states
///     what happened, while a plan states what would happen and is therefore limited to what can be known without
///     enumerating a single record. As a <see cref="ProcessingRunPlan" /> case, it is produced directly by Plugin
///     Ingestion after reading the source's Data path, preparing the load order, and opening every selected Plugin's
///     overlay.
/// </remarks>
internal sealed record PluginIngestionPlan : ProcessingRunPlan
{
    /// <summary>
    ///     Creates a plan validated against the authoritative selection without retaining the request.
    /// </summary>
    /// <param name="request">The accepted Processing Run request whose selection the plan must match exactly.</param>
    /// <param name="plugins">The planned outcomes in selected-Plugin order, copied into an immutable snapshot.</param>
    /// <exception cref="ArgumentNullException">The request or planned outcomes are null.</exception>
    /// <exception cref="ArgumentException">
    ///     The outcomes contain a null entry or differ from the selection in count, name, casing, or order.
    /// </exception>
    public PluginIngestionPlan(PluginProcessingRunRequest request, IEnumerable<PlannedPlugin> plugins)
    {
        Plugins = SelectedPluginSequenceValidation.CaptureMatchingSelection(
            request,
            plugins,
            static planned => planned.PluginName,
            nameof(plugins));
    }

    /// <summary>
    ///     The immutable planned outcomes in selected-Plugin order.
    /// </summary>
    public ImmutableArray<PlannedPlugin> Plugins { get; }
}

/// <summary>
///     What one selected Plugin would contribute to a run, at its position in the captured selection.
/// </summary>
internal abstract record PlannedPlugin
{
    /// <summary>
    ///     Creates a planned outcome for one selected Plugin name.
    /// </summary>
    /// <param name="pluginName">The selected Plugin name.</param>
    /// <exception cref="ArgumentException"><paramref name="pluginName" /> is blank.</exception>
    private protected PlannedPlugin(string pluginName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginName);
        PluginName = pluginName;
    }

    /// <summary>
    ///     The selected Plugin name this planned outcome is about.
    /// </summary>
    public string PluginName { get; }
}

/// <summary>
///     A selected Plugin a run would ingest: it is in the load order, its file is present, and its overlay opened.
/// </summary>
/// <remarks>
///     Would-ingest is as far as a plan can honestly go. Whether the Plugin actually yields FormID records is only
///     knowable by enumerating them, which is precisely the work a dry run does not do, so a run may still skip this
///     Plugin for having none.
/// </remarks>
internal sealed record PlannedPluginIngestion : PlannedPlugin
{
    /// <inheritdoc cref="PlannedPlugin(string)" />
    public PlannedPluginIngestion(string pluginName)
        : base(pluginName)
    {
    }
}

/// <summary>
///     A selected Plugin a run would skip, for one of the pre-enumeration reasons a plan can predict.
/// </summary>
internal sealed record PlannedPluginSkip : PlannedPlugin
{
    /// <summary>
    ///     Creates a planned skip for one predictable pre-enumeration reason.
    /// </summary>
    /// <param name="pluginName">The selected Plugin name.</param>
    /// <param name="reason">The predictable reason the run would skip it.</param>
    /// <exception cref="ArgumentException"><paramref name="pluginName" /> is blank.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="reason" /> is <see langword="null" />.</exception>
    public PlannedPluginSkip(string pluginName, PreEnumerationPluginSkipReason reason)
        : base(pluginName)
    {
        Reason = reason ?? throw new ArgumentNullException(nameof(reason));
    }

    /// <summary>
    ///     The predictable reason the run would skip this Plugin.
    /// </summary>
    public PreEnumerationPluginSkipReason Reason { get; }
}

/// <summary>
///     A selected Plugin whose overlay could not be opened, which a run would report as a Failed Plugin.
/// </summary>
/// <remarks>
///     This is not a skip and carries no <see cref="PreEnumerationPluginSkipReason" />. A plan opens overlays, so it
///     observes this failure directly rather than predicting it, and reporting the Plugin as one that would be ingested
///     would be a claim the plan has already disproved.
/// </remarks>
internal sealed record PlannedPluginFailure : PlannedPlugin
{
    /// <summary>
    ///     Creates a planned failure from the Plugin-read diagnostics observed while opening the overlay.
    /// </summary>
    /// <param name="pluginName">The selected Plugin name.</param>
    /// <param name="diagnostic">The internal phase and underlying failure message.</param>
    /// <exception cref="ArgumentException"><paramref name="pluginName" /> is blank.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="diagnostic" /> is <see langword="null" />.</exception>
    public PlannedPluginFailure(string pluginName, PluginReadDiagnostic diagnostic)
        : base(pluginName)
    {
        Diagnostic = diagnostic ?? throw new ArgumentNullException(nameof(diagnostic));
    }

    /// <summary>
    ///     Internal Plugin-read diagnostics for the overlay that could not be opened.
    /// </summary>
    public PluginReadDiagnostic Diagnostic { get; }
}

/// <summary>
///     Bounded diagnostic facts for recoverable record issues in an Ingested Plugin.
/// </summary>
internal sealed record ProcessingWarning
{
    /// <summary>
    ///     The maximum ordered diagnostic details retained for one Ingested Plugin.
    /// </summary>
    public const int MaximumDiagnosticDetailCount = 5;

    /// <summary>
    ///     Creates warning facts while bounding retained diagnostic detail.
    /// </summary>
    /// <param name="totalIssueCount">The total recoverable issue count.</param>
    /// <param name="diagnosticDetails">Available diagnostic details in observation order.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="totalIssueCount" /> is not positive.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="diagnosticDetails" /> is <see langword="null" />.</exception>
    /// <exception cref="ArgumentException">
    ///     A detail is blank, or more details are supplied than the total issue count.
    /// </exception>
    public ProcessingWarning(int totalIssueCount, IEnumerable<string> diagnosticDetails)
    {
        if (totalIssueCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalIssueCount),
                "A Processing Warning must represent at least one issue.");
        }

        ArgumentNullException.ThrowIfNull(diagnosticDetails);
        var detailSnapshot = ImmutableArray.CreateRange(diagnosticDetails);
        if (detailSnapshot.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("Diagnostic details must not be blank.", nameof(diagnosticDetails));
        }

        if (detailSnapshot.Length > totalIssueCount)
        {
            throw new ArgumentException("Diagnostic detail count cannot exceed the total issue count.",
                nameof(diagnosticDetails));
        }

        TotalIssueCount = totalIssueCount;
        // Retain the authoritative total while bounding untrusted per-record diagnostic growth.
        DiagnosticDetails = detailSnapshot.Take(MaximumDiagnosticDetailCount).ToImmutableArray();
    }

    /// <summary>
    ///     The total number of recoverable record issues.
    /// </summary>
    public int TotalIssueCount { get; }

    /// <summary>
    ///     Up to the first five diagnostic details in observation order.
    /// </summary>
    public ImmutableArray<string> DiagnosticDetails { get; }

    /// <summary>
    ///     The number of issues not represented by retained diagnostic details.
    /// </summary>
    public int OmittedDetailCount => TotalIssueCount - DiagnosticDetails.Length;
}
