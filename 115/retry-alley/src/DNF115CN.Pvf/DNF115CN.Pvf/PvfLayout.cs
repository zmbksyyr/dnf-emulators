using System;

namespace DNF115CN.Pvf;

public static class PvfLayout
{
	public const int HeaderSize = 48;

	public const int FileItemSize = 24;

	public const int GroupItemSize = 8;

	public const uint MagicSignature = 1768975214u;

	public const uint AnsiPoolSizeMask = 2859747118u;

	public const uint UnicodePoolSizeMask = 2592272439u;

	public const uint Ansi115PoolSizeMask = 3886938090u;

	public const uint Unicode115PoolSizeMask = 3101599660u;

	public const int NameBlockPrefix = 8;

	public static readonly PvfArchiveFormat[] DetectionOrder = new PvfArchiveFormat[3]
	{
		PvfArchiveFormat.Paged115,
		PvfArchiveFormat.ProtectedNkpi,
		PvfArchiveFormat.LegacyNkpi
	};

	public static PvfSectionKeys KeysFor(PvfArchiveFormat format)
	{
		return format switch
		{
			PvfArchiveFormat.LegacyNkpi => new PvfSectionKeys(PvfCipher.Scheme.Legacy, "HeaD", "GRPI", "sTrA", "sTrW", "BodY", 2859747118u, 2592272439u), 
			PvfArchiveFormat.ProtectedNkpi => new PvfSectionKeys(PvfCipher.Scheme.Protected, "hEAd", "grpi", "StRa", "StRw", "bODy", 2859747118u, 2592272439u), 
			PvfArchiveFormat.Paged115 => new PvfSectionKeys(PvfCipher.Scheme.Protected, "iNfO", "Gidx", "stAs", "stWs", "mAIn", 3886938090u, 3101599660u), 
			_ => throw new ArgumentOutOfRangeException("format"), 
		};
	}
}
