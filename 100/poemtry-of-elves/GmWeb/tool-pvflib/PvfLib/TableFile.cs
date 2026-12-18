using System;

using System.Collections.Generic;

using System.Runtime.CompilerServices;



namespace PvfLib;



public class TableFile

{

	public long[] Values

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public string Content

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public long this[int index] => Values[index];



	public int Count => Values.Length;



	public static TableFile Parse(string content)

	{

		TableFile tableFile = new TableFile

		{

			Content = (content ?? "")

		};

		if (string.IsNullOrWhiteSpace(content))

		{

			tableFile.Values = Array.Empty<long>();

			return tableFile;

		}

		string[] array = content.Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

		List<long> list = new List<long>(array.Length);

		string[] array2 = array;

		for (int i = 0; i < array2.Length; i++)

		{

			if (long.TryParse(array2[i].Trim(), out var result))

			{

				list.Add(result);

			}

		}

		tableFile.Values = list.ToArray();

		return tableFile;

	}

}

