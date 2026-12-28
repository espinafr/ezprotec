using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;

namespace EzProtec.Core;

/// <summary>
/// Canal cifrado e autenticado entre dois aplicativos, no estilo SIGMA:
///   1. iniciador -> MAGIC | chave efêmera        2. respondedor -> MAGIC | chave efêmera
///   3. ECDH + HKDF-SHA256 -> uma chave AES-256-GCM por direção
///   4. cada lado envia, já cifrado, sua identidade e a assinatura da transcrição
/// As chaves efêmeras são descartadas, então cada conexão tem sigilo futuro.
/// O nonce é um contador: repetir, reordenar ou alterar um quadro derruba a conexão.
/// </summary>
public sealed class SecureChannel : IDisposable
{
    public const int MaxFrame = 128 * 1024;
    private const int TagSize = 16;
    private const int SignatureSize = 64;
    // O programa se chamava EzChat. Os textos internos do protocolo e da criptografia continuam com esse nome:
    // mudá-los impediria conversar com versões antigas e abrir os dados já gravados.
    private static readonly byte[] Magic = "EZCHAT/1"u8.ToArray();

    private readonly Stream _stream;
    private readonly AesGcm _send, _receive;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private ulong _sendCounter, _receiveCounter;

    public string RemoteId { get; private set; } = "";
    public bool IsOpen { get; private set; } = true;

    private SecureChannel(Stream stream, byte[] sendKey, byte[] receiveKey)
    {
        _stream = stream;
        _send = new AesGcm(sendKey, TagSize);
        _receive = new AesGcm(receiveKey, TagSize);
    }

    public static async Task<SecureChannel> HandshakeAsync(
        Stream stream, Identity me, bool initiator, string? expectedId, CancellationToken ct)
    {
        using var ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var mine = P256.Encode(ephemeral.ExportParameters(false).Q);
        byte[] theirs;
        if (initiator)
        {
            await stream.WriteAsync((byte[])[.. Magic, .. mine], ct);
            theirs = await ReadHelloAsync(stream, ct);
        }
        else
        {
            theirs = await ReadHelloAsync(stream, ct);
            await stream.WriteAsync((byte[])[.. Magic, .. mine], ct);
        }

        var transcript = SHA256.HashData(
            (byte[])[.. Magic, .. initiator ? mine : theirs, .. initiator ? theirs : mine]);

        using var peer = P256.Import(theirs, ECDiffieHellman.Create);
        var secret = ephemeral.DeriveRawSecretAgreement(peer.PublicKey);
        var keys = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 64, transcript, "ezchat v1 keys"u8.ToArray());
        byte[] i2r = keys[..32], r2i = keys[32..];
        var channel = initiator
            ? new SecureChannel(stream, i2r, r2i)
            : new SecureChannel(stream, r2i, i2r);
        foreach (var k in (byte[][])[secret, keys, i2r, r2i]) CryptographicOperations.ZeroMemory(k);

        try
        {
            byte[] proof = [.. me.PublicKey, .. me.Sign(AuthData(initiator, transcript, me.PublicKey))];
            if (initiator) await channel.SendAsync(proof, ct);

            var remote = await channel.ReceiveAsync(ct);
            if (remote.Length != P256.PointSize + SignatureSize)
                throw new CryptographicException("Autenticação malformada.");
            var remoteKey = remote[..P256.PointSize];
            if (!Identity.Verify(remoteKey, AuthData(!initiator, transcript, remoteKey), remote[P256.PointSize..]))
                throw new CryptographicException("Assinatura inválida.");
            channel.RemoteId = Identity.IdOf(remoteKey);
            if (expectedId is not null && channel.RemoteId != expectedId)
                throw new CryptographicException("O computador respondeu com outra identidade.");

            if (!initiator) await channel.SendAsync(proof, ct);
            return channel;
        }
        catch
        {
            channel.Dispose();
            throw;
        }
    }

    private static byte[] AuthData(bool initiator, byte[] transcript, byte[] publicKey) =>
        [.. "ezchat v1 auth"u8, initiator ? (byte)1 : (byte)2, .. transcript, .. publicKey];

    private static async Task<byte[]> ReadHelloAsync(Stream stream, CancellationToken ct)
    {
        var hello = new byte[Magic.Length + P256.PointSize];
        await stream.ReadExactlyAsync(hello, ct);
        if (!hello.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException("Protocolo desconhecido.");
        return hello[Magic.Length..];
    }

    public async Task SendAsync(byte[] plaintext, CancellationToken ct)
    {
        if (plaintext.Length + TagSize > MaxFrame) throw new ArgumentException("Mensagem grande demais.");
        await _sendLock.WaitAsync(ct);
        try
        {
            var frame = new byte[4 + plaintext.Length + TagSize];
            BinaryPrimitives.WriteInt32BigEndian(frame, plaintext.Length + TagSize);
            _send.Encrypt(Nonce(_sendCounter++), plaintext,
                frame.AsSpan(4, plaintext.Length), frame.AsSpan(4 + plaintext.Length), frame.AsSpan(0, 4));
            await _stream.WriteAsync(frame, ct);
        }
        finally { _sendLock.Release(); }
    }

    public async Task<byte[]> ReceiveAsync(CancellationToken ct)
    {
        var header = new byte[4];
        await _stream.ReadExactlyAsync(header, ct);
        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length is < TagSize or > MaxFrame) throw new InvalidDataException("Tamanho de quadro inválido.");
        var body = new byte[length];
        await _stream.ReadExactlyAsync(body, ct);
        var plaintext = new byte[length - TagSize];
        _receive.Decrypt(Nonce(_receiveCounter++), body.AsSpan(0, plaintext.Length),
            body.AsSpan(plaintext.Length), plaintext, header);
        return plaintext;
    }

    private static byte[] Nonce(ulong counter)
    {
        var nonce = new byte[12];
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), counter);
        return nonce;
    }

    // As chaves AES não são descartadas aqui de propósito: outra thread pode estar cifrando.
    public void Dispose()
    {
        IsOpen = false;
        _stream.Dispose();
    }
}
