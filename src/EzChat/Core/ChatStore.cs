using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EzChat.Core;

public sealed class Contact
{
    public string Id { get; set; } = "";
    /// <summary>Falso para quem só foi visto na rede e ainda não foi adicionado pelo usuário.</summary>
    public bool Added { get; set; }
    public string Name { get; set; } = "";
    public bool Verified { get; set; }
    public int Unread { get; set; }
    /// <summary>Endereço "ip:porta" digitado pelo usuário, para redes sem broadcast entre si.</summary>
    public string? ManualEndpoint { get; set; }

    /// <summary>Maior sequência de rebatidas no pong com este contato.</summary>
    public int PongBest { get; set; }
    public int PongWins { get; set; }
    public int PongLosses { get; set; }
}

public sealed record ChatMessage(string Id, bool Mine, string Text, long Ts)
{
    public bool Delivered { get; set; }
}

/// <summary>
/// Perfil local. A identidade e a chave de armazenamento ficam protegidas pelo DPAPI
/// (só a conta do Windows que as criou abre); contatos e histórico usam AES-256-GCM.
/// </summary>
public sealed class ChatStore
{
    private const int MaxContacts = 1000;
    private static readonly byte[] Entropy = "EzChat identity v1"u8.ToArray();

    internal sealed class KeyFile { public byte[] Identity { get; set; } = []; public byte[] Storage { get; set; } = []; }
    internal sealed class State { public string MyName { get; set; } = ""; public bool Notifications { get; set; } public List<Contact> Contacts { get; set; } = []; }
    internal sealed record Record(string Kind, string Id, bool Mine = false, string Text = "", long Ts = 0);

    private readonly Lock _gate = new();
    private readonly string _dir;
    private readonly AesGcm _aes;
    private readonly State _state;
    private readonly Dictionary<string, List<ChatMessage>> _history = [];

    public Identity Identity { get; }
    public string Folder => _dir;

    private ChatStore(string dir, KeyFile keys)
    {
        _dir = dir;
        Identity = Identity.FromPkcs8(keys.Identity);
        _aes = new AesGcm(keys.Storage, 16);
        var path = StatePath;
        _state = File.Exists(path)
            ? JsonSerializer.Deserialize(Open(File.ReadAllBytes(path), "state"), AppJson.Default.State)!
            : new State();
    }

    private string StatePath => Path.Combine(_dir, "contatos.dat");
    private string HistoryPath(string contactId) => Path.Combine(_dir, "historico", contactId + ".dat");

    public static ChatStore Open(string dir)
    {
        Directory.CreateDirectory(Path.Combine(dir, "historico"));
        var path = Path.Combine(dir, "identidade.bin");
        KeyFile keys;
        if (File.Exists(path))
        {
            // Se falhar, lança: nunca sobrescrever a identidade existente.
            var json = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
            keys = JsonSerializer.Deserialize(json, AppJson.Default.KeyFile)!;
        }
        else
        {
            using var identity = Identity.Create();
            keys = new KeyFile { Identity = identity.ExportPkcs8(), Storage = RandomNumberGenerator.GetBytes(32) };
            WriteAtomic(path, ProtectedData.Protect(
                JsonSerializer.SerializeToUtf8Bytes(keys, AppJson.Default.KeyFile), Entropy, DataProtectionScope.CurrentUser));
        }
        return new ChatStore(dir, keys);
    }

    public string MyName
    {
        get { lock (_gate) return _state.MyName; }
        set { lock (_gate) { _state.MyName = CleanName(value); SaveState(); } }
    }

    /// <summary>Notificações do Windows; desligadas por padrão porque aparecem em capturas de tela.</summary>
    public bool Notifications
    {
        get { lock (_gate) return _state.Notifications; }
        set { lock (_gate) { _state.Notifications = value; SaveState(); } }
    }

    public List<Contact> Contacts { get { lock (_gate) return [.. _state.Contacts]; } }

    public Contact? Find(string id) { lock (_gate) return _state.Contacts.Find(c => c.Id == id); }

    /// <summary>Cria ou atualiza o contato. Retorna false se o limite de contatos foi atingido.</summary>
    public bool Upsert(string id, string name, string? manualEndpoint)
    {
        lock (_gate)
        {
            var contact = _state.Contacts.Find(c => c.Id == id);
            if (contact is null)
            {
                if (_state.Contacts.Count >= MaxContacts) return false;
                _state.Contacts.Add(contact = new Contact { Id = id });
            }
            name = CleanName(name);
            contact.Name = name.Length > 0 ? name : "Sem nome";
            if (manualEndpoint is not null) { contact.ManualEndpoint = manualEndpoint; contact.Added = true; }
            SaveState();
            return true;
        }
    }

    public void SetVerified(string id, bool verified) => Change(id, c => c.Verified = verified);
    public void AddContact(string id) => Change(id, c => c.Added = true);
    public void RemoveContact(string id) => Change(id, c => { c.Added = false; c.ManualEndpoint = null; });
    public void SavePongBest(string id, int rally) => Change(id, c => c.PongBest = Math.Max(c.PongBest, rally));
    public void AddPongResult(string id, bool won) => Change(id, c => { if (won) c.PongWins++; else c.PongLosses++; });
    public void MarkRead(string id) => Change(id, c => c.Unread = 0);

