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

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using CbmrWebAdmin.Shared;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace CbmrWebAdmin.ServerBinding;

internal sealed record GameVoteView(GameVoteRecord Vote, ImmutableHashSet<string> Voters,
    ImmutableHashSet<string>? Electorate)
{
    public bool CanVote(string id) =>
        !string.IsNullOrEmpty(id) && (Electorate?.Contains(id) ?? true) && !Voters.Contains(id);
}

internal sealed class GameVoteWorker : IDisposable
{
    private const int InitMaxAttempts = 5;
    private sealed record Work(Action<GameVoteStore> Execute, Action<Exception> Fail);

    private readonly Channel<Work> _work = Channel.CreateBounded<Work>(
        new BoundedChannelOptions(256) { SingleReader = true });
    private readonly ConcurrentQueue<Action> _updates = new();
    private readonly CancellationToken _lifetime;
    private readonly ILogger _logger;
    private readonly Task _runner;

    public GameVoteWorker(string path, ModerationCache moderation, ILogger logger, CancellationToken lifetime,
        Action<GameVoteView[], GameVoteSettings> initialized)
    {
        _lifetime = lifetime;
        _logger = logger;
        _runner = Task.Run(async () =>
        {
            Exception? fatalException = null;
            try
            {
                lifetime.ThrowIfCancellationRequested();
                var store = new GameVoteStore(path, moderation);
                await InitializeWithRetryAsync(store, lifetime).ConfigureAwait(false);
                var votes = store.Active.Select(store.ToView).ToArray();
                var settings = store.Settings;
                Post(() => initialized(votes, settings));
                await foreach (var work in _work.Reader.ReadAllAsync(lifetime).ConfigureAwait(false))
                {
                    if (lifetime.IsCancellationRequested) break;
                    try { work.Execute(store); }
                    catch (Exception exception) { work.Fail(exception); }
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception exception)
            {
                fatalException = exception;
                logger.LogError(exception, "The game vote worker stopped.");
            }
            finally
            {
                _work.Writer.TryComplete(fatalException);
                Exception drainError = fatalException ?? new OperationCanceledException(lifetime);
                while (_work.Reader.TryRead(out var work)) work.Fail(drainError);
            }
        });
    }

    private async Task InitializeWithRetryAsync(GameVoteStore store, CancellationToken token)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                store.Initialize();
                return;
            }
            catch (SqliteException exception) when (attempt < InitMaxAttempts && !token.IsCancellationRequested)
            {
                _logger.LogWarning(exception, "Game vote store initialization failed (attempt {Attempt}/{Max}); retrying.",
                    attempt, InitMaxAttempts);
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), token).ConfigureAwait(false);
            }
        }
    }

    public bool TryEnqueue(Action<GameVoteStore> execute, Action<Exception> fail) =>
        !_lifetime.IsCancellationRequested && _work.Writer.TryWrite(new Work(execute, fail));

    public async Task<T> RequestAsync<T>(Func<GameVoteStore, T> execute, CancellationToken token)
    {
        var reply = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _work.Writer.WriteAsync(new Work(store =>
        {
            token.ThrowIfCancellationRequested();
            reply.TrySetResult(execute(store));
        }, exception => reply.TrySetException(exception)), token).ConfigureAwait(false);
        return await reply.Task.WaitAsync(token).ConfigureAwait(false);
    }

    public void Post(Action update)
    {
        if (!_lifetime.IsCancellationRequested) _updates.Enqueue(update);
    }

    public bool TryTakeUpdate([NotNullWhen(true)] out Action? update) => _updates.TryDequeue(out update);

    public void Dispose()
    {
        _work.Writer.TryComplete();
        try
        {
            if (!_runner.Wait(TimeSpan.FromSeconds(5)))
                _logger.LogWarning("The game vote worker is still shutting down.");
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Error while waiting for game vote worker shutdown.");
        }
    }
}
