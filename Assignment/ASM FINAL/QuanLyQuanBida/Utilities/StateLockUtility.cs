using System.Collections.Concurrent;

namespace QuanLyQuanBida.Utilities
{
    /// <summary>
    /// Khóa bất đồng bộ theo key (in-process) nhằm chống race condition read-modify-write
    /// khi nhiều request đồng thời cập nhật JSON trong bảng AiStates.
    /// </summary>
    public static class StateLockUtility
    {
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new(StringComparer.OrdinalIgnoreCase);

        public static async Task<IDisposable> AcquireAsync(string key, CancellationToken cancellationToken = default)
        {
            var gate = Locks.GetOrAdd(string.IsNullOrWhiteSpace(key) ? "__GLOBAL__" : key, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            return new Releaser(gate);
        }

        private sealed class Releaser : IDisposable
        {
            private SemaphoreSlim? _gate;
            public Releaser(SemaphoreSlim gate) => _gate = gate;

            public void Dispose()
            {
                var gate = Interlocked.Exchange(ref _gate, null);
                gate?.Release();
            }
        }
    }
}
