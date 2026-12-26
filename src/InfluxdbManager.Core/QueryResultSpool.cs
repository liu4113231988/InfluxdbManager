using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace InfluxdbManager.Core;

/// <summary>Two private delete-on-close files, fixed-size on-disk data index and bounded logical result metadata; no in-memory rows.
/// Single producer; sealed results may be read concurrently through a serialized random-access reader.</summary>
public sealed class QueryResultSpool : IDisposable
{
    public const long MaxBytes = 512L * 1024 * 1024;
    public const long ProcessMaxBytes = 1024L * 1024 * 1024;
    public const int MaxPages = 100_000;
    private const int IndexSize = 16;
    private const int MaxPageBytes = 32 * 1024 * 1024;
    private readonly FileStream _data, _index;
    private readonly SemaphoreSlim _readGate = new(1, 1);
    private static long s_reserved;
    private long _reserved;
    private bool _complete, _faulted;
    private int _disposed;

    public ResultSetIndex ResultSets { get; } = new();
    public int PageCount { get; private set; }
    public long RowCount { get; private set; }
    public long Bytes => _reserved;

    public static QueryResultSpool Create() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InfluxdbManager", "ResultCache"));

    // Explicit root is also used by isolated tests. Each file is uniquely named and never shared.
    public QueryResultSpool(string directory)
    {
        Directory.CreateDirectory(directory);
        string stem = Path.Combine(directory, "result-" + Guid.NewGuid().ToString("N"));
        _data = OpenTemporary(stem + ".data");
        try { _index = OpenTemporary(stem + ".index"); }
        catch { _data.Dispose(); throw; }
    }

    private static FileStream OpenTemporary(string path) => new(path, FileMode.CreateNew, FileAccess.ReadWrite,
        FileShare.Read | FileShare.Delete, 8192, FileOptions.Asynchronous | FileOptions.DeleteOnClose);

    public async Task AppendAsync(QueryStreamChunk chunk, CancellationToken token = default)
    {
        ThrowIfDisposed();
        if (_complete || _faulted) throw new InvalidOperationException("Cache cannot be appended.");
        try
        {
            token.ThrowIfCancellationRequested();
            if (PageCount >= MaxPages) throw new InvalidDataException("Cache page limit exceeded.");
            using var memory = new MemoryStream();
            using (var writer = new Utf8JsonWriter(memory, QueryChunkCodec.WriterOptions))
            {
                QueryChunkCodec.Write(writer, chunk, token);
                writer.Flush();
            }
            if (memory.Length <= 0 || memory.Length > MaxPageBytes) throw new InvalidDataException("Cache page too large.");
            long increment = memory.Length + IndexSize;
            if (_reserved + increment > MaxBytes) throw new InvalidDataException("Cache size limit exceeded.");
            Reserve(increment);
            _reserved += increment;
            long offset = _data.Position;
            await _data.WriteAsync(memory.GetBuffer().AsMemory(0, (int)memory.Length), token).ConfigureAwait(false);
            byte[] index = new byte[IndexSize];
            BinaryPrimitives.WriteInt64LittleEndian(index, offset);
            BinaryPrimitives.WriteInt32LittleEndian(index.AsSpan(8), (int)memory.Length);
            BinaryPrimitives.WriteInt32LittleEndian(index.AsSpan(12), chunk.Page.RowCount);
            await _index.WriteAsync(index, token).ConfigureAwait(false);
            ResultSets.Add(chunk);
            PageCount++;
            RowCount += chunk.Page.RowCount;
        }
        catch { _faulted = true; throw; }
    }

    public async Task CompleteAsync(CancellationToken token = default)
    {
        ThrowIfDisposed();
        if (_faulted || _complete) throw new InvalidOperationException("Cache cannot be sealed.");
        await _data.FlushAsync(token).ConfigureAwait(false);
        await _index.FlushAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        _complete = true;
    }

    public async Task<QueryStreamChunk> ReadPageAsync(int index, CancellationToken token = default)
    {
        ThrowIfDisposed();
        if (!_complete || (uint)index >= (uint)PageCount) throw new ArgumentOutOfRangeException(nameof(index));
        await _readGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            var record = new byte[IndexSize];
            _index.Position = (long)index * IndexSize;
            await _index.ReadExactlyAsync(record, token).ConfigureAwait(false);
            long offset = BinaryPrimitives.ReadInt64LittleEndian(record);
            int length = BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8));
            int rowCount = BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(12));
            if (offset < 0 || length <= 0 || length > MaxPageBytes || offset > _data.Length - length)
                throw new InvalidDataException("Invalid cache index.");
            var data = new byte[length];
            _data.Position = offset;
            await _data.ReadExactlyAsync(data, token).ConfigureAwait(false);
            var chunk = QueryChunkCodec.Read(data, token);
            if (chunk.Page.RowCount != rowCount) throw new InvalidDataException("Invalid cache row count.");
            return chunk;
        }
        finally { _readGate.Release(); }
    }

    public async IAsyncEnumerable<QueryStreamChunk> ReadAllAsync([EnumeratorCancellation] CancellationToken token = default)
    {
        ThrowIfDisposed();
        if (!_complete) throw new InvalidOperationException("Cache result is incomplete.");
        for (int i = 0; i < PageCount; i++)
            yield return await ReadPageAsync(i, token).ConfigureAwait(false);
    }

    private static void Reserve(long bytes)
    {
        while (true)
        {
            long old = Interlocked.Read(ref s_reserved);
            if (old + bytes > ProcessMaxBytes) throw new InvalidDataException("Process cache limit exceeded.");
            if (Interlocked.CompareExchange(ref s_reserved, old + bytes, old) == old) return;
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _data.Dispose(); }
        catch (IOException) { /* Temporary cache may already be faulted; do not hide the original failure. */ }
        finally
        {
            try { _index.Dispose(); }
            catch (IOException) { }
            finally { Interlocked.Add(ref s_reserved, -Interlocked.Exchange(ref _reserved, 0)); }
        }
    }
}
