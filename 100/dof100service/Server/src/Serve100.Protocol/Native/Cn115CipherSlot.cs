namespace Serve100.Protocol.Native;

/// <summary>原生 codec 算法槽位：算法编号、名称、密钥在 material 中的偏移、密钥长度与分组长度。</summary>
public sealed record Cn115CipherSlot(int AlgoId, string Name, int MaterialOffset, int KeySize, int BlockSize);
