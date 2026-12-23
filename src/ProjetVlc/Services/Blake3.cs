using System.Buffers.Binary;

namespace ProjetVlc.Services;

// Minimal one-shot BLAKE3 (256-bit output) used for the Song.hash field of the
// PDF protocol. Pure C# so the app does not need an extra native dependency.
public static class Blake3
{
    private const int ChunkLen = 1024;
    private const int BlockLen = 64;
    private const int OutLen = 32;

    private const uint ChunkStart = 1 << 0;
    private const uint ChunkEnd = 1 << 1;
    private const uint Parent = 1 << 2;
    private const uint Root = 1 << 3;

    private static readonly uint[] Iv =
    [
        0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A,
        0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19,
    ];

    private static readonly int[] MsgPermutation =
        [2, 6, 3, 10, 7, 0, 4, 13, 1, 11, 12, 5, 9, 14, 15, 8];

    public static byte[] HashData(ReadOnlySpan<byte> data)
    {
        if (data.Length <= ChunkLen)
        {
            return ChunkRootOutput(data, 0);
        }

        var chunkCount = (data.Length + ChunkLen - 1) / ChunkLen;
        var chunkCvs = new byte[chunkCount][];
        for (var i = 0; i < chunkCount; i++)
        {
            var start = i * ChunkLen;
            var length = Math.Min(ChunkLen, data.Length - start);
            chunkCvs[i] = ChunkCv(data.Slice(start, length), (ulong)i);
        }

        return RootOutput(chunkCvs);
    }

    public static string HashHex(ReadOnlySpan<byte> data) =>
        Convert.ToHexString(HashData(data)).ToLowerInvariant();

    private static uint[] ChunkWords(ReadOnlySpan<byte> block)
    {
        var words = new uint[16];
        Span<byte> padded = stackalloc byte[BlockLen];
        block.CopyTo(padded);
        for (var i = 0; i < 16; i++)
            words[i] = BinaryPrimitives.ReadUInt32LittleEndian(padded.Slice(i * 4, 4));
        return words;
    }

    private static uint[] Compress(uint[] cv, uint[] blockWords, ulong counter, uint blockLength, uint flags)
    {
        var state = new uint[16];
        cv.AsSpan(0, 8).CopyTo(state);
        state[8] = Iv[0];
        state[9] = Iv[1];
        state[10] = Iv[2];
        state[11] = Iv[3];
        state[12] = (uint)counter;
        state[13] = (uint)(counter >> 32);
        state[14] = blockLength;
        state[15] = flags;

        var m = (uint[])blockWords.Clone();
        for (var round = 0; round < 7; round++)
        {
            G(state, 0, 4, 8, 12, m[0], m[1]);
            G(state, 1, 5, 9, 13, m[2], m[3]);
            G(state, 2, 6, 10, 14, m[4], m[5]);
            G(state, 3, 7, 11, 15, m[6], m[7]);
            G(state, 0, 5, 10, 15, m[8], m[9]);
            G(state, 1, 6, 11, 12, m[10], m[11]);
            G(state, 2, 7, 8, 13, m[12], m[13]);
            G(state, 3, 4, 9, 14, m[14], m[15]);

            if (round < 6)
            {
                var permuted = new uint[16];
                for (var i = 0; i < 16; i++)
                    permuted[i] = m[MsgPermutation[i]];
                m = permuted;
            }
        }

        for (var i = 0; i < 8; i++)
        {
            state[i] ^= state[i + 8];
            state[i + 8] ^= cv[i];
        }

        return state;
    }

    private static void G(uint[] s, int a, int b, int c, int d, uint mx, uint my)
    {
        s[a] = s[a] + s[b] + mx;
        s[d] = RotateRight(s[d] ^ s[a], 16);
        s[c] = s[c] + s[d];
        s[b] = RotateRight(s[b] ^ s[c], 12);
        s[a] = s[a] + s[b] + my;
        s[d] = RotateRight(s[d] ^ s[a], 8);
        s[c] = s[c] + s[d];
        s[b] = RotateRight(s[b] ^ s[c], 7);
    }

