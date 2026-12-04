using System.Collections.Immutable;

namespace FormID_Database_Manager.Services;

/// <summary>
///     Renders everything a Processing Run says to the user: that it is starting, its transient progress, that its
///     cancellation was requested, how it ended, why Processing Run Admission refused to start it, and the message for
///     a failure that ended it.
/// </summary>
/// <remarks>
///     <para>
///         This is a pure renderer: it takes a progress report, an outcome, a refusal reason or a failure (plus the
///         shown percentage when a transient status carries it forward), returns the rendered
///         <see cref="ActivityProjection" /> or <see cref="RenderedMessage" /> values directly, writes nothing, and
///         holds no state. Processing Run Control keeps the active run's state and the lock that orders its reports,
///         and every ViewModel write stays with the User Workflow's sink adapter — all carry comments explaining races
///         (issue #60, and a cancel pressed during startup, #104) that a change about locality of wording has no
///         business relocating (ADR-0012).
///     </para>
///     <para>
///         That makes this a role-only mirror of <see cref="PluginListPresentationAdapter" />, deliberately: the
///         adapter writes the ViewModel and this module does not, which is why it is not named <c>...Adapter</c>.
///     </para>
/// </remarks>
internal static class ProcessingRunPresentation
{
    /// <summary>
    ///     The maximum per-Plugin detail lines one warning or failure report shows before it summarizes the rest.
    /// </summary>
    private const int OutcomeDetailLimit = 5;

    /// <summary>
    ///     Renders one transient Processing Run progress report into the active <see cref="ActivityProjection" /> its
    ///     caller should show.
    /// </summary>
    /// <param name="progress">What the run is doing right now.</param>
    /// <param name="currentValue">
    ///     The progress percentage currently shown on the channel, carried forward when <paramref name="progress" />
    ///     implies no new percentage.
    /// </param>
    /// <returns>The rendered active projection for the run's progress channel.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="progress" /> is <see langword="null" />.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The report is not one this module knows how to render.</exception>
    internal static ActivityProjection Render(ProcessingRunProgress progress, double currentValue)
    {
        ArgumentNullException.ThrowIfNull(progress);

        return progress switch
        {
            PreparingLoadOrder => new ActivityProjection(true, "Initializing plugin ingestion...", 0),
            IngestingPlugin ingesting => new ActivityProjection(
                true,
                $"Ingesting plugin {ingesting.Position} of {ingesting.TotalPluginCount}: {ingesting.PluginName}",
                (double)ingesting.Position / ingesting.TotalPluginCount * 100),
            OpeningFormIdText => new ActivityProjection(true, "Starting processing...", 0),
            ImportingFormIdText importing => RenderFormIdTextImport(importing),
            // A named Plugin carries no percentage: reaching a Plugin says nothing new about how far through the file
            // the import is, so the percentage already on screen is the honest one to keep showing.
            ImportingFormIdTextPlugin plugin => new ActivityProjection(
                true,
                $"Processing plugin: {plugin.PluginName}",
                currentValue),
            ImportedFormIdText imported => new ActivityProjection(
                true,
                $"Completed processing {imported.ImportResult.PluginCount} plugins " +
                $"({imported.ImportResult.RecordCount:N0} total records)",
                100),
            _ => throw new ArgumentOutOfRangeException(
                nameof(progress),
                progress,
                "Unsupported Processing Run progress.")
        };
    }

    /// <summary>
    ///     Renders the activity an admitted press shows the moment it becomes a Processing Run, before the run has
    ///     reported any progress of its own.
    /// </summary>
    /// <returns>The starting activity, at zero percent so the bar starts over for the new run.</returns>
    internal static ActivityProjection RenderStarting()
    {
        return new ActivityProjection(true, "Initializing...", 0);
    }

    /// <summary>
    ///     Renders the activity a press shows when it asks the active Processing Run to cancel.
    /// </summary>
    /// <param name="currentValue">
    ///     The progress percentage currently shown on the channel, carried forward so the bar stays where the run left
    ///     it.
    /// </param>
    /// <returns>The active cancellation-requested projection.</returns>
    /// <remarks>
    ///     This is what the run is doing now, not how it ended, so it is transient progress. It is deliberately not the
    ///     cancellation acknowledgement, which a <see cref="CancelledRunOutcome" /> renders to the information messages
    ///     because the progress channel is handed back as the run ends (#60).
    /// </remarks>
    internal static ActivityProjection RenderCancellationRequested(double currentValue)
    {
        return new ActivityProjection(true, "Cancelling...", currentValue);
    }

