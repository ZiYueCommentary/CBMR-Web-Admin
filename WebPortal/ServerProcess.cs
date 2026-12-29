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

internal sealed record ServerRestartTarget(int ProcessId, DateTime StartedAtUtc, string Path);

internal sealed class ServerProcessExitedException(int exitCode)
    : InvalidOperationException($"The server process exited during startup with code {exitCode}.")
{
    public int ExitCode { get; } = exitCode;
}

internal static class ServerProcess
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ErrorInsufficientBuffer = 122;
    private static readonly TimeSpan RunningCacheDuration = TimeSpan.FromMilliseconds(1500);
    private static readonly object CacheLock = new();
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
    private static readonly Dictionary<string, int> ProcessIds = new(PathComparer);
    private static readonly Dictionary<string, (bool Running, long Timestamp)> RunningCache = new(PathComparer);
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
                if (processPath is not null && processPath.EndsWith(" (deleted)", StringComparison.Ordinal))
                {
                    processPath = processPath[..^" (deleted)".Length];
                }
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

        int? cachedPid;
        lock (CacheLock)
        {
            if (RunningCache.TryGetValue(targetPath, out var cached) &&
                Stopwatch.GetElapsedTime(cached.Timestamp) < RunningCacheDuration)
            {
                return cached.Running;
            }

            cachedPid = ProcessIds.TryGetValue(targetPath, out int pid) ? pid : null;
        }

        (bool running, int? foundPid) = CheckRunning(targetPath, cachedPid);
        lock (CacheLock)
        {
            if (foundPid is { } pid)
                ProcessIds[targetPath] = pid;
            else
                ProcessIds.Remove(targetPath);

            RunningCache[targetPath] = (running, Stopwatch.GetTimestamp());
        }

        return running;
    }

    public static async Task<ServerRestartTarget> ForceRestartAsync(ServerRestartTarget target)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Force restart is supported on Windows only.");

        if (!RestartLock.Wait(0))
            throw new InvalidOperationException("A force restart is already in progress.");

        try
        {
            string executable = target.Path;
            using Process? previous = OpenRunningProcess(target);

            if (!File.Exists(executable))
                throw new FileNotFoundException("The server executable does not exist.", executable);

            if (previous is not null)
            {
                try
                {
                    previous.Kill(entireProcessTree: true);
                }
                catch (Exception exception) when ((exception is InvalidOperationException or Win32Exception or AggregateException) &&
                                                  IsExitedSafely(previous))
                {
                }
                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
                await previous.WaitForExitAsync(timeout.Token);
            }

            (SafeProcessHandle startedHandle, int startedPid) = WindowsServerLauncher.Start(executable);
            using (startedHandle)
            {
                await Task.Delay(TimeSpan.FromSeconds(2));
                WindowsServerLauncher.ThrowIfExited(startedHandle);
                DateTime startedAtUtc = ReadWindowsProcessStartTimeUtc(startedHandle) ?? DateTime.UtcNow;
                lock (CacheLock)
                {
                    ProcessIds[executable] = startedPid;
                    RunningCache[executable] = (true, Stopwatch.GetTimestamp());
                }
                return new ServerRestartTarget(startedPid, startedAtUtc, executable);
            }
        }
        finally
        {
            RestartLock.Release();
        }
    }

    private static bool IsExitedSafely(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static Process? OpenRunningProcess(ServerRestartTarget target)
    {
        if (target.ProcessId == Environment.ProcessId)
            throw new InvalidOperationException("The portal cannot force stop itself.");

        if (OperatingSystem.IsWindows())
        {
            using SafeProcessHandle queryHandle = OpenProcess(ProcessQueryLimitedInformation, false, target.ProcessId);
            if (queryHandle.IsInvalid) return null;

            string? imagePath;
            try
            {
                imagePath = ReadWindowsImagePath(queryHandle);
            }
            catch (Win32Exception)
            {
                return null;
            }

            if (!PathComparer.Equals(Path.GetFullPath(imagePath), Path.GetFullPath(target.Path)))
                return null;

            DateTime? creationUtc = ReadWindowsProcessStartTimeUtc(queryHandle);
            if (creationUtc is null || Math.Abs((creationUtc.Value - target.StartedAtUtc).TotalSeconds) > 2)
                return null;
        }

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
            if (!MatchesPath(process, target.Path)) return null;
            if (!OperatingSystem.IsWindows() &&
                Math.Abs((process.StartTime.ToUniversalTime() - target.StartedAtUtc).TotalSeconds) > 2)
                return null;

            keepOpen = true;
            return process;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            if (!keepOpen) process.Dispose();
        }
    }

    private static (bool Running, int? ProcessId) CheckRunning(string targetPath, int? cachedPid)
    {
        if (cachedPid is { } processId)
        {
            try
            {
                using Process cachedProcess = Process.GetProcessById(processId);
                if (MatchesPath(cachedProcess, targetPath)) return (true, processId);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                or Win32Exception or NotSupportedException)
            {
            }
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
            return (false, null);
        }

        try
        {
            foreach (Process process in processes)
            {
                if (!MatchesPath(process, targetPath)) continue;

                return (true, process.Id);
            }

            return (false, null);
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
    private static DateTime? ReadWindowsProcessStartTimeUtc(SafeProcessHandle handle)
    {
        if (!GetProcessTimes(handle, out long creationFileTime, out _, out _, out _))
            return null;

        return DateTime.FromFileTimeUtc(creationFileTime);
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

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creationTime, out long exitTime,
        out long kernelTime, out long userTime);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, StringBuilder path,
        ref int size);
}
