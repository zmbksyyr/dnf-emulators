using System;

using System.Collections.Generic;

using System.Linq;

using System.Runtime.CompilerServices;



namespace PvfLib;



public sealed class ItemShopFile : PvfModelBase

{

	public int NpcId

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public List<ItemShopTab> Tabs { get; }



	public static ItemShopFile Parse(string content)

	{

		content = content ?? string.Empty;

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		ItemShopFile itemShopFile = new ItemShopFile

		{

			Content = content,

			Root = scriptNode,

			NpcId = PvfModelBase.ParseInt(scriptNode.GetChild("NPC")?.GetFirstDataContent(content))

		};

		ScriptNode child = scriptNode.GetChild("sell info");

		if (child == null)

		{

			return itemShopFile;

		}

		foreach (ScriptNode child2 in child.GetChildren("tab"))

		{

			itemShopFile.Tabs.Add(A(child2, content));

		}

		return itemShopFile;

	}



	public ItemShopTab GetTab(string name)

	{

		return Tabs.FirstOrDefault((ItemShopTab P_0) => string.Equals(P_0.Name, name, StringComparison.OrdinalIgnoreCase));

	}



	public List<List<int>> GetItemLists()

	{

		return Tabs.Select((ItemShopTab P_0) => new List<int>(P_0.ItemIds)).ToList();

	}



	public List<int> GetItemIds(bool distinct = false)

	{

		IEnumerable<int> source = Tabs.SelectMany((ItemShopTab P_0) => P_0.ItemIds);

		if (!distinct)

		{

			return source.ToList();

		}

		return source.Distinct().ToList();

	}



	private static ItemShopTab A(ScriptNode P_0, string P_1)

	{

		ItemShopTab itemShopTab = new ItemShopTab

		{

			Name = PvfModelBase.StripBacktick(P_0.GetFirstDataContent(P_1)).Trim()

		};

		ScriptNode child = P_0.GetChild("item list");

		if (child != null)

		{

			foreach (int item in A(a(child, P_1)))

			{

				itemShopTab.ItemIds.Add(item);

			}

		}

		return itemShopTab;

	}



	private static string a(ScriptNode P_0, string P_1)

	{

		if (P_0 == null || P_0.DataItems.Count == 0)

		{

			return string.Empty;

		}

		return string.Join(" ", from scriptDataItem in P_0.DataItems

			select scriptDataItem.GetContent(P_1).Trim() into text

			where text.Length > 0

			select text);

	}



	private static IEnumerable<int> A(string P_0)

	{

		if (string.IsNullOrWhiteSpace(P_0))

		{

			yield break;

		}

		string[] parts = P_0.Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

		for (int i = 0; i < parts.Length; i++)

		{

			if (int.TryParse(parts[i], out var result))

			{

				yield return result;

			}

		}

	}



	public ItemShopFile()

	{

		NpcId = -1;

		Tabs = new List<ItemShopTab>();

	}

}

