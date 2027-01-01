[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Executable,
    [Parameter(Mandatory = $true)][string]$Arguments,
    [int]$TimeoutSeconds = 900
)

# 자체 검사를 사용자 화면과 분리된 데스크톱에서 실행합니다. 검사나 그 자식 프로세스가 만든 창도 화면에 나타나지 않습니다.
$ErrorActionPreference = 'Stop'
if (-not ('HiddenCheck' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

public static class HiddenCheck
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size; public string Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, ReservedSize; public IntPtr ReservedData, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInfo { public IntPtr Process, Thread; public int ProcessId, ThreadId; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateDesktop(string name, string device, IntPtr mode, uint flags, uint access, IntPtr security);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcess(string file, StringBuilder command, IntPtr process, IntPtr thread, bool inherit, uint flags, IntPtr environment, string directory, ref StartupInfo startup, out ProcessInfo info);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr process, out int code);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

    public static int Run(string file, string arguments, string directory, int seconds)
    {
        string name = "CodexUsageMeter-Check-" + Guid.NewGuid().ToString("N");
        IntPtr desktop = CreateDesktop(name, null, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new Win32Exception();
        try
        {
            StartupInfo startup = new StartupInfo { Desktop = name, Flags = 1, Show = 0 };
            startup.Size = Marshal.SizeOf(typeof(StartupInfo));
            ProcessInfo info;
            const uint NoConsoleWindow = 0x08000000;
            if (!CreateProcess(file, new StringBuilder("\"" + file + "\" " + arguments), IntPtr.Zero, IntPtr.Zero, false, NoConsoleWindow, IntPtr.Zero, directory, ref startup, out info)) throw new Win32Exception();
            try
            {
                if (WaitForSingleObject(info.Process, (uint)seconds * 1000) != 0) { TerminateProcess(info.Process, 1); throw new TimeoutException("검사가 " + seconds + "초 안에 끝나지 않았습니다."); }
                int code; GetExitCodeProcess(info.Process, out code); return code;
            }
            finally { CloseHandle(info.Thread); CloseHandle(info.Process); }
        }
        finally { CloseDesktop(desktop); }
    }
}
'@
}
exit [HiddenCheck]::Run((Resolve-Path -LiteralPath $Executable).Path, $Arguments, (Get-Location).Path, $TimeoutSeconds)
