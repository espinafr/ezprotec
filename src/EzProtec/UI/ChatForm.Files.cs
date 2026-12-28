using System.Runtime.InteropServices;
using System.Text;
using EzProtec.Core;

namespace EzProtec.UI;

/// <summary>Imagens e arquivos na conversa: botão Anexar, arrastar para a janela ou colar com Ctrl+V.</summary>
internal sealed partial class ChatForm
{
    private readonly List<(int Start, int Length, Action Run)> _links = [];
    private string? _transfer;

    public static string SizeText(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => $"{bytes / 1024.0:n0} KB",
        _ => $"{bytes / 1024.0 / 1024:n1} MB",
    };

    private void PickFiles()
    {
        using var dialog = new OpenFileDialog { Title = "EzProtec - Enviar arquivos", Multiselect = true };
        if (dialog.ShowDialog(this) == DialogResult.OK) SendFiles(dialog.FileNames, confirm: false);
    }

    private async void SendFiles(string[] paths, bool confirm)
    {
        if (!CanSend) return;
        if (paths.Any(Directory.Exists)) { Dialogs.Notice(this, "Não dá para enviar pastas. Compacte a pasta e envie o arquivo."); return; }
        if (confirm && !Dialogs.Confirm(this, (paths.Length == 1 ? "Enviar este arquivo?\n\n" : $"Enviar estes {paths.Length} arquivos?\n\n")
            + string.Join("\n", paths.Take(8).Select(Path.GetFileName)) + (paths.Length > 8 ? "\n..." : ""), "Enviar")) return;
        foreach (var path in paths)
            await SendFile(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Path.GetFileName(path));
    }

