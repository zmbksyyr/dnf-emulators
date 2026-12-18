using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

// The native host commits C19. This read-only mirror uses the matching ACK
// to change a public view of the same equipment row.
internal sealed class PeerEquipmentSnapshot(ushort actor,byte[] binding,NativeCreatureLevels? creatures=null)
{
    private readonly byte group=binding.Length>4?binding[3]:(byte)0;
    private readonly byte channel=binding.Length>4?binding[4]:(byte)0;
    private sealed record Move(byte From,ushort FromSlot,byte To,ushort ToSlot,uint Item,byte[]? Row,byte[]? Displaced=null)
    {
        internal bool ChangesEquipment => From==3 || To==3;
    }
    private readonly Dictionary<(byte Container,ushort Slot),(uint Item,byte[] Row)> removed=new();
    private readonly NativeMainEquipment main=new();
    private readonly NativeSpecialEquipment special=new();
    private Move? pending;
    private byte[]? current=binding;
    private readonly byte[] initialBinding=binding.ToArray();

    private byte[]? Projection(ReadOnlySpan<byte> value,out int logicalLength) =>
        PeerProfileWire.ProjectBinding(value,actor,out logicalLength,group,channel);

    internal byte[]? PublicSummary()=>PeerProfileWire.PublicSummary(current??initialBinding,actor,group,channel,
        current is not null&&pending is not {ChangesEquipment:true});

    internal byte[]? Project()
    {
        if(pending is {ChangesEquipment:true}||current is not {} sample||
            Projection(sample,out int logical) is null||
            !PeerProfileWire.TryEquipmentRows(sample,out var equipped,out _))return null;
        var pet=equipped.SingleOrDefault(r=>r.Slot==26);byte level=0;
        if(pet.Size>0)
        {
            uint uid=U32(sample,pet.Offset+5);
            if(creatures is not null&&creatures.TryGet(uid,out byte known)&&known>0)level=known;
            else
            {
                // The original native binding remains valid for its same pet;
                // a different pet requires its own N105 level record.
                if(!PeerProfileWire.TryEquipmentRows(initialBinding,out var original,out _)||
                    Projection(initialBinding,out int oldLogical) is null||
                    original.SingleOrDefault(r=>r.Slot==26) is not {Size:>0} old||U32(initialBinding,old.Offset+5)!=uid)return null;
                level=initialBinding[oldLogical-21];
            }
        }
        var view=sample.ToArray();view[logical-21]=level;
        return Projection(view,out _);
    }

    internal void BeginMove(ReadOnlySpan<byte> body)
    {
        if(current is null)return;
        if(pending is not null || body.Length!=32 || body[28..].IndexOfAnyExcept((byte)0)>=0){Invalidate();return;}
        byte from=body[0],to=body[11];
        ushort fromSlot=U16(body,1),toSlot=U16(body,12);
        if(from!=3 && to!=3)
        {
            ForgetBagRow(from,fromSlot);
            ForgetBagRow(to,toSlot);
            pending=new(from,fromSlot,to,toSlot,U32(body,3),null);
            return;
        }

        uint item=U32(body,3),targetItem=U32(body,14);
        byte[]? row=null,displaced=null;
        if(((from==3&&to is 0 or 1 or 7)||(to==3&&from is 0 or 1 or 7)) && U32(body,7)==1 &&
            PeerProfileWire.TryEquipmentRows(current,out var equipped,out _))
        {
            if(from==3 && Fits(to,fromSlot) && targetItem==0 && equipped.FirstOrDefault(r=>r.Slot==fromSlot) is {Size:>0} source && source.Item==item)
                row=current.AsSpan(source.Offset,source.Size).ToArray();
            else if(to==3)
            {
                var destination=equipped.SingleOrDefault(r=>r.Slot==toSlot);
                bool confirmedSwap=Fits(from,toSlot) && destination.Size>0 && destination.Item==targetItem;
                if(Fits(from,toSlot)&&(destination.Size==0 && targetItem==0 || confirmedSwap))
                {
                    row=removed.TryGetValue((from,fromSlot),out var previous) && previous.Item==item && previous.Row[0]==toSlot
                        ? previous.Row : from==0?main.WornRow(fromSlot,item,toSlot):special.WornRow(from,fromSlot,item,toSlot);
                    if(confirmedSwap)displaced=current.AsSpan(destination.Offset,destination.Size).ToArray();
                }
            }
        }
        pending=new(from,fromSlot,to,toSlot,item,row,displaced);
    }

