using System.Collections.Immutable;
using Mutagen.Bethesda;

namespace FormID_Database_Manager.Services;

/// <summary>
///     The failure raised when a selected Plugin declares a master the resolved Data directory cannot supply, on a
///     GameRelease whose load order separates master files by type.
/// </summary>
/// <remarks>
///     This fails the whole Processing Run rather than one Plugin, because it is a fact about the Data directory and
///     not about the Plugin: every spec-correct Plugin declares its game's main master first, so every selected Plugin
///     would fail identically. Reporting it as a Failed Plugin would name the wrong thing (ADR-0006, issue #52). Its
///     <see cref="Exception.Message" /> is concise diagnostic text; <see cref="ProcessingRunPresentation" /> renders
///     the user-facing wording from <see cref="PluginName" /> and <see cref="MasterName" /> (ADR-0007, ADR-0012).
/// </remarks>
internal sealed class UnresolvableMasterException : Exception
{
    /// <summary>
    ///     Creates the run-level failure for one unresolvable master.
    /// </summary>
    /// <param name="pluginName">The selected Plugin whose declared master could not be resolved.</param>
    /// <param name="masterName">
    ///     The declared master file name, or <see langword="null" /> when no master-flags lookup was supplied at all and
    ///     the underlying failure therefore names no individual master.
    /// </param>
    /// <param name="innerException">The underlying master-resolution failure, retained for diagnostics.</param>
    /// <exception cref="ArgumentException">
    ///     <paramref name="pluginName" /> is blank, or <paramref name="masterName" /> is non-null and blank.
    /// </exception>
    public UnresolvableMasterException(string pluginName, string? masterName, Exception? innerException = null)
        // Validated inside the base initializer rather than in the body, so invalid names cannot reach message
        // construction — a constructor body runs only after base(), which is too late to guard them.
        : base(BuildMessage(EnsurePluginName(pluginName), EnsureMasterName(masterName)), innerException)
    {
        PluginName = pluginName;
        MasterName = masterName;
    }

    /// <summary>
    ///     The selected Plugin whose declared master could not be resolved.
    /// </summary>
    public string PluginName { get; }

    /// <summary>
    ///     The unresolvable master file name, or <see langword="null" /> when the underlying failure named none.
    /// </summary>
    public string? MasterName { get; }

    /// <summary>
    ///     Validates the Plugin name and returns it, so the guard can run inside the base initializer.
    /// </summary>
    /// <param name="pluginName">The selected Plugin name.</param>
    /// <returns>The same Plugin name.</returns>
    /// <exception cref="ArgumentException"><paramref name="pluginName" /> is blank.</exception>
    private static string EnsurePluginName(string pluginName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginName);
        return pluginName;
    }

    /// <summary>
    ///     Validates the optional master name and returns it, so the guard can run inside the base initializer.
    /// </summary>
    /// <param name="masterName">The declared master file name, or <see langword="null" /> when unnamed.</param>
    /// <returns>The same master name or <see langword="null" />.</returns>
    /// <exception cref="ArgumentException"><paramref name="masterName" /> is non-null and blank.</exception>
    private static string? EnsureMasterName(string? masterName)
    {
        if (masterName is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(masterName);
        }

        return masterName;
    }

    private static string BuildMessage(string pluginName, string? masterName)
    {
        return masterName is null
            ? $"Unresolvable master files declared by {pluginName}."
            : $"Unresolvable master '{masterName}' declared by {pluginName}.";
    }
}

