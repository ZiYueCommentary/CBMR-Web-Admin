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
using CCB.Internal;
using CbmrWebAdmin.Shared;
using Microsoft.Extensions.Logging;

namespace CbmrWebAdmin.ServerBinding;

public partial class EntryPoint
{
    private const int KickPlayerDialog = 28405;
    private const int KickReasonDialog = 28406;
    private const int KickReasonLimit = 50;
    private GameVoteWorker _voteWorker = null!;
    private readonly SortedDictionary<long, GameVoteView> _activeVotes = new();
    private GameVoteSettings? _voteSettings;
    private bool _voteExpiryPending;
    private long _nextVoteUpdate;
    private readonly Dictionary<string, KickForm> _kickForms = new(StringComparer.Ordinal);
    private readonly Dictionary<string, VotePanel> _votePanels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _pendingVoteJoins = new(StringComparer.Ordinal);
    private readonly PerPlayerCooldown _voteCommandCooldown = new(1_500);

    private sealed record KickTarget(string Id, string Name);
    private sealed record KickForm(Player Player, List<KickTarget> Targets, KickTarget? Target = null);

    private void InitializeGameVotes(GameVoteView[] votes, GameVoteSettings settings)
    {
        foreach (var vote in votes) _activeVotes.Add(vote.Vote.Id, vote);
        _voteSettings = settings;
    }

    internal Task<PipeEnvelope> HandleVoteRequestAsync(PipeEnvelope request, CancellationToken token)
    {
        var worker = _voteWorker;
        DateTime now = DateTime.UtcNow;
        return worker.RequestAsync(store =>
        {
            FinishExpiredVotes(store, worker, now);
            switch (request.MessageType)
            {
                case PipeMessageType.ListGameVotes:
                    return PipeEnvelope.CreateResponse(request, store.List(request.DeserializePayload<GameVoteListRequest>()));
                case PipeMessageType.ListGamePollVoters:
                    return PipeEnvelope.CreateResponse(request, store.ListPollVoters(request.DeserializePayload<long>()));
                case PipeMessageType.CreateGamePoll:
                    var poll = store.ToView(store.CreatePoll(request.DeserializePayload<CreateGamePollRequest>()));
                    worker.Post(() => ShowStartedVote(poll));
                    return PipeEnvelope.CreateResponse(request, poll.Vote);
                case PipeMessageType.ResolveGameVote:
                    var vote = store.Resolve(request.DeserializePayload<ResolveGameVoteRequest>(), now).ToRecord();
                    worker.Post(() => ApplyVoteResult(vote));
                    return PipeEnvelope.CreateResponse(request, vote);
                case PipeMessageType.SaveGameVoteSettings:
                    var settings = request.DeserializePayload<GameVoteSettings>();
                    store.SaveSettings(settings);
                    worker.Post(() => _voteSettings = settings);
                    return PipeEnvelope.CreateResponse(request);
                default:
                    throw new InvalidDataException("Invalid game vote operation.");
            }
        }, token);
    }

    private string VoteText(string key, params object[] args) =>
        PlayerMessages.Get(_playerLanguage.Culture, key, args);

    private void VoteNotice(Player player, string key, params object[] args) =>
        GlobalProperties.Chat.SendPlayer(player, VoteText(key, args));

    private static ImmutableHashSet<string> OnlineVoters() => Player.List().Select(player => player.GetSteamID())
        .Where(id => !string.IsNullOrEmpty(id)).ToImmutableHashSet(StringComparer.Ordinal);

    private bool TryHandleVoteCommand(EventRegistry.PlayerChatEventArg args)
    {
        string command = (args.Text ?? "").Trim();
        bool kick = command.Equals("/kick", StringComparison.OrdinalIgnoreCase);
        bool polls = command.Equals("/polls", StringComparison.OrdinalIgnoreCase);
        bool? choice = command.Equals("/vote yes", StringComparison.OrdinalIgnoreCase) ? true :
            command.Equals("/vote no", StringComparison.OrdinalIgnoreCase) ? false : null;
        if (!kick && !polls && choice is null) return false;
        args.EventResult = false;
        try
        {
            var player = args.Player;
            string id = player.GetSteamID();
            if (string.IsNullOrEmpty(id)) return true;
            if (choice is { } yes)
            {
                if (!_voteCommandCooldown.TryStart(id)) return true;
                CastVote(player, id, yes);
                return true;
            }
            if (polls)
            {
                if (_votePanels.GetValueOrDefault(id)?.Vote is { Kind: GameVoteKind.Kick, Result: GameVoteResult.Active } vote &&
                    vote.DeadlineUtc > DateTime.UtcNow) return true;
                if (!ShowNextPoll(player))
                    VoteNotice(player, "GameVoteNoPolls");
                return true;
            }
            DateTime now = DateTime.UtcNow;
            if (_moderationCache.FindActive(id, MuteKind.Chat, now) is { } mute)
            {
                if (_chatMuteNoticeCooldown.TryStart(id))
                    SendChatMuteNotice(player, mute, now);
                return true;
            }
            if (!_voteCommandCooldown.TryStart(id)) return true;
            var worker = _voteWorker;
            SubmitVoteWork(player, id, store =>
            {
                FinishExpiredVotes(store, worker, now);
                string? unavailable = store.KickUnavailable(id);
                PostForVotePlayer(worker, player, id, () =>
                {
                    if (unavailable is not null) VoteNotice(player, unavailable);
                    else if (!_kickForms.ContainsKey(id)) ShowKickTargets(player);
                });
            });
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not open the game vote.");
            VoteNotice(args.Player, "GameVoteFailed");
        }
        return true;
    }

