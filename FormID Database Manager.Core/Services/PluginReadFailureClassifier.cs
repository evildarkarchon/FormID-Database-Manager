using System.Runtime.ExceptionServices;
using Mutagen.Bethesda.Plugins.Exceptions;

namespace FormID_Database_Manager.Services;

/// <summary>
///     The single behind-the-seam classifier that decides what every Mutagen Plugin-read failure means by fault scope
///     (ADR-0006, ADR-0015, ADR-0016).
/// </summary>
/// <remarks>
///     <para>
///         A Plugin-read failure becomes the outcome for the narrowest thing it is a fact about, whichever phase it
///         arrives in; phase only limits which outcomes are reachable (ADR-0016). Every classification runs the same
///         pipeline in order:
///     </para>
///     <list type="number">
///         <item>
///             <description>
///                 Rethrow any <see cref="OperationCanceledException" /> anywhere in the inner-exception chain as the
///                 original cancellation, preserving its stack trace.
///             </description>
///         </item>
///         <item>
///             <description>
///                 Search the entire inner-exception chain for <see cref="MissingModException" /> or
///                 <see cref="MissingModMappingException" /> and fail the run as an
///                 <see cref="UnresolvableMasterException" /> (rule 1).
///             </description>
///         </item>
///         <item>
///             <description>
///                 Look through Mutagen's enrichment wrappers (<see cref="RecordException" />,
///                 <see cref="SubrecordException" />, and <see cref="ModGroupsMalformedException" />) to the cause
///                 (rule 3).
///             </description>
///         </item>
///         <item>
///             <description>
///                 Match the cause against the single Plugin-data family list (rule 2) or a bare
///                 <see cref="RecordException" /> (rule 3). Anything else fails the run as an
///                 <see cref="UnrecognizedPluginReadFailureException" /> naming the Plugin and phase (rule 7).
///             </description>
///         </item>
///     </list>
///     <para>
///         The diagnostic text is the classified cause's message (rule 6), falling back to the cause's runtime type name
///         when the message is blank so classification can never fail constructing a guarded diagnostic or exception.
///     </para>
/// </remarks>
internal static class PluginReadFailureClassifier
{
    /// <summary>
    ///     Rethrows the first <see cref="OperationCanceledException" /> in an exception's inner-exception chain,
    ///     starting with the exception itself, and returns normally when the chain contains none.
    /// </summary>
    /// <param name="exception">The exception caught while reading a Plugin or inspecting a record.</param>
    /// <exception cref="ArgumentNullException"><paramref name="exception" /> is null.</exception>
    /// <exception cref="OperationCanceledException">
    ///     The chain contains cancellation. The original instance is rethrown with its original stack trace.
    /// </exception>
    /// <remarks>
    ///     Mutagen enriches some failures by wrapping them, and a getter invoked through a dynamic proxy surfaces its
    ///     exception inside a <c>TargetInvocationException</c>. Checking the full chain keeps cancellation run control
    ///     flow so no catch can mistake it for a Failed Plugin, a Record Issue, or a fallback label.
    /// </remarks>
    internal static void RethrowIfCancellationPresent(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is OperationCanceledException cancellation)
            {
                ExceptionDispatchInfo.Capture(cancellation).Throw();
            }
        }
    }

    /// <summary>
    ///     Classifies a failure that ends a whole Plugin's read and, for a Plugin-data cause, returns the Failed Plugin
    ///     marker for <paramref name="phase" />, carrying the classified cause's non-blank diagnostic (ADR-0016).
    /// </summary>
    /// <param name="failure">The phase's failure, kept whole as the inner exception of whatever is raised.</param>
    /// <param name="pluginName">The selected Plugin being read, which every run failure names.</param>
    /// <param name="phase">The phase the failure arrived in, carried by the marker or the run failure.</param>
    /// <returns>The Failed Plugin marker, for the caller to throw from its own catch.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="failure" /> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="pluginName" /> is null or blank.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="phase" /> is not defined.</exception>
    /// <exception cref="OperationCanceledException">
    ///     <paramref name="failure" />'s chain contains cancellation, which is rethrown before any classification.
    /// </exception>
    /// <exception cref="UnresolvableMasterException">
    ///     <paramref name="failure" />'s chain contains a master-resolution failure.
    /// </exception>
    /// <exception cref="UnrecognizedPluginReadFailureException">The cause is not about the Plugin's data.</exception>
    /// <remarks>
    ///     This returns rather than throws so each caller's <c>throw</c> keeps the compiler's flow analysis intact.
    ///     Per-record extraction uses <see cref="ClassifyRecordIssue" /> instead, because a per-record failure is never
    ///     fatal to the Plugin (ADR-0016 rule 4).
    /// </remarks>
    internal static PluginReadException CreateFailedPluginFailure(
        Exception failure,
        string pluginName,
        PluginReadPhase phase)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginName);
        PluginReadPhaseGuard.ThrowIfUndefined(phase);

        var diagnosticMessage = ClassifyPluginDataDiagnostic(failure, pluginName, phase);
        return new PluginReadException(phase, diagnosticMessage, failure);
    }

    /// <summary>
    ///     Classifies a per-record getter failure with the shared Plugin-read classification and returns the non-blank
    ///     Record Issue diagnostic for a Plugin-data cause (ADR-0016 rules 4 and 6).
    /// </summary>
    /// <param name="failure">The exception a FormID or Entry getter raised.</param>
    /// <param name="pluginName">The selected Plugin being read, which every run failure names.</param>
    /// <returns>The classified Plugin-data cause's non-blank diagnostic message.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="failure" /> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="pluginName" /> is null or blank.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="failure" />'s chain contains cancellation.</exception>
    /// <exception cref="UnresolvableMasterException">
    ///     <paramref name="failure" />'s chain contains a master-resolution failure.
    /// </exception>
    /// <exception cref="UnrecognizedPluginReadFailureException">
    ///     The cause is not on the Plugin-data family list; carries <see cref="PluginReadPhase.ReadingRecords" />.
    /// </exception>
    /// <remarks>
    ///     A per-record failure is never fatal to the Plugin: a Plugin-data cause returns its diagnostic string rather
    ///     than a <see cref="PluginReadException" />. Getters throw raw exceptions, but the shared pipeline looks
    ///     through Mutagen's enrichment wrappers anyway so a wrapped cause is classified identically in every phase.
    /// </remarks>
    internal static string ClassifyRecordIssue(Exception failure, string pluginName)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginName);

        return ClassifyPluginDataDiagnostic(failure, pluginName, PluginReadPhase.ReadingRecords);
    }

    /// <summary>
    ///     The single Plugin-read classification pipeline shared by every Plugin-read phase (ADR-0016 rules 1, 2, 3, 6
    ///     and 7). Throws for cancellation, an Unresolvable Master, or an unrecognised cause, and returns the non-blank
    ///     diagnostic string for a Plugin-data cause.
    /// </summary>
    private static string ClassifyPluginDataDiagnostic(
        Exception failure,
        string pluginName,
        PluginReadPhase phase)
    {
        // The order is the decision: cancellation stays control flow, master failures beat Plugin-data families
        // regardless of wrapping, and only then is the cause inspected behind Mutagen's enrichment wrappers.
        RethrowIfCancellationPresent(failure);
        ThrowIfUnresolvableMaster(pluginName, failure);

        var cause = FindCause(failure);
        var diagnosticMessage = GetDiagnosticMessage(cause);
        if (IsPluginDataCause(cause))
        {
            return diagnosticMessage;
        }

        // Anything left without a Plugin-data cause is a failure the application does not recognise. It fails the run,
        // and names the Plugin so the user can deselect it (ADR-0016 rule 7). Its message is the cause's, as a Failed
        // Plugin's is (rule 6), because an enrichment wrapper such as ModGroupsMalformedException may carry wording
        // of its own that says nothing about the defect behind it.
        throw new UnrecognizedPluginReadFailureException(pluginName, phase, diagnosticMessage, failure);
    }

    /// <summary>
    ///     Classifies Mutagen's two master-resolution failures, found anywhere in the inner-exception chain, as an
    ///     Unresolvable Master that fails the Processing Run.
    /// </summary>
    /// <remarks>
    ///     This is a classification of its own ahead of the Plugin-data family list, not an entry in it. These failures
    ///     are not Plugin-specific: they are facts about the Data directory that would fail every selected Plugin
    ///     identically (ADR-0006, ADR-0015, issue #52). The whole chain is searched, and before the family list, so a
    ///     master failure that wraps a listed cause, or sits behind an enrichment wrapper, is never a Failed Plugin
    ///     (ADR-0016 rule 1). The first master failure from the top is the one reported.
    /// </remarks>
    private static void ThrowIfUnresolvableMaster(string pluginName, Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case MissingModException missingMod:
                    // ModPath is the first of the exception's keys, which is the only one here: Mutagen's
                    // separated-master path raises this per unresolved master, from a ModKey rather than a path, so it
                    // carries exactly one and that key has no directory to report — only its file name.
                    throw new UnresolvableMasterException(
                        pluginName,
                        missingMod.ModPath.ModKey.FileName.ToString(),
                        missingMod);
                case MissingModMappingException missingMapping:
                    // Mutagen reports only that no lookup was supplied, so there is no individual master to name.
                    throw new UnresolvableMasterException(pluginName, null, missingMapping);
            }
        }
    }

    /// <summary>
    ///     Finds a Plugin-read failure's cause behind Mutagen's enrichment wrappers (ADR-0016 rule 3), whether or not
    ///     it is about the Plugin's data.
    /// </summary>
    /// <remarks>
    ///     Only Mutagen's own enrichment wrappers (<see cref="RecordException" />, its subclass
    ///     <see cref="SubrecordException" />, and <see cref="ModGroupsMalformedException" />) are looked through. Any
    ///     other exception is the cause itself, so an unrecognised exception wrapping a listed one is the cause, and is
    ///     unrecognised: what wraps the data failure is not something the application knows to be about the Plugin. A
    ///     listed cause stops the walk even when it has an inner exception, so its message rather than the deepest one
    ///     is reported.
    /// </remarks>
    private static Exception FindCause(Exception failure)
    {
        var current = failure;
        while (!IsPluginDataFailureFamily(current)
               && current is RecordException or ModGroupsMalformedException
               && current.InnerException is { } inner)
        {
            current = inner;
        }

        return current;
    }

    /// <summary>
    ///     Decides whether a cause found by <see cref="FindCause" /> is about the Plugin's data (ADR-0016 rules 2
    ///     and 3).
    /// </summary>
    /// <remarks>
    ///     A <see cref="RecordException" /> can only be the cause when it has no inner exception, because
    ///     <see cref="FindCause" /> looks through any that has one. Mutagen raises it (a
    ///     <see cref="SubrecordException" /> among them) with no cause for data it rejects itself, so that one is a
    ///     Plugin-data cause; a <see cref="ModGroupsMalformedException" /> is only ever an enrichment, so with no cause
    ///     it is not.
    /// </remarks>
    private static bool IsPluginDataCause(Exception cause)
    {
        return IsPluginDataFailureFamily(cause) || cause is RecordException;
    }

    /// <summary>
    ///     The single Plugin-data family list every phase classifies against (ADR-0016 rule 2), apart from the bare
    ///     <see cref="RecordException" />, which <see cref="IsPluginDataCause" /> recognises by its having no cause.
    /// </summary>
    /// <remarks>
    ///     <see cref="InvalidDataException" /> comes from a short group read, <see cref="IndexOutOfRangeException" />
    ///     from truncated subrecord slices, and <see cref="RecordCollisionException" /> from duplicate FormKeys within
    ///     the Plugin. Keep the list narrow: whatever is not on it fails the run, which is how a defect in the
    ///     application or in Mutagen stays loud instead of passing for a broken Plugin.
    /// </remarks>
    private static bool IsPluginDataFailureFamily(Exception exception)
    {
        return exception is MalformedDataException
            or ArgumentException
            or OverflowException
            or IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or IndexOutOfRangeException
            or RecordCollisionException;
    }

    /// <summary>
    ///     Extracts a guaranteed non-blank diagnostic string from the classified cause, falling back to its runtime
    ///     type name when the cause carries a blank message.
    /// </summary>
    private static string GetDiagnosticMessage(Exception cause)
    {
        // Guarded downstream contracts (PluginReadException, UnrecognizedPluginReadFailureException,
        // PluginReadDiagnostic, and ProcessingWarning) all reject blank diagnostics, so a blank exception message must
        // degrade here rather than crashing failure reporting.
        return string.IsNullOrWhiteSpace(cause.Message) ? cause.GetType().Name : cause.Message;
    }
}
