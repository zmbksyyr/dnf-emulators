using System;

using System.Collections.Generic;

using System.Text;

using System.Text.RegularExpressions;



namespace PvfLib;



public class LstFile

{

	private static readonly Regex Pattern = new Regex("(\\d+)\\s+`([^`]+)`", RegexOptions.Compiled);



	private Dictionary<int, LstEntry> _idIndex;



	public List<LstEntry> Entries { get; } = new List<LstEntry>();



	public static LstFile Parse(string content)

	{

		LstFile lstFile = new LstFile();

		if (string.IsNullOrEmpty(content))

		{

			return lstFile;

		}

		MatchCollection matchCollection = Pattern.Matches(content);

		for (int i = 0; i < matchCollection.Count; i++)

		{

			Match match = matchCollection[i];

			lstFile.Entries.Add(new LstEntry

			{

				Id = int.Parse(match.Groups[1].Value),

				FilePath = A(match.Groups[2].Value)

			});

		}

		return lstFile;

	}



	private static string A(string P_0)

	{

		if (string.IsNullOrEmpty(P_0))

		{

			return string.Empty;

		}

		StringBuilder stringBuilder = new StringBuilder(P_0.Length);

		for (int i = 0; i < P_0.Length; i++)

		{

			switch (P_0[i])

			{

			case '\\':

				stringBuilder.Append('/');

				break;

			case '\r':

				stringBuilder.Append("/r");

				break;

			case '\n':

				stringBuilder.Append("/n");

				break;

			case '\t':

				stringBuilder.Append("/t");

				break;

			default:

				stringBuilder.Append(P_0[i]);

				break;

			}

		}

		return stringBuilder.ToString();

	}



	private Dictionary<int, LstEntry> A()

	{

		if (_idIndex == null)

		{

			_idIndex = new Dictionary<int, LstEntry>(Entries.Count);

			for (int i = 0; i < Entries.Count; i++)

			{

				LstEntry lstEntry = Entries[i];

				if (!_idIndex.ContainsKey(lstEntry.Id))

				{

					_idIndex[lstEntry.Id] = lstEntry;

				}

			}

		}

		return _idIndex;

	}



	public LstEntry GetById(int id)

	{

		if (!A().TryGetValue(id, out var value))

		{

			return null;

		}

		return value;

	}



	public LstEntry GetByPath(string path)

	{

		for (int i = 0; i < Entries.Count; i++)

		{

			if (string.Equals(Entries[i].FilePath, path, StringComparison.OrdinalIgnoreCase))

			{

				return Entries[i];

			}

		}

		return null;

	}



	public string ToContent()

	{

		StringBuilder stringBuilder = new StringBuilder();

		for (int i = 0; i < Entries.Count; i++)

		{

			if (i > 0)

			{

				stringBuilder.Append(' ');

			}

			stringBuilder.Append(Entries[i].Id);

			stringBuilder.Append(" `");

			stringBuilder.Append(Entries[i].FilePath);

			stringBuilder.Append('`');

		}

		return stringBuilder.ToString();

	}

}