    private void SubmitVoteWork(Player player, string id, Action<GameVoteStore> execute)
    {
        var worker = _voteWorker;
        if (!worker.TryEnqueue(execute, exception =>
            {
                logger.LogError(exception, "Could not process the game vote.");
                PostForVotePlayer(worker, player, id, () => VoteNotice(player, "GameVoteFailed"));
            }))
            VoteNotice(player, "GameVoteFailed");
    }

    private static void PostForVotePlayer(GameVoteWorker worker, Player player, string id, Action update) =>
        worker.Post(() =>
        {
            if (Player.List().Any(online => online == player && online.GetSteamID() == id)) update();
        });

    private void CastVote(Player player, string id, bool yes)
    {
        DateTime now = DateTime.UtcNow;
        if (_votePanels.GetValueOrDefault(id) is not { } panel || panel.Player != player ||
            !_activeVotes.TryGetValue(panel.Vote.Id, out var active) || active.Vote.DeadlineUtc <= now)
        {
            VoteNotice(player, "GameVoteNoDisplayedVote");
            return;
        }
        if (!active.CanVote(id))
        {
            VoteNotice(player, active.Voters.Contains(id) ? "GameVoteAlreadyVoted" : "GameVoteNotEligible");
            return;
        }
        long voteId = active.Vote.Id;
        string voterName = player.GetName().ReplaceLineEndings(" ");
        if (string.IsNullOrWhiteSpace(voterName)) voterName = id;
        var worker = _voteWorker;
        SubmitVoteWork(player, id, store =>
        {
            if (store.Cast(voteId, id, voterName, yes, now) is not { } vote)
            {
                PostForVotePlayer(worker, player, id, () => VoteNotice(player, "GameVoteBallotUnavailable"));
                return;
            }
            var view = store.ToView(vote);
            worker.Post(() =>
            {
                _activeVotes[voteId] = view;
                if (view.Vote.Kind == GameVoteKind.Poll && _votePanels.GetValueOrDefault(id)?.Vote.Id == voteId)
                    RemoveVotePanel(id);
                if (view.Vote.PublicBallots)
                    GlobalProperties.Chat.Send(VoteText(yes ? "GameVotePublicYes" : "GameVotePublicNo",
                        voterName.Replace('&', '＆')));
            });
        });
    }

    private void ShowKickTargets(Player player)
    {
        string id = player.GetSteamID();
        if (string.IsNullOrEmpty(id)) return;
        CloseReportForm(id);
        var targets = Player.List().Select(candidate => new KickTarget(candidate.GetSteamID(), candidate.GetName() ?? ""))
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
        GameVoteSettings rules = _voteSettings!;
        int required = rules.RequiredParticipation(online);
        string approval = rules.ApprovalPercent == 50
            ? VoteText("GameVoteStrictMajority")
            : VoteText(rules.ApprovalPercent < 50 ? "GameVoteApprovalWithMajority" : "GameVoteApprovalPercent", rules.ApprovalPercent);
        string conditions = VoteText("GameVoteConditions", rules.ParticipationPercent,
            required, online, approval, rules.RequiredApproval(required));
        if (rules.PublicBallots) conditions += "\n" + VoteText("GameVotePublicBallotsHint");
        form.Player.ShowDialog(InputDialogType, KickReasonDialog,
            VoteText("GameVoteReasonTitle", form.Target!.Name.ReplaceLineEndings(" ")), conditions,
            VoteText("GameVoteStart"), VoteText("GameVoteBack"));
    }

