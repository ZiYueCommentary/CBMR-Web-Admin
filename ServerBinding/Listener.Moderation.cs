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

using CbmrWebAdmin.ServerBinding.Data;
using CbmrWebAdmin.Shared;
using CbmrWebAdmin.Shared.Requests;
using Microsoft.EntityFrameworkCore;

namespace CbmrWebAdmin.ServerBinding;

public static partial class Listener
{
    private static async Task<PipeEnvelope> HandleListBansAsync(
        PipeEnvelope request, string databasePath, CancellationToken cancellationToken)
    {
        await using WebPortalDbContext database = WebPortalDbContext.Create(databasePath);
        DateTime utcNow = DateTime.UtcNow;
        List<Ban> bans = await database.ActiveBans(utcNow).OrderByDescending(ban => ban.Id).ToListAsync(cancellationToken);
        return PipeEnvelope.CreateResponse(request, bans
            .Select(ban => new BanRecord
            {
                Id = ban.Id,
                SteamId = ban.SteamId,
                Reason = ban.Reason,
                StartedAtUtc = DateTime.SpecifyKind(ban.StartedAt, DateTimeKind.Utc),
                ExpiresAtUtc = ban.ExpiresAt
            }).ToList());
    }

    private static async Task<PipeEnvelope> HandleListMutesAsync(
        PipeEnvelope request, string databasePath, CancellationToken cancellationToken)
    {
        await using WebPortalDbContext database = WebPortalDbContext.Create(databasePath);
        DateTime utcNow = DateTime.UtcNow;
        OwnMuteListRequest? own = request.MessageType == PipeMessageType.QueryOwnMutes
            ? request.DeserializePayload<OwnMuteListRequest>()
            : null;
        if (own is not null && (string.IsNullOrWhiteSpace(own.IssuerId) || !Enum.IsDefined(own.Status)))
            throw new InvalidDataException("Invalid request for own mutes.");
        BanStatus status = own?.Status ?? (request.MessageType switch
        {
            PipeMessageType.ListExpiredMutes => BanStatus.Expired,
            PipeMessageType.ListRevokedMutes => BanStatus.Revoked,
            _ => BanStatus.Active
        });
        IQueryable<Mute> query = status switch
        {
            BanStatus.Expired => database.ExpiredMutes(utcNow),
            BanStatus.Revoked => database.RevokedMutes(),
            BanStatus.All => database.Mutes.AsNoTracking(),
            _ => database.ActiveMutes(utcNow)
        };
        if (own is not null) query = query.Where(mute => mute.IssuerId == own.IssuerId);
        List<Mute> mutes = await query.OrderByDescending(mute => mute.Id).ToListAsync(cancellationToken);
        return PipeEnvelope.CreateResponse(request, mutes
            .Select(mute => new MuteRecord
            {
                Id = mute.Id,
                SteamId = mute.SteamId,
                Reason = mute.Reason,
                StartedAtUtc = DateTime.SpecifyKind(mute.StartedAt, DateTimeKind.Utc),
                ExpiresAtUtc = mute.ExpiresAt,
                Kind = mute.Kind == MuteKind.Voice ? MuteRecordKind.Voice : MuteRecordKind.Chat,
                RevokedAtUtc = mute.RevokedAt
            }).ToList());
    }

