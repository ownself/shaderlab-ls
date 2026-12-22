#!/usr/bin/env python3
"""Bounded, stdlib-only signature-help overlay probe. Never writes source files.

Supply the native server argv after --. JSON output records observations, not a
semantic pass/fail assertion. Reuses measure_lsp.Client's transport and watchdog.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import queue
import sys
import time

from measure_lsp import Client


SOURCE = Path(os.environ.get("SHADERLAB_PROBE_SOURCE", "path/to/UnityProject/Assets/ShaderLabLSAcceptance/stage4_openmacro.hlsl"))
PROJECT = SOURCE.parents[2]
CALL = "f(1,2)"
CASES = (("complete", CALL, 2), ("emptycomma", "f(,)", 2),
         ("emptyclose", "f(,)", 3), ("prefixclose", "f(1,)", 4),
         ("restored", CALL, 2))
MINIMAL = "float f(int a, int b);\nfloat f(int c, int d, int e);\nfloat use() { return f(1,2); }\n"


class ProbeClient(Client):
    def __init__(self, command, timeout):
        self.notifications = []
        super().__init__(command, timeout)

    def receive(self, deadline):
        # Unlike the measurement harness, retain JSON-RPC errors verbatim.
        try:
            timestamp, message = self.messages.get(timeout=max(0, deadline - time.perf_counter()))
        except queue.Empty:
            raise RuntimeError("protocol response timeout") from None
        if isinstance(message, Exception):
            raise RuntimeError(f"transport failure: {message}")
        if "method" in message:
            self.notifications.append({"elapsed_ms": (timestamp - self.spawn_start) * 1000,
                                       "message": message})
            if "id" in message:
                raise RuntimeError(f"unexpected server request: {message}")
        return timestamp, message

    def raw_request(self, method, params):
        self.next_id += 1
        started = time.perf_counter()
        self.send(method, params, self.next_id)
        while True:
            timestamp, message = self.receive(started + self.timeout)
            if "id" in message:
                if message["id"] != self.next_id:
                    raise RuntimeError(f"unexpected response id: {message}")
                return message, (timestamp - started) * 1000


def position(text, offset):
    prefix = text[:offset]
    return {"line": prefix.count("\n"),
            "character": len(prefix.rsplit("\n", 1)[-1].encode("utf-16-le")) // 2}


def run(args, report):
    snapshot = SOURCE.read_bytes()
    text = snapshot.decode("utf-8-sig")
    if text.count(CALL) != 1:
        raise ValueError(f"expected exactly one {CALL!r} in source snapshot")
    uri = SOURCE.as_uri()
    includes = {"projectRoot": str(PROJECT),
                "unityIncludeDirectory": str(args.include_directory)}
    report.update({"source_uri": uri, "project_root": str(PROJECT),
                   "snapshot_sha256": hashlib.sha256(snapshot).hexdigest(),
                   "snapshot_text": text, "initialization_includes": includes})
    client = ProbeClient(args.command, args.timeout)
    try:
        response, elapsed = client.raw_request("initialize", {
            "processId": os.getpid(), "rootUri": PROJECT.as_uri(), "capabilities": {},
            "initializationOptions": {"includes": includes}})
        report["initialize"] = {"response": response, "elapsed_ms": elapsed}
        if "error" in response or "result" not in response:
            raise RuntimeError("initialize did not return a result")
        client.send("initialized", {})
        version = 0
        shader_uri = SOURCE.with_name("stage5_signature_slots_overlay.shader").as_uri()
        templates = (("original_raw_unity_include", uri, "hlsl", text),
                     ("minimal_raw_no_include", uri, "hlsl", MINIMAL),
                     ("minimal_shader", shader_uri, "shaderlab",
                      'Shader "SignatureSlotsProbe" { SubShader { Pass { HLSLPROGRAM\n' +
                      MINIMAL + 'ENDHLSL\n} } }\n'))
        opened = set()
        for template, document_uri, language, base in templates:
            for name, call, cursor in CASES:
                overlay = base.replace(CALL, call, 1)
                version += 1
                record = {"template": template, "probe": name, "uri": document_uri,
                          "version": version, "text": overlay,
                          "position": position(overlay, overlay.index(call) + cursor),
                          "status": "pending"}
                report["probes"].append(record)
                try:
                    if document_uri not in opened:
                        client.send("textDocument/didOpen", {"textDocument": {
                            "uri": document_uri, "languageId": language,
                            "version": version, "text": overlay}})
                        opened.add(document_uri)
                    else:
                        client.send("textDocument/didChange", {
                            "textDocument": {"uri": document_uri, "version": version},
                            "contentChanges": [{"text": overlay}]})
                    response, elapsed = client.raw_request("textDocument/signatureHelp", {
                        "textDocument": {"uri": document_uri}, "position": record["position"]})
                    record.update({"response": response, "elapsed_ms": elapsed,
                                   "status": "jsonrpc_error" if "error" in response else
                                   "null" if response.get("result") is None else "result"})
                except Exception as exc:
                    record.update({"status": "transport_failure", "error": str(exc)})
                    raise
        for document_uri in opened:
            client.send("textDocument/didClose", {"textDocument": {"uri": document_uri}})
        # Uses Client.close unchanged: shutdown/exit, stdin left OPEN until exit.
        client.close()
        report["protocol_health"] = "all probe responses received; clean shutdown"
    finally:
        try:
            client.dispose()
        finally:
            report["notifications"] = client.notifications
            report["stderr"] = client.stderr.decode("utf-8", errors="replace")
            report["stderr_total_bytes"] = client.stderr_total
            report["stderr_retained_limit_bytes"] = 65536
            report["server_exit_code"] = client.process.poll()
            report["snapshot_unchanged"] = SOURCE.read_bytes() == snapshot


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--include-directory", required=True, type=Path,
                        help="absolute Unity built-in include directory")
    parser.add_argument("--output", required=True, type=Path, help="JSON report (not a source path)")
    parser.add_argument("--timeout", type=float, default=30, help="per-operation watchdog seconds")
    parser.add_argument("command", nargs=argparse.REMAINDER, help="-- native-server argv")
    args = parser.parse_args()
    if args.command[:1] == ["--"]:
        args.command = args.command[1:]
    if not args.command:
        parser.error("explicit native server argv required after --")
    if not args.include_directory.is_absolute() or not args.include_directory.is_dir():
        parser.error("--include-directory must be an existing absolute directory")
    if not 0 < args.timeout <= 120:
        parser.error("--timeout must be in (0, 120] seconds")
    # Restrict the only write to a new JSON artifact; never overwrite source/input.
    if args.output.suffix.lower() != ".json" or args.output.exists():
        parser.error("--output must be a new .json file")
    if args.output.resolve() == SOURCE.resolve():
        parser.error("--output cannot be the source")
    report = {"argv": args.command, "timeout_seconds": args.timeout, "probes": [],
              "protocol_health": "incomplete", "interpretation":
              "Observations only: non-null help is not semantic correctness; null is not a protocol failure. "
              "Compare original and minimal statuses; no classifier budget changes are made."}
    code = 0
    try:
        run(args, report)
    except Exception as exc:
        report["failure"] = f"{type(exc).__name__}: {exc}"
        code = 1
    args.output.write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return code


if __name__ == "__main__":
    sys.exit(main())
