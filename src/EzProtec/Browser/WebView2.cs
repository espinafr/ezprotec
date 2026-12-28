using System.Runtime.InteropServices;

namespace EzProtec.Browser;

/// <summary>
/// Acesso direto às interfaces COM do WebView2, o motor do Edge que já vem no Windows.
/// O componente oficial para .NET depende de um tipo de COM que não existe no executável nativo.
/// Os números são as posições dos métodos na tabela de cada interface, conforme WebView2.h.
/// </summary>
internal sealed unsafe class ComObject : IDisposable
{
    private nint _pointer;

    private ComObject(nint pointer) => _pointer = pointer;

    /// <summary>Assume uma referência que já nos pertence.</summary>
    public static ComObject Own(nint pointer) => new(pointer);

    /// <summary>
    /// Guarda uma referência que era só emprestada, como os argumentos de um evento.
    /// Pode ser nula: alguns eventos não têm argumentos.
    /// </summary>
    public static ComObject Borrow(nint pointer)
    {
        if (pointer != 0) Marshal.AddRef(pointer);
        return new ComObject(pointer);
    }

    public nint Pointer
    {
        get
        {
            ObjectDisposedException.ThrowIf(_pointer == 0, this);
            return _pointer;
        }
    }

    private void* Slot(int index) => (*(void***)Pointer)[index];

    public void Call(int slot) => Check(((delegate* unmanaged<nint, int>)Slot(slot))(Pointer));
    public void Call(int slot, int value) => Check(((delegate* unmanaged<nint, int, int>)Slot(slot))(Pointer, value));
    public void Call(int slot, nint value) => Check(((delegate* unmanaged<nint, nint, int>)Slot(slot))(Pointer, value));
    public void Call(int slot, nint a, nint b) => Check(((delegate* unmanaged<nint, nint, nint, int>)Slot(slot))(Pointer, a, b));
    public void Call(int slot, nint a, nint b, nint c) => Check(((delegate* unmanaged<nint, nint, nint, nint, int>)Slot(slot))(Pointer, a, b, c));
    public void Call(int slot, Rect value) => Check(((delegate* unmanaged<nint, Rect, int>)Slot(slot))(Pointer, value));

    public void Call(int slot, string text)
    {
        fixed (char* chars = text) Call(slot, (nint)chars);
    }

    public int GetInt(int slot)
    {
        int value;
        Check(((delegate* unmanaged<nint, int*, int>)Slot(slot))(Pointer, &value));
        return value;
    }

    public ComObject GetObject(int slot)
    {
        nint value;
        Check(((delegate* unmanaged<nint, nint*, int>)Slot(slot))(Pointer, &value));
        return new ComObject(value);
    }

    public string GetString(int slot)
    {
        nint value;
        Check(((delegate* unmanaged<nint, nint*, int>)Slot(slot))(Pointer, &value));
        try { return Marshal.PtrToStringUni(value) ?? ""; }
        finally { Marshal.FreeCoTaskMem(value); }
    }

    /// <summary>Registra um evento. A assinatura dura até o objeto ser liberado.</summary>
    public void On(int slot, string handlerId, Action<ComObject> action)
    {
        var handler = ComHandler.Create(new Guid(handlerId), (_, args) => { using var a = Borrow(args); action(a); });
        long token;
        try { Check(((delegate* unmanaged<nint, nint, long*, int>)Slot(slot))(Pointer, handler, &token)); }
        finally { Marshal.Release(handler); }
    }

