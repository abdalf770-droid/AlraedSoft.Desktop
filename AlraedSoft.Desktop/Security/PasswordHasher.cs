using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace AlraedSoft.Desktop.Security;

/// <summary>
/// Full cross-platform password hashing & verification compatible 100% with
/// Python Werkzeug 3.x hashes stored in Neon PostgreSQL:
/// - scrypt:N:r:p$salt$hex
/// - pbkdf2:sha256:iterations$salt$hex
/// - legacy plaintext fallback
/// </summary>
public static class PasswordHasher
{
    private const string SaltChars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";

    public static bool LooksHashed(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var v = value.Trim();
        return v.StartsWith("pbkdf2:", StringComparison.OrdinalIgnoreCase)
            || v.StartsWith("scrypt:", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsHashedFormat(string? value) => LooksHashed(value);

    public static string HashPassword(string password, bool useScrypt = true)
    {
        var salt = GenerateSalt(16);
        if (useScrypt)
        {
            const int n = 32768;
            const int r = 8;
            const int p = 1;
            var dk = Scrypt(Encoding.UTF8.GetBytes(password), Encoding.UTF8.GetBytes(salt), n, r, p, 64);
            return $"scrypt:{n}:{r}:{p}${salt}${Convert.ToHexString(dk).ToLowerInvariant()}";
        }
        else
        {
            const int iterations = 600000;
            var dk = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(password),
                Encoding.UTF8.GetBytes(salt),
                iterations,
                HashAlgorithmName.SHA256,
                32);
            return $"pbkdf2:sha256:{iterations}${salt}${Convert.ToHexString(dk).ToLowerInvariant()}";
        }
    }

    public static bool VerifyPassword(string? password, string? storedHash)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(storedHash))
            return false;

        var trimmedHash = storedHash.Trim();
        if (!LooksHashed(trimmedHash))
        {
            return FixedTimeStringEquals(password, storedHash);
        }

        var parts = trimmedHash.Split('$');
        if (parts.Length != 3) return false;

        var methodSpec = parts[0];
        var salt = parts[1];
        var expectedHex = parts[2].Trim();

        byte[] expectedBytes;
        try
        {
            expectedBytes = Convert.FromHexString(expectedHex);
        }
        catch
        {
            return false;
        }

        if (methodSpec.StartsWith("scrypt:", StringComparison.OrdinalIgnoreCase))
        {
            var args = methodSpec.Split(':');
            if (args.Length != 4
                || !int.TryParse(args[1], out int n)
                || !int.TryParse(args[2], out int r)
                || !int.TryParse(args[3], out int p)
                || n < 2 || r < 1 || p < 1)
            {
                return false;
            }

            // Guard against excessive memory allocation from malformed rows
            if ((long)n * r > 16_777_216L) return false;

            var actual = Scrypt(Encoding.UTF8.GetBytes(password), Encoding.UTF8.GetBytes(salt), n, r, p, expectedBytes.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expectedBytes);
        }

        if (methodSpec.StartsWith("pbkdf2:", StringComparison.OrdinalIgnoreCase))
        {
            var args = methodSpec.Split(':');
            if (args.Length < 2) return false;
            var algName = args[1].ToUpperInvariant();
            int iterations = 260000;
            if (args.Length >= 3 && int.TryParse(args[2], out int parsedIter) && parsedIter > 0)
                iterations = parsedIter;

            HashAlgorithmName hashAlg = algName switch
            {
                "SHA256" => HashAlgorithmName.SHA256,
                "SHA512" => HashAlgorithmName.SHA512,
                "SHA1" => HashAlgorithmName.SHA1,
                _ => HashAlgorithmName.SHA256
            };

            var actual = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(password),
                Encoding.UTF8.GetBytes(salt),
                iterations,
                hashAlg,
                expectedBytes.Length);

