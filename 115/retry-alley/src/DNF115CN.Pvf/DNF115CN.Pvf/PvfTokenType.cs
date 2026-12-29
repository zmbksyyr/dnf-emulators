namespace DNF115CN.Pvf;

public enum PvfTokenType : byte
{
	Integer = 0,
	Single = 2,
	Label = 3,
	EmptyLabel = 5,
	QuotedString = 6,
	EmptyValue = 7,
	PoolReference8 = 8,
	PoolReference10 = 10
}
