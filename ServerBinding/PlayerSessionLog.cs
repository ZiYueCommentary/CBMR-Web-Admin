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

using System.Threading.Channels;
using CbmrWebAdmin.ServerBinding.Data;
using CbmrWebAdmin.Shared;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CbmrWebAdmin.ServerBinding;

internal sealed class PlayerSessionLog : IDisposable
{
    private const int BatchSize = 128;
    private const int ChannelCapacity = 2048;
    private const int MaxRetries = 5;

    private readonly Channel<PlayerSessionEntry> _entries = Channel.CreateBounded<PlayerSessionEntry>(
        new BoundedChannelOptions(ChannelCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest
        });
    private readonly ILogger<Metadata> _logger;
    private readonly Task _writer;
    private volatile bool _stopping;

    public PlayerSessionLog(string databasePath, ILogger<Metadata> logger)
    {
        _logger = logger;
        _writer = Task.Run(() => WriteAsync(databasePath));
    }

    public void Enqueue(PlayerSessionEvent sessionEvent, string steamId, string name, string ipAddress)
    {
        _entries.Writer.TryWrite(new PlayerSessionEntry
        {
            SteamId = steamId,
            Name = name,
            IpAddress = ipAddress,
            Event = sessionEvent,
            OccurredAtUtc = DateTime.UtcNow
        });
    }

    private async Task WriteAsync(string databasePath)
    {
        List<PlayerSessionEntry> batch = new(BatchSize);
        try
        {
            while (await _entries.Reader.WaitToReadAsync())
            {
                if (!_stopping) await Task.Delay(TimeSpan.FromMilliseconds(100));

                while (_entries.Reader.TryRead(out PlayerSessionEntry? entry))
                {
                    batch.Add(entry);
                    while (batch.Count < BatchSize && _entries.Reader.TryRead(out entry)) batch.Add(entry);
                    await SaveBatchAsync(databasePath, batch);
                    batch.Clear();
                }
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "The player session log writer stopped unexpectedly.");
        }
    }

    private async Task SaveBatchAsync(string databasePath, List<PlayerSessionEntry> batch)
    {
        for (int attemptIndex = 0; attemptIndex < MaxRetries; attemptIndex++)
        {
            foreach (PlayerSessionEntry entry in batch) entry.Id = 0;
            try
            {
                await using WebPortalDbContext database = WebPortalDbContext.Create(databasePath);
                database.PlayerSessions.AddRange(batch);
                await database.SaveChangesAsync();
                return;
            }
            catch (Exception exception) when (exception is DbUpdateException or SqliteException or IOException or UnauthorizedAccessException)
            {
                if (_stopping || attemptIndex + 1 == MaxRetries)
                {
                    _logger.LogError(exception, "Unable to save {Count} player session events; dropping batch.", batch.Count);
                    return;
                }
                if (attemptIndex == 0)
                {
                    _logger.LogWarning(exception, "Unable to save player session events; retrying batch.");
                }
                await Task.Delay(TimeSpan.FromMilliseconds(500));
            }
        }
    }

    public void Dispose()
    {
        _stopping = true;
        _entries.Writer.TryComplete();
        try
        {
            if (!_writer.Wait(TimeSpan.FromSeconds(5)))
                _logger.LogWarning("The player session log writer is still draining queued events.");
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Error while waiting for player session log writer shutdown.");
        }
    }
}
