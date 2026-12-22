# Stage 6: bounded queued watched-file coalescing

This is partial scheduling work, not completion of Stage 6. Timer-based debounce, background semantic parallelism, and performance claims are explicitly deferred.

## Dispatch contract

`JsonRpcConnection.ProcessQueuedAsync` looks ahead only when its single ordered worker is about to dispatch a watched-file notification. It never waits for more input. Only already-admitted, consecutive `workspace/didChangeWatchedFiles` notifications with nonempty, structurally valid `changes` arrays can join that invocation. Each event must have a string `uri` and an Int32 `type`, matching the existing handler's atomic validation. Events retain wire order and duplicates; path deduplication remains the handler's responsibility.

Requests (including watched-file requests), responses, document open/change/close/save, configuration changes, all other notifications, malformed envelopes/parameters/events, and empty arrays stop lookahead. In particular, a valid notification before an invalid notification still executes; invalid trailing events cannot invalidate the earlier notification. Empty arrays retain their standalone full-rescan meaning. Unknown integer types and non-file/invalid URI strings remain in the merged array, preserving the handler's full-scan fallback.

Only the number of redundant intermediate watched-handler invocations/diagnostic publications changes. Each merged batch passes through the existing lifecycle gate and actual watched handler once. There are no new semantic tasks, timers, cancellation lifetimes, providers, dependencies, or serialization reflection. `$/cancelRequest` keeps its existing out-of-band admission behavior, including cancellation of queued requests.

## Bounds and ownership

The existing admission limits remain **64 active plus queued original frames** and **32 MiB cumulative original frame bodies** (`JsonRpcConnection.MaximumOutstandingFrames` / `MaximumOutstandingBytes`). The actual per-frame limit is **16 MiB**, not 32 MiB (`MessageFraming.MaximumContentBytes`). None of these limits is raised or bypassed.

A merge consumes at most **16 original notifications** with at most **32 KiB total original body bytes**. Larger notifications still execute individually. Original bodies are neither replaced nor re-admitted: every consumed original remains charged until the awaited merged handler finishes or fails. The caller releases the first original, and a `finally` releases the other consumed originals. The existing reader still fails closed on overflow rather than blocking cancellation behind dispatch.

Serialization uses a fixed, non-expanding **256 KiB scratch buffer**. The 32 KiB input bound accommodates worst-case JSON escaping expansion (at most sixfold), envelope overhead, and the writer's bounded buffering. The merged body is parsed from a slice of that buffer rather than copied into another byte array. The buffer is additional transient transport memory, **not** covered by the 32 MiB original-body admission counter. JSON parser metadata and writer working storage also remain additional allocations, bounded by the merge input/output limits; the original admission budget was never a total-process-memory cap.

## Focused validation

`WatchedCoalescingProtocolTests` uses a blocked first handler and an explicit EOF/admission signal (or ingested cancellation acknowledgement), not sleeps. It covers ordered merging and duplicate retention; request/document/configuration/other-notification barriers; malformed and empty barriers; unknown fallback events; count/byte limits; actual server dispatch/publication with a malformed trailing batch; and retained-original accounting while a merged handler blocks, including overflow cancellation with input open.

The focused gate is `WatchedCoalescingProtocolTests`, `OrderedDispatchProtocolTests`, and `LspServerTests` (which includes `WatchedNotificationProtocolTests.cs`). Full-suite, editor, corpus, native, and performance gates are outside this change. Transport review remains required.
