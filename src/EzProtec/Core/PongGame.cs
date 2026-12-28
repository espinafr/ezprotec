namespace EzProtec.Core;

/// <summary>
/// Regras do pong, sem interface nem rede. Quem convidou é o lado esquerdo e roda <see cref="Step"/>;
/// o convidado só aplica os estados recebidos e, entre eles, estima a bola com <see cref="Coast"/>.
/// </summary>
public sealed class PongGame
{
    public const float Width = 800, Height = 500, PaddleHeight = 90, PaddleWidth = 12, Margin = 24, BallSize = 12;
    public const int WinScore = 7;
    private const float FirstSpeed = 380, MaxSpeed = 1000, MaxStep = 0.05f;
    private const float LeftPlane = Margin + PaddleWidth + BallSize / 2, RightPlane = Width - LeftPlane;

    private readonly Random _random;
    private float _left = Height / 2, _right = Height / 2;

    public float X { get; private set; }
    public float Y { get; private set; }
    public float VelocityX { get; private set; }
    public float VelocityY { get; private set; }
    /// <summary>Segundos até a bola sair do centro.</summary>
    public float Hold { get; private set; }
    public int ScoreLeft { get; private set; }
    public int ScoreRight { get; private set; }
    /// <summary>Rebatidas seguidas no ponto atual.</summary>
    public int Rally { get; private set; }

    /// <summary>Centro vertical de cada raquete.</summary>
    public float Left { get => _left; set => _left = ClampPaddle(value); }
    public float Right { get => _right; set => _right = ClampPaddle(value); }

    /// <summary>-1 esquerda venceu, 1 direita venceu, 0 em andamento.</summary>
    public int Winner => ScoreLeft >= WinScore ? -1 : ScoreRight >= WinScore ? 1 : 0;

    public PongGame(Random? random = null)
    {
        _random = random ?? Random.Shared;
        Reset();
    }

    public void Reset()
    {
        ScoreLeft = ScoreRight = 0;
        Serve(_random.Next(2) == 0 ? -1 : 1, 2f);
    }

    private void Serve(int direction, float hold)
    {
        Rally = 0;
        Hold = hold;
        (X, Y) = (Width / 2, Height / 2);
        var angle = (_random.NextSingle() - 0.5f) * 0.9f;
        (VelocityX, VelocityY) = (direction * FirstSpeed * MathF.Cos(angle), FirstSpeed * MathF.Sin(angle));
    }

    public void Step(float seconds)
    {
        if (Winner != 0) return;
        var before = X;
        if (!Move(seconds)) return;

        if (VelocityX < 0 && before >= LeftPlane && X < LeftPlane && Touches(Left)) Hit(Left, 1, LeftPlane);
        else if (VelocityX > 0 && before <= RightPlane && X > RightPlane && Touches(Right)) Hit(Right, -1, RightPlane);
        else if (X < -BallSize) { ScoreRight++; Serve(-1, 1f); }
        else if (X > Width + BallSize) { ScoreLeft++; Serve(1, 1f); }
    }

    /// <summary>Continua o movimento sem decidir rebatidas nem pontos.</summary>
    public void Coast(float seconds)
    {
        if (Winner == 0) Move(seconds);
    }

    private bool Move(float seconds)
    {
        seconds = Math.Clamp(seconds, 0, MaxStep);
        if (Hold > 0) { Hold = Math.Max(0, Hold - seconds); return false; }
        X += VelocityX * seconds;
        Y += VelocityY * seconds;
        const float top = BallSize / 2, bottom = Height - BallSize / 2;
        if (Y < top) { Y = 2 * top - Y; VelocityY = MathF.Abs(VelocityY); }
        else if (Y > bottom) { Y = 2 * bottom - Y; VelocityY = -MathF.Abs(VelocityY); }
        return true;
    }

    private bool Touches(float paddle) => MathF.Abs(Y - paddle) <= (PaddleHeight + BallSize) / 2;

    // Longe do centro da raquete a bola sai mais inclinada; cada rebatida acelera 5%.
    private void Hit(float paddle, int direction, float plane)
    {
        Rally++;
        var speed = Math.Min(MaxSpeed, FirstSpeed * MathF.Pow(1.05f, Rally));
        var angle = Math.Clamp((Y - paddle) / (PaddleHeight / 2), -1, 1) * 0.95f;
        X = plane;
        (VelocityX, VelocityY) = (direction * speed * MathF.Cos(angle), speed * MathF.Sin(angle));
    }

    public float[] ToState() => [X, Y, VelocityX, VelocityY, Hold, Left, ScoreLeft, ScoreRight, Rally];

    /// <summary>Aplica o estado enviado pelo outro lado, sem confiar nos limites dele.</summary>
    public bool Apply(float[]? s)
    {
        if (s is not { Length: 9 } || !Array.TrueForAll(s, float.IsFinite)) return false;
        X = Math.Clamp(s[0], -2 * BallSize, Width + 2 * BallSize);
        Y = Math.Clamp(s[1], 0, Height);
        VelocityX = Math.Clamp(s[2], -MaxSpeed, MaxSpeed);
        VelocityY = Math.Clamp(s[3], -MaxSpeed, MaxSpeed);
        Hold = Math.Clamp(s[4], 0, 5);
        Left = s[5];
        ScoreLeft = (int)Math.Clamp(s[6], 0, WinScore);
        ScoreRight = (int)Math.Clamp(s[7], 0, WinScore);
        Rally = (int)Math.Clamp(s[8], 0, 100_000);
        return true;
    }

    private static float ClampPaddle(float y) => Math.Clamp(y, PaddleHeight / 2, Height - PaddleHeight / 2);
}
