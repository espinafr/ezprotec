using System.Diagnostics;
using System.Drawing.Drawing2D;
using EzProtec.Core;
using EzProtec.Security;

namespace EzProtec.UI;

/// <summary>Partida de pong. Quem convidou joga na esquerda e calcula a bola; o convidado joga na direita.</summary>
internal sealed class PongForm : GuardedForm
{
    private const float KeySpeed = 620;

    private readonly ChatStore _store;
    private readonly string _id, _me, _opponent;
    private readonly bool _host;
    private readonly Func<PongPacket, Task> _send;
    private readonly PongGame _game = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    private readonly Stopwatch _clock = new();
    private readonly Font _big = new("Consolas", 48, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font _small = new("Segoe UI", 17, GraphicsUnit.Pixel);
    private readonly Font _title = new("Segoe UI", 26, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly StringFormat _center = new() { Alignment = StringAlignment.Center };

    private Task _lastSend = Task.CompletedTask;
    private bool _up, _down, _started, _resultSaved, _newRecord;
    private float _lastPaddleSent = -1;
    private int _peak, _best;
    private string? _ended;

    public string GameId { get; }
    /// <summary>Convite enviado e ainda sem resposta.</summary>
    public bool Waiting => !_started && _ended is null;
    public bool Finished => _ended is not null;
    public event Action<string>? Note;

    public PongForm(ChatStore store, string id, string gameId, bool host, Func<PongPacket, Task> send)
    {
        _store = store;
        _id = id;
        GameId = gameId;
        _host = host;
        _send = send;
        _me = store.MyName;
        _opponent = store.Find(id)?.Name ?? "Colega";
        _best = store.Find(id)?.PongBest ?? 0;
        Text = "EzProtec - Pong";
        ClientSize = new Size(640, 400);
        MinimumSize = new Size(360, 260);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.Black;
        DoubleBuffered = ResizeRedraw = true;
        _timer.Tick += (_, _) => Tick();
        if (!host) Start();
    }

    private float MyPaddle
    {
        get => _host ? _game.Left : _game.Right;
        set { if (_host) _game.Left = value; else _game.Right = value; }
    }

    private void Start()
    {
        _started = true;
        _clock.Restart();
        _timer.Start();
        Invalidate();
    }

    public void OnPacket(PongPacket packet)
    {
        if (Finished) return;
        switch (packet.Action)
        {
            case "accept" when _host && !_started:
                Start();
                break;
            case "paddle" when _host && packet.Data is [var y] && float.IsFinite(y):
                _game.Right = y;
                break;
            case "again" when _host && _game.Winner != 0:
                _game.Reset();
                break;
            case "state" when !_host && _game.Apply(packet.Data):
                Observe();
                break;
            case "leave":
                End(_started ? $"{_opponent} saiu do jogo." : $"{_opponent} não aceitou o convite.");
                break;
        }
    }

    /// <summary>Encerra a partida, mas deixa a janela aberta com o motivo.</summary>
    public void End(string reason)
    {
        if (Finished) return;
        _ended = reason;
        _timer.Stop();
        SaveRally();
        Invalidate();
    }

    private void Tick()
    {
        var seconds = (float)_clock.Elapsed.TotalSeconds;
        _clock.Restart();
        if (_up != _down) MyPaddle += (_down ? 1 : -1) * KeySpeed * Math.Min(seconds, 0.05f);

        if (_host) { _game.Step(seconds); Observe(); }
        else _game.Coast(seconds);

        // Cada pacote traz o estado inteiro: se a rede atrasar, pula quadros em vez de enfileirar.
        if (_lastSend.IsCompleted)
        {
            if (_host) _lastSend = _send(new PongPacket(GameId, "state", _game.ToState()));
            else if (_lastPaddleSent != MyPaddle)
                _lastSend = _send(new PongPacket(GameId, "paddle", [_lastPaddleSent = MyPaddle]));
        }
        Invalidate();
    }

    /// <summary>Acompanha recorde e resultado, igual nos dois lados.</summary>
    private void Observe()
    {
        if (_game.Rally > 0)
        {
            if (_peak == 0) _newRecord = false;
            _peak = Math.Max(_peak, _game.Rally);
        }
        else SaveRally();

        if (_game.Winner == 0) { _resultSaved = false; return; }
        if (_resultSaved) return;
        _resultSaved = true;
        var won = _game.Winner == (_host ? -1 : 1);
        _store.AddPongResult(_id, won);
        var (mine, theirs) = _host ? (_game.ScoreLeft, _game.ScoreRight) : (_game.ScoreRight, _game.ScoreLeft);
        Note?.Invoke($"Pong: {(won ? _me : _opponent)} venceu por {Math.Max(mine, theirs)} a {Math.Min(mine, theirs)}.");
    }

    private void SaveRally()
    {
        var rally = _peak;
        _peak = 0;
        if (rally <= _best) return;
        _best = rally;
        _newRecord = true;
        _store.SavePongBest(_id, rally);
        Note?.Invoke($"Pong: novo recorde com {_opponent}, troca de {Hits(rally)}!");
    }

    public static string Hits(int count) => count == 1 ? "1 rebatida" : $"{count} rebatidas";

    private void PlayAgain()
    {
        if (!_started || Finished || _game.Winner == 0) return;
        if (_host) _game.Reset();
        else _ = _send(new PongPacket(GameId, "again"));
    }

    // ---------- Controles ----------

    protected override void OnPreviewKeyDown(PreviewKeyDownEventArgs e)
    {
        if (e.KeyCode is Keys.Up or Keys.Down) e.IsInputKey = true;
        base.OnPreviewKeyDown(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Up or Keys.W) _up = true;
        else if (e.KeyCode is Keys.Down or Keys.S) _down = true;
        else if (e.KeyCode == Keys.Space) PlayAgain();
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.KeyCode is Keys.Up or Keys.W) _up = false;
        else if (e.KeyCode is Keys.Down or Keys.S) _down = false;
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        _up = _down = false;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var (scale, _, top) = Layout2D();
        MyPaddle = (e.Y - top) / scale;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (!Finished) _ = _send(new PongPacket(GameId, "leave"));
        End("");
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); _big.Dispose(); _small.Dispose(); _title.Dispose(); _center.Dispose(); }
        base.Dispose(disposing);
    }

    // ---------- Desenho ----------

    private (float Scale, float Left, float Top) Layout2D()
    {
        var scale = Math.Max(0.01f, Math.Min(ClientSize.Width / PongGame.Width, ClientSize.Height / PongGame.Height));
        return (scale, (ClientSize.Width - PongGame.Width * scale) / 2, (ClientSize.Height - PongGame.Height * scale) / 2);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Guard == GuardLevel.None) return;
        var g = e.Graphics;
        var (scale, left, top) = Layout2D();
        g.TranslateTransform(left, top);
        g.ScaleTransform(scale, scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        const float w = PongGame.Width, h = PongGame.Height, middle = w / 2;

        using (var line = new Pen(Color.FromArgb(90, 90, 90), 3) { DashPattern = [4, 4] }) g.DrawLine(line, middle, 0, middle, h);
        using (var border = new Pen(Color.FromArgb(90, 90, 90), 2)) g.DrawRectangle(border, 1, 1, w - 2, h - 2);

        var (leftName, rightName) = _host ? (_me, _opponent) : (_opponent, _me);
        void Text(string text, Font font, Brush brush, float x, float y, float width) =>
            g.DrawString(text, font, brush, new RectangleF(x - width / 2, y, width, font.Height * 1.3f), _center);
        Text(leftName, _small, Brushes.Silver, w / 4, 12, middle - 20);
        Text(rightName, _small, Brushes.Silver, w * 3 / 4, 12, middle - 20);
        Text(_game.ScoreLeft.ToString(), _big, Brushes.White, w / 4, 36, 200);
        Text(_game.ScoreRight.ToString(), _big, Brushes.White, w * 3 / 4, 36, 200);
        Text($"Rebatidas: {_game.Rally}", _small, Brushes.Silver, w / 4, h - 34, middle - 20);
        Text(_newRecord ? $"Novo recorde: {_best}!" : $"Recorde: {_best}", _small,
            _newRecord ? Brushes.Gold : Brushes.Silver, w * 3 / 4, h - 34, middle - 20);

        void Paddle(float x, float y, bool mine) => g.FillRectangle(mine ? Brushes.DeepSkyBlue : Brushes.White,
            x, y - PongGame.PaddleHeight / 2, PongGame.PaddleWidth, PongGame.PaddleHeight);
        Paddle(PongGame.Margin, _game.Left, _host);
        Paddle(w - PongGame.Margin - PongGame.PaddleWidth, _game.Right, !_host);

        string? title = null, hint = null;
        if (_ended is not null) (title, hint) = (_ended, "Para jogar de novo, use /pong na conversa.");
        else if (!_started) (title, hint) = ($"Esperando {_opponent} aceitar...", "Se o convite não aparecer lá, atualize o EzProtec do colega.");
        else if (_game.Winner != 0)
            (title, hint) = (_game.Winner == (_host ? -1 : 1) ? "Você venceu!" : $"{_opponent} venceu!", "Espaço para jogar de novo");
        else if (_game is { Hold: > 0, ScoreLeft: 0, ScoreRight: 0 })
            (title, hint) = ("Prepare-se", "Sua raquete é a azul. Use o mouse ou as setas.");

        if (_started && _game.Winner == 0 && _ended is null)
            g.FillRectangle(Brushes.White, _game.X - PongGame.BallSize / 2, _game.Y - PongGame.BallSize / 2, PongGame.BallSize, PongGame.BallSize);
        if (title is null) return;
        using var shade = new SolidBrush(Color.FromArgb(215, 0, 0, 0));
        g.FillRectangle(shade, 60, h / 2 - 105, w - 120, 85);
        Text(title, _title, Brushes.White, middle, h / 2 - 98, w - 130);
        Text(hint!, _small, Brushes.Silver, middle, h / 2 - 56, w - 130);
    }
}
