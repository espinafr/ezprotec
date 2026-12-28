using System.IO;
using Xunit;

namespace EzChat.Tests;

public sealed class UpdaterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ezchat-tests-").FullName;
    private string At(string name) => Path.Combine(_dir, name);
    public void Dispose() => Directory.Delete(_dir, true);

    public UpdaterTests()
    {
        File.WriteAllText(At("novo.exe"), "novo");
        File.WriteAllText(At("EzChat.exe"), "antigo");
    }

    [Fact]
    public void Troca_o_arquivo_e_nao_deixa_sobras()
    {
        Updater.Replace(At("novo.exe"), At("EzChat.exe"), () => Assert.Equal("antigo", File.ReadAllText(At("EzChat.exe"))));
        Assert.Equal("novo", File.ReadAllText(At("EzChat.exe")));
        Assert.Equal(2, Directory.GetFiles(_dir).Length);
    }

    [Fact]
    public void Se_a_copia_falhar_o_programa_antigo_nem_e_fechado()
    {
        Assert.ThrowsAny<IOException>(() =>
            Updater.Replace(At("nao-existe.exe"), At("EzChat.exe"), () => Assert.Fail("não deveria fechar")));
        Assert.Equal("antigo", File.ReadAllText(At("EzChat.exe")));
    }

    [Theory]
    [InlineData("0.2.0.0", "0.1.0.0", true)]
    [InlineData("0.10.0.0", "0.9.0.0", true)]
    [InlineData("0.2.0.0", "0.2.0.0", false)]
    [InlineData("0.1.0.0", "0.2.0.0", false)]
    [InlineData("0.2.0.0", null, false)]
    public void So_atualiza_para_versao_mais_nova(string mine, string? other, bool expected) =>
        Assert.Equal(expected, Updater.IsNewer(new Version(mine), other is null ? null : new Version(other)));
}