    internal void AcknowledgeMove(ReadOnlySpan<byte> body)
    {
        if(pending is not {} move || current is not {} sample)return;
        pending=null;
        if(!move.ChangesEquipment)return;
        if(body.Length>=3 && body[0]==0)return;
        if(body.Length!=16 || body[0]!=1 || body[1]!=move.From || U16(body,2)!=move.FromSlot || U32(body,4)!=1 ||
            body[8]!=move.To || U16(body,9)!=move.ToSlot || body[11..].IndexOfAnyExcept((byte)0)>=0 || move.Row is null ||
            Projection(sample,out int logicalLength) is null ||
            !PeerProfileWire.TryEquipmentRows(sample,out var equipped,out int rowsEnd))
        {
            Invalidate();
            return;
        }
        byte slot=move.Row[0];
        var next=PeerProfileWire.ReplaceEquipmentRow(sample,equipped,rowsEnd,logicalLength,slot,move.To==3?move.Row:null);
        if(Projection(next,out _) is null){Invalidate();return;}
        current=next;
        if(move.From==3)RememberBagRow(move.To,move.ToSlot,move.Item,move.Row);
        else if(move.Displaced is {} old)RememberBagRow(move.From,move.FromSlot,U32(old,1),old);
        else ForgetBagRow(move.From,move.FromSlot);
    }

    internal void ObserveBag(ushort opcode,ReadOnlySpan<byte> body)
    {
        if(current is null||body.IsEmpty||body[0] is not (0 or 1 or 7))return;
        byte container=body[0];
        // A full list supersedes the bag; an incremental notice supersedes
        // only its named slots, including deletions.
        if(opcode==13)ClearRemoved(container);
        bool parsed=container==0?main.Observe(opcode,body,slot=>removed.Remove((container,slot))):special.Observe(opcode,body,slot=>removed.Remove((container,slot)));
        if(!parsed){if(container==0)main.Clear();else special.Clear(container);ClearRemoved(container);}
    }

    internal void ObserveWorn(ushort opcode,ReadOnlySpan<byte> body)
    {
        if(current is not {} sample)return;
        if(opcode!=14||body.Length<3||body[0]!=3||pending is not null){Invalidate();return;}
        int count=U16(body,1),at=3;
        if(count>38){Invalidate();return;}
        var seen=new HashSet<byte>();
        for(int i=0;i<count;i++)
        {
            if(body.Length-at<153||U16(body,at)>36){Invalidate();return;}
            byte slot=body[at];int width=slot<=11?199:153;
            if(!seen.Add(slot)||body.Length-at<width){Invalidate();return;}
            var source=body.Slice(at,width);at+=width;
            uint item=U32(source,2);byte[]? row=null;
            if(item is >0 and <int.MaxValue)
            {
                row=slot is >=12 and <=25?NativeMainEquipment.ProjectRow(source,slot):NativeSpecialEquipment.ProjectRow(source,slot);
                if(row is null){Invalidate();return;}
            }
            else if(item!=uint.MaxValue){Invalidate();return;}
            if(Projection(sample,out int logical) is null||!PeerProfileWire.TryEquipmentRows(sample,out var equipped,out int end)){Invalidate();return;}
            sample=PeerProfileWire.ReplaceEquipmentRow(sample,equipped,end,logical,slot,row);
        }
        if(body.Length!=((at+7)&~7)||body[at..].IndexOfAnyExcept((byte)0)>=0||Projection(sample,out _) is null){Invalidate();return;}
        current=sample;
    }

    private static bool Fits(byte container,ushort slot)=>container==0?slot is >=12 and <=25:NativeSpecialEquipment.Fits(container,slot);
    private void ClearRemoved(byte container){foreach(var key in removed.Keys.Where(k=>k.Container==container).ToArray())removed.Remove(key);}
    private void ForgetBagRow(byte container,ushort slot){removed.Remove((container,slot));if(container==0)main.Remove(slot);else special.Remove(container,slot);}

    private void RememberBagRow(byte container,ushort slot,uint item,byte[] row)
    {
        if(container==0)main.Remove(slot);else special.Remove(container,slot);
        if(removed.Count>=38)removed.Clear();
        removed[(container,slot)]=(item,row);
    }

    private void Invalidate()
    {
        current=null;
        pending=null;
        removed.Clear();
        main.Clear();
        special.Clear();
    }

    private static ushort U16(ReadOnlySpan<byte> bytes,int at) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[at..]);
    private static uint U32(ReadOnlySpan<byte> bytes,int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]);
}