    private void Change(string id, Action<Contact> change)
    {
        lock (_gate)
        {
            if (_state.Contacts.Find(c => c.Id == id) is not { } contact) return;
            change(contact);
            SaveState();
        }
    }

    public List<ChatMessage> Messages(string id) { lock (_gate) return [.. Load(id)]; }

    /// <summary>Grava a mensagem em disco. Retorna false se ela já existia (reenvio).</summary>
    public bool Add(string contactId, ChatMessage message)
    {
        lock (_gate)
        {
            var list = Load(contactId);
            if (list.Exists(m => m.Id == message.Id && m.Mine == message.Mine)) return false;
            Append(contactId, new Record("msg", message.Id, message.Mine, message.Text, message.Ts));
            list.Add(message);
            if (!message.Mine) Change(contactId, c => c.Unread++);
            return true;
        }
    }

    public bool MarkDelivered(string contactId, string messageId)
    {
        lock (_gate)
        {
            var message = Load(contactId).Find(m => m.Mine && m.Id == messageId);
            if (message is null || message.Delivered) return false;
            Append(contactId, new Record("ack", messageId));
            message.Delivered = true;
            return true;
        }
    }

    public void ClearHistory(string contactId)
    {
        lock (_gate)
        {
            File.Delete(HistoryPath(contactId));
            _history[contactId] = [];
            Change(contactId, c => c.Unread = 0);
        }
    }

    private List<ChatMessage> Load(string id)
    {
        if (_history.TryGetValue(id, out var list)) return list;
        list = [];
        var path = HistoryPath(id);
        if (File.Exists(path))
        {
            var data = File.ReadAllBytes(path);
            var pos = 0;
            try
            {
                while (pos < data.Length)
                {
                    var length = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos));
                    var record = JsonSerializer.Deserialize(
                        Open(data.AsSpan(pos + 4, length).ToArray(), id), AppJson.Default.Record)!;
                    if (record.Kind == "msg")
                        list.Add(new ChatMessage(record.Id, record.Mine, record.Text, record.Ts));
                    else if (list.Find(m => m.Mine && m.Id == record.Id) is { } acked)
                        acked.Delivered = true;
                    pos += 4 + length;
                }
            }
            catch (Exception e) when (e is ArgumentException or CryptographicException or JsonException)
            {
                // Fim truncado (queda de energia) ou corrompido: guarda uma cópia e segue do último registro bom.
                File.Copy(path, $"{path}.corrompido-{DateTime.Now:yyyyMMddHHmmss}", true);
                using var file = File.OpenWrite(path);
                file.SetLength(pos);
            }
        }
        return _history[id] = list;
    }

    private void Append(string id, Record record)
    {
        var box = Seal(JsonSerializer.SerializeToUtf8Bytes(record, AppJson.Default.Record), id);
        var entry = new byte[4 + box.Length];
        BinaryPrimitives.WriteInt32LittleEndian(entry, box.Length);
        box.CopyTo(entry, 4);
        using var file = new FileStream(HistoryPath(id), FileMode.Append, FileAccess.Write);
        file.Write(entry);
        file.Flush(true);
    }

    private void SaveState() => WriteAtomic(StatePath, Seal(JsonSerializer.SerializeToUtf8Bytes(_state, AppJson.Default.State), "state"));

    private static void WriteAtomic(string path, byte[] data)
    {
        using (var file = File.Create(path + ".tmp")) { file.Write(data); file.Flush(true); }
        File.Move(path + ".tmp", path, true);
    }

    // Formato: nonce (12) | tag (16) | texto cifrado. O contexto impede trocar um arquivo por outro.
    private byte[] Seal(byte[] plaintext, string context)
    {
        var box = new byte[28 + plaintext.Length];
        RandomNumberGenerator.Fill(box.AsSpan(0, 12));
        _aes.Encrypt(box.AsSpan(0, 12), plaintext, box.AsSpan(28), box.AsSpan(12, 16), Encoding.UTF8.GetBytes(context));
        return box;
    }

    private byte[] Open(byte[] box, string context)
    {
        if (box.Length < 28) throw new CryptographicException("Registro inválido.");
        var plaintext = new byte[box.Length - 28];
        _aes.Decrypt(box.AsSpan(0, 12), box.AsSpan(28), box.AsSpan(12, 16), plaintext, Encoding.UTF8.GetBytes(context));
        return plaintext;
    }

    /// <summary>Remove controles e caracteres invisíveis, usados para imitar o nome de outra pessoa.</summary>
    public static string CleanName(string? name)
    {
        var clean = new StringBuilder();
        foreach (var rune in (name ?? "").EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is System.Globalization.UnicodeCategory.Control
                or System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.PrivateUse
                or System.Globalization.UnicodeCategory.OtherNotAssigned) continue;
            if (clean.Length + rune.Utf16SequenceLength > 40) break;
            clean.Append(rune);
        }
        return clean.ToString().Trim();
    }
}

// Serialização gerada na compilação: dispensa reflexão e permite o executável nativo.
[JsonSerializable(typeof(ChatStore.KeyFile))]
[JsonSerializable(typeof(ChatStore.State))]
[JsonSerializable(typeof(ChatStore.Record))]
[JsonSerializable(typeof(ChatNode.Envelope))]
internal sealed partial class AppJson : JsonSerializerContext;
