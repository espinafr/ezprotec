using System.IO;

namespace EzProtec.Core;

/// <summary>
/// Arquivos: a mensagem leva só nome, tamanho e SHA-256. Quem recebe pede o conteúdo ("fget") a quem enviou,
/// que responde em blocos ("fdata") ou avisa que não o tem mais ("fnone").
/// </summary>
public sealed partial class ChatNode
{
    private const int MaxRequests = 64;

    private sealed class Download(Link link, Attachment file, ChatStore.FileWriter writer)
    {
        public Link Link => link;
        public Attachment File => file;
        public ChatStore.FileWriter Writer => writer;
        public int Percent { get; set; }
        public TaskCompletionSource<string?> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Dictionary<string, Download> _downloads = []; // por SHA-256
    private int _uploads;

    /// <summary>SHA-256 e porcentagem recebida; 100 quando o arquivo está pronto.</summary>
    public event Action<string, int>? FileProgress;

    public bool Transferring { get { lock (_downloads) return _downloads.Count > 0 || _uploads > 0; } }

    /// <summary>Guarda o arquivo e envia a mensagem que o anuncia.</summary>
    public async Task SendFileAsync(string conversationId, Func<Stream> open, string name)
    {
        var file = await Task.Run(() => { using var source = open(); return _store.Import(source, name); });
        Send(conversationId, "", file);
    }

    /// <returns>Null se deu certo; senão, o motivo para mostrar ao usuário.</returns>
    public Task<string?> DownloadAsync(string conversationId, ChatMessage message)
    {
        if (message.File is not { } file || _store.HasFile(file)) return Task.FromResult<string?>(null);
        if (message.Mine) return Task.FromResult<string?>("A cópia deste arquivo não está mais neste computador.");
        var sender = message.From ?? conversationId;
        Download download;
        lock (_downloads)
        {
            if (_downloads.TryGetValue(file.Hash, out var running)) return running.Done.Task;
            Link? link;
            lock (_links) link = _links.TryGetValue(sender, out var list) ? list[^1] : null;
            if (link is null) return Task.FromResult<string?>("Para baixar, quem enviou o arquivo precisa estar on-line.");
            try { _downloads[file.Hash] = download = new Download(link, file, _store.CreateFile()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Task.FromResult<string?>("Não foi possível gravar: " + e.Message); }
        }
        _ = RequestAsync();
        return download.Done.Task;

        async Task RequestAsync()
        {
            try { await SendAsync(download.Link, new Envelope("fget", file.Hash, Group: message.From is null ? null : conversationId)); }
            catch (Exception e) when (IsLinkFailure(e)) { download.Link.Channel.Dispose(); EndDownload(download, "A conexão caiu."); }
        }
    }

    private void OnFileData(Link link, Envelope e)
    {
        Download? download;
        lock (_downloads) if (!_downloads.TryGetValue(e.Id!, out download) || download.Link != link) return;
        try
        {
            if (e.Bytes is not { Length: > 0 } || e.Ts != download.Writer.Length || e.Ts + e.Bytes.Length > download.File.Size)
            {
                EndDownload(download, "O arquivo chegou com erro. Tente de novo.");
                return;
            }
            download.Writer.Write(e.Bytes);
            if (download.Writer.Length == download.File.Size)
            {
                EndDownload(download, download.Writer.Finish(download.File.Hash) is null ? "O arquivo chegou diferente do original e foi descartado." : null);
                return;
            }
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
        {
            EndDownload(download, "Não foi possível gravar: " + x.Message);
            return;
        }
        var percent = (int)(download.Writer.Length * 100 / download.File.Size);
        if (percent == download.Percent || percent >= 100) return;
        download.Percent = percent;
        FileProgress?.Invoke(download.File.Hash, percent);
    }

    private void EndDownload(Download download, string? error)
    {
        lock (_downloads) if (!_downloads.Remove(download.File.Hash)) return;
        download.Writer.Dispose();
        if (error is null) FileProgress?.Invoke(download.File.Hash, 100);
        download.Done.TrySetResult(error);
    }

    private void EndDownloads(Link link)
    {
        Download[] lost;
        lock (_downloads) lost = [.. _downloads.Values.Where(d => d.Link == link)];
        foreach (var download in lost) EndDownload(download, "A conexão caiu antes do fim. Tente de novo.");
    }

    private async Task ServeAsync(string id, Link link, string hash, string? groupId)
    {
        lock (link.Serving) if (link.Serving.Count >= MaxRequests || !link.Serving.Add(hash)) return;
        Interlocked.Increment(ref _uploads);
        try
        {
            await link.ServeGate.WaitAsync(_stop.Token);
            try
            {
                // Só entrega o que foi de fato enviado a quem pede.
                var file = _store.Messages(groupId ?? id).Find(m => m.Mine && m.File?.Hash == hash && (groupId is null || m.To.Contains(id)))?.File;
                if (file is null || !_store.HasFile(file)) { await SendAsync(link, new Envelope("fnone", hash)); return; }
                long offset = 0;
                try
                {
                    foreach (var chunk in _store.ReadFile(file))
                    {
                        await SendAsync(link, new Envelope("fdata", hash, Ts: offset, Bytes: chunk)).ConfigureAwait(false);
                        offset += chunk.Length;
                    }
                }
                catch (Exception e) when (offset < file.Size && link.Channel.IsOpen
                    && e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
                {
                    await SendAsync(link, new Envelope("fnone", hash)); // a cópia local está danificada
                }
            }
            finally { link.ServeGate.Release(); }
        }
        catch (Exception e) when (IsLinkFailure(e)) { link.Channel.Dispose(); }
        finally
        {
            Interlocked.Decrement(ref _uploads);
            lock (link.Serving) link.Serving.Remove(hash);
        }
    }
}
