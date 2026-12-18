using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

// Serializes the native carrier's sequence independently from the client.
// Group commands consume native sequence numbers without advancing the EXE's
// counter; every later client request must be remapped with a fresh checksum.
internal sealed class NativeBackendSender(NativeWire wire,Stream output,SemaphoreSlim gate)
{
    private ushort? clientSequence;
    private ushort nativeSequence;

    // The gateway has one client reader. Check its order before any
    // compatibility handler can change state, then check again at the writer.
    internal void CheckClientSequence(ReadOnlySpan<byte> frame)
    {
        if(frame.Length<13||frame[0]!=1||BinaryPrimitives.ReadInt32LittleEndian(frame[3..])!=frame.Length)
            throw new InvalidDataException("Native request envelope differs");
        ushort sequence=BinaryPrimitives.ReadUInt16LittleEndian(frame[11..]);
        if(clientSequence.HasValue&&sequence!=unchecked((ushort)(clientSequence.Value+1)))
            throw new InvalidDataException("Client carrier sequence differs");
    }

    internal async Task Client(byte[] frame,CancellationToken token,Func<bool>? suppressTownPosition=null)
    {
        if(frame.Length<13||frame[0]!=1||BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(3))!=frame.Length)throw new InvalidDataException("Native request envelope differs");
        ushort opcode=BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1));
        ushort sequence=BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(11));
        byte[] plain;lock(wire)plain=wire.Decode(opcode,frame.AsSpan(13));
        if(NativeWire.RequestChecksum(sequence,plain)!=BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(7)))throw new InvalidDataException("Client carrier checksum differs");
        await gate.WaitAsync(token);
        try{
            CheckClientSequence(frame);
            ushort next=clientSequence.HasValue?unchecked((ushort)(nativeSequence+1)):sequence;
            byte[] forwarded=frame;
            // Check under the same gate as injected C15. A movement request that
            // passed the town handler before selection may still be waiting here.
            if(opcode==35&&suppressTownPosition?.Invoke()==true){
                lock(wire)forwarded=wire.EncodeRequest(0,next,[]);
            }else if(next!=sequence){forwarded=frame.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(forwarded.AsSpan(11),next);BinaryPrimitives.WriteUInt32LittleEndian(forwarded.AsSpan(7),NativeWire.RequestChecksum(next,plain));}
            await output.WriteAsync(forwarded,token);
            clientSequence=sequence;nativeSequence=next;
        }finally{gate.Release();System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain);}
    }

    internal async Task Command(ushort opcode,byte[] logicalBody,CancellationToken token)
    {
        await gate.WaitAsync(token);
        try{
            if(!clientSequence.HasValue)throw new InvalidOperationException("Native carrier is not admitted");
            ushort next=unchecked((ushort)(nativeSequence+1));byte[] frame;
            lock(wire)frame=wire.EncodeRequest(opcode,next,logicalBody);
            await output.WriteAsync(frame,token);nativeSequence=next;
        }finally{gate.Release();}
    }
}