            return CryptographicOperations.FixedTimeEquals(actual, expectedBytes);
        }

        return false;
    }

    private static string GenerateSalt(int length)
    {
        Span<byte> random = stackalloc byte[length];
        RandomNumberGenerator.Fill(random);
        var sb = new StringBuilder(length);
        for (int i = 0; i < length; i++)
            sb.Append(SaltChars[random[i] % SaltChars.Length]);
        return sb.ToString();
    }

    private static bool FixedTimeStringEquals(string a, string b)
    {
        var ba = Encoding.UTF8.GetBytes(a);
        var bb = Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    /// <summary>
    /// RFC 7914 Scrypt KDF (exact byte-for-byte match to OpenSSL/Python hashlib.scrypt).
    /// </summary>
    private static byte[] Scrypt(byte[] password, byte[] salt, int n, int r, int p, int dkLen)
    {
        int blockSizeBytes = 128 * r;
        int blockSizeWords = 32 * r;

        byte[] b = Rfc2898DeriveBytes.Pbkdf2(password, salt, 1, HashAlgorithmName.SHA256, p * blockSizeBytes);
        uint[] xy = new uint[blockSizeWords * 2];
        uint[] v = new uint[n * blockSizeWords];

        for (int i = 0; i < p; i++)
        {
            SMix(b, i * blockSizeBytes, r, n, v, xy);
        }

        return Rfc2898DeriveBytes.Pbkdf2(password, b, 1, HashAlgorithmName.SHA256, dkLen);
    }

    private static void SMix(byte[] b, int offset, int r, int n, uint[] v, uint[] xy)
    {
        int words = 32 * r;
        for (int i = 0; i < words; i++)
        {
            xy[i] = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(offset + i * 4, 4));
        }

        for (int i = 0; i < n; i++)
        {
            Array.Copy(xy, 0, v, i * words, words);
            BlockMix(xy, 0, xy, words, r);
            Array.Copy(xy, words, xy, 0, words);
        }

        for (int i = 0; i < n; i++)
        {
            int lastChunkIdx = (2 * r - 1) * 16;
            ulong integerify = ((ulong)xy[lastChunkIdx + 1] << 32) | xy[lastChunkIdx];
            int j = (int)(integerify % (ulong)n);

            int vOffset = j * words;
            for (int k = 0; k < words; k++)
            {
                xy[k] ^= v[vOffset + k];
            }

            BlockMix(xy, 0, xy, words, r);
            Array.Copy(xy, words, xy, 0, words);
        }

        for (int i = 0; i < words; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(offset + i * 4, 4), xy[i]);
        }
    }

    private static void BlockMix(uint[] b, int bOffset, uint[] y, int yOffset, int r)
    {
        Span<uint> x = stackalloc uint[16];
        Span<uint> t = stackalloc uint[16];
        int chunkCount = 2 * r;
        int lastChunkStart = bOffset + (chunkCount - 1) * 16;
        for (int i = 0; i < 16; i++)
            x[i] = b[lastChunkStart + i];

        for (int i = 0; i < chunkCount; i++)
        {
            int src = bOffset + i * 16;
            for (int k = 0; k < 16; k++)
                x[k] ^= b[src + k];

            Salsa20_8(x, t);

            int dstChunk = (i % 2 == 0) ? (i / 2) : (r + i / 2);
            int dst = yOffset + dstChunk * 16;
            for (int k = 0; k < 16; k++)
                y[dst + k] = x[k];
        }
    }

    private static void Salsa20_8(Span<uint> b, Span<uint> x)
    {
        b.CopyTo(x);
        for (int i = 8; i > 0; i -= 2)
        {
            x[4] ^= RotL(x[0] + x[12], 7); x[8] ^= RotL(x[4] + x[0], 9);
            x[12] ^= RotL(x[8] + x[4], 13); x[0] ^= RotL(x[12] + x[8], 18);

            x[9] ^= RotL(x[5] + x[1], 7); x[13] ^= RotL(x[9] + x[5], 9);
            x[1] ^= RotL(x[13] + x[9], 13); x[5] ^= RotL(x[1] + x[13], 18);

            x[14] ^= RotL(x[10] + x[6], 7); x[2] ^= RotL(x[14] + x[10], 9);
            x[6] ^= RotL(x[2] + x[14], 13); x[10] ^= RotL(x[6] + x[2], 18);

            x[3] ^= RotL(x[15] + x[11], 7); x[7] ^= RotL(x[3] + x[15], 9);
            x[11] ^= RotL(x[7] + x[3], 13); x[15] ^= RotL(x[11] + x[7], 18);

            x[1] ^= RotL(x[0] + x[3], 7); x[2] ^= RotL(x[1] + x[0], 9);
            x[3] ^= RotL(x[2] + x[1], 13); x[0] ^= RotL(x[3] + x[2], 18);

            x[6] ^= RotL(x[5] + x[4], 7); x[7] ^= RotL(x[6] + x[5], 9);
            x[4] ^= RotL(x[7] + x[6], 13); x[5] ^= RotL(x[4] + x[7], 18);

            x[11] ^= RotL(x[10] + x[9], 7); x[8] ^= RotL(x[11] + x[10], 9);
            x[9] ^= RotL(x[8] + x[11], 13); x[10] ^= RotL(x[9] + x[8], 18);

            x[12] ^= RotL(x[15] + x[14], 7); x[13] ^= RotL(x[12] + x[15], 9);
            x[14] ^= RotL(x[13] + x[12], 13); x[15] ^= RotL(x[14] + x[13], 18);
        }

        for (int i = 0; i < 16; i++)
            b[i] += x[i];
    }

    private static uint RotL(uint a, int b) => (a << b) | (a >> (32 - b));
}
