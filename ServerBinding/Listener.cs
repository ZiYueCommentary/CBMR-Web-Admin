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
using System.IO.Pipes;
using CbmrWebAdmin.ServerBinding.Data;
using CbmrWebAdmin.Shared;
using CbmrWebAdmin.Shared.Requests;
using CCB.Extensions;
using CCB.Internal;
using Microsoft.Extensions.Logging;

namespace CbmrWebAdmin.ServerBinding;

public static partial class Listener
{
    internal static async Task StartListenAsync(
        ILogger<Metadata> logger,
        NamedPipeServerStream pipeServer,
        string databasePath,
        PlayerLanguageSettings playerLanguage,
        ModerationCache moderationCache,
        EntryPoint entryPoint,
        CancellationToken cancellationToken = default)
    {
        while (await PipeProtocol.ReadAsync(pipeServer, cancellationToken) is { } request)
        {
            PipeEnvelope response;
            try
            {
                if (request.Kind != PipeEnvelopeKind.Request)
                {
                    throw new InvalidDataException($"Expected a request envelope, received {request.Kind}.");
                }

                LogLevel logLevel = request.MessageType is PipeMessageType.Heartbeat or PipeMessageType.Chats
                    or PipeMessageType.Players or PipeMessageType.WhereAreYou or PipeMessageType.GetPlayerLanguage
                    or PipeMessageType.ListBans or PipeMessageType.ListMutes or PipeMessageType.PlayerSessionLog
                    or PipeMessageType.QueryPlayerSessionLog or PipeMessageType.QueryBans or PipeMessageType.ListExpiredMutes
                    or PipeMessageType.ListRevokedMutes or PipeMessageType.GetMapLayout or PipeMessageType.GetMapSnapshot
                    ? LogLevel.Debug : LogLevel.Information;
                logger.Log(logLevel, "Received Web Admin request: {RequestMessageType}", request.MessageType);

                response = request.MessageType switch
                {
                    PipeMessageType.WhereAreYou => HandleWhereAreYou(request),
                    PipeMessageType.Heartbeat => PipeEnvelope.CreateResponse(request),
                    PipeMessageType.ListReports => await HandleListReportsAsync(request, databasePath, cancellationToken),
                    PipeMessageType.CountUnhandledReports => await HandleCountUnhandledReportsAsync(request, databasePath, cancellationToken),
                    PipeMessageType.QueryReports => await HandleQueryReportsAsync(request, databasePath, cancellationToken),
                    PipeMessageType.ListAnnouncements => await HandleListAnnouncementsAsync(request, databasePath, cancellationToken),
                    PipeMessageType.ListAnnouncementReaders => await HandleListAnnouncementReadersAsync(request, databasePath, cancellationToken),
                    PipeMessageType.CreateAnnouncement => await HandleCreateAnnouncementAsync(request, databasePath, cancellationToken),
                    PipeMessageType.UpdateAnnouncement => await HandleUpdateAnnouncementAsync(request, databasePath, cancellationToken),
                    PipeMessageType.ExpireAnnouncement => await HandleExpireAnnouncementAsync(request, databasePath, cancellationToken),
                    PipeMessageType.ReplyReport => await HandleReplyReportAsync(request, databasePath, playerLanguage, cancellationToken),
                    PipeMessageType.WarnPlayer => await HandleWarnPlayerAsync(request, databasePath, playerLanguage, cancellationToken),
                    PipeMessageType.ListGameVotes or PipeMessageType.CreateGamePoll or PipeMessageType.ResolveGameVote or
                        PipeMessageType.SaveGameVoteSettings or PipeMessageType.ListGamePollVoters =>
                        await entryPoint.HandleVoteRequestAsync(request, cancellationToken),
                    PipeMessageType.FixElevator => await HandleFixElevatorAsync(request, cancellationToken),
                    PipeMessageType.Players => await HandlePlayersAsync(request, cancellationToken),
                    PipeMessageType.KickPlayer => await HandleKickPlayerAsync(request, cancellationToken),
                    PipeMessageType.Broadcast => await HandleBroadcastAsync(request, playerLanguage, cancellationToken),
                    PipeMessageType.PrivateAnnouncement => await HandlePrivateAnnouncementAsync(request, playerLanguage, cancellationToken),
                    PipeMessageType.Chats => HandleChats(request),
                    PipeMessageType.ClearItems => await HandleClearItemsAsync(request, cancellationToken),
                    PipeMessageType.RestartServer => await HandleRestartServerAsync(request, cancellationToken),
                    PipeMessageType.BanPlayer => await HandleBanPlayerAsync(request, databasePath, playerLanguage, moderationCache, cancellationToken),
                    PipeMessageType.GetPlayerLanguage => PipeEnvelope.CreateResponse(request, new PlayerLanguageResponse
                    {
                        Culture = playerLanguage.Culture.Name,
                        TranslationProgress = PlayerMessages.GetCompletionPercentages()
                    }),
                    PipeMessageType.SetPlayerLanguage => HandleSetPlayerLanguage(request, playerLanguage),
                    PipeMessageType.MuteVoice => await HandleMutePlayerAsync(request, databasePath, moderationCache, MuteKind.Voice, cancellationToken),
                    PipeMessageType.MuteChat => await HandleMutePlayerAsync(request, databasePath, moderationCache, MuteKind.Chat, cancellationToken),
                    PipeMessageType.ListBans => await HandleListBansAsync(request, databasePath, cancellationToken),
                    PipeMessageType.QueryBans or PipeMessageType.QueryOwnBans =>
                        await HandleQueryBansAsync(request, databasePath, cancellationToken),
                    PipeMessageType.ListMutes or PipeMessageType.ListExpiredMutes or PipeMessageType.ListRevokedMutes or PipeMessageType.QueryOwnMutes =>
                        await HandleListMutesAsync(request, databasePath, cancellationToken),
                    PipeMessageType.PlayerSessionLog or PipeMessageType.QueryPlayerSessionLog =>
                        await HandlePlayerSessionLogAsync(request, databasePath, cancellationToken),
                    PipeMessageType.UpdateBan => await HandleUpdateModerationAsync(request, databasePath, moderationCache, false, cancellationToken),
                    PipeMessageType.UpdateMute => await HandleUpdateModerationAsync(request, databasePath, moderationCache, true, cancellationToken),
                    PipeMessageType.RemoveBan => await HandleRemoveModerationAsync(request, databasePath, moderationCache, false, cancellationToken),
                    PipeMessageType.RemoveMute => await HandleRemoveModerationAsync(request, databasePath, moderationCache, true, cancellationToken),
                    PipeMessageType.GetMapLayout => await HandleGetMapLayoutAsync(request, cancellationToken),
                    PipeMessageType.GetMapSnapshot => await HandleGetMapSnapshotAsync(request, cancellationToken),
                    PipeMessageType.SetMapDoor => await HandleSetMapDoorAsync(request, cancellationToken),
                    _ => PipeEnvelope.CreateError(request, $"Unknown message type '{request.MessageType}'.")
                };
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or ArgumentException)
            {
                logger.LogDebug(exception, "Rejected Web Admin request {MessageType}.", request.MessageType);
                response = PipeEnvelope.CreateError(request, exception.Message);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Failed to handle Web Admin request {MessageType}.", request.MessageType);
                response = PipeEnvelope.CreateError(request, "An internal server error occurred.");
            }

            await PipeProtocol.WriteAsync(pipeServer, response, cancellationToken);
        }
    }

