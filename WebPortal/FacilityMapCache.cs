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

using CbmrWebAdmin.Shared;

namespace CbmrWebAdmin.WebPortal;

public sealed class FacilityMapCache(PipeGateway pipeGateway, PipeConnectionState connectionState) : IDisposable
{
    private readonly SemaphoreSlim _layoutLock = new(1, 1);
    private MapLayoutResponse? _cachedLayout;

    public void Clear()
    {
        _cachedLayout = null;
    }

    public async Task<MapLayoutResponse> GetLayoutAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        if (!connectionState.IsConnected)
        {
            Clear();
            return new MapLayoutResponse();
        }

        if (!forceRefresh && _cachedLayout is { Rooms.Count: > 0 } cached)
        {
            return cached;
        }

        await _layoutLock.WaitAsync(cancellationToken);
        try
        {
            if (!forceRefresh && _cachedLayout is { Rooms.Count: > 0 } rechecked)
            {
                return rechecked;
            }

            MapLayoutResponse layout = await pipeGateway.SendAsync<MapLayoutResponse>(
                PipeMessageType.GetMapLayout,
                cancellationToken);
            _cachedLayout = layout;
            return layout;
        }
        finally
        {
            _layoutLock.Release();
        }
    }

    public void Dispose()
    {
        _layoutLock.Dispose();
    }
}
