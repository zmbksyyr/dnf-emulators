namespace DNF115CN.Pvf;

public readonly record struct PvfHeader(int FileCount, int BodySize, int GroupCount, int HashSize, int NameSize)
{
	public bool HasNonNegativeSizes
	{
		get
		{
			if (FileCount >= 0 && BodySize >= 0 && GroupCount >= 0 && HashSize >= 0)
			{
				return NameSize >= 0;
			}
			return false;
		}
	}

	public const int FileCountOffset = 24;

	public const int BodySizeOffset = 32;

	public const int GroupCountOffset = 36;

	public const int HashSizeOffset = 40;

	public const int NameSizeOffset = 44;
}
