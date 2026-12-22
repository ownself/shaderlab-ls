using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class StructureArgumentBudgetTests
    {
        [Fact]
        public void StandalonePreflightDoesNotCountRejectedWorkOrPublishCheckpoint()
        {
            var checkpoints = new List<int>();
            var standalone = new GuardedCallBudget(CancellationToken.None, workLimit: 1, checkpoint: checkpoints.Add, preflightWorkLimit: true);
            standalone.Tick();
            Assert.Throws<GuardedQueryBudgetException>(() => standalone.Tick());
            Assert.Equal(1, standalone.Work);
            Assert.Equal(new[] { 1 }, checkpoints);
            var production = new GuardedCallBudget(CancellationToken.None, workLimit: 1);
            production.Tick();
            Assert.Throws<GuardedQueryBudgetException>(() => production.Tick());
            Assert.Equal(2, production.Work);
        }
        [Fact]
        public void StandaloneFactExhaustionIsTypedButSharedEvaluationStillThrows()
        {
            var conditions = new PresenceConditions();
            var owner = HlslBinder.Bind(HlslParser.Parse(new TextSnapshot("float f();", 1)));
            var symbol = owner.Symbols.Single(s => s.Kind == HlslSymbolKind.Function);
            var overloads = Enumerable.Range(0, 513).Select(_ => new ConditionalOverload(owner, symbol, conditions.True)).ToArray();
            var arguments = Array.Empty<IReadOnlyList<ConditionalArgumentType>>();
            var result = ConditionalArgumentApplicability.Evaluate(conditions, conditions.True, overloads, arguments);
            Assert.Equal(ArgumentRelationExecution.BudgetExceeded, result.Execution);
            Assert.Equal(ArgumentRelationCoverage.Unproven, result.Coverage);
            Assert.Empty(result.Facts);
            var budget = new GuardedCallBudget(CancellationToken.None);
            Assert.Throws<GuardedQueryBudgetException>(() => ConditionalArgumentApplicability.EvaluateShared(conditions, conditions.True, overloads, arguments, budget, CancellationToken.None));
            Assert.Equal(budget.Work, result.Work);
        }

        [Fact]
        public void FailedNestedRelationWorkIsNotReportedAsExtraction()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "structure-budget-accounting.hlsl")).AbsoluteUri;
            var store = new DocumentStore();
            store.Open(uri, "hlsl", "struct S {float x;}; float f(S a); S g(); float use(){return f(g());}", 1);
            var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            var route = Assert.Single(analysis.RoutedEntries);
            var region = route.Analysis.Regions.Single(r => r.Composition.Semantics.RootScope.Symbols.Any(s => s.Name == "use"));
            HlslNode? call = null;
            var pending = new Stack<HlslNode>(); pending.Push(region.Composition.Semantics.Parse.Root);
            while (pending.Count != 0)
            {
                var node = pending.Pop();
                if (node.Kind == HlslNodeKind.CallExpression && node.Elements[0] is HlslNode name
                    && name.Elements[0] is HlslToken token && token.Text == "f") { call = node; break; }
                foreach (var child in node.Elements.OfType<HlslNode>()) { pending.Push(child); }
            }
            Assert.NotNull(call);
            var baseline = ConditionalArgumentInputs.Evaluate(route.Analysis, route.Conditions, region, call!);
            Assert.Equal(ArgumentRelationExecution.Accepted, baseline.Execution);
            var failure = ConditionalArgumentInputs.Evaluate(route.Analysis, route.Conditions, region, call!, baseline.Work - 1);
            Assert.Equal(ArgumentRelationExecution.BudgetExceeded, failure.Execution);
            Assert.Equal(ArgumentRelationCoverage.Unproven, failure.Coverage);
            Assert.Empty(failure.Facts);
            Assert.Equal(baseline.ExtractionWork, failure.ExtractionWork);
            Assert.Equal(baseline.Work - 1, failure.Work);
            Assert.Equal(ArgumentRelationExecution.Accepted, ConditionalArgumentInputs.Evaluate(route.Analysis, route.Conditions, region, call!, baseline.Work).Execution);
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => ConditionalArgumentInputs.Evaluate(route.Analysis, route.Conditions, region, call!, cancellation: cancellation.Token,
                checkpoint: work => { if (work == baseline.Work - 1) { cancellation.Cancel(); } }));
            Assert.True(failure.RelationWork > 0);
        }
    }
}
