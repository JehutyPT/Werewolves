using Werewolves.Core.GameLogic.Models.InternalMessages;
using Werewolves.Core.GameLogic.Services;
using Werewolves.Core.StateModels.Core;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Models.Instructions;
using Werewolves.Core.StateModels.Resources;

namespace Werewolves.Client.Services;

internal sealed record SessionSaveFailure(bool Acknowledged);

public sealed class GameClientManager
{
	private readonly GameService _gameService;
	private readonly IInstructionAudioPlayback _audioPlayback;
	private readonly IGameSessionSaveStore _saveStore;
	private readonly IRecentSetupStore _recentSetupStore;
	private readonly TimeProvider _timeProvider;
	private readonly LobbySetupState? _lobbySetupState;
	private readonly LobbyEvaluationCoordinator? _lobbyEvaluation;
	private LobbySetupAggregate? _stagedLobby;
	private StagedLobbyRecoveryPayload? _activeSessionLobbyPayload;
	private DateTimeOffset? _debateStartedAt;

	public GameClientManager()
		: this(new GameService())
	{
	}

	public GameClientManager(
		GameService gameService,
		IInstructionAudioPlayback? audioPlayback = null,
		IGameSessionSaveStore? saveStore = null,
		TimeProvider? timeProvider = null,
		LobbySetupState? lobbySetupState = null,
		IRecentSetupStore? recentSetupStore = null,
		LobbyEvaluationCoordinator? lobbyEvaluation = null)
	{
		_gameService = gameService;
		_audioPlayback = audioPlayback ?? DisabledInstructionAudioPlayback.Instance;
		_saveStore = saveStore ?? DisabledGameSessionSaveStore.Instance;
		_recentSetupStore = recentSetupStore ?? DisabledRecentSetupStore.Instance;
		_timeProvider = timeProvider ?? TimeProvider.System;
		_lobbySetupState = lobbySetupState;
		_lobbyEvaluation = lobbyEvaluation;
		TryResumeSavedGame();
	}

	public event EventHandler? StateChanged;

	public Guid? ActiveGameId { get; private set; }
	public IGameSession? CurrentSession { get; private set; }
	public ModeratorInstruction? CurrentInstruction { get; private set; }
	public bool HasActiveSession => ActiveGameId.HasValue && CurrentSession is not null;
	internal bool RecoveryReadFailed { get; private set; }
	internal SessionSaveFailure? SaveFailure { get; private set; }
	internal bool SavePaused => SaveFailure is { Acknowledged: false };
	public GamePhase? CurrentPhase => CurrentSession?.GetCurrentPhase();
	public int? TurnNumber => CurrentSession?.TurnNumber;
	public IReadOnlyList<DashboardRosterEntry> CurrentRoster => DashboardRoster.FromSession(CurrentSession);
	internal Guid? PendingStutteringJudgePlayerId => ActiveGameId is { } gameId
		? _gameService.GetPendingStutteringJudgePlayerId(gameId)
		: null;
	public bool IsAudioMuted => _audioPlayback.IsMuted;
	internal bool HasAudioControls => _audioPlayback.IsSupported;
	internal double MusicVolume => _audioPlayback.MusicVolume;
	internal double EffectsVolume => _audioPlayback.EffectsVolume;
	internal IReadOnlyList<SoundEffectsEnum> AvailableEffects =>
		CurrentInstruction is { SoundEffects.Count: > 0 } instruction &&
		_audioPlayback.CurrentInstructionId == instruction.InstructionId
			? _audioPlayback.AvailableEffects
			: [];
	public Task PendingAudioReconciliation { get; private set; } = Task.CompletedTask;

	public TimeSpan? DebateElapsed =>
		_debateStartedAt is { } start ? _timeProvider.GetUtcNow() - start : null;
	public RoleLockIn? StagedRoleLockIn => _stagedLobby?.AcceptedRoleLockIn;
	public IReadOnlyList<string> CoveredTopicIds =>
		_activeSessionLobbyPayload?.CoveredTopicIds ?? _lobbySetupState?.CoveredTopicIds ??
		_stagedLobby?.CoveredTopicIds ?? [];

