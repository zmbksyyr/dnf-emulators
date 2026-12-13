using System;

using System.Runtime.CompilerServices;



namespace PvfLib;



public sealed class ItemShopListEntry

{

	public int ShopId { get; set; }



	public string FilePath { get; set; }



	public string ArchivePath

	{

		get

		{

			if (string.IsNullOrEmpty(FilePath))

			{

				return string.Empty;

			}

			if (!FilePath.StartsWith("itemshop/", StringComparison.OrdinalIgnoreCase))

			{

				return "itemshop/" + FilePath;

			}

			return FilePath;

		}

	}



	public override string ToString()

	{

		DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(3, 2);

		defaultInterpolatedStringHandler.AppendFormatted(ShopId);

		defaultInterpolatedStringHandler.AppendLiteral(" `");

		defaultInterpolatedStringHandler.AppendFormatted(FilePath);

		defaultInterpolatedStringHandler.AppendLiteral("`");

		return defaultInterpolatedStringHandler.ToStringAndClear();

	}

}

