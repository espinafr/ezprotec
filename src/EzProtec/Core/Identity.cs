using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace EzProtec.Core;

/// <summary>Identidade de longo prazo (ECDSA P-256). O Id é o SHA-256 da chave pública.</summary>
public sealed class Identity : IDisposable
{
    private readonly ECDsa _key;
    public byte[] PublicKey { get; }
    public string Id { get; }

    private Identity(ECDsa key)
    {
        _key = key;
        PublicKey = P256.Encode(key.ExportParameters(false).Q);
        Id = IdOf(PublicKey);
    }

    public static Identity Create() => new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    public static Identity FromPkcs8(byte[] pkcs8)
    {
        var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(pkcs8, out _);
        return new Identity(key);
    }

    public byte[] ExportPkcs8() => _key.ExportPkcs8PrivateKey();

    public byte[] Sign(byte[] data) => _key.SignData(data, HashAlgorithmName.SHA256);

    public static bool Verify(byte[] publicKey, byte[] data, byte[] signature)
    {
        using var key = P256.Import(publicKey, ECDsa.Create);
        return key.VerifyData(data, signature, HashAlgorithmName.SHA256);
    }

    public static string IdOf(byte[] publicKey) => Convert.ToHexStringLower(SHA256.HashData(publicKey));

    /// <summary>
    /// Código de 60 dígitos, igual dos dois lados. Compará-lo por outro meio
    /// (pessoalmente, telefone) prova que não há ninguém no meio.
    /// </summary>
    public static string SafetyCode(string idA, string idB)
    {
        var (lo, hi) = string.CompareOrdinal(idA, idB) < 0 ? (idA, idB) : (idB, idA);
        var hash = SHA512.HashData(Encoding.ASCII.GetBytes($"EzChat safety v1|{lo}|{hi}"));
        var n = new BigInteger(hash, isUnsigned: true, isBigEndian: true) % BigInteger.Pow(10, 60);
        var digits = n.ToString().PadLeft(60, '0');
        return string.Join(' ', Enumerable.Range(0, 12).Select(i => digits.Substring(i * 5, 5)));
    }

    public void Dispose() => _key.Dispose();
}

/// <summary>Pontos P-256 no formato não comprimido (0x04 | X | Y).</summary>
internal static class P256
{
    public const int PointSize = 65;

    public static byte[] Encode(ECPoint q) => [4, .. q.X!, .. q.Y!];

    /// <summary>
    /// O CNG recusa pontos fora da curva, mas o .NET relata isso como PlatformNotSupportedException;
    /// aqui vira CryptographicException, que é como o resto do código trata uma chave ruim.
    /// </summary>
    public static T Import<T>(byte[] point, Func<ECParameters, T> create)
    {
        try { return create(Decode(point)); }
        catch (PlatformNotSupportedException e) { throw new CryptographicException("Chave pública inválida.", e); }
    }

    private static ECParameters Decode(byte[] point)
    {
        if (point.Length != PointSize || point[0] != 4)
            throw new CryptographicException("Chave pública inválida.");
        return new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = point[1..33], Y = point[33..65] },
        };
    }
}
