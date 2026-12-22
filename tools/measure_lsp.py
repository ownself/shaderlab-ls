#!/usr/bin/env python3
"""Standalone, stdlib-only synthetic LSP measurement; see stage5-baseline.md."""
import argparse
import ctypes
import hashlib
import json
import math
import os
from pathlib import Path
import platform
import queue
import statistics
import subprocess
import sys
import tempfile
import threading
import time


DECLARATIONS = ("struct Left { float field; };\nstruct Right { int field; };\n"
                "#if defined(FEATURE)\nLeft make();\n#else\nRight make();\n#endif\n")
SOURCE = ('Shader "T" {\nHLSLINCLUDE\n#include "calls.hlsl"\n'
          'float use() { return make().field; }\nENDHLSL\n'
          'SubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n'
          '} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }')
HOVER_LINES = sorted([
    "Conditional declaration analysis; variant not selected.",
    "Field float field", "Field int field",
    "Shared source: candidates from consuming Program entries; entry not selected.",
])


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def summary(samples):
    return {"count": len(samples), "samples_ms": samples,
            "median_ms": statistics.median(samples),
            "p95_nearest_rank_ms": sorted(samples)[math.ceil(.95 * len(samples)) - 1],
            "p95_note": "descriptive only; small sample" if len(samples) < 100 else "descriptive only"}


def memory(process):
    """Query only the child process; peak includes startup, not child processes."""
    if os.name != "nt":
        return {"status": "not measured (Windows-only stdlib query)"}
    from ctypes import wintypes

    class Counters(ctypes.Structure):
        _fields_ = [("cb", wintypes.DWORD), ("PageFaultCount", wintypes.DWORD)] + [
            (name, ctypes.c_size_t) for name in (
                "PeakWorkingSetSize", "WorkingSetSize", "QuotaPeakPagedPoolUsage",
                "QuotaPagedPoolUsage", "QuotaPeakNonPagedPoolUsage",
                "QuotaNonPagedPoolUsage", "PagefileUsage", "PeakPagefileUsage")]
    try:
        kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        psapi = ctypes.WinDLL("psapi", use_last_error=True)
        kernel.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
        kernel.OpenProcess.restype = wintypes.HANDLE
        kernel.CloseHandle.argtypes = [wintypes.HANDLE]
        psapi.GetProcessMemoryInfo.argtypes = [wintypes.HANDLE, ctypes.POINTER(Counters), wintypes.DWORD]
        psapi.GetProcessMemoryInfo.restype = wintypes.BOOL
        handle = kernel.OpenProcess(0x0400 | 0x0010, False, process.pid)
        if not handle:
            raise ctypes.WinError(ctypes.get_last_error())
        try:
            counters = Counters()
            counters.cb = ctypes.sizeof(counters)
            if not psapi.GetProcessMemoryInfo(handle, ctypes.byref(counters), counters.cb):
                raise ctypes.WinError(ctypes.get_last_error())
            return {"status": "measured", "working_set_bytes": counters.WorkingSetSize,
                    "peak_working_set_bytes": counters.PeakWorkingSetSize}
        finally:
            kernel.CloseHandle(handle)
    except (OSError, AttributeError) as exc:
        return {"status": "not measured", "reason": str(exc)}


