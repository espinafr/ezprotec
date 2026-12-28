using System.IO;
using EzProtec.Core;
using Xunit;

namespace EzProtec.Tests;

public sealed class ClockAndAddressTests
{
    private static readonly DateTime Real = new(2026, 12, 28, 14, 15, 0, DateTimeKind.Utc);
    private static readonly DateTime Fake = new(2026, 12, 28, 22, 0, 0, DateTimeKind.Utc);
    private static readonly ClockState State = new(Real, Fake, 50_000, "7");

    [Fact]
    public void Volta_para_a_hora_original_mais_o_tempo_que_passou()
    {
        // O relógio falso é ignorado: aqui alguém o mexeu no meio do caminho.
        Assert.Equal(Real.AddMinutes(10), State.RealNow(new DateTime(2030, 1, 1), 50_000 + 600_000, "7"));
    }

    [Fact]
    public void Depois_de_reiniciar_o_windows_desconta_a_diferenca() =>
        Assert.Equal(Real.AddHours(3), State.RealNow(Fake.AddHours(3), 60_000, "8"));

    [Fact]
    public void Estado_salvo_e_lido_igual_e_lixo_e_recusado()
    {
        Assert.Equal(State, ClockState.Parse(State.Serialize()));
        Assert.Null(ClockState.Parse(""));
        Assert.Null(ClockState.Parse("1|2|x|7"));
        Assert.Null(ClockState.Parse("-5|2|3|7"));
    }

    [Fact]
    public async Task Sem_administrador_o_auxiliar_recusa_e_nada_muda()
    {
        if (Environment.IsPrivilegedProcess) return; // aí mudaria o relógio de verdade
        var dir = Directory.CreateTempSubdirectory("ezprotec-tests-");
        try
        {
            using var clock = new ClockSwitch(dir.FullName, Path.Combine(AppContext.BaseDirectory, "EzProtec.exe"));
            var error = await clock.ToggleAsync();
            Assert.NotNull(error);
            Assert.False(clock.IsOn);
            Assert.Contains(new System.ComponentModel.Win32Exception(1314).Message, error); // privilégio que falta
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("exemplo.com.br", "https://exemplo.com.br/")]
    [InlineData("exemplo.com/a?b=1", "https://exemplo.com/a?b=1")]
    [InlineData("http://exemplo.com", "http://exemplo.com/")]
    [InlineData("localhost:3000/x", "http://localhost:3000/x")]
    [InlineData("192.168.0.10:8080", "http://192.168.0.10:8080/")]
    [InlineData("previsão do tempo", "https://www.google.com/search?q=previs%C3%A3o%20do%20tempo")]
    [InlineData("123", "https://www.google.com/search?q=123")]
    [InlineData("javascript:alert(1)", "https://www.google.com/search?q=javascript%3Aalert%281%29")]
    [InlineData("file:///C:/x.txt", "https://www.google.com/search?q=file%3A%2F%2F%2FC%3A%2Fx.txt")]
    public void Endereco_digitado(string typed, string url) => Assert.Equal(url, AddressBar.ToUrl(typed));
}