	public bool TryReplaceStagedRoleLockIn(
		LobbySetupState lobby,
		long expectedCurrentVersion,
		MainRoleType offer1,
		MainRoleType offer2)
	{
		ArgumentNullException.ThrowIfNull(lobby);
		if (expectedCurrentVersion == long.MaxValue)
		{
			return false;
		}

		RoleLockIn replacement;
		try
		{
			replacement = RoleLockIn.CreateFromPrintedRoles(
				expectedCurrentVersion + 1,
				lobby.PlayerNames.Count,
				lobby.GetSelectedRoles(),
				offer1,
				offer2);
		}
		catch (ArgumentException)
		{
			return false;
		}

		return TryReplaceStagedRoleLockIn(
			lobby,
			expectedCurrentVersion,
			replacement);
	}

	public bool TryReplaceStagedRoleLockIn(
		LobbySetupState lobby,
		long expectedCurrentVersion,
		RoleLockIn replacement)
	{
		ArgumentNullException.ThrowIfNull(lobby);
		ArgumentNullException.ThrowIfNull(replacement);
		return TryAcceptLobbyChange(
			lobby,
			new LobbyChange.ReplaceRoleLockIn(
				expectedCurrentVersion,
				replacement));
	}

	private bool TryAcceptLobbyChange(
		LobbySetupState lobby,
		LobbyChange change,
		Action? afterPersistenceAccepted = null)
	{
		if (RecoveryReadFailed || (HasActiveSession && afterPersistenceAccepted is null))
		{
			return false;
		}

		var decision = lobby.Decide(change);
		if (decision is null)
		{
			return false;
		}

		try
		{
			LobbyPersistenceExecutor.Execute(_saveStore, decision.Persistence);
		}
		catch (Exception)
		{
			return false;
		}

		afterPersistenceAccepted?.Invoke();
		lobby.Publish(decision.Commit);
		ReconcilePublishedLobbyDecision(lobby, decision);
		return true;
	}

	private void ReconcilePublishedLobbyDecision(
		LobbySetupState lobby,
		LobbyDecision decision)
	{
		switch (decision.Persistence)
		{
			case LobbyPersistenceInstruction.Keep
				when !decision.PublishesStateChange:
				return;
			case LobbyPersistenceInstruction.Keep:
				break;
			case LobbyPersistenceInstruction.Clear:
				_stagedLobby = null;
				break;
			case LobbyPersistenceInstruction.Replace replace:
				_stagedLobby = replace.Aggregate;
				break;
		}

		try
		{
			lobby.NotifySimulationScenarioChanged();
		}
		catch (Exception)
		{
		}

		try
		{
			OnStateChanged();
		}
		catch (Exception)
		{
		}
	}

	public bool TryReplaceStagedActorSetupCards(
		LobbySetupState lobby,
		long expectedCurrentVersion,
		IReadOnlyList<MainRoleType> printedRoles)
	{
		ArgumentNullException.ThrowIfNull(lobby);
		ArgumentNullException.ThrowIfNull(printedRoles);
		if (expectedCurrentVersion == long.MaxValue)
		{
			return false;
		}

		ActorSetupCards replacement;
		try
		{
			replacement = ActorSetupCards.CreateFromPrintedRoles(
				expectedCurrentVersion + 1,
				printedRoles);
		}
		catch (ArgumentException)
		{
			return false;
		}

		return TryReplaceStagedActorSetupCards(
			lobby,
			expectedCurrentVersion,
			replacement);
	}

	internal bool TryReplaceStagedActorSetupCards(
		LobbySetupState lobby,
		long expectedCurrentVersion,
		ActorSetupCards replacement)
	{
		ArgumentNullException.ThrowIfNull(lobby);
		ArgumentNullException.ThrowIfNull(replacement);
		return TryAcceptLobbyChange(
			lobby,
			new LobbyChange.ReplaceActorSetupCards(
				expectedCurrentVersion,
				replacement));
	}

	public bool TryReplaceStagedPublicGroupPartition(
		LobbySetupState lobby,
		PublicGroupPartition replacement)
	{
		ArgumentNullException.ThrowIfNull(lobby);
		ArgumentNullException.ThrowIfNull(replacement);
		return TryAcceptLobbyChange(
			lobby,
			new LobbyChange.ReplacePublicGroupPartition(replacement));
	}

	public bool TryMoveStagedPlayerDown(LobbySetupState lobby, int index) =>
		TryMoveStagedPlayer(lobby, index, index + 1);

	public bool TryMoveStagedPlayerUp(LobbySetupState lobby, int index) =>
		TryMoveStagedPlayer(lobby, index, index - 1);

	public bool TryMoveStagedPlayer(LobbySetupState lobby, int fromIndex, int toIndex)
	{
		ArgumentNullException.ThrowIfNull(lobby);
		return TryAcceptLobbyChange(
			lobby,
			new LobbyChange.MovePlayer(fromIndex, toIndex));
	}

