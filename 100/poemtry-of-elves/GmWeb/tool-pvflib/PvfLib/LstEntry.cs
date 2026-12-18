using System.Runtime.CompilerServices;



namespace PvfLib;



public class LstEntry

{

	public int Id { get; set; }



	public string FilePath { get; set; }



	public override string ToString()

	{

		DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(3, 2);

		defaultInterpolatedStringHandler.AppendFormatted(Id);

		defaultInterpolatedStringHandler.AppendLiteral(" `");

		defaultInterpolatedStringHandler.AppendFormatted(FilePath);

		defaultInterpolatedStringHandler.AppendLiteral("`");

		return defaultInterpolatedStringHandler.ToStringAndClear();

	}

}

