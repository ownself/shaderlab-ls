#!/usr/bin/env python3
"""Bounded managed burst/external probes; not Stage 6 acceptance or internal instrumentation."""
import argparse
import datetime
import json
import math
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time
from urllib.parse import unquote

from measure_lsp import artifact, require, validate_definition
from measure_stage6 import (ObservedClient, FEATURE_SOURCE, DIAGNOSTIC_SOURCE, DECLARATIONS,
                            EXPECTED, open_document, position, distribution, positive, git,
                            validate_diagnostics)


def validate_burst(publications, before, after, hosts, expected):
    reports = [p for p in publications if before < p['sequence'] < after]
    require(all(p['params']['uri'] in hosts for p in reports), 'unexpected unrelated publication')
    counts = {}
    for host in hosts:
        selected = [p for p in reports if p['params']['uri'] == host]
        require(bool(selected), 'missing fresh host publication')
        for report in selected:
            require(report['params'].get('version') == 7, 'host version changed')
            validate_diagnostics(report['params']['diagnostics'], expected)
        counts[host] = len(selected)
    return counts


def burst(client, root, args, result):
    dependency = root / 'empty.hlsl'
    dependency.write_text('', encoding='utf-8')
    hosts = [(root / ('burst-%d.shader' % i)).as_uri() for i in range(2)]
    for host in hosts:
        open_document(client, host, DIAGNOSTIC_SOURCE, 7)
        _, diagnostics = client.wait_diagnostics(host, 7, time.perf_counter())
        validate_diagnostics(diagnostics, EXPECTED)
    unrelated = (root / 'query.shader').as_uri()
    open_document(client, unrelated, FEATURE_SOURCE)
    query = {'textDocument': {'uri': unrelated}, 'position': position(FEATURE_SOURCE, 'field')}
    records = []
    result['burst'] = {'records': records}
    result['burst_fixture_sources'] = {'hosts': DIAGNOSTIC_SOURCE, 'unrelated': FEATURE_SOURCE,
                                      'calls.hlsl': DECLARATIONS, 'disk_states': ['', 'float external;']}
    for iteration in range(args.samples):
        value, control, _ = client.request('textDocument/definition', query)
        validate_definition(value, (root / 'calls.hlsl').as_uri())
        for label, text, expected in (('foreign_disk', 'float external;', []), ('empty_disk', '', EXPECTED)):
            before = client.barrier(unrelated)
            # No dependency overlay: this changes exactly the physical captured read.
            dependency.write_text(text, encoding='utf-8')
            started = time.perf_counter()
            for _ in range(args.watch_burst):
                client.send('workspace/didChangeWatchedFiles', {'changes': [{'uri': dependency.as_uri(), 'type': 2}]})
            value, request_ms, timestamp = client.request('textDocument/definition', query)
            validate_definition(value, (root / 'calls.hlsl').as_uri())
            after = client.sequence
            counts = validate_burst(client.publications, before, after, hosts, expected)
            records.append({'iteration': iteration + 1, 'transition': label,
                'stable_control_ms': control, 'query_enqueue_to_response_ms': request_ms,
                'burst_start_to_query_response_ms': (timestamp-started)*1000,
                'before_response_sequence': before, 'after_response_sequence': after,
                'host_publication_counts': counts, 'host_version': 7,
                'publications': [p for p in client.publications if before < p['sequence'] < after]})
            client.publications.clear()
            client.diagnostics.clear()
    return {'records': records, 'latency_by_transition': {label: distribution([
        r['query_enqueue_to_response_ms'] for r in records if r['transition'] == label])
        for label in ('foreign_disk', 'empty_disk')},
        'scope': 'queue-inclusive public latency, not handler-exclusive; publication counts do not prove coalescing'}


