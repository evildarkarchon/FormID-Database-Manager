using System.Diagnostics;

namespace FormID_Database_Manager.Services;

/// <summary>
///     Processing Run Control: the single owner of whether a Processing Run is active (ADR-0012). It decides each press
///     of Process FormIDs — start the run Processing Run Admission admits, report a refusal, or cancel the active run —
///     and reports everything a run shows the user to its sink, writing none of it itself.
/// </summary>
/// <remarks>
///     <para>
///         Inputs arrive already captured, so this module reads no Game Context, Plugin List, or ViewModel. Every
///         sentence it reports is rendered by <see cref="ProcessingRunPresentation" />; it contains no wording of its
///         own.
///     </para>
///     <para>
///         It owns the executor it is composed with: it is the executor's only caller, and it creates every token the
///         executor is handed, which is what keeps cancellation precisely attributable (ADR-0007).
///     </para>
/// </remarks>
internal sealed class ProcessingRunControl : IDisposable
{
    private readonly IProcessingRunExecutor _executor;

    /// <summary>
    ///     Guards the active run state and disposal, because a Processing Run reports its progress from whatever thread
    ///     the executor is on while the UI thread decides what a press means.
    /// </summary>
    /// <remarks>
    ///     Every sink call happens while this lock is held. Releasing it first would let two reports racing from the UI
    ///     thread and the executor thread reach the sink in the opposite order to which they were sequenced here,
    ///     leaving a stale status on the channel (#60). Holding it across the call is safe because the sink's adapter
    ///     either posts to the dispatcher without running anything else, or runs on the dispatcher and raises
    ///     notifications whose handlers may re-enter this module — and the lock is re-entrant, so a handler pressing the
    ///     button again still finds the run it is nested inside active.
    /// </remarks>
    private readonly Lock _lock = new();

    private readonly IProcessingRunControlSink _sink;

    /// <summary>
    ///     The single owned state of the currently active Processing Run, or null while no run is active. Guarded by
    ///     <see cref="_lock" />.
    /// </summary>
    /// <remarks>
    ///     Created inside the lock the moment admission admits a press, before anything about the run reaches the sink,
    ///     so a press re-entering from any startup report finds an active run with a token to cancel (#104). Holding
    ///     the cancellation source, rendered activity, and cancellation-requested flag in one object makes it
    ///     impossible for those facts to drift apart; the run that created it clears <see cref="_activeRun" /> under
    ///     the lock before disposing its cancellation source outside the lock, so a cancel can never reach a disposed
    ///     source.
    /// </remarks>
    private ActiveRun? _activeRun;

    private bool _disposed;

    /// <summary>
    ///     The root admission defaults a real run's database under, or null or blank when composition could not resolve
    ///     one.
    /// </summary>
    /// <remarks>
    ///     This module is the only holder of the root it was composed with; the User Workflow reads it back from here
    ///     rather than keeping a copy of its own.
    /// </remarks>
    internal string? DefaultDatabaseRoot { get; }

    /// <summary>
    ///     Creates the module that decides presses and owns the active run.
    /// </summary>
    /// <param name="executor">
    ///     The stateless executor each admitted run is handed to, with the token this module owns. Its lifetime
    ///     transfers here.
    /// </param>
    /// <param name="defaultDatabaseRoot">
    ///     The root admission defaults a real run's database under, or null or blank when composition could not resolve
    ///     one.
    /// </param>
    /// <param name="sink">The adapter that performs every write this module reports.</param>
    /// <exception cref="ArgumentNullException"><paramref name="executor" /> or <paramref name="sink" /> is null.</exception>
    internal ProcessingRunControl(
        IProcessingRunExecutor executor,
        string? defaultDatabaseRoot,
        IProcessingRunControlSink sink)
    {
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        DefaultDatabaseRoot = defaultDatabaseRoot;
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
    }

