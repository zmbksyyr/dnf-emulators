using System;
using System.Collections.Generic;

namespace DNFOrigin.Dungeon;

/// <summary>
/// One opcode 38 body ready to be sealed and written, plus the pause the caller should
/// observe before writing it. A pause of zero means "write immediately".
/// </summary>
public readonly record struct OutboundFrame(ushort Opcode, byte[] Body, bool Compressed, int DelayBeforeMs)
{
    public int Bytes => Body.Length;

    public bool CarriesRows => Body.Length > DeathNotifyWriter.DeathOnlySize;
}

/// <summary>An ordered list of frames produced by one policy decision.</summary>
public sealed class SendPlan
{
    public static SendPlan Empty { get; } = new SendPlan(Array.Empty<OutboundFrame>(), 0);

    public SendPlan(IReadOnlyList<OutboundFrame> frames, int rowCount)
    {
        Frames = frames ?? throw new ArgumentNullException(nameof(frames));
        RowCount = rowCount;
    }

    public IReadOnlyList<OutboundFrame> Frames { get; }

    public int PacketCount => Frames.Count;

    /// <summary>Total ground rows carried by the plan, not counting death-only frames.</summary>
    public int RowCount { get; }

    public int TotalDelayMs
    {
        get
        {
            int total = 0;
            for (int i = 0; i < Frames.Count; i++)
            {
                total += Frames[i].DelayBeforeMs;
            }

            return total;
        }
    }

    public int BodyBytes
    {
        get
        {
            int total = 0;
            for (int i = 0; i < Frames.Count; i++)
            {
                total += Frames[i].Bytes;
            }

            return total;
        }
    }

    public int MaxFrameBytes
    {
        get
        {
            int max = 0;
            for (int i = 0; i < Frames.Count; i++)
            {
                if (Frames[i].Bytes > max)
                {
                    max = Frames[i].Bytes;
                }
            }

            return max;
        }
    }

    public override string ToString()
    {
        return $"frames={PacketCount} rows={RowCount} bytes={BodyBytes} maxFrame={MaxFrameBytes} delay={TotalDelayMs}ms";
    }
}
