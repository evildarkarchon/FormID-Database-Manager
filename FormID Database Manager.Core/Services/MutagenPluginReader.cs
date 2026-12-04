using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Records;

namespace FormID_Database_Manager.Services;

/// <summary>
///     The production Plugin read adapter: opens Mutagen overlays, enumerates their major records lazily through
///     <see cref="EntryExtraction" />, and delegates every Mutagen failure classification to
///     <see cref="PluginReadFailureClassifier" /> (ADR-0006, ADR-0015, ADR-0016).
/// </summary>
internal sealed class MutagenPluginReader : IPluginReader
{
    private readonly EntryExtraction _entryExtraction = new();
    private readonly Func<SupportedGameRelease, string, BinaryReadParameters, IModDisposeGetter> _openOverlay;

    /// <summary>
    ///     Creates the production adapter, which opens each Plugin through its Supported GameRelease's overlay factory.
    /// </summary>
    internal MutagenPluginReader()
        : this(static (release, pluginPath, readParameters) => release.CreateOverlay(pluginPath, readParameters))
    {
    }

    /// <summary>
    ///     Creates the adapter with a replacement for the overlay factory call. This is the adapter's whole test seam.
    /// </summary>
    /// <param name="openOverlay">Opens the resolved Plugin path for the already-resolved Supported GameRelease.</param>
    /// <remarks>
    ///     The delegate receives the resolved Supported GameRelease row, so capability validation and the GameRelease
    ///     lookup necessarily run before it and stay outside it. Keep this one delegate the whole seam; ADR-0008
    ///     removed a multi-delegate constructor of the kind it would otherwise grow into.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="openOverlay" /> is null.</exception>
    internal MutagenPluginReader(
        Func<SupportedGameRelease, string, BinaryReadParameters, IModDisposeGetter> openOverlay)
    {
        _openOverlay = openOverlay ?? throw new ArgumentNullException(nameof(openOverlay));
    }

    /// <inheritdoc />
    public IOpenedPlugin Open(SelectedPluginReady readyPlugin)
    {
        // OpenOverlay runs first and null-checks readyPlugin before its PluginName is read.
        return new OpenedPlugin(OpenOverlay(readyPlugin), readyPlugin.PluginName, _entryExtraction);
    }

    /// <summary>
    ///     Opens one ready selected Plugin as a Mutagen overlay, delegating any opening failure to
    ///     <see cref="PluginReadFailureClassifier" />.
    /// </summary>
    /// <param name="readyPlugin">The selected Plugin path and capability prepared by production Game Load Orders.</param>
    /// <returns>The disposable Mutagen overlay for the capability's Supported GameRelease.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="readyPlugin" /> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     The capability identifies a GameRelease this application does not support.
    /// </exception>
    /// <exception cref="InvalidOperationException">The capability belongs to an incompatible adapter.</exception>
    /// <exception cref="PluginReadException">
    ///     Opening failed with a Plugin-data cause; the phase is <see cref="PluginReadPhase.OpeningPlugin" /> and
    ///     <see cref="Exception.Message" /> carries the classified cause's diagnostic.
    /// </exception>
    /// <exception cref="UnresolvableMasterException">
    ///     The failure's chain contains a master-resolution failure; the Mutagen exception is the inner exception.
    /// </exception>
    /// <exception cref="UnrecognizedPluginReadFailureException">
    ///     Opening failed for any other reason; it names the selected Plugin, carries
    ///     <see cref="PluginReadPhase.OpeningPlugin" />, and keeps the original exception as its inner exception.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    ///     The failure's chain contains cancellation, which is rethrown before any classification.
    /// </exception>
    private IModDisposeGetter OpenOverlay(SelectedPluginReady readyPlugin)
    {
        ArgumentNullException.ThrowIfNull(readyPlugin);

        // Validate adapter ownership before delegating to any Supported GameRelease factory or filesystem work.
        var payload = readyPlugin.ReadCapability.RequirePayload<MutagenPluginReadCapabilityPayload>();
        // Resolved outside the try: an unsupported GameRelease is a programming error, and the ArgumentOutOfRangeException
        // it raises would otherwise be normalized into a Failed Plugin by the Plugin-read classification below, whose
        // family list deliberately treats ArgumentException as a malformed-Plugin signal from Mutagen.
        var release = SupportedGameReleases.ForRelease(payload.GameRelease);

        try
        {
            return _openOverlay(release, readyPlugin.ResolvedPluginPath, payload.ReadParameters);
        }
        catch (Exception ex)
        {
            // Cancellation, an Unresolvable Master, and an unrecognised cause all leave from inside the classifier;
            // only a Plugin-data cause returns, and while opening that can only mean a Failed Plugin.
            // The application-owned marker prevents arbitrary adapter failures from becoming Failed Plugins.
            throw PluginReadFailureClassifier.CreateFailedPluginFailure(
                ex,
                readyPlugin.PluginName,
                PluginReadPhase.OpeningPlugin);
        }
    }

