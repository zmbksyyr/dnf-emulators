namespace DNF115CN.Game.Protocol;

public static class Cn110SettlementRequest
{
    // CN110 RVA 1704f00 takes encrypted body size, not whole-frame size.
    // Different party sizes produce different padded payloads for C46.
    public static bool HasSupportedFrameLength(int frameLength)
    {
        return frameLength >= 13 && HasSupportedBodyLength(frameLength - 13);
    }

    public static bool HasSupportedBodyLength(int bodyLength) =>
        bodyLength >= 48 && bodyLength <= 112 && (bodyLength & 15) == 0;
}
