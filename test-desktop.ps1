# Starts a program on a desktop of its own that nobody sees. There it cannot take the focus, and it is not told of
# every change to the screens: a monitor that kept reconnecting stopped the game's window completely.
Add-Type @'
using System; using System.Diagnostics; using System.Runtime.InteropServices;
public static class OwnDesktop {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Startup { public int cb; public string reserved, desktop, title; public int x, y, w, h, cw, ch, fill, flags; public short show, reserved2; public IntPtr reserved3, stdin, stdout, stderr; }
    [StructLayout(LayoutKind.Sequential)] struct Info { public IntPtr process, thread; public int pid, tid; }
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcessW(string app, System.Text.StringBuilder line, IntPtr a, IntPtr b, bool inherit, uint flags, IntPtr env, string dir, ref Startup s, out Info i);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    static IntPtr desktop;   // gone when this PowerShell and the program have ended
    public static Process Start(string exe, string args, string dir) {
        if (desktop == IntPtr.Zero) desktop = CreateDesktopW("HotdVrTest", IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        var s = new Startup { desktop = "HotdVrTest" }; s.cb = Marshal.SizeOf(typeof(Startup)); Info i;
        if (!CreateProcessW(null, new System.Text.StringBuilder("\"" + exe + "\" " + args), IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, dir, ref s, out i)) throw new System.ComponentModel.Win32Exception();
        var p = Process.GetProcessById(i.pid); var keep = p.Handle; CloseHandle(i.process); CloseHandle(i.thread); return p;
    }
}
'@