    /// <summary>
    ///     Renders one in-flight FormID text import report from the counters it carries.
    /// </summary>
    /// <param name="importing">The import's counters.</param>
    /// <returns>The active projection with status text and percentage.</returns>
    private static ActivityProjection RenderFormIdTextImport(ImportingFormIdText importing)
    {
        // A file measured as empty leaves nothing to divide by, so it reads as no progress at all.
        var progressPercent = importing.TotalBytes > 0
            ? (double)importing.BytesRead / importing.TotalBytes * 100
            : 0;
        return new ActivityProjection(
            true,
            $"Processing: {progressPercent:F1}% ({importing.RecordCount:N0} records)",
            progressPercent);
    }

    /// <summary>
    ///     Renders why Processing Run Admission refused a press into the one error message its caller should show.
    /// </summary>
    /// <param name="reason">Why the press was refused before any run existed.</param>
    /// <returns>
    ///     One message in the error list, whose sentence says what to do next where there is something to do. The list
    ///     is chosen here, so the caller forwards it without naming one (ADR-0014).
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">The reason is not one this module knows how to render.</exception>
    internal static RenderedMessage Render(RunRejectionReason reason)
    {
        return new RenderedMessage(MessageList.Error, RenderRefusalSentence(reason));
    }

    /// <summary>
    ///     Words why Processing Run Admission refused a press.
    /// </summary>
    /// <param name="reason">Why the press was refused before any run existed.</param>
    /// <returns>The sentence the user reads.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The reason is not one this module knows how to render.</exception>
    private static string RenderRefusalSentence(RunRejectionReason reason)
    {
        return reason switch
        {
            RunRejectionReason.NoGameSelected => "Please select a game from the dropdown first.",
            RunRejectionReason.NoGameDirectory => "Game directory must be specified when processing plugins",
            RunRejectionReason.PluginListLoading =>
                "The plugin list is still loading for this directory. Try again when it finishes.",
            RunRejectionReason.PluginListUnavailable =>
                "The plugin list for this directory did not load. Browse to the directory again to retry.",
            RunRejectionReason.NoPluginsSelected => "No plugins selected",
            RunRejectionReason.NoDatabaseLocation => "Choose a database file: the default location is unavailable.",
            _ => throw new ArgumentOutOfRangeException(
                nameof(reason),
                reason,
                "Unsupported Processing Run refusal reason.")
        };
    }

    /// <summary>
    ///     Renders any failure that ended a Processing Run into the one error message its caller should show.
    /// </summary>
    /// <param name="failure">
    ///     The failure that ended a run. Typed run failures supply structured facts this renderer words itself; for
    ///     anything else, the exception's message is the only detail available. Admission has no failure to render: a
    ///     press it does not admit is a refusal (ADR-0010, ADR-0011).
    /// </param>
    /// <returns>
    ///     One message in the error list, chosen here so the caller forwards it without naming one (ADR-0014). For an
    ///     <see cref="UnresolvableMasterException" />, a sentence rendered from its Plugin and optional master without
    ///     the generic prefix; for an <see cref="UnrecognizedPluginReadFailureException" />, a sentence naming the
    ///     Plugin and the phase, with the classified cause's message last; for anything else, the failure's message
    ///     behind the legacy "Error processing FormIDs" prefix.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="failure" /> is <see langword="null" />.</exception>
    /// <remarks>
    ///     A failure stays an exception rather than becoming an outcome (ADR-0007), but its wording still lives here
    ///     with every other sentence about a run (ADR-0010). This is the one place that decides which failure omits the
    ///     generic prefix, so every caller routes every failure through it rather than catching the special case
    ///     itself: an Unresolvable Master sentence already names the missing master and what to do, and the generic
    ///     prefix would only bury it (ADR-0006).
    /// </remarks>
    internal static RenderedMessage RenderFailure(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);

        var text = failure switch
        {
            UnresolvableMasterException unresolvableMaster => RenderUnresolvableMasterFailure(unresolvableMaster),
            UnrecognizedPluginReadFailureException unrecognized => RenderUnrecognizedPluginReadFailure(unrecognized),
            _ => $"Error processing FormIDs: {failure.Message}"
        };