	public bool TryAddStagedPlayer(
		LobbySetupState lobby,
		string playerName,
		out AddPlayerResult result)
	{
		ArgumentNullException.ThrowIfNull(lobby);
		result = lobby.ValidatePlayerName(playerName, out var trimmedName);
		if (result != AddPlayerResult.Success)
		{
			return false;
		}
		if (lobby.PlayerRoster.Count >= GameSessionConfig.MaximumPlayerCount)
		{
			result = AddPlayerResult.PlayerLimitReached;
			return false;
		}

		if (HasActiveSession)
		{
			return false;
		}

		var player = lobby.CreatePlayerRosterEntry(trimmedName);
		return TryAcceptLobbyChange(
			lobby,
			new LobbyChange.AddPlayer(player));
	}

	public bool TryRemoveStagedPlayer(LobbySetupState lobby, int index)
	{
		ArgumentNullException.ThrowIfNull(lobby);
		return TryAcceptLobbyChange(
			lobby,
			new LobbyChange.RemovePlayer(index));
	}

	public bool TryResetStagedPlayerRoster(LobbySetupState lobby)
	{
		ArgumentNullException.ThrowIfNull(lobby);
		return TryAcceptLobbyChange(lobby, new LobbyChange.ResetPlayerRoster());
	}

	public bool TryResetStagedRoleCounts(LobbySetupState lobby)
	{
		ArgumentNullException.ThrowIfNull(lobby);
		return TryAcceptLobbyChange(lobby, new LobbyChange.ResetRoleCounts());
	}

	public bool TryStartFreshTable(LobbySetupState lobby)
	{
		ArgumentNullException.ThrowIfNull(lobby);
		return TryAcceptLobbyChange(lobby, new LobbyChange.StartFreshTable(_stagedLobby));
	}

	public bool TryApplyRecentSetup(
		LobbySetupState lobby,
		RecentSetup setup)
	{
		ArgumentNullException.ThrowIfNull(lobby);
		ArgumentNullException.ThrowIfNull(setup);
		return TryAcceptLobbyChange(
			lobby,
			new LobbyChange.ApplyRecentSetup(setup));
	}

	public bool TryAbandonSessionAndApplyRecentSetup(
		LobbySetupState lobby,
		RecentSetup setup)
	{
		ArgumentNullException.ThrowIfNull(lobby);
		ArgumentNullException.ThrowIfNull(setup);
		if (!HasActiveSession)
		{
			return TryApplyRecentSetup(lobby, setup);
		}

		return TryAcceptLobbyChange(
			lobby,
			new LobbyChange.ApplyRecentSetup(setup, ClearsRecovery: true),
			afterPersistenceAccepted: DiscardCurrentSession);
	}

	public LobbyExitOutcome PrepareBriefing() => PrepareLobby(null);

	private LobbyExitOutcome PrepareLobby(BriefingDraft? briefing)
	{
		if (HasActiveSession)
		{
			return new LobbyExitOutcome.AlreadyActive(ActiveGameId!.Value);
		}
		var lobby = _lobbySetupState ?? throw new InvalidOperationException(
			"Production Lobby Exit requires the composed Lobby setup.");
		if (briefing is not null && !briefing.Matches(lobby, CoveredTopicIds))
		{
			return new LobbyExitOutcome.SetupAcceptanceFailed();
		}
		lobby.HasPlayerConfigIssues(out var playerIssues);
		lobby.HasRoleConfigIssues(out var roleIssues);
		if (playerIssues.Count > 0 || roleIssues.Count > 0)
		{
			return new LobbyExitOutcome.InvalidSetup(
				playerIssues.Concat(roleIssues).Select(issue => issue.Type).Distinct().ToArray());
		}
		if (lobby.RequiresRoleLockIn && lobby.GetRoleCount(MainRoleType.Thief) > 0)
		{
			return new LobbyExitOutcome.ConfigurationRequired(LobbyConfigurationStep.RoleLockIn);
		}
		if (!TryEnsureStagedRoleLockIn(lobby))
		{
			return new LobbyExitOutcome.SetupAcceptanceFailed();
		}
		if (lobby.RequiresActorSetupCards)
		{
			return new LobbyExitOutcome.ConfigurationRequired(LobbyConfigurationStep.ActorSetupCards);
		}
		if (lobby.RequiresPublicGroupPartition)
		{
			return new LobbyExitOutcome.ConfigurationRequired(LobbyConfigurationStep.PublicGroupPartition);
		}
		return new LobbyExitOutcome.BriefingReady();
	}

