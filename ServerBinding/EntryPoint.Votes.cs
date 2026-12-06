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
using CbmrWebAdmin.ServerBinding.Data;
using CbmrWebAdmin.Shared;
using Microsoft.Extensions.Logging;

namespace CbmrWebAdmin.ServerBinding;

public partial class EntryPoint
{
    private const int KickPlayerDialog = 28405;
    private const int KickReasonDialog = 28406;
    private const int KickReasonLimit = 50;
    private GameVoteStore _votes = null!;
    private long _nextVoteUpdate;
    private readonly Dictionary<string, KickForm> _kickForms = new(StringComparer.Ordinal);
    private readonly Dictionary<string, VotePanel> _votePanels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _pendingVoteJoins = new(StringComparer.Ordinal);

    private sealed record KickTarget(string Id, string Name);
    private sealed record KickForm(Player Player, List<KickTarget> Targets, KickTarget? Target = null);

    internal PipeEnvelope HandleVoteRequest(PipeEnvelope request)
    {
        DateTime now = DateTime.UtcNow;
        FinishExpiredVotes(now);
        switch (request.MessageType)
        {
            case PipeMessageType.ListGameVotes:
                return PipeEnvelope.CreateResponse(request, _votes.List(request.DeserializePayload<int>()));
            case PipeMessageType.CreateGamePoll:
                GameVote poll = _votes.CreatePoll(request.DeserializePayload<CreateGamePollRequest>());
                if (poll.BroadcastOnStart)
                    GlobalProperties.Chat.Send(VoteText("GameVotePollBroadcast", poll.Question));
                foreach (Player player in Player.List())
                {
                    if (!_votePanels.ContainsKey(player.GetSteamID())) TryShowVotePanel(player, poll);
                }
                return PipeEnvelope.CreateResponse(request, poll.ToRecord());
            case PipeMessageType.ResolveGameVote:
                GameVote vote = _votes.Resolve(request.DeserializePayload<ResolveGameVoteRequest>(), now);
                ApplyVoteResult(vote);
                return PipeEnvelope.CreateResponse(request, vote.ToRecord());
            case PipeMessageType.SaveGameVoteSettings:
                _votes.SaveSettings(request.DeserializePayload<GameVoteSettings>());
                return PipeEnvelope.CreateResponse(request);
            default:
                throw new InvalidDataException("Invalid game vote operation.");
        }
    }

    private string VoteText(string key, params object[] args) =>
        PlayerMessages.Get(_playerLanguage.Culture, key, args);

    private void VoteNotice(Player player, string key, params object[] args) =>
        GlobalProperties.Chat.SendPlayer(player, VoteText(key, args));

    private static HashSet<string> OnlineVoters() => Player.List().Select(player => player.GetSteamID())
        .Where(id => !string.IsNullOrEmpty(id)).ToHashSet(StringComparer.Ordinal);

    private bool TryHandleVoteCommand(EventRegistry.PlayerChatEventArg args)
    {
        string command = args.Text.Trim();
        bool kick = command.Equals("/kick", StringComparison.OrdinalIgnoreCase);
        bool polls = command.Equals("/polls", StringComparison.OrdinalIgnoreCase);
        if (!kick && !polls) return false;
        args.EventResult = false;
        try
        {
            FinishExpiredVotes(DateTime.UtcNow);
            string id = args.Player.GetSteamID();
            if (polls)
            {
                if (_votePanels.GetValueOrDefault(id)?.Vote.Kind == GameVoteKind.Kick &&
                    _votePanels[id].Vote.Result == GameVoteResult.Active) return true;
                if (!ShowNextPoll(args.Player))
                    VoteNotice(args.Player, "GameVoteNoPolls");
                return true;
            }
            if (string.IsNullOrEmpty(id)) return true;
            if (_votes.KickUnavailable(id) is { } unavailable)
            {
                VoteNotice(args.Player, unavailable);
                return true;
            }
            ShowKickTargets(args.Player);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not open the game vote.");
            VoteNotice(args.Player, "GameVoteFailed");
        }
        return true;
    }

    private void ShowKickTargets(Player player)
    {
        string id = player.GetSteamID();
        var targets = Player.List().Select(candidate => new KickTarget(candidate.GetSteamID(), candidate.GetName()))
            .Where(target => !string.IsNullOrEmpty(target.Id) && target.Id != id).ToList();
        if (targets.Count == 0)
        {
            CloseKickForm(id);
            VoteNotice(player, "GameVoteNoTarget");
            return;
        }
        _kickForms[id] = new KickForm(player, targets);
        player.ShowDialog(ListDialogType, KickPlayerDialog, VoteText("GameVotePickPlayer"),
            string.Join("\n", targets.Select(target => target.Name.ReplaceLineEndings(" ").Replace('\t', ' '))),
            VoteText("ReportNext"), VoteText("ReportCancel"));
    }