        return new RenderedMessage(MessageList.Error, text);
    }

    /// <summary>
    ///     Renders an Unresolvable Master run failure from the Plugin and optional master it carries (ADR-0006).
    /// </summary>
    /// <param name="failure">
    ///     The typed run failure carrying the selected Plugin and, when the underlying failure named one, the
    ///     unresolvable master file name.
    /// </param>
    /// <returns>The sentence the user reads.</returns>
    private static string RenderUnresolvableMasterFailure(UnresolvableMasterException failure)
    {
        // The wording stays on the Data directory rather than the Plugin, because pointing the user at the Plugin
        // would send them to fix something that is not broken.
        return failure.MasterName is null
            ? $"Could not resolve the master files declared by {failure.PluginName}. This game separates master " +
              "files by type in the load order, but no master file was found in the Data directory being processed."
            : $"Could not resolve '{failure.MasterName}', a master file declared by {failure.PluginName}. This game " +
              "separates master files by type in the load order, so that master must be present in the Data " +
              "directory being processed before any selected plugin can be read.";
    }

    /// <summary>
    ///     Renders a Plugin-read failure the application does not recognise, naming the Plugin so the user can deselect
    ///     it and run the rest (ADR-0016 rule 7).
    /// </summary>
    /// <param name="failure">
    ///     The typed run failure, carrying the Plugin, the phase, and the classified cause's message (ADR-0016 rule 6).
    /// </param>
    /// <returns>The sentence the user reads.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The phase is not one this module knows how to render.</exception>
    /// <remarks>
    ///     The cause's message goes last, after the advice, because it is diagnostic text from outside the
    ///     application: it may or may not end in a full stop, so nothing is appended after it.
    /// </remarks>
    private static string RenderUnrecognizedPluginReadFailure(UnrecognizedPluginReadFailureException failure)
    {
        // The activity phrases differ from FormatFailedPluginDetail's on purpose: this one sits mid-sentence after the
        // run-failure prefix, while a Failed Plugin's detail is a sentence of its own. Only the guard is shared.
        var activity = failure.Phase switch
        {
            PluginReadPhase.OpeningPlugin => $"opening {failure.PluginName}",
            PluginReadPhase.ReadingRecords => $"reading the records of {failure.PluginName}",
            _ => throw PluginReadPhaseGuard.Unsupported(nameof(failure), failure.Phase)
        };

        return $"Error processing FormIDs: {activity} failed unexpectedly, so the run stopped. " +
               $"Deselect {failure.PluginName} to process the other selected plugins. Cause: {failure.Message}";
    }

    /// <summary>
    ///     Renders one Processing Run outcome into the ordered messages its caller should show.
    /// </summary>
    /// <param name="outcome">How the run ended.</param>
    /// <returns>
    ///     The messages the outcome implies, each tagged with the Message List it belongs to, in the order they are to
    ///     be written: warnings, then errors, then information. How a run ended is a terminal fact, so outcomes render
    ///     only messages and no transient activity (#60, #94).
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="outcome" /> is <see langword="null" />.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The outcome is not one this module knows how to render.</exception>
    internal static ImmutableArray<RenderedMessage> Render(ProcessingRunOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        return outcome switch
        {
            PluginRunOutcome pluginRun => RenderPluginRun(pluginRun.Report),
            FormIdTextRunOutcome textRun => RenderFormIdTextRun(textRun.ImportResult),
            PlannedRunOutcome planned => RenderPlan(planned.Plan),
            CancelledRunOutcome => RenderCancellation(),
            _ => throw new ArgumentOutOfRangeException(
                nameof(outcome),
                outcome,
                "Unsupported Processing Run outcome.")
        };
    }

    /// <summary>
    ///     Renders the authoritative ordered report of a selected-Plugin run into its warning, failure, and completion
    ///     wording.
    /// </summary>
    /// <param name="report">The complete Plugin Ingestion report in selected-Plugin order.</param>
    /// <returns>
    ///     The rendered messages for the run: its warning message, then its failure message, then its completion line,
    ///     each present only when the run has something to say in that list.
    /// </returns>
    private static ImmutableArray<RenderedMessage> RenderPluginRun(PluginIngestionReport report)
    {
        var warningDetails = report.Outcomes
            .SelectMany(outcome => outcome switch
            {
                IngestedPlugin { Warning: not null } ingested => [FormatProcessingWarning(ingested)],
                SkippedPlugin skipped => [FormatSkippedPluginDetail(skipped)],
                _ => Array.Empty<string>()
            })
            .ToList();
        var failedDetails = report.Outcomes
            .OfType<FailedPlugin>()
            .Select(FormatFailedPluginDetail)
            .ToList();
        var ingestedPlugins = report.Outcomes.OfType<IngestedPlugin>().Count();
        var skippedPlugins = report.Outcomes.OfType<SkippedPlugin>().Count();
        var failedPlugins = failedDetails.Count;

        // The report is written in this order — warnings, then failures, then how the run ended — whatever order the
        // selected Plugins produced them in. Processing Run Control forwards the sequence as it stands (#148).
        var messages = ImmutableArray.CreateBuilder<RenderedMessage>(3);

        if (warningDetails.Count > 0)
        {
            messages.Add(new RenderedMessage(
                MessageList.Warning,
                FormatOutcomeDetails(
                    $"{warningDetails.Count} processing warning{(warningDetails.Count == 1 ? string.Empty : "s")}.",
                    warningDetails)));
        }

        if (failedDetails.Count > 0)
        {
            messages.Add(new RenderedMessage(
                MessageList.Error,
                FormatOutcomeDetails(
                    $"{failedPlugins} failed plugin{(failedPlugins == 1 ? string.Empty : "s")}.",
                    failedDetails)));
        }

        // Failures outrank warnings in the completion line, because the count line has to name the worse of the two.
        var completionLine = failedPlugins > 0
            ? FormatCompletionLine("Processing completed with failures", ingestedPlugins, skippedPlugins,
                failedPlugins)
            : warningDetails.Count > 0
                ? FormatCompletionLine("Processing completed with warnings", ingestedPlugins, skippedPlugins,
                    failedPlugins)
                : "Processing completed successfully!";

        // The completion line is how the run ended, so it is a terminal fact for the information list rather than a
        // final status on the transient channel, which the run hands back as it ends and would erase (#60, #94).
        messages.Add(new RenderedMessage(MessageList.Information, completionLine));

        return messages.ToImmutable();
    }

    /// <summary>
    ///     Renders the completion line of a FormID text-file run from the counts FormID Text Ingestion read.
    /// </summary>
    /// <param name="importResult">The distinct Plugin and valid record counts of the import.</param>
    /// <returns>The rendered messages for the run.</returns>
    /// <remarks>
    ///     A text run used to end with a flat "Processing completed successfully!" while discarding these counts, even
    ///     though a selected-Plugin run has always reported its own. This is the one wording change the split makes to
    ///     a completed run.
    /// </remarks>
    private static ImmutableArray<RenderedMessage> RenderFormIdTextRun(FormIdTextFileImportResult importResult)
    {
        return
        [
            new RenderedMessage(
                MessageList.Information,
                $"Processing completed successfully: {importResult.PluginCount} Plugins and " +
                $"{importResult.RecordCount:N0} records.")
        ];
    }

    /// <summary>
    ///     Renders what a dry run would have done.
    /// </summary>
    /// <param name="plan">The planned work.</param>
    /// <returns>The rendered messages for the dry run.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The plan is not one this module knows how to render.</exception>
    /// <remarks>
    ///     The plan is the dry run's entire output and is therefore terminal, so it goes to the information messages
    ///     rather than the transient channel, which is handed back as soon as the run ends and would erase it (#60).
    /// </remarks>
    private static ImmutableArray<RenderedMessage> RenderPlan(ProcessingRunPlan plan)
    {
        var plannedWork = plan switch
        {
            PluginRunPlan pluginPlan => FormatPluginPlan(pluginPlan.Plan),
            FormIdTextRunPlan textPlan => ImmutableArray.Create(FormatPlannedFormIdTextFile(textPlan)),
            _ => throw new ArgumentOutOfRangeException(nameof(plan), plan, "Unsupported Processing Run plan.")
        };

        return plannedWork.Select(static text => new RenderedMessage(MessageList.Information, text)).ToImmutableArray();
    }

    /// <summary>
    ///     Formats a selected-Plugin plan as one message: a summary, then one line per selected Plugin in selection
    ///     order.
    /// </summary>
    /// <param name="plan">What Plugin Ingestion would do to each selected Plugin.</param>
    /// <returns>The single planned-work message, or nothing at all when the plan covers no Plugin.</returns>
    /// <remarks>
    ///     One message rather than one per Plugin because the message lists are bounded and evict the oldest entry, so
    ///     a plan longer than that bound would silently lose its head — and the head is where the summary is. The
    ///     warning and failure reports of a completed run join their details for the same reason.
    /// </remarks>
    private static ImmutableArray<string> FormatPluginPlan(PluginIngestionPlan plan)
    {
        if (plan.Plugins.IsEmpty)
        {
            return ImmutableArray<string>.Empty;
        }

        var lines = new List<string> { FormatPlanSummary(plan) };
        lines.AddRange(plan.Plugins.Select(FormatPlannedPlugin));

        return [string.Join(Environment.NewLine, lines)];
    }

    /// <summary>
    ///     Formats the counts a selected-Plugin plan comes to, mirroring a completed run's own count line.
    /// </summary>
    /// <param name="plan">What Plugin Ingestion would do to each selected Plugin.</param>
    /// <returns>The summary line shown above the per-Plugin detail.</returns>
    private static string FormatPlanSummary(PluginIngestionPlan plan)
    {
        var wouldIngest = plan.Plugins.OfType<PlannedPluginIngestion>().Count();
        var wouldSkip = plan.Plugins.OfType<PlannedPluginSkip>().Count();
        var wouldFail = plan.Plugins.OfType<PlannedPluginFailure>().Count();

        return $"Dry run: {wouldIngest} would be ingested, {wouldSkip} would be skipped, " +
               $"and {wouldFail} would fail.";
    }

    /// <summary>
    ///     Formats what one selected Plugin would contribute to a run.
    /// </summary>
    /// <param name="planned">The planned outcome for one selected Plugin.</param>
    /// <returns>User-facing detail naming the Plugin and what would happen to it.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The planned outcome is unsupported.</exception>
    private static string FormatPlannedPlugin(PlannedPlugin planned)
    {
        return planned switch
        {
            PlannedPluginIngestion ingestion => $"Would ingest {ingestion.PluginName}",
            PlannedPluginSkip skip => $"Would skip {skip.PluginName}: {FormatPlannedSkipReason(skip)}",
            // Only the opening phase is reachable from a plan, which opens overlays and enumerates no records, so the
            // wording names opening rather than switching on a phase that cannot vary here.
            PlannedPluginFailure failure =>
                $"Would fail to open {failure.PluginName}: {failure.Diagnostic.Message}",
            _ => throw new ArgumentOutOfRangeException(
                nameof(planned),
                planned,
                "Unsupported planned Plugin outcome.")
        };
    }

    /// <summary>
    ///     Formats one predictable skip reason for a planned Plugin.
    /// </summary>
    /// <param name="skip">The planned skip facts.</param>
    /// <returns>The reason clause shown after the Plugin name.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The planned skip reason is unsupported.</exception>
    private static string FormatPlannedSkipReason(PlannedPluginSkip skip)
    {
        return skip.Reason switch
        {
            PlannedSkipReason.NotPresentInLoadOrder => "not present in the load order",
            PlannedSkipReason.PluginFileUnavailable => $"could not find plugin file: {skip.ResolvedPluginPath}",
            _ => throw new ArgumentOutOfRangeException(
                nameof(skip),
                skip.Reason,
                "Unsupported planned skip reason.")
        };
    }

    /// <summary>
    ///     Formats the presence and size of the file a FormID text-file dry run would import.
    /// </summary>
    /// <param name="plan">The planned text-file work.</param>
    /// <returns>User-facing detail naming the file and either its size or its absence.</returns>
    /// <remarks>
    ///     The line reports only what the plan looked up. It deliberately says nothing about rows or Plugins, because
    ///     the plan did not read the file to find out.
    /// </remarks>
    private static string FormatPlannedFormIdTextFile(FormIdTextRunPlan plan)
    {
        return plan.SizeInBytes is { } sizeInBytes
            ? $"Would import FormID list file: {plan.FormIdListPath} ({sizeInBytes:N0} bytes)"
            : $"Would import FormID list file: {plan.FormIdListPath} (file not found)";
    }

    /// <summary>
    ///     Renders the acknowledgement a cancelled run leaves behind.
    /// </summary>
    /// <returns>The rendered messages for the cancelled run.</returns>
    /// <remarks>
    ///     The acknowledgement is a terminal fact and stays off the transient channel for the same reason the plan
    ///     does: the channel is cleared as the run ends, so an acknowledgement written there is erased before the user
    ///     can read it (#60). The cancellation-requested status — what the run is doing rather than how it ended — is
    ///     rendered separately by <see cref="RenderCancellationRequested" /> as transient progress.
    /// </remarks>
    private static ImmutableArray<RenderedMessage> RenderCancellation()
    {
        return [new RenderedMessage(MessageList.Information, "Processing cancelled by user.")];
    }

    /// <summary>
    ///     Formats one warned Ingested Plugin from structured warning facts retained by Plugin Ingestion.
    /// </summary>
    /// <param name="ingestedPlugin">The Ingested Plugin carrying a Processing Warning.</param>
    /// <returns>User-facing warning detail with bounded diagnostics and an omitted-detail count.</returns>
    /// <exception cref="ArgumentException"><paramref name="ingestedPlugin" /> has no warning facts.</exception>
    private static string FormatProcessingWarning(IngestedPlugin ingestedPlugin)
    {
        var warning = ingestedPlugin.Warning ?? throw new ArgumentException(
            "An Ingested Plugin must carry warning facts before warning formatting.",
            nameof(ingestedPlugin));
        var message = $"{ingestedPlugin.PluginName}: {warning.TotalIssueCount} recoverable record issue" +
                      $"{(warning.TotalIssueCount == 1 ? string.Empty : "s")}.";
        if (!warning.DiagnosticDetails.IsEmpty)
        {
            message += $" {string.Join("; ", warning.DiagnosticDetails)}";
        }

        if (warning.OmittedDetailCount > 0)
        {
            message += $"; and {warning.OmittedDetailCount} more.";
        }

        return message;
    }

    /// <summary>
    ///     Formats one typed Skipped Plugin reason without exposing presentation wording through Plugin Ingestion.
    /// </summary>
    /// <param name="skippedPlugin">The Skipped Plugin facts.</param>
    /// <returns>User-facing detail for the stable skip reason.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The skip reason is unsupported.</exception>
    private static string FormatSkippedPluginDetail(SkippedPlugin skippedPlugin)
    {
        // Plugin Ingestion owns path resolution; this module only turns its stable facts into presentation wording.
        var detail = skippedPlugin.Reason switch
        {
            SkippedPluginReason.NotPresentInLoadOrder =>
                $"Could not find plugin in load order: {skippedPlugin.PluginName}",
            SkippedPluginReason.PluginFileUnavailable =>
                $"Could not find plugin file: {skippedPlugin.ResolvedPluginPath}",
            SkippedPluginReason.ZeroFormIdRecords =>
                $"{skippedPlugin.PluginName} produced zero FormID records.",
            _ => throw new ArgumentOutOfRangeException(
                nameof(skippedPlugin),
                skippedPlugin.Reason,
                "Unsupported skipped Plugin reason.")
        };

        return $"{skippedPlugin.PluginName}: {detail}";
    }

    /// <summary>
    ///     Formats one Failed Plugin from its stable reason and internal diagnostic phase.
    /// </summary>
    /// <param name="failedPlugin">The Failed Plugin facts.</param>
    /// <returns>User-facing failure detail.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The Plugin-read phase is unsupported.</exception>
    private static string FormatFailedPluginDetail(FailedPlugin failedPlugin)
    {
        var detail = failedPlugin.Diagnostic.Phase switch
        {
            PluginReadPhase.OpeningPlugin =>
                $"Error opening {failedPlugin.PluginName}: {failedPlugin.Diagnostic.Message}",
            PluginReadPhase.ReadingRecords =>
                $"Error enumerating records in {failedPlugin.PluginName}: {failedPlugin.Diagnostic.Message}",
            _ => throw PluginReadPhaseGuard.Unsupported(nameof(failedPlugin), failedPlugin.Diagnostic.Phase)
        };

        return $"{failedPlugin.PluginName}: {detail}";
    }

    private static string FormatOutcomeDetails(string summary, IReadOnlyList<string> details)
    {
        var lines = new List<string> { summary };
        lines.AddRange(details.Take(OutcomeDetailLimit));

        var remaining = details.Count - OutcomeDetailLimit;
        if (remaining > 0)
        {
            lines.Add($"and {remaining} more.");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string FormatCompletionLine(
        string prefix,
        int ingestedPlugins,
        int skippedPlugins,
        int failedPlugins)
    {
        return $"{prefix}: {ingestedPlugins} ingested, {skippedPlugins} skipped, and {failedPlugins} failed Plugins.";
    }
}
