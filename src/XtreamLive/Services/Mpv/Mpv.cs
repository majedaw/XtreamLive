using System.Runtime.InteropServices;

namespace XtreamLive.Services.Mpv;

/// <summary>Raw libmpv (client API 2.x) functions.</summary>
internal static class MpvNative
{
    private const string Lib = "libmpv-2.dll";

    public const int FORMAT_STRING = 1, FORMAT_FLAG = 3, FORMAT_INT64 = 4, FORMAT_DOUBLE = 5;

    public const int EVENT_NONE = 0, EVENT_SHUTDOWN = 1, EVENT_START_FILE = 6, EVENT_END_FILE = 7,
                     EVENT_FILE_LOADED = 8, EVENT_IDLE = 11, EVENT_VIDEO_RECONFIG = 17,
                     EVENT_PLAYBACK_RESTART = 21, EVENT_PROPERTY_CHANGE = 22;

    public const int END_EOF = 0, END_STOP = 2, END_QUIT = 3, END_ERROR = 4, END_REDIRECT = 5;

    [StructLayout(LayoutKind.Sequential)]
    public struct mpv_event
    {
        public int event_id;
        public int error;
        public ulong reply_userdata;
        public IntPtr data;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct mpv_event_end_file
    {
        public int reason;
        public int error;
        public long playlist_entry_id;
        public long playlist_insert_id;
        public int playlist_insert_num_entries;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct mpv_event_property
    {
        public IntPtr name;
        public int format;
        public IntPtr data;
    }

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr mpv_create();
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int mpv_initialize(IntPtr ctx);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern void mpv_terminate_destroy(IntPtr ctx);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr mpv_error_string(int error);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern void mpv_free(IntPtr data);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern void mpv_wakeup(IntPtr ctx);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_option_string(IntPtr ctx, byte[] name, byte[] data);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_property_string(IntPtr ctx, byte[] name, byte[] data);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_command(IntPtr ctx, IntPtr[] args);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_command_async(IntPtr ctx, ulong replyUserdata, IntPtr[] args);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_get_property(IntPtr ctx, byte[] name, int format, out double data);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_get_property(IntPtr ctx, byte[] name, int format, out long data);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_get_property(IntPtr ctx, byte[] name, int format, out int data);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_get_property_string(IntPtr ctx, byte[] name);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_observe_property(IntPtr ctx, ulong replyUserdata, byte[] name, int format);

    public static byte[] U8(string s)
    {
        var b = System.Text.Encoding.UTF8.GetBytes(s);
        Array.Resize(ref b, b.Length + 1); // NUL terminator
        return b;
    }
}

/// <summary>Why a file stopped playing.</summary>
public enum MpvEndReason { Eof, Stop, Quit, Error, Redirect, Other }

/// <summary>
/// Small, thread-safe wrapper around one libmpv player instance.
/// Events are raised on mpv's own event thread (never the UI thread).
/// </summary>
public sealed class MpvPlayer : IDisposable
{
    private IntPtr _ctx;
    private Thread? _eventThread;
    private volatile bool _closing;

    public event Action? FileLoaded;
    public event Action? PlaybackRestart;
    public event Action<MpvEndReason, string?>? EndFile;
    public event Action<string>? PropertyChanged;

    public bool IsAlive => _ctx != IntPtr.Zero && !_closing;

    public MpvPlayer()
    {
        _ctx = MpvNative.mpv_create();
        if (_ctx == IntPtr.Zero) throw new InvalidOperationException("Could not start the mpv player engine.");
    }

    public void SetOption(string name, string value)
    {
        int r = MpvNative.mpv_set_option_string(_ctx, MpvNative.U8(name), MpvNative.U8(value));
        if (r < 0) Services.PlaybackLog.Write($"mpv option {name}={value} rejected: {ErrorText(r)}");
    }

    public void Initialize()
    {
        int r = MpvNative.mpv_initialize(_ctx);
        if (r < 0) throw new InvalidOperationException("mpv failed to start: " + ErrorText(r));
        _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "mpv events" };
        _eventThread.Start();
    }

    public void Observe(string property, int format = MpvNative.FORMAT_STRING)
    {
        if (!IsAlive) return;
        MpvNative.mpv_observe_property(_ctx, 0, MpvNative.U8(property), format);
    }

    /// <summary>Run a command and wait for it (e.g. "loadfile", url, "replace").</summary>
    public int Command(params string[] args) => RunCommand(false, args);

