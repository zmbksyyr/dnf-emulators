namespace Serve100.Game;

internal static partial class ElfForest
{
    internal sealed record Room(uint Map, byte X, byte Y, byte Doors, uint WarpTo, uint Monster, bool Goal)
    {
        public bool LeadsTo(Room next)
        {
            if (WarpTo != 0 && WarpTo == next.Map) return true;
            return (next.X - X, next.Y - Y) switch
            {
                ( 1, 0) => (Doors & 1) != 0 && (next.Doors & 4) != 0,
                (-1, 0) => (Doors & 4) != 0 && (next.Doors & 1) != 0,
                ( 0,-1) => (Doors & 2) != 0 && (next.Doors & 8) != 0,
                ( 0, 1) => (Doors & 8) != 0 && (next.Doors & 2) != 0,
                _ => false
            };
        }
    }

    internal sealed record Stage(int Index, uint Dungeon, int Previous, int Seconds, byte Level,
        uint FirstBox, uint RepeatBox, uint Start, uint Finish, Room[] Rooms)
    {
        internal int StartRoom => Array.FindIndex(Rooms,r => r.Map == Start);
        internal int Destination(int room,byte x,byte y)
        {
            if (room<0 || room>=Rooms.Length) return -1;
            int next=Array.FindIndex(Rooms,r=>r.X==x && r.Y==y);
            return next>=0 && Rooms[room].LeadsTo(Rooms[next]) ? next : -1;
        }

        internal bool Unlocked(uint mask) => Previous < 0 || (mask & (1u << Previous)) != 0;
        internal void ApplyInfo(byte[] info)
        {
            var end = Rooms.Single(r => r.Map == Finish && r.Goal);
            info[7] = 0;
            info[8] = end.X;
            info[9] = end.Y;
        }
    }

    private static readonly Dictionary<uint,Stage> Table = Build().ToDictionary(r=>r.Dungeon);
    internal static IEnumerable<Stage> Stages => Table.Values;
    internal static Stage? Find(uint dungeon) => Table.GetValueOrDefault(dungeon);
    internal static ushort Actor(int index) => checked((ushort)(402 + index));
}
