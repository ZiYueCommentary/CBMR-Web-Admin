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
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CbmrWebAdmin.ServerBinding;

internal sealed class MuteAttemptLog : IDisposable
{
    private const int BatchSize = 256;
    private const int ChannelCapacity = 1024;
    private const int MaxRetries = 5;
    private const int MaxTextLength = 512;
    private static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(30);
    private static readonly TimeSpan PruneInterval = TimeSpan.FromHours(1);

    private readonly PerPlayerCooldown _voiceLogCooldown = new(10_000);
    private readonly PerPlayerCooldown _chatLogCooldown = new(5_000);
    private readonly Channel<MuteAttempt> _attempts = Channel.CreateBounded<MuteAttempt>(new BoundedChannelOptions(ChannelCapacity)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropOldest
    });
    private readonly ILogger<Metadata> _logger;
    private readonly Task _writer;
    private volatile bool _stopping;
    private DateTime _nextPruneUtc = DateTime.UtcNow;

    public MuteAttemptLog(string databasePath, ILogger<Metadata> logger)
    {
        _logger = logger;
        _writer = Task.Run(() => WriteAsync(databasePath));
    }

    public void Enqueue(MuteAttempt attempt)
    {
        if (attempt.Text is { Length: > MaxTextLength })
            attempt.Text = attempt.Text[..MaxTextLength];
        _attempts.Writer.TryWrite(attempt);
    }

    public bool ShouldLogVoiceAttempt(string steamId) => _voiceLogCooldown.TryStart(steamId);

    public bool ShouldLogChatAttempt(string steamId) => _chatLogCooldown.TryStart(steamId);

    private async Task WriteAsync(string databasePath)
    {
        List<MuteAttempt> batch = new(BatchSize);
        try
        {
            while (await _attempts.Reader.WaitToReadAsync())
            {
                if (!_stopping) await Task.Delay(TimeSpan.FromMilliseconds(100));

                while (_attempts.Reader.TryRead(out MuteAttempt? attempt))
                {
                    batch.Add(attempt);
                    while (batch.Count < BatchSize && _attempts.Reader.TryRead(out attempt)) batch.Add(attempt);
                    await SaveBatchAsync(databasePath, batch);
                    batch.Clear();
                    if (_stopping && batch.Count == 0 && !_attempts.Reader.TryPeek(out _)) break;
                }
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "The mute-attempt writer stopped unexpectedly.");
        }
    }

    private async Task SaveBatchAsync(string databasePath, List<MuteAttempt> batch)
    {
        for (int attemptIndex = 0; attemptIndex < MaxRetries; attemptIndex++)
        {
            foreach (MuteAttempt item in batch) item.Id = 0;
            try
            {
                await using WebPortalDbContext database = WebPortalDbContext.Create(databasePath);
                database.MuteAttempts.AddRange(batch);
                await database.SaveChangesAsync();

                DateTime now = DateTime.UtcNow;
                if (now >= _nextPruneUtc)
                {
                    _nextPruneUtc = now + PruneInterval;
                    DateTime cutoff = now - RetentionPeriod;
                    await database.MuteAttempts.Where(row => row.OccurredAtUtc < cutoff).ExecuteDeleteAsync();
                }

                return;
            }
            catch (Exception exception) when (exception is DbUpdateException or SqliteException or IOException or UnauthorizedAccessException)
            {
                if (_stopping || attemptIndex + 1 == MaxRetries)
                {
                    _logger.LogError(exception, "Unable to save {Count} queued mute attempts; dropping batch.", batch.Count);
                    return;
                }
                if (attemptIndex == 0)
                {
                    _logger.LogWarning(exception, "Unable to save mute attempts; retrying the queued batch.");
                }
                await Task.Delay(TimeSpan.FromSeconds(1));
            }
        }
    }

    public void Dispose()
    {
        _stopping = true;
        _attempts.Writer.TryComplete();
        try
        {
            if (!_writer.Wait(TimeSpan.FromSeconds(5)))
                _logger.LogWarning("The mute-attempt writer is still draining queued attempts.");
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Error while waiting for mute-attempt writer shutdown.");
        }
        _voiceLogCooldown.Clear();
        _chatLogCooldown.Clear();
    }
}
