using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

// Only replay the selected character's own successfully acknowledged path from Seria.
internal sealed class NativeGuildHallRoute
{
    internal const ushort ExitSeria=1418;
    internal sealed record Step(ushort Opcode,byte[] Body,uint Town,byte Area,ushort SourceX,ushort SourceY,ushort X,ushort Y,byte Direction);
    private readonly List<Step> confirmed=[];
    private Step? pending;

    internal void Depart(ushort opcode,uint town,byte area,ushort sourceX,ushort sourceY,ReadOnlySpan<byte> body)
    {
        pending=null;
        if(opcode==ExitSeria)
        {
            if(town==38&&area==1&&body.Length==0)
            {
                confirmed.Clear();
                pending=new(opcode,[],38,0,sourceX,sourceY,0,0,0);
            }
            return;
        }
        if(!NativeGuildDirectory.Padding(body,21)||BinaryPrimitives.ReadUInt32LittleEndian(body[10..])!=town||body[14]!=area)return;
        uint destination=BinaryPrimitives.ReadUInt32LittleEndian(body);
        byte room=body[4];
        if((town,area)==(38u,(byte)1))confirmed.Clear();
        else if(confirmed.Count==0||confirmed[^1].Town!=town||confirmed[^1].Area!=area)return;
        if(confirmed.Count>=6)return;
        pending=new(opcode,body[..21].ToArray(),destination,room,sourceX,sourceY,0,0,0);
    }

    internal Step? Arrived(uint town,byte area,ushort x,ushort y,byte direction)
    {
        Step? completed=null;
        if(pending is {} step&&step.Town==town&&step.Area==area)
        {
            completed=step with{X=x,Y=y,Direction=direction};
            confirmed.Add(completed);
        }
        else if(confirmed.Count!=0&&(confirmed[^1].Town!=town||confirmed[^1].Area!=area))confirmed.Clear();
        pending=null;
        return completed;
    }

    internal Step[]? ForHall(uint town,byte area)=>town==8&&confirmed.Count>0&&
        confirmed[^1].Town==town&&confirmed[^1].Area==area?confirmed.ToArray():null;

    internal void Clear()
    {
        pending=null;
        confirmed.Clear();
    }
}