    private static async Task<PipeEnvelope> HandleUpdateModerationAsync(
        PipeEnvelope request, string databasePath, ModerationCache moderationCache, bool isMute, CancellationToken cancellationToken)
    {
        UpdateModerationRequest update = request.DeserializePayload<UpdateModerationRequest>();
        if (string.IsNullOrWhiteSpace(update.Reason) || update.Reason.Trim().Length > 2000)
            throw new InvalidDataException("A reason of at most 2000 characters is required.");
        if (update.ExpiresAtUtc is { } expiry && (expiry.Kind != DateTimeKind.Utc || expiry <= DateTime.UtcNow))
            throw new InvalidDataException("The expiration must be a future UTC date and time.");

        await using WebPortalDbContext database = WebPortalDbContext.Create(databasePath);
        if (isMute)
        {
            Mute? mute = await database.Mutes.SingleOrDefaultAsync(mute => mute.Id == update.Id &&
                (update.RequiredIssuerId == null || mute.IssuerId == update.RequiredIssuerId), cancellationToken);
            if (mute is null) return PipeEnvelope.CreateError(request, "Mute record not found.");
            if (mute.RevokedAt is not null) return PipeEnvelope.CreateError(request, PipeEnvelope.ModerationRevokedError);
            if (mute.ExpiresAt <= DateTime.UtcNow) return PipeEnvelope.CreateError(request, PipeEnvelope.MuteExpiredError);
            mute.Reason = update.Reason.Trim();
            mute.Duration = update.ExpiresAtUtc - mute.StartedAt;
            mute.ExpiresAt = update.ExpiresAtUtc;
            await database.SaveChangesAsync(cancellationToken);
            moderationCache.Set(mute);
        }
        else
        {
            Ban? ban = await database.Bans.SingleOrDefaultAsync(ban => ban.Id == update.Id &&
                (update.RequiredIssuerId == null || ban.IssuerId == update.RequiredIssuerId), cancellationToken);
            if (ban is null) return PipeEnvelope.CreateError(request, "Ban record not found.");
            if (ban.RevokedAt is not null) return PipeEnvelope.CreateError(request, PipeEnvelope.ModerationRevokedError);
            if (ban.ExpiresAt <= DateTime.UtcNow) return PipeEnvelope.CreateError(request, PipeEnvelope.BanExpiredError);
            if (update.RequiredIssuerId is not null &&
                (update.ExpiresAtUtc is not { } end || end > ban.StartedAt.AddDays(BanPlayerRequest.PatrollerMaximumDays)))
                throw new InvalidDataException("The ban exceeds the patroller limit.");
            ban.Reason = update.Reason.Trim();
            ban.Duration = update.ExpiresAtUtc - ban.StartedAt;
            ban.ExpiresAt = update.ExpiresAtUtc;
            await database.SaveChangesAsync(cancellationToken);
            moderationCache.Set(ban);
        }

        return PipeEnvelope.CreateResponse(request);
    }

    private static async Task<PipeEnvelope> HandleRemoveModerationAsync(
        PipeEnvelope request, string databasePath, ModerationCache moderationCache, bool isMute, CancellationToken cancellationToken)
    {
        RemoveModerationRequest removal = request.DeserializePayload<RemoveModerationRequest>();
        await using WebPortalDbContext database = WebPortalDbContext.Create(databasePath);
        if (isMute)
        {
            Mute? mute = await database.Mutes.SingleOrDefaultAsync(mute => mute.Id == removal.Id &&
                (removal.RequiredIssuerId == null || mute.IssuerId == removal.RequiredIssuerId), cancellationToken);
            if (mute is null) return PipeEnvelope.CreateError(request, "Moderation record not found.");
            if (mute.RevokedAt is not null) return PipeEnvelope.CreateError(request, PipeEnvelope.ModerationRevokedError);
            DateTime utcNow = DateTime.UtcNow;
            if (mute.ExpiresAt <= utcNow) return PipeEnvelope.CreateError(request, PipeEnvelope.MuteExpiredError);
            mute.RevokedAt = utcNow;
            await database.SaveChangesAsync(cancellationToken);
            moderationCache.Remove(mute);
        }
        else
        {
            Ban? ban = await database.Bans.SingleOrDefaultAsync(ban => ban.Id == removal.Id &&
                (removal.RequiredIssuerId == null || ban.IssuerId == removal.RequiredIssuerId), cancellationToken);
            if (ban is null) return PipeEnvelope.CreateError(request, "Moderation record not found.");
            if (ban.RevokedAt is not null) return PipeEnvelope.CreateError(request, PipeEnvelope.ModerationRevokedError);
            DateTime utcNow = DateTime.UtcNow;
            if (ban.ExpiresAt <= utcNow) return PipeEnvelope.CreateError(request, PipeEnvelope.BanExpiredError);
            ban.RevokedAt = utcNow;
            await database.SaveChangesAsync(cancellationToken);
            moderationCache.Remove(ban);
        }
        return PipeEnvelope.CreateResponse(request);
    }
}