    /// <summary>
    ///     Cancels the active Processing Run, if any, without waiting for it to end. Repeated calls do nothing.
    /// </summary>
    /// <exception cref="AggregateException">A callback registered on the active run's token throws.</exception>
    /// <remarks>
    ///     Not waiting is what keeps closing the window from hanging on a run; the run still reports how it ended and
    ///     releases its own cancellation source as it finishes. Disposal is recorded before cancelling, so a throwing
    ///     cancellation callback still leaves the module disposed.
    /// </remarks>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _activeRun?.RequestCancellation();
        }
    }

    /// <summary>
    ///     Decides one press of Process FormIDs from the inputs the caller captured, and runs it when admission admits
    ///     it.
    /// </summary>
    /// <param name="inputs">Everything the caller captured at the press, before anything was published.</param>
    /// <returns>
    ///     A task that completes once the press has been reported: at once for a refusal or a cancellation request, and
    ///     after the run has ended and handed the progress channel back for an admitted press. There is no typed result;
    ///     a press is observed through what the sink received.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="inputs" /> is null.</exception>
    /// <exception cref="ObjectDisposedException">The module was disposed. Nothing is reported.</exception>
    /// <remarks>
    ///     A run failure does not fault the task: it is rendered to the errors. Anything thrown while the press is
    ///     decided — by admission or by a re-entrant sink notification — is a programming error and faults the task
    ///     rather than being shown as a run failure.
    /// </remarks>
    public async Task PressAsync(ProcessingRunInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        if (DecidePress(inputs) is not { } admitted)
        {
            return;
        }

        await RunAdmittedAsync(admitted.Request, admitted.ActiveRun);
    }

    /// <summary>
    ///     Decides a press inside the lock: cancels the active run, reports a refusal, or starts the admitted run.
    /// </summary>
    /// <param name="inputs">The captured inputs.</param>
    /// <returns>
    ///     The admitted request and the active run state created for it, which the caller now owns; or null when the
    ///     press cancelled the active run or was refused, and has already been fully reported.
    /// </returns>
    /// <exception cref="ObjectDisposedException">The module was disposed.</exception>
    /// <remarks>
    ///     The run-active check, admission and the transition into an active run happen together, so a second press
    ///     arriving before the executor has the run cancels the run in flight rather than starting another. Nothing is
    ///     caught here: admission has no exception mode for a directory (ADR-0011).
    /// </remarks>
    private AdmittedPress? DecidePress(ProcessingRunInputs inputs)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_activeRun is { } activeRun)
            {
                // Cancelled inside the lock, so the run this press found active is the run it cancels. A press after
                // cancellation was already requested cancels an already-cancelled source, which changes nothing.
                activeRun.RequestCancellation();
                // The cancellation-requested status is what the run is doing now, not how it ended, so it belongs on the
                // transient channel; the acknowledgement is the cancelled outcome's, in the message lists (#60). It
                // carries the shown percentage forward so the bar stays where the run left it. The message lists are
                // left alone, so the user keeps reading the messages of the run being cancelled.
                var cancelling = ProcessingRunPresentation.RenderCancellationRequested(activeRun.Activity.Value);
                activeRun.Activity = cancelling;
                _sink.ReportRunActivity(cancelling);
                return null;
            }

            var decision = ProcessingRunAdmission.Admit(inputs, DefaultDatabaseRoot);
            switch (decision)
            {
                case RefusedRun refused:
                    // A refused press never became a run, so it takes no ownership of the gate and publishes no
                    // starting activity: the rendered reason is the only thing it leaves behind (ADR-0010). It still
                    // starts all three message lists over, as every press that does not cancel does, so the reason is
                    // the only message the user reads afterwards (#95).
                    _sink.ClearMessageLists();
                    ReportMessageLocked(ProcessingRunPresentation.Render(refused.Reason));
                    return null;
                case AdmittedRun admitted:
                    return StartAdmittedRunLocked(admitted, inputs.DatabasePath);
                default:
                    throw new UnreachableException($"Unsupported admission decision: {decision}.");
            }
        }
    }

    /// <summary>
    ///     Makes an admitted press the active run and reports its start, with the caller holding <see cref="_lock" />.
    /// </summary>
    /// <param name="admitted">The admitted request and any database path admission defaulted.</param>
    /// <param name="capturedDatabasePath">
    ///     The database path captured with the press, reported with a defaulted path so the sink's adapter can keep an
    ///     edit made since.
    /// </param>
    /// <returns>The admitted request with the active run state created for it.</returns>
    private AdmittedPress StartAdmittedRunLocked(AdmittedRun admitted, string? capturedDatabasePath)
    {
        // The active run — with its cancellation source and starting activity — exists before the first report reaches
        // the sink: the list clear, the starting activity and the defaulted path all raise notifications that can
        // re-enter a press, and that press must find an active run with a token to cancel rather than a run with
        // nothing to cancel yet (#104).
        var starting = ProcessingRunPresentation.RenderStarting();
        var activeRun = new ActiveRun(new CancellationTokenSource(), starting);
        _activeRun = activeRun;

        // Every press that does not cancel starts all three message lists over first, information included, so what
        // the user reads afterwards is only what this press produced (#95).
        _sink.ClearMessageLists();
        // A press re-entering from the list clear has already cancelled this run and reported its
        // cancellation-requested activity; publishing the starting activity after it would put the older status back.
        if (!activeRun.IsCancellationRequested)
        {
            _sink.ReportRunActivity(starting);
        }

        // The admitted run uses its default whatever happens next, and the defaulted path is reported even when a
        // re-entrant press already cancelled the run, because admission chose it for this press (ADR-0012).
        if (admitted.DefaultedDatabasePath is { } defaultedDatabasePath)
        {
            _sink.ReportDefaultedDatabasePath(defaultedDatabasePath, capturedDatabasePath);
        }

        return new AdmittedPress(admitted.Request, activeRun);
    }

    /// <summary>
    ///     Executes a run this module has already made active, reports how it ended, and hands the progress channel
    ///     back.
    /// </summary>
    /// <param name="request">The admitted request.</param>
    /// <param name="activeRun">
    ///     The active run state created by <see cref="StartAdmittedRunLocked" />. This method's <c>finally</c> clears
    ///     <see cref="_activeRun" /> and releases its cancellation source, which is only correct for the press that
    ///     created it.
    /// </param>
    /// <returns>A task that completes after the run finishes, fails, or observes cancellation.</returns>
    private async Task RunAdmittedAsync(ProcessingRunRequest request, ActiveRun activeRun)
    {
        try
        {
            // The token may already be cancelled by a press that re-entered during startup; the executor still enters
            // its worker and returns the cancelled outcome, so that press ends with the normal acknowledgement.
            var outcome = await _executor.ExecuteAsync(
                request,
                new RunProgressReporter(this, activeRun),
                activeRun.CancellationSource.Token);
            ReportOutcome(outcome);
        }
        // Every run failure takes this one route. Which failure is shown unwrapped — an Unresolvable Master, whose own
        // message already says what to do — is the failure renderer's decision, not a catch clause's (ADR-0006).
        catch (Exception ex)
        {
            lock (_lock)
            {
                ReportMessageLocked(ProcessingRunPresentation.RenderFailure(ex));
            }
        }
        finally
        {
            lock (_lock)
            {
                // Returning to no activity hands the progress channel back rather than blanking it: a Plugin List
                // refresh still scanning underneath this run keeps showing its own progress, by the ViewModel's
                // precedence rule. Clearing _activeRun before reporting ensures no press can find the run inactive yet
                // still cancel its source, nor cancel the source after the release below.
                _activeRun = null;
                _sink.ReportRunActivity(ActivityProjection.None);
            }

            // Released only after the executor has returned, so nothing still reads the token, and outside the lock
            // because every cancel happens under it and now finds no active run.
            activeRun.CancellationSource.Dispose();
        }
    }

    /// <summary>
    ///     Renders how the run ended and reports everything that outcome implies.
    /// </summary>
    /// <param name="outcome">The outcome the executor returned.</param>
    /// <remarks>
    ///     <see cref="ProcessingRunPresentation" /> decides the order the run's terminal facts reach the user, and the
    ///     Message List each one belongs to, and returns them as one ordered sequence. This module forwards that
    ///     sequence as it stands, in one loop under <see cref="_lock" />, so no report from the executor's thread can
    ///     interleave with it (#60). Every one of them is a message, and nothing goes to the transient channel: how a
    ///     run ended — its completion line, its plan, or its cancellation acknowledgement — is a terminal fact, and
    ///     reporting it there would only have it erased as the run hands the channel back (#60, #94).
    /// </remarks>
    private void ReportOutcome(ProcessingRunOutcome outcome)
    {
        var messages = ProcessingRunPresentation.Render(outcome);

        lock (_lock)
        {
            foreach (var message in messages)
            {
                ReportMessageLocked(message);
            }
        }
    }

    /// <summary>
    ///     Forwards one rendered message to the Message List Presentation chose for it, with the caller holding
    ///     <see cref="_lock" /> (#60).
    /// </summary>
    /// <param name="rendered">The message Processing Run Presentation rendered, already tagged with its list.</param>
    /// <remarks>
    ///     The list is passed through as data, so this module names no Message List of its own (ADR-0014).
    /// </remarks>
    private void ReportMessageLocked(RenderedMessage rendered)
    {
        _sink.AddMessage(rendered.List, rendered.Text);
    }

    /// <summary>
    ///     Renders one transient report from a run's progress channel and reports it, unless that run has ended or
    ///     cancellation has already been requested.
    /// </summary>
    /// <param name="runProgress">What the run said it is doing.</param>
    /// <param name="reportingRun">
    ///     The active run state of the run that reported. Its reference identity identifies the run: the active run is
    ///     the one <see cref="_activeRun" /> holds.
    /// </param>
    /// <remarks>
    ///     A report whose run is no longer the active one — or has already had cancellation requested by the user or
    ///     by disposal — is dropped without rendering, so a finished or cancelling run never replaces the
    ///     cancellation-requested status or puts a stale status back on the channel (#60).
    /// </remarks>
    private void ReportProgress(ProcessingRunProgress runProgress, ActiveRun reportingRun)
    {
        ArgumentNullException.ThrowIfNull(runProgress);

        lock (_lock)
        {
            if (!ReferenceEquals(_activeRun, reportingRun) || reportingRun.IsCancellationRequested)
            {
                return;
            }

            var activity = ProcessingRunPresentation.Render(runProgress, reportingRun.Activity.Value);
            reportingRun.Activity = activity;
            _sink.ReportRunActivity(activity);
        }
    }

    /// <summary>
    ///     An admitted press: the request to run and the active run state created for it inside the lock.
    /// </summary>
    /// <param name="Request">The request admission built.</param>
    /// <param name="ActiveRun">The run state owned by the press that runs it.</param>
    private sealed record AdmittedPress(ProcessingRunRequest Request, ActiveRun ActiveRun);

    /// <summary>
    ///     The single owned state of the currently active Processing Run, guarded by <see cref="_lock" />.
    /// </summary>
    /// <param name="cancellationSource">The run's cancellation source, released when the run finishes.</param>
    /// <param name="initialActivity">The starting activity rendered when the run was admitted.</param>
    private sealed class ActiveRun(CancellationTokenSource cancellationSource, ActivityProjection initialActivity)
    {
        public CancellationTokenSource CancellationSource { get; } = cancellationSource;

        public ActivityProjection Activity { get; set; } = initialActivity;

        public bool IsCancellationRequested { get; private set; }

        /// <summary>
        ///     Records that cancellation was requested and cancels the run's token source.
        /// </summary>
        /// <remarks>
        ///     Marking cancellation requested before cancelling ensures any synchronous token callback or racing worker
        ///     progress report already sees this run as cancelling.
        /// </remarks>
        public void RequestCancellation()
        {
            IsCancellationRequested = true;
            CancellationSource.Cancel();
        }
    }

    /// <summary>
    ///     The progress reporter one run is handed, which tags each report with the run it came from.
    /// </summary>
    /// <param name="owner">The module the run belongs to.</param>
    /// <param name="activeRun">
    ///     The active run state, used as the run's identity: a report that arrives once this is no longer the active
    ///     run, or once cancellation has been requested for it, is dropped by
    ///     <see cref="ProcessingRunControl.ReportProgress" />.
    /// </param>
    private sealed class RunProgressReporter(ProcessingRunControl owner, ActiveRun activeRun)
        : IProgress<ProcessingRunProgress>
    {
        /// <inheritdoc />
        public void Report(ProcessingRunProgress value)
        {
            owner.ReportProgress(value, activeRun);
        }
    }
}

