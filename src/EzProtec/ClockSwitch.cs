using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace EzProtec;

/// <summary>O que é preciso guardar para desfazer a mudança de hora (instantes em UTC).</summary>
public sealed record ClockState(DateTime Real, DateTime Fake, long Tick, string Boot)
{
    /// <summary>
    /// Hora verdadeira agora. Na mesma sessão do Windows usa o contador de tempo ligado, que não depende
    /// do relógio; depois de reiniciar, desconta a diferença aplicada.
    /// </summary>
    public DateTime RealNow(DateTime clockNow, long tick, string boot) =>
        boot == Boot && tick >= Tick ? Real.AddMilliseconds(tick - Tick) : clockNow - (Fake - Real);

    public string Serialize() => string.Join('|', Real.Ticks, Fake.Ticks, Tick, Boot);

    public static ClockState? Parse(string text)
    {
        var parts = text.Split('|');
        static bool Date(string s, out DateTime date)
        {
            var ok = long.TryParse(s, CultureInfo.InvariantCulture, out var ticks) && ticks >= 0 && ticks <= DateTime.MaxValue.Ticks;
            date = ok ? new DateTime(ticks, DateTimeKind.Utc) : default;
            return ok;
        }
        return parts.Length == 4 && Date(parts[0], out var real) && Date(parts[1], out var fake)
            && long.TryParse(parts[2], CultureInfo.InvariantCulture, out var tick) ? new ClockState(real, fake, tick, parts[3]) : null;
    }
}

/// <summary>
/// "Corrigir hora": alterna o relógio do Windows entre 19h e a hora verdadeira.
/// Mudar o relógio exige administrador, então um auxiliar elevado (este mesmo .exe) é aberto no primeiro
/// uso e vive enquanto o EzProtec estiver aberto; ele só sabe acertar o relógio.
/// </summary>
/// <param name="testHelper">Só para testes: abre este executável como auxiliar, sem elevar.</param>
public sealed class ClockSwitch(string dataDir, string? testHelper = null) : IDisposable
{
    public const string HelperArgument = "--relogio";
    private const int Hour = 19;

    private readonly string _file = Path.Combine(dataDir, "relogio.txt");
    private NamedPipeServerStream? _pipe;

    public bool IsOn => File.Exists(_file);

    /// <returns>Mensagem de erro, ou null se deu certo.</returns>
    public async Task<string?> ToggleAsync()
    {
        try
        {
            // Conecta antes de ler a hora: a confirmação do Windows pode demorar.
            if (_pipe is not { IsConnected: true }) await StartHelperAsync();

            if (!IsOn)
            {
                var now = DateTime.UtcNow;
                var state = new ClockState(now, DateTime.Today.AddHours(Hour).ToUniversalTime(), Environment.TickCount64, BootId());
                await File.WriteAllTextAsync(_file, state.Serialize()); // antes de mudar, para nunca perder a hora certa
                try { await SetAsync(state.Fake); }
                catch { File.Delete(_file); throw; }
                return null;
            }

            if (ClockState.Parse(await File.ReadAllTextAsync(_file)) is not { } saved)
            {
                File.Delete(_file);
                return "Não foi possível ler a hora original. Acerte o relógio nas Configurações do Windows, em Data e hora > Sincronizar agora.";
            }
            await SetAsync(saved.RealNow(DateTime.UtcNow, Environment.TickCount64, BootId()));
            File.Delete(_file);
            return null;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            return "Para mudar a hora, o Windows precisa da confirmação de administrador.";
        }
        catch (Exception e) when (e is Win32Exception or IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            _pipe?.Dispose();
            _pipe = null;
            return "Não foi possível mudar a hora do Windows.\n\nDetalhe: " + e.Message;
        }
    }

    private async Task StartHelperAsync()
    {
        _pipe?.Dispose();
        var name = "ezprotec-relogio-" + Guid.NewGuid().ToString("N");
        _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var elevate = testHelper is null;
        using var helper = Process.Start(new ProcessStartInfo(testHelper ?? Environment.ProcessPath!, [HelperArgument, name])
        {
            UseShellExecute = elevate, Verb = elevate ? "runas" : "", WindowStyle = ProcessWindowStyle.Hidden,
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await _pipe.WaitForConnectionAsync(timeout.Token);
    }

    private async Task SetAsync(DateTime utc)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _pipe!.WriteAsync(BitConverter.GetBytes(utc.Ticks), timeout.Token);
        var reply = new byte[4];
        await _pipe.ReadExactlyAsync(reply, timeout.Token);
        var error = BitConverter.ToInt32(reply);
        if (error != 0) throw new Win32Exception(error);
    }

    /// <summary>Lado elevado: recebe um instante, acerta o relógio e devolve o código de erro. Termina com o EzProtec.</summary>
    internal static void RunHelper(string pipeName)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
            pipe.Connect(10_000);
            var request = new byte[8];
            while (true)
            {
                pipe.ReadExactly(request);
                pipe.Write(BitConverter.GetBytes(SetClock(BitConverter.ToInt64(request))));
            }
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { /* o EzProtec fechou */ }
    }

    private static int SetClock(long ticks)
    {
        if (ticks < new DateTime(2020, 1, 1).Ticks || ticks > new DateTime(2100, 1, 1).Ticks) return 87; // parâmetro inválido
        var t = new DateTime(ticks, DateTimeKind.Utc);
        var time = new SYSTEMTIME
        {
            Year = (ushort)t.Year, Month = (ushort)t.Month, Day = (ushort)t.Day,
            Hour = (ushort)t.Hour, Minute = (ushort)t.Minute, Second = (ushort)t.Second, Milliseconds = (ushort)t.Millisecond,
        };
        return SetSystemTime(ref time) ? 0 : Marshal.GetLastPInvokeError();
    }

    // Número que aumenta a cada inicialização do Windows; diz se o contador de tempo ainda é o mesmo.
    private static string BootId() => Microsoft.Win32.Registry.GetValue(
        @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters", "BootId", null)?.ToString() ?? "";

    public void Dispose() => _pipe?.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEMTIME { public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetSystemTime(ref SYSTEMTIME time);
}
