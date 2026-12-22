# Stage 6: single-notification selective watched-file freshness

`workspace/didChangeWatchedFiles` validates the complete changes array before acting. Within that notification it normalizes actual file URI paths with `WorkspaceFileProvider.Normalize`, deduplicates with the provider's platform path comparer, and captures one stale-entry union before publishing in registration order. Duplicate paths and multiple dependencies of one entry do not cause repeated publication. This is not cross-message debounce: there is no timer, scheduler, background work, new queue or global analysis cache.

## Candidate selection

`EntryDependencyStore.CaptureStaleAffectedBy` uses live reverse file edges (including missing reads and reads appended after registration). Exact paths select their readers. Ancestor notifications also select descendant indexed file paths, covering deleted or renamed parent directories without checking whether the event path still exists.

Snapshots' current directory observations are checked in memory, including observations appended after registration. A notification at, below, or above an observed directory parent selects the snapshot conservatively, with directory-separator boundaries and platform case comparison. For example a new file inside a newly created `PackageCache/com.example@version` can select a snapshot that captured `CaptureDirectories(PackageCache, "com.example@*")`, even when the cache parent was initially absent. The existing `IsCurrent` directory enumeration then compares actual immediate matching directory membership; a descendant event alone does not imply staleness. Unmatched package directories do not force publication.

Only the candidate union receives filesystem freshness checks. Directory selection is deliberately not a second maintained reverse index: it examines current directory-observation metadata on registered snapshots. Ancestor matching scans indexed file names. Worst-case metadata work is proportional to notification paths times indexed file paths and captured directory roots; it is not claimed to be constant-time routing. Existing read/enumeration and message limits remain unchanged; no new batch-size cap is imposed.

## Fallback and compatibility

Empty changes, unknown integer event types, non-file or unrecognized URIs, URI query/fragment ambiguity, and URI/path conversion failures request the legacy full-registration freshness scan. Noninteger types or nonstring URI fields still reject the complete notification atomically as before. There is no standardized overflow event added here. Configuration refresh remains on the existing configuration path, not inferred from arbitrary JSON file events.

A well-formed unrelated file notification intentionally no longer discovers unrelated silent disk mutations. Query-time analysis freshness checks and conservative fallback notifications still discover those mutations. Publication guards and existing overlay/configuration identities are unchanged. Candidate selection is conservative; actual `IsCurrent` comparison remains the authority, so unchanged content does not republish.

## Evidence and limits

- `WatchedDependencyInvalidationTests`: deduplicated normalized unions, registration order, missing-read growth, unrelated stale exclusion, replacement/removal/clear, creation/deletion, parent events, directory boundary handling, late package captures and actual matching membership freshness, cancellation.
- `WatchedNotificationProtocolTests` (partial `LspServerTests`): real temp-file mutation via an ordered protocol test handler, atomic invalid trailing event, two shared hosts published once each, unrelated stale host deferred, then conservative rescans for empty/non-file/unrecognized/type-unknown notifications.
- Existing `EntryDependency*`, `LspServerTests` (including dependency protocol tests), and `Stage5dDependencyProtocolTests` are the focused regression boundary.

These tests establish observable selection/freshness/publication behavior, not a measured count of filesystem reads or a Unity-scale performance result. No editor, native, corpus, full-suite or performance validation is claimed.
