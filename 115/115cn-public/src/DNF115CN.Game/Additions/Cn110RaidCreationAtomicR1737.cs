using System;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidDirectory
{
    /// <summary>
    /// Rolls back the in-memory group and replay receipt if durable lobby
    /// persistence rejects creation.  The recovered Create method inserted
    /// both objects before invoking persistence, poisoning all later creates.
    /// </summary>
    public Snapshot CreateAtomicR1737(GameConnectionState connection,
        RaidCommandCn115.CreateRequest options, Limits limits, ushort sequence, byte[] request)
    {
        Identity(connection, out _, out long character);
        (long, long, ushort) receipt = (connection.ConnectionId, character, sequence);
        try
        {
            return Create(connection, options, limits, sequence, request);
        }
        catch
        {
            uint staleKey = 0;
            using (gate.EnterScope())
            {
                if (receipts.TryGetValue(receipt, out (byte[], uint) saved))
                {
                    staleKey = saved.Item2;
                    receipts.Remove(receipt);
                    groups.Remove(staleKey);
                }
            }
            if (staleKey != 0)
            {
                try { DurableMutationR171?.Invoke(staleKey, null); }
                catch { /* Preserve the original creation failure. */ }
            }
            throw;
        }
    }
}
