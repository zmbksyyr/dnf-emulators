using System;

using System.Collections.Generic;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



public class PvfTreeBuilder

{

	private static readonly char[] Separators = new char[2] { '/', '\\' };



	private static readonly char[] TrimChars = new char[2] { '/', '\\' };



	public PvfTreeNode BuildTree(IList<PvfFileData> files)

	{

		PvfTreeNode pvfTreeNode = new PvfTreeNode

		{

			Name = "Root",

			FullPath = "",

			IsDirectory = true

		};

		if (files == null || files.Count == 0)

		{

			return pvfTreeNode;

		}

		Dictionary<string, PvfTreeNode> dictionary = new Dictionary<string, PvfTreeNode>(8192, StringComparer.OrdinalIgnoreCase);

		Dictionary<string, PvfTreeNode> dictionary2 = new Dictionary<string, PvfTreeNode>(16384, StringComparer.OrdinalIgnoreCase);

		StringBuilder stringBuilder = new StringBuilder(256);

		foreach (PvfFileData file in files)

		{

			string text = (file.Path ?? "").Replace('\\', '/');

			string text2 = (file.Name ?? "").Replace('\\', '/');

			if (text2.Length >= 2 && text2[0] == '.' && text2[1] == '/')

			{

				text2 = text2.Substring(2);

			}

			PvfTreeNode value;

			if (text.Length == 0)

			{

				value = pvfTreeNode;

			}

			else if (!dictionary.TryGetValue(text, out value))

			{

				string[] array = text.Split(Separators, StringSplitOptions.RemoveEmptyEntries);

				PvfTreeNode pvfTreeNode2 = pvfTreeNode;

				stringBuilder.Clear();

				for (int i = 0; i < array.Length; i++)

				{

					if (stringBuilder.Length > 0)

					{

						stringBuilder.Append('/');

					}

					stringBuilder.Append(array[i]);

					string text3 = stringBuilder.ToString();

					if (!dictionary2.TryGetValue(text3, out var value2))

					{

						value2 = new PvfTreeNode

						{

							Name = array[i],

							FullPath = text3,

							IsDirectory = true

						};

						pvfTreeNode2.Children.Add(value2);

						dictionary2[text3] = value2;

					}

					pvfTreeNode2 = value2;

				}

				value = (dictionary[text] = pvfTreeNode2);

			}

			if (A(text2))

			{

				string text4 = text2.TrimEnd(TrimChars);

				string text5 = ((value == pvfTreeNode) ? text4 : (value.FullPath + "/" + text4));

				PvfTreeNode pvfTreeNode4 = new PvfTreeNode

				{

					Name = text4,

					FullPath = text5,

					IsDirectory = true,

					FileInfo = file

				};

				value.Children.Add(pvfTreeNode4);

				dictionary2[text5] = pvfTreeNode4;

			}

			else

			{

				string fullPath = ((value == pvfTreeNode) ? text2 : (value.FullPath + "/" + text2));

				value.Children.Add(new PvfTreeNode

				{

					Name = text2,

					FullPath = fullPath,

					IsDirectory = false,

					FileInfo = file

				});

			}

		}

		return pvfTreeNode;

	}



	public void SortTree(PvfTreeNode node)

	{

		if (node?.Children == null || node.Children.Count == 0)

		{

			return;

		}

		node.Children.Sort((PvfTreeNode P_0, PvfTreeNode P_1) =>

		{

			int num = P_1.IsDirectory.CompareTo(P_0.IsDirectory);

			return (num == 0) ? string.Compare(P_0.Name, P_1.Name, StringComparison.OrdinalIgnoreCase) : num;

		});

		foreach (PvfTreeNode child in node.Children)

		{

			if (child.IsDirectory)

			{

				SortTree(child);

			}

		}

	}



	[MethodImpl(MethodImplOptions.AggressiveInlining)]

	private static bool A(string P_0)

	{

		if (!string.IsNullOrEmpty(P_0))

		{

			if (P_0[P_0.Length - 1] != '/')

			{

				return P_0[P_0.Length - 1] == '\\';

			}

			return true;

		}

		return false;

	}

}

