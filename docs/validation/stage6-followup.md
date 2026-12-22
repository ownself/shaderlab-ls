# Stage 6 bounded measurement follow-up (tools only)

Stage 6 remains **open**. This supplements [the audit](stage6-measurement.md), not its historical measurements. No production, historical `measure_lsp.py`, editor or native changes. Worker HEAD: `e12b7f8`; unrelated pre-existing lockfile/plan edits remain untouched. The existing managed DLL was used without a new build: its SHA-256 and dirty source status are recorded in each report, not claimed as clean source provenance. Production/native acceptance at the user's older hash is not established by these tool changes.

## Reviewed surface and oracles

- `measure_stage6.py --memory-warmup-rounds N` retains every sample and the original full-run trend. The separate post-warmup trend selects rounds **strictly greater than N**, excluding initial round 0 even at default 0. It records regression, endpoint delta and last-versus-first window means (window size one third of selected observations, minimum one). Fewer than two usable points reports insufficient observations. N must be nonnegative and less than cycles. No automatic plateau, leak conclusion or forced GC. The existing actual-child-PID Windows observer and response oracles are unchanged.
- New `measure_stage6_followup.py --mode burst`: two constant-version-7 diagnostic hosts read the same physical empty header; an unrelated fixture has exact positive definitions. Each iteration measures a stable control, then empty→foreign and foreign→empty transitions. Physical replacement happens between ordered response barriers, with no dependency overlay. Each transition queues duplicate notifications before the unrelated definition request. Both hosts must publish within that ordered interval, unchanged version, with exact suppression/restoration payloads. Unrelated publications, wrong diagnostics, stale-only or missing host publications fail. Multiple correct publications are legal and counted; counts do **not** prove coalescing. Foreign suppression is an intentional current veto, not evidence that the original semantic errors disappeared.
- Burst request timing starts immediately before request send, after notifications are enqueued; it includes remaining queue wait, transport and processing, not handler-exclusive time. A second duration includes notification enqueue from burst start. Both transitions retain raw sequences, timestamps and per-host publication counts; distributions remain separate. Burst cap 48 leaves room below the inherited 64-frame admission limit; samples/warmups capped at 100, finite positive per-operation watchdog, generated notifications tiny. No timer debounce or scheduler instrumentation.
- `--mode external` requires explicit Builtin and Core roots and uses actual `includeDirectories` (the parsed configuration key), temp `projectRoot`, no Unity writes. Probes from `Stage5dIntegrationTests`: `unity_DeltaTime.x` and `JenkinsHash(1u)`. Definitions must point to the selected header and exact symbol bytes through UTF-16 ranges: one Builtin variable, four Core overloads at calibrated declaration ranges. URI percent encoding is normalized without admitting other files. Hover is pinned to the observed exact type/signature text plus the conditional-analysis notice and zero range. This is a finite supported group answer, not a claim overload resolution selected one signature. Empty responses fail. Completion is explicitly **NOT MEASURED** (no calibrated oracle). Separate first-sequential and hot distributions per feature/fixture, never pooled with synthetic timings.
- Reports include selected-header hashes, Core package metadata hash/name/version where present, caller-derived Builtin version provenance, tool hashes including new untracked tools, HEAD/status preserving leading porcelain whitespace, runtime inventory, launcher argv and child PID. They do not redistribute real header contents. Fixed declaration ranges intentionally fail on an incompatible corpus rather than silently recalibrating it.

## Worker sanity only

Focused tests: `python -m unittest discover -s tools -p test_measure_stage6.py -v`: **13 passed**. Five new tests cover memory windows/insufficient data, burst missing/stale/wrong-version/unrelated/duplicate-invalid publications, exact external URI/ranges/count, hover negatives, and nonnegative warmup budget. No heavy managed suite run.

Executed commands (reports under ignored `artifacts/stage6/`):

