using System;
using System.Threading;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class IndexCoverageTests
    {
        private readonly object generation = new object();
        private readonly object scope = new object();
        private readonly object configuration = new object();
        private static IndexContextIdentity Identity()
        { return new IndexContextIdentity(new object(), new object(), new object(), new object()); }
        private IndexCoverageSnapshot Snapshot(bool complete, params IndexContextCoverage[] contexts)
        { return new IndexCoverageSnapshot(generation, scope, configuration, complete, contexts); }
        private static IndexContextCoverage Context(IndexCoverageGap gaps = IndexCoverageGap.None)
        { return new IndexContextCoverage(Identity(), gaps, _ => true); }

        [Fact]
        public void LoadedConsumerDoesNotProveUnopenedConsumersDiscovered()
        {
            var snapshot = Snapshot(false, Context());
            Assert.Equal(IndexCoverageGap.DiscoveryIncomplete, snapshot.Assess(generation, scope, configuration));
        }
        [Fact]
        public void SharedHeaderProgramsAndEnvironmentsRemainDistinct()
        {
            object entry = new object(), composition = new object(), environment = new object();
            var a = new IndexContextIdentity(entry, new object(), composition, environment);
            var b = new IndexContextIdentity(entry, new object(), composition, environment);
            var c = new IndexContextIdentity(a.Entry, a.Program, a.Composition, new object());
            var snapshot = Snapshot(true, new IndexContextCoverage(a, IndexCoverageGap.None, _ => true),
                new IndexContextCoverage(b, IndexCoverageGap.Unsupported, _ => true),
                new IndexContextCoverage(c, IndexCoverageGap.UnknownDependency, _ => true));
            Assert.Equal(3, snapshot.ContextCount);
            Assert.Equal(IndexCoverageGap.Unsupported | IndexCoverageGap.UnknownDependency,
                snapshot.Assess(generation, scope, configuration));
        }
        [Fact]
        public void DuplicateContextCannotBeCountedAsAdditionalCoverage()
        {
            var identity = Identity();
            var equivalent = new IndexContextIdentity(identity.Entry, identity.Program, identity.Composition, identity.Environment);
            Assert.Throws<ArgumentException>(() => Snapshot(true,
                new IndexContextCoverage(identity, IndexCoverageGap.None, _ => true),
                new IndexContextCoverage(equivalent, IndexCoverageGap.None, _ => true)));
        }
        [Fact]
        public void GenerationScopeConfigurationAndDependenciesMustAllBeCurrent()
        {
            bool current = true;
            var snapshot = Snapshot(true, new IndexContextCoverage(Identity(), IndexCoverageGap.None, _ => current));
            Assert.Equal(IndexCoverageGap.None, snapshot.Assess(generation, scope, configuration));
            current = false;
            Assert.Equal(IndexCoverageGap.StaleGeneration | IndexCoverageGap.ChangedScope |
                IndexCoverageGap.ChangedConfiguration | IndexCoverageGap.StaleDependency,
                snapshot.Assess(new object(), new object(), new object()));
        }
        [Theory]
        [InlineData(IndexCoverageGap.ContextUnprocessed)]
        [InlineData(IndexCoverageGap.Unsupported)]
        [InlineData(IndexCoverageGap.BudgetExceeded)]
        [InlineData(IndexCoverageGap.UnknownDependency)]
        public void EveryUnprovenContextVetoesClosure(IndexCoverageGap gap)
        {
            Assert.Equal(gap, Snapshot(true, Context(), Context(gap)).Assess(generation, scope, configuration));
        }
        [Fact]
        public void EmptyInventoryDoesNotCertifyAnySymbolClosure()
        { Assert.Equal(IndexCoverageGap.NoContexts, Snapshot(true).Assess(generation, scope, configuration)); }
        [Fact]
        public void InventoryIsCopied()
        {
            var contexts = new[] { Context(IndexCoverageGap.UnknownDependency) };
            var snapshot = Snapshot(true, contexts);
            contexts[0] = Context();
            Assert.Equal(IndexCoverageGap.UnknownDependency, snapshot.Assess(generation, scope, configuration));
        }
        [Fact]
        public void LateCancellationNeverReturnsPartialAssessment()
        {
            using (var cancellation = new CancellationTokenSource())
            {
                var snapshot = Snapshot(true, new IndexContextCoverage(Identity(), IndexCoverageGap.None, _ =>
                { cancellation.Cancel(); return true; }));
                Assert.Throws<OperationCanceledException>(() => snapshot.Assess(generation, scope, configuration, cancellation.Token));
            }
        }
        [Fact]
        public void DependencyFailureDoesNotBecomeComplete()
        {
            var snapshot = Snapshot(true, new IndexContextCoverage(Identity(), IndexCoverageGap.None,
                _ => throw new InvalidOperationException("unreadable dependency")));
            Assert.Throws<InvalidOperationException>(() => snapshot.Assess(generation, scope, configuration));
        }
    }
}