def selected_text(text, span):
    lines = text.splitlines()
    start, end = span['start'], span['end']
    require(start['line'] == end['line'] and 0 <= start['line'] < len(lines), 'invalid definition line')
    data = lines[start['line']].encode('utf-16-le')
    a, b = start['character'], end['character']
    require(0 <= a < b <= len(data)//2, 'invalid definition character')
    return data[a*2:b*2].decode('utf-16-le')


def validate_external_definition(value, target, symbol, text):
    require(isinstance(value, list) and bool(value), 'external definition empty')
    expected = {'unity_DeltaTime': [(44, 11, 44, 26)],
                'JenkinsHash': [(6, 5, 6, 16), (17, 5, 17, 16), (22, 5, 22, 16), (27, 5, 27, 16)]}
    actual = []
    for item in value:
        require(unquote(item.get('uri', '')) == unquote(target.as_uri()), 'external definition must target selected header')
        require(selected_text(text, item['range']) == symbol, 'external definition must select exact symbol')
        span = item['range']
        actual.append((span['start']['line'], span['start']['character'],
                       span['end']['line'], span['end']['character']))
    require(sorted(actual) == expected[symbol], 'external declaration ranges/count mismatch for pinned corpus')


def validate_external_hover(value, expected):
    require(isinstance(value, dict) and value.get('contents', {}).get('value') == expected,
            'external hover mismatch: ' + repr(value))
    require(value.get('range') == {'start': {'line': 0, 'character': 0},
                                  'end': {'line': 0, 'character': 0}}, 'external hover range mismatch')


def external(client, root, args, result):
    result['fixtures'] = []
    for kind, directory, header, symbol, probe, hover in (
        ('builtin', args.builtin_root, 'UnityShaderVariables.cginc', 'unity_DeltaTime',
         'float use(){return unity_DeltaTime.x;}',
         'Variable float4 unity_DeltaTime\nConditional declaration analysis; variant not selected.'),
        ('core', args.core_root, 'Random.hlsl', 'JenkinsHash',
         'uint use(){return JenkinsHash(1u);}',
         'uint JenkinsHash ( uint x )\nuint JenkinsHash ( uint2 v )\n'
         'uint JenkinsHash ( uint3 v )\nuint JenkinsHash ( uint4 v )\n'
         'Conditional declaration analysis; variant not selected.')):
        target = directory / header
        text = target.read_text(encoding='utf-8-sig')
        fixture = {'kind': kind, 'root': str(directory), 'selected_header': artifact(target),
                   'symbol': symbol,
                   'version_provenance': ('2020.3.13f1 from caller-selected root name; not independently verified'
                                          if kind == 'builtin' else 'see package_identity'),
                   'completion': 'NOT MEASURED; no calibrated completion oracle',
                   'first_sequential_ms': {}, 'responses': {}, 'hot': {}}
        result['fixtures'].append(fixture)
        package = directory.parent / 'package.json'
        if package.is_file():
            fixture['package_metadata'] = artifact(package)
            metadata = json.loads(package.read_text(encoding='utf-8-sig'))
            fixture['package_identity'] = {k: metadata.get(k) for k in ('name', 'version')}
        source = 'Shader "External" { SubShader { Pass {\nHLSLPROGRAM\n#include "' + header + '"\n' + probe + '\nENDHLSL\n} } }'
        fixture['probe_source'] = source
        uri = (root / (kind + '.shader')).as_uri()
        open_document(client, uri, source)
        client.barrier(uri)
        query = {'textDocument': {'uri': uri}, 'position': position(source, symbol)}
        samples = {'definition': [], 'hover': []}
        validators = {'definition': lambda v: validate_external_definition(v, target, symbol, text),
                      'hover': lambda v: validate_external_hover(v, hover)}
        for i in range(1 + args.warmup + args.samples):
            for feature, validator in validators.items():
                value, elapsed, _ = client.request('textDocument/' + feature, query)
                fixture['responses'][feature] = value
                validator(value)
                if i == 0:
                    fixture['first_sequential_ms'][feature] = elapsed
                if i > args.warmup:
                    samples[feature].append(elapsed)
        fixture['hot'] = {k: distribution(v) for k, v in samples.items()}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--mode', choices=('burst', 'external'), required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--server', type=Path, default=Path('src/ShaderLab.LanguageServer/bin/Release/net10.0/ShaderLab.LanguageServer.dll'))
    parser.add_argument('--dotnet', default='dotnet')
    parser.add_argument('--samples', type=positive, default=10)
    parser.add_argument('--warmup', type=positive, default=3)
    parser.add_argument('--watch-burst', type=positive, default=16)
    parser.add_argument('--builtin-root', type=Path)
    parser.add_argument('--core-root', type=Path)
    parser.add_argument('--timeout', type=float, default=30)
    args = parser.parse_args()
    if args.watch_burst > 48 or args.samples > 100 or args.warmup > 100:
        parser.error('watch-burst <=48, samples/warmup <=100 required')
    if not math.isfinite(args.timeout) or args.timeout <= 0:
        parser.error('finite positive timeout required')
    if args.mode == 'external':
        if not args.builtin_root or not args.core_root:
            parser.error('external requires both explicit roots')
        args.builtin_root = args.builtin_root.resolve(strict=True)
        args.core_root = args.core_root.resolve(strict=True)
    server = args.server.resolve(strict=True)
    if server.suffix.lower() != '.dll':
        parser.error('managed DLL required; no native substitution')
    launcher = shutil.which(args.dotnet)
    if not launcher:
        parser.error('dotnet unavailable')
    command = [launcher, str(server)]
    report = {'status': 'incomplete', 'scope': 'managed measurement support, Stage 6 open',
        'utc': datetime.datetime.now(datetime.timezone.utc).isoformat(), 'head': git('rev-parse', 'HEAD'),
        'tracked_status': git('status', '--short', '--untracked-files=no').splitlines(),
        'source_status': git('status', '--short', '--untracked-files=no', '--', 'src', 'tests').splitlines(),
        'all_status': git('status', '--short').splitlines(), 'artifact': artifact(server),
        'command_argv': command, 'arguments': {k: str(v) if isinstance(v, Path) else v for k,v in vars(args).items()},
        'dotnet_runtime_inventory': subprocess.check_output([launcher, '--list-runtimes'], text=True),
        'measurement_tool_manifest': [artifact(Path(__file__).resolve().with_name(name)) for name in
            ('measure_stage6_followup.py', 'measure_stage6.py', 'measure_lsp.py')]}
    code = 0
    client = None
    try:
        with tempfile.TemporaryDirectory(prefix='shaderlab-stage6-followup-') as directory:
            root = Path(directory).resolve()
            (root / 'calls.hlsl').write_text(DECLARATIONS, encoding='utf-8')
            client = ObservedClient(command, args.timeout)
            report['pid'] = client.process.pid
            includes = {'projectRoot': str(root)}
            if args.mode == 'external':
                includes['includeDirectories'] = [str(args.builtin_root), str(args.core_root)]
            report['include_configuration'] = includes
            initialized, _, _ = client.request('initialize', {'processId': os.getpid(), 'rootUri': root.as_uri(),
                'capabilities': {}, 'initializationOptions': {'includes': includes}})
            require(isinstance(initialized.get('capabilities'), dict), 'initialize missing capabilities')
            client.send('initialized', {})
            if args.mode == 'burst':
                report['burst'] = burst(client, root, args, report)
            else:
                external(client, root, args, report)
            client.close()
            report['exit_code'] = client.process.returncode
            report['status'] = 'passed'
    except Exception as exc:
        report['status'], report['error'], code = 'failed', str(exc), 1
    finally:
        if client:
            client.dispose()
            report['stderr'] = {'total_bytes': client.stderr_total,
                                'prefix': client.stderr.decode('utf-8', errors='replace')}
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    print(report['status'] + ': ' + str(args.output))
    return code


if __name__ == '__main__':
    sys.exit(main())
