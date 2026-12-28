using System.Runtime.InteropServices;

namespace EzChat.Security;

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
        if (Environment.GetEnvironmentVariable("EZCHAT_DEBUG_ALLOW_CAPTURE") == "1") return GuardLevel.Excluded;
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
