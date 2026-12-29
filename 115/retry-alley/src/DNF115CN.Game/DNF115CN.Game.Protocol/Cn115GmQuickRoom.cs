using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Persistence.Model;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115GmQuickRoom(SqliteAccountStore accounts, Cn115QuestAdventure adventure)
{
	private readonly Dictionary<long, GameConnectionState> connections = new Dictionary<long, GameConnectionState>();

	public void Observe(GameConnectionState c)
	{
		if (c.Disconnected.IsCancellationRequested || !c.Session.SelectedCharacterId.HasValue)
		{
			connections.Remove(c.ConnectionId);
		}
		else
		{
			connections[c.ConnectionId] = c;
		}
	}

	public void Remove(GameConnectionState c)
	{
		connections.Remove(c.ConnectionId);
	}

	public Task<GmQuickRoomResult> Move(string accountName, string direction, CancellationToken ct)
	{
		AccountRecord account = accounts.FindAccount(accountName) ?? throw new ArgumentException("账号不存在。");
		GameConnectionState[] array = connections.Values.Where(delegate(GameConnectionState c)
		{
			if (!c.Disconnected.IsCancellationRequested && c.Session.AccountId == account.AccountId && c.Session.SelectedCharacterId.HasValue)
			{
				byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
				if (cn115KeyMaterial != null)
				{
					return cn115KeyMaterial.Length == 334;
				}
				return false;
			}
			return false;
		}).ToArray();
		if (array.Length != 1)
		{
			return Task.FromResult(new GmQuickRoomResult(Success: false, "请先用当前登录器进入角色；多连接时不能确定操作对象。"));
		}
		return adventure.GmMoveRoom(array[0], direction, ct);
	}
}
