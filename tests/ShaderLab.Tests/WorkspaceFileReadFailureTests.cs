using System;
using System.IO;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class WorkspaceFileReadFailureTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "workspace-read-failure-" + Guid.NewGuid().ToString("N"));
        public WorkspaceFileReadFailureTests() { Directory.CreateDirectory(root); }
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AccessAndIoFailuresAreTerminalNotQuarantinedAbsence(bool access)
        {
            var documents = new DocumentStore();
            var provider = new WorkspaceFileProvider(documents, 4096, _ => throw (access ? new UnauthorizedAccessException("denied") : new IOException("read failed")));
            string main = Path.Combine(root, "main.hlsl");
            var resolution = new IncludeResolver(provider).Resolve(main, "header.hlsl", false, new IncludeConfiguration(root));
            Assert.Equal(IncludeFailureKind.Error, resolution.FailureKind);
            var guarded = GuardedEntry.Build(HlslSource.FromDocument(new TextSnapshot("#if P\n#include \"header.hlsl\"\n#endif", 1)), new Uri(main).AbsoluteUri, provider, new IncludeConfiguration(root));
            Assert.Equal(GuardedAnalysisStatus.DependencyFailure, guarded.Preprocessing.Status);
            Assert.Empty(guarded.Preprocessing.DependencyGaps);
            Assert.False(guarded.Preprocessing.HasDefinitionProjection);
        }
        [Fact]
        public void OverlayPrecedesDiskFailureAndCancellationRemainsExceptional()
        {
            var documents = new DocumentStore(); string path = Path.Combine(root, "header.hlsl");
            documents.Open(new Uri(path).AbsoluteUri, "hlsl", "overlay", 1);
            int opens = 0;
            var provider = new WorkspaceFileProvider(documents, 4096, _ => { opens++; throw new UnauthorizedAccessException(); });
            Assert.Equal("overlay", provider.Read(path)!.Snapshot.Text); Assert.Equal(0, opens);
            Assert.Throws<OperationCanceledException>(() => new IncludeResolver(provider).Resolve(path, "header.hlsl", false, new IncludeConfiguration(root), cancellation: new CancellationToken(true)));
        }
        [Fact]
        public void DirectReadDistinguishesMissingFromExclusiveFileLock()
        {
            string path = Path.Combine(root, "header.hlsl"); var provider = new WorkspaceFileProvider(new DocumentStore());
            Assert.Null(provider.Read(path));
            Assert.Null(provider.Read(Path.Combine(root, "absent", "header.hlsl")));
            File.WriteAllText(path, "float value;");
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.ThrowsAny<IOException>(() => provider.Read(path));
                Assert.Equal(IncludeFailureKind.Error, new IncludeResolver(provider).Resolve(Path.Combine(root, "main.hlsl"), "header.hlsl", false, new IncludeConfiguration(root)).FailureKind);
            }
            Assert.Equal("float value;", provider.Read(path)!.Snapshot.Text);
        }
        [Fact]
        public void RegistryDirectoryAccessFailureCannotBecomeMissingMembership()
        {
            // A regular file cannot be enumerated as a directory. Unlike Directory.Exists,
            // the actual enumeration must preserve this I/O failure, not report absence.
            string file = Path.Combine(root, "not-directory"); File.WriteAllText(file, "file");
            Assert.ThrowsAny<IOException>(() => DependencySnapshot.ListDirectories(file, "*", CancellationToken.None));
        }
        public void Dispose() { Directory.Delete(root, true); }
    }
}
