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

using System.Collections.Immutable;
using CbmrWebAdmin.ServerBinding.Data;
using CbmrWebAdmin.Shared;
using Microsoft.EntityFrameworkCore;

namespace CbmrWebAdmin.ServerBinding;

internal sealed class GameVoteStore(string path, ModerationCache moderation)
{
    internal const int HistoryPageSize = 25;
    private readonly Dictionary<long, GameVote> _active = new();
    private ImmutableHashSet<string> _kickElectorate = ImmutableHashSet<string>.Empty;
    public IEnumerable<GameVote> Active => _active.Values;
    public GameVoteSettings Settings { get; private set; } = new();

    public void Initialize()
    {
        using var database = WebPortalDbContext.Create(path);
        DateTime now = DateTime.UtcNow;
        database.GameVotes.Where(vote => vote.Result == GameVoteResult.Active && vote.Kind == GameVoteKind.Kick)
            .ExecuteUpdate(update => update.SetProperty(vote => vote.Result, GameVoteResult.Interrupted)
                .SetProperty(vote => vote.EndedAtUtc, now));
        foreach (GameVote poll in database.GameVotes.AsNoTracking().Include(vote => vote.Ballots)
                     .Where(vote => vote.Result == GameVoteResult.Active))
            _active.Add(poll.Id, poll);
        Settings = database.GameVoteSettings.Find(1)?.Settings ?? new();
    }

