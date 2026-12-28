using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;

namespace EzProtec.Core;

/// <summary>
/// Arquivo cifrado em blocos, para conteúdo que não cabe na memória. Cada bloco leva sua posição e se é o último,
/// então trocar, repetir ou cortar blocos é percebido na leitura.
/// </summary>
internal sealed class SealedStream : Stream
{
    private const int Chunk = 64 * 1024;
    private const int LastFlag = 1 << 30;

    private readonly AesGcm _aes;
    private readonly FileStream _file;
    private readonly string _context;
    private readonly bool _writing;
    private byte[] _buffer = [];
    private int _position, _index;
    private bool _finished;

    private SealedStream(AesGcm aes, FileStream file, string context, byte[] salt, bool writing)
    {
        _aes = aes;
        _file = file;
        _context = $"{context}:{Convert.ToHexStringLower(salt)}";
        _writing = writing;
        if (writing) _buffer = new byte[Chunk];
    }

    public static SealedStream Create(AesGcm aes, string path, string context)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var file = File.Create(path);
        file.Write(salt);
        return new SealedStream(aes, file, context, salt, true);
    }

    public static SealedStream OpenRead(AesGcm aes, string path, string context)
    {
        var file = File.OpenRead(path);
        try
        {
            var salt = new byte[16];
            file.ReadExactly(salt);
            return new SealedStream(aes, file, context, salt, false);
        }
        catch { file.Dispose(); throw; }
    }

    private string ContextOf(int index, bool last) => $"{_context}:{index}{(last ? ":fim" : "")}";

    public override void Write(ReadOnlySpan<byte> data)
    {
        while (data.Length > 0)
        {
            if (_position == Chunk) WriteChunk(false);
            var n = Math.Min(data.Length, Chunk - _position);
            data[..n].CopyTo(_buffer.AsSpan(_position));
            _position += n;
            data = data[n..];
        }
    }

    /// <summary>Fecha o conteúdo. Sem isto, a leitura recusa o arquivo.</summary>
    public void Finish()
    {
        WriteChunk(true);
        _file.Flush(true);
    }

    private void WriteChunk(bool last)
    {
        var box = SealedBox.Seal(_aes, _buffer.AsSpan(0, _position), ContextOf(_index++, last));
        Span<byte> header = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, box.Length | (last ? LastFlag : 0));
        _file.Write(header);
        _file.Write(box);
        _position = 0;
    }

    public override int Read(Span<byte> target)
    {
        Span<byte> header = stackalloc byte[4];
        while (_position == _buffer.Length)
        {
            if (_finished) return 0;
            _file.ReadExactly(header);
            var length = BinaryPrimitives.ReadInt32LittleEndian(header);
            _finished = (length & LastFlag) != 0;
            length &= ~LastFlag;
            if (length is < SealedBox.Overhead or > Chunk + SealedBox.Overhead) throw new CryptographicException("Bloco inválido.");
            var box = new byte[length];
            _file.ReadExactly(box);
            _buffer = SealedBox.Open(_aes, box, ContextOf(_index++, _finished));
            _position = 0;
        }
        var n = Math.Min(target.Length, _buffer.Length - _position);
        _buffer.AsSpan(_position, n).CopyTo(target);
        _position += n;
        return n;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _file.Dispose();
        base.Dispose(disposing);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Flush() { }
    public override bool CanRead => !_writing;
    public override bool CanWrite => _writing;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
