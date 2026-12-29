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
using CCB.Abstractions;
using CCB.Attributes;
using CCB.Internal;
using CCB.Extensions;
using Microsoft.Extensions.Logging;
using CbmrWebAdmin.ServerBinding.Data;
using CbmrWebAdmin.Shared;

namespace CbmrWebAdmin.ServerBinding;

[Injectable]
public partial class EntryPoint(ILogger<Metadata> logger, IConfigProvider<Config> configProvider) : ILoad, IUnload
{
    private readonly Config _config = configProvider.GetConfig();
    private readonly PerPlayerCooldown _chatMuteNoticeCooldown = new(5_000);
    private PlayerLanguageSettings _playerLanguage = null!;
    private ModerationCache _moderationCache = null!;
    private MuteAttemptLog _muteAttemptLog = null!;
    private PlayerSessionLog _playerSessionLog = null!;
    private CancellationTokenSource? _listenerCancellation;
    private Thread? _listenerThread;
    private NamedPipeServerStream? _pipeServer;
    private Task? _eventsTask;
    internal static readonly ChatEventPublisher ChatEvents = new();
    internal static readonly ServerChatList ServerChatList = new();

    public void Load()
    {
        _playerLanguage = new PlayerLanguageSettings(_config.DatabasePath);
        if (!_playerLanguage.Load())
            logger.LogWarning("Saved player language is invalid; using the default {Culture}.", _playerLanguage.Culture.Name);
        using (WebPortalDbContext database = WebPortalDbContext.Create(_config.DatabasePath))
        {
            database.Initialize();
            _moderationCache = new ModerationCache(database);
        }
        _muteAttemptLog = new MuteAttemptLog(_config.DatabasePath, logger);
        _playerSessionLog = new PlayerSessionLog(_config.DatabasePath, logger);
        string pipeName = PipeNames.Resolve(_config.PipeName);
        _listenerCancellation = new CancellationTokenSource();
        _voteWorker = new GameVoteWorker(_config.DatabasePath, _moderationCache, logger, _listenerCancellation.Token,
            InitializeGameVotes);
        _eventsTask = ChatEvents.RunAsync(pipeName, logger, _listenerCancellation.Token);
        _listenerThread = new Thread(() =>
                ListenForConnectionsAsync(pipeName, _listenerCancellation.Token).GetAwaiter().GetResult())
        {
            IsBackground = true,
            Name = "CbmrWebAdmin.ServerBinding pipe listener"
        };
        _listenerThread.Start();
        EventRegistry.PlayerChat += OnPlayerChat;
        EventRegistry.PlayerDialogAction += OnReportDialogAction;
        EventRegistry.PlayerDialogAction += OnAnnouncementDialogAction;
        EventRegistry.PlayerDialogAction += OnKickDialogAction;
        EventRegistry.ServerUpdate += UpdateGameVotes;
        EventRegistry.PlayerVoice += OnPlayerVoice;
        EventRegistry.IncomingConnection += OnConnectionInComing;
        EventRegistry.PlayerConnect += OnPlayerConnect;
        EventRegistry.PlayerDisconnect += OnPlayerDisconnect;
        EventRegistry.WorldLoaded += OnMapInvalidated;
        EventRegistry.ServerRestart += OnMapInvalidated;
    }

