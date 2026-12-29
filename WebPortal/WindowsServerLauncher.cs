// Copyright 2026 ZiYueCommentary
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CbmrWebAdmin.WebPortal;

[SupportedOSPlatform("windows")]
internal static class WindowsServerLauncher
{
    private const uint CreateNewConsole = 0x0010;
    private const uint CreateUnicodeEnvironment = 0x0400;
    private const uint WaitObject0 = 0;
    private const uint WaitTimeout = 258;

    public static (SafeProcessHandle Handle, int ProcessId) Start(string executable)
    {
        StringBuilder commandLine = new($"\"{executable}\"");
        string workingDirectory = Path.GetDirectoryName(executable)!;

        IntPtr environment = IntPtr.Zero;
        uint creationFlags = CreateNewConsole;
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate);
            if (CreateEnvironmentBlock(out environment, identity.AccessToken, inherit: true))
            {
                creationFlags |= CreateUnicodeEnvironment;
            }
            else
            {
                environment = IntPtr.Zero;
            }
        }
        catch (Exception)
        {
            environment = IntPtr.Zero;
        }

        try
        {
            StartupInfo startupInfo = new() { Size = Marshal.SizeOf<StartupInfo>() };
            if (!CreateProcess(executable, commandLine, IntPtr.Zero, IntPtr.Zero, inheritHandles: false,
                    creationFlags, environment, workingDirectory, ref startupInfo,
                    out ProcessInformation process))
                throw new Win32Exception();

            SafeProcessHandle processHandle = new(process.Process, ownsHandle: true);
            using SafeWaitHandle thread = new(process.Thread, ownsHandle: true);
            return (processHandle, checked((int)process.ProcessId));
        }
        finally
        {
            if (environment != IntPtr.Zero)
            {
                DestroyEnvironmentBlock(environment);
            }
        }
    }

    public static void ThrowIfExited(SafeProcessHandle process)
    {
        switch (WaitForSingleObject(process, 0))
        {
            case WaitTimeout:
                return;
            case WaitObject0:
                if (!GetExitCodeProcess(process, out int exitCode))
                    throw new Win32Exception();
                throw new ServerProcessExitedException(exitCode);
            default:
                throw new Win32Exception();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved;
        public IntPtr Desktop;
        public IntPtr Title;
        public int X;
        public int Y;
        public int XSize;
        public int YSize;
        public int XCountChars;
        public int YCountChars;
        public int FillAttribute;
        public int Flags;
        public short ShowWindow;
        public short Reserved2Size;
        public IntPtr Reserved2;
        public IntPtr StandardInput;
        public IntPtr StandardOutput;
        public IntPtr StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process;
        public IntPtr Thread;
        public uint ProcessId;
        public uint ThreadId;
    }

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateEnvironmentBlock(out IntPtr environment, SafeAccessTokenHandle token,
        [MarshalAs(UnmanagedType.Bool)] bool inherit);

    [DllImport("userenv.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyEnvironmentBlock(IntPtr environment);

    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, ExactSpelling = true,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcess(string applicationName, StringBuilder commandLine,
        IntPtr processAttributes, IntPtr threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags, IntPtr environment, string currentDirectory, ref StartupInfo startupInfo,
        out ProcessInformation processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out int exitCode);
}
