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

namespace CbmrWebAdmin.WebPortal;

public sealed class PipeConnectionState
{
    private int _isConnected;
    private ServerRestartTarget? _restartTarget;

    public event Action? StateChanged;

    public bool IsConnected
    {
        get => Volatile.Read(ref _isConnected) != 0;
        internal set
        {
            int next = value ? 1 : 0;
            if (Interlocked.Exchange(ref _isConnected, next) == next) return;
            NotifyStateChanged();
        }
    }

    internal ServerRestartTarget? RestartTarget
    {
        get => Volatile.Read(ref _restartTarget);
        set => Volatile.Write(ref _restartTarget, value);
    }

    private void NotifyStateChanged()
    {
        if (StateChanged is not { } handlers) return;
        foreach (Action handler in handlers.GetInvocationList())
        {
            try { handler(); }
            catch { }
        }
    }
}