/// <summary>
///     Base request for one Processing Run against a FormID Record Store.
/// </summary>
/// <remarks>
///     Processing Run Admission decides whether a press becomes a run before any request is built (ADR-0010), so the
///     constructors only guard their invariants as programming errors. A violation throws an ordinary
///     <see cref="ArgumentException" /> whose message is diagnostic text, never a sentence the user reads.
/// </remarks>
internal abstract record ProcessingRunRequest
{
    /// <summary>
    ///     Captures the facts every Processing Run request shares.
    /// </summary>
    /// <exception cref="ArgumentException">
    ///     <paramref name="databasePath" /> is blank for a run that is not a Dry Run.
    /// </exception>
    private protected ProcessingRunRequest(
        string databasePath,
        GameRelease gameRelease,
        UpdateMode updateMode,
        bool dryRun)
    {
        if (!dryRun && string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException(
                "Database path must be specified unless the run is a Dry Run.",
                nameof(databasePath));
        }

        DatabasePath = databasePath;
        GameRelease = gameRelease;
        UpdateMode = updateMode;
        DryRun = dryRun;
    }

    /// <summary>
    ///     The SQLite database path used by this Processing Run.
    /// </summary>
    public string DatabasePath { get; }

    /// <summary>
    ///     The GameRelease whose FormID table is read or written.
    /// </summary>
    public GameRelease GameRelease { get; }

    /// <summary>
    ///     Controls whether ingested Plugin records are appended or replace existing Plugin rows.
    /// </summary>
    public UpdateMode UpdateMode { get; }

    /// <summary>
    ///     When true, the run reports what would be processed without opening the FormID Record Store.
    /// </summary>
    public bool DryRun { get; }
}

/// <summary>
///     Request for a Processing Run that ingests selected Plugin files.
/// </summary>
/// <remarks>
///     The type is internal, like every Processing Run Outcome case, because only Processing Run Admission builds a
///     selected-Plugin request, from the Plugin List Source it matched (ADR-0010): nothing outside Core can supply one
///     or reach that Core-only source. The executor accepts it through <see cref="ProcessingRunRequest" />.
/// </remarks>
internal sealed record PluginProcessingRunRequest : ProcessingRunRequest
{
    /// <summary>
    ///     Creates a Plugin ingestion Processing Run request.
    /// </summary>
    /// <param name="source">
    ///     The Plugin List Source the selection was confirmed against. Its canonical Data directory is where the run reads
    ///     Plugins, and its GameRelease is the request's GameRelease, so the two cannot disagree (ADR-0010).
    /// </param>
    /// <param name="databasePath">The SQLite database path to write.</param>
    /// <param name="pluginNames">The selected Plugin names to process, captured as an immutable snapshot.</param>
    /// <param name="updateMode">The storage update behavior for ingested Plugin records.</param>
    /// <param name="dryRun">Whether to report the planned work without writing to the store.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="source" /> or <paramref name="pluginNames" /> is <see langword="null" />. A null source is
    ///     reported before any other invariant.
    /// </exception>
    /// <exception cref="ArgumentException">
    ///     The database path is blank for a run that is not a Dry Run, a Plugin name is blank, the selection is empty, or
    ///     Plugin names are duplicated.
    /// </exception>
    public PluginProcessingRunRequest(
        PluginListSource source,
        string databasePath,
        IEnumerable<string> pluginNames,
        UpdateMode updateMode,
        bool dryRun = false)
        // The base initializer runs before this body, so the null guard must live inside the argument it feeds.
        : base(
            databasePath,
            (source ?? throw new ArgumentNullException(nameof(source))).GameRelease,
            updateMode,
            dryRun)
    {
        ArgumentNullException.ThrowIfNull(pluginNames);

        PluginNames = CapturePluginNames(pluginNames);
        Source = source;
    }

    /// <summary>
    ///     The Plugin List Source the selection was confirmed against. Plugin Ingestion reads its
    ///     <see cref="PluginListSource.DataDirectory" /> as-is and never canonicalizes a directory itself (ADR-0002).
    /// </summary>
    public PluginListSource Source { get; }

    /// <summary>
    ///     The selected Plugin names captured at run start.
    /// </summary>
    public IReadOnlyList<string> PluginNames { get; }