    /// <summary>
    ///     One opened Mutagen overlay behind the seam. Its owner disposes it, which disposes the overlay.
    /// </summary>
    /// <param name="overlay">The overlay opening produced; owned by this instance from here on.</param>
    /// <param name="pluginName">The selected Plugin the overlay was opened for, which every run failure names.</param>
    /// <param name="entryExtraction">The adapter's per-record Entry Extraction rules.</param>
    private sealed class OpenedPlugin(IModDisposeGetter overlay, string pluginName, EntryExtraction entryExtraction)
        : IOpenedPlugin
    {
        /// <inheritdoc />
        public IEnumerable<FormIdRecord> ReadRecords(
            Action<string> reportRecordIssue,
            CancellationToken cancellationToken)
        {
            // Checked here rather than in the iterator, whose body (argument checks included) runs only on first use.
            ArgumentNullException.ThrowIfNull(reportRecordIssue);
            return EnumerateRecords(reportRecordIssue, cancellationToken);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            overlay.Dispose();
        }

        /// <summary>
        ///     Lazily extracts storable records from the opened overlay, applying the enumeration and per-record
        ///     rules.
        /// </summary>
        /// <param name="reportRecordIssue">
        ///     Receives every Record Issue in observation order, as the classified cause's non-blank diagnostic.
        /// </param>
        /// <param name="cancellationToken">Checked once per record.</param>
        /// <returns>The lazy sequence consumed inside the Store's atomic Plugin write.</returns>
        /// <exception cref="PluginReadException">
        ///     Starting or advancing enumeration failed with a Plugin-data cause in
        ///     <see cref="PluginReadPhase.ReadingRecords" />.
        /// </exception>
        /// <exception cref="UnresolvableMasterException">
        ///     Enumeration, or a record's FormID or Entry getter, failed resolving one of the Plugin's masters.
        /// </exception>
        /// <exception cref="UnrecognizedPluginReadFailureException">
        ///     Enumeration, or a record's FormID or Entry getter, failed with a cause the application does not recognise.
        /// </exception>
        /// <exception cref="OperationCanceledException">
        ///     <paramref name="cancellationToken" /> requests cancellation, or a failure while reading carries one.
        /// </exception>
        private IEnumerable<FormIdRecord> EnumerateRecords(
            Action<string> reportRecordIssue,
            CancellationToken cancellationToken)
        {
            using var records = CreateRecordEnumerator();

            while (MoveNextRecord(records))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (entryExtraction.TryExtract(records.Current, pluginName, reportRecordIssue) is { } record)
                {
                    yield return record;
                }
            }
        }

        /// <summary>
        ///     Starts the Mutagen record enumerator, delegating any failure to
        ///     <see cref="PluginReadFailureClassifier" /> in the reading-records phase.
        /// </summary>
        /// <returns>The lazy major-record enumerator.</returns>
        /// <exception cref="PluginReadException">Starting failed with a Plugin-data cause.</exception>
        /// <exception cref="UnresolvableMasterException">Starting failed resolving a master.</exception>
        /// <exception cref="UnrecognizedPluginReadFailureException">Starting failed for an unrecognised cause.</exception>
        /// <exception cref="OperationCanceledException">The failure carries a cancellation.</exception>
        private IEnumerator<IMajorRecordGetter> CreateRecordEnumerator()
        {
            try
            {
                return overlay.EnumerateMajorRecords().GetEnumerator();
            }
            catch (Exception ex)
            {
                // Every failure is caught so the classifier decides fault scope; any exception raised here leaves
                // through the Store's atomic Plugin write and rolls back records already yielded.
                throw PluginReadFailureClassifier.CreateFailedPluginFailure(
                    ex,
                    pluginName,
                    PluginReadPhase.ReadingRecords);
            }
        }

        /// <summary>
        ///     Advances a lazy Mutagen enumerator, delegating any failure to
        ///     <see cref="PluginReadFailureClassifier" /> in the reading-records phase.
        /// </summary>
        /// <param name="records">The active major-record enumerator.</param>
        /// <returns><see langword="true" /> when another record is available.</returns>
        /// <exception cref="PluginReadException">Advancing failed with a Plugin-data cause.</exception>
        /// <exception cref="UnresolvableMasterException">Advancing failed resolving a master.</exception>
        /// <exception cref="UnrecognizedPluginReadFailureException">Advancing failed for an unrecognised cause.</exception>
        /// <exception cref="OperationCanceledException">The failure carries a cancellation.</exception>
        private bool MoveNextRecord(IEnumerator<IMajorRecordGetter> records)
        {
            try
            {
                return records.MoveNext();
            }
            catch (Exception ex)
            {
                // Mutagen's generated enumeration wraps every failure leaving MoveNext in a RecordException, so the
                // classifier looks through enrichment wrappers to decide fault scope (ADR-0016 rule 3).
                throw PluginReadFailureClassifier.CreateFailedPluginFailure(
                    ex,
                    pluginName,
                    PluginReadPhase.ReadingRecords);
            }
        }
    }
}