class Client:
    def __init__(self, command, timeout):
        self.timeout = timeout
        self.messages = queue.Queue(maxsize=1024)
        self.stderr = bytearray()
        self.stderr_total = 0
        self.next_id = 0
        self.diagnostics = {}
        self.spawn_start = time.perf_counter()
        self.process = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                        stderr=subprocess.PIPE, shell=False)
        # A blocked pipe write is also bounded, not just reads of responses.
        self.watchdog = threading.Timer(timeout, self.process.kill)
        self.watchdog.daemon = True
        self.watchdog.start()
        threading.Thread(target=self.read_stdout, daemon=True).start()
        self.stderr_thread = threading.Thread(target=self.read_stderr, daemon=True)
        self.stderr_thread.start()

    def arm(self):
        self.watchdog.cancel()
        self.watchdog = threading.Timer(self.timeout, self.process.kill)
        self.watchdog.daemon = True
        self.watchdog.start()

    def read_stderr(self):
        while True:
            chunk = self.process.stderr.read(4096)
            if not chunk:
                return
            self.stderr_total += len(chunk)
            self.stderr.extend(chunk[:max(0, 65536 - len(self.stderr))])

    def read_stdout(self):
        try:
            stream = self.process.stdout
            while True:
                headers = {}
                size = 0
                while True:
                    line = stream.readline(8193)
                    require(line, "stdout EOF before shutdown completion")
                    size += len(line)
                    require(size <= 8192, "oversized protocol header / non-protocol stdout")
                    if line == b"\r\n":
                        break
                    key, value = line.decode("ascii").strip().split(":", 1)
                    require(key.lower() not in headers, "duplicate protocol header")
                    headers[key.lower()] = value.strip()
                length = int(headers["content-length"])
                require(0 < length <= 8 * 1024 * 1024, "invalid Content-Length")
                data = bytearray()
                while len(data) < length:
                    part = stream.read(length - len(data))
                    require(part, "truncated protocol body")
                    data.extend(part)
                message = json.loads(data)
                require(isinstance(message, dict) and message.get("jsonrpc") == "2.0",
                        "invalid JSON-RPC envelope")
                self.messages.put_nowait((time.perf_counter(), message))
        except Exception as exc:
            try:
                self.messages.put_nowait((time.perf_counter(), exc))
            except queue.Full:
                self.process.kill()

    def send(self, method, params, request_id=None):
        self.arm()
        message = {"jsonrpc": "2.0", "method": method}
        if params is not None or method == "shutdown":
            message["params"] = params
        if request_id is not None:
            message["id"] = request_id
        data = json.dumps(message, separators=(",", ":")).encode("utf-8")
        self.process.stdin.write(f"Content-Length: {len(data)}\r\n\r\n".encode("ascii") + data)
        self.process.stdin.flush()

    def receive(self, deadline):
        try:
            timestamp, message = self.messages.get(timeout=max(0, deadline - time.perf_counter()))
        except queue.Empty:
            raise RuntimeError("protocol response/diagnostics timeout") from None
        if isinstance(message, Exception):
            raise RuntimeError(f"transport failure: {message}")
        require("error" not in message, f"JSON-RPC error: {message}")
        if "method" in message:
            require("id" not in message, f"unexpected server request: {message}")
            if message["method"] == "textDocument/publishDiagnostics":
                params = message["params"]
                require(isinstance(params.get("diagnostics"), list), "invalid diagnostics")
                self.diagnostics[(params["uri"], params.get("version"))] = (timestamp, params["diagnostics"])
        return timestamp, message

    def request(self, method, params):
        self.next_id += 1
        started = time.perf_counter()
        self.send(method, params, self.next_id)
        while True:
            timestamp, message = self.receive(started + self.timeout)
            if "id" in message:
                require(message["id"] == self.next_id and "result" in message,
                        "unexpected response id or missing result")
                return message["result"], (timestamp - started) * 1000, timestamp

    def wait_diagnostics(self, uri, version, started):
        while (uri, version) not in self.diagnostics:
            _, message = self.receive(started + self.timeout)
            require("id" not in message, "unexpected response while waiting for diagnostics")
        return self.diagnostics.pop((uri, version))

    def close(self):
        self.request("shutdown", None)
        self.send("exit", None)
        # Intentionally leave stdin open: exit notification must terminate the server.
        code = self.process.wait(timeout=self.timeout)
        require(code == 0, f"server exit code {code}")
        self.watchdog.cancel()

    def dispose(self):
        self.watchdog.cancel()
        if self.process.poll() is None:
            self.process.kill()
        self.process.wait()
        self.stderr_thread.join(timeout=self.timeout)
        for stream in (self.process.stdin, self.process.stdout, self.process.stderr):
            stream.close()