    /// <summary>
    ///     Copies Plugin names while enforcing the selection invariants required before Store opening.
    /// </summary>
    /// <param name="pluginNames">The selected Plugin names in execution order.</param>
    /// <returns>An immutable selection snapshot.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="pluginNames" /> is <see langword="null" />.</exception>
    /// <exception cref="ArgumentException">The selection is empty, contains a blank name, or contains a duplicate.</exception>
    private static ImmutableArray<string> CapturePluginNames(IEnumerable<string> pluginNames)
    {
        ArgumentNullException.ThrowIfNull(pluginNames);

        var snapshot = ImmutableArray.CreateRange(pluginNames);
        if (snapshot.IsEmpty)
        {
            throw new ArgumentException("Plugin selection must not be empty.", nameof(pluginNames));
        }

        if (snapshot.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("Plugin name must be specified.", nameof(pluginNames));
        }

        // Plugin selection identity is case-insensitive so casing variants cannot write the same Plugin twice.
        if (snapshot.Distinct(StringComparer.OrdinalIgnoreCase).Count() != snapshot.Length)
        {
            throw new ArgumentException("Plugin names must be unique.", nameof(pluginNames));
        }

        return snapshot;
    }
}

/// <summary>
///     Request for a Processing Run that imports a pipe-delimited FormID text file.
/// </summary>
internal sealed record FormIdTextProcessingRunRequest : ProcessingRunRequest
{
    /// <summary>
    ///     Creates a FormID text-file Processing Run request.
    /// </summary>
    /// <param name="formIdListPath">The pipe-delimited FormID text file to import.</param>
    /// <param name="databasePath">The SQLite database path to write.</param>
    /// <param name="gameRelease">The GameRelease whose table receives the imported rows.</param>
    /// <param name="updateMode">The storage update behavior for Plugins found in the text file.</param>
    /// <param name="dryRun">Whether to report the planned work without writing to the store.</param>
    /// <exception cref="ArgumentException">A required path is blank.</exception>
    public FormIdTextProcessingRunRequest(
        string? formIdListPath,
        string databasePath,
        GameRelease gameRelease,
        UpdateMode updateMode,
        bool dryRun = false)
        : base(databasePath, gameRelease, updateMode, dryRun)
    {
        if (string.IsNullOrWhiteSpace(formIdListPath))
        {
            throw new ArgumentException("FormID text file path must be specified.", nameof(formIdListPath));
        }

        FormIdListPath = formIdListPath;
    }

    /// <summary>
    ///     The pipe-delimited FormID text file to import.
    /// </summary>
    public string FormIdListPath { get; }
}

/// <summary>
///     How one Processing Run ended, as a value the caller can inspect instead of prose it has to reconstruct from
///     status strings and exception types.
/// </summary>
/// <remarks>
///     <para>
///         The cases mirror the request union and carry the native reports the run already produced, so between them
///         they cover every terminal state a run can reach: a <see cref="PluginRunOutcome" />'s report distinguishes a
///         run that completed cleanly from one that completed with Processing Warnings and one that completed with
///         Failed Plugins, and <see cref="CancelledRunOutcome" /> is the fourth state.
///     </para>
///     <para>
///         Cancellation is an outcome rather than an exception because it can be attributed precisely: the run's token
///         belongs to its caller, so an <see cref="OperationCanceledException" /> observed while that token is
///         cancelled is the cancellation the caller requested, and any other propagates (ADR-0007). Failure is
///         deliberately not an outcome, because building one would need a
///         broad <c>catch (Exception)</c>, which ADR-0006 and the Plugin overlay reader avoid so that unexpected
///         internal failures abort loudly instead of being reported as a tidy result.
///     </para>
///     <para>
///         Both the base and every case are internal to Core (ADR-0017), and derivation is closed to this assembly,
///         exactly as it is for the request union.
///     </para>
/// </remarks>
internal abstract record ProcessingRunOutcome
{
    private protected ProcessingRunOutcome()
    {
    }
}

