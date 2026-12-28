using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using EzProtec.Core;
using Xunit;

namespace EzProtec.Tests;

public sealed class GroupAndFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ezprotec-tests-" + Guid.NewGuid().ToString("N"));
    private readonly List<ChatNode> _nodes = [];

    public void Dispose()
    {
        foreach (var node in _nodes) node.Dispose();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private (ChatStore Store, ChatNode Node, string Id) User(string name)
    {
        var store = ChatStore.Open(Path.Combine(_root, name), "1234");
        store.MyName = name;
        return (store, Start(store), store.Identity.Id);
    }

    private ChatNode Start(ChatStore store, int port = 0)
    {
        var node = new ChatNode(store);
        node.Start(port, false);
        _nodes.Add(node);
        return node;
    }

    private static async Task Connect(ChatNode a, ChatNode b, string idA, string idB)
    {
        await a.ConnectAsync(new IPEndPoint(IPAddress.Loopback, b.TcpPort));
        await Until(() => a.IsOnline(idB) && b.IsOnline(idA));
    }

    private static async Task Until(Func<bool> condition, int seconds = 20)
    {
        for (var i = 0; i < seconds * 20 && !condition(); i++) await Task.Delay(50);
        Assert.True(condition(), "condição não atingida a tempo");
    }

    [Fact]
    public async Task Grupo_entrega_a_todos_mesmo_com_o_dono_desligado()
    {
        var (sa, a, ida) = User("ana"); var (sb, b, idb) = User("beto"); var (sc, c, idc) = User("caio");
        await Connect(a, b, ida, idb);
        sa.Upsert(idc, "caio", null); // conhecido, mas off-line para a dona
        var id = a.CreateGroup("Projeto", [idb, idc]).Id;
        a.Send(id, "bem-vindos");
        await Until(() => sb.FindGroup(id) is not null && sb.Messages(id).Count == 1);
        Assert.Equal((ida, "bem-vindos"), (sb.Messages(id)[0].From, sb.Messages(id)[0].Text));
        Assert.Equal(1, sb.FindGroup(id)!.Unread);
        await Until(() => sa.Messages(id)[0].Waiting is [var only] && only == idc);
        Assert.False(sa.Messages(id)[0].Delivered);

        // A dona sai da rede; Beto repassa a lista assinada e Caio passa a conhecer o grupo.
        a.Dispose();
        await Until(() => !b.IsOnline(ida));
        await Connect(b, c, idb, idc);
        b.Send(id, "oi, caio");
        await Until(() => sc.Messages(id).Count == 1);
        Assert.Equal("Projeto", sc.FindGroup(id)!.Name);
        Assert.Equal("ana", sc.NameOf(ida, sc.FindGroup(id)));

        // Quando a dona volta, a mensagem guardada chega uma vez só.
        a = Start(sa);
        await Connect(a, c, ida, idc);
        await Until(() => sc.Messages(id).Count == 2 && sa.Messages(id)[0].Delivered);
        Assert.Equal(0, sa.CountWaiting(id));
        var reopened = ChatStore.Open(sa.Folder, "1234").Messages(id)[0];
        Assert.True(reopened.Delivered);
        Assert.Equal(2, reopened.To.Length);
    }

    [Fact]
    public async Task Sair_remover_e_voltar_ao_grupo()
    {
        var (sa, a, ida) = User("ana"); var (sb, b, idb) = User("beto");
        await Connect(a, b, ida, idb);
        var id = a.CreateGroup("G", [idb]).Id;
        await Until(() => sb.FindGroup(id) is not null);
        b.LeaveGroup(id);
        await Until(() => !sa.FindGroup(id)!.Has(idb));
        await Until(() => !sb.FindGroup(id)!.Has(idb)); // a dona confirmou a saída
        Assert.True(sb.FindGroup(id)!.Left);
        a.Send(id, "sozinha");
        a.UpdateGroup(id, "G2", [idb]);
        await Until(() => sb.IsActive(sb.FindGroup(id)!));
        Assert.Equal("G2", sb.FindGroup(id)!.Name);
        a.UpdateGroup(id, "G2", []);
        await Until(() => !sb.IsActive(sb.FindGroup(id)!));
        Assert.False(sb.FindGroup(id)!.Left); // removido: a conversa continua visível
        Assert.Throws<InvalidOperationException>(() => b.Send(id, "ainda estou aqui?"));
        Assert.Empty(sb.Messages(id));
    }

    [Fact]
    public void Lista_de_participantes_so_vale_assinada_pelo_dono_e_nunca_volta_atras()
    {
        var (sa, _, _) = User("ana"); var (sb, _, idb) = User("beto"); var (se, _, _) = User("eva");
        var group = sa.CreateGroup("G", [idb]);
        var first = group.Signed!;
        sa.UpdateGroup(group.Id, "Novo", [idb]);
        var second = group.Signed!;

        var forged = second with { Payload = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(second.Payload).Replace("Novo", "Fals")) };
        Assert.Null(sb.AcceptGroup(forged));
        // Eva assina com a própria chave um grupo que diz ser da Ana.
        var stolen = new SignedGroup(second.Payload, se.Identity.PublicKey, se.Identity.Sign([.. "ezchat v1 group"u8, .. second.Payload]));
        Assert.Null(sb.AcceptGroup(stolen));

        Assert.Equal(group.Id, sb.AcceptGroup(second));
        Assert.Null(sb.AcceptGroup(first));
        Assert.Equal("Novo", sb.FindGroup(group.Id)!.Name);
    }

    [Fact]
    public async Task Quem_nao_participa_nao_consegue_escrever_nem_baixar()
    {
        var (sa, a, ida) = User("ana"); var (sb, b, idb) = User("beto"); var (se, e, ide) = User("eva");
        await Connect(a, b, ida, idb); await Connect(a, e, ida, ide); await Connect(b, e, idb, ide);
        var id = a.CreateGroup("G", [idb]).Id;
        await a.SendFileAsync(id, () => new MemoryStream("segredo"u8.ToArray()), "s.txt");
        await Until(() => sb.Messages(id).Count == 1);
        // Eva sabe o Id do grupo e o SHA-256, e pede o arquivo como se participasse.
        var file = sb.Messages(id)[0].File!;
        var error = await e.DownloadAsync(id, new ChatMessage("x", false, "", 1) { From = ida, File = file });
        Assert.NotNull(error);
        Assert.False(se.HasFile(file));
        Assert.Null(await b.DownloadAsync(id, sb.Messages(id)[0]));
        Assert.True(sb.HasFile(file));
    }

    [Fact]
    public async Task Arquivo_chega_igual_e_fica_cifrado_no_disco()
    {
        var (sa, a, ida) = User("ana"); var (sb, b, idb) = User("beto");
        await Connect(a, b, ida, idb);
        var data = RandomNumberGenerator.GetBytes(3_000_001);
        "marca-secreta"u8.CopyTo(data);
        var progress = new List<int>();
        b.FileProgress += (_, p) => { lock (progress) progress.Add(p); };
        await a.SendFileAsync(idb, () => new MemoryStream(data), @"C:\pasta\relatório.pdf");
        await Until(() => sb.Messages(ida).Count == 1);
        var message = sb.Messages(ida)[0];
        Assert.Equal(("relatório.pdf", 3_000_001L, ""), (message.File!.Name, message.File.Size, message.Text));
        Assert.False(sb.HasFile(message.File)); // só baixa quando pedido
        Assert.Null(await b.DownloadAsync(ida, message));
        Assert.Equal(data, sb.ReadFile(message.File).SelectMany(c => c));
        Assert.Equal(100, progress[^1]);
        foreach (var path in Directory.GetFiles(_root, "*", SearchOption.AllDirectories))
            Assert.Equal(-1, File.ReadAllBytes(path).AsSpan().IndexOf("marca-secreta"u8));

        // Um byte alterado no disco é percebido, e a cópia danificada não é entregue.
        sb.ClearHistory(ida);
        Assert.False(sb.HasFile(message.File)); // apagar a conversa apaga o arquivo
        var stored = Directory.GetFiles(Path.Combine(_root, "ana", "arquivos")).Single();
        var raw = File.ReadAllBytes(stored); raw[100_000] ^= 1; File.WriteAllBytes(stored, raw);
        Assert.ThrowsAny<CryptographicException>(() => sa.ReadFile(message.File).Count());
        Assert.NotNull(await b.DownloadAsync(ida, message));
        Assert.False(sb.HasFile(message.File));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "beto", "arquivos")));
    }

    [Fact]
    public async Task Queda_no_meio_do_download_avisa_e_nao_deixa_sobras()
    {
        var (_, a, ida) = User("ana"); var (sb, b, idb) = User("beto");
        await Connect(a, b, ida, idb);
        await a.SendFileAsync(idb, () => new MemoryStream(new byte[60_000_000]), "grande.bin");
        await Until(() => sb.Messages(ida).Count == 1);
        var started = new TaskCompletionSource();
        b.FileProgress += (_, _) => started.TrySetResult();
        var download = b.DownloadAsync(ida, sb.Messages(ida)[0]);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(20));
        a.Dispose();
        Assert.NotNull(await download.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.False(b.Transferring);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "beto", "arquivos")));
    }

    [Theory]
    [InlineData(@"..\..\x.exe", "x.exe")]
    [InlineData("foto\u202Egpj.exe", "fotogpj.exe")]
    [InlineData("a:b?.txt", "a_b_.txt")]
    [InlineData("...", "arquivo")]
    public void Nome_de_arquivo_recebido_e_limpo(string name, string expected) => Assert.Equal(expected, Attachment.CleanName(name));
}
