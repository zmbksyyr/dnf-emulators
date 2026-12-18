using System.Collections.Generic;



namespace PvfLib;



public sealed class TitleChangeMainFile

{

	public List<TitleChangeMainEntry> Entries { get; } = new List<TitleChangeMainEntry>();



	public static TitleChangeMainFile Parse(string content)

	{

		TitleChangeMainFile titleChangeMainFile = new TitleChangeMainFile();

		if (string.IsNullOrWhiteSpace(content))

		{

			return titleChangeMainFile;

		}

		foreach (ScriptNode child in new ScriptParser().Parse(content).GetChildren("title change item id"))

		{

			int num = PvfScriptValueReader.A(child, content);

			int num2 = PvfScriptValueReader.A(child.GetChild("success rate"), content);

			List<int> list = PvfScriptValueReader.a(child.GetChild("resource title item"), content);

			if (num <= 0 || num2 < 0 || list.Count == 0 || list.Count % 2 != 0)

			{

				continue;

			}

			TitleChangeMainEntry titleChangeMainEntry = new TitleChangeMainEntry

			{

				SourceItemId = num,

				SuccessRate = num2

			};

			bool flag = true;

			for (int i = 0; i < list.Count; i += 2)

			{

				if (list[i] <= 0 || list[i + 1] < 0)

				{

					flag = false;

					break;

				}

				titleChangeMainEntry.Targets.Add(new TitleChangeTargetEntry

				{

					ItemId = list[i],

					SuccessRate = list[i + 1]

				});

			}

			if (flag)

			{

				titleChangeMainFile.Entries.Add(titleChangeMainEntry);

			}

		}

		return titleChangeMainFile;

	}

}

