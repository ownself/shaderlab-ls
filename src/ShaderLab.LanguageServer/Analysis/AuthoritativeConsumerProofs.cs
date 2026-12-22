using System;
using System.Collections.Generic;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Analysis
{
    // The same actual-plan coverage reduction for the two finite diagnostic certificates.
    internal static class AuthoritativeConsumerProofs
    {
        internal static IReadOnlyList<TextSpan> Reduce(DocumentAnalysis document,
            Func<RoutedHlslEntry, HashSet<TextSpan>> findInEntry, Action tick)
        {
            var empty = Array.Empty<TextSpan>();
            // Plans are the authority for actual consumers, including consumers without an
            // accepted route. A missing/unsupported consumer must never disappear from coverage.
            var proofs = new List<HashSet<TextSpan>>();
            var candidates = new HashSet<TextSpan>();
            foreach (var plan in document.EntryPlans)
            {
                tick(); RoutedHlslEntry? route = null;
                foreach (var candidate in document.RoutedEntries)
                {
                    tick(); if (!candidate.Span.Equals(plan.Program.ContentSpan)) { continue; }
                    if (route != null) { return empty; }
                    route = candidate;
                }
                var proof = route == null ? new HashSet<TextSpan>() : findInEntry(route);
                proofs.Add(proof);
                foreach (var span in proof) { tick(); candidates.Add(span); }
            }
            var result = new List<TextSpan>();
            foreach (var span in candidates)
            {
                tick(); bool complete = true; int consumers = 0;
                for (int index = 0; index < document.EntryPlans.Count; index++)
                {
                    tick(); bool consumes = false;
                    foreach (var segment in document.EntryPlans[index].Segments)
                    {
                        tick();
                        if (segment.ContentSpan.Start <= span.Start && span.End <= segment.ContentSpan.End) { consumes = true; }
                    }
                    if (consumes) { consumers++; if (!proofs[index].Contains(span)) { complete = false; } }
                }
                if (complete && consumers != 0) { result.Add(span); }
            }
            return result;
        }
    }
}
