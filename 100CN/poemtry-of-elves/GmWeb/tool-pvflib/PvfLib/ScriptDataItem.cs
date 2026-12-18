namespace PvfLib;

public class ScriptDataItem
{
	public int StartIndex { get; set; }

	public int EndIndex { get; set; }

	public int LineIndex { get; set; }

	public string GetContent(string fullText)
	{
		if (StartIndex < 0 || EndIndex <= StartIndex || EndIndex > fullText.Length)
		{
			return string.Empty;
		}
		return fullText.Substring(StartIndex, EndIndex - StartIndex);
	}
}