    private static async Task<PipeEnvelope> HandleMutePlayerAsync(
        PipeEnvelope request, string databasePath, ModerationCache moderationCache, MuteKind kind, CancellationToken cancellationToken)
    {
        MutePlayerRequest mutePlayerRequest = request.DeserializePayload<MutePlayerRequest>();
        DateTime startedAt = DateTime.UtcNow;
        if (string.IsNullOrWhiteSpace(mutePlayerRequest.SteamId) || mutePlayerRequest.SteamId.Trim().Length > 64)
            throw new InvalidDataException("A SteamID of at most 64 characters is required.");
        if (string.IsNullOrWhiteSpace(mutePlayerRequest.Reason) || mutePlayerRequest.Reason.Trim().Length > 2000)
            throw new InvalidDataException("A mute reason of at most 2000 characters is required.");
        if (mutePlayerRequest.IssuerId is { Length: > 256 })
            throw new InvalidDataException("IssuerId exceeds maximum length.");
        if (mutePlayerRequest.ExpiresAtUtc is not null &&
            (mutePlayerRequest.ExpiresAtUtc.Value.Kind != DateTimeKind.Utc || mutePlayerRequest.ExpiresAtUtc <= startedAt))
            throw new InvalidDataException("The mute expiration must be a future UTC date and time.");

        await using WebPortalDbContext database = WebPortalDbContext.Create(databasePath);
        Mute mute = new Mute
        {
            SteamId = mutePlayerRequest.SteamId.Trim(),
            IssuerId = mutePlayerRequest.IssuerId,
            Kind = kind,
            Reason = mutePlayerRequest.Reason.Trim(),
            StartedAt = startedAt,
            Duration = mutePlayerRequest.ExpiresAtUtc - startedAt,
            ExpiresAt = mutePlayerRequest.ExpiresAtUtc
        };
        database.Mutes.Add(mute);
        await database.SaveChangesAsync(cancellationToken);
        moderationCache.Set(mute);

        return PipeEnvelope.CreateResponse(request);
    }

