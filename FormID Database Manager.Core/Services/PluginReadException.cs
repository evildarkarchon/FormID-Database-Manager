namespace FormID_Database_Manager.Services;

/// <summary>
///     Reports a Failed Plugin from either read phase: opening the Plugin, or reading its records.
/// </summary>
/// <remarks>
///     It stays an exception rather than a result value because the Store consumes the record stream inside its atomic
///     Plugin write, and an exception thrown through that write is what rolls the half-read Plugin back. Only the
///     application raises it, which is what keeps arbitrary adapter failures from becoming Failed Plugins.
/// </remarks>
internal sealed class PluginReadException : Exception
{
    /// <summary>
    ///     Creates a Failed Plugin marker for one Plugin-read failure.
    /// </summary>
    /// <param name="phase">The read phase that failed.</param>
    /// <param name="diagnosticMessage">
    ///     The non-blank underlying Plugin-read message reported on the Failed Plugin, exposed through
    ///     <see cref="Exception.Message" />.
    /// </param>
    /// <param name="innerException">The Mutagen or filesystem exception retained for diagnostics.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="phase" /> is not defined.</exception>
    /// <exception cref="ArgumentException"><paramref name="diagnosticMessage" /> is null or blank.</exception>
    public PluginReadException(
        PluginReadPhase phase,
        string diagnosticMessage,
        Exception? innerException = null)
        : base(ValidateArguments(phase, diagnosticMessage), innerException)
    {
        Phase = phase;
    }

    /// <summary>
    ///     The read phase that failed.
    /// </summary>
    public PluginReadPhase Phase { get; }

    private static string ValidateArguments(PluginReadPhase phase, string diagnosticMessage)
    {
        PluginReadPhaseGuard.ThrowIfUndefined(phase);
        // Checked before Exception's constructor, which accepts a null or blank message and substitutes default text
        // or empty prose in place of the underlying diagnostic.
        ArgumentException.ThrowIfNullOrWhiteSpace(diagnosticMessage);
        return diagnosticMessage;
    }
}