    public void Unload()
    {
        EventRegistry.PlayerChat -= OnPlayerChat;
        EventRegistry.PlayerDialogAction -= OnReportDialogAction;
        EventRegistry.PlayerDialogAction -= OnAnnouncementDialogAction;
        EventRegistry.PlayerDialogAction -= OnKickDialogAction;
        EventRegistry.ServerUpdate -= UpdateGameVotes;
        EventRegistry.PlayerVoice -= OnPlayerVoice;
        EventRegistry.IncomingConnection -= OnConnectionInComing;
        EventRegistry.PlayerConnect -= OnPlayerConnect;
        EventRegistry.PlayerDisconnect -= OnPlayerDisconnect;
        EventRegistry.WorldLoaded -= OnMapInvalidated;
        EventRegistry.ServerRestart -= OnMapInvalidated;

        foreach (string id in _votePanels.Keys.ToList()) RemoveVotePanel(id);
        foreach (string id in _kickForms.Keys.ToList()) CloseKickForm(id);
        _activeVotes.Clear();
        _voteSettings = null;
        _voteExpiryPending = false;
        _pendingVoteJoins.Clear();
        _announcementQueues.Clear();
        foreach (string steamId in _reportForms.Keys.ToList()) CloseReportForm(steamId);
        _chatMuteNoticeCooldown.Clear();
        _reportCooldown.Clear();
        _voteCommandCooldown.Clear();
        Listener.InvalidateMapLayoutCache();

        _listenerCancellation?.Cancel();
        Interlocked.Exchange(ref _pipeServer, null)?.Dispose();

        bool listenerStopped = _listenerThread?.Join(TimeSpan.FromSeconds(5)) ?? true;
        if (!listenerStopped)
            logger.LogWarning("Pipe listener thread did not stop within 5 seconds.");

        bool eventsStopped = true;
        if (_eventsTask is { } eventsTask)
        {
            try
            {
                eventsStopped = eventsTask.Wait(TimeSpan.FromSeconds(5));
                if (!eventsStopped)
                    logger.LogWarning("Events publisher task did not stop within 5 seconds.");
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Error while waiting for events publisher shutdown.");
            }
        }

        _voteWorker?.Dispose();
        _muteAttemptLog?.Dispose();
        _playerSessionLog?.Dispose();
        _moderationCache?.Dispose();
        ServerChatList.Clear();

        if (listenerStopped && eventsStopped)
        {
            _listenerCancellation?.Dispose();
            _listenerCancellation = null;
        }
    }

    private static void OnMapInvalidated()
    {
        Listener.InvalidateMapLayoutCache();
        ChatEvents.PublishMapInvalidated();
    }

    private void OnConnectionInComing(EventRegistry.IncomingConnectionEventArg eventArg)
    {
        string steamId = eventArg.Conn.GetSteamID();
        if (string.IsNullOrEmpty(steamId))
        {
            eventArg.Conn.Accept();
            return;
        }

        DateTime utcNow = DateTime.UtcNow;
        ModerationCache.Entry? ban = _moderationCache.FindActive(steamId, null, utcNow);
        if (ban is null)
        {
            eventArg.Conn.Accept();
            return;
        }
        var culture = _playerLanguage.Culture;
        string remaining = PlayerMessages.Get(culture, "Permanent");
        if (ban.ExpiresAt is { } expiresAt)
        {
            TimeSpan timeLeft = expiresAt - utcNow;
            if (timeLeft < TimeSpan.Zero) timeLeft = TimeSpan.Zero;
            int days = timeLeft.Days;
            int hours = timeLeft.Hours;
            int minutes = timeLeft.Minutes;
            if (days == 0 && hours == 0 && minutes == 0 && timeLeft.TotalSeconds > 0) minutes = 1;
            remaining = PlayerMessages.Get(culture, "RemainingDuration", days, hours, minutes);
        }
        eventArg.Conn.Cancel(PlayerMessages.Get(culture, "BanRejected", ban.Reason, remaining));
    }

    private void OnPlayerConnect(EventRegistry.PlayerConnectEventArg eventArg)
    {
        string steamId = eventArg.Player.GetSteamID();
        LogPlayerSessionEvent(PlayerSessionEvent.Join, eventArg.Player);
        if (string.IsNullOrEmpty(steamId)) return;

        _pendingVoteJoins[steamId] = Environment.TickCount64 + 2000;
        Queue<PendingAnnouncement> announcementQueue = new();
        _announcementQueues[steamId] = announcementQueue;
        CancellationToken token = _listenerCancellation?.Token ?? CancellationToken.None;
        if (token.IsCancellationRequested) return;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }

