namespace QaaS.Runner.Assertions.Reporters.Allure;

/// <summary>
/// Sends each block of a session attachment to both Allure paths. The caller owns both streams.
/// </summary>
internal sealed class AttachmentStream(Stream flat, Stream raw) : Stream
{
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count) =>
        Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        flat.Write(buffer);
        raw.Write(buffer);
    }

    public override void Flush()
    {
        flat.Flush();
        raw.Flush();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}