    private async Task SendFile(Func<Stream> open, string name)
    {
        SetTransfer($"Preparando {Attachment.CleanName(name)}...");
        string? error = null;
        try { await _node.SendFileAsync(_id, open, name); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { error = e.Message; }
        if (IsDisposed) return;
        SetTransfer(null);
        if (error is not null) Dialogs.Notice(this, $"Não foi possível enviar \"{Attachment.CleanName(name)}\".\n\n{error}");
    }

    /// <returns>True se havia imagem ou arquivo na área de transferência.</returns>
    private bool PasteFiles()
    {
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                SendFiles([.. Clipboard.GetFileDropList().Cast<string>()], confirm: true);
                return true;
            }
            if (Clipboard.ContainsText() || !Clipboard.ContainsImage() || Clipboard.GetImage() is not { } image) return false;
            using (image)
            {
                if (!CanSend || !Dialogs.Confirm(this, $"Enviar a imagem copiada ({image.Width} x {image.Height})?", "Enviar")) return true;
                var png = new MemoryStream();
                image.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                png.Position = 0;
                _ = SendFile(() => png, $"imagem {DateTime.Now:yyyy-MM-dd HH-mm-ss}.png");
            }
            return true;
        }
        catch (ExternalException) { return false; } // área de transferência ocupada por outro programa
    }

    private void WriteFile(ChatMessage message)
    {
        var file = message.File!;
        if (Pictures.CanPreview(file))
        {
            if (!_store.HasFile(file)) AutoDownload(_store, _node, _id, message);
            else if (Pictures.Load(_store, file, LogicalToDeviceUnits(new Size(240, 240))) is { } bitmap)
            {
                using (bitmap)
                {
                    _history.Select(_history.TextLength, 0);
                    _history.SelectionIndent = LogicalToDeviceUnits(12);
                    _history.SelectedRtf = Pictures.ToRtf(bitmap, DeviceDpi);
                }
                Write("\n", SystemColors.WindowText, FontStyle.Regular, 12);
            }
        }
        Write($"{file.Name} ({SizeText(file.Size)})  ", SystemColors.WindowText, FontStyle.Regular, 12);
        if (Pictures.CanPreview(file)) { WriteLink("Ampliar", () => ShowPicture(message)); Write("  ", SystemColors.WindowText, FontStyle.Regular, 12); }
        WriteLink("Salvar", () => SaveFile(message));
        Write("\n", SystemColors.WindowText, FontStyle.Regular, 12);
    }

    /// <summary>Baixa sozinho só imagens pequenas de contatos ou grupos; o resto espera um clique.</summary>
    public static void AutoDownload(ChatStore store, ChatNode node, string id, ChatMessage message)
    {
        if (!message.Mine && message.File is { } file && Pictures.CanPreview(file) && !store.HasFile(file)
            && (ChatStore.IsGroup(id) || store.Find(id) is { Added: true }))
            _ = node.DownloadAsync(id, message);
    }

    private async void ShowPicture(ChatMessage message)
    {
        if (!await Fetch(message)) return;
        if (Pictures.Load(_store, message.File!, new Size(4000, 4000)) is { } bitmap) new PictureForm(bitmap).Show();
        else Dialogs.Notice(this, "Este arquivo não é uma imagem que o EzProtec consiga mostrar.");
    }

    private async void SaveFile(ChatMessage message)
    {
        var file = message.File!;
        string path;
        using (var dialog = new SaveFileDialog
        {
            Title = "EzProtec - Salvar arquivo", FileName = file.Name, Filter = "Todos os arquivos|*.*", OverwritePrompt = true,
        })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            path = dialog.FileName;
        }
        if (!await Fetch(message)) return;
        string? error = null;
        try
        {
            await Task.Run(() =>
            {
                using (var output = File.Create(path))
                    foreach (var chunk in _store.ReadFile(file)) output.Write(chunk);
                // Marca como vindo de fora, para o Windows avisar antes de executar um programa recebido.
                try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { /* pendrive sem NTFS */ }
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { error = e.Message; }
        if (IsDisposed) return;
        if (error is null) WriteNote($"Salvo em {path}");
        else Dialogs.Notice(this, "Não foi possível salvar o arquivo.\n\n" + error);
    }

    /// <summary>Garante que o conteúdo está neste PC, baixando se for preciso.</summary>
    private async Task<bool> Fetch(ChatMessage message)
    {
        if (_store.HasFile(message.File!)) return true;
        SetTransfer($"Baixando {message.File!.Name}...");
        var error = await _node.DownloadAsync(_id, message);
        if (IsDisposed) return false;
        SetTransfer(null);
        if (error is not null) Dialogs.Notice(this, error);
        return error is null;
    }

    public void OnFileProgress(string hash, int percent)
    {
        if (_store.Messages(_id).FindLast(m => m.File?.Hash == hash)?.File is not { } file) return;
        if (percent < 100) { SetTransfer($"Baixando {file.Name}: {percent}%"); return; }
        SetTransfer(null);
        if (Pictures.CanPreview(file)) LoadHistory(); // agora dá para mostrar a imagem no lugar dela
    }

    private void SetTransfer(string? text)
    {
        _transfer = text;
        RefreshStatus();
    }

    // ---------- Links dentro do histórico ----------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    private unsafe struct CHARFORMAT2
    {
        public int Size; public uint Mask, Effects; public int Height, Offset, Color; public byte Charset, Pitch;
        public fixed char Face[32];
        public ushort Weight; public short Spacing; public int BackColor, Lcid; public uint Cookie; public short Style, Kerning;
        public byte Underline, Animation, RevAuthor, UnderlineColor;
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint hwnd, int message, nint wParam, ref CHARFORMAT2 format);
    [DllImport("shell32.dll")] private static extern void DragAcceptFiles(nint hwnd, bool accept);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFileW(nint drop, uint index, [Out] char[]? path, uint size);
    [DllImport("shell32.dll")] private static extern void DragFinish(nint drop);
    [DllImport("ole32.dll")] private static extern int RevokeDragDrop(nint hwnd);

    private void WriteLink(string text, Action run)
    {
        var start = _history.TextLength;
        Write(text, SystemColors.HotTrack, FontStyle.Underline, 12);
        _history.Select(start, text.Length);
        SetLinkFormat(true);
        _history.Select(_history.TextLength, 0);
        _links.Add((start, text.Length, run));
    }

    private void SetLinkFormat(bool link)
    {
        const int EM_SETCHARFORMAT = 0x444, SCF_SELECTION = 1;
        const uint CFE_LINK = 0x20;
        var format = new CHARFORMAT2 { Size = Marshal.SizeOf<CHARFORMAT2>(), Mask = CFE_LINK, Effects = link ? CFE_LINK : 0 };
        SendMessage(_history.Handle, EM_SETCHARFORMAT, SCF_SELECTION, ref format);
    }

    private void OnLink(LinkClickedEventArgs e)
    {
        var link = _links.Find(l => e.LinkStart >= l.Start && e.LinkStart < l.Start + l.Length);
        if (link.Run is { } run) BeginInvoke(run); // fora do aviso do controle, que não aceita janelas abertas no meio
    }

    private void AcceptDrops()
    {
        RevokeDragDrop(_history.Handle); // a caixa de texto recusaria os arquivos antes de chegarem à janela
        DragAcceptFiles(Handle, true);
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_DROPFILES = 0x233;
        if (m.Msg != WM_DROPFILES) { base.WndProc(ref m); return; }
        var paths = new string[DragQueryFileW(m.WParam, uint.MaxValue, null, 0)];
        for (uint i = 0; i < paths.Length; i++)
        {
            var buffer = new char[DragQueryFileW(m.WParam, i, null, 0) + 1];
            DragQueryFileW(m.WParam, i, buffer, (uint)buffer.Length);
            paths[i] = new string(buffer, 0, buffer.Length - 1);
        }
        DragFinish(m.WParam);
        if (paths.Length > 0) BeginInvoke(() => { Activate(); SendFiles(paths, confirm: true); });
    }
}
