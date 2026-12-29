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

using MessagePack;

namespace CbmrWebAdmin.Shared;

public enum GameVoteKind { Kick, Poll }
public enum GameVoteResult { Active, Passed, Failed, Rejected, Ended, Interrupted }
public enum GameVoteAction { ForcePass, Reject, EndPoll }

[MessagePackObject]
public sealed record GameVoteSettings
{
    [Key(4)] public int DurationSeconds { get; set; } = 30;
    [Key(5)] public int CooldownMinutes { get; set; } = 5;
    [Key(6)] public int RejoinBanMinutes { get; set; } = 10;
    [Key(7)] public int ParticipationPercent { get; set; } = 33;
    [Key(8)] public int ApprovalPercent { get; set; } = 50;
    [Key(9)] public bool PublicBallots { get; set; } = true;
    [Key(10)] public bool AllowKickVotes { get; set; } = true;

    public const int MaxDurationSeconds = 3600;
    public const int MaxCooldownMinutes = 43200;
    public const int MaxRejoinBanMinutes = 525600;

    public bool IsValid() => ParticipationPercent is >= 1 and <= 100 && ApprovalPercent is >= 1 and <= 100 &&
        DurationSeconds is >= 1 and <= MaxDurationSeconds &&
        CooldownMinutes is >= 0 and <= MaxCooldownMinutes &&
        RejoinBanMinutes is >= 1 and <= MaxRejoinBanMinutes;

    public int RequiredParticipation(int online) => RequiredPercent(online, ParticipationPercent);

    public int RequiredApproval(int votes) => Math.Max(votes / 2 + 1,
        RequiredPercent(votes, ApprovalPercent));

    private static int RequiredPercent(int count, int percent) => (int)(((long)count * percent + 99) / 100);
}

[MessagePackObject]
public sealed class GameVoteRecord
{
    [Key(0)] public long Id { get; init; }
    [Key(1)] public GameVoteKind Kind { get; init; }
    [Key(2)] public string? TargetId { get; init; }
    [Key(3)] public string? TargetName { get; init; }
    [Key(4)] public string Initiator { get; set; } = "";
    [Key(5)] public string Question { get; set; } = "";
    [Key(6)] public string? Description { get; init; }
    [Key(7)] public DateTime StartedAtUtc { get; init; }
    [Key(8)] public DateTime DeadlineUtc { get; init; }
    [Key(9)] public DateTime? EndedAtUtc { get; init; }
    [Key(10)] public int Yes { get; init; }
    [Key(11)] public int No { get; init; }
    [Key(12)] public int Eligible { get; init; }
    [Key(13)] public GameVoteResult Result { get; init; }
    [Key(14)] public string? HandledBy { get; init; }
    [Key(15)] public GameVoteSettings? KickRules { get; init; }
    [Key(16)] public bool BroadcastOnStart { get; init; }
    [Key(17)] public bool ShowOnJoin { get; init; }
    [Key(18)] public bool PublicBallots { get; init; }
    [Key(19)] public string? InitiatorId { get; init; }
}

[MessagePackObject]
public sealed class GameVoteListRequest
{
    [Key(0)] public int Offset { get; init; }
    [Key(1)] public int PageSize { get; set; } = 25;
    [Key(2)] public GameVoteKind? Kind { get; init; }
    [Key(3)] public GameVoteResult? Result { get; init; }
    [Key(4)] public string? Search { get; init; }
    [Key(5)] public DateTime? FromUtc { get; init; }
    [Key(6)] public DateTime? ToUtc { get; init; }
}

[MessagePackObject]
public sealed class GameVotePage
{
    [Key(0)] public List<GameVoteRecord> Active { get; set; } = [];
    [Key(1)] public List<GameVoteRecord> Ended { get; set; } = [];
    [Key(2)] public GameVoteSettings Settings { get; set; } = new();
    [Key(3)] public bool HasMoreHistory { get; init; }
    [Key(4)] public int EndedTotalCount { get; init; }
}

[MessagePackObject]
public sealed class GamePollVoter
{
    [Key(0)] public string? Name { get; init; }
    [Key(1)] public bool Yes { get; init; }
    [Key(2)] public string SteamId { get; set; } = "";
}

[MessagePackObject]
public sealed class CreateGamePollRequest
{
    [Key(0)] public string Question { get; set; } = "";
    [Key(1)] public string? Description { get; init; }
    [Key(2)] public DateTime DeadlineUtc { get; init; }
    [Key(3)] public string AdminName { get; set; } = "";
    [Key(4)] public bool BroadcastOnStart { get; init; }
    [Key(5)] public bool ShowOnJoin { get; init; }
    [Key(6)] public bool PublicBallots { get; init; }
}

[MessagePackObject]
public sealed class ResolveGameVoteRequest
{
    [Key(0)] public long Id { get; init; }
    [Key(1)] public GameVoteAction Action { get; init; }
    [Key(2)] public string AdminName { get; set; } = "";
}
