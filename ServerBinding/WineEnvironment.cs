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

using System.Runtime.InteropServices;

namespace CbmrWebAdmin.ServerBinding;

internal static class WineEnvironment
{
    public static string? GetVersion()
    {
        if (!OperatingSystem.IsWindows() ||
            !NativeLibrary.TryGetExport(GetModuleHandle("ntdll.dll"), "wine_get_version", out IntPtr address))
            return null;

        var getVersion = Marshal.GetDelegateForFunctionPointer<GetWineVersion>(address);
        return Marshal.PtrToStringUTF8(getVersion());
    }

    public static string? GetPrefix()
    {
        string? prefix = Environment.GetEnvironmentVariable("WINEPREFIX");
        if (string.IsNullOrEmpty(prefix) && Environment.GetEnvironmentVariable("WINE_HOST_HOME") is { Length: > 0 } home)
            prefix = home.TrimEnd('/') + "/.wine";
        return prefix;
    }

    public static string? GetUnixPath(string windowsPath)
    {
        if (!NativeLibrary.TryGetExport(GetModuleHandle("kernel32.dll"), "wine_get_unix_file_name", out IntPtr address))
            return null;

        var getUnixPath = Marshal.GetDelegateForFunctionPointer<GetWineUnixPath>(address);
        IntPtr path = getUnixPath(windowsPath);
        if (path == IntPtr.Zero) return null;

        try
        {
            return Marshal.PtrToStringUTF8(path);
        }
        finally
        {
            HeapFree(GetProcessHeap(), 0, path);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GetWineVersion();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GetWineUnixPath([MarshalAs(UnmanagedType.LPWStr)] string dosPath);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr GetModuleHandle(string moduleName);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetProcessHeap();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HeapFree(IntPtr heap, uint flags, IntPtr memory);
}