    private static PipeEnvelope HandleSetPlayerLanguage(PipeEnvelope request, PlayerLanguageSettings playerLanguage)
    {
        playerLanguage.Set(request.DeserializePayload<SetPlayerLanguageRequest>().Culture);
        return PipeEnvelope.CreateResponse(request);
    }

    private static PipeEnvelope HandleWhereAreYou(PipeEnvelope request)
    {
        using Process server = Process.GetCurrentProcess();
        string path = Environment.ProcessPath ?? string.Empty;
        if (string.IsNullOrEmpty(path))
        {
            try { path = server.MainModule?.FileName ?? string.Empty; }
            catch { path = string.Empty; }
        }
        ServerLocation location = new()
        {
            Path = path,
            Version = AssemblyVersion.GetVersion(typeof(Listener).Assembly),
            ProcessId = server.Id,
            ProcessStartedAtUtc = server.StartTime.ToUniversalTime()
        };
        return PipeEnvelope.CreateResponse(request, location);
    }

    private static async Task<PipeEnvelope> HandleFixElevatorAsync(PipeEnvelope request, CancellationToken cancellationToken)
    {
        await MainThreadContext.RunOnMainThreadAsync(ct =>
        {
            ct.ThrowIfCancellationRequested();
            Door? door1 = null, door2 = null;
            Room gateAb = GlobalProperties.World.GetRoomByName("gate_a_b");
            if (gateAb.Opaque.Pointer != 0)
            {
                door1 = gateAb.GetDoor(0);
                door2 = gateAb.GetDoor(1);
            }
            else
            {
                Room gateA = GlobalProperties.World.GetRoomByName("gate_a");
                Room gateB = GlobalProperties.World.GetRoomByName("gate_b");
                if (gateA.Opaque.Pointer != 0) door1 = gateA.GetDoor(1);
                if (gateB.Opaque.Pointer != 0) door2 = gateB.GetDoor(1);
            }

            if (door1 is { Opaque.Pointer: not 0 } d1) d1.SetOpen(true);
            if (door2 is { Opaque.Pointer: not 0 } d2) d2.SetOpen(true);
        }, cancellationToken);

        return PipeEnvelope.CreateResponse(request);
    }

    private static async Task<PipeEnvelope> HandlePlayersAsync(PipeEnvelope request, CancellationToken cancellationToken)
    {
        List<WebPlayer> webPlayers = [];
        await MainThreadContext.RunOnMainThreadAsync(ct =>
        {
            ct.ThrowIfCancellationRequested();
            webPlayers = Player.List()
                .Where(player => player.Opaque.Pointer != 0)
                .Select(player => new WebPlayer
                {
                    Index = player.GetIndex(),
                    Name = player.GetName() ?? string.Empty,
                    SteamId = player.GetSteamID() ?? string.Empty
                })
                .ToList();
        }, cancellationToken);

        return PipeEnvelope.CreateResponse(request, webPlayers);
    }

    private static async Task<PipeEnvelope> HandleKickPlayerAsync(PipeEnvelope request, CancellationToken cancellationToken)
    {
        KickPlayerRequest kickPlayerRequest = request.DeserializePayload<KickPlayerRequest>();
        string steamId = (kickPlayerRequest.SteamId ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(steamId) || steamId.Length > 64)
            throw new InvalidDataException("A SteamID of at most 64 characters is required.");

        await MainThreadContext.RunOnMainThreadAsync(ct =>
        {
            ct.ThrowIfCancellationRequested();
            Player player = Player.List().FirstOrDefault(player => player.GetSteamID() == steamId);
            if (player.Opaque.Pointer != 0) player.Kick(9, "");
        }, cancellationToken);
        return PipeEnvelope.CreateResponse(request);
    }

