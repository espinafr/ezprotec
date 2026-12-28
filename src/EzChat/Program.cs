using System.Security.Cryptography;
using System.Text.Json;
using EzChat.Core;
using EzChat.UI;

namespace EzChat;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is [ClockSwitch.HelperArgument, var pipe])
        {
            ClockSwitch.RunHelper(pipe);
            return;
        }

        ApplicationConfiguration.Initialize();
        // O aviso de erro padrão do WinForms é uma janela sem proteção contra captura; este é o nosso.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Dialogs.Error(e.Exception);

        // "--perfil nome" abre um segundo usuário no mesmo computador, útil para testar.
        var at = Array.IndexOf(args, "--perfil");
        var profile = at >= 0 && at + 1 < args.Length
            ? new string([.. args[at + 1].Where(char.IsAsciiLetterOrDigit).Take(32)]) : "";
        var folder = profile == "" ? "EzChat" : "EzChat-" + profile;

        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), folder);
        try { if (Updater.Run(dataDir, args)) return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* sem atualização; abre normalmente */ }

        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{folder}-mostrar", out var first);
        if (!first)
        {
            showSignal.Set(); // já está aberto: só traz a janela para a frente
            return;
        }

        ChatStore store;
        try
        {
            store = ChatStore.Open(dataDir);
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException or JsonException)
        {
            Dialogs.Notice(null, "Não foi possível abrir seus dados do EzChat.\n\n" +
                "Eles só abrem na conta do Windows em que foram criados.\n\nDetalhe: " + e.Message);
            return;
        }

        if (store.MyName == "")
        {
            var name = Dialogs.Prompt(null, "Bem-vindo ao EzChat", "Seu nome, como os colegas vão ver:", Environment.UserName);
            if (name is null) return;
            store.MyName = name;
            if (store.MyName == "") store.MyName = Environment.MachineName;
        }

        using var node = new ChatNode(store);
        using var main = new MainForm(store, node);
        var registration = ThreadPool.RegisterWaitForSingleObject(showSignal,
            (_, _) => main.Post(main.ShowFromTray), null, Timeout.Infinite, false);
        Application.Run(main);
        registration.Unregister(null);
    }
}
