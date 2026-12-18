namespace PvfLib;

public class AniFrame
{
	public string Name { get; set; }

	public string ImagePath { get; set; }

	public int ImageIndex { get; set; } = -1;

	public int[] ImagePos { get; set; }

	public int Delay { get; set; } = -1;

	public int[] Rgba { get; set; }

	public int Interpolation { get; set; } = -1;

	public string GraphicEffect { get; set; }
}
