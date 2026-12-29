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

using CCB.Extensions;
using CCB.Internal;
using CbmrWebAdmin.ServerBinding.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CbmrWebAdmin.ServerBinding;

public partial class EntryPoint
{
    private const int AnnouncementDialog = 28403;
    private sealed record PendingAnnouncement(long Id, string Title, string Content, int Revision, DateTime ExpiresAtUtc);
    private readonly Dictionary<string, Queue<PendingAnnouncement>> _announcementQueues = new(StringComparer.Ordinal);

    private async Task DeliverAnnouncementsAsync(string steamId, Queue<PendingAnnouncement> queue, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;

        List<PendingAnnouncement> pending;
        await using (WebPortalDbContext database = WebPortalDbContext.Create(_config.DatabasePath))
        {
            DateTime now = DateTime.UtcNow;
            pending = await database.Announcements.AsNoTracking()
                .Where(item => item.ExpiresAtUtc > now &&
                    !database.AnnouncementReads.Any(read => read.SteamId == steamId &&
                        read.AnnouncementId == item.Id && read.Revision == item.Revision))
                .OrderBy(item => item.CreatedAtUtc).ThenBy(item => item.Id)
                .Select(item => new PendingAnnouncement(item.Id, item.Title, item.Content, item.Revision, item.ExpiresAtUtc))
                .ToListAsync(token);
        }

        if (pending.Count == 0)
        {
            await MainThreadContext.RunOnMainThreadAsync(ct =>
            {
                if (ct.IsCancellationRequested) return;
                if (_announcementQueues.TryGetValue(steamId, out var current) && ReferenceEquals(current, queue))
                    _announcementQueues.Remove(steamId);
            }, token);
            return;
        }

        await MainThreadContext.RunOnMainThreadAsync(ct =>
        {
            if (ct.IsCancellationRequested ||
                !_announcementQueues.TryGetValue(steamId, out var current) || !ReferenceEquals(current, queue)) return;
            foreach (PendingAnnouncement item in pending) queue.Enqueue(item);
            ShowNextAnnouncement(steamId);
        }, token);
    }

    private void OnAnnouncementDialogAction(EventRegistry.PlayerDialogActionEventArg args)
    {
        if (args.Index != AnnouncementDialog) return;
        string steamId = args.Player.GetSteamID();
        if (string.IsNullOrEmpty(steamId)) return;
        ShowNextAnnouncement(steamId);
    }

    private void ShowNextAnnouncement(string steamId)
    {
        if (!_announcementQueues.TryGetValue(steamId, out var queue)) return;
        try
        {
            Player player = Player.List().FirstOrDefault(player => player.GetSteamID() == steamId);
            if (player.Opaque.Pointer == 0)
            {
                _announcementQueues.Remove(steamId);
                return;
            }

            DateTime now = DateTime.UtcNow;
            while (queue.TryDequeue(out PendingAnnouncement? announcement))
            {
                if (announcement.ExpiresAtUtc <= now) continue;
                player.ShowDialog(MessageDialogType, AnnouncementDialog, announcement.Title, announcement.Content,
                    PlayerMessages.Get(_playerLanguage.Culture, "AnnouncementOK"), "");
                string playerName = player.GetName() ?? "";
                PersistAnnouncementRead(steamId, announcement.Id, announcement.Revision, playerName, now);
                return;
            }
            _announcementQueues.Remove(steamId);
        }
        catch (Exception exception)
        {
            _announcementQueues.Remove(steamId);
            logger.LogError(exception, "Could not show announcement to player {SteamId}.", steamId);
        }
    }

    private void PersistAnnouncementRead(string steamId, long announcementId, int revision, string playerName, DateTime readAtUtc)
    {
        string databasePath = _config.DatabasePath;
        _ = Task.Run(async () =>
        {
            try
            {
                await using WebPortalDbContext database = WebPortalDbContext.Create(databasePath);
                AnnouncementRead? read = await database.AnnouncementReads.FindAsync(steamId, announcementId);
                if (read is null)
                {
                    read = new AnnouncementRead { SteamId = steamId, AnnouncementId = announcementId };
                    database.AnnouncementReads.Add(read);
                }
                if (read.Revision <= revision)
                {
                    read.Revision = revision;
                    read.PlayerName = playerName;
                    read.ReadAtUtc = readAtUtc;
                    await database.SaveChangesAsync();
                }
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Could not record announcement {AnnouncementId} read for {SteamId}.", announcementId, steamId);
            }
        });
    }
}
