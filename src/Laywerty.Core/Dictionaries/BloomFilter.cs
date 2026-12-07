using System.Text;

namespace Laywerty.Core.Dictionaries;

public sealed class BloomFilter
{
    private readonly ulong[] bits;

    internal int BitCount { get; }
    internal int HashCount { get; }
    internal Span<ulong> Bits => bits;

    public BloomFilter(int expectedCount, double falsePositiveRate = 0.01)
    {
        if (!(falsePositiveRate > 0 && falsePositiveRate < 1))
        {
            throw new ArgumentOutOfRangeException(nameof(falsePositiveRate));
        }

        int count = Math.Max(1, expectedCount);
        double log2 = Math.Log(2);
        double requiredBits = Math.Ceiling(-count * Math.Log(falsePositiveRate) / (log2 * log2));
        if (requiredBits > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedCount), "The requested Bloom filter is too large.");
        }

        BitCount = Math.Max(64, (int)requiredBits);
        HashCount = Math.Max(1, (int)Math.Ceiling((double)BitCount / count * log2));
        bits = new ulong[(BitCount + 63L) / 64];
    }

    public void Add(string value)
    {
        var (hash, step) = Hash(value);
        for (int i = 0; i < HashCount; i++)
        {
            int position = (int)(hash % (ulong)BitCount);
            bits[position / 64] |= 1UL << (position % 64);
            hash = unchecked(hash + step);
        }
    }

    public bool MayContain(string value)
    {
        var (hash, step) = Hash(value);
        for (int i = 0; i < HashCount; i++)
        {
            int position = (int)(hash % (ulong)BitCount);
            if ((bits[position / 64] & (1UL << (position % 64))) == 0)
            {
                return false;
            }
            hash = unchecked(hash + step);
        }

        return true;
    }

    // Двойное хеширование FNV-1a из оригинального проекта по байтам UTF-8 с 64-битным переполнением.
    private static (ulong First, ulong Second) Hash(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        int byteCount = Encoding.UTF8.GetByteCount(value);
        Span<byte> bytes = byteCount <= 256 ? stackalloc byte[byteCount] : new byte[byteCount];
        Encoding.UTF8.GetBytes(value, bytes);

        const ulong offsetBasis = 14695981039346656037;
        ulong first = offsetBasis;
        ulong second = offsetBasis;
        foreach (byte valueByte in bytes)
        {
            first = unchecked((first ^ valueByte) * 1099511628211);
            second = unchecked((second ^ valueByte) * 6364136223846793005);
        }

        return (first, second);
    }
}