    private static async Task<PipeEnvelope> HandleBanPlayerAsync(
        PipeEnvelope request, string databasePath, PlayerLanguageSettings playerLanguage, ModerationCache moderationCache, CancellationToken cancellationToken)
    {
        BanPlayerRequest banPlayerRequest = request.DeserializePayload<BanPlayerRequest>();
        DateTime startedAt = DateTime.UtcNow;
        if (string.IsNullOrWhiteSpace(banPlayerRequest.SteamId) || banPlayerRequest.SteamId.Length > 64)
            throw new InvalidDataException("A SteamID of at most 64 characters is required.");
        string[] reasonLines = GetChatMessageLines(banPlayerRequest.Reason);
        if (banPlayerRequest.ExpiresAtUtc is not null &&
            (banPlayerRequest.ExpiresAtUtc.Value.Kind != DateTimeKind.Utc || banPlayerRequest.ExpiresAtUtc <= startedAt))
            throw new InvalidDataException("The ban expiration must be a future UTC date and time.");
        if (banPlayerRequest.IssuedByPatroller &&
            (banPlayerRequest.ExpiresAtUtc is not { } expiry || expiry > startedAt.AddDays(BanPlayerRequest.PatrollerMaximumDays)))
            throw new InvalidDataException("The ban exceeds the patroller limit.");

        await using WebPortalDbContext database = WebPortalDbContext.Create(databasePath);
        Ban ban = new Ban
        {
            SteamId = banPlayerRequest.SteamId.Trim(),
            IssuerId = banPlayerRequest.IssuerId,
            Reason = banPlayerRequest.Reason.Trim(),
            StartedAt = startedAt,
            Duration = banPlayerRequest.ExpiresAtUtc - startedAt,
            ExpiresAt = banPlayerRequest.ExpiresAtUtc
        };
        database.Bans.Add(ban);
        await database.SaveChangesAsync(cancellationToken);
        moderationCache.Set(ban);

        await MainThreadContext.RunOnMainThreadAsync(ct =>
        {
            ct.ThrowIfCancellationRequested();
            Player player = Player.List().FirstOrDefault(player => player.GetSteamID() == ban.SteamId);
            string playerName = player.Opaque.Pointer != 0
                ? player.GetName()
                : banPlayerRequest.PlayerName ?? ban.SteamId;
            var culture = playerLanguage.Culture;
            string duration = ban.Duration is null
                ? PlayerMessages.Get(culture, "Permanent")
                : PlayerMessages.Get(culture, "BanDuration", ban.Duration.Value.Days, ban.Duration.Value.Hours, ban.Duration.Value.Minutes, ban.Duration.Value.Seconds);

            if (player.Opaque.Pointer != 0)
            {
                player.Kick(9, PlayerMessages.Get(culture, "BanKick", ban.Reason, duration));
            }

            GlobalProperties.Chat.Send("&colr[255 165 0]======================================================");
            GlobalProperties.Chat.Send("&colr[255 165 0]" + PlayerMessages.Get(culture, "PlayerBanned", EntryPoint.SanitizeChatText(playerName)));
            GlobalProperties.Chat.Send("&colr[255 165 0]" + PlayerMessages.Get(culture, "SteamId", ban.SteamId));
            foreach (string line in reasonLines)
            {
                GlobalProperties.Chat.Send("&colr[255 165 0]" + PlayerMessages.Get(culture, "Reason", EntryPoint.SanitizeChatText(line)));
            }
            GlobalProperties.Chat.Send("&colr[255 165 0]" + PlayerMessages.Get(culture, "Duration", duration));
            GlobalProperties.Chat.Send("&colr[255 165 0]======================================================");
        }, cancellationToken);

        return PipeEnvelope.CreateResponse(request);
    }

    private static async Task<PipeEnvelope> HandleBroadcastAsync(
        PipeEnvelope request, PlayerLanguageSettings playerLanguage, CancellationToken cancellationToken)
    {
        BroadcastRequest broadcastRequest = request.DeserializePayload<BroadcastRequest>();
        string[] lines = GetChatMessageLines(broadcastRequest.Message);
        string? adminName = string.IsNullOrWhiteSpace(broadcastRequest.AdminName)
            ? null
            : GetChatTitle(broadcastRequest.AdminName.Trim());
        await MainThreadContext.RunOnMainThreadAsync(ct =>
        {
            ct.ThrowIfCancellationRequested();
            var culture = playerLanguage.Culture;
            string title = adminName is not null
                ? PlayerMessages.Get(culture, "AdminBroadcast", EntryPoint.SanitizeChatText(adminName))
                : PlayerMessages.Get(culture, "ServerBroadcast");
            GlobalProperties.Chat.Send("&colr[255 165 0]======================================================");
            GlobalProperties.Chat.Send($"&colr[255 165 0]{title}: {lines[0]}");
            if (lines.Length > 1)
            {
                foreach (string line in lines[1..])
                {
                    GlobalProperties.Chat.Send($"&colr[255 165 0]{line}");
                }
            }

            GlobalProperties.Chat.Send("&colr[255 165 0]======================================================");
        }, cancellationToken);
        return PipeEnvelope.CreateResponse(request);
    }