```text
python tools/measure_stage6.py --output artifacts/stage6/followup-memory-sanity.json --cold-processes 1 --hot-samples 3 --cycles 3 --memory-warmup-rounds 1
python tools/measure_stage6_followup.py --mode burst --output artifacts/stage6/followup-burst-sanity.json --samples 1 --watch-burst 8
python tools/measure_stage6_followup.py --mode external --output artifacts/stage6/followup-external-sanity.json --warmup 1 --samples 3 --builtin-root <unity-samples>/builtin_shaders_2020.3.13f1/CGIncludes --core-root <unity-samples>/OriginUnityURP/Library/PackageCache/com.unity.render-pipelines.core@10.5.1/ShaderLibrary
```

All final semantic runs passed and children exited 0. Memory: 3×80 analyzed opens, 9 dependency transitions, four memory samples; the two-point tail decreased ~8.27 MB private / ~7.68 MB working set, **not stability evidence**. Burst: one iteration, 8 notifications per transition, two transitions; one publication per host per transition observed, queue-inclusive query 6.63 / 3.23 ms. External: 3 hot samples per feature per kind after first+one warmup; observed p95 definition/hover Builtin definition 32.01 ms (hover raw samples remain in the report), Core 0.91/0.90 ms. Tiny descriptive samples only. Initial external calibration runs failed on exact hover wording and percent-encoded `@` URI spelling; validators were corrected against actual responses and selected-header bytes, then the entire small external run passed. No production workaround or empty-answer success.

## Parent formal execution results

Independent review **OK with notes**; corrected the sanity timing transcription mismatch against named reports. Parent 13 focused tool tests passed. The following three reports passed all oracles and each child exited 0:

- `artifacts/stage6/memory-100.json`: 100 rounds ×80 opened/queried/closed hosts, 300 dependency operations, no forced GC. Rounds 21–100 private-byte slope **−81,236 bytes/round**, endpoint change **−5.46 MB**; working-set slope **−77,143 bytes/round**, endpoint **−5.17 MB**. No sustained post-warmup growth observed in this bounded synthetic run; not a universal no-leak proof. Raw 101 observations retained.
- `artifacts/stage6/burst-32.json`: ten iterations, two disk transitions each, 32 notifications per transition. Both hosts refreshed once per transition, with exact diagnostic oracles and unrelated positive definitions. Queue-inclusive query p95 **7.35 ms** on foreign-header transitions and **4.64 ms** on empty-header restoration. This sample does not motivate timer debounce, but it does not prove the same under larger projects or measure internal merge counts.
- `artifacts/stage6/external-20.json`: 20 hot samples per feature/kind after three warmups. Builtin definition p95 **8.53 ms**, hover **17.22 ms**; Core definition **0.874 ms**, hover **0.937 ms**. Actual selected-header URI/range/type oracles passed. Completion remains unmeasured here; do not transfer synthetic completion results to external targets.

No production changes or full-suite/editor/native runs were needed for this measurement-only batch. External-root watcher delivery, recovery from undelivered overflow and explicit scheduling-scope decisions remain open; Stage 6 is not closed.

## Reproduce parent measurements

Do not run these formal commands until tool review passes. Rebuild the managed DLL explicitly if source provenance is required; preserve that build result separately. Suggested three bounded measurements:

```text
python tools/measure_stage6.py --output artifacts/stage6/followup-memory-long.json --cold-processes 1 --hot-samples 3 --warmup 3 --cycles 100 --memory-warmup-rounds 20 --pressure-documents 80
python tools/measure_stage6_followup.py --mode burst --output artifacts/stage6/followup-burst.json --samples 10 --watch-burst 32
python tools/measure_stage6_followup.py --mode external --output artifacts/stage6/followup-external.json --warmup 3 --samples 20 --builtin-root <unity-samples>/builtin_shaders_2020.3.13f1/CGIncludes --core-root <unity-samples>/OriginUnityURP/Library/PackageCache/com.unity.render-pipelines.core@10.5.1/ShaderLibrary
```

Residual gates: interpret sustained memory trends without automatic leak/no-leak inference; compare representative timings only after adequate samples; external completion remains unmeasured. Reliable client delivery for external-root watchers, reconfiguration and overflow/recovery handshake remain unresolved as documented in the audit. Timer debounce must remain an explicit decision based on burst evidence, not silently closed by low synthetic latency or observed publication counts. Background scheduling is not added. Consolidate eventual user actions (new native build/manual editor validation) only after functional convergence; no user action requested by this tool-only sanity package.
