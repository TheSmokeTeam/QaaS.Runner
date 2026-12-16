using System.Buffers;
using System.Text;
using System.Text.Json;
using QaaS.Framework.SDK.Session.DataObjects;

namespace QaaS.Runner.Sessions.Extensions;

internal static class ByteBoundedChunks
{
    internal static IEnumerable<(Data<object> Original, Data<object> Serialized)[]> Create(
        IEnumerable<(Data<object> Original, Data<object> Serialized)> source,
        int count,
        long? maxBytes
    )
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        if (maxBytes is <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        if (!maxBytes.HasValue)
            return source.Chunk(count);
        return Enumerate(source, count, maxBytes.Value);
    }

    private static IEnumerable<(Data<object> Original, Data<object> Serialized)[]> Enumerate(
        IEnumerable<(Data<object> Original, Data<object> Serialized)> source,
        int count,
        long limit
    )
    {
        var chunk = new List<(Data<object>, Data<object>)>();
        // Already encoded messages need no JSON writer or scratch space.
        JsonByteCounter? counter = null;
        try
        {
            long bytes = 0;
            foreach (var item in source)
            {
                var size = BodySize(item.Serialized.Body, ref counter);
                if (size > limit)
                    throw new InvalidOperationException(
                        $"One serialized message body ({size} bytes) exceeds Chunk.MaxBytes ({limit})."
                    );
                if (chunk.Count > 0 && size > limit - bytes)
                {
                    yield return chunk.ToArray();
                    chunk.Clear();
                    bytes = 0;
                }
                chunk.Add(item);
                bytes += size;
                if (chunk.Count == count)
                {
                    yield return chunk.ToArray();
                    chunk.Clear();
                    bytes = 0;
                }
            }
            if (chunk.Count > 0)
                yield return chunk.ToArray();
        }
        finally
        {
            counter?.Dispose();
        }
    }

    // This is a payload budget, not the transport's encoded request size or total retained memory.
    private static long BodySize(object? body, ref JsonByteCounter? counter) =>
        body switch
        {
            null => 0,
            byte[] bytes => bytes.LongLength,
            ReadOnlyMemory<byte> bytes => bytes.Length,
            Memory<byte> bytes => bytes.Length,
            string text => Encoding.UTF8.GetByteCount(text.AsSpan()),
            _ => (counter ??= new JsonByteCounter()).Measure(body),
        };

    // Converters may inspect BytesPending and BytesCommitted. Start each body
    // with the serializer's default capacity and respect its growth boundaries.
    // The count is all we need, so previously committed content can be discarded.
    private sealed class JsonByteCounter : IBufferWriter<byte>, IDisposable
    {
        private Utf8JsonWriter? _writer;
        private byte[]? _buffer;
        private int _used;

        public long Measure(object body)
        {
            if (_writer == null)
                _writer = new Utf8JsonWriter(
                    this,
                    new JsonWriterOptions { MaxDepth = 64, SkipValidation = true }
                );
            else
                _writer.Reset();
            _used = 0;
            JsonSerializer.Serialize(_writer, body);
            var count = _writer.BytesCommitted + _writer.BytesPending;
            if (
                _buffer is { } buffer
                && buffer.Length > JsonSerializerOptions.Default.DefaultBufferSize
            )
            {
                _writer.Reset();
                ReleaseBuffer();
            }
            return count;
        }

        public void Advance(int count)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(count, (_buffer?.Length ?? 0) - _used);
            _used += count;
        }

        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
            var size = (long)_used + Math.Max(1, sizeHint);
            if (size > Array.MaxLength)
                throw new OutOfMemoryException();
            if (_buffer == null || _buffer.Length < size)
            {
                var capacity =
                    _buffer == null
                        ? JsonSerializerOptions.Default.DefaultBufferSize
                        : Math.Min(2L * _buffer.Length, Array.MaxLength);
                ReleaseBuffer();
                _buffer = ArrayPool<byte>.Shared.Rent((int)Math.Max(size, capacity));
            }
            return _buffer.AsMemory(_used);
        }

        private void ReleaseBuffer()
        {
            if (_buffer == null)
                return;
            ArrayPool<byte>.Shared.Return(_buffer, clearArray: true);
            _buffer = null;
        }

        public void Dispose()
        {
            try
            {
                _writer?.Dispose();
            }
            finally
            {
                ReleaseBuffer();
            }
        }
    }
}