    private void OnKickDialogAction(EventRegistry.PlayerDialogActionEventArg args)
    {
        if (args.Index is not (KickPlayerDialog or KickReasonDialog)) return;
        string id = args.Player.GetSteamID();
        if (string.IsNullOrEmpty(id)) return;
        if (!_kickForms.TryGetValue(id, out KickForm? form) || args.Player != form.Player ||
            (args.Index == KickPlayerDialog) != (form.Target is null)) return;
        try
        {
            if (_voteSettings is { AllowKickVotes: false })
            {
                CloseKickForm(id);
                VoteNotice(args.Player, "GameVoteKickDisabled");
                return;
            }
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
            string reason = (args.Input ?? "").Trim().ReplaceLineEndings(" ");
            if (reason.Length is 0 or > KickReasonLimit)
            {
                VoteNotice(args.Player, "GameVoteInvalidReason", KickReasonLimit);
                ShowKickReason(form);
                return;
            }
            CloseKickForm(id);
            var player = args.Player;
            string name = player.GetName();
            var electorate = OnlineVoters();
            KickTarget target = form.Target!;
            if (!electorate.Contains(target.Id))
            {
                VoteNotice(args.Player, "GameVoteNoTarget");
                return;
            }
            var worker = _voteWorker;
            DateTime now = DateTime.UtcNow;
            SubmitVoteWork(player, id, store =>
            {
                FinishExpiredVotes(store, worker, now);
                if (store.KickUnavailable(id) is { } unavailable)
                {
                    PostForVotePlayer(worker, player, id, () => VoteNotice(player, unavailable));
                    return;
                }
                var vote = store.ToView(store.StartKick(id, name, target.Id, target.Name, reason, electorate));
                worker.Post(() => ShowStartedVote(vote));
            });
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

    private void ShowStartedVote(GameVoteView view)
    {
        GameVoteRecord vote = view.Vote;
        _activeVotes.Add(vote.Id, view);
        if (vote.BroadcastOnStart)
            GlobalProperties.Chat.Send(VoteText(vote.PublicBallots ? "GameVotePublicPollBroadcast" : "GameVotePollBroadcast",
                SanitizeChatText(vote.Question)));
        if (vote.DeadlineUtc <= DateTime.UtcNow) return;
        foreach (Player player in Player.List())
        {
            string steamId = player.GetSteamID();
            if (string.IsNullOrEmpty(steamId)) continue;
            if (vote.Kind == GameVoteKind.Kick || !_votePanels.ContainsKey(steamId))
                TryShowVotePanel(player, vote);
        }
    }

    private void ShowVotePanel(Player player, GameVoteRecord vote)
    {
        string steamId = player.GetSteamID();
        if (string.IsNullOrEmpty(steamId)) return;
        RemoveVotePanel(steamId);
        var panel = new VotePanel(player, vote);
        _votePanels.Add(steamId, panel);
        RenderVotePanel(steamId, panel, DateTime.UtcNow);
    }

    private void TryShowVotePanel(Player player, GameVoteRecord vote)
    {
        try { ShowVotePanel(player, vote); }
        catch (Exception exception) { logger.LogError(exception, "Could not show vote {VoteId}.", vote.Id); }
    }

    private bool ShowNextPoll(Player player)
    {
        string steamId = player.GetSteamID();
        long current = _votePanels.GetValueOrDefault(steamId)?.Vote.Id ?? 0;
        DateTime now = DateTime.UtcNow;
        var polls = _activeVotes.Values.Where(view => view.Vote.Kind == GameVoteKind.Poll &&
            view.Vote.DeadlineUtc > now && view.CanVote(steamId));
        var next = polls.FirstOrDefault(view => view.Vote.Id > current) ?? polls.FirstOrDefault();
        if (next is null) return false;
        ShowVotePanel(player, next.Vote);
        return true;
    }

    private void ShowJoinVote(Player player, string id)
    {
        if (_votePanels.ContainsKey(id)) return;
        DateTime now = DateTime.UtcNow;
        var vote = _activeVotes.Values.Where(view => view.Vote.DeadlineUtc > now &&
                (view.Vote.Kind == GameVoteKind.Kick || (view.Vote.ShowOnJoin && view.CanVote(id))))
            .MinBy(view => view.Vote.Kind)?.Vote;
        if (vote is not null) ShowVotePanel(player, vote);
    }

    private void RemoveVotePanel(string id)
    {
        if (_votePanels.Remove(id, out VotePanel? panel)) panel.Remove();
    }

    private void QueueVoteExpiry(DateTime now)
    {
        if (_voteExpiryPending || !_activeVotes.Values.Any(view => view.Vote.DeadlineUtc <= now)) return;
        var worker = _voteWorker;
        _voteExpiryPending = worker.TryEnqueue(store =>
        {
            FinishExpiredVotes(store, worker, now);
            worker.Post(() => _voteExpiryPending = false);
        }, exception =>
        {
            logger.LogError(exception, "Could not finish expired game votes.");
            worker.Post(() => _voteExpiryPending = false);
        });
    }

    private void UpdateGameVotes()
    {
        for (int i = 0; i < 16 && _voteWorker.TryTakeUpdate(out var update); i++)
        {
            try { update(); }
            catch (Exception exception) { logger.LogError(exception, "Could not apply a game vote update."); }
        }
        if (_voteSettings is null) return;
        long tick = Environment.TickCount64;
        if (tick < _nextVoteUpdate) return;
        _nextVoteUpdate = tick + 1000;
        try
        {
            DateTime now = DateTime.UtcNow;
            QueueVoteExpiry(now);
            foreach (var (id, panel) in _votePanels.ToArray())
            {
                try
                {
                    if (panel.HideAtUtc <= now)
                    {
                        RemoveVotePanel(id);
                        var poll = _activeVotes.Values.FirstOrDefault(view => view.Vote.Kind == GameVoteKind.Poll &&
                            view.Vote.DeadlineUtc > now && view.Vote.ShowOnJoin && view.CanVote(id))?.Vote;
                        if (poll is not null && Player.List().Any(online => online == panel.Player && online.GetSteamID() == id))
                            TryShowVotePanel(panel.Player, poll);
                    }
                    else if (panel.Vote.Result == GameVoteResult.Active || !panel.FinishedRendered)
                    {
                        RenderVotePanel(id, panel, now);
                    }
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "Could not update vote panel for player {SteamId}.", id);
                }
            }
            if (_pendingVoteJoins.Count == 0) return;
            foreach (Player player in Player.List())
            {
                string id = player.GetSteamID();
                if (!string.IsNullOrEmpty(id) && _pendingVoteJoins.TryGetValue(id, out long ready) && tick >= ready)
                {
                    _pendingVoteJoins.Remove(id);
                    try { ShowJoinVote(player, id); }
                    catch (Exception exception) { logger.LogError(exception, "Could not show join vote for player {SteamId}.", id); }
                }
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not update game votes.");
        }
    }

    private void FinishExpiredVotes(GameVoteStore store, GameVoteWorker worker, DateTime now)
    {
        foreach (var vote in store.Expire(now))
        {
            var result = vote.ToRecord();
            worker.Post(() => ApplyVoteResult(result));
        }
    }

    private void ApplyVoteResult(GameVoteRecord vote)
    {
        _activeVotes.Remove(vote.Id);
        foreach (var (id, panel) in _votePanels)
        {
            if (panel.Vote.Id != vote.Id) continue;
            panel.Vote = vote;
            panel.FinishedRendered = false;
            panel.HideAtUtc = DateTime.UtcNow.AddSeconds(3);
        }
        if (vote.Result == GameVoteResult.Passed && vote.TargetId is not null)
        {
            Player target = Player.List().FirstOrDefault(player => player.GetSteamID() == vote.TargetId);
            if (target != Player.Null)
                target.Kick(9, VoteText("GameVoteKicked", GameVoteStore.FormatKickBanReason(vote.Question),
                    vote.KickRules!.RejoinBanMinutes));
        }
    }

    private void RenderVotePanel(string id, VotePanel panel, DateTime now)
    {
        var view = _activeVotes.GetValueOrDefault(panel.Vote.Id);
        GameVoteRecord vote = panel.Vote = view?.Vote ?? panel.Vote;
        int yes = vote.Yes;
        int total = vote.Yes + vote.No;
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
        string instructions = !active || view is null ? "" :
            vote.DeadlineUtc <= now ? VoteText("GameVoteFinishing") :
            view.CanVote(id) ? VoteText("GameVoteBallotCommands") :
            VoteText(view.Voters.Contains(id) ? "GameVoteAlreadyVoted" : "GameVoteNotEligible");
        bool hasNext = active && !kick && _activeVotes.Values.Any(other => other.Vote.Kind == GameVoteKind.Poll &&
            other.Vote.Id != vote.Id && other.Vote.DeadlineUtc > now && other.CanVote(id));
        panel.Render(title, subtitle, status, counts, yes / size, (total - yes) / size,
            instructions, hasNext ? VoteText("GameVoteNextPollCommand") : "",
            vote.PublicBallots ? VoteText("GameVotePublicBallotsHint") : "");
        if (!active) panel.FinishedRendered = true;
    }

    private string FormatVoteRemaining(TimeSpan remaining)
    {
        long seconds = Math.Max(0, (long)Math.Ceiling(remaining.TotalSeconds));
        return seconds >= 86400 ? VoteText("GameVoteRemainingDays", seconds / 86400, seconds / 3600 % 24)
            : seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}"
            : $"{seconds / 60}:{seconds % 60:00}";
    }
}
