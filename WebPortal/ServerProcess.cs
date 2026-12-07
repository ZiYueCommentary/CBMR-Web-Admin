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
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CbmrWebAdmin.WebPortal;

internal sealed record ServerRestartTarget(int ProcessId, DateTime StartedAtUtc, string Path,
    string? WorkingDirectory, string[]? Arguments);

internal sealed class ServerProcessExitedException(int exitCode)
    : InvalidOperationException($"The server process exited during startup with code {exitCode}.")
{
    public int ExitCode { get; } = exitCode;
}

internal static class ServerProcess
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ErrorInsufficientBuffer = 122;
    private static readonly object CacheLock = new();
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
    private static readonly Dictionary<string, int> ProcessIds = new(PathComparer);
    private static readonly SemaphoreSlim RestartLock = new(1, 1);

    private static bool MatchesPath(Process process, string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return false;

        try
        {
            string? processPath;
            if (OperatingSystem.IsWindows())
            {
                using SafeProcessHandle handle = OpenProcess(ProcessQueryLimitedInformation, false, process.Id);
                if (handle.IsInvalid) return false;
                processPath = ReadWindowsImagePath(handle);
            }
            else
            {
                processPath = process.MainModule?.FileName;
            }
            return processPath is not null && !process.HasExited &&
                   PathComparer.Equals(Path.GetFullPath(processPath), Path.GetFullPath(targetPath));
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException
            or NotSupportedException or UnauthorizedAccessException or ArgumentException or IOException)
        {
            return false;
        }
    }

    public static bool IsRunning(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return false;

        lock (CacheLock)
        {
            return IsRunningCore(targetPath);
        }
    }

    public static async Task<string> ForceRestartAsync(ServerRestartTarget target)
    {
        if (!RestartLock.Wait(0))
            throw new InvalidOperationException("A force restart is already in progress.");

        try
        {
            string executable = target.Path;
            using Process? previous = OpenRunningProcess(target);

            using FileStream executableFile = File.Open(executable, FileMode.Open, FileAccess.Read, FileShare.Read);
            string workingDirectory = target.WorkingDirectory ?? Path.GetDirectoryName(executable)!;
            if (!Path.IsPathFullyQualified(workingDirectory) || !Directory.Exists(workingDirectory))
                throw new InvalidOperationException("The server working directory does not exist.");

            ProcessStartInfo startInfo = new(executable)
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = false
            };

            foreach (string argument in target.Arguments ?? [])
                startInfo.ArgumentList.Add(argument);

            if (previous is not null)
            {
                try
                {
                    previous.Kill(entireProcessTree: true);
                }
                catch (Exception exception) when ((exception is InvalidOperationException or Win32Exception) &&
                                                  previous.HasExited)
                {
                }
                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
                await previous.WaitForExitAsync(timeout.Token);
            }

            using Process started = Process.Start(startInfo)
                                    ?? throw new InvalidOperationException("No server process was started.");
            await Task.Delay(TimeSpan.FromSeconds(2));
            if (started.HasExited)
                throw new ServerProcessExitedException(started.ExitCode);
            return executable;
        }
        finally
        {
            RestartLock.Release();
        }
    }

    private static Process? OpenRunningProcess(ServerRestartTarget target)
    {
        if (target.ProcessId == Environment.ProcessId)
            throw new InvalidOperationException("The portal cannot force stop itself.");

        Process process;
        try
        {
            process = Process.GetProcessById(target.ProcessId);
        }
        catch (ArgumentException)
        {
            return null;
        }

        bool keepOpen = false;
        try
        {
            if (process.HasExited) return null;
            _ = process.SafeHandle;
            if (process.HasExited || process.StartTime.ToUniversalTime() != target.StartedAtUtc) return null;

            keepOpen = true;
            return process;
        }
        catch (Exception exception) when ((exception is InvalidOperationException or Win32Exception) &&
                                          process.HasExited)
        {
            return null;
        }
        finally
        {
            if (!keepOpen) process.Dispose();
        }
    }

    private static bool IsRunningCore(string targetPath)
    {
        if (ProcessIds.TryGetValue(targetPath, out int processId))
        {
            try
            {
                using Process cachedProcess = Process.GetProcessById(processId);
                if (MatchesPath(cachedProcess, targetPath)) return true;
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                or Win32Exception or NotSupportedException)
            {
            }

            ProcessIds.Remove(targetPath);
        }

        Process[] processes;
        try
        {
            processes = OperatingSystem.IsWindows()
                ? Process.GetProcessesByName(Path.GetFileNameWithoutExtension(targetPath))
                : Process.GetProcesses();
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException
            or UnauthorizedAccessException)
        {
            return false;
        }

        try
        {
            foreach (Process process in processes)
            {
                if (!MatchesPath(process, targetPath)) continue;

                ProcessIds[targetPath] = process.Id;
                return true;
            }

            return false;
        }
        finally
        {
            foreach (Process process in processes)
            {
                process.Dispose();
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static string ReadWindowsImagePath(SafeProcessHandle handle)
    {
        const int maxPathLength = 32768;
        for (int capacity = 260; ; capacity = Math.Min(capacity * 2, maxPathLength))
        {
            StringBuilder path = new(capacity);
            int length = path.Capacity;
            if (QueryFullProcessImageName(handle, 0, path, ref length))
                return path.ToString();

            int error = Marshal.GetLastWin32Error();
            if (error != ErrorInsufficientBuffer || capacity == maxPathLength)
                throw new Win32Exception(error);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        int processId);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, StringBuilder path,
        ref int size);
}