    private static uint RotateRight(uint value, int count) => (value >> count) | (value << (32 - count));

    private static byte[] ToBytes(uint[] words, int count)
    {
        var result = new byte[count * 4];
        for (var i = 0; i < count; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(i * 4, 4), words[i]);
        return result;
    }

    private static byte[] ChunkCv(ReadOnlySpan<byte> chunk, ulong chunkCounter)
    {
        var cv = (uint[])Iv.Clone();
        var blockCount = Math.Max(1, (chunk.Length + BlockLen - 1) / BlockLen);
        for (var i = 0; i < blockCount; i++)
        {
            var start = i * BlockLen;
            var remaining = chunk.Length - start;
            var length = i == blockCount - 1 ? Math.Max(0, Math.Min(BlockLen, remaining)) : BlockLen;
            var block = i == blockCount - 1 ? chunk.Slice(start, length) : chunk.Slice(start, BlockLen);
            var flags = (i == 0 ? ChunkStart : 0u) | (i == blockCount - 1 ? ChunkEnd : 0u);
            var output = Compress(cv, ChunkWords(block), chunkCounter, (uint)length, flags);
            cv = output[..8];
        }

        return ToBytes(cv, 8);
    }

    private static byte[] ChunkRootOutput(ReadOnlySpan<byte> chunk, ulong chunkCounter)
    {
        var cv = (uint[])Iv.Clone();
        var blockCount = Math.Max(1, (chunk.Length + BlockLen - 1) / BlockLen);
        uint[]? lastOutput = null;
        for (var i = 0; i < blockCount; i++)
        {
            var start = i * BlockLen;
            var remaining = chunk.Length - start;
            var length = i == blockCount - 1 ? Math.Max(0, Math.Min(BlockLen, remaining)) : BlockLen;
            var block = i == blockCount - 1 ? chunk.Slice(start, length) : chunk.Slice(start, BlockLen);
            var flags = (i == 0 ? ChunkStart : 0u) | (i == blockCount - 1 ? ChunkEnd : 0u);
            if (i == blockCount - 1) flags |= Root;
            lastOutput = Compress(cv, ChunkWords(block), chunkCounter, (uint)length, flags);
            cv = lastOutput[..8];
        }

        return ToBytes(lastOutput!, 8);
    }

    private static uint[] WordsFromCv(byte[] cv)
    {
        var words = new uint[8];
        for (var i = 0; i < 8; i++)
            words[i] = BinaryPrimitives.ReadUInt32LittleEndian(cv.AsSpan(i * 4, 4));
        return words;
    }

    private static byte[] ParentCv(byte[] left, byte[] right)
    {
        var block = new uint[16];
        WordsFromCv(left).CopyTo(block, 0);
        WordsFromCv(right).CopyTo(block, 8);
        var output = Compress((uint[])Iv.Clone(), block, 0, BlockLen, Parent);
        return ToBytes(output[..8], 8);
    }

    private static byte[] ParentRootOutput(byte[] left, byte[] right)
    {
        var block = new uint[16];
        WordsFromCv(left).CopyTo(block, 0);
        WordsFromCv(right).CopyTo(block, 8);
        var output = Compress((uint[])Iv.Clone(), block, 0, BlockLen, Parent | Root);
        return ToBytes(output[..8], 8);
    }

    private static int LargestPowerOfTwoLeq(int n)
    {
        var power = 1;
        while (power * 2 <= n) power *= 2;
        return power;
    }

    private static byte[] SubtreeCv(byte[][] nodes, int start, int count)
    {
        if (count == 1) return nodes[start];
        var leftCount = LargestPowerOfTwoLeq(count - 1);
        var left = SubtreeCv(nodes, start, leftCount);
        var right = SubtreeCv(nodes, start + leftCount, count - leftCount);
        return ParentCv(left, right);
    }

    private static byte[] RootOutput(byte[][] nodes)
    {
        var leftCount = LargestPowerOfTwoLeq(nodes.Length - 1);
        var left = SubtreeCv(nodes, 0, leftCount);
        var right = SubtreeCv(nodes, leftCount, nodes.Length - leftCount);
        return ParentRootOutput(left, right);
    }
}
