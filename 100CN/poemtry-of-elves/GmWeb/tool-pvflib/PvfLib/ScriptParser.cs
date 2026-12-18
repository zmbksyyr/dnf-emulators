using System.Collections.Generic;



namespace PvfLib;



public class ScriptParser

{

	private string _text;



	private List<string> _lines;



	private int[] _lineOffsets;



	public string Format(string content, bool excludeRoot = true)

	{

		return Parse(content).FormatTree(content, 0, excludeRoot);

	}



	public ScriptNode Parse(string content)

	{

		_text = content;

		_lines = A(content);

		A();

		ScriptNode scriptNode = new ScriptNode

		{

			Tag = "ROOT",

			StartIndex = 0,

			EndIndex = content.Length,

			HasEndTag = false

		};

		A(scriptNode, 0, _lines.Count);

		return scriptNode;

	}



	private void A(ScriptNode P_0, int P_1, int P_2)

	{

		int num = P_1;

		while (num < P_2)

		{

			string text = _lines[num].Trim();

			if (string.IsNullOrWhiteSpace(text) || text[0] == '#')

			{

				num++;

			}

			else if (text[0] == '[' && text[text.Length - 1] == ']')

			{

				string text2 = text.Substring(1, text.Length - 2);

				if (text2[0] == '/')

				{

					num++;

					continue;

				}

				ScriptNode scriptNode = A(text2, num, P_2);

				if (scriptNode != null)

				{

					P_0.Children.Add(scriptNode);

					num = scriptNode.EndLineIndex + 1;

				}

				else

				{

					num++;

				}

			}

			else

			{

				P_0.DataItems.Add(A(num));

				num++;

			}

		}

	}



	private ScriptNode A(string P_0, int P_1, int P_2)

	{

		int num = a(P_0, P_1 + 1, P_2);

		ScriptNode scriptNode = new ScriptNode

		{

			Tag = P_0,

			StartIndex = a(P_1),

			StartLineIndex = P_1

		};

		if (num >= 0)

		{

			scriptNode.HasEndTag = true;

			scriptNode.EndLineIndex = num;

			scriptNode.EndIndex = B(num);

			a(scriptNode, P_1 + 1, num - 1);

		}

		else

		{

			scriptNode.HasEndTag = false;

			scriptNode.EndLineIndex = A(P_1 + 1, P_2);

			scriptNode.EndIndex = B(scriptNode.EndLineIndex);

			B(scriptNode, P_1 + 1, scriptNode.EndLineIndex);

		}

		return scriptNode;

	}



	private void a(ScriptNode P_0, int P_1, int P_2)

	{

		int num = P_1;

		while (num <= P_2)

		{

			string text = _lines[num].Trim();

			if (string.IsNullOrWhiteSpace(text) || text[0] == '#')

			{

				num++;

			}

			else if (text[0] == '[' && text[text.Length - 1] == ']')

			{

				string text2 = text.Substring(1, text.Length - 2);

				if (text2[0] == '/')

				{

					num++;

					continue;

				}

				ScriptNode scriptNode = A(text2, num, P_2 + 1);

				if (scriptNode != null)

				{

					P_0.Children.Add(scriptNode);

					num = scriptNode.EndLineIndex + 1;

				}

				else

				{

					num++;

				}

			}

			else

			{

				P_0.DataItems.Add(A(num));

				num++;

			}

		}

	}



	private void B(ScriptNode P_0, int P_1, int P_2)

	{

		for (int i = P_1; i <= P_2; i++)

		{

			string text = _lines[i].Trim();

			if (!string.IsNullOrWhiteSpace(text) && text[0] != '#')

			{

				P_0.DataItems.Add(A(i));

			}

		}

	}



	private int a(string P_0, int P_1, int P_2)

	{

		int num = 0;

		string text = "/" + P_0;

		for (int i = P_1; i < P_2; i++)

		{

			string text2 = _lines[i].Trim();

			if (string.IsNullOrWhiteSpace(text2) || text2[0] == '#' || text2[0] != '[' || text2[text2.Length - 1] != ']')

			{

				continue;

			}

			string text3 = text2.Substring(1, text2.Length - 2);

			if (text3 == P_0)

			{

				num++;

			}

			else if (text3 == text)

			{

				if (num == 0)

				{

					return i;

				}

				num--;

			}

		}

		return -1;

	}



	private int A(int P_0, int P_1)

	{

		for (int i = P_0; i < P_1; i++)

		{

			string text = _lines[i].Trim();

			if (!string.IsNullOrWhiteSpace(text) && text[0] != '#' && text[0] == '[' && text[text.Length - 1] == ']')

			{

				return i - 1;

			}

		}

		return P_1 - 1;

	}



	private ScriptDataItem A(int P_0)

	{

		return new ScriptDataItem

		{

			StartIndex = a(P_0),

			EndIndex = B(P_0),

			LineIndex = P_0

		};

	}



	private void A()

	{

		_lineOffsets = new int[_lines.Count + 1];

		int num = 0;

		for (int i = 0; i < _lines.Count; i++)

		{

			_lineOffsets[i] = num;

			num += _lines[i].Length;

		}

		_lineOffsets[_lines.Count] = num;

	}



	private int a(int P_0)

	{

		if (P_0 < 0 || P_0 >= _lineOffsets.Length)

		{

			return 0;

		}

		return _lineOffsets[P_0];

	}



	private int B(int P_0)

	{

		if (P_0 < 0 || P_0 + 1 >= _lineOffsets.Length)

		{

			return _text.Length;

		}

		return _lineOffsets[P_0 + 1];

	}



	private static List<string> A(string P_0)

	{

		List<string> list = new List<string>();

		int num = 0;

		for (int i = 0; i < P_0.Length; i++)

		{

			if (P_0[i] == '\n')

			{

				list.Add(P_0.Substring(num, i - num + 1));

				num = i + 1;

			}

		}

		if (num < P_0.Length)

		{

			list.Add(P_0.Substring(num));

		}

		return list;

	}

}

