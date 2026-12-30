using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using DNF115CN.Protocol.Crypto;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115CipherDispatch : IDisposable
{
	private delegate byte[] TransformBlocks(ReadOnlySpan<byte> input, bool encrypt);

	private delegate byte[] LegacyTransform(ReadOnlySpan<byte> input, bool decrypt);

	public const int AlgoCount = 14;

	private readonly byte[] material;

	private readonly TransformBlocks?[] ciphers = new TransformBlocks[14];

	private readonly object gate = new object();

	private Aes? aes;

	private ICryptoTransform? aesEncrypt;

	private ICryptoTransform? aesDecrypt;

	private bool disposed;

	public static IReadOnlyList<Cn115CipherSlot> Slots { get; } = Array.AsReadOnly(new Cn115CipherSlot[14]
	{
		new Cn115CipherSlot(0, "XTEA-BE", 0, 16, 8),
		new Cn115CipherSlot(1, "CAST-128", 16, 16, 8),
		new Cn115CipherSlot(2, "RC6-480-DFO", 32, 60, 16),
		new Cn115CipherSlot(3, "Twofish-256", 92, 32, 16),
		new Cn115CipherSlot(4, "AES-128", 124, 16, 16),
		new Cn115CipherSlot(5, "Skipjack", 140, 10, 8),
		new Cn115CipherSlot(6, "MISTY1-DFO", 150, 16, 8),
		new Cn115CipherSlot(7, "Blowfish-DFO", 166, 56, 8),
		new Cn115CipherSlot(8, "XTEA-LE", 222, 16, 8),
		new Cn115CipherSlot(9, "DFO-Rijndael12", 238, 16, 16),
		new Cn115CipherSlot(10, "XOR-32", 254, 8, 4),
		new Cn115CipherSlot(11, "Khazad-like", 262, 16, 8),
		new Cn115CipherSlot(12, "DFO-Custom-16B", 278, 16, 16),
		new Cn115CipherSlot(13, "DFO-Custom-8B", 294, 40, 8)
	});

	public Cn115CipherDispatch(ReadOnlySpan<byte> keyMaterial)
	{
		if (keyMaterial.Length != 334)
		{
			throw new ArgumentException("Expected 334 bytes of CN115 session material", "keyMaterial");
		}
		material = keyMaterial.ToArray();
	}

	public static int SelectAlgo(ushort opcode)
	{
		return opcode % 14;
	}

	public byte[] Encrypt(ushort opcode, ReadOnlySpan<byte> plaintext)
	{
		return Transform(opcode, plaintext, encrypt: true);
	}

	public byte[] Decrypt(ushort opcode, ReadOnlySpan<byte> ciphertext)
	{
		return Transform(opcode, ciphertext, encrypt: false);
	}

	private byte[] Transform(ushort opcode, ReadOnlySpan<byte> input, bool encrypt)
	{
		lock (gate)
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			int num = SelectAlgo(opcode);
			int blockSize = Slots[num].BlockSize;
			if (!encrypt && input.Length % blockSize != 0)
			{
				throw new ArgumentException($"{Slots[num].Name} needs complete {blockSize}-byte blocks", "input");
			}
			if (input.IsEmpty)
			{
				return Array.Empty<byte>();
			}
			ref TransformBlocks reference = ref ciphers[num];
			TransformBlocks transformBlocks = reference ?? (reference = Build(num));
			if (!encrypt || input.Length % blockSize == 0)
			{
				return transformBlocks(input, encrypt);
			}
			checked
			{
				byte[] array = new byte[input.Length + blockSize - unchecked(input.Length % blockSize)];
				input.CopyTo(array);
				return transformBlocks(array, encrypt: true);
			}
		}
	}

	private TransformBlocks Build(int algo)
	{
		Cn115CipherSlot cn115CipherSlot = Slots[algo];
		Span<byte> span = material.AsSpan(cn115CipherSlot.MaterialOffset, cn115CipherSlot.KeySize);
		switch (algo)
		{
		case 0:
			return Adapt(new XteaBigEndianCipher(span).Transform);
		case 1:
			return Standard(new Cast5Engine(), new Cast5Engine(), span);
		case 2:
		{
			DfoRc6Cipher rc6 = new DfoRc6Cipher(span);
			return delegate(ReadOnlySpan<byte> input, bool encrypt)
			{
				byte[] array = new byte[input.Length];
				if (encrypt)
				{
					rc6.EncryptBlocks(input, array);
				}
				else
				{
					rc6.DecryptBlocks(input, array);
				}
				return array;
			};
		}
		case 3:
			return Standard(new TwofishEngine(), new TwofishEngine(), span);
		case 4:
			aes = Aes.Create();
			aes.Mode = CipherMode.ECB;
			aes.Padding = PaddingMode.None;
			aes.Key = span.ToArray();
			aesEncrypt = aes.CreateEncryptor();
			aesDecrypt = aes.CreateDecryptor();
			return delegate(ReadOnlySpan<byte> input, bool encrypt)
			{
				byte[] array = input.ToArray();
				return (encrypt ? aesEncrypt : aesDecrypt).TransformFinalBlock(array, 0, array.Length);
			};
		case 5:
			return Standard(new SkipjackEngine(), new SkipjackEngine(), span);
		case 6:
			return Adapt(new DfoMisty1Cipher(span).Transform);
		case 7:
			return Adapt(new DfoBlowfishCipher(span).Transform);
		case 8:
			return Adapt(new XteaLittleEndianCipher(span).Transform);
		case 9:
			return Adapt(new DfoRijndael12Cipher(span).Transform);
		case 10:
		{
			byte[] xorKey = span.ToArray();
			return (ReadOnlySpan<byte> input, bool _) => Xor32Cipher.Transform(xorKey, input);
		}
		case 11:
			return Adapt(new DfoKhazadCipher(span).Transform);
		case 12:
			return Adapt(new DfoCustom16Cipher(span).Transform);
		case 13:
			return Adapt(new DfoCustom8Cipher(span).Transform);
		default:
			throw new ArgumentOutOfRangeException("algo");
		}
	}

	private static TransformBlocks Adapt(LegacyTransform transform)
	{
		return (ReadOnlySpan<byte> input, bool encrypt) => transform(input, !encrypt);
	}

	private static TransformBlocks Standard(IBlockCipher encryptor, IBlockCipher decryptor, ReadOnlySpan<byte> key)
	{
		KeyParameter parameters = new KeyParameter(key.ToArray());
		encryptor.Init(forEncryption: true, parameters);
		decryptor.Init(forEncryption: false, parameters);
		return delegate(ReadOnlySpan<byte> input, bool encrypt)
		{
			byte[] array = new byte[input.Length];
			IBlockCipher blockCipher = (encrypt ? encryptor : decryptor);
			for (int i = 0; i < input.Length; i += blockCipher.GetBlockSize())
			{
				blockCipher.ProcessBlock(input.Slice(i, blockCipher.GetBlockSize()), array.AsSpan(i, blockCipher.GetBlockSize()));
			}
			return array;
		};
	}

	public void Dispose()
	{
		lock (gate)
		{
			if (!disposed)
			{
				disposed = true;
				aesEncrypt?.Dispose();
				aesDecrypt?.Dispose();
				aes?.Dispose();
				Array.Clear(ciphers);
				CryptographicOperations.ZeroMemory(material);
			}
		}
	}
}
