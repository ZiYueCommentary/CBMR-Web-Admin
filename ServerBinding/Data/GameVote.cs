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

using System.ComponentModel.DataAnnotations.Schema;
using CbmrWebAdmin.Shared;

namespace CbmrWebAdmin.ServerBinding.Data;

[Table("game_votes")]
internal sealed class GameVote
{
    public long Id { get; set; }
    public GameVoteKind Kind { get; set; }
    public string? TargetId { get; set; }
    public string? TargetName { get; set; }
    public string? InitiatorId { get; set; }
    public string Initiator { get; set; } = "";
    public string Question { get; set; } = "";
    public string? Description { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public DateTime DeadlineUtc { get; set; }
    public DateTime? EndedAtUtc { get; set; }
    public int Eligible { get; set; }
    public GameVoteResult Result { get; set; }
    public string? HandledBy { get; set; }
    public GameVoteSettings? KickRules { get; set; }
    public bool BroadcastOnStart { get; set; }
    public bool ShowOnJoin { get; set; }
    public bool PublicBallots { get; set; }
    public List<GameBallot> Ballots { get; set; } = [];

    public GameVoteRecord ToRecord() =>
        ToRecord(Ballots.Count(ballot => ballot.Yes), Ballots.Count(ballot => !ballot.Yes));

    public GameVoteRecord ToRecord(int yes, int no) => new()
    {
        Id = Id, Kind = Kind, TargetId = TargetId, TargetName = TargetName, Initiator = Initiator,
        Question = Question, Description = Description, Eligible = Eligible, Result = Result,
        StartedAtUtc = DateTime.SpecifyKind(StartedAtUtc, DateTimeKind.Utc),
        DeadlineUtc = DateTime.SpecifyKind(DeadlineUtc, DateTimeKind.Utc),
        EndedAtUtc = EndedAtUtc is { } ended ? DateTime.SpecifyKind(ended, DateTimeKind.Utc) : null,
        Yes = yes, No = no,
        HandledBy = HandledBy, KickRules = KickRules, BroadcastOnStart = BroadcastOnStart, ShowOnJoin = ShowOnJoin,
        PublicBallots = PublicBallots, InitiatorId = InitiatorId
    };
}

[Table("game_ballots")]
internal sealed class GameBallot
{
    public long VoteId { get; set; }
    public string SteamId { get; set; } = "";
    public string? PlayerName { get; set; }
    public bool Yes { get; set; }
}

[Table("game_vote_settings")]
internal sealed class GameVoteSettingsRow
{
    public int Id { get; set; } = 1;
    public GameVoteSettings Settings { get; set; } = new();
}
