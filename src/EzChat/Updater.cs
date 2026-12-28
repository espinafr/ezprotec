using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using EzChat.UI;

namespace EzChat;

/// <summary>
/// Atualização sem instalador: ao abrir um EzChat.exe mais novo que o instalado, ele oferece se copiar
/// para o lugar do outro. Contatos, histórico e identidade ficam na pasta de dados e não são tocados.
/// </summary>
public static class Updater
{
    /// <returns>True se a versão instalada foi trocada e reaberta; este processo deve terminar.</returns>
    internal static bool Run(string dataDir, string[] args)
    {
        var me = Environment.ProcessPath!;
        var pathFile = Path.Combine(dataDir, "programa.txt");
        var saved = File.Exists(pathFile) ? File.ReadAllText(pathFile) : null;
        if (saved is null || !File.Exists(saved)) saved = null;
        if (saved is not null && SamePath(saved, me)) return false; // este já é o programa instalado

        var target = Running().Select(p => (string?)p.Path).Prepend(saved)
            .FirstOrDefault(path => path is not null && !SamePath(path, me) && IsNewer(VersionOf(me), VersionOf(path)));
        if (target is null)
        {
            if (saved is null && Directory.Exists(dataDir)) File.WriteAllText(pathFile, me);
            return false;
        }

        if (!Dialogs.Confirm(null, $"Atualizar o EzChat deste computador da versão {VersionOf(target)?.ToString(3)} para a {VersionOf(me)?.ToString(3)}?\n\n" +
            $"{target}\n\nEle será fechado e aberto de novo. Contatos e conversas são mantidos.", "Atualizar")) return false;
        try
        {
            Replace(me, target, () => CloseAll(target));
            if (Directory.Exists(dataDir)) File.WriteAllText(pathFile, target);
            Process.Start(new ProcessStartInfo(target, args) { UseShellExecute = false });
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Dialogs.Notice(null, "Não foi possível atualizar. A versão instalada foi mantida.\n\n" +
                "Se ela estiver em uma pasta protegida, como Arquivos de Programas, abra este arquivo como administrador.\n\nDetalhe: " + e.Message);
            return true;
        }
    }

    /// <summary>
    /// Copia primeiro e só então fecha e troca, para que um erro de cópia não deixe o PC sem o programa.
    /// </summary>
    public static void Replace(string source, string target, Action closeRunning)
    {
        string fresh = target + ".novo", old = target + ".antigo";
        try
        {
            File.Copy(source, fresh, true);
            closeRunning();
            File.Move(target, old, true);
            try { File.Move(fresh, target); }
            catch { File.Move(old, target); throw; }
        }
        finally { TryDelete(fresh); }
        TryDelete(old);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* sobra inofensiva */ }
    }

    public static bool IsNewer(Version? mine, Version? other) => mine is not null && other is not null && mine > other;

    /// <summary>Versão de um EzChat.exe, ou null se o arquivo for outro programa.</summary>
    private static Version? VersionOf(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return info.ProductName == "EzChat" && Version.TryParse(info.FileVersion, out var version) ? version : null;
        }
        catch (IOException) { return null; }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static List<(int Id, string Path)> Running()
    {
        var found = new List<(int, string)>();
        var session = Process.GetCurrentProcess().SessionId;
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (!process.ProcessName.StartsWith("EzChat", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (process.SessionId == session && process.MainModule?.FileName is { } path) found.Add((process.Id, path));
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException) { /* encerrou ou sem acesso */ }
            }
        }
        return found;
    }

    private static void CloseAll(string path)
    {
        foreach (var (id, running) in Running())
        {
            if (!SamePath(running, path)) continue;
            try
            {
                using var process = Process.GetProcessById(id);
                // Um WM_CLOSE vindo de fora encerra de verdade, em vez de esconder perto do relógio.
                EnumWindows((window, _) =>
                {
                    GetWindowThreadProcessId(window, out var owner);
                    if (owner == id) PostMessage(window, 0x0010, 0, 0);
                    return true;
                }, 0);
                if (process.WaitForExit(5000)) continue;
                process.Kill();
                process.WaitForExit(5000);
            }
            catch (ArgumentException) { /* já encerrou */ }
        }
    }

    private delegate bool EnumProc(nint window, nint param);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, nint param);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint window, uint message, nint w, nint l);
}
