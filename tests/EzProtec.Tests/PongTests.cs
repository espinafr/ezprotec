using EzProtec.Core;
using Xunit;

namespace EzProtec.Tests;

public sealed class PongTests
{
    private const float Frame = 1 / 60f;

    [Fact]
    public void Raquetes_que_seguem_a_bola_nunca_perdem_mesmo_na_velocidade_maxima()
    {
        var game = new PongGame(new Random(1));
        for (var i = 0; i < 60 * 120; i++)
        {
            game.Left = game.Right = game.Y + (i % 7 - 3) * 10; // rebate fora do centro, variando o ângulo
            game.Step(i % 10 == 0 ? 0.05f : Frame);             // com alguns quadros lentos
            Assert.InRange(game.Y, 0, PongGame.Height);
        }
        Assert.Equal((0, 0), (game.ScoreLeft, game.ScoreRight));
        Assert.True(game.Rally > 50);
    }

    [Fact]
    public void Quem_nao_defende_perde_de_7_e_da_para_recomecar()
    {
        var game = new PongGame(new Random(2));
        for (var i = 0; i < 60 * 300 && game.Winner == 0; i++)
        {
            game.Left = game.Y;
            game.Right = game.Y < 250 ? 500 : 0; // sempre longe da bola
            game.Step(Frame);
        }
        Assert.Equal((-1, PongGame.WinScore, 0, 0), (game.Winner, game.ScoreLeft, game.ScoreRight, game.Rally));
        game.Step(Frame);
        Assert.Equal(PongGame.WinScore, game.ScoreLeft);
        game.Reset();
        Assert.Equal((0, 0, 0), (game.Winner, game.ScoreLeft, game.ScoreRight));
    }

    [Fact]
    public void Estado_e_copiado_e_valores_absurdos_sao_contidos()
    {
        PongGame host = new(new Random(3)), guest = new();
        for (var i = 0; i < 200; i++) host.Step(Frame);
        host.Left = 123;
        Assert.True(guest.Apply(host.ToState()));
        Assert.Equal(host.ToState(), guest.ToState());

        Assert.False(guest.Apply(null));
        Assert.False(guest.Apply([1, 2]));
        Assert.False(guest.Apply([float.NaN, 0, 0, 0, 0, 0, 0, 0, 0]));
        Assert.True(guest.Apply([1e30f, -1e30f, 1e30f, 1e30f, 1e30f, 1e30f, 1e30f, -5, 1e30f]));
        Assert.InRange(guest.Left, 0, PongGame.Height);
        Assert.Equal(PongGame.WinScore, guest.ScoreLeft);
        Assert.Equal(0, guest.ScoreRight);
    }
}
