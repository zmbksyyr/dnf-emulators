using System.Collections.Generic;



namespace PvfLib;



public sealed class TitleChangeSubFile

{

	public List<TitleChangeSubEntry> Entries { get; } = new List<TitleChangeSubEntry>();



	public static TitleChangeSubFile Parse(string content)

	{

		TitleChangeSubFile titleChangeSubFile = new TitleChangeSubFile();

		if (string.IsNullOrWhiteSpace(content))

		{

			return titleChangeSubFile;

		}

		foreach (ScriptNode child in new ScriptParser().Parse(content).GetChildren("resource title item id"))

		{

			int num = PvfScriptValueReader.A(child, content);

			if (num > 0)

			{

				TitleChangeSubEntry titleChangeSubEntry = new TitleChangeSubEntry

				{

					TargetItemId = num

				};

				if (A(child.GetChild("success title item"), content, titleChangeSubEntry.SuccessItems) && A(child.GetChild("fail title item"), content, titleChangeSubEntry.FailureItems))

				{

					titleChangeSubFile.Entries.Add(titleChangeSubEntry);

				}

			}

		}

		return titleChangeSubFile;

	}



	private static bool A(ScriptNode P_0, string P_1, ICollection<TitleChangeWeightedItem> P_2)

	{

		List<int> list = PvfScriptValueReader.a(P_0, P_1);

		if (list.Count % 2 != 0)

		{

			return false;

		}

		for (int i = 0; i < list.Count; i += 2)

		{

			if (list[i] <= 0 || list[i + 1] <= 0)

			{

				return false;

			}

			P_2.Add(new TitleChangeWeightedItem

			{

				ItemId = list[i],

				Weight = list[i + 1]

			});

		}

		return true;

	}

}

