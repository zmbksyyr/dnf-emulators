using System.Buffers.Binary;
using PvfLib;

namespace Dnf100.Multiplayer.Raids;

internal sealed class PreyBoardingMap100
{
    internal const byte Camp=2,Deck=3;
    internal const uint Town=59;
    internal readonly record struct Point(ushort X,ushort Y);
    private readonly record struct Rectangle(int X,int Y,int Width,int Height)
    {
        internal bool Contains(Point point)=>point.X>=X&&point.X<X+Width&&point.Y>=Y&&point.Y<Y+Height;

        internal Point? SpawnInside(Rectangle gate)
        {
            int left=Math.Max(X,gate.X),right=Math.Min(X+Width,gate.X+gate.Width);
            int top=Math.Max(Y,gate.Y),bottom=Math.Min(Y+Height,gate.Y+gate.Height);
            if(left>=right||top>=bottom)return null;
            return new(checked((ushort)Math.Clamp(gate.X+gate.Width/2,left,right-1)),
                checked((ushort)Math.Clamp(gate.Y+gate.Height/2,top,bottom-1)));
        }
    }

    private static readonly Point BoardingArrival=new(1164,176);
    private readonly Dictionary<byte,Rectangle[]> movement=[];
    private readonly Dictionary<(byte From,byte To),(Rectangle Gate,Rectangle ArrivalGate,Point Arrival)> passages=[];

    internal PreyBoardingMap100(Cn20210930WorldResourceReader reader)
    {
        var town=reader.ReadTown((int)Town);
        var maps=town.Areas.Where(area=>area.Id is Deck or 4 or 5).ToDictionary(area=>checked((byte)area.Id),area=>reader.ReadMapPath(area.MapPath));
        if(maps.Count!=3)throw new InvalidDataException("CN100 Prey ship maps are incomplete");
        foreach(var (area,map) in maps)
        {
            var values=map.VirtualMovableArea;
            if(values.Length==0||values.Length%4!=0)throw new InvalidDataException("CN100 Prey ship has no usable walking bounds");
            var rectangles=new Rectangle[values.Length/4];
            for(int i=0;i<rectangles.Length;i++)
            {
                int at=i*4;
                rectangles[i]=new(values[at],values[at+1],values[at+2],values[at+3]);
                if(rectangles[i].Width<=0||rectangles[i].Height<=0)throw new InvalidDataException("Invalid CN100 Prey ship walking bounds");
            }
            movement.Add(area,rectangles);
        }

        if(!CanWalk(Deck,BoardingArrival))throw new InvalidDataException("The original boarding arrival is outside the CN100 ship deck");
        foreach((byte from,byte to) in new (byte,byte)[]{(Deck,4),(4,Deck),(Deck,5),(5,Deck)})
        {
            var forward=maps[from].TownTransitions.Single(row=>row.TownId==Town&&row.AreaId==to);
            var reverse=maps[to].TownTransitions.Single(row=>row.TownId==Town&&row.AreaId==from);
            var sourceGate=new Rectangle(forward.X,forward.Y,forward.Width,forward.Height);
            var arrivalGate=new Rectangle(reverse.X,reverse.Y,reverse.Width,reverse.Height);
            int x=arrivalGate.X+arrivalGate.Width/2,y=arrivalGate.Y+arrivalGate.Height/2;
            var arrival=movement[to].Select(rectangle=>rectangle.SpawnInside(arrivalGate))
                .OfType<Point>().OrderBy(point=>Math.Abs(point.X-x)+Math.Abs(point.Y-y)).Select(point=>(Point?)point)
                .FirstOrDefault()??throw new InvalidDataException("CN100 Prey ship exit has no safe arrival");
            passages.Add((from,to),(sourceGate,arrivalGate,arrival));
        }
    }

    internal bool CanWalk(byte area,Point point)=>movement.TryGetValue(area,out var bounds)&&bounds.Any(rectangle=>rectangle.Contains(point));

    internal bool TryTravel(byte area,Point current,ReadOnlySpan<byte> body,out byte destination,out Point arrival)
    {
        destination=body.Length>=5?body[4]:(byte)0;
        arrival=default;
        if(body.Length is not (21 or 24)||BinaryPrimitives.ReadUInt32LittleEndian(body)!=Town||
           BinaryPrimitives.ReadUInt32LittleEndian(body[10..])!=Town||body[14]!=area||
           body[9] is not (0 or 1 or 5)||body[15..].IndexOfAnyExcept((byte)0)>=0)return false;
        var requested=new Point(BinaryPrimitives.ReadUInt16LittleEndian(body[5..]),BinaryPrimitives.ReadUInt16LittleEndian(body[7..]));
        if(area==Camp&&destination==Deck&&requested==BoardingArrival)
        {
            arrival=BoardingArrival;
            return true;
        }
        if(!passages.TryGetValue((area,destination),out var passage)||!passage.Gate.Contains(current)||
           !passage.ArrivalGate.Contains(requested))return false;
        arrival=passage.Arrival;
        return true;
    }
}
