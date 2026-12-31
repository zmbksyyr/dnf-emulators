using Serve100.Game;

namespace Serve100.Host;

// Positions are local to the viewer's town scene. This never changes a dungeon gate or a player route.
internal static class LocalCompanionPlacement
{
    internal readonly record struct Spot(int Id,ushort X,ushort Y);
    private static readonly int[] Supports=[6,22,21];
    private static readonly int[] Opening=[6,1,3,22,21,7];
    internal static readonly int[][] Pages=Opening.Concat(Enumerable.Range(1,LocalCompanionRoster.Count).Except(Opening)).Chunk(6).ToArray();

    internal static Spot[] Plan(LocalTownLayout layout,bool raid,bool gate,int page,ushort anchorX,ushort anchorY,Random rng)
    {
        var walks=layout.Walkable;
        var doors=layout.Entrances;
        int center=Math.Clamp((int)anchorX,308,short.MaxValue-308);
        var places=new List<(int X,int Y)>();
        bool Walkable(int x,int y)
        {
            if(x<1||y<1||x>short.MaxValue||y>short.MaxValue)return false;
            foreach(var zone in walks)
                if(Inside(zone,x,y))return true;
            return walks.IsEmpty;
        }
        bool OnDoor(int x,int y)
        {
            foreach(var door in doors)if(Inside(door,x,y))return true;
            return false;
        }
        bool Add(int x,int y,int spacing)
        {
            if(!Walkable(x,y)||OnDoor(x,y))return false;
            foreach(var other in places)
                if(Math.Abs(other.X-x)<spacing&&Math.Abs(other.Y-y)<52)return false;
            places.Add((x,y));
            return true;
        }
        // Prefer the sides of the trigger, keeping the clickable characters outside the travel rectangle.
        void Around(LocalTownRect door)
        {
            int dx=door.X+door.Width/2,dy=door.Y+door.Height/2;
            int wanted=places.Count+3;
            foreach(int range in new[]{65,148,231,314})
            {
                foreach(int side in new[]{-1,1})
                {
                    int x=dx+side*(door.Width/2+range);
                    if(!Add(x,dy,72))Nearest(x,dy,72);
                    if(places.Count>=wanted)return;
                }
            }
        }
        void Nearest(int x,int y,int gap)
        {
            int best=int.MaxValue,bx=0,by=0;
            foreach(var r in walks)
            {
                int padX=Math.Min(12,(r.Width-1)/2),padY=Math.Min(8,(r.Height-1)/2);
                int px=Math.Clamp(x,r.X+padX,r.X+r.Width-1-padX);
                int py=Math.Clamp(y,r.Y+padY,r.Y+r.Height-1-padY);
                int distance=Math.Abs(x-px)+Math.Abs(y-py);
                if(distance>=best||OnDoor(px,py))continue;
                bool free=true;
                foreach(var other in places)
                    if(Math.Abs(other.X-px)<gap&&Math.Abs(other.Y-py)<52){free=false;break;}
                if(free){best=distance;bx=px;by=py;}
            }
            if(best!=int.MaxValue)Add(bx,by,gap);
        }

        int wantedPage=page>0?Pages[page-1].Length:0;
        if(gate)
            foreach(var door in doors)
            {
                if(places.Count>=21)break;
                Around(door);
            }
        int target=raid?Math.Max(12,places.Count+3):gate?Math.Max(6,places.Count+2):
            wantedPage!=0?wantedPage:rng.Next(4,8);
        if(raid||gate&&doors.IsEmpty||wantedPage>0&&walks.IsEmpty)
        {
            // Keep a welcoming group at the actual raid arrival point as well as the dungeon doors.
            for(int i=0;i<6&&places.Count<target;i++)
            {
                int x=center+(i%2==0?-1:1)*(104+86*(i/2));
                int y=anchorY+(i%3-1)*16;
                if(!Add(x,y,68))Nearest(x,y,68);
            }
        }
        if(raid&&walks.IsEmpty&&doors.IsEmpty)
        {
            for(int i=0;i<6;i++)
                Add(center+(i%2==0?-1:1)*(62+86*(i/2)),anchorY+56,40);
        }
        // Fill the rest across the street. Try wider spacing first, then relax on narrow platforms.
        for(int i=0;i<target*20&&places.Count<target;i++)
        {
            int x,y;
            if(!walks.IsEmpty)
            {
                var r=walks[rng.Next(walks.Length)];
                x=r.X+rng.Next(r.Width);y=r.Y+rng.Next(r.Height);
            }
            else
            {
                x=center+rng.Next(-300,301);
                y=anchorY+rng.Next(-35,36);
            }
            if(Math.Abs(x-anchorX)<48&&Math.Abs(y-anchorY)<36)continue;
            Add(x,y,i<target*10?88:i<target*16?62:43);
        }
        // Narrow platforms (notably the Prey wings) can miss the last few
        // slots by chance. Search the remaining floor, keeping doorways free.
        if(raid&&places.Count<target)
            foreach(var zone in walks)
            {
                for(int x=zone.X+3;x<zone.X+zone.Width&&places.Count<target;x+=7)
                for(int y=zone.Y+3;y<zone.Y+zone.Height&&places.Count<target;y+=16)
                    Add(x,y,38);
                if(places.Count>=target)break;
            }
        if(places.Count==0)return [];
        int[] careers=Enumerable.Range(1,LocalCompanionRoster.Count).ToArray();
        rng.Shuffle(careers);
        var order=new List<int>();
        if(page>0)order.AddRange(Pages[page-1]);
        else if(raid)order.AddRange([6,1,3,22,7,4,21,9,10]);
        else if(gate)
        {
            var supports=Supports.ToArray();
            rng.Shuffle(supports);
            var damage=careers.Where(id=>LocalCompanionRoster.Profile(id).Role!=3).ToArray();
            for(int i=0;i<Math.Clamp(doors.Length,1,3);i++)
                order.AddRange([supports[i],damage[2*i],damage[2*i+1]]);
        }
        else order.Add(Supports[rng.Next(Supports.Length)]);
        foreach(int id in careers)
            if(order.Count<places.Count&&!order.Contains(id))order.Add(id);
        return places.Select((p,i)=>new Spot(order[i],(ushort)p.X,(ushort)p.Y)).ToArray();
    }

    private static bool Inside(LocalTownRect r,int x,int y)=>x>=r.X&&x<r.X+r.Width&&y>=r.Y&&y<r.Y+r.Height;
}