/// <summary>
///     A selected-Plugin Processing Run that reached its terminal state, carrying the authoritative ordered report.
/// </summary>
/// <param name="Report">The complete Plugin Ingestion report, in selected-Plugin order.</param>
internal sealed record PluginRunOutcome(PluginIngestionReport Report) : ProcessingRunOutcome;

/// <summary>
///     A FormID text-file Processing Run that reached its terminal state, carrying the import counts.
/// </summary>
/// <param name="ImportResult">
///     The distinct Plugin and valid record counts FormID Text Ingestion read, all of which the Store committed.
/// </param>
internal sealed record FormIdTextRunOutcome(FormIdTextFileImportResult ImportResult) : ProcessingRunOutcome;

/// <summary>
///     A dry run, which reports the work it would do without opening a FormID Record Store.
/// </summary>
/// <param name="Plan">The work the run would have performed.</param>
internal sealed record PlannedRunOutcome(ProcessingRunPlan Plan) : ProcessingRunOutcome;

/// <summary>
///     A Processing Run that stopped because the token its caller handed it was cancelled.
/// </summary>
internal sealed record CancelledRunOutcome : ProcessingRunOutcome;

/// <summary>
///     The work a dry run would perform, mirroring the request union.
/// </summary>
internal abstract record ProcessingRunPlan;

/// <summary>
///     The planned work of a selected-Plugin dry run.
/// </summary>
/// <param name="Plan">What Plugin Ingestion would do to each selected Plugin, in selection order.</param>
/// <remarks>
///     The plan is substantive: Plugin Ingestion read the source's Data path, prepared the load order and opened every
///     selected Plugin's overlay to produce it, so this says what a run would do rather than echoing the names the
///     user selected.
/// </remarks>
internal sealed record PluginRunPlan(PluginIngestionPlan Plan) : ProcessingRunPlan;

/// <summary>
///     The planned work of a FormID text-file dry run, which is a file-metadata lookup and nothing more.
/// </summary>
/// <param name="FormIdListPath">The pipe-delimited FormID text file the run would import.</param>
/// <param name="SizeInBytes">
///     The file's size in bytes, or <see langword="null" /> when no file exists at that path.
/// </param>
/// <remarks>
///     A text plan deliberately does not open, parse or count the file's rows. Row counts are exactly what an import
///     measures, and measuring them would be doing the run rather than planning it — so presence and size are the two
///     honest facts a plan can report about the file.
/// </remarks>
internal sealed record FormIdTextRunPlan(string FormIdListPath, long? SizeInBytes) : ProcessingRunPlan;

/// <summary>
///     What a Processing Run is doing right now, as facts the run itself defines rather than words it writes.
/// </summary>
/// <remarks>
///     <para>
///         This is the run's own vocabulary, not a collaborator's forwarded on: Plugin Ingestion's stage enum and
///         FormID Text Ingestion's facts are both translated into these cases, so the run says what it is doing in
///         terms of its own work rather than in terms of whichever collaborator happens to be doing it.
///     </para>
///     <para>
///         Every case is transient. How a run <em>ended</em> is a <see cref="ProcessingRunOutcome" />, because the
///         progress channel is handed back as soon as a run finishes and anything terminal written here is erased
///         before the user can read it (issue #60).
///     </para>
///     <para>
///         Both the base and every case are internal to Core (ADR-0017), and derivation is closed to this assembly,
///         exactly as it is for the request and outcome unions.
///     </para>
/// </remarks>
internal abstract record ProcessingRunProgress
{
    private protected ProcessingRunProgress()
    {
    }
}

/// <summary>
///     Load order is being prepared for the captured selection, before any Plugin has been read.
/// </summary>
/// <param name="TotalPluginCount">The number of selected Plugins the run will attempt.</param>
internal sealed record PreparingLoadOrder(int TotalPluginCount) : ProcessingRunProgress;

