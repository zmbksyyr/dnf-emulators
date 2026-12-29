using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfEquipmentPointCatalog
{
	public sealed record Point(int Set, uint Value);

	public sealed record Total(uint Equipment, uint Oath);

	public const string OathPath = "etc/115lvability2/oathpointinfo.cos";

	private readonly Dictionary<(uint Item, byte Level), Point> oath = new Dictionary<(uint, byte), Point>();

	private readonly HashSet<uint> oathItems = new HashSet<uint>();

	private readonly PvfEquipment115 equipment;

	public int OathRowCount => oath.Count;

	public PvfEquipmentPointCatalog(PvfContentSource source, PvfEquipment115 equipment)
	{
		this.equipment = equipment;
		JsonElement property = PvfDocuments.Sections(new PvfDocuments(source).Tokens("etc/115lvability2/oathpointinfo.cos")).GetProperty("[table]");
		if (property.GetArrayLength() != 1 || property[0].GetArrayLength() % 4 != 0)
		{
			throw new InvalidDataException("Invalid current oath point table");
		}
		JsonElement jsonElement = property[0];
		for (int i = 0; i < jsonElement.GetArrayLength(); i += 4)
		{
			uint uInt = jsonElement[i].GetUInt32();
			uint uInt2 = jsonElement[i + 3].GetUInt32();
			byte item = checked((byte)jsonElement[i + 1].GetInt32());
			int @int = jsonElement[i + 2].GetInt32();
			bool flag = uInt == 0 || uInt2 == 0;
			if (!flag)
			{
				bool flag2 = ((@int < -1 || @int == 0) ? true : false);
				flag = flag2;
			}
			if (flag || !oath.TryAdd((uInt, item), new Point(@int, uInt2)))
			{
				throw new InvalidDataException("Invalid or ambiguous oath point row");
			}
			oathItems.Add(uInt);
		}
		if (oath.Count == 0)
		{
			throw new InvalidDataException("Empty current oath point table");
		}
	}

	public Point? Oath(uint item, byte level)
	{
		return oath.GetValueOrDefault((item, level));
	}

    // Slot 49 selects the only active set. The generic Calculate() best-set projection
    // is not an admission score: a different, unequipped oath may have more points.
    public uint EquippedOath(IReadOnlyList<InventoryItemRecord> equipped)
    {
        Point active=null;var occupied=new HashSet<short>();var values=new List<Point>();
        foreach(var item in equipped)
        {
            short slot=item.Address.Slot;
            if(item.Address.Space!=3 || slot is <38 or >49)continue;
            if(!occupied.Add(slot))throw new InvalidDataException("Duplicate oath equipment slot");
            if(!oathItems.Contains(item.Item))continue;
            Point value=Oath(item.Item,EquipmentAwakeningCn115.Level(item.State));
            if(value==null)continue; // Unknown saved level cannot earn points.
            if(slot==49)active=value;else values.Add(value);
        }
        if(active==null || active.Set<=0)return 0;
        uint total=active.Value;
        foreach(var p in values)if(p.Set==-1 || p.Set==active.Set)total=checked(total+p.Value);
        return total;
    }

	public Total Calculate(IReadOnlyList<InventoryItemRecord> items)
	{
		Dictionary<int, uint> totals = new Dictionary<int, uint>();
		Dictionary<int, uint> totals2 = new Dictionary<int, uint>();
		foreach (InventoryItemRecord item in items.Where((InventoryItemRecord i) => i.Address.Space == 3))
		{
			byte b = EquipmentAwakeningCn115.Level(item.State);
			PvfEquipment115.SetPoint[] array = equipment.Points(item.Item, b);
			foreach (PvfEquipment115.SetPoint setPoint in array)
			{
				Add(totals, setPoint.Set, checked((uint)setPoint.Points));
			}
			short slot = item.Address.Slot;
			if (slot >= 38 && slot <= 49 && oathItems.Contains(item.Item))
			{
				Point point = Oath(item.Item, b) ?? throw new InvalidDataException("No current oath points for the saved awakening level");
				Add(totals2, point.Set, point.Value);
			}
		}
		return new Total(Best(totals, 0), Best(totals2, -1));
		static void Add(Dictionary<int, uint> dictionary, int set, uint value)
		{
			dictionary[set] = checked(dictionary.GetValueOrDefault(set) + value);
		}
		static uint Best(Dictionary<int, uint> dictionary, int common)
		{
			return checked(dictionary.GetValueOrDefault(common) + (from p in dictionary
				where p.Key != common
				select p.Value).DefaultIfEmpty(0u).Max());
		}
	}
}
