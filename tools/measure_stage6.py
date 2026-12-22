#!/usr/bin/env python3
"""Bounded managed Stage 6 synthetic measurement (not Stage 6 acceptance)."""
import argparse
import ctypes
import datetime
import json
import math
import os
from pathlib import Path
import platform
import shutil
import statistics
import subprocess
import sys
import tempfile
import time

from measure_lsp import Client, DECLARATIONS, SOURCE, artifact, require, validate_definition, validate_hover

FEATURE_SOURCE = SOURCE.replace('return make()', '/*😀*/ return make()')
DIAGNOSTIC_SOURCE = ('Shader "T" { SubShader { Pass {\nHLSLPROGRAM\n'
                     '#include "empty.hlsl"\nstruct S {float field;}; float f(int a);\n'
                     'float use(S value){/*😀*/ return value.fielx+f(1,2);}\nENDHLSL\n} } }')


def position(text, token, occurrence=0):
    """Find source word in Python code points, then independently encode UTF-16."""
    start = -1
    for _ in range(occurrence + 1):
        start = text.index(token, start + 1)
    line_start = text.rfind('\n', 0, start) + 1
    return {'line': text.count('\n', 0, start),
            'character': len(text[line_start:start].encode('utf-16-le')) // 2}


def distribution(samples):
    require(bool(samples) and all(math.isfinite(x) and x >= 0 for x in samples), 'invalid samples')
    return {'samples_ms': samples, 'count': len(samples), 'p50_ms': statistics.median(samples),
            'p95_nearest_rank_ms': sorted(samples)[math.ceil(.95 * len(samples)) - 1],
            'note': 'descriptive; not a stable tail estimate, especially for small counts'}


def positive(value):
    if int(value) <= 0:
        raise argparse.ArgumentTypeError('must be positive')
    return int(value)


def nonnegative(value):
    if int(value) < 0:
        raise argparse.ArgumentTypeError('must be nonnegative')
    return int(value)


def memory_trends(samples, after_round=None):
    """Keep full-run and explicit post-warmup windows; never infer a plateau."""
    result = {}
    for key in ('private_bytes', 'working_set_bytes'):
        points = [(p['round'], p[key]) for p in samples
                  if key in p and (after_round is None or p['round'] > after_round)]
        if len(points) < 2:
            result[key] = {'status': 'insufficient observations', 'count': len(points)}
            continue
        xs, ys = zip(*points)
        mean_x, mean_y = statistics.mean(xs), statistics.mean(ys)
        slope = sum((x-mean_x)*(y-mean_y) for x, y in points) / sum((x-mean_x)**2 for x in xs)
        width = max(1, len(points) // 3)
        result[key] = {'count': len(points), 'first_round': xs[0], 'last_round': xs[-1],
            'linear_slope_bytes_per_round': slope, 'last_minus_first_bytes': ys[-1] - ys[0],
            'end_window_count': width,
            'last_window_mean_minus_first_window_mean_bytes': statistics.mean(ys[-width:]) - statistics.mean(ys[:width]),
            'plateau': 'not inferred automatically'}
    return result


def memory(pid):
    """Observer runs outside all timed operations; no GC or heap introspection."""
    if os.name == 'nt':
        from ctypes import wintypes

        class Counters(ctypes.Structure):
            _fields_ = [('cb', wintypes.DWORD), ('PageFaultCount', wintypes.DWORD)] + [
                (name, ctypes.c_size_t) for name in ('PeakWorkingSetSize', 'WorkingSetSize',
                'QuotaPeakPagedPoolUsage', 'QuotaPagedPoolUsage', 'QuotaPeakNonPagedPoolUsage',
                'QuotaNonPagedPoolUsage', 'PagefileUsage', 'PeakPagefileUsage', 'PrivateUsage')]
        try:
            kernel = ctypes.WinDLL('kernel32', use_last_error=True)
            psapi = ctypes.WinDLL('psapi', use_last_error=True)
            kernel.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
            kernel.OpenProcess.restype = wintypes.HANDLE
            kernel.CloseHandle.argtypes = [wintypes.HANDLE]
            psapi.GetProcessMemoryInfo.argtypes = [wintypes.HANDLE, ctypes.POINTER(Counters), wintypes.DWORD]
            psapi.GetProcessMemoryInfo.restype = wintypes.BOOL
            handle = kernel.OpenProcess(0x410, False, pid)
            if not handle:
                raise ctypes.WinError(ctypes.get_last_error())
            try:
                data = Counters()
                data.cb = ctypes.sizeof(data)
                if not psapi.GetProcessMemoryInfo(handle, ctypes.byref(data), data.cb):
                    raise ctypes.WinError(ctypes.get_last_error())
                return {'status': 'measured', 'pid': pid, 'private_bytes': data.PrivateUsage,
                        'working_set_bytes': data.WorkingSetSize}
            finally:
                kernel.CloseHandle(handle)
        except (OSError, AttributeError) as exc:
            return {'status': 'unsupported', 'reason': str(exc)}
    return {'status': 'unsupported', 'reason': 'private bytes observer currently Windows only'}


class ObservedClient(Client):
    def __init__(self, command, timeout):
        self.sequence = 0
        self.publications = []
        super().__init__(command, timeout)

    def receive(self, deadline):
        timestamp, message = super().receive(deadline)
        self.sequence += 1
        if message.get('method') == 'textDocument/publishDiagnostics':
            self.publications.append({'sequence': self.sequence, 'timestamp': timestamp,
                                      'params': message['params']})
        return timestamp, message

    def barrier(self, uri):
        self.request('textDocument/documentSymbol', {'textDocument': {'uri': uri}})
        return self.sequence


def open_document(client, uri, text, version=1, language='shaderlab'):
    client.send('textDocument/didOpen', {'textDocument': {
        'uri': uri, 'languageId': language, 'version': version, 'text': text}})


def change(client, uri, text, version):
    client.send('textDocument/didChange', {'textDocument': {'uri': uri, 'version': version},
                                        'contentChanges': [{'text': text}]})


def validate_completion(value):
    items = value if isinstance(value, list) else value.get('items', []) if isinstance(value, dict) else []
    fields = [item for item in items if item.get('label') == 'field']
    require(len(fields) == 1 and fields[0].get('detail') == 'float | int',
            'completion must contain one field with exact float | int detail')


def validate_diagnostics(diagnostics, expected):
    require(len(diagnostics) == len(expected), 'diagnostic count mismatch')
    for code, token in expected:
        matches = [d for d in diagnostics if d.get('code') == code]
        require(len(matches) == 1, 'missing/duplicate diagnostic ' + code)
        start = position(DIAGNOSTIC_SOURCE, token)
        end = dict(start, character=start['character'] + (1 if token == 'f(1,2)' else len(token)))
        require(matches[0].get('severity') == 1 and matches[0]['range'] == {'start': start, 'end': end},
                'diagnostic severity/UTF-16 range mismatch')


EXPECTED = [('HlslMissingField', 'fielx'), ('HlslArgumentCount', 'f(1,2)')]


def dependency_operation(client, host, operation, expected):
    # Drain through an ordered response before mutation. Same host version is NOT a freshness key.
    before = client.barrier(host)
    started = time.perf_counter()
    operation()
    after = client.barrier(host)
    reports = [p for p in client.publications if before < p['sequence'] < after and p['params']['uri'] == host]
    require(len(reports) == 1, 'expected exactly one host publication inside ordered response interval')
    publication = reports[0]
    require(publication['params'].get('version') == 7, 'host version changed')
    validate_diagnostics(publication['params']['diagnostics'], expected)
    return {'before_response_sequence': before, 'publication_sequence': publication['sequence'],
            'after_response_sequence': after, 'host_version': 7,
            'publication_ms': (publication['timestamp'] - started) * 1000,
            'diagnostic_codes': sorted(d['code'] for d in publication['params']['diagnostics'])}


def run(args, root, command):
    client = ObservedClient(command, args.timeout)
    result = {'pid': client.process.pid, 'memory_samples': [], 'dependency_operations': []}
    try:
        _, _, timestamp = client.request('initialize', {'processId': os.getpid(), 'rootUri': root.as_uri(),
            'capabilities': {}, 'initializationOptions': {'includes': {'projectRoot': str(root)}}})
        result['spawn_to_initialize_ms'] = (timestamp - client.spawn_start) * 1000
        client.send('initialized', {})
        host = (root / 'main.shader').as_uri()
        opened = time.perf_counter()
        open_document(client, host, FEATURE_SOURCE)
        timestamp, _ = client.wait_diagnostics(host, 1, opened)
        result['open_to_version1_publication_ms'] = (timestamp - opened) * 1000
        result['spawn_to_open_publication_ms'] = (timestamp - client.spawn_start) * 1000
        query = {'textDocument': {'uri': host}, 'position': position(FEATURE_SOURCE, 'field')}
        validators = {'completion': validate_completion,
                      'hover': validate_hover,
                      'definition': lambda v: validate_definition(v, (root / 'calls.hlsl').as_uri())}
        samples = {key: [] for key in validators}
        result['first_sequential_features_ms'] = {}
        for i in range(1 + args.warmup + args.hot_samples):
            for feature, validator in validators.items():
                value, elapsed, _ = client.request('textDocument/' + feature, query)
                validator(value)
                if i == 0:
                    result['first_sequential_features_ms'][feature] = elapsed
                if i > args.warmup:
                    samples[feature].append(elapsed)
        result['hot'] = {key: distribution(value) for key, value in samples.items()}
        diag = (root / 'diagnostics.shader').as_uri()
        open_document(client, diag, DIAGNOSTIC_SOURCE, 7)
        _, baseline = client.wait_diagnostics(diag, 7, time.perf_counter())
        validate_diagnostics(baseline, EXPECTED)
        started = time.perf_counter()
        change(client, diag, DIAGNOSTIC_SOURCE + '\n', 8)
        timestamp, diagnostics = client.wait_diagnostics(diag, 8, started)
        validate_diagnostics(diagnostics, EXPECTED)
        result['edit_to_version8_publication_ms'] = (timestamp - started) * 1000
        # Reopen with the documented constant host version for dependency intervals.
        client.send('textDocument/didClose', {'textDocument': {'uri': diag}})
        client.barrier(host)
        open_document(client, diag, DIAGNOSTIC_SOURCE, 7)
        client.barrier(diag)
        dependency = (root / 'empty.hlsl').as_uri()
        result['memory_samples'].append(dict(round=0, **memory(client.process.pid)))
        for cycle in range(args.cycles):
            for label, operation, expected in (
                ('open', lambda: open_document(client, dependency, 'float external;', 1, 'hlsl'), []),
                ('change', lambda: change(client, dependency, 'int editedExternal;', 2), []),
                ('close', lambda: client.send('textDocument/didClose', {'textDocument': {'uri': dependency}}), EXPECTED)):
                record = dependency_operation(client, diag, operation, expected)
                result['dependency_operations'].append(dict(round=cycle + 1, operation=label, **record))
            pressure = []
            for index in range(args.pressure_documents):
                uri = (root / ('pressure-%d.shader' % index)).as_uri()
                open_document(client, uri, FEATURE_SOURCE)
                value, _, _ = client.request('textDocument/definition', dict(query, textDocument={'uri': uri}))
                validators['definition'](value)
                pressure.append(uri)
            for uri in pressure:
                client.send('textDocument/didClose', {'textDocument': {'uri': uri}})
            client.barrier(diag)
            result['memory_samples'].append(dict(round=cycle + 1, **memory(client.process.pid)))
            # Keep the observer transcript bounded per round; sequence numbers stay monotonic.
            client.publications.clear()
            client.diagnostics.clear()
        result['pressure'] = {'documents_per_round': args.pressure_documents, 'rounds': args.cycles,
                              'source_utf16_units': len(FEATURE_SOURCE.encode('utf-16-le')) // 2,
                              'scope': 'actual analyzed opens; internal cache occupancy not inspected'}
        result['memory_trends'] = memory_trends(result['memory_samples'])
        result['post_warmup_memory_trends'] = memory_trends(result['memory_samples'], args.memory_warmup_rounds)
        client.close()
        result['exit_code'] = client.process.returncode
        return result
    except Exception as exc:
        exc.measurement = result
        raise
    finally:
        client.dispose()
        result['stderr'] = {'total_bytes': client.stderr_total,
                            'prefix': client.stderr.decode('utf-8', errors='replace')}


def git(*argv):
    return subprocess.check_output(['git', *argv], text=True).rstrip('\r\n')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--server', type=Path, default=Path('src/ShaderLab.LanguageServer/bin/Release/net10.0/ShaderLab.LanguageServer.dll'))
    parser.add_argument('--dotnet', default='dotnet')
    parser.add_argument('--output', required=True, type=Path)
    parser.add_argument('--cold-processes', type=positive, default=3)
    parser.add_argument('--hot-samples', type=positive, default=20)
    parser.add_argument('--warmup', type=positive, default=3)
    parser.add_argument('--memory-warmup-rounds', type=nonnegative, default=0,
                        help='tail trend excludes round 0 and rounds <= this value; raw/full-run retained')
    parser.add_argument('--cycles', type=positive, default=10)
    parser.add_argument('--pressure-documents', type=positive, default=80)
    parser.add_argument('--timeout', type=float, default=30)
    args = parser.parse_args()
    if not math.isfinite(args.timeout) or args.timeout <= 0:
        parser.error('timeout must be finite and positive')
    if args.pressure_documents <= 64:
        parser.error('pressure-documents must exceed default 64-entry retention limit')
    if args.memory_warmup_rounds >= args.cycles:
        parser.error('memory-warmup-rounds must be less than cycles')
    server = args.server.resolve(strict=True)
    if server.suffix.lower() != '.dll':
        parser.error('only managed DLL measurement is supported; no historical native substitution')
    launcher = shutil.which(args.dotnet)
    if not launcher:
        parser.error('dotnet launcher unavailable')
    command = [launcher, str(server)]
    report = {'schema': 1, 'status': 'incomplete', 'scope': 'synthetic managed only; no Stage 6 closure',
        'utc': datetime.datetime.now(datetime.timezone.utc).isoformat(), 'head': git('rev-parse', 'HEAD'),
        'tracked_status': git('status', '--short', '--untracked-files=no').splitlines(),
        'source_status': git('status', '--short', '--untracked-files=no', '--', 'src', 'tests').splitlines(),
        'all_status': git('status', '--short').splitlines(),
        'platform': platform.platform(), 'python': sys.version, 'cpu': platform.processor(),
        'command_argv': command, 'dotnet_runtime_inventory': subprocess.check_output([launcher, '--list-runtimes'], text=True),
        'artifact': artifact(server), 'measurement_tool_manifest': [artifact(Path(__file__).resolve()),
            artifact(Path(__file__).resolve().with_name('measure_lsp.py'))], 'arguments': {k: str(v) if isinstance(v, Path) else v for k,v in vars(args).items()},
        'external_builtin_core': 'not measured; explicit roots and source symbol/range calibration required', 'runs': []}
    code = 0
    try:
        with tempfile.TemporaryDirectory(prefix='shaderlab-stage6-') as directory:
            root = Path(directory).resolve()
            for name, text in [('calls.hlsl', DECLARATIONS), ('empty.hlsl', ''),
                               ('main.shader', FEATURE_SOURCE), ('diagnostics.shader', DIAGNOSTIC_SOURCE)]:
                (root / name).write_text(text, encoding='utf-8')
            report['fixture_manifest'] = [artifact(p) for p in sorted(root.iterdir())]
            report['fixture_sources'] = {'main.shader': FEATURE_SOURCE, 'calls.hlsl': DECLARATIONS,
                                        'diagnostics.shader': DIAGNOSTIC_SOURCE, 'empty.hlsl': ''}
            for _ in range(args.cold_processes):
                report['runs'].append(run(args, root, command))
        report['aggregate'] = {key: distribution([r[key] for r in report['runs']]) for key in (
            'spawn_to_initialize_ms', 'spawn_to_open_publication_ms', 'open_to_version1_publication_ms',
            'edit_to_version8_publication_ms')}
        report['status'] = 'passed'
    except Exception as exc:
        report['status'] = 'failed'
        report['error'] = str(exc)
        if hasattr(exc, 'measurement'):
            report['runs'].append(exc.measurement)
        code = 1
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    print(report['status'] + ': ' + str(args.output))
    return code


if __name__ == '__main__':
    sys.exit(main())
