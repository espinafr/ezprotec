using EzProtec.Core;
using EzProtec.Security;

namespace EzProtec.UI;

/// <summary>Conversa com um contato ou grupo.</summary>
internal sealed partial class ChatForm : GuardedForm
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
    private readonly Button _attach = new() { Dock = DockStyle.Right, Width = 75, Text = "&Anexar...", UseVisualStyleBackColor = true };
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };

    private readonly FlowLayoutPanel _invite = new()
    {
        Dock = DockStyle.Top, AutoSize = true, Visible = false, BackColor = SystemColors.Info, Padding = new Padding(2),
    };
    private readonly Label _inviteText = new() { AutoSize = true, Margin = new Padding(4, 8, 8, 0), ForeColor = SystemColors.InfoText };
    private readonly (string Name, string Help, Action Run)[] _commands;

    public event Action? ContactEdited;
    public event Action? GroupClicked;
    public event Action? UpdateRequested;
    public event Action? PongRequested;
    public event Action<bool>? InviteAnswered;

    public ChatForm(ChatStore store, ChatNode node, string id)
    {
        _store = store;
        _node = node;
        _id = id;
        _commands =
        [
            ("ajuda", "mostra esta lista", ShowHelp),
            ("recorde", "mostra os recordes do pong", ShowRecords),
            ("atualizar", "procura uma versão nova do EzProtec", () => UpdateRequested?.Invoke()),
        ];
        if (!IsGroup) _commands =
        [
            .. _commands,
            ("pong", "convida para uma partida de ping-pong", RequestPong),
            ("verificar", "abre o código de segurança", Verify),
        ];
        // O título aparece na barra de tarefas, que pode ser capturada; por isso não leva o nome.
        Text = "EzProtec - Conversa";
        ClientSize = new Size(380, 400);
        MinimumSize = new Size(280, 260);
        StartPosition = FormStartPosition.WindowsDefaultLocation;

        var header = new Panel { Dock = DockStyle.Top, Height = 50 };
        _name.Font = new Font(Font, FontStyle.Bold);
        header.Controls.AddRange([_name, _notice]);
        _notice.LinkClicked += (_, _) => { if (IsGroup) GroupClicked?.Invoke(); else Verify(); };
        _history.LinkClicked += (_, e) => OnLink(e);
        _attach.Click += (_, _) => PickFiles();

        var historyFrame = new Panel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.Fixed3D };
        historyFrame.Controls.Add(_history);
        var menu = new ContextMenuStrip();
        menu.Items.Add("Copiar", null, (_, _) => _history.Copy());
        menu.Opening += (_, e) => e.Cancel = _history.SelectionLength == 0;
        ScreenGuard.Protect(menu);
        _history.ContextMenuStrip = menu;

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 64, Padding = new Padding(0, 4, 0, 0) };
        bottom.Controls.AddRange([_input, _attach, _send]);
        var status = new StatusStrip();
        status.Items.Add(_status);
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6, 0, 6, 4) };
        _invite.Controls.Add(_inviteText);
        _invite.SetFlowBreak(_inviteText, true);
        foreach (var (text, accept) in new[] { ("Jogar", true), ("Recusar", false) })
        {
            var button = new Button { Text = text, AutoSize = true, UseVisualStyleBackColor = true };
            button.Click += (_, _) => InviteAnswered?.Invoke(accept);
            _invite.Controls.Add(button);
        }
        body.Controls.AddRange([historyFrame, _invite, bottom]);
        Controls.AddRange([body, header, status]);

        _send.Click += (_, _) => SendInput();
        _input.KeyDown += (_, e) =>
        {
            if (e.KeyData is (Keys.Control | Keys.V) or (Keys.Shift | Keys.Insert) && PasteFiles()) { e.SuppressKeyPress = true; return; }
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
        AcceptDrops();
        ActiveControl = _input;
    }

    private bool IsGroup => ChatStore.IsGroup(_id);
    private bool CanSend => !IsGroup || _store.FindGroup(_id) is { } group && _store.IsActive(group);

    private void SendInput()
    {
        var text = _input.Text.Trim();
        if (text == "") return;
        if (ChatCommand.Parse(ref text) is { } name)
        {
            var command = Array.Find(_commands, c => c.Name == name);
            if (command.Run is null)
            {
                WriteNote($"O comando /{name} não existe. Digite /ajuda para ver a lista, ou comece com // para enviar o texto assim mesmo.");
                return;
            }
            _input.Clear();
            command.Run();
            return;
        }
        if (!CanSend) return;
        _node.Send(_id, text); // se a gravação falhar, o texto continua na caixa
        _input.Clear();
        RefreshStatus();
    }

    private void Verify()
    {
        if (_store.Find(_id) is { } c && Dialogs.Verify(this, _store, c)) ContactEdited?.Invoke();
    }

    private void ShowHelp() => WriteNote("Comandos:\n" + string.Join("\n", _commands.Select(c => $"/{c.Name} - {c.Help}")));

    private void RequestPong()
    {
        if (_node.IsOnline(_id)) PongRequested?.Invoke();
        else WriteNote("Para jogar pong, a pessoa precisa estar on-line.");
    }

    private void ShowRecords()
    {
        var played = _store.Contacts.Where(c => c.PongBest > 0 || c.PongWins + c.PongLosses > 0)
            .OrderByDescending(c => c.PongBest).ToList();
        WriteNote(played.Count == 0 ? "Ainda não há recordes. Digite /pong para jogar."
            : "Recordes do pong (maior troca de bola):\n" + string.Join("\n", played.Select((c, i) =>
                $"{i + 1}. {c.Name}: {PongForm.Hits(c.PongBest)}, você {c.PongWins} x {c.PongLosses}")));
    }

    public void ShowInvite(bool visible)
    {
        _inviteText.Text = $"{_store.Find(_id)?.Name} chamou você para um pong.";
        _invite.Visible = visible;
    }

    /// <summary>Aviso do próprio programa: só aparece aqui e não fica no histórico.</summary>
    public void WriteNote(string text)
    {
        Write(text + "\n", SystemColors.GrayText, FontStyle.Italic, 0);
        _history.SelectionStart = _history.TextLength;
        _history.ScrollToCaret();
    }

    public void LoadHistory()
    {
        _shown.Clear();
        _links.Clear();
        _history.Clear();
        var messages = _store.Messages(_id);
        if (messages.Count > HistoryShown)
            Write($"Mostrando as últimas {HistoryShown} mensagens.\n", SystemColors.GrayText, FontStyle.Italic, 0);
        foreach (var message in messages.TakeLast(HistoryShown)) Append(message);
        RefreshStatus();
    }

    public void Append(ChatMessage message)
    {
        if (!_shown.Add((message.Mine ? ">" : "<") + message.From + message.Id)) return;
        var time = DateTimeOffset.FromUnixTimeMilliseconds(message.Ts).LocalDateTime;
        var when = time.ToString(time.Date == DateTime.Today ? "HH:mm" : "dd/MM/yyyy HH:mm");
        var who = message.Mine ? _store.MyName : _store.NameOf(message.From ?? _id, _store.FindGroup(_id));
        // O recuo do texto impede que uma mensagem com quebras de linha imite o cabeçalho de outra.
        Write($"{who} ({when}):\n", message.Mine ? Color.FromArgb(0, 84, 166) : Color.FromArgb(170, 40, 30), FontStyle.Bold, 0);
        if (message.File is not null) WriteFile(message);
        else Write(message.Text.ReplaceLineEndings("\n") + "\n", SystemColors.WindowText, FontStyle.Regular, 12);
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
        SetLinkFormat(false); // senão o texto depois de um link continua fazendo parte dele
        _history.SelectedText = text;
    }

    public void RefreshStatus()
    {
        if (IsGroup) { RefreshGroup(); return; }
        if (_store.Find(_id) is not { } contact) return;
        var online = _node.IsOnline(_id);
        _name.Text = $"{contact.Name} - {(online ? "on-line" : "off-line")}";

        var sameName = _store.Contacts.Any(c => c.Id != _id && c.Name.Equals(contact.Name, StringComparison.CurrentCultureIgnoreCase));
        _notice.Text = contact.Verified ? "Identidade verificada"
            : sameName ? "Atenção: há outra pessoa com este nome. Verificar"
            : contact.Added ? "Identidade não verificada. Verificar" : "Não está nos seus contatos. Verificar identidade";
        _notice.LinkColor = contact.Verified ? Color.DarkGreen : sameName ? Color.Firebrick : SystemColors.HotTrack;

        ShowWaiting(online ? "" : " (vai quando a pessoa entrar)");
    }

    private void RefreshGroup()
    {
        if (_store.FindGroup(_id) is not { } group) return;
        var active = _store.IsActive(group);
        _input.Enabled = _send.Enabled = _attach.Enabled = active;
        _name.Text = active ? $"{group.Name} - {group.Members.Length} pessoas" : group.Name;
        var others = group.Members.Where(m => m.Id != _store.Identity.Id).Select(m => _store.NameOf(m.Id, group)).ToArray();
        _notice.Text = !active ? "Você não participa mais deste grupo."
            : string.Join(", ", others.Take(3)) + (others.Length > 3 ? $" e mais {others.Length - 3}" : others.Length == 0 ? "Só você" : "");
        _notice.LinkColor = SystemColors.HotTrack;
        ShowWaiting(" (vai quando as pessoas entrarem)");
    }

    private void ShowWaiting(string hint)
    {
        var waiting = _store.CountWaiting(_id);
        _status.Text = _transfer ?? (waiting == 0 ? "Criptografia de ponta a ponta"
            : (waiting == 1 ? "1 mensagem aguardando entrega" : $"{waiting} mensagens aguardando entrega") + hint);
    }
}
