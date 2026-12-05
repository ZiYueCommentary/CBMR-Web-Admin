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
using Microsoft.EntityFrameworkCore;

namespace CbmrWebAdmin.ServerBinding;

internal static class WarningDelivery
{
    private static readonly SemaphoreSlim DeliveryLock = new(1, 1);

    internal static async Task<bool> DeliverAsync(string path, string steamId, PlayerLanguageSettings language,
        CancellationToken token, long? warningId = null)
    {
        await DeliveryLock.WaitAsync(token);
        try
        {
            await using WebPortalDbContext database = WebPortalDbContext.Create(path);
            var query = database.Warnings.AsNoTracking().Where(warning => warning.SteamId == steamId);
            if (warningId is { } id) query = query.Where(warning => warning.Id == id);
            else query = query.Where(warning => warning.DeliveredAtUtc == null);

            var warnings = await query.OrderBy(warning => warning.Id).ToListAsync(token);
            bool delivered = false;
            foreach (PlayerWarning warning in warnings)
            {
                if (warning.DeliveredAtUtc is not null)
                {
                    delivered = true;
                    continue;
                }

                bool sent = MainThreadContext.RunOnMainThread(() =>
                {
                    if (token.IsCancellationRequested) return false;
                    Player player = Player.List().FirstOrDefault(player => player.GetSteamID() == steamId);
                    if (player.Opaque.Pointer == 0) return false;

                    string message = PlayerMessages.Get(language.Culture, "PlayerWarning",
                        warning.IssuedBy.ReplaceLineEndings(" "), warning.Reason.ReplaceLineEndings(" "));
                    GlobalProperties.Chat.SendPlayer(player, message);
                    return true;
                });
                if (!sent) break;

                DateTime deliveredAt = DateTime.UtcNow;
                await database.Warnings.Where(current => current.Id == warning.Id)
                    .ExecuteUpdateAsync(update => update.SetProperty(current => current.DeliveredAtUtc, deliveredAt),
                        CancellationToken.None);
                delivered = true;
            }
            return delivered;
        }
        finally { DeliveryLock.Release(); }
    }
}
