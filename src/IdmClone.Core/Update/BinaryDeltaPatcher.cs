using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace IdmClone.Core.Update;

/// <summary>
/// Pure C# binary delta patcher using indexed anchor matching + Brotli compression.
/// Designed for patching large self-contained .NET single-file EXEs (~70 MB) with ~1-3 MB patches,
/// with strict SHA-256 verification on both source and reconstructed target files.
/// </summary>
public static class BinaryDeltaPatcher
{
    private static readonly byte[] Magic = "IDMPATCH"u8.ToArray();
    private const uint FormatVersion = 1;
    private const int AnchorSize = 32;
    private const int IndexStride = 256;
    private const int MinMatchLength = 48;
    private const byte OpCopy = 1;
    private const byte OpLiteral = 2;

    public static void CreatePatch(string sourceFilePath, string targetFilePath, string patchFilePath)
    {
        byte[] source = File.ReadAllBytes(sourceFilePath);
        byte[] target = File.ReadAllBytes(targetFilePath);

        byte[] sourceHash = SHA256.HashData(source);
        byte[] targetHash = SHA256.HashData(target);

        // Index 32-byte anchors at every IndexStride bytes in source (plus head/tail alignment).
        int estimatedEntries = Math.Max(16, source.Length / IndexStride + 1);
        var index = new Dictionary<ulong, int>(estimatedEntries);
        for (int pos = 0; pos + AnchorSize <= source.Length; pos += IndexStride)
        {
            ulong h = HashAnchor(source, pos);
            index.TryAdd(h, pos);
        }

        string? outDir = Path.GetDirectoryName(patchFilePath);
        if (!string.IsNullOrWhiteSpace(outDir))
            Directory.CreateDirectory(outDir);

        using var outFs = new FileStream(patchFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920);
        // Header: Magic (8) + Version (4) + SourceSha256 (32) + TargetSha256 (32) + TargetLength (8) = 84 bytes
        outFs.Write(Magic);
        Span<byte> u32 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(u32, FormatVersion);
        outFs.Write(u32);
        outFs.Write(sourceHash);
        outFs.Write(targetHash);
        Span<byte> i64 = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(i64, target.Length);
        outFs.Write(i64);

        using var brotli = new BrotliStream(outFs, CompressionLevel.Optimal, leaveOpen: true);
        using var writer = new BinaryWriter(brotli);

        int tPos = 0;
        int literalStart = 0;

        void FlushLiterals(int endPos)
        {
            int len = endPos - literalStart;
            if (len <= 0)
                return;

            writer.Write(OpLiteral);
            writer.Write(len);
            writer.Write(target, literalStart, len);
            literalStart = endPos;
        }

        while (tPos + AnchorSize <= target.Length)
        {
            ulong h = HashAnchor(target, tPos);
            if (index.TryGetValue(h, out int sPos) && BytesEqual(source, sPos, target, tPos, AnchorSize))
            {
                // Extend match backward into any pending literal region
                int back = 0;
                while (tPos - back > literalStart && sPos - back > 0 &&
                       source[sPos - back - 1] == target[tPos - back - 1])
                {
                    back++;
                }

                int matchStartTarget = tPos - back;
                int matchStartSource = sPos - back;

                // Extend match forward as far as bytes match
                int matchLen = back + AnchorSize;
                int maxLen = Math.Min(source.Length - matchStartSource, target.Length - matchStartTarget);
                while (matchLen < maxLen && source[matchStartSource + matchLen] == target[matchStartTarget + matchLen])
                {
                    matchLen++;
                }

                if (matchLen >= MinMatchLength)
                {
                    FlushLiterals(matchStartTarget);
                    writer.Write(OpCopy);
                    writer.Write((long)matchStartSource);
                    writer.Write(matchLen);

                    tPos = matchStartTarget + matchLen;
                    literalStart = tPos;
                    continue;
                }
            }

            tPos++;
        }

        FlushLiterals(target.Length);
        writer.Flush();
    }

