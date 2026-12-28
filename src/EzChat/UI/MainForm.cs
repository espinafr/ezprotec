using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using EzChat.Core;
using EzChat.Security;

namespace EzChat.UI;

/// <summary>Janela principal: lista de contatos. Cada conversa abre em sua própria janela.</summary>
internal sealed class MainForm : GuardedForm
{
    private readonly ChatStore _store;
    private readonly ChatNode _node;
    private readonly Dictionary<string, ChatForm> _chats = [];
    private readonly PongLobby _pong;
    private long _lastInviteAlert = long.MinValue / 2;

    private readonly Label _me = new() { AutoSize = true, Location = new Point(10, 8) };
    private readonly Label _address = new() { AutoSize = true, Location = new Point(10, 32), ForeColor = SystemColors.GrayText };
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, HeaderStyle = ColumnHeaderStyle.None, FullRowSelect = true,
        MultiSelect = false, BorderStyle = BorderStyle.None, ShowGroups = true,
    };
    private readonly ListViewGroup _contacts = new("Contatos");
    private readonly ListViewGroup _nearby = new("Outras pessoas na rede");
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly NotifyIcon _tray = new() { Text = "EzChat", Visible = true };
    private readonly System.Windows.Forms.Timer _guardTimer = new() { Interval = 5000 };
    private readonly Icon _alertIcon;
    private readonly ClockSwitch _clock;
    private readonly ToolStripMenuItem _clockItem = new("Corrigir &hora");
    private Font? _bold;
    private bool _exiting, _trayHintShown;

    public MainForm(ChatStore store, ChatNode node)
    {
        _store = store;
        _node = node;
        _pong = new PongLobby(store, node);
        _clock = new ClockSwitch(store.Folder);
        _clockItem.Checked = _clock.IsOn;
        _clockItem.Click += OnClock;
        Text = "EzChat";
        ClientSize = new Size(270, 440);
        MinimumSize = new Size(220, 260);
        StartPosition = FormStartPosition.CenterScreen;

        var menu = new MenuStrip();
        var system = new ToolStripMenuItem("&Sistema");
        system.DropDownItems.Add("Alterar meu &nome...", null, OnRename);
        system.DropDownItems.Add("&Conectar por endereço IP...", null, OnConnect);
        system.DropDownItems.Add(new ToolStripSeparator());
        system.DropDownItems.Add(_clockItem);
        system.DropDownItems.Add("Na&vegador protegido", null, (_, _) => new BrowserForm(Path.Combine(store.Folder, "navegador")).Show());
        var notify = new ToolStripMenuItem("&Mostrar notificações do Windows") { Checked = store.Notifications, CheckOnClick = true };
        notify.CheckedChanged += (_, _) => _store.Notifications = notify.Checked;
        system.DropDownItems.Add(notify);
        system.DropDownItems.Add("&Sair", null, (_, _) => Exit());
        var help = new ToolStripMenuItem("Aj&uda");
        help.DropDownItems.Add("Não encontro um colega...", null, (_, _) => Dialogs.Notice(this,
            "Os dois computadores precisam estar na mesma rede, com o EzChat aberto e liberado no Firewall do Windows.\n\n" +
            "Se ainda assim não aparecer, use Sistema > Conectar por endereço IP, com o endereço mostrado no topo da janela do colega."));
        help.DropDownItems.Add("&Sobre", null, (_, _) => Dialogs.Notice(this,
            $"EzChat {Application.ProductVersion.Split('+')[0]}\n\nMensagens cifradas de ponta a ponta, direto entre os computadores da rede interna, sem servidor.\n\n" +
            "As janelas ficam fora de capturas de tela, mas isso não impede uma foto da tela com o celular."));
        menu.Items.AddRange([system, help]);
        ScreenGuard.Protect(system.DropDown);
        ScreenGuard.Protect(help.DropDown);

        var header = new Panel { Dock = DockStyle.Top, Height = 58, BackColor = SystemColors.Window };
        _me.Font = new Font(Font.FontFamily, 11, FontStyle.Bold);
        header.Controls.AddRange([_me, _address]);
        var line = new Label { Dock = DockStyle.Top, Height = 2, BorderStyle = BorderStyle.Fixed3D };

        _list.Columns.Add("");
        _list.Groups.AddRange([_contacts, _nearby]);
        _list.ItemActivate += (_, _) => { if (Selected is { } c) OpenChat(c.Id); };
        _list.Resize += (_, _) => FitColumn();
        _list.ContextMenuStrip = BuildContextMenu();

        var status = new StatusStrip { SizingGrip = true };
        status.Items.Add(_status);
        Controls.AddRange([_list, line, header, status, menu]);
        MainMenuStrip = menu;

        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Abrir", null, (_, _) => ShowFromTray());
        trayMenu.Items.Add("Sair", null, (_, _) => Exit());
        ScreenGuard.Protect(trayMenu);
        _tray.Icon = Icon;
        _alertIcon = WithRedDot(Icon!);
        _tray.ContextMenuStrip = trayMenu;
        _tray.DoubleClick += (_, _) => ShowFromTray();
        _tray.BalloonTipClicked += (_, _) => ShowFromTray();

        _guardTimer.Tick += (_, _) =>
        {
            foreach (var form in Application.OpenForms.OfType<GuardedForm>().ToArray()) form.CheckGuard();
            UpdateHeader();
        };
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        _bold = new Font(_list.Font, FontStyle.Bold);
        _list.SmallImageList = StatusImages();
        _node.ContactChanged += id => Post(() => { _pong.OnContactChanged(id); RefreshContact(id); });
        _node.PongReceived += (id, packet) => Post(() => _pong.OnPacket(id, packet));
        _pong.InviteChanged += OnInvite;
        _pong.Note += (id, text) => { if (_chats.TryGetValue(id, out var chat)) chat.WriteNote(text); };
        _node.MessageAdded += (id, m) => Post(() => OnMessage(id, m));
        _node.MessageDelivered += (id, _) => Post(() => { if (_chats.TryGetValue(id, out var chat)) chat.RefreshStatus(); });
        _node.Start();
        RefreshList();
        _guardTimer.Start();
    }

    /// <summary>Executa na thread da interface; ignora eventos que chegam durante o encerramento.</summary>
    public void Post(Action action)
    {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(action); }
        catch (InvalidOperationException) { }
    }

    private Contact? Selected => _list.SelectedItems.Count > 0 ? _store.Find((string)_list.SelectedItems[0].Tag!) : null;

    private ContextMenuStrip BuildContextMenu()
    {
        var menu = new ContextMenuStrip();
        void Item(string text, Action<Contact> action, Func<Contact, bool>? visible = null) =>
            menu.Items.Add(new ToolStripMenuItem(text, null, (_, _) => { if (Selected is { } c) action(c); }) { Tag = visible });

        Item("Abrir conversa", c => OpenChat(c.Id));
        Item("Adicionar aos contatos", c => { _store.AddContact(c.Id); RefreshContact(c.Id); }, c => !c.Added);
        Item("Código de segurança...", c => { if (Dialogs.Verify(this, _store, c)) RefreshContact(c.Id); });
        Item("Apagar conversa...", c =>
        {
            if (!Dialogs.Confirm(this, $"Apagar toda a conversa com {c.Name} deste computador? Não é possível desfazer.\n\n" +
                "A cópia da outra pessoa não é apagada.", "Apagar")) return;
            _store.ClearHistory(c.Id);
            if (_chats.TryGetValue(c.Id, out var chat)) chat.LoadHistory();
            RefreshList();
        });
        Item("Remover dos contatos", c => { _store.RemoveContact(c.Id); RefreshContact(c.Id); }, c => c.Added);
        menu.Opening += (_, e) =>
        {
            if (Selected is not { } contact) { e.Cancel = true; return; }
            foreach (ToolStripItem item in menu.Items)
                item.Visible = item.Tag is not Func<Contact, bool> visible || visible(contact);
        };
        ScreenGuard.Protect(menu);
        return menu;
    }

    private void RefreshContact(string id)
    {
        RefreshList();
        if (_chats.TryGetValue(id, out var chat)) chat.RefreshStatus();
    }

    private void RefreshList()
    {
        UpdateHeader();
        var selected = Selected?.Id;
        // Quem não é contato só aparece enquanto está on-line ou se deixou mensagem não lida.
        var shown = _store.Contacts.Select(c => (Contact: c, Online: _node.IsOnline(c.Id)))
            .Where(x => x.Contact.Added || x.Online || x.Contact.Unread > 0)
            .OrderByDescending(x => x.Online).ThenBy(x => x.Contact.Name, StringComparer.CurrentCultureIgnoreCase);
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var (c, online) in shown)
        {
            var item = new ListViewItem((c.Unread > 0 ? $"{c.Name} ({c.Unread})" : c.Name) + (_pong.HasInvite(c.Id) ? " - quer jogar" : ""), online ? 0 : 1)
            {
                Tag = c.Id, Group = c.Added ? _contacts : _nearby, Selected = c.Id == selected,
                ForeColor = online || c.Unread > 0 ? SystemColors.WindowText : SystemColors.GrayText,
            };
            if (c.Unread > 0 || _pong.HasInvite(c.Id)) item.Font = _bold;
            _list.Items.Add(item);
        }
        _list.EndUpdate();
        FitColumn();
        _tray.Icon = _store.Contacts.Any(c => c.Unread > 0 || _pong.HasInvite(c.Id)) ? _alertIcon : Icon;
    }

    private void UpdateHeader()
    {
        _me.Text = _store.MyName;
        var port = _node.TcpPort is 0 or ChatNode.DefaultTcpPort ? "" : $":{_node.TcpPort}";
        var addresses = ChatNode.LocalAddresses().Select(a => a + port).ToArray();
        _address.Text = addresses.Length == 0 ? "sem rede" : string.Join(", ", addresses.Take(2));
        _status.Text = _node.DiscoveryError is not null ? "Busca automática indisponível; conecte por IP"
            : Guard == GuardLevel.Black ? "Protegido (sai preto na captura)" : "Protegido contra captura de tela";
    }

    private void FitColumn() => _list.Columns[0].Width = Math.Max(50, _list.ClientSize.Width - 2);

    private void OpenChat(string id)
    {
        if (!_chats.TryGetValue(id, out var chat))
        {
            _chats[id] = chat = new ChatForm(_store, _node, id);
            chat.ContactEdited += () => RefreshContact(id);
            chat.FormClosed += (_, _) => _chats.Remove(id);
            chat.Activated += (_, _) => MarkRead(id);
            chat.PongRequested += () => _pong.Request(id);
            chat.InviteAnswered += accept => _pong.Answer(id, accept);
            chat.Show();
            chat.ShowInvite(_pong.HasInvite(id));
        }
        if (chat.WindowState == FormWindowState.Minimized) chat.WindowState = FormWindowState.Normal;
        chat.Activate();
        MarkRead(id);
    }

    private void MarkRead(string id)
    {
        if (_store.Find(id) is not { Unread: > 0 }) return;
        _store.MarkRead(id);
        RefreshList();
    }

    private void OnMessage(string id, ChatMessage message)
    {
        _chats.TryGetValue(id, out var chat);
        chat?.Append(message);
        if (message.Mine) { RefreshList(); return; }
        if (chat is not null && ActiveForm == chat) { MarkRead(id); return; }

        RefreshList();
        if (chat is not null) Flash(chat);
        else if (Visible) Flash(this);
        // Sem nome nem texto: a notificação é do Windows e apareceria numa captura.
        if (chat is null) Notify("Você recebeu uma nova mensagem.");
    }

    private void OnInvite(string id, bool pending)
    {
        RefreshList();
        _chats.TryGetValue(id, out var chat);
        chat?.ShowInvite(pending);
        // No máximo um alerta a cada 10 s, para ninguém incomodar repetindo convites.
        if (!pending || (chat is not null && ActiveForm == chat) || Environment.TickCount64 - _lastInviteAlert < 10_000) return;
        _lastInviteAlert = Environment.TickCount64;
        if (chat is not null) Flash(chat);
        else
        {
            if (Visible) Flash(this);
            Notify("Você recebeu um convite para jogar.");
        }
    }

    private async void OnClock(object? sender, EventArgs e)
    {
        _clockItem.Enabled = false;
        var error = await _clock.ToggleAsync();
        if (IsDisposed) return;
        _clockItem.Enabled = true;
        _clockItem.Checked = _clock.IsOn;
        if (error is not null) Dialogs.Notice(this, error);
    }

    private async void OnRename(object? sender, EventArgs e)
    {
        if (Dialogs.Prompt(this, "Alterar nome", "Seu nome, como os colegas vão ver:", _store.MyName) is not { } name
            || ChatStore.CleanName(name) == "") return;
        await _node.RenameAsync(name);
        UpdateHeader();
    }

    private async void OnConnect(object? sender, EventArgs e)
    {
        if (Dialogs.Prompt(this, "Conectar por IP", "Endereço do colega (aparece no topo da janela dele):", "") is not { } text) return;
        if (!IPEndPoint.TryParse(text, out var endpoint) || endpoint.AddressFamily != AddressFamily.InterNetwork)
        {
            Dialogs.Notice(this, "Endereço inválido. Exemplo: 192.168.0.25");
            return;
        }
        if (endpoint.Port == 0) endpoint.Port = ChatNode.DefaultTcpPort;
        UseWaitCursor = true;
        string? error = null;
        try { await _node.ConnectAsync(endpoint); }
        catch (InvalidOperationException x) when (x is not ObjectDisposedException) { error = x.Message; }
        catch (Exception x) when (x is SocketException or OperationCanceledException or IOException)
        {
            error = "Ninguém respondeu nesse endereço. Confira se o EzChat está aberto lá e liberado no firewall.";
        }
        catch (System.Security.Cryptography.CryptographicException) { error = "A conexão não pôde ser autenticada."; }
        if (IsDisposed) return;
        UseWaitCursor = false;
        if (error is not null) Dialogs.Notice(this, error);
    }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    private void Exit()
    {
        _exiting = true;
        Close();
    }

    // Fechar só esconde, para continuar recebendo mensagens; sair é pelo menu.
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (_exiting || e.CloseReason != CloseReason.UserClosing) { _tray.Visible = false; return; }
        e.Cancel = true;
        Hide();
        if (_trayHintShown) return;
        _trayHintShown = true;
        Notify("O EzChat continua aberto aqui. Para encerrar, use Sistema > Sair.");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _clock.Dispose(); _tray.Dispose(); _guardTimer.Dispose(); _bold?.Dispose(); }
        base.Dispose(disposing);
    }

    private void Notify(string text)
    {
        if (_store.Notifications) _tray.ShowBalloonTip(3000, "EzChat", text, ToolTipIcon.None);
    }

    /// <summary>Ícone perto do relógio quando há algo não lido: avisa sem notificação.</summary>
    private static Icon WithRedDot(Icon icon)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.DrawIcon(icon, new Rectangle(0, 0, 32, 32));
            g.FillEllipse(Brushes.White, 14, 14, 18, 18);
            g.FillEllipse(Brushes.Red, 16, 16, 15, 15);
        }
        return Icon.FromHandle(bitmap.GetHicon()); // criado uma vez, dura até o programa encerrar
    }

    private ImageList StatusImages()
    {
        var size = LogicalToDeviceUnits(16);
        var images = new ImageList { ImageSize = new Size(size, size), ColorDepth = ColorDepth.Depth32Bit };
        foreach (var color in (Color[])[Color.FromArgb(76, 175, 60), Color.FromArgb(170, 170, 170)])
        {
            var bitmap = new Bitmap(size, size);
            using var g = Graphics.FromImage(bitmap);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var brush = new SolidBrush(color);
            using var pen = new Pen(ControlPaint.Dark(color, 0.1f));
            var box = new RectangleF(size * 0.2f, size * 0.2f, size * 0.6f, size * 0.6f);
            g.FillEllipse(brush, box);
            g.DrawEllipse(pen, box);
            images.Images.Add(bitmap);
        }
        return images;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO { public uint Size; public IntPtr Hwnd; public uint Flags, Count, Timeout; }

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FLASHWINFO info);

    private static void Flash(Form form)
    {
        const uint trayUntilForeground = 0x2 | 0xC;
        var info = new FLASHWINFO
        {
            Size = (uint)Marshal.SizeOf<FLASHWINFO>(), Hwnd = form.Handle, Flags = trayUntilForeground, Count = 3,
        };
        FlashWindowEx(ref info);
    }
}