	public LobbyExitOutcome AttemptLobbyExit(BriefingDraft? briefing = null)
	{
		var preparation = PrepareLobby(briefing);
		if (preparation is not LobbyExitOutcome.BriefingReady)
		{
			return preparation;
		}
		var lobby = _lobbySetupState!;
		var evaluation = _lobbyEvaluation ?? throw new InvalidOperationException(
			"Production Lobby Exit requires the composed Lobby evaluation.");
		if (!evaluation.TryRequestLobbyExit(out var state))
		{
			return new LobbyExitOutcome.EvaluationBlocked(state);
		}
		var config = new GameSessionConfig(
			lobby.PlayerRoster, lobby.AcceptedRoleLockIn!,
			lobby.AcceptedActorSetupCards, lobby.AcceptedPublicGroupPartition);
		var coverage = BriefingDraft.CoverageForStart(lobby, CoveredTopicIds, briefing);
		var instruction = StartGame(config, lobby, coverage);
		return instruction is null
			? new LobbyExitOutcome.ActiveRecoveryWriteFailed()
			: new LobbyExitOutcome.Started(instruction.GameGuid);
	}

	public bool TryEnsureStagedRoleLockIn(LobbySetupState lobby)
	{
		ArgumentNullException.ThrowIfNull(lobby);
		if (RecoveryReadFailed || HasActiveSession)
		{
			return false;
		}
		if (lobby.AcceptedRoleLockIn is not null &&
			!lobby.AcceptedRoleLockInRequiresReplacement)
		{
			return true;
		}

		var selectedRoles = lobby.GetSelectedRoles();
		if (selectedRoles.Contains(MainRoleType.Thief))
		{
			return false;
		}
		var expectedCurrentVersion = lobby.AcceptedRoleLockIn?.Version ?? 0;
		if (expectedCurrentVersion == long.MaxValue)
		{
			return false;
		}

		RoleLockIn replacement;
		try
		{
			replacement = RoleLockIn.CreateFromPrintedRoles(
				expectedCurrentVersion + 1,
				lobby.PlayerRoster.Count,
				selectedRoles);
		}
		catch (ArgumentException)
		{
			return false;
		}

		return TryAcceptLobbyChange(
			lobby,
			new LobbyChange.AcceptImplicitRoleLockIn(
				expectedCurrentVersion,
				replacement));
	}

	internal StartGameConfirmationInstruction StartFixtureGame(GameSessionConfig config)
	{
		if (RecoveryReadFailed)
		{
			throw new InvalidOperationException("Cannot start a fixture game while recovery data is unread.");
		}

		return StartGame(config, lobby: null, coveredTopicIds: [])!;
	}

	private StartGameConfirmationInstruction? StartGame(
		GameSessionConfig config,
		LobbySetupState? lobby,
		IReadOnlyList<string> coveredTopicIds)
	{
		var instruction = _gameService.StartNewGame(config);
		var startedSession = _gameService.GetGameStateView(instruction.GameGuid)
			?? throw new InvalidOperationException("Core did not publish the stable initial Game Session.");
		if (lobby is not null)
		{
			string payload;
			try
			{
				payload = LocalRecoveryPayloadCodec.SerializeActiveGame(
					_gameService.SerializeSession(instruction.GameGuid), coveredTopicIds);
			}
			catch
			{
				_gameService.DiscardSession(instruction.GameGuid);
				throw;
			}
			try
			{
				_saveStore.Save(payload);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				_gameService.DiscardSession(instruction.GameGuid);
				return null;
			}
			catch
			{
				_gameService.DiscardSession(instruction.GameGuid);
				throw;
			}
			lobby.FinalizeRoleLockIn(config.RoleLockIn, coveredTopicIds);
		}

		ActiveGameId = instruction.GameGuid;
		SaveFailure = null;
		CurrentSession = startedSession;
		CurrentInstruction = _gameService.GetCurrentInstruction(instruction.GameGuid)
			?? instruction;
		_activeSessionLobbyPayload = new StagedLobbyRecoveryPayload(
			config.PlayerRoster,
			config.RoleLockIn,
			config.ActorSetupCards,
			config.PublicGroupPartition,
			coveredTopicIds);
		_stagedLobby = null;
		if (lobby is null)
		{
			TrySaveCurrentSession(instruction.GameGuid);
		}
		UpdateDebateTimer();
		QueueAudioReconciliation();
		OnStateChanged();
		if (lobby is not null)
		{
			try
			{
				_recentSetupStore.Capture(
					config.PlayerRoster.Select(player => player.Name).ToArray(),
					config.RoleLockIn.RoleComposition
						.GroupBy(card => card.PrintedRole)
						.ToDictionary(group => group.Key, group => group.Count()),
					coveredTopicIds);
			}
			catch
			{
			}
		}
		return instruction;
	}

