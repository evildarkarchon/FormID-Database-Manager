# FormID Database Manager Context

This context covers building a searchable database of FormID records from Bethesda game plugins and FormID text files.

## Language

**FormID**:
A hexadecimal identifier for a record inside a Bethesda game plugin. A FormID is stored together with the Plugin it came from and a human-readable Entry.

**Plugin**:
A Bethesda game data file selected for processing, such as an `.esm`, `.esp`, or `.esl` file.
_Avoid_: Mod, except when referring to Mutagen type names.

**Ingested Plugin**:
A selected Plugin for which Plugin Ingestion stored one or more FormID records in the FormID Record Store. An Ingested Plugin may still produce Processing Warnings.
_Avoid_: Successful Plugin, processed Plugin.

**Skipped Plugin**:
A selected Plugin that a Processing Run did not store records for because it was not present in the Game Load Order, its file was unavailable, or it produced zero FormID records. It is reported as a warning and does not count as either an Ingested Plugin or Failed Plugin.
_Avoid_: Successful plugin, missing file error, ignored plugin.

**Failed Plugin**:
A selected Plugin whose ingestion could not complete because of a fatal Plugin-specific error, not because of a FormID Record Store failure. A Failed Plugin counts against the Processing Run summary, but does not by itself mean the whole Processing Run failed. A failure that is neither about the Plugin's data nor a Record Issue fails the Processing Run instead, naming the Plugin it was reading (ADR-0016).
_Avoid_: Run failure, warning, skipped plugin.

**Unresolvable Master**:
A master file a selected Plugin declares that the resolved Data directory cannot supply, on a GameRelease whose Game Load Order separates master files by type. It fails the whole Processing Run and names the master, rather than becoming a Failed Plugin, because it is a fact about the Data directory: every selected Plugin declares its game's main master, so all of them would fail identically (ADR-0006).
_Avoid_: Missing master error, broken plugin, bad load order.

**Plugin List**:
The loaded set of Plugins available for a selected GameRelease and game directory, including the user's current Plugin selection. Plugin names are unique and compared case-insensitively for membership and selection.
_Avoid_: Mod list, file list.

**Plugin List Source**:
The GameRelease and game directory from which a Plugin List is loaded. Advanced Mode can change which Plugins from that source appear in the Plugin List, but does not change the source itself.
_Avoid_: List context, scan target.

**Confirmed Plugin List**:
The most recently loaded Plugin List that still matches its Plugin List Source and can supply selected Plugins to a Processing Run. It remains valid while that same source is refreshed, but changing the source invalidates it immediately (ADR-0009). For a given Plugin List Source, the Plugin List answers whether it holds a Confirmed Plugin List, is still loading one, or cannot supply one.
_Avoid_: Cached Plugin List, stale Plugin List.

**Plugin Ingestion**:
The part of a Processing Run that reads selected Plugins in Plugin List order and produces FormID records for a FormID Record Store. Plugin Ingestion is best-effort across the selection: a Skipped Plugin or Failed Plugin does not prevent later selected Plugins from being attempted.
_Avoid_: Mod processing, plugin processing.

**Advanced Mode**:
A Plugin List display mode that includes base game Plugins that are normally hidden from Plugin selection.
_Avoid_: Show all, expert mode.

**Base Game Plugin**:
A Plugin that ships with a GameRelease — its master files and official add-ons — rather than one a user installed. Which Plugins these are is fixed per GameRelease and matched case-insensitively, so it is a constant table rather than anything detected on disk. The Plugin List hides Base Game Plugins unless Advanced Mode is on.
_Avoid_: Vanilla plugin, official plugin, stock master.

**GameRelease**:
The target Bethesda game or edition that determines plugin layout, base plugins, and database table selection.
_Avoid_: Game type, release enum.

**Supported GameRelease**:
A GameRelease this application can process — one with a FormID Record Store table name, a Base Game Plugin set, and Plugin overlay construction. Mutagen defines GameReleases this application does not support; only a Supported GameRelease can reach a Game Context or a Processing Run.
_Avoid_: Game type, supported game.