    /// <summary>Outra interface do mesmo objeto, ou null se a versão instalada não a tiver.</summary>
    public ComObject? Query(string id)
    {
        var guid = new Guid(id);
        return Marshal.QueryInterface(Pointer, in guid, out var other) == 0 ? new ComObject(other) : null;
    }

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    public void Dispose()
    {
        var pointer = _pointer;
        _pointer = 0;
        if (pointer != 0) Marshal.Release(pointer);
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct Rect { public int Left, Top, Right, Bottom; }

/// <summary>Objeto COM mínimo com IUnknown e Invoke(a, b), a forma de todos os avisos do WebView2.</summary>
internal static unsafe class ComHandler
{
    private struct Layout { public void** Table; public nint Action; public int References; public Guid Id; }

    private static readonly Guid Unknown = new("00000000-0000-0000-C000-000000000046");
    private static readonly void** Table = CreateTable();

    private static void** CreateTable()
    {
        var table = (void**)NativeMemory.Alloc(4, (nuint)sizeof(void*));
        table[0] = (delegate* unmanaged<Layout*, Guid*, nint*, int>)&QueryInterface;
        table[1] = (delegate* unmanaged<Layout*, int>)&AddRef;
        table[2] = (delegate* unmanaged<Layout*, int>)&Release;
        table[3] = (delegate* unmanaged<Layout*, nint, nint, int>)&Invoke;
        return table;
    }

    /// <summary>Devolve com uma referência, que quem chamou deve liberar.</summary>
    public static nint Create(Guid id, Action<nint, nint> action)
    {
        var self = (Layout*)NativeMemory.Alloc((nuint)sizeof(Layout));
        *self = new Layout { Table = Table, Action = GCHandle.ToIntPtr(GCHandle.Alloc(action)), References = 1, Id = id };
        return (nint)self;
    }

    [UnmanagedCallersOnly]
    private static int QueryInterface(Layout* self, Guid* id, nint* result)
    {
        if (*id != Unknown && *id != self->Id)
        {
            *result = 0;
            return unchecked((int)0x80004002); // E_NOINTERFACE
        }
        Interlocked.Increment(ref self->References);
        *result = (nint)self;
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int AddRef(Layout* self) => Interlocked.Increment(ref self->References);

    [UnmanagedCallersOnly]
    private static int Release(Layout* self)
    {
        var left = Interlocked.Decrement(ref self->References);
        if (left == 0)
        {
            GCHandle.FromIntPtr(self->Action).Free();
            NativeMemory.Free(self);
        }
        return left;
    }

    [UnmanagedCallersOnly]
    private static int Invoke(Layout* self, nint a, nint b)
    {
        // Uma exceção não pode atravessar para o código nativo, e o aviso, que é um diálogo,
        // tem de esperar o evento terminar para não travar o navegador.
        try { ((Action<nint, nint>)GCHandle.FromIntPtr(self->Action).Target!)(a, b); }
        catch (Exception e) { SynchronizationContext.Current?.Post(_ => Application.OnThreadException(e), null); }
        return 0;
    }
}

internal static class WebView2
{
    private static Task<ComObject>? _environment;

    /// <summary>O ambiente (processo do navegador) é um só para todas as janelas.</summary>
    public static async Task<ComObject> GetEnvironmentAsync(string userData)
    {
        try { return await (_environment ??= CreateEnvironmentAsync(userData)); }
        catch { _environment = null; throw; } // permite tentar de novo
    }

    /// <summary>Solta o ambiente depois da última janela, para o processo do navegador terminar.</summary>
    public static void Release()
    {
        if (_environment is { IsCompletedSuccessfully: true } environment) environment.Result.Dispose();
        _environment = null;
    }

    private static Task<ComObject> CreateEnvironmentAsync(string userData)
    {
        var (handler, result) = Completion("4e8a3389-c9d8-4bd2-b6b5-124fee6cc14d");
        try { Marshal.ThrowExceptionForHR(CreateCoreWebView2EnvironmentWithOptions(null, userData, 0, handler)); }
        finally { Marshal.Release(handler); }
        return result;
    }

    public static Task<ComObject> CreateControllerAsync(ComObject environment, nint window, bool inPrivate)
    {
        // Sem suporte ao modo privado não abre: gravaria logins que a pessoa pediu para não gravar.
        using var modern = inPrivate ? environment.Query("ee0eb9df-6f12-46ce-b53f-3f47b9c928e0")
            ?? throw new InvalidOperationException("O modo privado precisa de uma versão mais nova do Edge WebView2.") : null;
        using var options = modern?.GetObject(20);
        options?.Call(6, 1);
        var (handler, result) = Completion("6c4819f3-c9b7-4260-8127-c9f5bde7f68c");
        try
        {
            if (modern is null) environment.Call(3, window, handler);
            else modern.Call(21, window, options!.Pointer, handler);
        }
        finally { Marshal.Release(handler); }
        return result;
    }

    private static (nint, Task<ComObject>) Completion(string handlerId)
    {
        var source = new TaskCompletionSource<ComObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        return (ComHandler.Create(new Guid(handlerId), (error, value) =>
        {
            if (Marshal.GetExceptionForHR((int)error) is { } e) source.TrySetException(e);
            else source.TrySetResult(ComObject.Borrow(value));
        }), source.Task);
    }

    [DllImport("WebView2Loader", CharSet = CharSet.Unicode)]
    private static extern int CreateCoreWebView2EnvironmentWithOptions(string? browserFolder, string userData, nint options, nint handler);
}
