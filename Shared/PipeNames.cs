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

using System.IO.Pipes;
using System.Security.Principal;

namespace CbmrWebAdmin.Shared;

public static class PipeNames
{
    public const string Default = "CbmrWebAdmin";

    public static string Resolve(string? pipeName) => string.IsNullOrWhiteSpace(pipeName) ? Default : pipeName;

    public static NamedPipeClientStream CreateClient(string pipeName, PipeDirection direction) =>
        new(".", pipeName, direction,
            PipeOptions.Asynchronous | (OperatingSystem.IsWindows() ? PipeOptions.None : PipeOptions.CurrentUserOnly),
            TokenImpersonationLevel.Identification);

    public static void VerifyServerOwner(NamedPipeClientStream pipe)
    {
        if (!OperatingSystem.IsWindows()) return;

        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        if (identity.User is not { } user ||
            !user.Equals(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier))))
            throw new UnauthorizedAccessException("The pipe server is not owned by the deployment account.");
    }
}