**Game Load Order**:
The ordered Plugin listings for a Supported GameRelease and canonical Data directory. It describes listing order and membership; whether a listed Plugin file is available is a separate fact.
_Avoid_: Plugin List, load-order snapshot, Mutagen load order.

**Game Context**:
What the user has selected that determines which Plugin List can be loaded: selected GameRelease, selected game directory, and Advanced Mode. A Game Context holds a game directory only together with a GameRelease, and only when the two make a Plugin List Source. A directory that cannot is refused when it is selected and leaves the Game Context as it was, so nothing downstream ever meets an unusable one. A directory in which no game is detected is refused the same way. It reports what the user has selected, and why a pick was refused or nothing was found, but shows none of it itself.
_Avoid_: Game selection, current game state.

**Game Installation**:
A Bethesda game present on disk at a directory: its GameRelease and the canonical Data directory derived from that directory. A Game Installation is detected from a directory, or located from a GameRelease through the platform's install records. A Game Installation is what is on disk; a Game Context is what the user selected.
_Avoid_: Game folder, install path, game directory.

**Entry**:
The human-readable label stored for a FormID, usually an EditorID or record name.
_Avoid_: Name value.

**Entry Extraction**:
The part of Plugin Ingestion that chooses the Entry stored for a FormID, preferring EditorID, then the Mutagen record name, then a Synthesized Entry. The name is read through Mutagen's required name aspect, which every named record type carries — including the ones that carry no optional one (ADR-0005).
_Avoid_: Name helper, record naming.

**Synthesized Entry**:
The Entry stored for a record that offers neither an EditorID nor a name, built from the Mutagen record type and the FormID as `[Npc_000802]`. It does not depend on whether the record was read from a binary overlay or in memory (ADR-0004).
_Avoid_: Fallback name, placeholder entry, type label.

**FormID text file**:
A pipe-delimited import file whose rows provide Plugin, FormID, and Entry values without reading binary plugins.
_Avoid_: List file, text import.

**FormID Text Ingestion**:
The part of a Processing Run that reads one FormID text file in row order and produces FormID records for a FormID Record Store. It skips malformed rows rather than failing, and identifies Plugins case-insensitively, noting each one the first time a valid row names it. Whether that Plugin is shown to the user is the Processing Run's decision, not FormID Text Ingestion's. It is the sibling of Plugin Ingestion for the other kind of run.
_Avoid_: Text import, list import, text file reader.

**FormID Record Store**:
The persisted collection of FormID records for a single GameRelease, regardless of whether records came from plugin ingestion or a FormID text file.
_Avoid_: Database writer, write path.

**Update Mode**:
An ingestion mode that replaces existing FormID records for each successfully ingested Plugin before storing the new records for that Plugin. Skipped Plugins do not delete existing records; Plugin matching is case-insensitive, while stored Plugin values preserve their source casing.
_Avoid_: Full database refresh, exact-case replacement.

**Processing Run**:
A single execution that turns either selected Plugins or one FormID text file into records in a FormID Record Store for one GameRelease. A Processing Run is scoped by its Update Mode and ends as completed, completed with warnings, completed with failures, cancelled, or failed. A Processing Run can also be a Dry Run, which reports the work it would do instead of storing any records.
_Avoid_: Processing job, import task, plugin processing.

**Processing Warning**:
A user-visible condition from a Processing Run that did not stop ingestion, such as a Skipped Plugin or a Record Issue. Processing Warnings can make a Processing Run complete with warnings but do not count as failed.
_Avoid_: Non-fatal error, ignored error.

**Record Issue**:
A failure reading one record's FormID or Entry during Plugin Ingestion. It costs at most that record's row, or only its Entry when a Synthesized Entry can stand in, and is counted in its Plugin's Processing Warning. It never makes a Failed Plugin, and none is dropped without being counted (ADR-0016).
_Avoid_: Ignorable error, record error, recoverable error.