    private static async Task<PipeEnvelope> HandlePrivateAnnouncementAsync(
        PipeEnvelope request, PlayerLanguageSettings playerLanguage, CancellationToken cancellationToken)
    {
        PrivateAnnouncementRequest announcement = request.DeserializePayload<PrivateAnnouncementRequest>();
        string steamId = (announcement.SteamId ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(steamId) || steamId.Length > 64)
            throw new InvalidDataException("A SteamID of at most 64 characters is required.");
        string[] lines = GetChatMessageLines(announcement.Message);
        bool delivered = false;
        await MainThreadContext.RunOnMainThreadAsync(ct =>
        {
            ct.ThrowIfCancellationRequested();
            Player player = Player.List().FirstOrDefault(player => player.GetSteamID() == steamId);
            if (player.Opaque.Pointer == 0) return;

            string title = PlayerMessages.Get(playerLanguage.Culture, "PrivateAnnouncement");
            GlobalProperties.Chat.SendPlayer(player, "&colr[255 165 0]======================================================");
            GlobalProperties.Chat.SendPlayer(player, $"&colr[255 165 0]{title}: {lines[0]}");
            foreach (string line in lines.Skip(1))
            {
                GlobalProperties.Chat.SendPlayer(player, $"&colr[255 165 0]{line}");
            }
            GlobalProperties.Chat.SendPlayer(player, "&colr[255 165 0]======================================================");
            delivered = true;
        }, cancellationToken);
        return PipeEnvelope.CreateResponse(request, delivered);
    }

    private static string[] GetChatMessageLines(string message)
    {
        const int maxCharacters = 2000;
        const int maxLines = 20;
        if (string.IsNullOrWhiteSpace(message) || message.Length > maxCharacters)
            throw new InvalidDataException($"Chat text must be between 1 and {maxCharacters} characters.");

        string[] lines = message.Trim().ReplaceLineEndings("\n").Split('\n', maxLines + 1);
        if (lines.Length > maxLines)
            throw new InvalidDataException($"Chat text must have at most {maxLines} lines.");
        return lines;
    }

    private static string GetChatTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Length > 512)
            throw new InvalidDataException("A chat title of at most 512 characters is required.");

        return title.ReplaceLineEndings(" ");
    }

    private static PipeEnvelope HandleChats(PipeEnvelope request)
    {
        ChatsRequest chatsRequest = request.DeserializePayload<ChatsRequest>();
        return PipeEnvelope.CreateResponse(request,
            EntryPoint.ServerChatList.GetItems(chatsRequest.AfterSequence, chatsRequest.StreamId));
    }

    private static async Task<PipeEnvelope> HandleClearItemsAsync(PipeEnvelope request, CancellationToken cancellationToken)
    {
        await MainThreadContext.RunOnMainThreadAsync(ct =>
        {
            ct.ThrowIfCancellationRequested();
            foreach (var item in Items.List().Where(item => item.Opaque.Pointer != 0 && !item.IsPicked()))
            {
                item.Remove();
            }
        }, cancellationToken);
        return PipeEnvelope.CreateResponse(request);
    }
    
    private static async Task<PipeEnvelope> HandleRestartServerAsync(PipeEnvelope request, CancellationToken cancellationToken)
    {
        RestartServerRequest restartServerRequest = request.DeserializePayload<RestartServerRequest>();
        string reason = (restartServerRequest.Reason ?? string.Empty).Trim();
        if (reason.Length > 500)
            throw new InvalidDataException("Restart reason must be at most 500 characters.");

        await MainThreadContext.RunOnMainThreadAsync(ct =>
        {
            ct.ThrowIfCancellationRequested();
            foreach (Player player in Player.List())
            {
                if (player.Opaque.Pointer != 0)
                    player.Kick(12, reason);
            }
            GlobalProperties.Server.Restart();
        }, cancellationToken);
        return PipeEnvelope.CreateResponse(request);
    }
}