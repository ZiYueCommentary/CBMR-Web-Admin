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

using System.Runtime.Versioning;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Win32;

namespace CbmrWebAdmin.WebPortal;

internal sealed class ServerLaunchStore(
    IWebHostEnvironment environment,
    IDataProtectionProvider dataProtection,
    ILogger<ServerLaunchStore> logger)
{
    private const string ValueName = "Launch";

    [SupportedOSPlatform("windows")]
    public ServerLaunchInfo? Load(string pipeName)
    {
        try
        {
            (RegistryKey hive, string path) = GetLocation(pipeName);
            using RegistryKey? key = hive.OpenSubKey(path);
            if (key?.GetValue(ValueName) is not byte[] protectedLaunch) return null;

            return JsonSerializer.Deserialize<ServerLaunchInfo>(
                CreateProtector(hive, path).Unprotect(protectedLaunch));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or SecurityException or CryptographicException or JsonException)
        {
            logger.LogWarning(exception, "Could not load the saved server launch information.");
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    public void Save(string pipeName, ServerLaunchInfo launch)
    {
        try
        {
            (RegistryKey hive, string path) = GetLocation(pipeName);
            using RegistryKey key = hive.CreateSubKey(path, writable: true);
            byte[] protectedLaunch = CreateProtector(hive, path).Protect(JsonSerializer.SerializeToUtf8Bytes(launch));
            key.SetValue(ValueName, protectedLaunch, RegistryValueKind.Binary);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or SecurityException or CryptographicException)
        {
            logger.LogWarning(exception, "Could not save the server launch information.");
        }
    }

    [SupportedOSPlatform("windows")]
    private (RegistryKey Hive, string Path) GetLocation(string pipeName)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new SecurityException("Could not determine the Windows account.");
        RegistryKey hive = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)
            ? Registry.LocalMachine
            : Registry.CurrentUser;
        string instance = Path.TrimEndingDirectorySeparator(environment.ContentRootPath) + "\n" + pipeName;
        string instanceKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(instance.ToUpperInvariant())));
        return (hive, $@"SOFTWARE\ZiYueCommentary\CBMR Web Admin\ForceRestart\{sid}\{instanceKey}");
    }

    [SupportedOSPlatform("windows")]
    private IDataProtector CreateProtector(RegistryKey hive, string path) =>
        dataProtection.CreateProtector("CBMR Web Admin Force Restart", hive.Name, path);
}
