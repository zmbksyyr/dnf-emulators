using System;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Current 56.2.17.0 C2S46 result fields used by the single-connection Purify settlement path.
/// The client serializes its current PVF rank-grade byte for the participant and aggregate.
/// </summary>
public static class Cn115PurifyDungeonResultCn115
{
    public const int FrameLength = 77;
    public const int DecryptedBodyLength = 64;
    public const int SingleMemberRatingOffset = 10;
    public const int AggregateRatingOffset = 11;

    /// <summary>
    /// [SERVER_POLICY] Project the current Etc/RankSystemInfo.etc [rank grade] ladder
    /// to the Purify star domain: 99/90/80 => 3; 60/50 => 2; 30/20 => 1; 10 => 0.
    /// The grade set and ordering come from the pinned current PVF; point projection is policy.
    /// </summary>
    public static bool TryMapGradeToPurificationStars(byte grade, out byte stars)
    {
        stars = grade switch
        {
            99 or 90 or 80 => 3,
            60 or 50 => 2,
            30 or 20 => 1,
            10 => 0,
            _ => byte.MaxValue
        };
        return stars != byte.MaxValue;
    }

    public static bool TryParseSingleMemberRating(ReadOnlySpan<byte> body, out byte rating)
        => TryParseSingleMemberRating(body, out rating, out _);

    public static bool TryParseSingleMemberRating(ReadOnlySpan<byte> body, out byte rating, out byte nativeGrade)
    {
        rating = 0;
        nativeGrade = 0;
        if (body.Length != DecryptedBodyLength || body[0] != 0)
            return false;

        byte memberGrade = body[SingleMemberRatingOffset];
        byte aggregateGrade = body[AggregateRatingOffset];
        if (memberGrade != aggregateGrade || !TryMapGradeToPurificationStars(aggregateGrade, out rating))
            return false;

        nativeGrade = aggregateGrade;
        return true;
    }
}
