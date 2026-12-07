namespace FWO.Ai.Harness.Providers;

/// <summary>
/// Read-only stream over an event stream (text/event-stream) of the Responses API that passes every line through
/// unchanged, apart from data lines whose JSON holds a timestamp with fractional seconds (see
/// <see cref="ResponsesTimestampNormalizer"/>). It hands out one line at a time as soon as the line has arrived, so that
/// the events of a streamed answer are not delayed. Disposing it disposes the stream it reads from.
/// </summary>
internal sealed class TimestampNormalizingEventStream : Stream
{
    private const int kReadBufferSize = 8192;
    private const byte kLineFeed = (byte)'\n';
    private const byte kCarriageReturn = (byte)'\r';
    private const byte kSpace = (byte)' ';

    private readonly Stream source;
    private readonly byte[] readBuffer = new byte[kReadBufferSize];
    private readonly MemoryStream currentLine = new();
    private int readStart;
    private int readEnd;
    private bool sourceEnded;
    private ReadOnlyMemory<byte> pending = ReadOnlyMemory<byte>.Empty;

    private static ReadOnlySpan<byte> DataField => "data:"u8;

    /// <summary>
    /// Creates the stream.
    /// </summary>
    /// <param name="source">Event stream of the answer</param>
    internal TimestampNormalizingEventStream(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        this.source = source;
    }

    /// <inheritdoc />
    public override bool CanRead => true;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        return Read(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty)
        {
            return 0;
        }
        while (pending.IsEmpty && !TryTakeLine())
        {
            if (sourceEnded)
            {
                return 0;
            }
            SetReadBuffer(source.Read(readBuffer, 0, readBuffer.Length));
        }
        return TakePending(buffer);
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.IsEmpty)
        {
            return 0;
        }
        while (pending.IsEmpty && !TryTakeLine())
        {
            if (sourceEnded)
            {
                return 0;
            }
            SetReadBuffer(await source.ReadAsync(readBuffer, cancellationToken));
        }
        return TakePending(buffer.Span);
    }

    /// <inheritdoc />
    public override void Flush()
    {
        // read-only: nothing to flush
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin)
    {
        throw new NotSupportedException();
    }

    /// <inheritdoc />
    public override void SetLength(long value)
    {
        throw new NotSupportedException();
    }

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count)
    {
        throw new NotSupportedException();
    }

    /// <summary>
    /// Returns the line with the timestamps of its data rounded down to whole seconds; the line itself if it is no
    /// data line or holds no timestamp with fractional seconds. The field name, the space after it and the line end
    /// are kept.
    /// </summary>
    /// <param name="line">Line of the event stream as UTF-8, with its line end if it has one</param>
    internal static byte[] NormalizeLine(byte[] line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (!line.AsSpan().StartsWith(DataField))
        {
            return line;
        }
        int dataStart = DataField.Length;
        if (dataStart < line.Length && line[dataStart] == kSpace)
        {
            dataStart++;
        }
        int dataEnd = line.Length;
        while (dataEnd > dataStart && IsLineEnd(line[dataEnd - 1]))
        {
            dataEnd--;
        }
        byte[]? normalizedData = ResponsesTimestampNormalizer.Normalize(line.AsSpan(dataStart, dataEnd - dataStart));
        if (normalizedData == null)
        {
            return line;
        }
        using MemoryStream normalizedLine = new(dataStart + normalizedData.Length + line.Length - dataEnd);
        normalizedLine.Write(line, 0, dataStart);
        normalizedLine.Write(normalizedData);
        normalizedLine.Write(line, dataEnd, line.Length - dataEnd);
        return normalizedLine.ToArray();
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            source.Dispose();
            currentLine.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>
    /// Tells whether the byte ends a line of the event stream: a line ends with CR, LF or CR LF.
    /// </summary>
    private static bool IsLineEnd(byte value)
    {
        return value is kLineFeed or kCarriageReturn;
    }

    /// <summary>
    /// Takes the bytes read from the source; none means that the source has ended.
    /// </summary>
    private void SetReadBuffer(int count)
    {
        readStart = 0;
        readEnd = count;
        sourceEnded = count == 0;
    }

    /// <summary>
    /// Moves the read bytes up to the next line end into the current line. If the line is complete, or the source has
    /// ended with a last line without line end, the normalized line becomes the pending output and true is returned.
    /// </summary>
    private bool TryTakeLine()
    {
        ReadOnlySpan<byte> unread = readBuffer.AsSpan(readStart, readEnd - readStart);
        int lineEnd = unread.IndexOfAny(kLineFeed, kCarriageReturn);
        if (lineEnd >= 0)
        {
            currentLine.Write(unread[..(lineEnd + 1)]);
            readStart += lineEnd + 1;
            SetPendingLine();
            return true;
        }
        currentLine.Write(unread);
        readStart = readEnd;
        if (!sourceEnded || currentLine.Length == 0)
        {
            return false;
        }
        SetPendingLine();
        return true;
    }

    /// <summary>
    /// Makes the normalized current line the pending output and starts a new line.
    /// </summary>
    private void SetPendingLine()
    {
        pending = NormalizeLine(currentLine.ToArray());
        currentLine.SetLength(0);
    }

    /// <summary>
    /// Copies as much of the pending output as fits into the buffer and returns the number of bytes copied.
    /// </summary>
    private int TakePending(Span<byte> buffer)
    {
        int count = Math.Min(buffer.Length, pending.Length);
        pending.Span[..count].CopyTo(buffer);
        pending = pending[count..];
        return count;
    }
}