	public void ClearSession() => TryClearSession();

	internal bool TryClearSession()
	{
		if (RecoveryReadFailed)
		{
			return false;
		}

		if (_lobbySetupState is { } lobby && _activeSessionLobbyPayload is { } payload)
		{
			return TryAcceptLobbyChange(
				lobby,
				new LobbyChange.RecoverPostGameLobby(
					payload.PlayerRoster,
					payload.RoleLockIn,
					payload.ActorSetupCards,
					payload.PublicGroupPartition,
					payload.CoveredTopicIds),
				afterPersistenceAccepted: DiscardCurrentSession);
		}

		try
		{
			_saveStore.Clear();
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return false;
		}

		DiscardCurrentSession();
		OnStateChanged();
		return true;
	}

	private void DiscardCurrentSession()
	{
		SaveFailure = null;
		if (ActiveGameId is { } gameId)
		{
			_gameService.DiscardSession(gameId);
		}

		ActiveGameId = null;
		CurrentSession = null;
		CurrentInstruction = null;
		_activeSessionLobbyPayload = null;
		QueueAudioReconciliation();
	}

	public ProcessResult ProcessInput(ModeratorResponse response)
	{
		if (ActiveGameId is not { } gameId)
		{
			// Developer-facing guard, not rendered UI copy.
			throw new InvalidOperationException("Cannot process moderator response without an active game session.");
		}

		if (SavePaused)
		{
			return ProcessResult.Failure(CurrentInstruction!);
		}

		var result = _gameService.ProcessInstruction(gameId, response);
		if (result.IsSuccess)
		{
			RefreshCurrentState(result.ModeratorInstruction);
			UpdateDebateTimer();
			if (ShouldClearSaveAfterSuccessfulInput())
			{
				ClearSavedGame();
				if (CurrentSession is null)
				{
					ActiveGameId = null;
				}
			}
			else
			{
				// Each failed automatic attempt supersedes the previous buttons, even within one streak.
				SaveFailure = TrySaveCurrentSession(gameId)
					? null
					: new SessionSaveFailure(SaveFailure?.Acknowledged == true);
			}

			QueueAudioReconciliation();
			OnStateChanged();
		}

		return result;
	}

	internal Task SetVolumesAsync(double musicVolume, double effectsVolume) =>
		_audioPlayback.SetVolumesAsync(musicVolume, effectsVolume);

	internal Task PlayEffectAsync(Guid instructionId, SoundEffectsEnum effect) =>
		!SavePaused && !IsAudioMuted && CurrentInstruction?.InstructionId == instructionId &&
		AvailableEffects.Contains(effect)
			? _audioPlayback.PlayEffectAsync(instructionId, effect)
			: Task.CompletedTask;

	public Task ToggleAudioMuteAsync()
	{
		PendingAudioReconciliation = _audioPlayback.SetMutedAsync(!IsAudioMuted, CurrentInstruction);
		OnStateChanged();
		return PendingAudioReconciliation;
	}

	public Task ReconcileAudioAfterResumeAsync()
	{
		QueueAudioReconciliation();
		return PendingAudioReconciliation;
	}

	private bool ShouldClearSaveAfterSuccessfulInput() =>
		CurrentSession is null;

	private void UpdateDebateTimer()
	{
		if (IsDebateInstruction(CurrentInstruction))
		{
			_debateStartedAt ??= _timeProvider.GetUtcNow();
		}
		else
		{
			_debateStartedAt = null;
		}
	}

	private static bool IsDebateInstruction(ModeratorInstruction? instruction) =>
		instruction is ConfirmationInstruction &&
		instruction.PublicAnnouncement == GameStrings.DebateStartsPrompt;

	internal void ShowSaveWarning(SessionSaveFailure failure)
	{
		if (failure.Acknowledged && ReferenceEquals(SaveFailure, failure))
		{
			SaveFailure = failure with { Acknowledged = false };
			OnStateChanged();
		}
	}