    private void ShowKickReason(KickForm form)
    {
        int online = OnlineVoters().Count;
        GameVoteSettings rules = _votes.Settings;
        int required = rules.RequiredParticipation(online);
        string approval = rules.ApprovalNumerator * 2L == rules.ApprovalDenominator
            ? VoteText("GameVoteStrictMajority")
            : VoteText("GameVoteApprovalFraction", rules.ApprovalNumerator, rules.ApprovalDenominator);
        form.Player.ShowDialog(InputDialogType, KickReasonDialog,
            VoteText("GameVoteReasonTitle", form.Target!.Name.ReplaceLineEndings(" ")),
            VoteText("GameVoteConditions", rules.ParticipationNumerator, rules.ParticipationDenominator,
                required, online, approval, rules.RequiredApproval(required)),
            VoteText("GameVoteStart"), VoteText("GameVoteBack"));
    }

    private void OnKickDialogAction(EventRegistry.PlayerDialogActionEventArg args)
    {
        if (args.Index is not (KickPlayerDialog or KickReasonDialog)) return;
        string id = args.Player.GetSteamID();
        if (!_kickForms.TryGetValue(id, out KickForm? form) ||
            (args.Index == KickPlayerDialog) != (form.Target is null)) return;
        try
        {
            if (args.Index == KickPlayerDialog)
            {
                if (!args.Response || args.Selecteditem < 0 || args.Selecteditem >= form.Targets.Count)
                {
                    CloseKickForm(id);
                    return;
                }
                form = form with { Target = form.Targets[args.Selecteditem] };
                _kickForms[id] = form;
                ShowKickReason(form);
                return;
            }
            if (!args.Response)
            {
                ShowKickTargets(args.Player);
                return;
            }
            string reason = args.Input.Trim().ReplaceLineEndings(" ");
            if (reason.Length is 0 or > KickReasonLimit)
            {
                VoteNotice(args.Player, "GameVoteInvalidReason", KickReasonLimit);
                ShowKickReason(form);
                return;
            }
            CloseKickForm(id);
            FinishExpiredVotes(DateTime.UtcNow);
            if (_votes.KickUnavailable(id) is { } unavailable)
            {
                VoteNotice(args.Player, unavailable);
                return;
            }
            HashSet<string> electorate = OnlineVoters();
            KickTarget target = form.Target!;
            if (!electorate.Contains(target.Id))
            {
                VoteNotice(args.Player, "GameVoteNoTarget");
                return;
            }
            GameVote vote = _votes.StartKick(id, args.Player.GetName(), target.Id, target.Name, reason, electorate);
            foreach (Player player in Player.List()) TryShowVotePanel(player, vote);
        }
        catch (Exception exception)
        {
            CloseKickForm(id);
            logger.LogError(exception, "Could not start a kick vote.");
            VoteNotice(args.Player, "GameVoteFailed");
        }
    }

    private void CloseKickForm(string id)
    {
        if (_kickForms.Remove(id, out KickForm? form)) form.Player.HideDialog();
    }

    private void ShowVotePanel(Player player, GameVote vote)
    {
        string steamId = player.GetSteamID();
        RemoveVotePanel(steamId);
        var panel = new VotePanel(player, vote);
        _votePanels.Add(steamId, panel);
        RenderVotePanel(steamId, panel, DateTime.UtcNow);
    }

    private void TryShowVotePanel(Player player, GameVote vote)
    {
        try { ShowVotePanel(player, vote); }
        catch (Exception exception) { logger.LogError(exception, "Could not show vote {VoteId}.", vote.Id); }
    }

    private bool ShowNextPoll(Player player)
    {
        string steamId = player.GetSteamID();
        long current = _votePanels.GetValueOrDefault(steamId)?.Vote.Id ?? 0;
        GameVote? next = _votes.Active.Where(vote => vote.Kind == GameVoteKind.Poll && _votes.CanVote(vote, steamId))
            .OrderBy(vote => vote.Id <= current).ThenBy(vote => vote.Id).FirstOrDefault();
        if (next is null) return false;
        ShowVotePanel(player, next);
        return true;
    }

    private void ShowJoinVote(Player player, string id)
    {
        if (_votePanels.ContainsKey(id)) return;
        var vote = _votes.Active.Where(vote => vote.Kind == GameVoteKind.Kick ||
                (vote.ShowOnJoin && _votes.CanVote(vote, id)))
            .OrderBy(vote => vote.Kind).ThenBy(vote => vote.Id).FirstOrDefault();
        if (vote is not null) ShowVotePanel(player, vote);
    }

