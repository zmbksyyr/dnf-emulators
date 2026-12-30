namespace DNF115CN.Pvf;

public sealed record PvfSectionKeys(PvfCipher.Scheme Scheme, string Header, string GroupTable, string AnsiPool, string UnicodePool, string BodyChunk, uint AnsiPoolSizeMask, uint UnicodePoolSizeMask);
