"""Focused pure measurement-oracle tests; no server or external corpus required."""
import argparse
import math
import unittest
from unittest.mock import patch

import measure_stage6 as measurement
import measure_stage6_followup as followup
from pathlib import Path


class MeasurementTests(unittest.TestCase):
    def test_git_status_preserves_leading_unstaged_column(self):
        with patch.object(measurement.subprocess, 'check_output', return_value=' M first.cs\n?? new.py\r\n'):
            self.assertEqual(' M first.cs\n?? new.py', measurement.git('status', '--porcelain'))

    def test_distribution_exact_milliseconds_and_nearest_rank(self):
        result = measurement.distribution(list(range(1, 21)))
        self.assertEqual(10.5, result['p50_ms'])
        self.assertEqual(19, result['p95_nearest_rank_ms'])
        self.assertEqual(20, result['count'])
        self.assertEqual(3, measurement.distribution([3])['p95_nearest_rank_ms'])

    def test_invalid_samples_fail_closed(self):
        for samples in ([], [-1], [math.nan], [math.inf]):
            with self.assertRaises(RuntimeError):
                measurement.distribution(samples)

    def test_zero_and_negative_operation_budgets_rejected(self):
        for value in ('0', '-1'):
            with self.assertRaises(argparse.ArgumentTypeError):
                measurement.positive(value)
        self.assertEqual(3, measurement.positive('3'))

    def test_utf16_source_word_after_non_bmp(self):
        self.assertEqual({'line': 1, 'character': 7}, measurement.position('x\n/*😀*/ field', 'field'))
        self.assertEqual({'line': 0, 'character': 4}, measurement.position('f f f', 'f', 2))
        with self.assertRaises(ValueError):
            measurement.position('x', 'missing')

    def test_completion_empty_and_wrong_detail_are_not_fast_success(self):
        for value in (None, [], {'items': []}, [{'label': 'field', 'detail': 'float'}]):
            with self.assertRaises(RuntimeError):
                measurement.validate_completion(value)
        measurement.validate_completion([{'label': 'field', 'detail': 'float | int'}])

    def test_diagnostic_oracle_exact_code_severity_and_range(self):
        diagnostics = []
        for code, token in measurement.EXPECTED:
            start = measurement.position(measurement.DIAGNOSTIC_SOURCE, token)
            end = dict(start, character=start['character'] + (1 if token == 'f(1,2)' else len(token)))
            diagnostics.append({'code': code, 'severity': 1, 'range': {'start': start, 'end': end}})
        measurement.validate_diagnostics(diagnostics, measurement.EXPECTED)
        diagnostics[0]['range']['start']['character'] -= 1
        with self.assertRaises(RuntimeError):
            measurement.validate_diagnostics(diagnostics, measurement.EXPECTED)
        with self.assertRaises(RuntimeError):
            measurement.validate_diagnostics([], measurement.EXPECTED)

    def test_dependency_publication_must_be_inside_ordered_interval(self):
        class FakeClient:
            def __init__(self, sequence):
                self.publications = [{'sequence': sequence, 'timestamp': 0,
                                      'params': {'uri': 'host', 'version': 7, 'diagnostics': []}}]
                self.responses = iter([10, 20])
            def barrier(self, uri):
                return next(self.responses)
        for sequence in (9, 10, 20, 21):
            with self.assertRaises(RuntimeError):
                measurement.dependency_operation(FakeClient(sequence), 'host', lambda: None, [])
        result = measurement.dependency_operation(FakeClient(15), 'host', lambda: None, [])
        self.assertEqual(15, result['publication_sequence'])


class FollowupTests(unittest.TestCase):
    def test_memory_tail_excludes_warmup_preserves_full_run(self):
        samples = [{'round': x, 'private_bytes': y} for x, y in enumerate([0, 100, 110, 120])]
        full = measurement.memory_trends(samples)['private_bytes']
        tail = measurement.memory_trends(samples, 1)['private_bytes']
        self.assertEqual(37, full['linear_slope_bytes_per_round'])
        self.assertEqual(10, tail['linear_slope_bytes_per_round'])
        self.assertEqual(10, tail['last_window_mean_minus_first_window_mean_bytes'])
        self.assertEqual(2, tail['first_round'])
        self.assertEqual(4, len(samples))
        self.assertEqual('insufficient observations', measurement.memory_trends(samples, 2)['private_bytes']['status'])
        self.assertEqual('insufficient observations', measurement.memory_trends([], 0)['working_set_bytes']['status'])

    def test_burst_freshness_missing_unrelated_version_and_duplicates(self):
        def publication(uri, sequence, version=7, diagnostics=None):
            return {'sequence': sequence, 'params': {'uri': uri, 'version': version,
                    'diagnostics': [] if diagnostics is None else diagnostics}}
        valid = [publication('a', 11), publication('b', 12)]
        self.assertEqual({'a': 1, 'b': 1}, followup.validate_burst(valid, 10, 20, ['a', 'b'], []))
        # Scheduling may produce multiple legal publications; do not infer coalescing.
        self.assertEqual(2, followup.validate_burst(valid + [publication('a', 13)], 10, 20, ['a', 'b'], [])['a'])
        for reports in (valid[:1], [publication('a', 10), valid[1]],
                        valid + [publication('foreign', 13)],
                        valid + [publication('a', 13, 8)],
                        valid + [publication('a', 13, diagnostics=[{'code': 'unexpected'}])]):
            with self.assertRaises(RuntimeError):
                followup.validate_burst(reports, 10, 20, ['a', 'b'], [])

    def test_external_definition_rejects_host_wrong_target_and_wrong_ranges(self):
        target = Path('UnityShaderVariables.cginc').resolve()
        text = '\n' * 44 + '    float4 unity_DeltaTime;'
        span = {'start': {'line': 44, 'character': 11}, 'end': {'line': 44, 'character': 26}}
        good = {'uri': target.as_uri(), 'range': span}
        followup.validate_external_definition([good], target, 'unity_DeltaTime', text)
        for value in ([], [dict(good, uri=Path('host.shader').resolve().as_uri())],
                      [dict(good, uri=Path('wrong.cginc').resolve().as_uri())], [good, good],
                      [dict(good, range={'start': {'line': 44, 'character': 10}, 'end': span['end']})]):
            with self.assertRaises(RuntimeError):
                followup.validate_external_definition(value, target, 'unity_DeltaTime', text)

    def test_external_hover_empty_wrong_type_or_symbol_rejected(self):
        for value in (None, {}, {'contents': {'value': 'Variable int wrong'}}):
            with self.assertRaises(RuntimeError):
                followup.validate_external_hover(value, 'Variable float4 unity_DeltaTime')

    def test_nonnegative_round_budget(self):
        self.assertEqual(0, measurement.nonnegative('0'))
        with self.assertRaises(argparse.ArgumentTypeError):
            measurement.nonnegative('-1')


if __name__ == '__main__':
    unittest.main()
