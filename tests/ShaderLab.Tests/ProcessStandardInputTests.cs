using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class ProcessStandardInputTests
    {
        [Fact]
        public async Task HandoffIsDemandDrivenBoundedAndPreservesEof()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var source = new ControlledInput();
            using var input = new ProcessStandardInput(source);
            byte[] destination = new byte[ProcessStandardInput.BufferSize * 2];
            Task<int> read = input.ReadAsync(destination, timeout.Token).AsTask();
            await source.Entered.Task.WaitAsync(timeout.Token);
            Assert.Equal(ProcessStandardInput.BufferSize, source.RequestedCount);
            Assert.Equal(1, source.ReadCount);
            Assert.Throws<InvalidOperationException>(() => input.ReadAsync(destination).GetAwaiter().GetResult());
            source.Release.Set();
            Assert.Equal(ProcessStandardInput.BufferSize, await read.WaitAsync(timeout.Token));
            Assert.Equal(1, source.ReadCount); // No prefetch, even with the reader unblocked.
            Assert.All(destination.AsSpan(0, ProcessStandardInput.BufferSize).ToArray(), value => Assert.Equal((byte)42, value));
            Assert.Equal(0, await input.ReadAsync(destination, timeout.Token));
            await input.ReaderCompletion.WaitAsync(timeout.Token);
            Assert.Equal(0, await input.ReadAsync(destination, timeout.Token));
            Assert.Equal(2, source.ReadCount);
            Assert.False(source.Disposed);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task SessionCloseCompletesManagedReadButDoesNotCancelBorrowedRead(bool cancel)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var cancellation = new CancellationTokenSource();
            using var source = new ControlledInput();
            using var input = new ProcessStandardInput(source);
            byte[] destination = new byte[16];
            Task<int> read = input.ReadAsync(destination, cancellation.Token).AsTask();
            try
            {
                await source.Entered.Task.WaitAsync(timeout.Token);
                if (cancel) { cancellation.Cancel(); }
                else { input.Dispose(); }
                if (cancel) { await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(timeout.Token)); }
                else { await Assert.ThrowsAsync<ObjectDisposedException>(() => read.WaitAsync(timeout.Token)); }
                Assert.False(input.ReaderCompletion.IsCompleted); // The OS-style read is still blocked.
                Assert.False(source.Disposed);
                await Assert.ThrowsAsync<ObjectDisposedException>(() => input.ReadAsync(destination).AsTask());
                source.Release.Set(); // Test owns the fake; production relies on process termination if blocked.
                await input.ReaderCompletion.WaitAsync(timeout.Token);
                Assert.All(destination, value => Assert.Equal((byte)0, value));
                Assert.Equal(1, source.ReadCount); // No delivery or further read admission after close.
            }
            finally { source.Release.Set(); await input.ReaderCompletion.WaitAsync(timeout.Token); }
        }

        [Fact]
        public async Task ErrorIsDeliveredAndNoFurtherReadsAreAdmitted()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var source = new ControlledInput { Error = new IOException("test failure") };
            using var input = new ProcessStandardInput(source);
            try
            {
                Task<int> read = input.ReadAsync(new byte[1], timeout.Token).AsTask();
                await source.Entered.Task.WaitAsync(timeout.Token);
                source.Release.Set();
                Assert.Same(source.Error, await Assert.ThrowsAsync<IOException>(() => read));
                await input.ReaderCompletion.WaitAsync(timeout.Token);
                Assert.Same(source.Error, await Assert.ThrowsAsync<IOException>(() => input.ReadAsync(new byte[1]).AsTask()));
                Assert.Equal(1, source.ReadCount);
            }
            finally { source.Release.Set(); }
        }

        private sealed class ControlledInput : Stream
        {
            public TaskCompletionSource Entered { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            public ManualResetEventSlim Release { get; } = new ManualResetEventSlim();
            public int ReadCount;
            public int RequestedCount;
            public bool Disposed;
            public IOException? Error;
            public override int Read(byte[] buffer, int offset, int count)
            {
                RequestedCount = count;
                int call = Interlocked.Increment(ref ReadCount);
                Entered.TrySetResult();
                Release.Wait();
                if (Error != null) { throw Error; }
                if (call > 1) { return 0; }
                Array.Fill(buffer, (byte)42, offset, count);
                return count;
            }
            protected override void Dispose(bool disposing) { Disposed = true; Release.Set(); base.Dispose(disposing); }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
