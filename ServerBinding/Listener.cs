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
                    PipeMessageType.FixElevator => HandleFixElevator(request),
                    PipeMessageType.Players => HandlePlayers(request),
                    PipeMessageType.KickPlayer => HandleKickPlayer(request),
                    PipeMessageType.Broadcast => HandleBroadcast(request),
                    PipeMessageType.PrivateAnnouncement => HandlePrivateAnnouncement(request),
                    PipeMessageType.Chats => HandleChats(request),
                    PipeMessageType.ClearItems => HandleClearItems(request),
                    PipeMessageType.RestartServer => HandleRestartServer(request),
                    PipeMessageType.BanPlayer => await HandleBanPlayerAsync(request, databasePath, playerLanguage, moderationCache, cancellationToken),
                    PipeMessageType.GetPlayerLanguage => PipeEnvelope.CreateResponse(request, playerLanguage.Culture.Name),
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
                    PipeMessageType.GetMapLayout => HandleGetMapLayout(request),
                    PipeMessageType.GetMapSnapshot => HandleGetMapSnapshot(request),
                    PipeMessageType.SetMapDoor => await HandleSetMapDoorAsync(request, cancellationToken),
                    _ => PipeEnvelope.CreateError(request, $"Unknown message type '{request.MessageType}'.")
                };
            }
            catch (Exception exception)
            {
                response = PipeEnvelope.CreateError(request, exception.Message);
            }

            await PipeProtocol.WriteAsync(pipeServer, response, cancellationToken);
        }
    }

    private static async Task<PipeEnvelope> HandleMutePlayerAsync(
        PipeEnvelope request, string databasePath, ModerationCache moderationCache, MuteKind kind, CancellationToken cancellationToken)
    {
        MutePlayerRequest mutePlayerRequest = request.DeserializePayload<MutePlayerRequest>();
        DateTime startedAt = DateTime.UtcNow;
        if (string.IsNullOrWhiteSpace(mutePlayerRequest.SteamId) || mutePlayerRequest.SteamId.Length > 64)
            throw new InvalidDataException("A SteamID of at most 64 characters is required.");
        if (string.IsNullOrWhiteSpace(mutePlayerRequest.Reason))
            throw new InvalidDataException("A mute reason is required.");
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
        ServerLocation location = new()
        {
            Path = server.MainModule!.FileName,
            Version = AssemblyVersion.GetVersion(typeof(Listener).Assembly),
            WorkingDirectory = Environment.CurrentDirectory,
            Arguments = Environment.GetCommandLineArgs().Skip(1).ToArray(),
            ProcessId = server.Id,
            ProcessStartedAtUtc = server.StartTime.ToUniversalTime()
        };
        return PipeEnvelope.CreateResponse(request, location);
    }

    private static PipeEnvelope HandleFixElevator(PipeEnvelope request)
    {
        MainThreadContext.RunOnMainThread(() =>
        {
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

            door1?.SetOpen(true);
            door2?.SetOpen(true);
        });

        return PipeEnvelope.CreateResponse(request);
    }

    private static PipeEnvelope HandlePlayers(PipeEnvelope request)
    {
        List<WebPlayer> webPlayers = MainThreadContext.RunOnMainThread(() =>
            Player.List()
                .Select(player => new WebPlayer
                {
                    Index = player.GetIndex(),
                    Name = player.GetName(),
                    SteamId = player.GetSteamID()
                })
                .ToList());

        return PipeEnvelope.CreateResponse(request, webPlayers);
    }

    private static PipeEnvelope HandleKickPlayer(PipeEnvelope request)
    {
        KickPlayerRequest kickPlayerRequest = request.DeserializePayload<KickPlayerRequest>();
        MainThreadContext.RunOnMainThread(() =>
        {
            Player player = Player.List().FirstOrDefault(player => player.GetSteamID() == kickPlayerRequest.SteamId);
            if (player.Opaque.Pointer != 0) player.Kick(9, "");
        });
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

        MainThreadContext.RunOnMainThread(() =>
        {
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
            GlobalProperties.Chat.Send("&colr[255 165 0]" + PlayerMessages.Get(culture, "PlayerBanned", playerName.ReplaceLineEndings(" ")));
            GlobalProperties.Chat.Send("&colr[255 165 0]" + PlayerMessages.Get(culture, "SteamId", ban.SteamId));
            foreach (string line in reasonLines)
            {
                GlobalProperties.Chat.Send("&colr[255 165 0]" + PlayerMessages.Get(culture, "Reason", line));
            }
            GlobalProperties.Chat.Send("&colr[255 165 0]" + PlayerMessages.Get(culture, "Duration", duration));
            GlobalProperties.Chat.Send("&colr[255 165 0]======================================================");
        });

        return PipeEnvelope.CreateResponse(request);
    }

    private static PipeEnvelope HandleBroadcast(PipeEnvelope request)
    {
        BroadcastRequest broadcastRequest = request.DeserializePayload<BroadcastRequest>();
        string[] lines = GetChatMessageLines(broadcastRequest.Message);
        string title = GetChatTitle(broadcastRequest.Title);
        MainThreadContext.RunOnMainThread(() =>
        {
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
        });
        return PipeEnvelope.CreateResponse(request);
    }

    private static PipeEnvelope HandlePrivateAnnouncement(PipeEnvelope request)
    {
        PrivateAnnouncementRequest announcement = request.DeserializePayload<PrivateAnnouncementRequest>();
        if (string.IsNullOrWhiteSpace(announcement.SteamId) || announcement.SteamId.Length > 64)
            throw new InvalidDataException("A SteamID of at most 64 characters is required.");
        string[] lines = GetChatMessageLines(announcement.Message);
        string title = GetChatTitle(announcement.Title);
        bool delivered = MainThreadContext.RunOnMainThread(() =>
        {
            Player player = Player.List().FirstOrDefault(player => player.GetSteamID() == announcement.SteamId);
            if (player.Opaque.Pointer == 0) return false;

            GlobalProperties.Chat.SendPlayer(player, "&colr[255 165 0]======================================================");
            GlobalProperties.Chat.SendPlayer(player, $"&colr[255 165 0]{title}: {lines[0]}");
            foreach (string line in lines.Skip(1))
            {
                GlobalProperties.Chat.SendPlayer(player, $"&colr[255 165 0]{line}");
            }
            GlobalProperties.Chat.SendPlayer(player, "&colr[255 165 0]======================================================");
            return true;
        });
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

    private static PipeEnvelope HandleClearItems(PipeEnvelope request)
    {
        MainThreadContext.RunOnMainThread(() =>
        {
            foreach (var item in Items.List().Where(item => !item.IsPicked()))
            {
                item.Remove();
            }
        });
        return PipeEnvelope.CreateResponse(request);
    }
    
    private static PipeEnvelope HandleRestartServer(PipeEnvelope request)
    {
        RestartServerRequest restartServerRequest = request.DeserializePayload<RestartServerRequest>();
        MainThreadContext.RunOnMainThread(() =>
        {
            foreach (Player player in Player.List())
            {
                player.Kick(12, restartServerRequest.Reason);
            }
            GlobalProperties.Server.Restart();
        });
        return PipeEnvelope.CreateResponse(request);
    }
}