    private void RemoveVotePanel(string id)
    {
        if (_votePanels.Remove(id, out VotePanel? panel)) panel.Remove();
    }

    private void OnVotePanelClick(EventRegistry.PlayerClickGuiEventArg args)
    {
        string steamId = args.Player.GetSteamID();
        if (!_votePanels.TryGetValue(steamId, out VotePanel? panel) || panel.Player != args.Player) return;
        try
        {
            if (panel.IsNext(args.Element))
                ShowNextPoll(args.Player);
            else if (panel.GetChoice(args.Element) is { } choice && _votes.Cast(panel.Vote.Id, steamId, choice))
                RenderVotePanel(steamId, panel, DateTime.UtcNow);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not cast a game vote.");
            VoteNotice(args.Player, "GameVoteFailed");
        }
    }

    private void UpdateGameVotes()
    {
        long tick = Environment.TickCount64;
        if (tick < _nextVoteUpdate) return;
        _nextVoteUpdate = tick + 1000;
        try
        {
            DateTime now = DateTime.UtcNow;
            FinishExpiredVotes(now);
            foreach (var (id, panel) in _votePanels.ToArray())
            {
                if (panel.HideAtUtc <= now)
                {
                    RemoveVotePanel(id);
                    var poll = _votes.Active.Where(vote => vote.Kind == GameVoteKind.Poll &&
                            vote.ShowOnJoin && _votes.CanVote(vote, id))
                        .OrderBy(vote => vote.Id).FirstOrDefault();
                    if (poll is not null) ShowVotePanel(panel.Player, poll);
                }
                else RenderVotePanel(id, panel, now);
            }
            if (_pendingVoteJoins.Count == 0) return;
            foreach (Player player in Player.List())
            {
                string id = player.GetSteamID();
                if (_pendingVoteJoins.TryGetValue(id, out long ready) && tick >= ready)
                {
                    _pendingVoteJoins.Remove(id);
                    ShowJoinVote(player, id);
                }
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not update game votes.");
        }
    }

    private void FinishExpiredVotes(DateTime now)
    {
        foreach (GameVote vote in _votes.Expire(now)) ApplyVoteResult(vote);
    }

    private void ApplyVoteResult(GameVote vote)
    {
        if (vote.Result == GameVoteResult.Passed && vote.TargetId is not null)
        {
            Player target = Player.List().FirstOrDefault(player => player.GetSteamID() == vote.TargetId);
            if (target != Player.Null)
                target.Kick(9, VoteText("GameVoteKicked", vote.Question, vote.KickRules!.RejoinBanMinutes));
        }
        foreach (var panel in _votePanels.Values)
        {
            if (panel.Vote.Id == vote.Id) panel.HideAtUtc = DateTime.UtcNow.AddSeconds(3);
        }
    }

    private void RenderVotePanel(string id, VotePanel panel, DateTime now)
    {
        GameVote vote = panel.Vote;
        int yes = vote.Ballots.Count(ballot => ballot.Yes);
        int total = vote.Ballots.Count;
        bool kick = vote.Kind == GameVoteKind.Kick;
        string title = kick ? VoteText("GameVoteKickTitle", vote.TargetName!) : vote.Question;
        string subtitle = kick ? VoteText("GameVoteKickBy", vote.Initiator, vote.Question) : vote.Description ?? "";
        bool active = vote.Result == GameVoteResult.Active;
        string status = !active ? VoteText("GameVoteResult" + vote.Result) :
            FormatVoteRemaining(vote.DeadlineUtc - now);
        string counts = vote.KickRules is { } rules
            ? VoteText("GameVoteKickCounts", yes, total - yes, total, rules.RequiredParticipation(vote.Eligible),
                rules.RequiredApproval(Math.Max(total, rules.RequiredParticipation(vote.Eligible))))
            : VoteText("GameVotePollCounts", yes, total - yes);
        float size = Math.Max(1, kick ? vote.Eligible : total);
        bool hasNext = !kick && _votes.Active.Any(other => other.Kind == GameVoteKind.Poll &&
            other.Id != vote.Id && _votes.CanVote(other, id));
        panel.Render(title, subtitle, status, counts, yes / size, (total - yes) / size,
            active && _votes.CanVote(vote, id),
            VoteText(kick ? "GameVoteAgree" : "GameVoteApprove"), VoteText("GameVoteOppose"),
            hasNext ? VoteText("ReportNext") : null, !active);
    }

    private string FormatVoteRemaining(TimeSpan remaining)
    {
        long seconds = Math.Max(0, (long)Math.Ceiling(remaining.TotalSeconds));
        return seconds >= 86400 ? VoteText("GameVoteRemainingDays", seconds / 86400, seconds / 3600 % 24)
            : seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}"
            : $"{seconds / 60}:{seconds % 60:00}";
    }
}
