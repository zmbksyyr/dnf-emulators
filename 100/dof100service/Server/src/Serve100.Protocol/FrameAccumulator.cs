namespace Serve100.Protocol;

/// <summary>One bounded TCP stream accumulator per direction. Never treats recv as a packet.</summary>
public sealed class FrameAccumulator
{
    private readonly TransportKind _kind;
    private readonly PacketDirection _direction;
    private readonly int _maximum;
    private readonly int _chunkLimit;
    private readonly byte[] _buffer;
    private int _count;
    public int BufferedBytes => _count;
    public int Capacity => _buffer.Length;
    public byte[] PendingBytes => _buffer.AsSpan(0, _count).ToArray();
    public FrameAccumulator(TransportKind kind, PacketDirection direction, int maximum = WireRules.MaximumFrameBytes, int chunkLimit = 8192)
    {
        if (maximum < WireRules.HeaderSize(kind, direction) || maximum > WireRules.MaximumFrameBytes || chunkLimit is < 1 or > 65536)
            throw new ArgumentOutOfRangeException(nameof(maximum));
        _kind = kind; _direction = direction; _maximum = maximum; _chunkLimit = chunkLimit;
        _buffer = new byte[checked(maximum + chunkLimit)];
    }
    public IReadOnlyList<byte[]> Push(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > _chunkLimit || bytes.Length > _buffer.Length - _count)
            throw new ProtocolException("Receive buffer budget exceeded");
        bytes.CopyTo(_buffer.AsSpan(_count)); _count += bytes.Length;
        var frames = new List<byte[]>(); int consumed = 0;
        while (_count - consumed >= WireRules.HeaderSize(_kind, _direction))
        {
            var available = _buffer.AsSpan(consumed, _count - consumed);
            int length = WireRules.ValidateDeclaredLength(available, _kind, _direction, _maximum);
            if (available.Length < length) break;
            frames.Add(available[..length].ToArray()); consumed += length;
        }
        if (consumed != 0)
        {
            _buffer.AsSpan(consumed, _count - consumed).CopyTo(_buffer); _count -= consumed;
        }
        return frames;
    }
    public void Complete()
    {
        if (_count != 0) throw new ProtocolException($"Truncated TCP stream: {_count} buffered bytes");
    }
}