	internal void ContinueWithoutSaving(SessionSaveFailure failure)
	{
		if (SavePaused && ReferenceEquals(SaveFailure, failure))
		{
			SaveFailure = failure with { Acknowledged = true };
			OnStateChanged();
		}
	}

	internal void RetrySave(SessionSaveFailure failure)
	{
		if (ActiveGameId is not { } gameId || SaveFailure is null || !ReferenceEquals(SaveFailure, failure))
		{
			return;
		}

		if (TrySaveCurrentSession(gameId))
		{
			SaveFailure = null;
			OnStateChanged();
		}
	}

	private bool TrySaveCurrentSession(Guid gameId)
	{
		if (_saveStore is DisabledGameSessionSaveStore)
		{
			return true;
		}

		try
		{
			_saveStore.Save(LocalRecoveryPayloadCodec.SerializeActiveGame(
				_gameService.SerializeSession(gameId), CoveredTopicIds));
			return true;
		}
		catch (Exception)
		{
			return false;
		}
	}

	internal void RetryRecovery()
	{
		if (!RecoveryReadFailed)
		{
			return;
		}

		TryResumeSavedGame();
		OnStateChanged();
	}

	private void TryResumeSavedGame()
	{
		string? serializedPayload;
		try
		{
			serializedPayload = _saveStore.Load();
			RecoveryReadFailed = false;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			RecoveryReadFailed = true;
			return;
		}

		try
		{
			if (string.IsNullOrWhiteSpace(serializedPayload))
			{
				return;
			}

			switch (LocalRecoveryPayloadCodec.Deserialize(serializedPayload))
			{
				case StagedLobbyRecoveryPayload stagedLobby:
					var lobbySetupState = _lobbySetupState ??
						throw new InvalidOperationException(
							"Staged Lobby recovery requires a Lobby setup target.");
					var commit = lobbySetupState.CreateRecoveryCommit(
						stagedLobby.PlayerRoster,
						stagedLobby.RoleLockIn,
						stagedLobby.ActorSetupCards,
						stagedLobby.PublicGroupPartition,
						stagedLobby.CoveredTopicIds);
					lobbySetupState.Publish(commit);
					_stagedLobby = commit.NextAggregate;
					try
					{
						lobbySetupState.NotifySimulationScenarioChanged();
					}
					catch (Exception)
					{
					}
					break;
				case ActiveGameRecoveryPayload activeGame:
					ActiveGameId = _gameService.RehydrateSession(activeGame.SerializedSession);
					RefreshCurrentState();
					var resumedSession = CurrentSession ??
						throw new InvalidOperationException(
							"Core did not publish the rehydrated Game Session.");
					_activeSessionLobbyPayload = new StagedLobbyRecoveryPayload(
						resumedSession.GetPlayers()
							.Select(player => new GameSessionPlayerConfig(player.Id, player.Name))
							.ToArray(),
						resumedSession.RoleLockIn,
						resumedSession.GetModeratorActorSetupCards(),
						resumedSession.PublicGroupPartition,
						activeGame.CoveredTopicIds);
					UpdateDebateTimer();
					break;
			}
		}
		catch (Exception)
		{
			ActiveGameId = null;
			CurrentSession = null;
			CurrentInstruction = null;
			ClearSavedGame();
		}
	}

	private void ClearSavedGame()
	{
		try
		{
			_saveStore.Clear();
		}
		catch (Exception)
		{
		}
	}

	private void RefreshCurrentState(ModeratorInstruction? fallbackInstruction = null)
	{
		if (ActiveGameId is not { } gameId)
		{
			CurrentSession = null;
			CurrentInstruction = null;
			return;
		}

		CurrentSession = _gameService.GetGameStateView(gameId);
		CurrentInstruction = _gameService.GetCurrentInstruction(gameId) ?? fallbackInstruction;
	}

	private void QueueAudioReconciliation()
	{
		var instruction = CurrentInstruction;
		var playback = _audioPlayback.ReconcileAsync(instruction);
		PendingAudioReconciliation = !playback.IsCompleted && instruction is { SoundEffects.Count: > 0 }
			? NotifyWhenEffectsReadyAsync(instruction, playback)
			: playback;
	}

	private async Task NotifyWhenEffectsReadyAsync(ModeratorInstruction instruction, Task playback)
	{
		await playback;
		if (CurrentInstruction?.InstructionId == instruction.InstructionId)
		{
			OnStateChanged();
		}
	}

	private void OnStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);
}