def validate_definition(result, uri):
    require(isinstance(result, list) and len(result) == 2, "expected exactly two definitions")
    actual = []
    for item in result:
        require(item.get("uri") == uri, "definition URI mismatch")
        r = item["range"]
        actual.append((r["start"]["line"], r["start"]["character"],
                       r["end"]["line"], r["end"]["character"]))
        lines = DECLARATIONS.splitlines()
        require(r["start"]["line"] == r["end"]["line"] and
                lines[r["start"]["line"]][r["start"]["character"]:r["end"]["character"]] == "field",
                "definition range must select exact field text")
    require(sorted(actual) == [(0, 20, 0, 25), (1, 19, 1, 24)], "definition ranges mismatch")


def validate_hover(result):
    require(isinstance(result, dict), "expected nonempty hover")
    require(sorted(result["contents"]["value"].split("\n")) == HOVER_LINES,
            "hover must contain exact float/int conditional and shared-source text")
    require(result["range"] == {"start": {"line": 0, "character": 0},
                                "end": {"line": 0, "character": 0}}, "hover range mismatch")


def run_process(args, root):
    uri = (root / "main.shader").as_uri()
    header_uri = (root / "calls.hlsl").as_uri()
    client = Client(args.command, args.timeout)
    result = {}
    try:
        initialized, _, timestamp = client.request("initialize", {
            "processId": os.getpid(), "rootUri": root.as_uri(), "capabilities": {},
            "initializationOptions": {"includes": {"projectRoot": str(root)}}})
        require(isinstance(initialized.get("capabilities"), dict), "missing initialize capabilities")
        result["spawn_to_initialize_ms"] = (timestamp - client.spawn_start) * 1000
        client.send("initialized", {})
        client.send("textDocument/didOpen", {"textDocument": {
            "uri": uri, "languageId": "shaderlab", "version": 1, "text": SOURCE}})
        position = {"textDocument": {"uri": uri}, "position": {"line": 3, "character": 28}}
        samples = {"definition": [], "hover": []}
        for iteration in range(args.warm_samples + 1):
            for feature, validator in (("definition", lambda value: validate_definition(value, header_uri)),
                                       ("hover", validate_hover)):
                value, elapsed, _ = client.request("textDocument/" + feature, position)
                validator(value)
                if iteration == 0:
                    result["first_" + feature + "_ms"] = elapsed
                else:
                    samples[feature].append(elapsed)
        result["warm"] = {key: summary(value) for key, value in samples.items()}
        # A same-content edit is versioned and must publish the same diagnostic payload.
        _, baseline = client.wait_diagnostics(uri, 1, time.perf_counter())
        started = time.perf_counter()
        client.send("textDocument/didChange", {"textDocument": {"uri": uri, "version": 2},
                                              "contentChanges": [{"text": SOURCE + "\n"}]})
        timestamp, diagnostics = client.wait_diagnostics(uri, 2, started)
        require(diagnostics == baseline, "diagnostics changed after trailing-newline edit")
        result["edit_to_versioned_diagnostics_ms"] = (timestamp - started) * 1000
        # Unknown is a semantic negative control, never counted as successful latency.
        client.send("textDocument/didOpen", {"textDocument": {
            "uri": header_uri, "languageId": "hlsl", "version": 1,
            "text": DECLARATIONS.replace("Right make();", "Missing make();")}})
        value, _, _ = client.request("textDocument/definition", position)
        require(value == [], "Unknown must return empty definitions")
        value, _, _ = client.request("textDocument/hover", position)
        require(value is None, "Unknown must return null hover")
        client.send("textDocument/didClose", {"textDocument": {"uri": header_uri}})
        value, _, _ = client.request("textDocument/definition", position)
        validate_definition(value, header_uri)
        value, _, _ = client.request("textDocument/hover", position)
        validate_hover(value)
        result["semantic_checks"] = "passed: every positive response exact; Unknown empty/null; restored exact"
        result["diagnostics_check"] = {"status": "stable across versioned edit", "count": len(baseline)}
        result["memory_before_shutdown"] = memory(client.process)
        client.close()
        result["exit_code"] = client.process.returncode
        return result
    except Exception as exc:
        exc.measurement = result
        raise
    finally:
        client.dispose()
        result["stderr"] = {"total_bytes": client.stderr_total,
                            "first_65536_bytes": client.stderr.decode("utf-8", errors="replace")}


