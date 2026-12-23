<#
Runs a program on a separate, invisible Windows desktop and waits for it.
Its windows never appear on your screen, and it cannot reach your mouse or keyboard.
#>
param([Parameter(Mandatory)][string]$Exe, [string]$Arguments = '', [string]$Out = '', [int]$Seconds = 120)
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class HiddenDesk {
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct SI { public int cb; public string r1, desktop, title; public int x,y,xs,ys,xc,yc,fill,flags; public short show,r2; public IntPtr r3,i,o,e; }
  [StructLayout(LayoutKind.Sequential)] struct PI { public IntPtr p,t; public int pid,tid; }
  [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateDesktopW(string n, IntPtr d, IntPtr m, int f, uint a, IntPtr s);
  [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr d);
  [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool CreateProcessW(string a, string c, IntPtr p, IntPtr t, bool inh, uint f, IntPtr e, string d, ref SI s, out PI i);
  [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
  [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out int c);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  public static int Run(string name, string cmd, string dir, int ms) {
    IntPtr d = CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
    if (d == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
    try {
      SI s = new SI(); s.cb = Marshal.SizeOf(typeof(SI)); s.desktop = "WinSta0\\" + name; PI p;
      if (!CreateProcessW(null, cmd, IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero, dir, ref s, out p)) throw new System.ComponentModel.Win32Exception();
      int code = -1;
      if (WaitForSingleObject(p.p, (uint)ms) == 0) GetExitCodeProcess(p.p, out code); else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("taskkill", "/PID " + p.pid + " /T /F") { CreateNoWindow = true, UseShellExecute = false }).WaitForExit();
      CloseHandle(p.p); CloseHandle(p.t); return code;
    } finally { CloseDesktop(d); }
  }
}
'@
$exePath = (Resolve-Path $Exe).Path
$cmd = if ($Out) { "cmd.exe /d /s /c `"`"$exePath`" $Arguments > `"$Out`" 2>&1`"" } else { "`"$exePath`" $Arguments" }
$code = [HiddenDesk]::Run("FreeFallTest$PID", $cmd, (Split-Path $exePath), $Seconds * 1000)
if ($Out) { Get-Content $Out }
exit $code