**Processing Run Outcome**:
How one Processing Run ended, as a value its caller can inspect rather than prose it has to reconstruct from status strings and exception types. There is one case per kind of run — selected Plugins, one FormID text file, and a Dry Run — each carrying the report that run already produced, plus cancellation. Failure is deliberately not an Outcome: an Unresolvable Master and any unexpected internal failure leave a run as exceptions (ADR-0007), and a request that Processing Run Admission refuses never becomes a run at all (ADR-0010).
_Avoid_: Run result, run status, processing status.

**Processing Run Admission**:
The decision, made before a Processing Run exists, of whether the user's request to start one becomes a run, and which run. It either admits the run or refuses it with a reason the user can act on, such as no game selected, a Plugin List still loading or that failed to load, or no Plugins selected. A refused request is neither a Processing Run Outcome nor a failure, because no run ever started (ADR-0010).
_Avoid_: Validation, pre-flight check, request creation.

**Processing Run Control**:
The single owner of whether a Processing Run is active. It decides each press of the run button: it starts the run Processing Run Admission admits, reports a refusal, or cancels the run already active. It holds the active run's cancellation from the moment the run is admitted until the run ends, so a cancel pressed before the run has begun working still cancels it. It reports everything a run shows the user, but writes none of it itself.
_Avoid_: Run session, run gate, run manager.

**Processing Run Plan**:
What a Dry Run reports: the work a Processing Run would do, stated only as far as it can be known without enumerating a single FormID record. For selected Plugins it is one entry per selected Plugin, in selection order — would ingest, would skip because the Plugin is not in the Game Load Order or its file is unavailable, or would fail to open. For a FormID text file it is whether the file is there and how large it is. A Plan therefore cannot predict the third Skipped Plugin reason, zero FormID records, which only enumeration can establish.
_Avoid_: Preview, estimate, simulation, dry-run result.

**Dry Run**:
A Processing Run that produces a Processing Run Plan instead of records. It opens no FormID Record Store and needs no database path, but does every step before that: a selected-Plugin Dry Run reads the Data directory from its request's Plugin List Source, reads the Game Load Order, prepares Plugin-read state, and opens each selected Plugin's overlay, so an Unresolvable Master fails a Dry Run exactly as it fails a real run. A FormID text Dry Run neither opens nor parses the file, because counting its rows is what an import does, not what a plan can claim.
_Avoid_: Test run, preview mode, simulated run, no-op run.

**Processing Run Presentation**:
The single module that turns a Processing Run's typed reports — what it is doing while it runs, and its Processing Run Outcome — into the wording the user reads. It is a pure renderer: it returns what a report implies and writes nothing, so every ViewModel write for a run stays with the User Workflow. This makes it a role-only mirror of the Plugin List Presentation Adapter, which does write the ViewModel (ADR-0007).
_Avoid_: Status formatter, message builder, run adapter.

**User Workflow**:
The end-to-end user interaction that turns a selected GameRelease, a game directory or FormID text file, Plugin selections, database path, and Update Mode into one FormID processing run.
_Avoid_: UI event flow, MainWindow logic.

**Workflow Activity**:
One reportable activity that owns the User Workflow's progress channel: either a Processing Run or a Plugin List refresh. Exactly one module reports each — Processing Run Control reports run activity, the Plugin List Presentation Adapter reports scan activity — so neither can overwrite the other's report. Run activity takes precedence over scan activity while it is active; scan activity shows otherwise. The progress channel is transient: it shows what an activity is doing now, and is overwritten or cleared as activity changes. Terminal facts about a Processing Run that must outlive it — how it ended, its errors, its Processing Warnings, its Processing Run Plan, and its cancellation acknowledgement — go to the Message Lists instead, which is where the user looks for what a run did rather than what it is doing.
_Avoid_: Progress state, busy state, status update, processing status.

**Message List**:
One of three lists — errors, warnings, and information — where the user reads what an activity did, as opposed to the progress channel, which shows what an activity is doing now. Every press of the run button that does not cancel a run starts all three lists over, so what the user reads afterwards is only what that press produced; each list keeps only its most recent entries.
_Avoid_: Log, message log, status messages, notifications.