    /// <summary>Queue a command without waiting (never blocks the caller).</summary>
    public int CommandAsync(params string[] args) => RunCommand(true, args);

    private int RunCommand(bool async, string[] args)
    {
        if (!IsAlive) return -1;
        var ptrs = new IntPtr[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                var b = MpvNative.U8(args[i]);
                ptrs[i] = Marshal.AllocHGlobal(b.Length);
                Marshal.Copy(b, 0, ptrs[i], b.Length);
            }
            ptrs[args.Length] = IntPtr.Zero;
            return async ? MpvNative.mpv_command_async(_ctx, 0, ptrs) : MpvNative.mpv_command(_ctx, ptrs);
        }
        finally
        {
            foreach (var p in ptrs) if (p != IntPtr.Zero) Marshal.FreeHGlobal(p);
        }
    }

    public void SetProperty(string name, string value)
    {
        if (!IsAlive) return;
        MpvNative.mpv_set_property_string(_ctx, MpvNative.U8(name), MpvNative.U8(value));
    }

    public double? GetDouble(string name)
    {
        if (!IsAlive) return null;
        return MpvNative.mpv_get_property(_ctx, MpvNative.U8(name), MpvNative.FORMAT_DOUBLE, out double v) >= 0 ? v : null;
    }

    public long? GetLong(string name)
    {
        if (!IsAlive) return null;
        return MpvNative.mpv_get_property(_ctx, MpvNative.U8(name), MpvNative.FORMAT_INT64, out long v) >= 0 ? v : null;
    }

    public bool? GetFlag(string name)
    {
        if (!IsAlive) return null;
        return MpvNative.mpv_get_property(_ctx, MpvNative.U8(name), MpvNative.FORMAT_FLAG, out int v) >= 0 ? v != 0 : null;
    }

    public string? GetString(string name)
    {
        if (!IsAlive) return null;
        var p = MpvNative.mpv_get_property_string(_ctx, MpvNative.U8(name));
        if (p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(p); }
        finally { MpvNative.mpv_free(p); }
    }

    public static string ErrorText(int error) =>
        Marshal.PtrToStringUTF8(MpvNative.mpv_error_string(error)) ?? error.ToString();

    private void EventLoop()
    {
        while (!_closing)
        {
            var ptr = MpvNative.mpv_wait_event(_ctx, 1.0);
            if (ptr == IntPtr.Zero) continue;
            var ev = Marshal.PtrToStructure<MpvNative.mpv_event>(ptr);
            try
            {
                switch (ev.event_id)
                {
                    case MpvNative.EVENT_NONE:
                        break;
                    case MpvNative.EVENT_SHUTDOWN:
                        return;
                    case MpvNative.EVENT_FILE_LOADED:
                        FileLoaded?.Invoke();
                        break;
                    case MpvNative.EVENT_PLAYBACK_RESTART:
                        PlaybackRestart?.Invoke();
                        break;
                    case MpvNative.EVENT_END_FILE when ev.data != IntPtr.Zero:
                        var ef = Marshal.PtrToStructure<MpvNative.mpv_event_end_file>(ev.data);
                        var reason = ef.reason switch
                        {
                            MpvNative.END_EOF => MpvEndReason.Eof,
                            MpvNative.END_STOP => MpvEndReason.Stop,
                            MpvNative.END_QUIT => MpvEndReason.Quit,
                            MpvNative.END_ERROR => MpvEndReason.Error,
                            MpvNative.END_REDIRECT => MpvEndReason.Redirect,
                            _ => MpvEndReason.Other,
                        };
                        EndFile?.Invoke(reason, ef.error < 0 ? ErrorText(ef.error) : null);
                        break;
                    case MpvNative.EVENT_PROPERTY_CHANGE when ev.data != IntPtr.Zero:
                        var pc = Marshal.PtrToStructure<MpvNative.mpv_event_property>(ev.data);
                        var name = Marshal.PtrToStringUTF8(pc.name);
                        if (name is not null) PropertyChanged?.Invoke(name);
                        break;
                }
            }
            catch (Exception ex)
            {
                Services.PlaybackLog.Write("mpv event handler error: " + ex.Message);
            }
        }
    }

    public void Dispose()
    {
        if (_ctx == IntPtr.Zero) return;
        _closing = true;
        MpvNative.mpv_wakeup(_ctx);
        _eventThread?.Join(3000);
        var ctx = _ctx;
        _ctx = IntPtr.Zero;
        MpvNative.mpv_terminate_destroy(ctx);
    }
}
