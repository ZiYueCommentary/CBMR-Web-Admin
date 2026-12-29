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
using CbmrWebAdmin.Shared;

namespace CbmrWebAdmin.WebPortal;

public sealed class FacilityMapCache(PipeGateway pipeGateway, PipeConnectionState connectionState) : IDisposable
{
    private static readonly TimeSpan SnapshotCacheDuration = TimeSpan.FromMilliseconds(750);

    private sealed record CachedSnapshot(MapSnapshotResponse Data, long Timestamp);

    private readonly SemaphoreSlim _layoutLock = new(1, 1);
    private readonly SemaphoreSlim _snapshotLock = new(1, 1);

    private long _generation;
    private MapLayoutResponse? _cachedLayout;
    private CachedSnapshot? _cachedSnapshot;

    public void Clear()
    {
        Interlocked.Increment(ref _generation);
        Volatile.Write(ref _cachedLayout, null);
        Volatile.Write(ref _cachedSnapshot, null);
    }

    public async Task<MapLayoutResponse> GetLayoutAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        if (!connectionState.IsConnected)
        {
            Clear();
            return new MapLayoutResponse();
        }

        if (!forceRefresh && Volatile.Read(ref _cachedLayout) is { Rooms.Count: > 0 } cached)
        {
            return cached;
        }

        await _layoutLock.WaitAsync(cancellationToken);
        try
        {
            if (!forceRefresh && Volatile.Read(ref _cachedLayout) is { Rooms.Count: > 0 } rechecked)
            {
                return rechecked;
            }

            long generation = Volatile.Read(ref _generation);
            MapLayoutResponse layout = await pipeGateway.SendAsync<MapLayoutResponse>(
                PipeMessageType.GetMapLayout,
                cancellationToken);
            if (Volatile.Read(ref _generation) == generation)
            {
                Volatile.Write(ref _cachedLayout, layout);
            }
            return layout;
        }
        finally
        {
            _layoutLock.Release();
        }
    }

    public async Task<MapSnapshotResponse> GetSnapshotAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        if (!connectionState.IsConnected)
        {
            Clear();
            return new MapSnapshotResponse();
        }

        if (!forceRefresh && Volatile.Read(ref _cachedSnapshot) is { } cached &&
            Stopwatch.GetElapsedTime(cached.Timestamp) < SnapshotCacheDuration)
        {
            return cached.Data;
        }

        await _snapshotLock.WaitAsync(cancellationToken);
        try
        {
            if (!forceRefresh && Volatile.Read(ref _cachedSnapshot) is { } rechecked &&
                Stopwatch.GetElapsedTime(rechecked.Timestamp) < SnapshotCacheDuration)
            {
                return rechecked.Data;
            }

            long generation = Volatile.Read(ref _generation);
            MapSnapshotResponse snapshot = await pipeGateway.SendAsync<MapSnapshotResponse>(
                PipeMessageType.GetMapSnapshot,
                cancellationToken);
            if (Volatile.Read(ref _generation) == generation)
            {
                Volatile.Write(ref _cachedSnapshot, new CachedSnapshot(snapshot, Stopwatch.GetTimestamp()));
            }
            return snapshot;
        }
        finally
        {
            _snapshotLock.Release();
        }
    }

    public void Dispose()
    {
        _layoutLock.Dispose();
        _snapshotLock.Dispose();
    }
}
