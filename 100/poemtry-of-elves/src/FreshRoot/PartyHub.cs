using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed class PartyHub
{
	private readonly object _gate = new object();

	private readonly Dictionary<uint, List<(string Account, uint CharId)>> _parties = new Dictionary<uint, List<(string, uint)>>();

	private uint _nextId = 1u;

	private readonly Dictionary<uint, int> _lootNext = new Dictionary<uint, int>();

	private readonly Dictionary<uint, int> _capacities = new Dictionary<uint, int>();

	// Party capacity (op9 [13]/[54]): set at creation from the create request
	// (special party body[tail], ordinary party body[2]==4). Default 4 when
	// unset (ordinary parties; parties created before this fix).
	public void SetCapacity(uint partyId, int capacity)
	{
		lock (_gate)
		{
			if (_parties.ContainsKey(partyId))
				_capacities[partyId] = Math.Clamp(capacity, 1, 4);
		}
	}

	public int Capacity(uint partyId)
	{
		lock (_gate)
		{
			return _capacities.TryGetValue(partyId, out var c) ? c : 4;
		}
	}

	public (uint PartyId, List<(string, uint)> Members) Join(uint partyId, string account, uint charId)
	{
		lock (_gate)
		{
			if (partyId == 0 || !_parties.ContainsKey(partyId))
			{
				partyId = _nextId++;
				_parties[partyId] = new List<(string, uint)>();
				_lootNext[partyId] = 0;
			}
			List<(string, uint)> list = _parties[partyId];
			if (!list.Any(((string Account, uint CharId) m) => m.Account == account))
			{
				list.Add((account, charId));
			}
			return (PartyId: partyId, Members: list.ToList());
		}
	}

    internal bool RestoreSeat(uint partyId, string account, uint charId, Dictionary<int,int> order, bool restoreSolo=false)
    {
        lock (_gate)
        {
            if(restoreSolo){
                if(partyId==0 || partyId>=_nextId || _parties.ContainsKey(partyId) ||
                    !order.TryGetValue((int)charId,out var original) || original!=0)return false;
                _parties.Add(partyId,[(account,charId)]);
                _lootNext[partyId]=0;
                return true;
            }
            if (!_parties.TryGetValue(partyId, out var list) || list.Count is 0 or >= 4 ||
                !order.TryGetValue((int)charId, out int position) ||
                list.Any(m => m.Account == account || m.CharId == charId || !order.ContainsKey((int)m.CharId)))
                return false;
            int next = list.FindIndex(m => order[(int)m.CharId] > position);
            list.Insert(next < 0 ? list.Count : next, (account, charId));
            return true;
        }
    }

	public List<(string, uint)> Leave(uint partyId, string account)
	{
		lock (_gate)
		{
			if (!_parties.TryGetValue(partyId, out List<(string, uint)> value))
			{
				return new List<(string, uint)>();
			}
			value.RemoveAll(((string Account, uint CharId) m) => m.Account == account);
			List<(string, uint)> list = value.ToList();
			if (list.Count == 0)
			{
				_parties.Remove(partyId);
				_lootNext.Remove(partyId);
				_capacities.Remove(partyId);
			}
			return list;
		}
	}

	public List<(string, uint)> Members(uint partyId)
	{
		lock (_gate)
		{
			List<(string, uint)> value;
			return _parties.TryGetValue(partyId, out value) ? value.ToList() : new List<(string, uint)>();
		}
	}

	public int NextLootIndex(uint partyId)
	{
		lock (_gate)
		{
			if (!_lootNext.TryGetValue(partyId, out var value))
			{
				return 0;
			}
			int val = ((!_parties.TryGetValue(partyId, out List<(string, uint)> value2)) ? 1 : value2.Count);
			_lootNext[partyId] = (value + 1) % Math.Max(1, val);
			return value % Math.Max(1, val);
		}
	}
}
