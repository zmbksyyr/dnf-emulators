#nullable enable
using System;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Retains the ordered delivery cursor for a committed modern-raid departure.
/// An identical client replay reopens only the response stage; already
/// confirmed disband and directory-removal packets remain confirmed.
/// </summary>
public sealed class Cn110ModernRaidLeaveDeliveryR80
{
    public Cn110ModernRaidLeaveDeliveryR80(
        GameConnectionState connection,
        long account,
        long character,
        byte[] body,
        uint raid,
        int raidId = 0,
        string? runId = null)
    {
        Connection = connection ?? throw new ArgumentNullException(nameof(connection));
        Account = account;
        Character = character;
        Body = body ?? throw new ArgumentNullException(nameof(body));
        Raid = raid;
        RaidId = raidId;
        RunId = runId;
    }

    public GameConnectionState Connection { get; }

    public long Account { get; }

    public long Character { get; }

    public byte[] Body { get; }

    public uint Raid { get; }

    public int RaidId { get; }

    internal int? FusionResult { get; init; }

    public string? RunId { get; }

    private byte stage;
    private bool hudClosed;

    public bool Delivered => stage >= 3;

    public void PrepareReplay()
    {
        if (stage >= 3)
        {
            stage = 2;
        }
    }

    public async Task<bool> PublishAsync(
        Func<Task<bool>> publishDisband,
        Func<Task<bool>> publishRemove,
        Func<Task<bool>> publishResponse,
        Func<Task<bool>>? publishTeardown = null)
    {
        ArgumentNullException.ThrowIfNull(publishDisband);
        ArgumentNullException.ThrowIfNull(publishRemove);
        ArgumentNullException.ThrowIfNull(publishResponse);

        if (stage < 1)
        {
            if (!hudClosed && publishTeardown != null)
            {
                if (!await publishTeardown()) return false;
                hudClosed = true;
            }

            if (!await publishDisband())
            {
                return false;
            }

            stage = 1;
        }

        if (stage < 2)
        {
            if (!await publishRemove())
            {
                return false;
            }

            stage = 2;
        }

        if (stage < 3)
        {
            if (!await publishResponse())
            {
                return false;
            }

            stage = 3;
        }

        return true;
    }
}
