using EzChat.Core;
using EzChat.Security;

namespace EzChat.UI;

/// <summary>Conversa com um contato.</summary>
internal sealed class ChatForm : GuardedForm
{
    private const int HistoryShown = 500;

    private readonly ChatStore _store;
    private readonly ChatNode _node;
    private readonly string _id;
    private readonly HashSet<string> _shown = [];

    private readonly Label _name = new() { AutoSize = true, Location = new Point(8, 6) };
    private readonly LinkLabel _notice = new() { AutoSize = true, Location = new Point(8, 28) };
    private readonly RichTextBox _history = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, BackColor = SystemColors.Window, BorderStyle = BorderStyle.None,
        DetectUrls = false, TabStop = false, ScrollBars = RichTextBoxScrollBars.Vertical,
    };
    private readonly TextBox _input = new()
    {
        Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, MaxLength = ChatNode.MaxText,
    };
    private readonly Button _send = new() { Dock = DockStyle.Right, Width = 75, Text = "&Enviar", UseVisualStyleBackColor = true };
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };

    public event Action? ContactEdited;

    public ChatForm(ChatStore store, ChatNode node, string id)
    {
        _store = store;
        _node = node;
        _id = id;
        // O título aparece na barra de tarefas, que pode ser capturada; por isso não leva o nome.
        Text = "EzChat - Conversa";
        ClientSize = new Size(380, 400);
        MinimumSize = new Size(280, 260);
        StartPosition = FormStartPosition.WindowsDefaultLocation;

        var header = new Panel { Dock = DockStyle.Top, Height = 50 };
        _name.Font = new Font(Font, FontStyle.Bold);
        header.Controls.AddRange([_name, _notice]);
        _notice.LinkClicked += (_, _) =>
        {
            if (_store.Find(_id) is { } c && Dialogs.Verify(this, _store, c)) ContactEdited?.Invoke();
        };

        var historyFrame = new Panel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.Fixed3D };
        historyFrame.Controls.Add(_history);
        var menu = new ContextMenuStrip();
        menu.Items.Add("Copiar", null, (_, _) => _history.Copy());
        menu.Opening += (_, e) => e.Cancel = _history.SelectionLength == 0;
        ScreenGuard.Protect(menu);
        _history.ContextMenuStrip = menu;

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 64, Padding = new Padding(0, 4, 0, 0) };
        bottom.Controls.AddRange([_input, _send]);
        var status = new StatusStrip();
        status.Items.Add(_status);
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6, 0, 6, 4) };
        body.Controls.AddRange([historyFrame, bottom]);
        Controls.AddRange([body, header, status]);

        _send.Click += (_, _) => SendInput();
        _input.KeyDown += (_, e) =>
        {
            // Enter envia; Shift+Enter quebra a linha.
            if (e.KeyCode != Keys.Enter || e.Shift) return;
            e.SuppressKeyPress = true;
            SendInput();
        };
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        LoadHistory();
        RefreshStatus();
        ActiveControl = _input;
    }

    private void SendInput()
    {
        var text = _input.Text.Trim();
        if (text == "") return;
        _node.Send(_id, text); // se a gravação falhar, o texto continua na caixa
        _input.Clear();
        RefreshStatus();
    }

    public void LoadHistory()
    {
        _shown.Clear();
        _history.Clear();
        var messages = _store.Messages(_id);
        if (messages.Count > HistoryShown)
            Write($"Mostrando as últimas {HistoryShown} mensagens.\n", SystemColors.GrayText, FontStyle.Italic, 0);
        foreach (var message in messages.TakeLast(HistoryShown)) Append(message);
        RefreshStatus();
    }

    public void Append(ChatMessage message)
    {
        if (!_shown.Add((message.Mine ? ">" : "<") + message.Id)) return;
        var time = DateTimeOffset.FromUnixTimeMilliseconds(message.Ts).LocalDateTime;
        var when = time.ToString(time.Date == DateTime.Today ? "HH:mm" : "dd/MM/yyyy HH:mm");
        var who = message.Mine ? _store.MyName : _store.Find(_id)?.Name;
        // O recuo do texto impede que uma mensagem com quebras de linha imite o cabeçalho de outra.
        Write($"{who} ({when}):\n", message.Mine ? Color.FromArgb(0, 84, 166) : Color.FromArgb(170, 40, 30), FontStyle.Bold, 0);
        Write(message.Text.ReplaceLineEndings("\n") + "\n", SystemColors.WindowText, FontStyle.Regular, 12);
        _history.SelectionStart = _history.TextLength;
        _history.ScrollToCaret();
        RefreshStatus();
    }

    private void Write(string text, Color color, FontStyle style, int indent)
    {
        _history.Select(_history.TextLength, 0);
        _history.SelectionIndent = LogicalToDeviceUnits(indent);
        _history.SelectionColor = color;
        _history.SelectionFont = new Font(Font, style);
        _history.SelectedText = text;
    }

    public void RefreshStatus()
    {
        if (_store.Find(_id) is not { } contact) return;
        var online = _node.IsOnline(_id);
        _name.Text = $"{contact.Name} - {(online ? "on-line" : "off-line")}";

        var sameName = _store.Contacts.Any(c => c.Id != _id && c.Name.Equals(contact.Name, StringComparison.CurrentCultureIgnoreCase));
        _notice.Text = contact.Verified ? "Identidade verificada"
            : sameName ? "Atenção: há outra pessoa com este nome. Verificar"
            : contact.Added ? "Identidade não verificada. Verificar" : "Não está nos seus contatos. Verificar identidade";
        _notice.LinkColor = contact.Verified ? Color.DarkGreen : sameName ? Color.Firebrick : SystemColors.HotTrack;

        var waiting = _store.Messages(_id).Count(m => m.Mine && !m.Delivered);
        _status.Text = waiting == 0 ? "Criptografia de ponta a ponta"
            : (waiting == 1 ? "1 mensagem aguardando entrega" : $"{waiting} mensagens aguardando entrega")
              + (online ? "" : " (vai quando a pessoa entrar)");
    }
}