/// <summary>
///     Where Processing Run Control reports everything a Processing Run shows the user, already rendered and in the
///     order it sequenced them; the messages of one outcome arrive in the order Processing Run Presentation returned
///     them.
/// </summary>
/// <remarks>
///     Processing Run Control calls every member while holding its lock, so an implementation sees reports from the UI
///     thread and the executor's thread in sequence (#60). A member may raise notifications that re-enter a press. The
///     User Workflow composes a sink adapter that implements it over the ViewModel, and tests implement it by recording
///     (ADR-0012, ADR-0014).
/// </remarks>
internal interface IProcessingRunControlSink
{
    /// <summary>
    ///     Clears every message list (errors, warnings, and information) at the start of a press that does not cancel.
    /// </summary>
    void ClearMessageLists();

    /// <summary>
    ///     Reports the database path admission chose for a press that had none.
    /// </summary>
    /// <param name="defaultedDatabasePath">The path the admitted run uses.</param>
    /// <param name="capturedDatabasePath">
    ///     The database path captured with the press, so an implementation can keep an edit made since rather than
    ///     overwrite it.
    /// </param>
    void ReportDefaultedDatabasePath(string defaultedDatabasePath, string? capturedDatabasePath);

    /// <summary>
    ///     Applies the run's rendered Workflow Activity; <see cref="ActivityProjection.None" /> hands the progress
    ///     channel back.
    /// </summary>
    /// <param name="runActivity">The rendered run activity.</param>
    void ReportRunActivity(ActivityProjection runActivity);

    /// <summary>
    ///     Adds one rendered message to the Message List its renderer chose, mirroring the ViewModel's own add-message
    ///     operation.
    /// </summary>
    /// <param name="list">The Message List the message belongs to, chosen by Processing Run Presentation.</param>
    /// <param name="message">The rendered text the user reads.</param>
    /// <remarks>
    ///     Processing Run Control forwards a rendered message's list as data rather than choosing a member per list, so
    ///     it names no Message List itself (ADR-0014). Rejecting a list that is not defined is the implementation's
    ///     concern, as it is for the Game Context sink; the sink adapter documents its own failure mode.
    /// </remarks>
    void AddMessage(MessageList list, string message);
}
