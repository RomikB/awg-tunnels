using System.Numerics;
using System.Security.Cryptography;

namespace AwgTunnels.Core.Services;

/// <summary>
/// Pure C# RFC 7748 X25519 key generator for WireGuard client devices.
/// </summary>
public static class WgKeyGenerator
{
    public const int KeyLength = 32;

    private static readonly BigInteger P = (BigInteger.One << 255) - 19;
    private static readonly BigInteger A24 = 121665;
    private static readonly byte[] BasePoint = CreateBasePoint();

    public static (string PrivateKey, string PublicKey) GenerateKeyPair()
    {
        Span<byte> privateKey = stackalloc byte[KeyLength];
        RandomNumberGenerator.Fill(privateKey);
        ClampScalar(privateKey);

        var publicKey = ScalarMult(privateKey, BasePoint);
        return (Convert.ToBase64String(privateKey), Convert.ToBase64String(publicKey));
    }

    public static string GeneratePresharedKey()
    {
        Span<byte> psk = stackalloc byte[KeyLength];
        RandomNumberGenerator.Fill(psk);
        return Convert.ToBase64String(psk);
    }

    public static bool IsValidKey32(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;
        try
        {
            return Convert.FromBase64String(value.Trim()).Length == KeyLength;
        }
        catch
        {
            return false;
        }
    }

    public static string DerivePublicKey(string privateKeyBase64)
    {
        if (string.IsNullOrWhiteSpace(privateKeyBase64))
            throw new ArgumentException("Private key must not be empty.", nameof(privateKeyBase64));

        var privateKey = Convert.FromBase64String(privateKeyBase64.Trim());
        if (privateKey.Length != KeyLength)
            throw new ArgumentException($"WireGuard private key must be {KeyLength} bytes.", nameof(privateKeyBase64));

        var publicKey = ScalarMult(privateKey, BasePoint);
        return Convert.ToBase64String(publicKey);
    }

    public static byte[] ScalarMult(ReadOnlySpan<byte> scalar, ReadOnlySpan<byte> uCoordinate)
    {
        if (scalar.Length != KeyLength)
            throw new ArgumentException($"Scalar must be {KeyLength} bytes.", nameof(scalar));
        if (uCoordinate.Length != KeyLength)
            throw new ArgumentException($"u-coordinate must be {KeyLength} bytes.", nameof(uCoordinate));

        Span<byte> kBytes = stackalloc byte[KeyLength];
        scalar.CopyTo(kBytes);
        ClampScalar(kBytes);

        Span<byte> uBytes = stackalloc byte[KeyLength];
        uCoordinate.CopyTo(uBytes);
        uBytes[31] &= 127;

        var x1 = Mod(new BigInteger(uBytes, isUnsigned: true, isBigEndian: false));
        var x2 = BigInteger.One;
        var z2 = BigInteger.Zero;
        var x3 = x1;
        var z3 = BigInteger.One;
        var swap = 0;

        for (var t = 254; t >= 0; t--)
        {
            var kt = (kBytes[t >> 3] >> (t & 7)) & 1;
            swap ^= kt;
            if (swap != 0)
            {
                (x2, x3) = (x3, x2);
                (z2, z3) = (z3, z2);
            }
            swap = kt;

            var a = Mod(x2 + z2);
            var aa = Mod(a * a);
            var b = Mod(x2 - z2);
            var bb = Mod(b * b);
            var e = Mod(aa - bb);
            var c = Mod(x3 + z3);
            var d = Mod(x3 - z3);
            var da = Mod(d * a);
            var cb = Mod(c * b);

            var sum = Mod(da + cb);
            var diff = Mod(da - cb);
            x3 = Mod(sum * sum);
            z3 = Mod(x1 * Mod(diff * diff));
            x2 = Mod(aa * bb);
            z2 = Mod(e * Mod(aa + Mod(A24 * e)));
        }

        if (swap != 0)
        {
            (x2, x3) = (x3, x2);
            (z2, z3) = (z3, z2);
        }

        var z2Inv = BigInteger.ModPow(z2, P - 2, P);
        var result = Mod(x2 * z2Inv);

        var output = new byte[KeyLength];
        result.TryWriteBytes(output, out _, isUnsigned: true, isBigEndian: false);
        return output;
    }

    private static void ClampScalar(Span<byte> scalar)
    {
        scalar[0] &= 248;
        scalar[31] &= 127;
        scalar[31] |= 64;
    }

    private static BigInteger Mod(BigInteger value)
    {
        var r = value % P;
        return r.Sign < 0 ? r + P : r;
    }

    private static byte[] CreateBasePoint()
    {
        var bp = new byte[KeyLength];
        bp[0] = 9;
        return bp;
    }
}
