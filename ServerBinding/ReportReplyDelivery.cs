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

using CCB.Internal;
using CCB.Extensions;
using CbmrWebAdmin.ServerBinding.Data;
using CbmrWebAdmin.Shared;
using Microsoft.EntityFrameworkCore;

namespace CbmrWebAdmin.ServerBinding;

internal static class ReportReplyDelivery
{
    private const int LockStripeCount = 32;
    private static readonly SemaphoreSlim[] DeliveryLocks =
        Enumerable.Range(0, LockStripeCount).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private static SemaphoreSlim GetLock(string steamId) =>
        DeliveryLocks[(uint)StringComparer.Ordinal.GetHashCode(steamId) % LockStripeCount];

    internal static async Task<bool> DeliverAsync(string path, string steamId, PlayerLanguageSettings language,
        CancellationToken token, long? reportId = null)
    {
        if (string.IsNullOrEmpty(steamId)) return false;
        SemaphoreSlim deliveryLock = GetLock(steamId);
        await deliveryLock.WaitAsync(token);
        try
        {
            await using WebPortalDbContext database = WebPortalDbContext.Create(path);
            var query = database.Reports.AsNoTracking()
                .Where(report => report.ReporterSteamId == steamId && report.Handled && report.Reply != null);
            if (reportId is { } id) query = query.Where(report => report.Id == id);
            else query = query.Where(report => report.ReplyDeliveredAtUtc == null);
            var reports = await query.OrderBy(report => report.Id).ToListAsync(token);
            bool delivered = false;
            foreach (Report report in reports)
            {
                if (report.ReplyDeliveredAtUtc is not null)
                {
                    delivered = true;
                    continue;
                }
                bool online = false;
                await MainThreadContext.RunOnMainThreadAsync(ct =>
                {
                    if (ct.IsCancellationRequested) return;
                    Player player = Player.List().FirstOrDefault(player => player.GetSteamID() == steamId);
                    if (player.Opaque.Pointer == 0) return;
                    string admin = EntryPoint.SanitizeChatText(report.RepliedBy);
                    string reply = EntryPoint.SanitizeChatText(report.Reply);
                    string? outcomeKey = (report.ReplyIsReview, report.Accepted) switch
                    {
                        (true, true) => "ReportReviewAcceptedReply",
                        (true, false) => "ReportReviewRejectedReply",
                        (false, true) => "ReportAcceptedReply",
                        (false, false) => "ReportRejectedReply",
                        _ => null
                    };
                    string message = outcomeKey is not null
                        ? PlayerMessages.Get(language.Culture, outcomeKey,
                            EntryPoint.SanitizeChatText(report.ReportedName), admin, reply, report.Id)
                        : PlayerMessages.Get(language.Culture, "ReportReply", admin, reply, report.Id);
                    GlobalProperties.Chat.SendPlayer(player, message);
                    online = true;
                }, token);
                if (!online) break;
                DateTime deliveredAt = DateTime.UtcNow;
                // Persist after sending even if unload was requested in the meantime.
                await database.Reports.Where(current => current.Id == report.Id && current.HandledAtUtc == report.HandledAtUtc)
                    .ExecuteUpdateAsync(update => update.SetProperty(current => current.ReplyDeliveredAtUtc, deliveredAt),
                        CancellationToken.None);
                delivered = true;
                EntryPoint.ChatEvents.PublishEvent(PipeEnvelope.CreateEvent(PipeMessageType.ReportsUpdated));
            }
            return delivered;
        }
        finally { deliveryLock.Release(); }
    }
}