def artifact(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return {"path": str(path), "bytes": path.stat().st_size, "sha256": digest.hexdigest()}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--artifact", type=Path, required=True, help="actual managed DLL or native executable")
    parser.add_argument("--kind", choices=("managed", "native"), required=True)
    parser.add_argument("--revision", required=True, help="explicit source revision (record dirty state in metadata)")
    parser.add_argument("--configuration", required=True)
    parser.add_argument("--sdk", help="explicit SDK version; no SDK command is executed")
    parser.add_argument("--metadata", action="append", default=[], metavar="KEY=VALUE")
    parser.add_argument("--warm-samples", type=int, default=20)
    parser.add_argument("--cold-processes", type=int, default=3)
    parser.add_argument("--timeout", type=float, default=30, help="per-operation watchdog seconds")
    parser.add_argument("command", nargs=argparse.REMAINDER, help="-- executable argv ... (no shell)")
    args = parser.parse_args()
    if args.command[:1] == ["--"]:
        args.command = args.command[1:]
    if not args.command or args.warm_samples < 1 or args.cold_processes < 1 or not math.isfinite(args.timeout) or args.timeout <= 0:
        parser.error("command, positive sample counts and timeout required")
    args.artifact = args.artifact.resolve(strict=True)
    metadata = {}
    for pair in args.metadata:
        if "=" not in pair:
            parser.error("metadata must be KEY=VALUE")
        key, value = pair.split("=", 1)
        metadata[key] = value
    report = {"schema": 1, "status": "incomplete", "revision": args.revision,
              "configuration": args.configuration, "sdk": args.sdk or "not supplied",
              "metadata": metadata, "command_argv": args.command, "kind": args.kind,
              "host": {"os": platform.platform(), "machine": platform.machine(),
                       "cpu": platform.processor() or "not reported", "logical_cpu_count": os.cpu_count()},
              "artifact": artifact(args.artifact),
              "artifact_size_scope": "single file only; managed DLL excludes runtime and dependencies; native excludes sidecars",
              "samples": {"cold_processes": args.cold_processes, "warm_pairs_per_process": args.warm_samples},
              "runs": []}
    exit_code = 0
    try:
        with tempfile.TemporaryDirectory(prefix="shaderlab-measure-") as directory:
            root = Path(directory).resolve()
            (root / "calls.hlsl").write_text(DECLARATIONS, encoding="utf-8")
            (root / "main.shader").write_text(SOURCE, encoding="utf-8")
            report["fixture"] = {"project_root": str(root), "source": SOURCE, "header": DECLARATIONS}
            for _ in range(args.cold_processes):
                report["runs"].append(run_process(args, root))
        report["aggregate"] = {
            key: summary([run[key] for run in report["runs"]]) for key in (
                "spawn_to_initialize_ms", "first_definition_ms", "first_hover_ms",
                "edit_to_versioned_diagnostics_ms")}
        report["status"] = "passed"
    except Exception as exc:
        report["status"] = "failed"
        if hasattr(exc, "measurement"):
            report["runs"].append(exc.measurement)
        report["error"] = f"{type(exc).__name__}: {exc}"
        exit_code = 1
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(f"{report['status']}: {args.output}", file=sys.stderr)
    return exit_code


if __name__ == "__main__":
    sys.exit(main())
