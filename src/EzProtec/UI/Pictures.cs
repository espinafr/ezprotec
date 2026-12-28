using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using EzProtec.Core;
using EzProtec.Security;

namespace EzProtec.UI;

/// <summary>Imagens recebidas de outras pessoas: limita tamanho e formato antes de abrir.</summary>
internal static class Pictures
{
    /// <summary>Até aqui a imagem é baixada sozinha e aparece na conversa; acima, é tratada como arquivo.</summary>
    public const long MaxPreview = 10 * 1024 * 1024;
    private const long MaxPixels = 50_000_000;

    public static bool CanPreview(Attachment file) => file.IsImage && file.Size <= MaxPreview;

    /// <returns>Null se o conteúdo não for uma imagem aceitável.</returns>
    public static Bitmap? Load(ChatStore store, Attachment file, Size max)
    {
        try
        {
            using var data = new MemoryStream();
            foreach (var chunk in store.ReadFile(file)) data.Write(chunk);
            if (!HasKnownHeader(data.GetBuffer().AsSpan(0, (int)data.Length))) return null;
            data.Position = 0;
            // Sem validar, só o cabeçalho é lido: dá para recusar uma imagem gigante antes de ocupar a memória.
            using var image = Image.FromStream(data, false, false);
            if ((long)image.Width * image.Height > MaxPixels) return null;
            Rotate(image);
            var scale = Math.Min(1, Math.Min((double)max.Width / image.Width, (double)max.Height / image.Height));
            var bitmap = new Bitmap(Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)));
            using var g = Graphics.FromImage(bitmap);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.Clear(Color.White);
            g.DrawImage(image, 0, 0, bitmap.Width, bitmap.Height);
            return bitmap;
        }
        catch (Exception e) when (e is ArgumentException or ExternalException or OutOfMemoryException or IOException
            or UnauthorizedAccessException or CryptographicException) { return null; }
    }

    private static bool HasKnownHeader(ReadOnlySpan<byte> data) =>
        data.StartsWith((byte[])[0x89, 0x50, 0x4E, 0x47]) || data.StartsWith((byte[])[0xFF, 0xD8, 0xFF])
        || data.StartsWith("GIF8"u8) || data.StartsWith("BM"u8);

    // Fotos de celular vêm deitadas, com a posição certa anotada no arquivo.
    private static void Rotate(Image image)
    {
        const int orientation = 0x0112;
        if (!image.PropertyIdList.Contains(orientation) || image.GetPropertyItem(orientation)?.Value is not { Length: > 0 } value) return;
        var turn = value[0] switch { 3 => RotateFlipType.Rotate180FlipNone, 6 => RotateFlipType.Rotate90FlipNone, 8 => RotateFlipType.Rotate270FlipNone, _ => RotateFlipType.RotateNoneFlipNone };
        if (turn != RotateFlipType.RotateNoneFlipNone) image.RotateFlip(turn);
    }

    /// <summary>
    /// A imagem no formato aceito pela caixa de texto da conversa. Ela ignora PNG e JPEG, então os pontos
    /// vão dentro de um metarquivo do Windows (WMF) com um único comando: desenhar o bitmap.
    /// </summary>
    public static string ToRtf(Bitmap bitmap, int dpi)
    {
        int width = bitmap.Width, height = bitmap.Height, stride = (width * 3 + 3) & ~3;
        var pixels = new byte[stride * height];
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            for (var y = 0; y < height; y++) // de baixo para cima, como manda o formato
                Marshal.Copy(data.Scan0 + y * data.Stride, pixels, (height - 1 - y) * stride, width * 3);
        }
        finally { bitmap.UnlockBits(data); }

        using var wmf = new MemoryStream();
        using var w = new BinaryWriter(wmf);
        void Shorts(params ReadOnlySpan<int> values) { foreach (var v in values) w.Write((short)v); }
        var drawWords = 3 + 11 + (40 + pixels.Length) / 2;
        Shorts(1, 9, 0x300); w.Write(9 + 4 + 5 + 5 + drawWords + 3); Shorts(0); w.Write(drawWords); Shorts(0);
        w.Write(4); Shorts(0x0103, 8);             // SetMapMode: a escala é a do espaço reservado no texto
        w.Write(5); Shorts(0x020B, 0, 0);          // SetWindowOrg
        w.Write(5); Shorts(0x020C, height, width); // SetWindowExt
        w.Write(drawWords); Shorts(0x0F43); w.Write(0x00CC0020); // StretchDIBits, cópia simples
        Shorts(0, height, width, 0, 0, height, width, 0, 0);
        w.Write(40); w.Write(width); w.Write(height); Shorts(1, 24); w.Write(0); w.Write(pixels.Length); w.Write(0L); w.Write(0L);
        w.Write(pixels);
        w.Write(3); Shorts(0);
        w.Flush();

        int Units(int size, int perInch) => (int)((long)size * perInch / dpi);
        return new StringBuilder(@"{\rtf1{\pict\wmetafile8")
            .Append($@"\picw{Units(width, 2540)}\pich{Units(height, 2540)}\picwgoal{Units(width, 1440)}\pichgoal{Units(height, 1440)} ")
            .Append(Convert.ToHexStringLower(wmf.GetBuffer().AsSpan(0, (int)wmf.Length))).Append("}}").ToString();
    }
}

/// <summary>Imagem ampliada, em janela protegida.</summary>
internal sealed class PictureForm : GuardedForm
{
    public PictureForm(Bitmap bitmap)
    {
        Text = "EzProtec - Imagem";
        var screen = Screen.FromPoint(Cursor.Position).WorkingArea.Size;
        ClientSize = new Size(Math.Clamp(bitmap.Width, 240, screen.Width * 8 / 10), Math.Clamp(bitmap.Height, 180, screen.Height * 8 / 10));
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Controls.Add(new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Image = bitmap, BackColor = Color.FromArgb(32, 32, 32) });
        FormClosed += (_, _) => bitmap.Dispose();
    }
}
