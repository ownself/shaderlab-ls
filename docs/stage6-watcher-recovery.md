# Stage 6: watcher boundaries and explicit recovery

This closes the implementation slice for configured-root watcher registration and an explicit saved-dependency recovery command. It does **not** close Stage 6 as a whole or replace earlier historical test counts.

## Automatic coverage requested from the client

The server requests `workspace/didChangeWatchedFiles` only if the client advertises `capabilities.workspace.didChangeWatchedFiles.dynamicRegistration: true`.

Every registration retains the existing string glob `**/*.{shader,hlsl,cginc,cg,compute,json}`, evaluated by the client in its workspace folders. With `relativePatternSupport: true`, it additionally requests one relative pattern per actual configured include root:

```json
{"globPattern":{"baseUri":"file:///actual/configured/root","pattern":"**/*.{shader,hlsl,cginc,cg,compute,json}"},"kind":7}
```

Roots come from `IncludeConfiguration.ProjectRoot`, `SearchDirectories` (`includeDirectories`), and `UnityIncludeDirectory` (`unityIncludeDirectory`). Configure Builtin/Core locations through those actual settings; the server does not invent or discover external package roots for watchers. Roots are normalized, trailing separators removed, deduplicated with the platform path comparer, sorted, and capped at **64 relative roots**. The workspace glob is additional. Omitted roots are logged and require explicit recovery; the cap does not change semantic include configuration. Symlink aliases are not resolved.

Without relative-pattern support, only the workspace glob is requested; this does not establish external-root coverage. Without dynamic registration, no registration request is sent. Both cases log the explicit recovery command when roots/configuration exist. Client acceptance is not proof of event delivery, directory watching, or reliable operating-system watcher behavior.

## Configuration updates and bounded state

An unchanged canonical root set does not issue duplicate requests, including unrelated settings changes. A changed set first unregisters the old registration with `client/unregisterCapability`, using the LSP field **`unregisterations`** (the protocol's historical spelling), then registers the latest roots. A replacement-registration rejection can therefore leave no active automatic coverage; the rejection log directs the user to recovery. Rejected unregistration retains the owned ID for cleanup and no longer claims confirmed coverage; it does not claim the new roots are covered.

There is at most **one outstanding watcher request**, one owned registration ID (confirmed or uncertain), one confirmed root snapshot, and one attempted root snapshot. Each snapshot contains at most 64 roots. While a client delays its response, configuration changes do not accumulate requests. On response, the server reconciles against the current configuration, not an obsolete configuration generation. This intentionally serializes watcher transitions, so concurrent/out-of-order watcher responses cannot arise. Duplicate/untracked responses retain existing transport behavior. A registration error can mean partial client application, so its ID is retained as uncertain, never treated as confirmed coverage. Before any new ID can be registered, a later different root set must successfully unregister that owned ID. Failed cleanup retains the same ID and blocks new registrations; unchanged failed roots do not retry in a loop. Another different root set may retry cleanup, but cannot accumulate registration IDs. Explicit rescan recovers dependency data, not client watcher cleanup. A client that never responds can indefinitely delay automatic reconfiguration, but cannot disable the rescan command.

Transport completion callbacks run on the ordered dispatch worker, not the input reader. The async completion overload is awaited there and receives the current session cancellation token. It permits sending the next request without waiting for that request's response. Existing synchronous callbacks still work. The transport's existing 16-outbound-request budget remains unchanged; watcher requests consume at most one slot. The owned registration ID is stored before sending, so a possibly partial send cannot lose cleanup ownership. Send exceptions remove the transport callback, clear the pending watcher flag, retain the owned ID conservatively, log recovery, and propagate to the applicable failure boundary. Normal handler failures retain the existing handler boundary; response completion failures (synchronous or asynchronous, including unrelated cancellation exceptions) are logged without replying to a response and dispatch continues. Actual session cancellation still propagates. The asynchronous completion overload is internal, not a new public API. Shutdown/exit retire watcher transition intent. Both reconciliation and response callbacks require the running lifecycle state; late responses cannot initiate capability requests after shutdown. No timeout, polling, native filesystem watcher, sleeping loop, or background task is introduced.

## Explicit recovery command

The server advertises `executeCommandProvider.commands: ["shaderlab.rescanDependencies"]` regardless of watcher capabilities. Send a request, not a notification:

```json
{"jsonrpc":"2.0","id":42,"method":"workspace/executeCommand","params":{"command":"shaderlab.rescanDependencies","arguments":[]}}
```

`arguments` may be omitted or an empty array. Unknown commands and nonempty/non-array arguments return `-32602`. The command does not execute arbitrary shell/client commands. It captures stale registrations through `EntryDependencyStore.CaptureStale`, then republishes affected **open** consumers using their unchanged document versions. Registered uncached consumers retain the dependency store's mandatory freshness behavior. Fresh retained consumers do not receive needless publications. The response is `{"publishedDocuments":N}`; N counts open stale consumers submitted for publication, not client acknowledgements. With no include configuration there is nothing to scan and N is zero. Cancellation follows the normal request cancellation path; publication already completed before cancellation is not rolled back.

This scan checks captured file contents, failed lookups, and directory/package-discovery observations. It is not a workspace crawl and does not invalidate every analysis artificially. Newly saved external headers, deletions, recreations, and missed events can therefore be recovered without host edits or fake empty watched-file notifications. Open overlays remain authoritative; save/close an overlay if recovery should read its disk content.

### User action in Neovim (no configuration edit required)

Obtain the actual attached shaderlab client, then issue the standard request from the current buffer:

```lua
local client = assert(vim.lsp.get_clients({ bufnr = 0, name = "shaderlab_ls" })[1],
  "select the actual attached ShaderLab client name or ID")
local response, err = client:request_sync("workspace/executeCommand", {
  command = "shaderlab.rescanDependencies", arguments = {},
}, 10000, 0)
print(vim.inspect(response or err))
```

Client names are assigned by the user's existing setup. If its name differs, inspect `vim.lsp.get_clients({bufnr=0})` and use `vim.lsp.get_client_by_id(actual_id)` instead of assuming `shaderlab_ls`. The timeout is a client request timeout, not server polling. Other editors can use their LSP execute-command action or equivalent direct request.

Run recovery after known missed events, watcher rejection, changes outside covered roots, or suspected client watcher overflow. **LSP has no standard watcher-overflow notification**, so this is explicit/manual recovery, not automatic overflow detection or recovery.

## Focused validation

`WatcherRecoveryProtocolTests.cs` covers capability combinations, canonical deduplication, unchanged roots/unrelated settings, delayed responses and latest-root reconciliation, registration/unregistration rejection, late responses after shutdown, uncertain-ID cleanup before replacement and failed-cleanup ownership retention, the root cap, command validation, and real external-file modification/deletion/recreation with unchanged host versions and corrected definition locations. `OrderedDispatchProtocolTests.cs` additionally verifies synchronous/asynchronous completion failures, including unrelated cancellation exceptions, do not prevent a subsequent ordinary request from completing. Existing watched notification, coalescing, dependency-store and LSP lifecycle tests remain in the focused gate. No editor, native-AOT publish, full-suite, or performance run is implied by these tests.
