namespace DNF115CN.Pvf;

public sealed record Pvf115KeyMaterial(byte[] MetadataKey, byte[] PageKeys, int PagesDecrypted)
{
	public int PageKeyCount => PageKeys.Length / 32;
}
