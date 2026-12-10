namespace BackupZCrypt.IntegrationTests.Support;

/// <summary>
/// A read-only view of a file stream that fails once the reader reaches a chosen position, as a disk
/// that develops an error partway through a file would.
/// </summary>
/// <param name="inner">The stream being read, which this view owns.</param>
/// <param name="failAt">The position at or past which every read fails.</param>
/// <param name="failure">Creates the exception a failing read throws.</param>
internal sealed class FailingReadStream(Stream inner, long failAt, Func<Exception> failure) : Stream
{
    public override bool CanRead => true;

    public override bool CanSeek => inner.CanSeek;

    public override bool CanWrite => false;

    public override long Length => inner.Length;

    public override long Position
    {
        get => inner.Position;
        set => inner.Position = value;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        this.ThrowIfPastLimit();
        return inner.Read(buffer, offset, (int)Math.Min(count, failAt - inner.Position));
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        this.ThrowIfPastLimit();
        return await inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, failAt - inner.Position)], cancellationToken);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        return this.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override void Flush()
    {
        inner.Flush();
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        return inner.Seek(offset, origin);
    }

    public override void SetLength(long value)
    {
        throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        throw new NotSupportedException();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }

    private void ThrowIfPastLimit()
    {
        if (inner.Position >= failAt)
        {
            throw failure();
        }
    }
}
