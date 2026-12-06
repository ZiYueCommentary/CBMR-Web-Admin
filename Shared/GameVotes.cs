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
    [Key(0)] public int ParticipationNumerator { get; set; } = 1;
    [Key(1)] public int ParticipationDenominator { get; set; } = 3;
    [Key(2)] public int ApprovalNumerator { get; set; } = 1;
    [Key(3)] public int ApprovalDenominator { get; set; } = 2;
    [Key(4)] public int DurationSeconds { get; set; } = 30;
    [Key(5)] public int CooldownMinutes { get; set; } = 5;
    [Key(6)] public int RejoinBanMinutes { get; set; } = 10;

    public bool IsValid() => ParticipationNumerator > 0 && ParticipationDenominator >= ParticipationNumerator &&
        ApprovalNumerator > 0 && ApprovalDenominator >= ApprovalNumerator &&
        (long)ApprovalNumerator * 2 >= ApprovalDenominator &&
        DurationSeconds > 0 && CooldownMinutes >= 0 && RejoinBanMinutes > 0;

    public int RequiredParticipation(int online) =>
        (int)(((long)online * ParticipationNumerator + ParticipationDenominator - 1) / ParticipationDenominator);

    public int RequiredApproval(int votes) => Math.Max(votes / 2 + 1,
        (int)(((long)votes * ApprovalNumerator + ApprovalDenominator - 1) / ApprovalDenominator));
}

[MessagePackObject]
public sealed class GameVoteRecord
{
    [Key(0)] public long Id { get; init; }
    [Key(1)] public GameVoteKind Kind { get; init; }
    [Key(2)] public string? TargetId { get; init; }
    [Key(3)] public string? TargetName { get; init; }
    [Key(4)] public string Initiator { get; init; } = "";
    [Key(5)] public string Question { get; init; } = "";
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
}

[MessagePackObject]
public sealed class GameVotePage
{
    [Key(0)] public List<GameVoteRecord> Active { get; init; } = [];
    [Key(1)] public List<GameVoteRecord> Ended { get; init; } = [];
    [Key(2)] public GameVoteSettings Settings { get; init; } = new();
    [Key(3)] public bool HasMoreHistory { get; init; }
}

[MessagePackObject]
public sealed class CreateGamePollRequest
{
    [Key(0)] public string Question { get; init; } = "";
    [Key(1)] public string? Description { get; init; }
    [Key(2)] public DateTime DeadlineUtc { get; init; }
    [Key(3)] public string AdminName { get; init; } = "";
    [Key(4)] public bool BroadcastOnStart { get; init; }
    [Key(5)] public bool ShowOnJoin { get; init; }
}

[MessagePackObject]
public sealed class ResolveGameVoteRequest
{
    [Key(0)] public long Id { get; init; }
    [Key(1)] public GameVoteAction Action { get; init; }
    [Key(2)] public string AdminName { get; init; } = "";
}
