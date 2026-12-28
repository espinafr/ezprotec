using System.IO;
using System.Security.Cryptography;
using System.Text;
using EzProtec.Core;
using Xunit;

namespace EzProtec.Tests;

public sealed class VaultTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ezprotec-tests-" + Guid.NewGuid().ToString("N"));
    private static readonly string Peer = new('a', 64);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void So_abre_com_o_pin_certo_ou_a_chave_da_sessao()
    {
        Assert.Equal(VaultState.New, Vault.StateOf(_dir));
        var store = ChatStore.Open(_dir, "1234");
        store.MyName = "Alice";
        Assert.Equal(VaultState.Locked, Vault.StateOf(_dir));
        Assert.Throws<WrongPinException>(() => ChatStore.Open(_dir, "1235"));
        Assert.Throws<WrongPinException>(() => ChatStore.OpenWithKey(_dir, new byte[32]));
        Assert.Equal("Alice", ChatStore.OpenWithKey(_dir, store.UnlockKey).MyName);

        Assert.Throws<WrongPinException>(() => store.ChangePin("9999", "87654321"));
        Assert.False(store.IsPin("9999"));
        Assert.True(store.IsPin("1234"));
        store.ChangePin("1234", "87654321");
        Assert.Throws<WrongPinException>(() => ChatStore.Open(_dir, "1234"));
        Assert.Equal(store.Identity.Id, ChatStore.Open(_dir, "87654321").Identity.Id);
        Assert.Equal("Alice", ChatStore.OpenWithKey(_dir, store.UnlockKey).MyName);
    }

    [Fact]
    public void O_dpapi_sozinho_nao_revela_as_chaves()
    {
        var store = ChatStore.Open(_dir, "1234");
        var raw = ProtectedData.Unprotect(File.ReadAllBytes(Path.Combine(_dir, "identidade.bin")),
            "EzChat identity v1"u8.ToArray(), DataProtectionScope.CurrentUser);
        var json = Encoding.UTF8.GetString(raw);
        Assert.Contains("\"Identity\":\"\"", json);
        Assert.Contains("\"Storage\":\"\"", json);
        Assert.DoesNotContain(Convert.ToBase64String(store.UnlockKey), json);
    }

    [Fact]
    public void Perfil_sem_pin_da_versao_antiga_e_convertido_sem_perder_dados()
    {
        // Formato gravado até a 0.3.0: as duas chaves protegidas só pelo DPAPI.
        using var identity = Identity.Create();
        var storage = RandomNumberGenerator.GetBytes(32);
        Directory.CreateDirectory(Path.Combine(_dir, "historico"));
        File.WriteAllBytes(Path.Combine(_dir, "identidade.bin"), ProtectedData.Protect(Encoding.UTF8.GetBytes(
            $$"""{"Identity":"{{Convert.ToBase64String(identity.ExportPkcs8())}}","Storage":"{{Convert.ToBase64String(storage)}}"}"""),
            "EzChat identity v1"u8.ToArray(), DataProtectionScope.CurrentUser));
        using var aes = new AesGcm(storage, 16);
        byte[] Seal(string text, string context)
        {
            byte[] nonce = RandomNumberGenerator.GetBytes(12), plain = Encoding.UTF8.GetBytes(text), tag = new byte[16], cipher = new byte[plain.Length];
            aes.Encrypt(nonce, plain, cipher, tag, Encoding.UTF8.GetBytes(context));
            return [.. nonce, .. tag, .. cipher];
        }
        File.WriteAllBytes(Path.Combine(_dir, "contatos.dat"), Seal(
            $$"""{"MyName":"Alice","Notifications":false,"Contacts":[{"Id":"{{Peer}}","Added":true,"Name":"Bob","Verified":true,"Unread":2}]}""", "state"));
        var record = Seal("""{"Kind":"msg","Id":"1","Mine":false,"Text":"antiga","Ts":5}""", Peer);
        File.WriteAllBytes(Path.Combine(_dir, "historico", Peer + ".dat"), [.. BitConverter.GetBytes(record.Length), .. record]);

        Assert.Equal(VaultState.NoPin, Vault.StateOf(_dir));
        ChatStore.Open(_dir, "4321");
        Assert.Equal(VaultState.Locked, Vault.StateOf(_dir));
        Assert.Throws<WrongPinException>(() => ChatStore.Open(_dir, "1111"));
        var store = ChatStore.Open(_dir, "4321");
        Assert.Equal((identity.Id, "Alice", true), (store.Identity.Id, store.MyName, store.Notifications));
        Assert.True(store.Find(Peer)!.Verified);
        Assert.Equal("antiga", Assert.Single(store.Messages(Peer)).Text);
    }

    [Fact]
    public void Redefinir_apaga_tudo_e_comeca_do_zero()
    {
        var store = ChatStore.Open(_dir, "1234");
        store.Upsert(Peer, "Bob", null);
        store.Add(Peer, new ChatMessage("1", true, "oi", 1));
        store.Import(new MemoryStream([1, 2, 3]), "a.bin");
        Vault.Erase(_dir);
        Assert.Equal(VaultState.New, Vault.StateOf(_dir));
        Assert.Empty(Directory.GetFiles(_dir, "*", SearchOption.AllDirectories));
        var again = ChatStore.Open(_dir, "5678");
        Assert.NotEqual(store.Identity.Id, again.Identity.Id);
        Assert.Empty(again.Contacts);
    }

    [Theory]
    [InlineData("123", false)]
    [InlineData("1234", true)]
    [InlineData("12345678", true)]
    [InlineData("123456789", false)]
    [InlineData("12a4", false)]
    [InlineData("١٢٣٤", false)]
    public void Pin_tem_de_4_a_8_digitos(string pin, bool ok) => Assert.Equal(ok, Vault.IsValidPin(pin));
}
