using System.Runtime.InteropServices;

namespace EzProtec.Security;

public enum GuardLevel
{
    /// <summary>O Windows recusou a proteção: o conteúdo não deve ser exibido.</summary>
    None,
    /// <summary>WDA_MONITOR (Windows anterior ao 10 2004): a janela sai preta na captura.</summary>
    Black,
    /// <summary>WDA_EXCLUDEFROMCAPTURE: a janela não aparece na captura.</summary>
    Excluded,
}

public static class ScreenGuard
{
    private const uint WDA_MONITOR = 0x01;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);

    /// <summary>Aplica a proteção e confere, lendo de volta, se ela está mesmo ativa.</summary>
    public static GuardLevel Protect(IntPtr hwnd)
    {
#if DEBUG
        // Só existe na compilação Debug, para fotografar a interface durante o desenvolvimento.
        if (Environment.GetEnvironmentVariable("EZPROTEC_DEBUG_ALLOW_CAPTURE") == "1") return GuardLevel.Excluded;
#endif
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) && Apply(hwnd, WDA_EXCLUDEFROMCAPTURE))
            return GuardLevel.Excluded;
        return Apply(hwnd, WDA_MONITOR) ? GuardLevel.Black : GuardLevel.None;
    }

    private static bool Apply(IntPtr hwnd, uint affinity)
    {
        if (GetWindowDisplayAffinity(hwnd, out var current) && current == affinity) return true;
        return SetWindowDisplayAffinity(hwnd, affinity)
            && GetWindowDisplayAffinity(hwnd, out current) && current == affinity;
    }

    private delegate nint HookProc(int code, nint wParam, nint lParam);
    private delegate void WinEventProc(nint hook, uint type, nint hwnd, int objectId, int childId, uint thread, uint time);

    [DllImport("user32.dll")] private static extern nint SetWindowsHookEx(int id, HookProc callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    // Guardados em campos para o coletor de lixo não os remover enquanto o Windows os usa.
    private static HookProc? _activating;
    private static WinEventProc? _showing;

    /// <summary>
    /// Rede de segurança para janelas que o Windows cria dentro do nosso processo, como a de escolher arquivos:
    /// protege ao serem ativadas (antes de desenhar) e, as que não são ativadas, assim que aparecem.
    /// </summary>
    public static void ProtectNewWindows()
    {
        const int WH_CBT = 5, HCBT_ACTIVATE = 5;
        const uint EVENT_OBJECT_SHOW = 0x8002;
        _activating = (code, wParam, lParam) =>
        {
            if (code == HCBT_ACTIVATE) ProtectTopLevel(wParam);
            return CallNextHookEx(0, code, wParam, lParam);
        };
        _showing = (_, _, hwnd, objectId, _, _, _) => { if (objectId == 0) ProtectTopLevel(hwnd); };
        SetWindowsHookEx(WH_CBT, _activating, 0, GetCurrentThreadId());
        SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, 0, _showing, (uint)Environment.ProcessId, 0, 0);
    }

    private static void ProtectTopLevel(nint hwnd)
    {
        if (hwnd != 0 && GetAncestor(hwnd, 2) == hwnd) Protect(hwnd);
    }

    /// <summary>Cada menu suspenso é uma janela própria e precisa da sua proteção.</summary>
    public static void Protect(ToolStripDropDown menu)
    {
        menu.DropShadowEnabled = false; // a sombra é outra janela, criada pelo Windows sem proteção
        menu.HandleCreated += (_, _) => Protect(menu.Handle);
        if (menu.IsHandleCreated) Protect(menu.Handle);
    }
}

/// <summary>
/// Base de todas as janelas do aplicativo. Não use MessageBox: ele cria uma janela sem proteção.
/// </summary>
public class GuardedForm : Form
{
    private Label? _blocked;

    public GuardLevel Guard { get; private set; }

    protected GuardedForm()
    {
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont!;
        Icon = AppIcon.Value;
        // O programa vive perto do relógio, fora da barra de tarefas. Sem botão lá, uma janela minimizada
        // viraria um toco no canto da tela; por isso também não há minimizar.
        ShowInTaskbar = false;
        MinimizeBox = false;
    }

    private static readonly Lazy<Icon> AppIcon = new(() =>
        new Icon(typeof(GuardedForm).Assembly.GetManifestResourceStream("app.ico")!));

    // Chamado antes de a janela aparecer, e de novo sempre que o Windows a recria.
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        CheckGuard();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        CheckGuard();
    }

    /// <summary>Reaplica a proteção se necessário; sem ela, cobre todo o conteúdo.</summary>
    public void CheckGuard()
    {
        if (!IsHandleCreated) return;
        Guard = ScreenGuard.Protect(Handle);
        if (Guard == GuardLevel.None && _blocked is null)
        {
            _blocked = new Label
            {
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, BackColor = SystemColors.Control,
                Text = "O Windows não permitiu proteger esta janela contra captura de tela.\n\nO conteúdo foi ocultado.",
            };
            Controls.Add(_blocked);
            _blocked.BringToFront();
        }
        else if (Guard != GuardLevel.None && _blocked is not null)
        {
            _blocked.Dispose();
            _blocked = null;
        }
        OnGuardChecked();
    }

    protected virtual void OnGuardChecked() { }
}