    public static void ApplyPatch(string sourceFilePath, string patchFilePath, string outputFilePath)
    {
        if (!File.Exists(sourceFilePath))
            throw new FileNotFoundException("Source executable not found for patching.", sourceFilePath);
        if (!File.Exists(patchFilePath))
            throw new FileNotFoundException("Patch file not found.", patchFilePath);

        byte[] source = File.ReadAllBytes(sourceFilePath);
        byte[] actualSourceHash = SHA256.HashData(source);

        using var patchFs = new FileStream(patchFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920);
        Span<byte> headerMagic = stackalloc byte[8];
        patchFs.ReadExactly(headerMagic);
        if (!headerMagic.SequenceEqual(Magic))
            throw new InvalidDataException("Invalid IDM patch file magic header.");

        Span<byte> u32 = stackalloc byte[4];
        patchFs.ReadExactly(u32);
        uint ver = BinaryPrimitives.ReadUInt32LittleEndian(u32);
        if (ver != FormatVersion)
            throw new InvalidDataException($"Unsupported patch format version: {ver}.");

        byte[] expectedSourceHash = new byte[32];
        byte[] expectedTargetHash = new byte[32];
        patchFs.ReadExactly(expectedSourceHash);
        patchFs.ReadExactly(expectedTargetHash);

        Span<byte> i64 = stackalloc byte[8];
        patchFs.ReadExactly(i64);
        long expectedTargetLength = BinaryPrimitives.ReadInt64LittleEndian(i64);

        if (!actualSourceHash.SequenceEqual(expectedSourceHash))
            throw new InvalidDataException("Current executable does not match the expected base version for this delta patch.");

        string? outDir = Path.GetDirectoryName(outputFilePath);
        if (!string.IsNullOrWhiteSpace(outDir))
            Directory.CreateDirectory(outDir);

        string tempOut = outputFilePath + ".reconstructing";
        try
        {
            long written = 0;
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            using (var outFs = new FileStream(tempOut, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
            using (var brotli = new BrotliStream(patchFs, CompressionMode.Decompress, leaveOpen: true))
            using (var reader = new BinaryReader(brotli))
            {
                while (written < expectedTargetLength)
                {
                    byte op = reader.ReadByte();
                    if (op == OpCopy)
                    {
                        long srcOffset = reader.ReadInt64();
                        int length = reader.ReadInt32();
                        if (srcOffset < 0 || length < 0 || srcOffset + length > source.Length)
                            throw new InvalidDataException("Corrupt copy instruction in patch file.");

                        outFs.Write(source, (int)srcOffset, length);
                        sha.AppendData(source, (int)srcOffset, length);
                        written += length;
                    }
                    else if (op == OpLiteral)
                    {
                        int length = reader.ReadInt32();
                        if (length < 0 || written + length > expectedTargetLength)
                            throw new InvalidDataException("Corrupt literal instruction in patch file.");

                        byte[] buf = reader.ReadBytes(length);
                        if (buf.Length != length)
                            throw new EndOfStreamException("Unexpected end of patch literal payload.");

                        outFs.Write(buf, 0, length);
                        sha.AppendData(buf, 0, length);
                        written += length;
                    }
                    else
                    {
                        throw new InvalidDataException($"Unknown patch opcode: {op}.");
                    }
                }

                byte[] actualTargetHash = sha.GetHashAndReset();
                if (!actualTargetHash.SequenceEqual(expectedTargetHash))
                    throw new InvalidDataException("Reconstructed executable failed SHA-256 verification.");
            }

            if (File.Exists(outputFilePath))
                File.Delete(outputFilePath);
            File.Move(tempOut, outputFilePath);
        }
        catch
        {
            try { if (File.Exists(tempOut)) File.Delete(tempOut); } catch { }
            throw;
        }
    }

    private static ulong HashAnchor(byte[] data, int offset)
    {
        // Fast 64-bit FNV-1a hash over AnchorSize (32) bytes
        ulong hash = 14695981039346656037UL;
        int end = offset + AnchorSize;
        for (int i = offset; i < end; i++)
        {
            hash ^= data[i];
            hash *= 1099511628211UL;
        }
        return hash;
    }

    private static bool BytesEqual(byte[] a, int aOffset, byte[] b, int bOffset, int length)
    {
        return a.AsSpan(aOffset, length).SequenceEqual(b.AsSpan(bOffset, length));
    }
}
