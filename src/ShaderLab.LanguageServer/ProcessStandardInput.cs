using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ShaderLab.LanguageServer
{
    /// <summary>
    /// Standalone-process bridge for borrowed stdin, whose synchronous OS read may not
    /// support cancellation. Only this background thread may outlive the session, and
    /// only until process termination. Closing never claims to cancel or join that read.
    /// </summary>
    internal sealed class ProcessStandardInput : Stream
    {
        internal const int BufferSize = 4096;
        private readonly Stream borrowedInput;
        private readonly object gate = new object();
        private readonly byte[] buffer = new byte[BufferSize];
        private TaskCompletionSource<int>? pending;
        private Memory<byte> destination;
        private bool closed;
        private bool eof;
        private Exception? failure;
        private readonly TaskCompletionSource readerCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task ReaderCompletion => readerCompletion.Task;

        public ProcessStandardInput(Stream borrowedInput)
        {
            this.borrowedInput = borrowedInput ?? throw new ArgumentNullException(nameof(borrowedInput));
            new Thread(() =>
            {
                try { ReadLoop(); }
                finally { readerCompletion.TrySetResult(); }
            }) { IsBackground = true, Name = "ShaderLab process stdin" }.Start();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task<int> result;
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(closed, this);
                if (pending != null) { throw new InvalidOperationException("Only one stdin read may be pending."); }
                if (failure != null) { throw failure; }
                if (eof || destination.Length == 0) { return 0; }
                this.destination = destination;
                pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                result = pending.Task;
                Monitor.Pulse(gate);
            }
            // Cancellation closes the session-facing adapter, not the borrowed OS stream.
            using var registration = cancellationToken.Register(() => CloseSession(cancellationToken));
            return await result.ConfigureAwait(false);
        }

        private void ReadLoop()
        {
            while (true)
            {
                int count;
                lock (gate)
                {
                    while (!closed && pending == null) { Monitor.Wait(gate); }
                    if (closed) { return; }
                    // This is read admission. Close prevents all subsequent admissions.
                    count = Math.Min(buffer.Length, destination.Length);
                }
                int read = 0;
                Exception? error = null;
                try { read = borrowedInput.Read(buffer, 0, count); }
                catch (Exception exception) { error = exception; }
                lock (gate)
                {
                    // A read already admitted may finish after close; never deliver it.
                    if (closed) { return; }
                    TaskCompletionSource<int> completion = pending!;
                    pending = null;
                    if (error != null) { failure = error; completion.TrySetException(error); }
                    else
                    {
                        eof = read == 0;
                        buffer.AsMemory(0, read).CopyTo(destination);
                        completion.TrySetResult(read);
                    }
                    destination = default;
                    if (error != null || eof) { return; }
                }
            }
        }

        private void CloseSession(CancellationToken cancellationToken)
        {
            lock (gate)
            {
                if (closed) { return; }
                closed = true;
                destination = default;
                if (cancellationToken.IsCancellationRequested) { pending?.TrySetCanceled(cancellationToken); }
                else { pending?.TrySetException(new ObjectDisposedException(nameof(ProcessStandardInput))); }
                pending = null;
                Monitor.Pulse(gate);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { CloseSession(default); }
            // stdin is borrowed: disposing it is neither necessary nor a cancellation guarantee.
            base.Dispose(disposing);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