    public GameVotePage List(GameVoteListRequest request)
    {
        if (request.Offset < 0 || request.PageSize is < 1 or > 100)
            throw new InvalidDataException("Invalid vote history page.");
        if (request.Kind is { } kind && !Enum.IsDefined(kind))
            throw new InvalidDataException("Invalid vote kind.");
        if (request.Result is { } result && (!Enum.IsDefined(result) || result == GameVoteResult.Active))
            throw new InvalidDataException("Invalid vote result.");
        if (request.FromUtc is { Kind: not DateTimeKind.Utc } || request.ToUtc is { Kind: not DateTimeKind.Utc } ||
            request.FromUtc > request.ToUtc)
            throw new InvalidDataException("Invalid UTC date range.");

        using var database = WebPortalDbContext.Create(path);
        IQueryable<GameVote> query = database.GameVotes.AsNoTracking()
            .Where(vote => vote.Result != GameVoteResult.Active);

        if (request.Kind is { } filterKind)
            query = query.Where(vote => vote.Kind == filterKind);
        if (request.Result is { } filterResult)
            query = query.Where(vote => vote.Result == filterResult);
        if (request.FromUtc is { } from)
            query = query.Where(vote => vote.EndedAtUtc >= from);
        if (request.ToUtc is { } to)
            query = query.Where(vote => vote.EndedAtUtc <= to);
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            string trimmed = request.Search.Trim();
            string pattern = SearchPattern(trimmed);
            string idCandidate = trimmed.StartsWith('#') ? trimmed[1..] : trimmed;
            if (long.TryParse(idCandidate, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out long id))
            {
                query = query.Where(vote =>
                    vote.Id == id ||
                    EF.Functions.Like(vote.Initiator, pattern, @"\") ||
                    (vote.InitiatorId != null && EF.Functions.Like(vote.InitiatorId, pattern, @"\")) ||
                    (vote.TargetName != null && EF.Functions.Like(vote.TargetName, pattern, @"\")) ||
                    (vote.TargetId != null && EF.Functions.Like(vote.TargetId, pattern, @"\")) ||
                    EF.Functions.Like(vote.Question, pattern, @"\") ||
                    (vote.Description != null && EF.Functions.Like(vote.Description, pattern, @"\")) ||
                    (vote.HandledBy != null && EF.Functions.Like(vote.HandledBy, pattern, @"\")));
            }
            else
            {
                query = query.Where(vote =>
                    EF.Functions.Like(vote.Initiator, pattern, @"\") ||
                    (vote.InitiatorId != null && EF.Functions.Like(vote.InitiatorId, pattern, @"\")) ||
                    (vote.TargetName != null && EF.Functions.Like(vote.TargetName, pattern, @"\")) ||
                    (vote.TargetId != null && EF.Functions.Like(vote.TargetId, pattern, @"\")) ||
                    EF.Functions.Like(vote.Question, pattern, @"\") ||
                    (vote.Description != null && EF.Functions.Like(vote.Description, pattern, @"\")) ||
                    (vote.HandledBy != null && EF.Functions.Like(vote.HandledBy, pattern, @"\")));
            }
        }

        int total = query.Count();
        int offset = total == 0 ? 0 : Math.Min(request.Offset, (total - 1) / request.PageSize * request.PageSize);
        var ended = query.OrderByDescending(vote => vote.Id)
            .Skip(offset).Take(request.PageSize)
            .Select(vote => new
            {
                Vote = vote,
                Yes = vote.Ballots.Count(ballot => ballot.Yes),
                No = vote.Ballots.Count(ballot => !ballot.Yes)
            })
            .ToList();
        return new GameVotePage
        {
            Active = Active.OrderBy(vote => vote.Id).Select(vote => vote.ToRecord()).ToList(),
            Ended = ended.Select(row => row.Vote.ToRecord(row.Yes, row.No)).ToList(),
            HasMoreHistory = offset + ended.Count < total,
            EndedTotalCount = total,
            Settings = Settings
        };
    }

    private static string SearchPattern(string value) =>
        "%" + value.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";

    public List<GamePollVoter> ListPollVoters(long id)
    {
        using var database = WebPortalDbContext.Create(path);
        if (!database.GameVotes.Any(vote => vote.Id == id && vote.Kind == GameVoteKind.Poll))
            throw new InvalidDataException("Poll not found.");
        return database.GameBallots.AsNoTracking().Where(ballot => ballot.VoteId == id)
            .OrderBy(ballot => ballot.PlayerName ?? ballot.SteamId).ThenBy(ballot => ballot.SteamId)
            .Select(ballot => new GamePollVoter { Name = ballot.PlayerName, Yes = ballot.Yes, SteamId = ballot.SteamId })
            .ToList();
    }

    public void SaveSettings(GameVoteSettings settings)
    {
        if (!settings.IsValid()) throw new InvalidDataException("Invalid kick vote settings.");
        using var database = WebPortalDbContext.Create(path);
        if (database.GameVoteSettings.Find(1) is { } row) row.Settings = settings;
        else database.GameVoteSettings.Add(new GameVoteSettingsRow { Settings = settings });
        database.SaveChanges();
        Settings = settings;
    }

    public GameVote CreatePoll(CreateGamePollRequest input)
    {
        DateTime now = DateTime.UtcNow;
        if (string.IsNullOrWhiteSpace(input.Question) || input.Question.Length > 120 ||
            input.Description?.Length > 160 || input.DeadlineUtc.Kind != DateTimeKind.Utc || input.DeadlineUtc <= now)
            throw new InvalidDataException("Invalid poll.");
        ValidateAdmin(input.AdminName);
        return Add(new GameVote
        {
            Kind = GameVoteKind.Poll, Initiator = input.AdminName.Trim(),
            Question = input.Question.Trim().ReplaceLineEndings(" "),
            Description = input.Description?.Trim().ReplaceLineEndings(" "),
            StartedAtUtc = now, DeadlineUtc = input.DeadlineUtc,
            BroadcastOnStart = input.BroadcastOnStart, ShowOnJoin = input.ShowOnJoin, PublicBallots = input.PublicBallots
        });
    }

    public string? KickUnavailable(string steamId)
    {
        if (!Settings.AllowKickVotes) return "GameVoteKickDisabled";
        if (Active.Any(vote => vote.Kind == GameVoteKind.Kick)) return "GameVoteKickActive";
        if (Settings.CooldownMinutes <= 0) return null;
        using var database = WebPortalDbContext.Create(path);
        DateTime cutoff = DateTime.UtcNow.AddMinutes(-Settings.CooldownMinutes);
        return database.GameVotes.Any(vote =>
                vote.Kind == GameVoteKind.Kick && vote.InitiatorId == steamId && vote.StartedAtUtc > cutoff)
            ? "GameVoteKickCooldown" : null;
    }

    public GameVote StartKick(string steamId, string name, string targetId, string targetName,
        string reason, ImmutableHashSet<string> electorate)
    {
        DateTime now = DateTime.UtcNow;
        var vote = Add(new GameVote
        {
            Kind = GameVoteKind.Kick, InitiatorId = steamId, Initiator = name, TargetId = targetId,
            TargetName = targetName, Question = reason, Eligible = electorate.Count,
            StartedAtUtc = now, DeadlineUtc = now.AddSeconds(Settings.DurationSeconds), KickRules = Settings,
            PublicBallots = Settings.PublicBallots
        });
        _kickElectorate = electorate;
        return vote;
    }

    public bool CanVote(GameVote vote, string steamId) =>
        (vote.Kind == GameVoteKind.Poll || _kickElectorate.Contains(steamId)) &&
        !string.IsNullOrEmpty(steamId) && !vote.Ballots.Any(ballot => ballot.SteamId == steamId);

    public GameVoteView ToView(GameVote vote) => new(vote.ToRecord(),
        vote.Ballots.Select(ballot => ballot.SteamId).ToImmutableHashSet(StringComparer.Ordinal),
        vote.Kind == GameVoteKind.Kick ? _kickElectorate : null);

    public GameVote? Cast(long id, string steamId, string playerName, bool yes, DateTime receivedAtUtc)
    {
        if (!_active.TryGetValue(id, out var vote) || vote.DeadlineUtc <= receivedAtUtc || !CanVote(vote, steamId))
            return null;
        using var database = WebPortalDbContext.Create(path);
        var ballot = new GameBallot
        {
            VoteId = id, SteamId = steamId, Yes = yes,
            PlayerName = vote.Kind == GameVoteKind.Poll && !string.IsNullOrWhiteSpace(playerName) ? playerName : null
        };
        database.GameBallots.Add(ballot);
        database.SaveChanges();
        vote.Ballots.Add(ballot);
        return vote;
    }

    public GameVote Resolve(ResolveGameVoteRequest request, DateTime now)
    {
        ValidateAdmin(request.AdminName);
        if (!_active.TryGetValue(request.Id, out var vote) || vote.DeadlineUtc <= now)
            throw new InvalidDataException("This vote has already ended.");
        var result = (vote.Kind, request.Action) switch
        {
            (GameVoteKind.Kick, GameVoteAction.ForcePass) => GameVoteResult.Passed,
            (GameVoteKind.Kick, GameVoteAction.Reject) => GameVoteResult.Rejected,
            (GameVoteKind.Poll, GameVoteAction.EndPoll) => GameVoteResult.Ended,
            _ => throw new InvalidDataException("Invalid action for this vote.")
        };
        Finish(vote, result, now, request.AdminName.Trim());
        return vote;
    }

    public List<GameVote> Expire(DateTime now)
    {
        List<GameVote> expired = [];
        foreach (GameVote vote in Active.Where(vote => vote.DeadlineUtc <= now).ToList())
        {
            GameVoteResult result = GameVoteResult.Ended;
            if (vote.KickRules is { } rules)
            {
                int total = vote.Ballots.Count;
                result = total >= rules.RequiredParticipation(vote.Eligible) &&
                         vote.Ballots.Count(ballot => ballot.Yes) >= rules.RequiredApproval(total)
                    ? GameVoteResult.Passed : GameVoteResult.Failed;
            }
            Finish(vote, result, vote.DeadlineUtc, null);
            expired.Add(vote);
        }
        return expired;
    }

    private GameVote Add(GameVote vote)
    {
        using var database = WebPortalDbContext.Create(path);
        database.GameVotes.Add(vote);
        database.SaveChanges();
        _active.Add(vote.Id, vote);
        return vote;
    }

    private void Finish(GameVote vote, GameVoteResult result, DateTime ended, string? admin)
    {
        using var database = WebPortalDbContext.Create(path);
        using var transaction = database.Database.BeginTransaction();
        database.GameVotes.Where(row => row.Id == vote.Id).ExecuteUpdate(update => update
            .SetProperty(row => row.Result, result).SetProperty(row => row.EndedAtUtc, ended)
            .SetProperty(row => row.HandledBy, admin));
        Ban? ban = null;
        if (result == GameVoteResult.Passed && vote.KickRules is { } rules && vote.TargetId is { } target)
        {
            DateTime now = DateTime.UtcNow;
            var duration = TimeSpan.FromMinutes(rules.RejoinBanMinutes);
            ban = new Ban
            {
                SteamId = target, Reason = FormatKickBanReason(vote.Question), StartedAt = now, Duration = duration,
                ExpiresAt = now.Add(duration)
            };
            database.Bans.Add(ban);
            database.SaveChanges();
        }
        transaction.Commit();
        if (ban is not null) moderation.Set(ban);
        vote.Result = result;
        vote.EndedAtUtc = ended;
        vote.HandledBy = admin;
        _active.Remove(vote.Id);
        if (vote.Kind == GameVoteKind.Kick)
            _kickElectorate = ImmutableHashSet<string>.Empty;
    }

    internal static string FormatKickBanReason(string reason) => reason + "（玩家强制退场投票）";

    private static void ValidateAdmin(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 256) throw new InvalidDataException("Invalid administrator.");
    }
}