/// <summary>
///     One selected Plugin is being ingested at a position within the captured selection.
/// </summary>
/// <param name="PluginName">The Plugin currently being read.</param>
/// <param name="Position">The one-based position of that Plugin in the captured selection.</param>
/// <param name="TotalPluginCount">The number of selected Plugins the run will attempt.</param>
internal sealed record IngestingPlugin(string PluginName, int Position, int TotalPluginCount) : ProcessingRunProgress;

/// <summary>
///     A FormID text file is being opened for import, before any of its rows has been read.
/// </summary>
/// <remarks>
///     The opening carries nothing: what an opening shows does not depend on the file, so the case is the whole fact.
/// </remarks>
internal sealed record OpeningFormIdText : ProcessingRunProgress;

/// <summary>
///     A FormID text file is being imported, reported as the counters FormID Text Ingestion measured.
/// </summary>
/// <param name="RecordCount">The number of valid FormID text rows counted so far.</param>
/// <param name="BytesRead">How far into the file the reader has pulled, in bytes.</param>
/// <param name="TotalBytes">The total size of the FormID text file, in bytes.</param>
internal sealed record ImportingFormIdText(long RecordCount, long BytesRead, long TotalBytes) : ProcessingRunProgress;

/// <summary>
///     A FormID text import has reached a Plugin the run chose to name.
/// </summary>
/// <param name="PluginName">The Plugin, in the casing of the first valid row that named it.</param>
/// <remarks>
///     Naming a Plugin is the run's decision and not FormID Text Ingestion's: FormID Text Ingestion reports every
///     Plugin the first time it sees one, and the run reports this case only for the Plugins it wants shown by name.
///     It carries no counters because reaching a Plugin says nothing new about how far through the file the import is.
/// </remarks>
internal sealed record ImportingFormIdTextPlugin(string PluginName) : ProcessingRunProgress;

/// <summary>
///     A FormID text import has finished, carrying the counts FormID Text Ingestion read.
/// </summary>
/// <param name="ImportResult">The distinct Plugin and valid record counts of the finished import.</param>
/// <remarks>
///     This is still transient progress rather than an outcome: it describes the import, which finishes before the
///     run does, and the run continues into Store maintenance afterwards. The counts are not derivable from
///     <see cref="ImportingFormIdText" /> — that case knows bytes and rows but never how many distinct Plugins the
///     file named — which is why the finished import is a case of its own.
/// </remarks>
internal sealed record ImportedFormIdText(FormIdTextFileImportResult ImportResult) : ProcessingRunProgress;

/// <summary>
///     Executes one typed Processing Run request with the cancellation token its caller hands it, holding no run state.
/// </summary>
/// <remarks>
///     There is deliberately no way to cancel through this seam and nothing to dispose: the caller owns the run's
///     token, and with it whether the run is active (ADR-0012).
/// </remarks>
internal interface IProcessingRunExecutor
{
    /// <summary>
    ///     Executes the supplied Processing Run request.
    /// </summary>
    /// <param name="request">The admitted domain request describing the run.</param>
    /// <param name="progress">Optional typed reporter for the run's transient progress.</param>
    /// <param name="cancellationToken">
    ///     The run's token, owned by the caller; cancelling it, even before the run starts, ends the run as a
    ///     <see cref="CancelledRunOutcome" />.
    /// </param>
    /// <returns>How the run ended, including the cancellation the caller requested through its token.</returns>
    /// <remarks>
    ///     <see cref="UnresolvableMasterException" /> and unexpected internal failures propagate: only cancellation is a
    ///     value, because only cancellation of the caller's own token can be attributed precisely (ADR-0007). Whether a
    ///     press may start a run was already decided by Processing Run Admission before the request existed
    ///     (ADR-0010).
    /// </remarks>
    Task<ProcessingRunOutcome> ExecuteAsync(
        ProcessingRunRequest request,
        IProgress<ProcessingRunProgress>? progress,
        CancellationToken cancellationToken);
}