            try
            {
                await ReportReplyDelivery.DeliverAsync(_config.DatabasePath, steamId, _playerLanguage, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception exception) { logger.LogError(exception, "Could not deliver pending report replies."); }

            try
            {
                await DeliverAnnouncementsAsync(steamId, announcementQueue, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception exception) { logger.LogError(exception, "Could not deliver pending announcements."); }
        }, token);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token);
                await WarningDelivery.DeliverAsync(_config.DatabasePath, steamId, _playerLanguage, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception exception) { logger.LogError(exception, "Could not deliver pending player warnings."); }
        }, token);
    }

    private void OnPlayerDisconnect(EventRegistry.PlayerDisconnectEventArg eventArg)
    {
        string steamId = eventArg.Player.GetSteamID();
        if (!string.IsNullOrEmpty(steamId))
        {
            _pendingVoteJoins.Remove(steamId);
            RemoveVotePanel(steamId);
            CloseKickForm(steamId);
            _announcementQueues.Remove(steamId);
            CloseReportForm(steamId);
        }
        LogPlayerSessionEvent(PlayerSessionEvent.Leave, eventArg.Player);
    }

    private void LogPlayerSessionEvent(PlayerSessionEvent sessionEvent, Player player) =>
        _playerSessionLog.Enqueue(sessionEvent, player.GetSteamID() ?? "", player.GetName() ?? "", player.GetIP() ?? "");

    private void OnPlayerChat(EventRegistry.PlayerChatEventArg eventArg)
    {
        if (TryHandleReport(eventArg) || TryHandleVoteCommand(eventArg)) return;
        string steamId = eventArg.Player.GetSteamID();
        DateTime utcNow = DateTime.UtcNow;
        if (!string.IsNullOrEmpty(steamId) && _moderationCache.FindActive(steamId, MuteKind.Chat, utcNow) is { } mute)
        {
            eventArg.EventResult = false;
            if (_muteAttemptLog.ShouldLogChatAttempt(steamId))
                LogMuteAttempt(eventArg.Player, steamId, MuteKind.Chat, utcNow, eventArg.Text);
            if (_chatMuteNoticeCooldown.TryStart(steamId))
                SendChatMuteNotice(eventArg.Player, mute, utcNow);
            return;
        }
        ServerChatList.Add(eventArg.Player, eventArg.Text);
    }

    private void SendChatMuteNotice(Player player, ModerationCache.Entry mute, DateTime utcNow)
    {
        var culture = _playerLanguage.Culture;
        string remaining = PlayerMessages.Get(culture, "Permanent");
        if (mute.ExpiresAt is { } expiresAt)
        {
            TimeSpan timeLeft = expiresAt - utcNow;
            if (timeLeft < TimeSpan.Zero) timeLeft = TimeSpan.Zero;
            remaining = PlayerMessages.Get(culture, "ChatMuteRemainingDuration",
                timeLeft.Days, timeLeft.Hours, timeLeft.Minutes, timeLeft.Seconds);
        }
        GlobalProperties.Chat.SendPlayer(player,
            PlayerMessages.Get(culture, "ChatMuteNotice", SanitizeChatText(mute.Reason), remaining));
    }

    internal static string SanitizeChatText(string? text) =>
        string.IsNullOrEmpty(text) ? "" : text.ReplaceLineEndings(" ").Replace('&', '＆');

    private void OnPlayerVoice(EventRegistry.PlayerVoiceEventArg eventArg)
    {
        string steamId = eventArg.Player.GetSteamID();
        if (string.IsNullOrEmpty(steamId)) return;
        DateTime utcNow = DateTime.UtcNow;
        if (_moderationCache.FindActive(steamId, MuteKind.Voice, utcNow) is null) return;

        eventArg.EventResult = false;
        if (_muteAttemptLog.ShouldLogVoiceAttempt(steamId))
            LogMuteAttempt(eventArg.Player, steamId, MuteKind.Voice, utcNow, null);
    }

    private void LogMuteAttempt(Player player, string steamId, MuteKind kind, DateTime utcNow, string? text)
    {
        _muteAttemptLog.Enqueue(new MuteAttempt
        {
            SteamId = steamId,
            PlayerName = player.GetName(),
            Kind = kind,
            OccurredAtUtc = utcNow,
            Text = text
        });
    }

    private async Task ListenForConnectionsAsync(string pipeName, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await using NamedPipeServerStream pipeServer = DeploymentAccountPipe.Create(pipeName);
            Volatile.Write(ref _pipeServer, pipeServer);

            try
            {
                await pipeServer.WaitForConnectionAsync(cancellationToken);
                logger.LogInformation("Server connected to Web Portal successfully.");
                await Listener.StartListenAsync(logger, pipeServer, _config.DatabasePath, _playerLanguage, _moderationCache, this, cancellationToken);
                logger.LogInformation("Web Portal disconnected; waiting for a new pipe connection.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Pipe connection was damaged; waiting for a new connection.");
            }
            finally
            {
                Interlocked.CompareExchange(ref _pipeServer, null, pipeServer);
            }
        }
    }
}