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
    private BindingConnectionListener? _connectionListener;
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
        BindingConnectionListener connections = new(_config);
        _connectionListener = connections;
        _listenerCancellation = new CancellationTokenSource();
        _voteWorker = new GameVoteWorker(_config.DatabasePath, _moderationCache, logger, _listenerCancellation.Token,
            InitializeGameVotes);
        _eventsTask = ChatEvents.RunAsync(connections, logger, _listenerCancellation.Token);
        _listenerThread = new Thread(() =>
                ListenForConnectionsAsync(connections, _listenerCancellation.Token).GetAwaiter().GetResult())
        {
            IsBackground = true,
            Name = "CbmrWebAdmin.ServerBinding command listener"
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
        _listenerCancellation?.Cancel();
        _listenerThread?.Join(TimeSpan.FromSeconds(5));
        _eventsTask?.GetAwaiter().GetResult();
        _connectionListener?.Dispose();
        _listenerCancellation?.Dispose();
        EventRegistry.PlayerChat -= OnPlayerChat;
        EventRegistry.PlayerDialogAction -= OnReportDialogAction;
        EventRegistry.PlayerDialogAction -= OnAnnouncementDialogAction;
        EventRegistry.PlayerDialogAction -= OnKickDialogAction;
        EventRegistry.ServerUpdate -= UpdateGameVotes;
        foreach (string id in _votePanels.Keys.ToList()) RemoveVotePanel(id);
        foreach (string id in _kickForms.Keys.ToList()) CloseKickForm(id);
        _activeVotes.Clear();
        _voteSettings = null;
        _voteExpiryPending = false;
        _pendingVoteJoins.Clear();
        _announcementQueues.Clear();
        foreach (string steamId in _reportForms.Keys.ToList()) CloseReportForm(steamId);
        EventRegistry.PlayerVoice -= OnPlayerVoice;
        EventRegistry.IncomingConnection -= OnConnectionInComing;
        EventRegistry.PlayerConnect -= OnPlayerConnect;
        EventRegistry.PlayerDisconnect -= OnPlayerDisconnect;
        EventRegistry.WorldLoaded -= OnMapInvalidated;
        EventRegistry.ServerRestart -= OnMapInvalidated;
        Listener.InvalidateMapLayoutCache();
        _muteAttemptLog?.Dispose();
        _playerSessionLog?.Dispose();
        _moderationCache?.Dispose();
        ServerChatList.Clear();
    }

    private static void OnMapInvalidated() => Listener.InvalidateMapLayoutCache();

    private void OnConnectionInComing(EventRegistry.IncomingConnectionEventArg eventArg)
    {
        DateTime utcNow = DateTime.UtcNow;
        ModerationCache.Entry? ban = _moderationCache.FindActive(eventArg.Conn.GetSteamID(), null, utcNow);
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
            remaining = PlayerMessages.Get(culture, "RemainingDuration", timeLeft.Days, timeLeft.Hours, timeLeft.Minutes);
        }
        eventArg.Conn.Cancel(PlayerMessages.Get(culture, "BanRejected", ban.Reason, remaining));
    }

    private void OnPlayerConnect(EventRegistry.PlayerConnectEventArg eventArg)
    {
        LogPlayerSessionEvent(PlayerSessionEvent.Join, eventArg.Player);
        string steamId = eventArg.Player.GetSteamID();
        _pendingVoteJoins[steamId] = Environment.TickCount64 + 2000;
        Queue<long> announcementQueue = new();
        _announcementQueues[steamId] = announcementQueue;
        CancellationToken token = _listenerCancellation!.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token);
                await ReportReplyDelivery.DeliverAsync(_config.DatabasePath, steamId, _playerLanguage, token);
                MainThreadContext.RunOnMainThread(() =>
                {
                    DeliverAnnouncements(steamId, announcementQueue, token);
                    return true;
                });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception exception) { logger.LogError(exception, "Could not deliver pending report replies."); }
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
        _pendingVoteJoins.Remove(steamId);
        RemoveVotePanel(steamId);
        CloseKickForm(steamId);
        _announcementQueues.Remove(steamId);
        CloseReportForm(steamId);
        LogPlayerSessionEvent(PlayerSessionEvent.Leave, eventArg.Player);
    }

    private void LogPlayerSessionEvent(PlayerSessionEvent sessionEvent, Player player) =>
        _playerSessionLog.Enqueue(sessionEvent, player.GetSteamID(), player.GetName(), player.GetIP());

    private void OnPlayerChat(EventRegistry.PlayerChatEventArg eventArg)
    {
        if (TryHandleReport(eventArg) || TryHandleVoteCommand(eventArg)) return;
        string steamId = eventArg.Player.GetSteamID();
        DateTime utcNow = DateTime.UtcNow;
        if (_moderationCache.FindActive(steamId, MuteKind.Chat, utcNow) is { } mute)
        {
            eventArg.EventResult = false;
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
            remaining = PlayerMessages.Get(culture, "ChatMuteRemainingDuration",
                timeLeft.Days, timeLeft.Hours, timeLeft.Minutes, timeLeft.Seconds);
        }
        GlobalProperties.Chat.SendPlayer(player,
            PlayerMessages.Get(culture, "ChatMuteNotice", mute.Reason.ReplaceLineEndings(" "), remaining));
    }

    private void OnPlayerVoice(EventRegistry.PlayerVoiceEventArg eventArg)
    {
        string steamId = eventArg.Player.GetSteamID();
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

    private async Task ListenForConnectionsAsync(BindingConnectionListener connections, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await using Stream connection = await connections.AcceptAsync(events: false, cancellationToken);
                using CancellationTokenRegistration closeOnUnload = cancellationToken.Register(connection.Dispose);
                logger.LogInformation("Server connected to Web Portal successfully.");
                await Listener.StartListenAsync(logger, connection, _config.DatabasePath, _playerLanguage, _moderationCache, this, cancellationToken);
                logger.LogInformation("Web Portal disconnected; waiting for a new command connection.");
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
                logger.LogWarning(exception, "Command connection failed; waiting for a new connection.");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }
}