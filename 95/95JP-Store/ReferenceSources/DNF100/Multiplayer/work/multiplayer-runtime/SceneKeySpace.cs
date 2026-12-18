namespace Dnf100.Multiplayer;

// One monotonically increasing scene namespace for a shared run, including
// every member's private drops. A key is never reused during that run.
internal sealed class SceneKeySpace(IEnumerable<uint> reserved)
{
    private readonly object gate=new();
    private readonly HashSet<uint> used=new(reserved);
    private int next=32768;
    internal void Reserve(IEnumerable<uint> keys){lock(gate)foreach(uint key in keys){if(key is 0 or >=ushort.MaxValue)throw new InvalidDataException("Reserved scene identity differs");used.Add(key);}}
    internal ushort Allocate(){lock(gate){while(next<ushort.MaxValue&&used.Contains((uint)next))next++;if(next>=ushort.MaxValue)throw new InvalidDataException("Shared scene identity space is exhausted");ushort result=(ushort)next++;used.Add(result);return result;}}
}

internal sealed class PrivateSceneKeys(SceneKeySpace world)
{
    private enum State { Available, Pending, Consumed }
    private sealed class Entry(uint native,ushort projected,byte[] fingerprint,Guid generation){internal readonly uint Native=native;internal readonly ushort Projected=projected;internal readonly byte[] Fingerprint=fingerprint;internal readonly Guid Generation=generation;internal State Current;}
    // Native scene keys may be reused by a different room. Keep the original
    // room binding when returning; overwriting by native key alone lets a
    // repeated announcement resurrect a consumed pickup or create two claims.
    private readonly Dictionary<(Guid Room,uint Key),Entry> native=[];
    private readonly Dictionary<ushort,Entry> projected=[];
    private Guid generation;
    internal void ActivateRoom(Guid room){if(room==Guid.Empty)throw new ArgumentException("A room generation is required");generation=room;}
    internal ushort Announce(uint nativeKey,ReadOnlySpan<byte> fingerprint)
    {
        if(nativeKey is 0 or >=ushort.MaxValue)throw new InvalidDataException("Native private scene identity differs");
        if(native.TryGetValue((generation,nativeKey),out var previous)){if(previous.Current==State.Consumed||!fingerprint.SequenceEqual(previous.Fingerprint))throw new InvalidDataException("Native private scene identity was reused");return previous.Projected;}
        ushort key=world.Allocate();var row=new Entry(nativeKey,key,fingerprint.ToArray(),generation);native.Add((generation,nativeKey),row);projected.Add(key,row);return key;
    }
    internal uint BeginPickup(uint worldKey){if(worldKey>=ushort.MaxValue||!projected.TryGetValue((ushort)worldKey,out var row)||row.Generation!=generation||row.Current!=State.Available)throw new InvalidDataException("Private pickup is not owned, current or available");row.Current=State.Pending;return row.Native;}
    internal void Complete(uint worldKey,uint nativeKey,bool success){if(worldKey>=ushort.MaxValue||!projected.TryGetValue((ushort)worldKey,out var row)||row.Generation!=generation||row.Native!=nativeKey||row.Current!=State.Pending)throw new InvalidDataException("Private pickup receipt is stale");row.Current=success?State.Consumed:State.Available;}
}
