using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

// N105 precedes the selection binding. Retain only the owner's pet UID/level;
// stomach, experience and names are neither published nor reconstructed.
internal sealed class NativeCreatureLevels
{
    private Dictionary<uint,byte> levels=[];
    internal bool TryGet(uint uid,out byte level)=>levels.TryGetValue(uid,out level);
    internal void Clear()=>levels.Clear();
    internal bool Observe(ReadOnlySpan<byte> body)
    {
        if(body.IsEmpty)return Reject();
        int at=1;var next=new Dictionary<uint,byte>();
        for(int i=0;i<body[0];i++)
        {
            if(body.Length-at<16)return Reject();
            uint uid=BinaryPrimitives.ReadUInt32LittleEndian(body[at..]);byte mode=body[at+5];
            if(uid is 0 or >int.MaxValue||mode>1)return Reject();
            int levelAt=at+10+(mode==1?2:0);
            if(body.Length-levelAt<6)return Reject();
            byte level=body[levelAt];uint nameBytes=BinaryPrimitives.ReadUInt32LittleEndian(body[(levelAt+1)..]);
            if(nameBytes>29||body.Length-levelAt<6+nameBytes||!next.TryAdd(uid,level))return Reject();
            at=levelAt+6+(int)nameBytes;
        }
        if(body.Length!=((at+7)&~7)||body[at..].IndexOfAnyExcept((byte)0)>=0)return Reject();
        levels=next;return true;
    }
    private bool Reject(){Clear();return false;}
}
