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

using System.Diagnostics;

namespace CbmrWebAdmin.WebPortal;

internal sealed class WineServerRestarter : IServerRestarter
{
    public async Task RestartAsync(ServerRestartTarget target)
    {
        string executable = target.Path;
        string prefix = target.WinePrefix!;
        if (!File.Exists(executable))
            throw new FileNotFoundException("The server executable does not exist.", executable);
        if (!Directory.Exists(prefix))
            throw new DirectoryNotFoundException($"The Wine prefix does not exist: {prefix}");

        using (CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15)))
        {
            int killExitCode = await RunWineServerAsync(target, "-k", timeout.Token);
            // Wineserver returns 1 when this prefix is already stopped.
            if (killExitCode is not (0 or 1))
                throw new InvalidOperationException($"wineserver -k exited with code {killExitCode}.");

            int waitExitCode = await RunWineServerAsync(target, "-w", timeout.Token);
            if (waitExitCode != 0)
                throw new InvalidOperationException($"wineserver -w exited with code {waitExitCode}.");
        }

        ProcessStartInfo launch = CreateStartInfo(target, "wine", executable);
        using Process server = Process.Start(launch) ?? throw new InvalidOperationException("Could not start Wine.");
        await Task.Delay(TimeSpan.FromSeconds(2));
        if (server.HasExited)
            throw new ServerProcessExitedException(server.ExitCode);
    }

    private static async Task<int> RunWineServerAsync(
        ServerRestartTarget target, string argument, CancellationToken cancellationToken)
    {
        using Process process = Process.Start(CreateStartInfo(target, "wineserver", argument))
            ?? throw new InvalidOperationException("Could not start wineserver.");
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill();
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
            }

            throw;
        }
    }

    private static ProcessStartInfo CreateStartInfo(ServerRestartTarget target, string program, string argument)
    {
        ProcessStartInfo info = new(program)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(target.Path)!
        };
        info.ArgumentList.Add(argument);
        info.Environment.Clear();
        foreach (string name in new[] { "HOME", "PATH", "DISPLAY", "WAYLAND_DISPLAY", "XAUTHORITY", "XDG_RUNTIME_DIR" })
        {
            if (Environment.GetEnvironmentVariable(name) is { } value)
                info.Environment[name] = value;
        }

        info.Environment["WINEPREFIX"] = target.WinePrefix!;
        return info;
    }
}
