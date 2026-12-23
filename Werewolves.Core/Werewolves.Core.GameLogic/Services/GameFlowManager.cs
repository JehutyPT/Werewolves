using Werewolves.Core.GameLogic.Interfaces;
using Werewolves.Core.GameLogic.Models.GameHookListeners;
using Werewolves.Core.GameLogic.Models.EliminationCascades;
using Werewolves.Core.GameLogic.Models.InternalMessages;
using Werewolves.Core.GameLogic.Models.StateMachine;
using Werewolves.Core.GameLogic.Queries;
using Werewolves.Core.GameLogic.Roles;
using Werewolves.Core.GameLogic.Roles.MainRoles;
using Werewolves.Core.StateModels.Core;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Extensions;
using Werewolves.Core.StateModels.Log;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Models.Instructions;
using Werewolves.Core.StateModels.Models.Simulation;
using Werewolves.Core.StateModels.Resources;
using Werewolves.Core.StateModels.Serialization;
using static Werewolves.Core.GameLogic.Models.InternalMessages.MainPhaseHandlerResult;
using static Werewolves.Core.GameLogic.Models.InternalMessages.SubPhaseHandlerResult;
using static Werewolves.Core.GameLogic.Models.StateMachine.HookSubPhaseStage;
using static Werewolves.Core.GameLogic.Models.StateMachine.EliminationCascadeStage;
using static Werewolves.Core.GameLogic.Models.StateMachine.LogicSubPhaseStage;
using static Werewolves.Core.GameLogic.Models.StateMachine.NavigationSubPhaseStage;
using static Werewolves.Core.StateModels.Enums.GameHook;
using static Werewolves.Core.StateModels.Enums.MainRoleType;
using static Werewolves.Core.StateModels.Enums.StatusEffectTypes;
using static Werewolves.Core.StateModels.Models.ListenerIdentifier;

namespace Werewolves.Core.GameLogic.Services;

/// <summary>
/// Holds the state machine configuration and provides access to phase definitions.
/// </summary>
internal static class GameFlowManager
{
	// Owner capability for reducer-backed execution mutations.
	private class GameFlowManagerKey : IGameFlowManagerKey;

	private static readonly GameFlowManagerKey Key = new();

    #region Static Flow Definitions
    internal static readonly Dictionary<GameHook, List<ListenerIdentifier>> HookListeners = new()
    {
        // Define hook-to-listener mappings here.
        // ORDER MATTERS!!!!
        [NightMainActionLoop] = 
		[
			Listener(Thief),                //first night only
			Listener(PrejudicedManipulator), //first night only
			Listener(Actor),
            Listener(LittleGirl),           //first night only
            Listener(Cupid),                //first night only
            Listener(Lovers),              //first night only
            Listener(StutteringJudge),      //first night only
            Listener(Elder),                //first night only, required to enable disregarding wolf infection
            Listener(TwoSisters),
            Listener(ThreeBrothers),
            Listener(WildChild),            //first night only
            Listener(WolfHound),            //first night only
            Listener(BearTamer),            //first night only
            Listener(Defender),
            Listener(SimpleWerewolf),
            Listener(Fox),
            Listener(AccursedWolfFather),
            Listener(WhiteWerewolf),
            Listener(BigBadWolf),
			Listener(Seer),
            Listener(Witch),
            Listener(Gypsy),
            Listener(Piper),
            Listener(Charmed),
            Listener(KnightWithRustySword)  //should not wake the player, just check if the knight was killed the previous day by werewolves
                                            //and applies the effect if so
		],

        [DawnMainActionLoop] =
        [
            Listener(KnightWithRustySword),
            Listener(BearTamer),
            Listener(Gypsy),
            Listener(TownCrier),
        ],

        [OnVoteConcluded] =
        [
            Listener(Scapegoat),            // in case of a tie, scapegoat ability triggers
			Listener(Elder),                // after a complete village-Vote Elimination Cascade
        ],

        [OnVoteConducted] =
        [
            Listener(StutteringJudge),      // signal is observed before the Vote result
        ],
	};

	// Elimination reaction boundaries and dispatch order are correctness
	// properties and stay centralized here, beside the hook ordering table.
	internal static readonly IReadOnlyList<
		EliminationCascadeReactionRegistration>
	EliminationCascadeReactionRegistrations =
	[
		new(
			EliminationCascadeReactionIds.DevotedServantVoteWindow,
			EliminationCascadeReactionBoundary.PreReveal,
			Listener(DevotedServant)),
		new(
			EliminationCascadeReactionIds.RustySwordDiseaseAnnouncement,
			EliminationCascadeReactionBoundary.PreReveal,
			Listener(KnightWithRustySword)),
		new(
			EliminationCascadeReactionIds.WildChildModelEliminated,
			EliminationCascadeReactionBoundary.Forced,
			Listener(WildChild)),
		new(
			EliminationCascadeReactionIds.LoversHeartbreak,
			EliminationCascadeReactionBoundary.Forced,
			Listener(Cupid)),
		new(
			EliminationCascadeReactionIds.HunterFinalShot,
			EliminationCascadeReactionBoundary.Interactive,
			Listener(Hunter))
	];

    /// <summary>
    /// Factory functions for creating listener instances. Each game session gets its own fresh instances.
    /// This ensures listener state machines are isolated between games (fixing test isolation bugs).
    /// </summary>
    internal static IReadOnlyDictionary<ListenerIdentifier, Func<IGameHookListener>> ListenerFactories =>
        SupportedRoleCatalog.ListenerFactories;

    internal static readonly Dictionary<GamePhase, IPhaseDefinition> PhaseDefinitions = new()
    {
        [GamePhase.Night] = CreateNightPhase(),
        [GamePhase.Dawn] = CreateDawnPhase(),
        [GamePhase.Day] = CreateDayPhase()
    };

    private static IPhaseDefinition CreateNightPhase()
        => new PhaseManager<NightSubPhases>(
            ownedPhase: GamePhase.Night,
            entrySubPhase: NightSubPhases.Start,
            subPhaseList:
            [
                new(
                    subPhase: NightSubPhases.Start,
                    subPhaseStages:
                    [
                        LogicStage(
                            NightSubPhaseStage.RequestVillagerVillagerPublicFromDealObservation,
                            RoleKnowledgeHandlers.RequestVillagerVillagerPublicFromDealObservation),
                        LogicStage(
                            NightSubPhaseStage.RecordVillagerVillagerPublicFromDealObservation,
                            RoleKnowledgeHandlers.RecordVillagerVillagerPublicFromDealObservation),
                        LogicStage(NightSubPhaseStage.NightStart, NightPhaseHandlers.StartNight),
                        HookStage(NightMainActionLoop),
                        NavigationEndStage(NightSubPhaseStage.NightEnd, FinishNightAndGoToDawn)
                    ],
                    possibleNextMainPhaseTransitions:
                    [
                        new(GamePhase.Dawn)
                    ])
            ]);

    private static IPhaseDefinition CreateDawnPhase()
        => new PhaseManager<DawnSubPhases>(
            ownedPhase: GamePhase.Dawn,
            entrySubPhase: DawnSubPhases.CalculateVictims,
            subPhaseList:
            [
                new(
                    subPhase: DawnSubPhases.CalculateVictims,
                    subPhaseStages:
                    [
						LogicStage(
							DawnSubPhaseStage.RequestElderRoleIdentification,
							DawnPhaseHandlers.RequestElderRoleIdentification),
						LogicStage(
							DawnSubPhaseStage.RecordElderRoleIdentification,
							DawnPhaseHandlers.RecordElderRoleIdentification),
                        NavigationEndStage(DawnSubPhaseStage.CheckForVictims, CalculateVictimsAndChooseDawnPath)
                    ],
                    possibleNextSubPhases:
                    [
                        DawnSubPhases.AnnounceVictims,
                        DawnSubPhases.Finalize
                    ]),
                new(
                    subPhase: DawnSubPhases.AnnounceVictims,
                    subPhaseStages:
                    [
                        CascadeStage(
                            DawnSubPhaseStage.ResolveEliminationCascade,
                            CreateDawnEliminationCascadeSeed,
                            ModeratorInstructionSemantic.AssignDawnVictimRoles,
                            CreateDawnEliminationAnnouncement),
                        NavigationEndStageSilent(DawnSubPhases.Finalize)
                    ],
                    possibleNextSubPhases:
                    [
                        DawnSubPhases.Finalize
                    ]),
                new(
                    subPhase: DawnSubPhases.Finalize,
                    subPhaseStages:
                    [
                        LogicStage(
                            DawnSubPhaseStage.EnsureVictoryFactsReady,
                            EnsureVictoryFactsReady),
                        HookStage(DawnMainActionLoop),
                        NavigationEndStageSilent(GamePhase.Day)
                    ],
                    possibleNextMainPhaseTransitions:
                    [
                        new(GamePhase.Day)
                    ])
            ]);

    private static IPhaseDefinition CreateDayPhase()
        => new PhaseManager<DaySubPhases>(
            ownedPhase: GamePhase.Day,
            entrySubPhase: DaySubPhases.Debate,
            subPhaseList:
            [
                new(
                    subPhase: DaySubPhases.Debate,
                    subPhaseStages:
                    [
                        NavigationEndStage(DaySubPhaseStage.Debate, StartDebateAndGoToVoteType)
                    ],
                    possibleNextSubPhases:
                    [
                        DaySubPhases.DetermineVoteType
                    ]),
                new(
                    subPhase: DaySubPhases.DetermineVoteType,
                    subPhaseStages:
                    [
                        NavigationEndStage(DaySubPhases.DetermineVoteType, GoToNormalVoting)
                    ],
                    possibleNextSubPhases:
                    [
                        DaySubPhases.NormalVoting,
                        DaySubPhases.Finalize
                    ]),
                new(
                    subPhase: DaySubPhases.NormalVoting,
                    subPhaseStages:
                    [
                        HookStage(OnVoteConducted),
                        LogicStage(
	                        DaySubPhaseStage.RequestVote,
	                        DayPhaseHandlers.RequestNormalVoteOutcome),
                        NavigationEndStage(DaySubPhaseStage.HandleVoteResponse, RecordNormalVoteAndChooseDayPath)
                            .RequiresInputType(ExpectedInputType.PlayerSelection)
                    ],
                    possibleNextSubPhases:
                    [
                        DaySubPhases.HandleNonTieVote,
                        DaySubPhases.ProcessVoteOutcome
                    ]),
                new(
                    subPhase: DaySubPhases.HandleNonTieVote,
                    subPhaseStages:
                    [
                        CascadeStage(
                            DaySubPhaseStage.ResolveEliminationCascade,
                            CreateCurrentVoteEliminationCascadeSeed,
                            ModeratorInstructionSemantic.AssignDayVoteTargetRole,
                            interceptBeforeCommit: InterceptVoteElimination,
                            createPostCommitInstruction:
                                CreateVoteEliminationAnnouncement),
                        NavigationEndStageSilent(DaySubPhases.ProcessVoteOutcome)
                    ],
                    possibleNextSubPhases:
                    [
                        DaySubPhases.ProcessVoteOutcome
                    ]),
                new(
                    subPhase: DaySubPhases.ProcessVoteOutcome,
                    subPhaseStages:
                    [
                        HookStage(OnVoteConcluded),
                        NavigationEndStage(DaySubPhaseStage.VoteOutcomeNavigation, ChoosePathAfterVoteConcluded)
                    ],
                    possibleNextSubPhases:
                    [
                        DaySubPhases.DetermineVoteType,
                        DaySubPhases.Finalize
                    ]),
	                new(
	                    subPhase: DaySubPhases.Finalize,
	                    subPhaseStages:
	                    [
	                        LogicStage(
	                            DaySubPhaseStage.EnsureVictoryFactsReady,
	                            EnsureVictoryFactsReady),
	                        LogicStage(
	                            DaySubPhaseStage
	                                .ExpireVoterEligibilityRestriction,
	                            DayPhaseHandlers
	                                .ExpireVoterEligibilityRestriction),
	                        NavigationEndStageSilent(GamePhase.Night)
                    ],
                    possibleNextMainPhaseTransitions:
                    [
                        new(GamePhase.Night)
                    ])
            ]);

    private static MainPhaseHandlerResult FinishNightAndGoToDawn(GameSession session, ModeratorResponse input)
        => TransitionPhase(NightPhaseHandlers.FinishNightActions(session, input), GamePhase.Dawn);

    private static MajorNavigationPhaseHandlerResult CalculateVictimsAndChooseDawnPath(GameSession session, ModeratorResponse input)
    {
        DawnPhaseHandlers.CalculateVictims(session, input);

        return DawnPhaseHandlers.HasVictimsToAnnounce(session)
            ? TransitionSubPhaseSilent(DawnSubPhases.AnnounceVictims)
            : TransitionSubPhaseSilent(DawnSubPhases.Finalize);
    }

    private static EliminationCascadeSeed CreateDawnEliminationCascadeSeed(
        GameSession session)
    {
        var determinedVictims =
            GameSessionQueries.GetPendingDawnEliminations(session);
        if (determinedVictims.Count == 0)
        {
            throw new InvalidOperationException(
                "Dawn entered an Elimination Cascade without a determined victim.");
        }

        return new EliminationCascadeSeed(
            $"Dawn:{session.TurnNumber}",
            determinedVictims[0].LogIndex,
            determinedVictims
                .Select(victim => new EliminationRequest(
                    victim.Player.Id,
                    victim.Reason))
                .ToArray());
    }

    private static string? CreateDawnEliminationAnnouncement(
        GameSession session,
        IReadOnlyCollection<EliminationRequest> eliminations)
    {
        if (eliminations.Any(elimination =>
                elimination.Reason == EliminationReason.RustySword))
        {
            return null;
        }

        var victimNames = string.Join(
            Environment.NewLine,
            eliminations.Select(elimination =>
                session.GetPlayer(elimination.PlayerId).Name));
        return GameStrings.MultipleVictimEliminatedAnnounce.Format(victimNames);
    }

    private static EliminationCascadeSeed
        CreateCurrentVoteEliminationCascadeSeed(GameSession session)
    {
        var currentVote =
            GameSessionQueries.GetCurrentDayVoteOutcome(session);
        if (currentVote is not
            {
                PlayerId: var targetId
            } ||
            targetId == Guid.Empty)
        {
            throw new InvalidOperationException(
                "A non-tied Vote Elimination Cascade requires the latest Vote target.");
        }

        return new EliminationCascadeSeed(
            $"Day:{session.TurnNumber}:Vote:{currentVote.Value.VoteOrdinal}",
            currentVote.Value.LogIndex,
            [
                new EliminationRequest(
                    targetId,
                    EliminationReason.DayVote)
            ]);
    }

    private static EliminationBatchCommitDecision InterceptVoteElimination(
        GameSession session,
        IReadOnlyCollection<EliminationRequest> eliminations)
    {
        if (eliminations.Count != 1 ||
            eliminations.First() is not
            {
                Reason: EliminationReason.DayVote
            } voteElimination)
        {
            return EliminationBatchCommitDecision.Proceed(eliminations);
        }

		var target = session.GetPlayer(voteElimination.PlayerId);
		if (!TryResolveVoteEliminationInterceptor(
				session,
				target,
				out var interceptor) ||
		    !interceptor.TryInterceptVoteElimination(
		        session,
                target,
                out var consequence))
        {
            return EliminationBatchCommitDecision.Proceed(eliminations);
        }

        return new EliminationBatchCommitDecision(
            Eliminations: [],
			consequence);
	}

	private static bool TryResolveVoteEliminationInterceptor(
		GameSession session,
		IPlayer target,
		out IVoteEliminationInterceptor interceptor)
	{
		if (target.State.CurrentRole is { } currentRole &&
			session.TryGetExistingListener(
				Listener(currentRole),
				out IVoteEliminationInterceptor? currentInterceptor))
		{
			interceptor = currentInterceptor;
			return true;
		}

		var activation =
			session.GetModeratorActiveActorBorrowedRolePowerActivation();
		if (target.State.CurrentRole == MainRoleType.Actor &&
			activation is
			{
				ActingPlayerId: var actingPlayerId,
				SourceRole: MainRoleType.VillageIdiot
			} &&
			actingPlayerId == target.Id &&
			session.TryGetExistingListener(
				Listener(MainRoleType.VillageIdiot),
				out IVoteEliminationInterceptor? borrowedInterceptor))
		{
			interceptor = borrowedInterceptor;
			return true;
		}

		interceptor = null!;
		return false;
	}

    private static ModeratorInstruction? CreateVoteEliminationAnnouncement(
        GameSession session,
        IReadOnlyCollection<EliminationRequest> eliminations)
    {
        var voteElimination = eliminations.SingleOrDefault(
            elimination => elimination.Reason == EliminationReason.DayVote);
        if (voteElimination == default)
        {
            return null;
        }

        return new ConfirmationInstruction(
            ModeratorInstructionSemantic.AnnounceDayElimination,
            publicAnnouncement:
                GameStrings.DayVoteEliminationAnnouncement.Format(
                    session.GetPlayer(voteElimination.PlayerId).Name));
    }

    private static SubPhaseHandlerResult StartDebateAndGoToVoteType(GameSession session, ModeratorResponse input)
        => TransitionSubPhase(DayPhaseHandlers.StartDebate(session, input), DaySubPhases.DetermineVoteType);

    private static SubPhaseHandlerResult GoToNormalVoting(GameSession session, ModeratorResponse input)
        => TransitionSubPhaseSilent(
	        DayPhaseHandlers.CanConductVote(session)
		        ? DaySubPhases.NormalVoting
		        : DaySubPhases.Finalize);

    private static MajorNavigationPhaseHandlerResult RecordNormalVoteAndChooseDayPath(GameSession session, ModeratorResponse input)
    {
        var selectedPlayerId = DayPhaseHandlers.RecordNormalVoteOutcome(session, input);

        if (selectedPlayerId == null)
        {
            return TransitionSubPhaseSilent(DaySubPhases.ProcessVoteOutcome);
        }

        return TransitionSubPhaseSilent(DaySubPhases.HandleNonTieVote);
    }

    private static SubPhaseHandlerResult ChoosePathAfterVoteConcluded(GameSession session, ModeratorResponse input)
        => TransitionSubPhaseSilent(ChoosePostVoteOutcomeSubPhase(
            DayVoteRules.ShouldConductConsecutiveVote(session)));

    internal static DaySubPhases ChoosePostVoteOutcomeSubPhase(
        bool shouldVoteRepeat)
        => shouldVoteRepeat
            ? DaySubPhases.DetermineVoteType
            : DaySubPhases.Finalize;
	#endregion

	#region Static Factory Methods

    /// <summary>
    /// Gets the initial instruction to bootstrap a new game session.
    /// This is a pure function that generates the startup instruction without creating any game state.
    /// </summary>
    /// <param name="rolesInPlay">The roles that will be used in this game.</param>
    /// <param name="gameId">The unique identifier for the game session.</param>
    /// <returns>The initial instruction prompting the moderator to confirm game start</returns>
    public static StartGameConfirmationInstruction GetInitialInstruction(List<MainRoleType> rolesInPlay, Guid gameId)
    {
        // Validate inputs
        ArgumentNullException.ThrowIfNull(rolesInPlay);
        if (!rolesInPlay.Any())
        {
            throw new ArgumentException("Role list cannot be empty", nameof(rolesInPlay));
        }

        return new StartGameConfirmationInstruction(gameId);
    }

    #endregion

	#region State Machine

	internal static ProcessResult HandleInput(
        GameSession session,
        ModeratorResponse input,
        IRoleAdmissionSource admissions)
    {
        var startingExecution = session.Execution;
        var startingPhase = startingExecution.CurrentPhase;
		var startingInstruction = startingExecution.PendingInstruction
			?? throw new InvalidOperationException(
				"HandleInput requires one Pending Instruction.");
        var startingListener = startingExecution.CurrentListener;
        var startingLogCount = session.GameHistoryLog.Count();
        ModeratorInstruction? nextInstructionToSend = null;

        while (nextInstructionToSend == null)
        {
            switch (RouteInputToPhaseHandler(session, input))
            {
                case PhaseExecutionResult.InstructionReady ready:
                    nextInstructionToSend = ready.Instruction;
                    break;
                case PhaseExecutionResult.PhaseExited exited:
                    nextInstructionToSend = TryGetVictoryInstructions(
                        session, exited.PreviousPhase, exited.CurrentPhase, out var victoryInstruction)
                        ? victoryInstruction
                        : exited.TransitionInstruction;
                    break;
                default:
                    throw new InvalidOperationException("The phase interpreter returned an unsupported outcome.");
            }
		}

        if (nextInstructionToSend == null)
        {
            throw new InvalidOperationException("HandleInput: null nextInstructionToSend");
        }

		var postRoutingExecution = session.Execution;
		var endingPhase = postRoutingExecution.CurrentPhase;
		var advanceRecoveryBoundary = ShouldAdvanceRecoveryBoundary(
			session,
			startingPhase,
			endingPhase,
			startingInstruction,
			nextInstructionToSend,
			startingLogCount);
		AcceptedObservationRecoveryCursor? acceptedObservationRecoveryCursor = null;
		DomainRecoveryCursor? domainRecoveryCursor = null;
		if (advanceRecoveryBoundary)
		{
			domainRecoveryCursor = CreateDomainRecoveryCursor(
				session,
				startingInstruction,
				input,
				nextInstructionToSend,
				startingLogCount,
				admissions);
			acceptedObservationRecoveryCursor = domainRecoveryCursor == null
				? CreateAcceptedObservationRecoveryCursor(
					session,
					startingInstruction,
					startingListener,
					nextInstructionToSend,
					admissions)
				: null;
		}

		var executionCommit = advanceRecoveryBoundary
			? ExecutionCommit.AdvanceRecoveryBoundary(
				postRoutingExecution,
				startingInstruction,
				input,
				nextInstructionToSend,
				acceptedObservationRecoveryCursor,
				domainRecoveryCursor)
			: ExecutionCommit.RetainRecoveryBoundary(
				postRoutingExecution,
				startingInstruction,
				input,
				nextInstructionToSend);
		session.CommitExecution(Key, executionCommit);

		return ProcessResult.Success(nextInstructionToSend);
    }

    private static bool ShouldAdvanceRecoveryBoundary(
        GameSession session,
        GamePhase oldPhase,
        GamePhase newPhase,
        ModeratorInstruction? startingInstruction,
        ModeratorInstruction nextInstructionToSend,
        int startingLogCount)
    {
        if (oldPhase != newPhase)
        {
            return true;
        }

		var execution = session.Execution;
		if (startingInstruction != null &&
		    execution.DomainRecoveryCursor?.NextInstructionId ==
		    startingInstruction.InstructionId)
		{
			return true;
		}

	        if (IsAcceptedObservation(startingInstruction))
	        {
	            return true;
	        }

	        if (nextInstructionToSend.Semantic is
	            ModeratorInstructionSemantic.ObserveStutteringJudgeSignal or
	            ModeratorInstructionSemantic.ChooseThiefOffer or
	            ModeratorInstructionSemantic.ChooseActorSetupCard)
	        {
		        return true;
	        }

        if (startingInstruction?.Semantic is
            ModeratorInstructionSemantic.RevealFoxResult or
            ModeratorInstructionSemantic.RevealSeerResult)
        {
            return true;
        }

			if (IsEliminationCascadeReactionInput(nextInstructionToSend))
			{
				return true;
			}

        if (HasNewOneUseRolePowerCommit(session, startingLogCount))
        {
            return true;
        }

        if (HasNewTargetPrivateRolePowerCommit(session, startingLogCount))
        {
            return true;
        }

		if (HasNewActorBorrowedRolePowerCommit(session, startingLogCount))
		{
			return true;
		}

        if (HasNewRecurringRolePowerCommit(session, startingLogCount))
        {
            return true;
        }

		if (HasNewActorRuntimeCommit(session, startingLogCount))
		{
			return true;
		}

		if (HasNewThiefOfferCommit(session, startingLogCount))
		{
			return true;
		}

		if (HasNewEliminationCascadeReactionCompletion(
			session,
			startingLogCount))
		{
			return true;
		}

		if (HasNewEliminationCascadeBatchResolution(
			session,
			startingLogCount))
		{
			return true;
		}

		if (HasNewEliminationCascadeCompletion(
			session,
			startingLogCount))
		{
			return true;
		}

		if (HasNewVillagerRolePowerSuppressionAnnouncementAcknowledgment(
			session,
			startingLogCount))
		{
			return true;
		}

        return newPhase == GamePhase.Night &&
               !session.GameHistoryLog.Any() &&
               nextInstructionToSend is ConfirmationInstruction
               {
                   PublicAnnouncement: var announcement
               } &&
               announcement == GameStrings.NightStartsPrompt;
    }

    private static bool HasNewOneUseRolePowerCommit(
        GameSession session,
        int startingLogCount) =>
        session.GameHistoryLog
            .Skip(startingLogCount)
            .OfType<OneUseRolePowerCommittedLogEntry>()
            .Any();

    private static bool HasNewRecurringRolePowerCommit(
        GameSession session,
        int startingLogCount)
    {
        var hasRecurringRolePowerCommit = session.GameHistoryLog
            .Skip(startingLogCount)
            .OfType<RecurringRolePowerCommittedLogEntry>()
            .Any();
        return hasRecurringRolePowerCommit ||
               GameSessionQueries.GetCommittedLoversPairsSince(
                       session,
                       startingLogCount)
                   .Count > 0;
    }

    private static bool HasNewTargetPrivateRolePowerCommit(
        GameSession session,
        int startingLogCount) =>
        session.GameHistoryLog
            .Skip(startingLogCount)
			.OfType<TargetPrivateRolePowerCommittedLogEntry>()
			.Any();

	private static bool HasNewActorBorrowedRolePowerCommit(
		GameSession session,
		int startingLogCount) =>
		session.GameHistoryLog
			.Skip(startingLogCount)
			.OfType<ActorBorrowedRolePowerCommittedLogEntry>()
			.Any();

	private static bool HasNewActorRuntimeCommit(
		GameSession session,
		int startingLogCount) =>
		session.GameHistoryLog
			.Skip(startingLogCount)
			.Any(entry =>
				entry is ActorSetupCardSpendCommittedLogEntry or
					ActorBorrowedRolePowerActivationExpiredLogEntry);

	private static bool HasNewThiefOfferCommit(
		GameSession session,
		int startingLogCount) =>
		session.GameHistoryLog
			.Skip(startingLogCount)
			.Any(entry =>
				entry is ThiefOfferDeclinedLogEntry ||
				entry is PermanentRoleSwapCommittedLogEntry
				{
					ExpectedCurrentRole: MainRoleType.Thief
				});

	private static bool HasNewEliminationCascadeReactionCompletion(
		GameSession session,
		int startingLogCount) =>
		session.GameHistoryLog
			.Skip(startingLogCount)
			.OfType<EliminationCascadeReactionCompletedLogEntry>()
			.Any();

	private static bool HasNewEliminationCascadeBatchResolution(
		GameSession session,
		int startingLogCount) =>
		session.GameHistoryLog
			.Skip(startingLogCount)
			.OfType<EliminationCascadeBatchResolvedLogEntry>()
			.Any();

	private static bool HasNewEliminationCascadeCompletion(
		GameSession session,
		int startingLogCount) =>
		session.GameHistoryLog
			.Skip(startingLogCount)
			.OfType<EliminationCascadeCompletedLogEntry>()
			.Any();

	private static bool
		HasNewVillagerRolePowerSuppressionAnnouncementAcknowledgment(
			GameSession session,
			int startingLogCount) =>
			session.GameHistoryLog
				.Skip(startingLogCount)
				.OfType<
					VillagerRolePowerSuppressionAnnouncementAcknowledgedLogEntry>()
				.Any();

	private static bool IsCorrelatedActorBorrowedMarker(
		GameSession session,
		ActorBorrowedRolePowerCommittedLogEntry marker,
		IActorBorrowedRolePowerCommit privateCommit)
	{
		var coordinate = privateCommit.Coordinate;
		return coordinate.PublicMarkerLogIndex >= 0 &&
			coordinate.PublicMarkerLogIndex < session.GameHistoryLog.Count() &&
			session.GameHistoryLog.ElementAt(
				coordinate.PublicMarkerLogIndex) == marker &&
			marker.Timestamp == coordinate.Timestamp &&
			marker.TurnNumber == coordinate.TurnNumber &&
			marker.CurrentPhase == coordinate.CurrentPhase;
	}

	private static bool IsCorrelatedActorBorrowedBearTamerGrowl(
		GameSession session,
		ActorBorrowedRolePowerCommittedLogEntry marker,
		ActorBorrowedBearTamerGrowlCommit commit,
		ModeratorInstruction? startingInstruction,
		ModeratorResponse input,
		ModeratorInstruction nextInstruction,
		int startingLogCount)
	{
		var history = session.GameHistoryLog.ToArray();
		var identity = commit.PowerIdentity;
		var occurrenceLogIndex = commit.PublicMarkerLogIndex + 1;
		return IsCorrelatedActorBorrowedMarker(session, marker, commit) &&
			commit.PublicMarkerLogIndex >= startingLogCount &&
			commit.CurrentPhase == GamePhase.Dawn &&
			commit.TurnNumber == session.TurnNumber &&
			session.GetPlayer(identity.ActingPlayerId).State.CurrentRole ==
				MainRoleType.Actor &&
			identity.SourceRole == MainRoleType.BearTamer &&
			StringComparer.Ordinal.Equals(
				identity.SourcePowerIdentifier,
				"bear-tamer-growl") &&
			identity.PowerInstanceOrigin == RolePowerInstanceOrigin.Borrowed &&
			startingInstruction is not null &&
			BearTamerRole.MatchesGrowlAnnouncement(startingInstruction) &&
			input.InstructionId == startingInstruction.InstructionId &&
			input.Type == ExpectedInputType.Continue &&
			history
				.Skip(startingLogCount)
				.OfType<BearTamerGrowlOccurredLogEntry>()
				.Count() == 1 &&
			occurrenceLogIndex < history.Length &&
			history[occurrenceLogIndex] is BearTamerGrowlOccurredLogEntry
			{
				CurrentPhase: GamePhase.Dawn
			} occurrence &&
			occurrence.TurnNumber == commit.TurnNumber &&
				nextInstruction.Semantic !=
				ModeratorInstructionSemantic.AnnounceBearTamerGrowl;
	}

	private static bool IsCorrelatedActorBorrowedKnightRustySwordSchedule(
		GameSession session,
		ActorBorrowedRolePowerCommittedLogEntry marker,
		ActorBorrowedKnightRustySwordScheduleCommit commit,
		int startingLogCount)
	{
		var history = session.GameHistoryLog.ToArray();
		var identity = commit.PowerIdentity;
		var eliminationIndex = commit.WerewolfAttackEliminationLogIndex;
		if (!IsCorrelatedActorBorrowedMarker(session, marker, commit) ||
			commit.PublicMarkerLogIndex < startingLogCount ||
			commit.CurrentPhase != GamePhase.Dawn ||
			!StringComparer.Ordinal.Equals(
				commit.CascadeScopeId,
				$"Dawn:{commit.TurnNumber}") ||
			identity.SourceRole != MainRoleType.KnightWithRustySword ||
			!StringComparer.Ordinal.Equals(
				identity.SourcePowerIdentifier,
				"knight-rusty-sword-disease") ||
			identity.PowerInstanceOrigin != RolePowerInstanceOrigin.Borrowed ||
			commit.TargetPlayerId == Guid.Empty ||
			eliminationIndex < 0 ||
			eliminationIndex >= commit.PublicMarkerLogIndex ||
			history[eliminationIndex] is not PlayerEliminatedLogEntry
			{
				CurrentPhase: GamePhase.Dawn,
				PlayerId: var eliminatedPlayerId,
				Reason: EliminationReason.WerewolfAttack
			} eliminated ||
			eliminated.TurnNumber != commit.TurnNumber ||
			eliminatedPlayerId != identity.ActingPlayerId)
		{
			return false;
		}

		var expectedElimination = new EliminationCascadeElimination(
			identity.ActingPlayerId,
			EliminationReason.WerewolfAttack);
		var correlatedHistory = history
			.Skip(eliminationIndex + 1)
			.Take(commit.PublicMarkerLogIndex - eliminationIndex - 1)
			.ToArray();
		var batchIndex = Array.FindIndex(
			correlatedHistory,
			entry => entry is EliminationCascadeBatchResolvedLogEntry batch &&
				batch.CurrentPhase == GamePhase.Dawn &&
				batch.TurnNumber == commit.TurnNumber &&
				StringComparer.Ordinal.Equals(
					batch.ScopeId,
					commit.CascadeScopeId) &&
				batch.RequestedEliminations.Contains(expectedElimination) &&
				batch.CommittedEliminations.Contains(expectedElimination));
		var completionIndex = Array.FindIndex(
			correlatedHistory,
			entry => entry is EliminationCascadeCompletedLogEntry
			{
				CurrentPhase: GamePhase.Dawn,
				ScopeId: var completedScopeId
			} completion &&
			completion.TurnNumber == commit.TurnNumber &&
			StringComparer.Ordinal.Equals(
				completedScopeId,
				commit.CascadeScopeId));
		var absoluteCompletionIndex = eliminationIndex + 1 + completionIndex;
		return batchIndex >= 0 &&
			completionIndex > batchIndex &&
			absoluteCompletionIndex >= startingLogCount &&
			!history
				.Skip(startingLogCount)
				.OfType<StatusEffectLogEntry>()
				.Any(entry =>
					entry.EffectType ==
						StatusEffectTypes.RustySwordDisease);
	}

	private static bool IsCorrelatedActorBorrowedWitchPotionUse(
		GameSession session,
		ActorBorrowedRolePowerCommittedLogEntry marker,
		ActorBorrowedWitchPotionUseCommit commit,
		ModeratorInstruction? startingInstruction,
		ModeratorResponse input,
		ModeratorInstruction nextInstruction)
	{
		var actionType = ActorBorrowedWitchPotionUseCommit.GetActionType(
			commit.SpentResourceIdentity);
		var expectedStartingSemantic = actionType switch
		{
			NightActionType.WitchSave =>
				ModeratorInstructionSemantic.SelectWitchHealingTarget,
			NightActionType.WitchKill =>
				ModeratorInstructionSemantic.SelectWitchPoisonTarget,
			_ => ModeratorInstructionSemantic.Unspecified
		};
		var hasExpectedContinuation = actionType switch
		{
			NightActionType.WitchSave => nextInstruction.Semantic is
				ModeratorInstructionSemantic.SelectWitchPoisonTarget or
				ModeratorInstructionSemantic.PutRoleToSleep,
			NightActionType.WitchKill => nextInstruction.Semantic ==
				ModeratorInstructionSemantic.PutRoleToSleep,
			_ => false
		};
		return IsCorrelatedActorBorrowedMarker(session, marker, commit) &&
			session.Execution.CurrentPhase == GamePhase.Night &&
			startingInstruction is SelectPlayersInstruction
			{
				CountConstraint: var countConstraint,
				RoleIdentification: null,
				AffectedPlayerIds: [var affectedPlayerId]
			} selection &&
			selection.Semantic == expectedStartingSemantic &&
			countConstraint == NumberRangeConstraint.SingleOptional &&
			affectedPlayerId == commit.PowerIdentity.ActingPlayerId &&
			selection.SelectablePlayerIds.Contains(commit.TargetPlayerId) &&
			input.InstructionId == startingInstruction.InstructionId &&
			input.SelectedPlayerIds is { Count: 1 } selectedPlayerIds &&
			selectedPlayerIds.Single() == commit.TargetPlayerId &&
			hasExpectedContinuation &&
			nextInstruction.AffectedPlayerIds is [var nextAffectedPlayerId] &&
			nextAffectedPlayerId == commit.PowerIdentity.ActingPlayerId;
	}

	private static bool IsCorrelatedActorBorrowedWitchPotionDecline(
		GameSession session,
		ActorBorrowedRolePowerCommittedLogEntry marker,
		ActorBorrowedWitchPotionDeclineCommit commit,
		ModeratorInstruction? startingInstruction,
		ModeratorResponse input,
		ModeratorInstruction nextInstruction)
	{
		var actionType =
			ActorBorrowedWitchPotionDeclineCommit.GetOfferedActionType(
				commit.OfferedResourceIdentity);
		var expectedStartingSemantic = actionType switch
		{
			NightActionType.WitchSave =>
				ModeratorInstructionSemantic.SelectWitchHealingTarget,
			NightActionType.WitchKill =>
				ModeratorInstructionSemantic.SelectWitchPoisonTarget,
			_ => ModeratorInstructionSemantic.Unspecified
		};
		var hasExpectedContinuation = actionType switch
		{
			NightActionType.WitchSave => nextInstruction.Semantic is
				ModeratorInstructionSemantic.SelectWitchPoisonTarget or
				ModeratorInstructionSemantic.PutRoleToSleep,
			NightActionType.WitchKill => nextInstruction.Semantic ==
				ModeratorInstructionSemantic.PutRoleToSleep,
			_ => false
		};
		return IsCorrelatedActorBorrowedMarker(session, marker, commit) &&
			session.Execution.CurrentPhase == GamePhase.Night &&
			startingInstruction is SelectPlayersInstruction
			{
				CountConstraint: var countConstraint,
				RoleIdentification: null,
				AffectedPlayerIds: [var affectedPlayerId]
			} selection &&
			selection.Semantic == expectedStartingSemantic &&
			selection.SelectablePlayerIds.Count > 0 &&
			countConstraint == NumberRangeConstraint.SingleOptional &&
			affectedPlayerId == commit.PowerIdentity.ActingPlayerId &&
			input.InstructionId == startingInstruction.InstructionId &&
			input.SelectedPlayerIds is { Count: 0 } &&
			hasExpectedContinuation &&
			nextInstruction.AffectedPlayerIds is [var nextAffectedPlayerId] &&
			nextAffectedPlayerId == commit.PowerIdentity.ActingPlayerId;
	}

	private static bool IsCorrelatedActorBorrowedJudgeObservation(
		GameSession session,
		ActorBorrowedRolePowerCommittedLogEntry marker,
		ActorBorrowedStutteringJudgeSignalObservationCommit commit,
		ModeratorInstruction? startingInstruction,
		ModeratorResponse input,
		ModeratorInstruction nextInstruction)
	{
		var execution = session.Execution;
		var expectedOptionId = commit.SignalOccurred
			? StutteringJudgeSignalOptionIds.Occurred
			: StutteringJudgeSignalOptionIds.DidNotOccur;
		return IsCorrelatedActorBorrowedMarker(session, marker, commit) &&
			execution.CurrentPhase == GamePhase.Day &&
			execution.GetSubPhase<DaySubPhases>() == DaySubPhases.NormalVoting &&
			GameSessionQueries.GetCurrentDayVoteOutcome(session) is null &&
			startingInstruction is SelectOptionsInstruction
			{
				Semantic:
					ModeratorInstructionSemantic.ObserveStutteringJudgeSignal,
				SelectionRange: var selectionRange,
				AffectedPlayerIds: [var affectedPlayerId]
			} signalInstruction &&
			selectionRange == NumberRangeConstraint.Single &&
			affectedPlayerId == commit.PowerIdentity.ActingPlayerId &&
			signalInstruction.Options
				.Select(option => option.Id)
				.SequenceEqual(
					[
						StutteringJudgeSignalOptionIds.Occurred,
						StutteringJudgeSignalOptionIds.DidNotOccur
					],
					StringComparer.Ordinal) &&
			input.InstructionId == startingInstruction.InstructionId &&
			input.Type == ExpectedInputType.OptionSelection &&
			input.SelectedOptionIds is [var selectedOptionId] &&
			StringComparer.Ordinal.Equals(selectedOptionId, expectedOptionId) &&
			nextInstruction is SelectPlayersInstruction
			{
				Semantic: ModeratorInstructionSemantic.RecordDayVote,
				CountConstraint: var countConstraint,
				RoleIdentification: null,
				AffectedPlayerIds: null
			} voteInstruction &&
			countConstraint == NumberRangeConstraint.SingleOptional &&
			voteInstruction.SelectablePlayerIds.SetEquals(
				session.GetPlayers()
					.WithHealth(PlayerHealth.Alive)
						.Select(player => player.Id));
	}

	private static bool IsCorrelatedActorBorrowedVillageIdiotPardon(
		GameSession session,
		ActorBorrowedRolePowerCommittedLogEntry marker,
		ActorBorrowedVillageIdiotPardonCommit commit,
		ModeratorInstruction? startingInstruction,
		ModeratorResponse input,
		ModeratorInstruction nextInstruction)
	{
		var actingPlayerId = commit.PowerIdentity.ActingPlayerId;
		var hasExpectedStartingBoundary = startingInstruction switch
		{
			AssignRolesInstruction
			{
				Semantic:
					ModeratorInstructionSemantic.AssignDayVoteTargetRole,
				PlayersForAssignment: var playersForAssignment,
				SelectableRolesForPlayers: var selectableRolesForPlayers,
				AffectedPlayerIds: [var affectedPlayerId]
			} =>
				affectedPlayerId == actingPlayerId &&
				playersForAssignment.Count == 1 &&
				playersForAssignment.Contains(actingPlayerId) &&
				selectableRolesForPlayers[actingPlayerId]
					.Contains(MainRoleType.Actor) &&
				IsExactActorRoleAssignmentResponse(input, actingPlayerId),
			ConfirmationInstruction
			{
				Semantic:
					ModeratorInstructionSemantic.AssignDayVoteTargetRole,
				AffectedPlayerIds: [var affectedPlayerId]
			} =>
				input.Type == ExpectedInputType.Continue &&
				affectedPlayerId == actingPlayerId,
			SelectPlayersInstruction
			{
				Semantic: ModeratorInstructionSemantic.RecordDayVote,
				CountConstraint: var countConstraint,
				RoleIdentification: null,
				AffectedPlayerIds: null
			} voteInstruction =>
				input.Type == ExpectedInputType.PlayerSelection &&
				countConstraint == NumberRangeConstraint.SingleOptional &&
				input.SelectedPlayerIds is { Count: 1 } selectedPlayerIds &&
				selectedPlayerIds.Single() == actingPlayerId &&
				voteInstruction.SelectablePlayerIds.Contains(actingPlayerId),
			_ => false
		};

		return IsCorrelatedActorBorrowedMarker(session, marker, commit) &&
			session.Execution.CurrentPhase == GamePhase.Day &&
			startingInstruction is not null &&
			input.InstructionId == startingInstruction.InstructionId &&
			hasExpectedStartingBoundary &&
			VillageIdiotRole.MatchesBorrowedPardonAnnouncement(
				nextInstruction,
				session.GetPlayer(actingPlayerId));
	}

	private static bool IsExactActorRoleAssignmentResponse(
		ModeratorResponse input,
		Guid actorPlayerId) =>
		input.Type == ExpectedInputType.AssignPlayerRoles &&
		input.SelectedPlayerIds is null &&
		input.SelectedOptionIds is null &&
		input.AssignedPlayerRoles is { Count: 1 } assignments &&
		assignments.TryGetValue(actorPlayerId, out var assignedRole) &&
		assignedRole == MainRoleType.Actor;

	private static bool IsCorrelatedActorBorrowedHunterFinalShot(
		GameSession session,
		ActorBorrowedRolePowerCommittedLogEntry marker,
		ActorBorrowedHunterFinalShotCommit commit,
		ModeratorInstruction? startingInstruction,
		ModeratorResponse input,
		ModeratorInstruction nextInstruction)
	{
		var actingPlayerId = commit.PowerIdentity.ActingPlayerId;
		return IsCorrelatedActorBorrowedMarker(session, marker, commit) &&
			startingInstruction is SelectPlayersInstruction
			{
				Semantic:
					ModeratorInstructionSemantic.SelectHunterFinalShotTarget,
				CountConstraint: var countConstraint,
				RoleIdentification: null,
				AffectedPlayerIds: [var affectedPlayerId]
			} selection &&
			countConstraint == NumberRangeConstraint.Single &&
			affectedPlayerId == actingPlayerId &&
			selection.SelectablePlayerIds.Contains(commit.TargetPlayerId) &&
			input.InstructionId == startingInstruction.InstructionId &&
			input.Type == ExpectedInputType.PlayerSelection &&
			input.SelectedPlayerIds is { Count: 1 } selectedPlayerIds &&
			selectedPlayerIds.Single() == commit.TargetPlayerId &&
			(nextInstruction switch
			{
				// An already public Day target can be eliminated in this same response.
				_ when commit.CurrentPhase == GamePhase.Day &&
					session.GetPlayerState(commit.TargetPlayerId) is
					{ PubliclyRevealedRole: not null, Health: PlayerHealth.Dead } =>
					session.GameHistoryLog
						.Skip(commit.PublicMarkerLogIndex + 1)
						.OfType<EliminationCascadeBatchResolvedLogEntry>()
						.Any(batch =>
							batch.ScopeId == commit.CascadeScopeId &&
							batch.CommittedEliminations is [var target] &&
							target.PlayerId == commit.TargetPlayerId &&
							target.Reason == EliminationReason.EventElimination),
				AssignRolesInstruction
				{
					Semantic:
						ModeratorInstructionSemantic.AssignEliminationCascadeRoles
				} assignment =>
					assignment.SelectableRolesForPlayers.Keys.ToHashSet().SetEquals(
						[commit.TargetPlayerId]),
				ConfirmationInstruction
				{
					Semantic:
						ModeratorInstructionSemantic.AssignEliminationCascadeRoles,
					AffectedPlayerIds: [var revealedPlayerId]
				} => revealedPlayerId == commit.TargetPlayerId,
				ConfirmationInstruction
				{
					Semantic:
						ModeratorInstructionSemantic.AnnounceEliminationCascadeVictims,
					AffectedPlayerIds: [var announcedPlayerId]
				} =>
					commit.CurrentPhase == GamePhase.Dawn &&
					announcedPlayerId == commit.TargetPlayerId &&
					session.GetPlayerState(announcedPlayerId) is
					{ PubliclyRevealedRole: not null, Health: PlayerHealth.Alive },
				_ => false
			}) &&
			commit.TriggeringPlayerIds.Contains(actingPlayerId) &&
			session.GameHistoryLog
				.OfType<EliminationCascadeBatchResolvedLogEntry>()
				.Any(batch =>
					StringComparer.Ordinal.Equals(
						batch.ScopeId,
						commit.CascadeScopeId) &&
					batch.CommittedEliminations
						.Select(elimination => elimination.PlayerId)
						.SequenceEqual(commit.TriggeringPlayerIds));
	}

	private static bool IsCorrelatedActorBorrowedElderSuppression(
		GameSession session,
		ActorBorrowedRolePowerCommittedLogEntry marker,
		ActorBorrowedElderSuppressionCommit commit,
		ModeratorInstruction nextInstruction,
		int startingLogCount)
	{
		var history = session.GameHistoryLog.ToArray();
		var voteOutcomeLogIndex = commit.TriggeringVoteOutcomeLogIndex;
		var suppressionFactIndex = commit.PublicMarkerLogIndex + 1;
		if (!IsCorrelatedActorBorrowedMarker(session, marker, commit) ||
			session.Execution.CurrentPhase != GamePhase.Day ||
			voteOutcomeLogIndex < 0 ||
			voteOutcomeLogIndex >= commit.PublicMarkerLogIndex ||
			commit.PublicMarkerLogIndex >= history.Length ||
			history[voteOutcomeLogIndex] is not VoteOutcomeReportedLogEntry
			{
				CurrentPhase: GamePhase.Day,
				ReportedOutcomePlayerId: var votedPlayerId
			} vote ||
			vote.TurnNumber != commit.TurnNumber ||
			votedPlayerId != commit.PowerIdentity.ActingPlayerId)
		{
			return false;
		}

		var voteOrdinal = history
			.Take(voteOutcomeLogIndex + 1)
			.OfType<VoteOutcomeReportedLogEntry>()
			.Count(entry =>
				entry.CurrentPhase == GamePhase.Day &&
				entry.TurnNumber == commit.TurnNumber);
		if (!StringComparer.Ordinal.Equals(
				commit.CascadeScopeId,
				$"Day:{commit.TurnNumber}:Vote:{voteOrdinal}"))
		{
			return false;
		}

		var correlatedHistory = history
			.Skip(voteOutcomeLogIndex + 1)
			.Take(commit.PublicMarkerLogIndex - voteOutcomeLogIndex - 1)
			.ToArray();
		if (correlatedHistory.Any(entry =>
				entry is VoteOutcomeReportedLogEntry laterVote &&
				laterVote.CurrentPhase == GamePhase.Day &&
				laterVote.TurnNumber == commit.TurnNumber))
		{
			return false;
		}

		var eliminationIndex = Array.FindIndex(
			correlatedHistory,
			entry => entry is PlayerEliminatedLogEntry
			{
				CurrentPhase: GamePhase.Day,
				PlayerId: var eliminatedPlayerId,
				Reason: EliminationReason.DayVote
			} eliminated &&
			eliminated.TurnNumber == commit.TurnNumber &&
			eliminatedPlayerId == commit.PowerIdentity.ActingPlayerId);
		var expectedElimination = new EliminationCascadeElimination(
			commit.PowerIdentity.ActingPlayerId,
			EliminationReason.DayVote);
		var batchIndex = Array.FindIndex(
			correlatedHistory,
			entry => entry is EliminationCascadeBatchResolvedLogEntry batch &&
				batch.CurrentPhase == GamePhase.Day &&
				batch.TurnNumber == commit.TurnNumber &&
				StringComparer.Ordinal.Equals(
					batch.ScopeId,
					commit.CascadeScopeId) &&
				batch.RequestedEliminations is [var requested] &&
				requested == expectedElimination &&
				batch.CommittedEliminations is [var committed] &&
				committed == expectedElimination);
		var completionIndex = Array.FindIndex(
			correlatedHistory,
			entry => entry is EliminationCascadeCompletedLogEntry
			{
				CurrentPhase: GamePhase.Day,
				ScopeId: var completedScopeId
			} completion &&
			completion.TurnNumber == commit.TurnNumber &&
			StringComparer.Ordinal.Equals(
				completedScopeId,
				commit.CascadeScopeId));
		var absoluteCompletionIndex = voteOutcomeLogIndex + 1 + completionIndex;

		return eliminationIndex >= 0 &&
			ActorCardRevealHistory.IsShownBefore(
				history,
				commit.PowerIdentity.ActingPlayerId,
				commit.TurnNumber,
				voteOutcomeLogIndex,
				voteOutcomeLogIndex + 1 + eliminationIndex) &&
			batchIndex > eliminationIndex &&
			completionIndex > batchIndex &&
			absoluteCompletionIndex >= startingLogCount &&
			history
				.OfType<VillagerRolePowerSuppressionCommittedLogEntry>()
				.Count() == 1 &&
			suppressionFactIndex < history.Length &&
			history[suppressionFactIndex] is
				VillagerRolePowerSuppressionCommittedLogEntry
				{
					CurrentPhase: GamePhase.Day,
					AnnouncementInstructionId: var announcementInstructionId
				} suppressionFact &&
			suppressionFact.TurnNumber == commit.TurnNumber &&
			announcementInstructionId == commit.AnnouncementInstructionId &&
			!GameSessionQueries
				.IsVillagerRolePowerSuppressionAnnouncementAcknowledged(
					session,
					commit.AnnouncementInstructionId) &&
			ElderRole.MatchesSuppressionAnnouncement(
				nextInstruction,
				commit.AnnouncementInstructionId);
	}

	private static bool IsCorrelatedActorBorrowedScapegoatTieReplacement(
		GameSession session,
		ActorBorrowedRolePowerCommittedLogEntry marker,
		ActorBorrowedScapegoatTieReplacementCommit commit,
		ModeratorInstruction? startingInstruction,
		ModeratorResponse input,
		ModeratorInstruction nextInstruction)
	{
		var history = session.GameHistoryLog.ToArray();
		var actorPlayerId = commit.PowerIdentity.ActingPlayerId;
		// An Actor already shown before this Vote is not shown again, so the
		// tied Vote response itself commits the replacement.
		var isTiedVoteOfShownActor = startingInstruction is SelectPlayersInstruction
			{
				Semantic: ModeratorInstructionSemantic.RecordDayVote,
				CountConstraint: var voteCountConstraint,
				RoleIdentification: null,
				AffectedPlayerIds: null
			} &&
			voteCountConstraint == NumberRangeConstraint.SingleOptional &&
			input.Type == ExpectedInputType.PlayerSelection &&
			input.SelectedPlayerIds is { Count: 0 } &&
			input.SelectedOptionIds is null &&
			input.AssignedPlayerRoles is null &&
			ActorCardRevealHistory.IsShownBefore(
				history,
				actorPlayerId,
				commit.TurnNumber,
				commit.TriggeringVoteOutcomeLogIndex,
				commit.TriggeringVoteOutcomeLogIndex + 1);
		var hasExpectedRevealResponse = startingInstruction switch
		{
			ConfirmationInstruction =>
				input.Type == ExpectedInputType.Continue &&
				input.SelectedPlayerIds is null &&
				input.SelectedOptionIds is null &&
				input.AssignedPlayerRoles is null,
			AssignRolesInstruction =>
				IsExactActorRoleAssignmentResponse(input, actorPlayerId),
			_ => false
		};
		if (!IsCorrelatedActorBorrowedMarker(session, marker, commit) ||
			session.Execution.CurrentPhase != GamePhase.Day ||
			commit.TriggeringVoteOutcomeLogIndex < 0 ||
			commit.TriggeringVoteOutcomeLogIndex >=
				commit.PublicMarkerLogIndex ||
			history[commit.TriggeringVoteOutcomeLogIndex] is not
				VoteOutcomeReportedLogEntry
				{
					CurrentPhase: GamePhase.Day,
					ReportedOutcomePlayerId: var reportedOutcomePlayerId
				} vote ||
			vote.TurnNumber != commit.TurnNumber ||
			reportedOutcomePlayerId != Guid.Empty ||
			!isTiedVoteOfShownActor &&
				(!ScapegoatRole.MatchesBorrowedTieReveal(
					session,
					startingInstruction,
					actorPlayerId) ||
				!hasExpectedRevealResponse) ||
			input.InstructionId != startingInstruction?.InstructionId)
		{
			return false;
		}

		var voteOrdinal = history
			.Take(commit.TriggeringVoteOutcomeLogIndex + 1)
			.OfType<VoteOutcomeReportedLogEntry>()
			.Count(entry =>
				entry.CurrentPhase == GamePhase.Day &&
				entry.TurnNumber == commit.TurnNumber);
		if (voteOrdinal != commit.VoteOrdinal ||
			!StringComparer.Ordinal.Equals(
				commit.CascadeScopeId,
				$"Day:{commit.TurnNumber}:Vote:{voteOrdinal}") ||
			history.OfType<ScapegoatTieReplacementLogEntry>()
				.Any(native => StringComparer.Ordinal.Equals(
					native.ScopeId,
					commit.CascadeScopeId)))
		{
			return false;
		}

		var revealIndex = Array.FindIndex(
			history,
			commit.TriggeringVoteOutcomeLogIndex + 1,
			commit.PublicMarkerLogIndex -
				commit.TriggeringVoteOutcomeLogIndex - 1,
			entry => entry is RoleRevealLogEntry reveal &&
				reveal.CurrentPhase == GamePhase.Day &&
				reveal.TurnNumber == commit.TurnNumber &&
				reveal.RevealedRoles.TryGetValue(
					actorPlayerId,
					out var role) &&
				role == MainRoleType.Actor);
		var eliminationIndex = Array.FindIndex(
			history,
			commit.PublicMarkerLogIndex + 1,
			history.Length - commit.PublicMarkerLogIndex - 1,
			entry => entry is PlayerEliminatedLogEntry
			{
				CurrentPhase: GamePhase.Day,
				PlayerId: var playerId,
				Reason: EliminationReason.EventElimination
			} elimination &&
				elimination.TurnNumber == commit.TurnNumber &&
				playerId == actorPlayerId);
		var expectedElimination = new EliminationCascadeElimination(
			actorPlayerId,
			EliminationReason.EventElimination);
		var batchIndex = eliminationIndex < 0
			? -1
			: Array.FindIndex(
				history,
				eliminationIndex + 1,
				history.Length - eliminationIndex - 1,
				entry => entry is EliminationCascadeBatchResolvedLogEntry batch &&
					batch.CurrentPhase == GamePhase.Day &&
					batch.TurnNumber == commit.TurnNumber &&
					StringComparer.Ordinal.Equals(
						batch.ScopeId,
						commit.CascadeScopeId) &&
					batch.RequestedEliminations is [var requested] &&
					requested == expectedElimination &&
					batch.CommittedEliminations is [var committed] &&
					committed == expectedElimination);
		var expectedCandidates = session.GetPlayers()
			.WithHealth(PlayerHealth.Alive)
			.Select(player => player.Id)
			.ToHashSet();
		return (isTiedVoteOfShownActor || revealIndex >= 0) &&
			eliminationIndex > commit.PublicMarkerLogIndex &&
			batchIndex > eliminationIndex &&
			expectedCandidates.Count > 0 &&
			ScapegoatRole.MatchesPermittedVoterSelection(
				nextInstruction,
				expectedCandidates);
	}

	private static bool IsCorrelatedActorBorrowedScapegoatVoterRestriction(
		GameSession session,
		ActorBorrowedRolePowerCommittedLogEntry marker,
		ActorBorrowedScapegoatVoterRestrictionCommit commit,
		ModeratorInstruction? startingInstruction,
		ModeratorResponse input,
		ModeratorInstruction nextInstruction)
	{
		var tieReplacement = session
			.GetActorBorrowedScapegoatTieReplacementCommits()
			.SingleOrDefault(candidate =>
				candidate.PowerIdentity == commit.PowerIdentity &&
				candidate.PublicMarkerLogIndex ==
					commit.TieReplacementPublicMarkerLogIndex &&
				StringComparer.Ordinal.Equals(
					candidate.CascadeScopeId,
					commit.CascadeScopeId));
		if (!IsCorrelatedActorBorrowedMarker(session, marker, commit) ||
			tieReplacement is null ||
			tieReplacement.ActorSetupCardId != commit.ActorSetupCardId ||
			tieReplacement.TurnNumber != commit.TurnNumber ||
			tieReplacement.CurrentPhase != commit.CurrentPhase ||
			commit.PublicMarkerLogIndex <=
				commit.TieReplacementPublicMarkerLogIndex ||
			session.Execution.CurrentPhase != GamePhase.Day ||
			!ScapegoatRole.MatchesPermittedVoterSelection(
				startingInstruction,
				commit.CandidatePlayerIds.ToHashSet()) ||
			input.InstructionId != startingInstruction?.InstructionId ||
			input.Type != ExpectedInputType.PlayerSelection ||
			input.SelectedPlayerIds is not { Count: > 0 } selectedPlayerIds ||
			!selectedPlayerIds.SetEquals(commit.PermittedVoterIds) ||
			session.GameHistoryLog
				.OfType<VoterEligibilityRestrictionCommittedLogEntry>()
				.Any(native => StringComparer.Ordinal.Equals(
					native.ScopeId,
					commit.CascadeScopeId)))
		{
			return false;
		}

		return ScapegoatRole.MatchesPermittedVoterAnnouncement(
			session,
			nextInstruction,
			commit.PermittedVoterIds,
			commit.AnnouncementInstructionId);
	}

	private static DomainRecoveryCursor? CreateDomainRecoveryCursor(
        GameSession session,
        ModeratorInstruction? startingInstruction,
        ModeratorResponse input,
        ModeratorInstruction nextInstruction,
        int startingLogCount,
        IRoleAdmissionSource admissions)
    {
        var newCommittedEntries = session.GameHistoryLog
            .Skip(startingLogCount)
            .OfType<OneUseRolePowerCommittedLogEntry>()
            .ToArray();
        var newRecurringEntries = session.GameHistoryLog
            .Skip(startingLogCount)
            .OfType<RecurringRolePowerCommittedLogEntry>()
            .ToArray();
        var newTargetPrivateEntries = session.GameHistoryLog
            .Skip(startingLogCount)
            .OfType<TargetPrivateRolePowerCommittedLogEntry>()
            .ToArray();
		var newActorBorrowedEntries = session.GameHistoryLog
			.Skip(startingLogCount)
			.OfType<ActorBorrowedRolePowerCommittedLogEntry>()
			.ToArray();
		var newActorBorrowedSeerCommits = session
			.GetActorBorrowedSeerCheckCommits()
			.Where(commit => commit.PublicMarkerLogIndex >= startingLogCount)
			.ToArray();
		var newActorBorrowedDefenderCommits = session
			.GetActorBorrowedDefenderProtectionCommits()
			.Where(commit => commit.PublicMarkerLogIndex >= startingLogCount)
			.ToArray();
			var newActorBorrowedFoxCommits = session
				.GetActorBorrowedFoxCheckCommits()
				.Where(commit => commit.PublicMarkerLogIndex >= startingLogCount)
				.ToArray();
			var newActorBorrowedHunterFinalShotCommits = session
				.GetActorBorrowedHunterFinalShotCommits()
				.Where(commit => commit.PublicMarkerLogIndex >= startingLogCount)
				.ToArray();
			var newActorBorrowedElderResistanceCommits = session
				.GetActorBorrowedElderResistanceCommits()
				.Where(commit => commit.PublicMarkerLogIndex >= startingLogCount)
				.ToArray();
			var newActorBorrowedElderSuppressionCommits = session
				.GetActorBorrowedElderSuppressionCommits()
				.Where(commit => commit.PublicMarkerLogIndex >= startingLogCount)
				.ToArray();
			var newActorBorrowedScapegoatTieReplacementCommits = session
				.GetActorBorrowedScapegoatTieReplacementCommits()
				.Where(commit => commit.PublicMarkerLogIndex >= startingLogCount)
				.ToArray();
			var newActorBorrowedScapegoatVoterRestrictionCommits = session
				.GetActorBorrowedScapegoatVoterRestrictionCommits()
				.Where(commit => commit.PublicMarkerLogIndex >= startingLogCount)
				.ToArray();
			var newActorBorrowedWitchPotionUseCommits = session
				.GetActorBorrowedWitchPotionUseCommits()
				.Where(commit => commit.PublicMarkerLogIndex >= startingLogCount)
				.ToArray();
			var newActorBorrowedWitchPotionDeclineCommits = session
				.GetActorBorrowedWitchPotionDeclineCommits()
				.Where(commit => commit.PublicMarkerLogIndex >= startingLogCount)
				.ToArray();
			var newActorBorrowedCupidCommits = session
				.GetActorBorrowedCupidLoversCommits()
				.Where(commit => commit.PublicMarkerLogIndex >= startingLogCount)
				.ToArray();
			var newActorBorrowedJudgeSetupCommits = session
				.GetActorBorrowedStutteringJudgeSignalSetupCommits()
				.Where(commit => commit.PublicMarkerLogIndex >= startingLogCount)
				.ToArray();
			var newActorBorrowedJudgeObservationCommits = session
				.GetActorBorrowedStutteringJudgeSignalObservationCommits()
				.Where(commit => commit.PublicMarkerLogIndex >= startingLogCount)
				.ToArray();
			var newActorBorrowedVillageIdiotPardonCommits = session
				.GetActorBorrowedVillageIdiotPardonCommits()
				.Where(commit => commit.PublicMarkerLogIndex >= startingLogCount)
				.ToArray();
			var newActorBorrowedBearTamerGrowlCommits = session
				.GetActorBorrowedBearTamerGrowlCommits()
				.Where(commit => commit.PublicMarkerLogIndex >= startingLogCount)
				.ToArray();
			var newActorBorrowedKnightRustySwordScheduleCommits = session
				.GetActorBorrowedKnightRustySwordScheduleCommits()
				.Where(commit => commit.PublicMarkerLogIndex >= startingLogCount)
				.ToArray();
		var newActorSetupCardSpendEntries = session.GameHistoryLog
			.Skip(startingLogCount)
			.OfType<ActorSetupCardSpendCommittedLogEntry>()
			.ToArray();
        var newLoversPairEntries =
            GameSessionQueries.GetCommittedLoversPairsSince(
                session,
                startingLogCount);
        var domainCommitKinds =
            (newCommittedEntries.Length > 0 ? 1 : 0) +
            (newRecurringEntries.Length > 0 ? 1 : 0) +
            (newTargetPrivateEntries.Length > 0 ? 1 : 0) +
			(newActorBorrowedEntries.Length > 0 ? 1 : 0) +
			(newActorSetupCardSpendEntries.Length > 0 ? 1 : 0) +
            (newLoversPairEntries.Count > 0 ? 1 : 0);
        if (domainCommitKinds > 1)
        {
            throw new InvalidOperationException(
                "One accepted response cannot produce multiple domain commits.");
        }

		if (newActorSetupCardSpendEntries.Length > 0)
		{
			if (newActorSetupCardSpendEntries is not [var spendEntry])
			{
				throw new InvalidOperationException(
					"One accepted response must produce exactly one correlated Actor setup-card spend.");
			}

			var activation =
				session.GetModeratorActiveActorBorrowedRolePowerActivation();
			if (!RoleListenerDispatch
				    .TryValidateActorSetupCardSpendCommittedRecoveryBoundary(
					    Listener(MainRoleType.Actor),
					    admissions,
					    (id, factory) =>
						    session.GetOrCreateListener(id, factory),
					    session,
					    startingInstruction,
					    input,
					    spendEntry,
					    nextInstruction) ||
			    activation is null)
			{
				throw new InvalidOperationException(
					"One accepted response must produce exactly one correlated Actor setup-card spend.");
			}

			return new DomainRecoveryCursor
			{
				Version = DomainRecoveryCursor.CurrentVersion,
				Kind = DomainRecoveryCursorKind.ActorSetupCardSpendCommit,
				CommittedActionType = NightActionType.Unknown,
				ActingPlayerId = activation.ActingPlayerId,
				SourceRole = activation.SourceRole,
				SourcePowerIdentifier = string.Empty,
				PowerInstanceId = Guid.Empty,
				PowerInstanceOrigin = null,
				OneUseResourceId = Guid.Empty,
				ActorSetupCardId = activation.SelectedCardId,
				ActorBorrowedActivationId = activation.ActivationId,
				CommittedTargetIds = [],
				NextInstructionSemantic = nextInstruction.Semantic,
				NextInstructionId = nextInstruction.InstructionId
			};
		}

        if (newLoversPairEntries.Count > 0)
        {
            if (newLoversPairEntries is not [var pair] ||
                !RoleListenerDispatch
                    .TryValidateLoversPairCommittedRecoveryBoundary(
                    Listener(MainRoleType.Cupid),
                    admissions,
                    (id, factory) =>
                        session.GetOrCreateListener(id, factory),
                    session,
                    startingInstruction,
                    input,
                    pair,
                    nextInstruction))
            {
                throw new InvalidOperationException(
                    "One accepted response must produce exactly one correlated private Lovers pair commit.");
            }

            var powerIdentity = pair.PowerIdentity;
            return new DomainRecoveryCursor
            {
                Version = DomainRecoveryCursor.CurrentVersion,
                Kind =
                    DomainRecoveryCursorKind.RecurringNativeRolePowerCommit,
                SourceRole = MainRoleType.Cupid,
                CommittedActionType = NightActionType.CupidLink,
                ActingPlayerId = powerIdentity.ActingPlayerId,
                SourcePowerIdentifier =
                    powerIdentity.SourcePowerIdentifier,
                PowerInstanceId = powerIdentity.PowerInstanceId,
                PowerInstanceOrigin =
                    powerIdentity.PowerInstanceOrigin,
                OneUseResourceId = Guid.Empty,
                CommittedTargetIds = pair.PlayerIds.ToList(),
                NextInstructionSemantic = nextInstruction.Semantic,
                NextInstructionId = nextInstruction.InstructionId
            };
        }

        if (newTargetPrivateEntries.Length > 0)
        {
            if (newTargetPrivateEntries is not [var targetPrivateEntry] ||
                targetPrivateEntry.TargetIds is { Count: > 0 } ||
                !RoleListenerDispatch
                    .TryValidateTargetPrivateCommittedRecoveryBoundary(
                    Listener(targetPrivateEntry.SourceRole),
                    admissions,
                    (id, factory) =>
                        session.GetOrCreateListener(id, factory),
					 session,
					 startingInstruction,
					 input,
					 TargetPrivateRolePowerRecoveryBoundary
						 .FromCommittedEntry(targetPrivateEntry),
					 nextInstruction))
            {
                throw new InvalidOperationException(
                    "One accepted response must produce exactly one correlated target-private Role Power commit.");
            }

            var powerIdentity = targetPrivateEntry.PowerIdentity;
            return new DomainRecoveryCursor
            {
                Version = DomainRecoveryCursor.CurrentVersion,
                Kind =
                    DomainRecoveryCursorKind.TargetPrivateRolePowerCommit,
                SourceRole = powerIdentity.SourceRole,
                CommittedActionType = targetPrivateEntry.ActionType,
                ActingPlayerId = powerIdentity.ActingPlayerId,
                SourcePowerIdentifier =
                    powerIdentity.SourcePowerIdentifier,
                PowerInstanceId = powerIdentity.PowerInstanceId,
                PowerInstanceOrigin =
                    powerIdentity.PowerInstanceOrigin,
                OneUseResourceId =
                    targetPrivateEntry.SpentResourceIdentity?
                        .OneUseResourceId ?? Guid.Empty,
                CommittedTargetIds = [],
                NextInstructionSemantic = nextInstruction.Semantic,
                NextInstructionId = nextInstruction.InstructionId
            };
        }

		if (newActorBorrowedEntries.Length > 0)
		{
				var typedCommitCount = newActorBorrowedSeerCommits.Length +
					newActorBorrowedDefenderCommits.Length +
					newActorBorrowedFoxCommits.Length +
					newActorBorrowedHunterFinalShotCommits.Length +
					newActorBorrowedElderResistanceCommits.Length +
					newActorBorrowedElderSuppressionCommits.Length +
					newActorBorrowedScapegoatTieReplacementCommits.Length +
					newActorBorrowedScapegoatVoterRestrictionCommits.Length +
					newActorBorrowedWitchPotionUseCommits.Length +
					newActorBorrowedWitchPotionDeclineCommits.Length +
					newActorBorrowedCupidCommits.Length +
					newActorBorrowedJudgeSetupCommits.Length +
					newActorBorrowedJudgeObservationCommits.Length +
					newActorBorrowedVillageIdiotPardonCommits.Length +
					newActorBorrowedBearTamerGrowlCommits.Length +
					newActorBorrowedKnightRustySwordScheduleCommits.Length;
			if (newActorBorrowedEntries is not [var marker] ||
				typedCommitCount != 1)
			{
				throw new InvalidOperationException(
					"One accepted response must produce exactly one correlated private Actor borrowed Role Power commit.");
			}

			if (newActorBorrowedSeerCommits is [var seerCommit])
			{
				if (!IsCorrelatedActorBorrowedMarker(
						 session,
						 marker,
						 seerCommit) ||
					!RoleListenerDispatch
						.TryValidateTargetPrivateCommittedRecoveryBoundary(
							Listener(seerCommit.PowerIdentity.SourceRole),
							admissions,
							(id, factory) =>
								session.GetOrCreateListener(id, factory),
							session,
							startingInstruction,
							input,
							TargetPrivateRolePowerRecoveryBoundary
								.FromActorBorrowedSeerCheckCommit(seerCommit),
							nextInstruction))
				{
					throw new InvalidOperationException(
						"One accepted response must produce exactly one correlated Actor borrowed target-private Role Power commit.");
				}

				var identity = seerCommit.PowerIdentity;
				return new DomainRecoveryCursor
				{
					Version = DomainRecoveryCursor.CurrentVersion,
					Kind = DomainRecoveryCursorKind.TargetPrivateRolePowerCommit,
					SourceRole = identity.SourceRole,
					CommittedActionType = NightActionType.SeerCheck,
					ActingPlayerId = identity.ActingPlayerId,
					SourcePowerIdentifier = identity.SourcePowerIdentifier,
					PowerInstanceId = identity.PowerInstanceId,
					PowerInstanceOrigin = identity.PowerInstanceOrigin,
					OneUseResourceId = Guid.Empty,
					ActorSetupCardId = seerCommit.ActorSetupCardId,
					ActorBorrowedActivationId = identity.PowerInstanceId,
					CommittedTargetIds = [seerCommit.TargetPlayerId],
					NextInstructionSemantic = nextInstruction.Semantic,
					NextInstructionId = nextInstruction.InstructionId
				};
			}

				if (newActorBorrowedFoxCommits is [var foxCommit])
			{
				if (!IsCorrelatedActorBorrowedMarker(
						session,
						marker,
						foxCommit) ||
					!RoleListenerDispatch
						.TryValidateTargetPrivateCommittedRecoveryBoundary(
							Listener(foxCommit.PowerIdentity.SourceRole),
							admissions,
							(id, factory) =>
								session.GetOrCreateListener(id, factory),
							session,
							startingInstruction,
							input,
							TargetPrivateRolePowerRecoveryBoundary
								.FromActorBorrowedFoxCheckCommit(foxCommit),
							nextInstruction))
				{
					throw new InvalidOperationException(
						"One accepted response must produce exactly one correlated Actor borrowed Fox check commit.");
				}

				var identity = foxCommit.PowerIdentity;
				return new DomainRecoveryCursor
				{
					Version = DomainRecoveryCursor.CurrentVersion,
					Kind = DomainRecoveryCursorKind.TargetPrivateRolePowerCommit,
					SourceRole = identity.SourceRole,
					CommittedActionType = NightActionType.FoxCheck,
					ActingPlayerId = identity.ActingPlayerId,
					SourcePowerIdentifier = identity.SourcePowerIdentifier,
					PowerInstanceId = identity.PowerInstanceId,
					PowerInstanceOrigin = identity.PowerInstanceOrigin,
					OneUseResourceId = foxCommit.SpentResourceIdentity?
						.OneUseResourceId ?? Guid.Empty,
					ActorSetupCardId = foxCommit.ActorSetupCardId,
					ActorBorrowedActivationId = identity.PowerInstanceId,
					CommittedTargetIds = [foxCommit.CenterPlayerId],
					NextInstructionSemantic = nextInstruction.Semantic,
					NextInstructionId = nextInstruction.InstructionId
					};
				}

				if (newActorBorrowedHunterFinalShotCommits is
					[var hunterFinalShotCommit])
				{
					if (!IsCorrelatedActorBorrowedHunterFinalShot(
							session,
							marker,
							hunterFinalShotCommit,
							startingInstruction,
							input,
							nextInstruction))
					{
						throw new InvalidOperationException(
							"One accepted response must produce exactly one correlated Actor borrowed reactive consequence commit.");
					}

					return null;
				}

				if (newActorBorrowedElderResistanceCommits is
					[var elderResistanceCommit])
				{
					if (!IsCorrelatedActorBorrowedMarker(
							session,
							marker,
							elderResistanceCommit))
					{
						throw new InvalidOperationException(
							"One accepted response must produce exactly one correlated Actor borrowed automatic consequence commit.");
					}

					return null;
				}

				if (newActorBorrowedElderSuppressionCommits is
					[var elderSuppressionCommit])
				{
					if (!IsCorrelatedActorBorrowedElderSuppression(
							session,
							marker,
							elderSuppressionCommit,
							nextInstruction,
							startingLogCount))
					{
						throw new InvalidOperationException(
							"One accepted response must produce exactly one correlated Actor borrowed Elder suppression commit.");
					}

					return null;
				}

				if (newActorBorrowedScapegoatTieReplacementCommits is
					[var scapegoatTieReplacementCommit])
				{
					if (!IsCorrelatedActorBorrowedScapegoatTieReplacement(
							session,
							marker,
							scapegoatTieReplacementCommit,
							startingInstruction,
							input,
							nextInstruction))
					{
						throw new InvalidOperationException(
							"One accepted response must produce exactly one correlated Actor borrowed Scapegoat tie replacement commit.");
					}

					return null;
				}

				if (newActorBorrowedScapegoatVoterRestrictionCommits is
					[var scapegoatVoterRestrictionCommit])
				{
					if (!IsCorrelatedActorBorrowedScapegoatVoterRestriction(
							session,
							marker,
							scapegoatVoterRestrictionCommit,
							startingInstruction,
							input,
							nextInstruction))
					{
						throw new InvalidOperationException(
							"One accepted response must produce exactly one correlated Actor borrowed Scapegoat voter restriction commit.");
					}

					return null;
				}

				if (newActorBorrowedWitchPotionUseCommits is [var witchUse])
				{
					if (!IsCorrelatedActorBorrowedWitchPotionUse(
							session,
							marker,
							witchUse,
							startingInstruction,
							input,
							nextInstruction))
					{
						throw new InvalidOperationException(
							"One accepted response must produce exactly one correlated Actor borrowed Witch potion use.");
					}

					var identity = witchUse.PowerIdentity;
					return new DomainRecoveryCursor
					{
						Version = DomainRecoveryCursor.CurrentVersion,
						Kind = DomainRecoveryCursorKind
							.ActorBorrowedWitchPotionUseCommit,
						SourceRole = identity.SourceRole,
						CommittedActionType =
							ActorBorrowedWitchPotionUseCommit.GetActionType(
								witchUse.SpentResourceIdentity),
						ActingPlayerId = identity.ActingPlayerId,
						SourcePowerIdentifier = identity.SourcePowerIdentifier,
						PowerInstanceId = identity.PowerInstanceId,
						PowerInstanceOrigin = identity.PowerInstanceOrigin,
						OneUseResourceId = witchUse.SpentResourceIdentity
							.OneUseResourceId,
						ActorSetupCardId = witchUse.ActorSetupCardId,
						ActorBorrowedActivationId = identity.PowerInstanceId,
						CommittedTargetIds = [witchUse.TargetPlayerId],
						NextInstructionSemantic = nextInstruction.Semantic,
						NextInstructionId = nextInstruction.InstructionId
					};
				}

				if (newActorBorrowedWitchPotionDeclineCommits is
					[var witchDecline])
				{
					if (!IsCorrelatedActorBorrowedWitchPotionDecline(
							session,
							marker,
							witchDecline,
							startingInstruction,
							input,
							nextInstruction))
					{
						throw new InvalidOperationException(
							"One accepted response must produce exactly one correlated Actor borrowed Witch potion decline.");
					}

					var identity = witchDecline.PowerIdentity;
					return new DomainRecoveryCursor
					{
						Version = DomainRecoveryCursor.CurrentVersion,
						Kind = DomainRecoveryCursorKind
							.ActorBorrowedWitchPotionDeclineCommit,
						SourceRole = identity.SourceRole,
						CommittedActionType =
							ActorBorrowedWitchPotionDeclineCommit
								.GetOfferedActionType(
									witchDecline.OfferedResourceIdentity),
						ActingPlayerId = identity.ActingPlayerId,
						SourcePowerIdentifier = identity.SourcePowerIdentifier,
						PowerInstanceId = identity.PowerInstanceId,
						PowerInstanceOrigin = identity.PowerInstanceOrigin,
						OneUseResourceId = witchDecline.OfferedResourceIdentity
							.OneUseResourceId,
						ActorSetupCardId = witchDecline.ActorSetupCardId,
						ActorBorrowedActivationId = identity.PowerInstanceId,
						CommittedTargetIds = [],
						NextInstructionSemantic = nextInstruction.Semantic,
						NextInstructionId = nextInstruction.InstructionId
					};
				}

				if (newActorBorrowedJudgeSetupCommits is [var judgeSetupCommit])
				{
					if (!IsCorrelatedActorBorrowedMarker(
							session,
							marker,
							judgeSetupCommit))
					{
						throw new InvalidOperationException(
							"One accepted response must produce exactly one correlated Actor borrowed Stuttering Judge setup commit.");
					}

					return null;
				}

				if (newActorBorrowedJudgeObservationCommits is
					[var judgeObservationCommit])
				{
					if (!IsCorrelatedActorBorrowedJudgeObservation(
							session,
							marker,
							judgeObservationCommit,
							startingInstruction,
							input,
							nextInstruction))
					{
						throw new InvalidOperationException(
							"One accepted response must produce exactly one correlated Actor borrowed Stuttering Judge signal observation commit.");
					}

					if (!judgeObservationCommit.SignalOccurred)
					{
						return null;
					}

					var identity = judgeObservationCommit.PowerIdentity;
					var judgeResourceIdentity = judgeObservationCommit
						.SpentResourceIdentity!.Value;
					return new DomainRecoveryCursor
					{
						Version = DomainRecoveryCursor.CurrentVersion,
						Kind = DomainRecoveryCursorKind
							.ActorBorrowedStutteringJudgeSignalObservationCommit,
						SourceRole = identity.SourceRole,
						CommittedActionType = NightActionType.Unknown,
						CommittedDayActionType = DayPowerType.JudgeExtraVote,
						ActingPlayerId = identity.ActingPlayerId,
						SourcePowerIdentifier = identity.SourcePowerIdentifier,
						PowerInstanceId = identity.PowerInstanceId,
						PowerInstanceOrigin = identity.PowerInstanceOrigin,
						OneUseResourceId = judgeResourceIdentity.OneUseResourceId,
						ActorSetupCardId =
							judgeObservationCommit.ActorSetupCardId,
						ActorBorrowedActivationId = identity.PowerInstanceId,
						CommittedTargetIds = [],
						NextInstructionSemantic = nextInstruction.Semantic,
						NextInstructionId = nextInstruction.InstructionId
					};
				}

				if (newActorBorrowedVillageIdiotPardonCommits is
					[var villageIdiotPardonCommit])
				{
					if (!IsCorrelatedActorBorrowedVillageIdiotPardon(
							session,
							marker,
							villageIdiotPardonCommit,
							startingInstruction,
							input,
							nextInstruction))
					{
						throw new InvalidOperationException(
							"One accepted response must produce exactly one correlated Actor borrowed Village Idiot pardon commit.");
					}

					return null;
				}

				if (newActorBorrowedBearTamerGrowlCommits is
					[var bearTamerGrowlCommit])
				{
					if (!IsCorrelatedActorBorrowedBearTamerGrowl(
							session,
							marker,
							bearTamerGrowlCommit,
							startingInstruction,
							input,
							nextInstruction,
							startingLogCount))
					{
						throw new InvalidOperationException(
							"One accepted response must produce exactly one correlated Actor borrowed Bear Tamer growl commit.");
					}

					return null;
				}

				if (newActorBorrowedKnightRustySwordScheduleCommits is
					[var knightScheduleCommit])
				{
					if (!IsCorrelatedActorBorrowedKnightRustySwordSchedule(
							session,
							marker,
							knightScheduleCommit,
							startingLogCount))
					{
						throw new InvalidOperationException(
							"One accepted response must produce exactly one correlated Actor borrowed Rusty Sword schedule commit.");
					}

					return null;
				}

				if (newActorBorrowedCupidCommits is [var cupidCommit])
				{
					if (!IsCorrelatedActorBorrowedMarker(
							session,
							marker,
							cupidCommit) ||
						!RoleListenerDispatch
							.TryValidateActorBorrowedLoversCommittedRecoveryBoundary(
							Listener(cupidCommit.PowerIdentity.SourceRole),
							admissions,
							(id, factory) =>
								session.GetOrCreateListener(id, factory),
							session,
							startingInstruction,
							input,
							cupidCommit,
							nextInstruction))
					{
						throw new InvalidOperationException(
							"One accepted response must produce exactly one correlated Actor borrowed Cupid Lovers commit.");
					}

					var identity = cupidCommit.PowerIdentity;
					return new DomainRecoveryCursor
					{
						Version = DomainRecoveryCursor.CurrentVersion,
						Kind = DomainRecoveryCursorKind.RecurringNativeRolePowerCommit,
						SourceRole = identity.SourceRole,
						CommittedActionType = NightActionType.CupidLink,
						ActingPlayerId = identity.ActingPlayerId,
						SourcePowerIdentifier = identity.SourcePowerIdentifier,
						PowerInstanceId = identity.PowerInstanceId,
						PowerInstanceOrigin = identity.PowerInstanceOrigin,
						OneUseResourceId = Guid.Empty,
						ActorSetupCardId = cupidCommit.ActorSetupCardId,
						ActorBorrowedActivationId = identity.PowerInstanceId,
						CommittedTargetIds = cupidCommit.PlayerIds.ToList(),
						NextInstructionSemantic = nextInstruction.Semantic,
						NextInstructionId = nextInstruction.InstructionId
					};
				}

				var defenderCommit = newActorBorrowedDefenderCommits.Single();
			if (!IsCorrelatedActorBorrowedMarker(
					session,
					marker,
					defenderCommit) ||
				!DefenderRole.TryValidateCommittedRecoveryBoundary(
					session,
					startingInstruction,
					input,
					defenderCommit,
					nextInstruction))
			{
				throw new InvalidOperationException(
					"One accepted response must produce exactly one correlated Actor borrowed Defender protection commit.");
			}

			var defenderIdentity = defenderCommit.PowerIdentity;
			return new DomainRecoveryCursor
			{
				Version = DomainRecoveryCursor.CurrentVersion,
				Kind = DomainRecoveryCursorKind.RecurringNativeRolePowerCommit,
				SourceRole = defenderIdentity.SourceRole,
				CommittedActionType = NightActionType.DefenderProtect,
				ActingPlayerId = defenderIdentity.ActingPlayerId,
				SourcePowerIdentifier =
					defenderIdentity.SourcePowerIdentifier,
				PowerInstanceId = defenderIdentity.PowerInstanceId,
				PowerInstanceOrigin = defenderIdentity.PowerInstanceOrigin,
				OneUseResourceId = Guid.Empty,
				ActorSetupCardId = defenderCommit.ActorSetupCardId,
				ActorBorrowedActivationId = defenderIdentity.PowerInstanceId,
				CommittedTargetIds = [defenderCommit.TargetPlayerId],
				NextInstructionSemantic = nextInstruction.Semantic,
				NextInstructionId = nextInstruction.InstructionId
			};
		}

        if (newCommittedEntries.Length == 0)
        {
            if (newRecurringEntries.Length == 0)
            {
                return null;
            }

            if (newRecurringEntries is not [var recurringEntry] ||
                recurringEntry.TargetIds is not { Count: > 0 } recurringTargetIds)
            {
                throw new InvalidOperationException(
                    "One accepted response must produce exactly one recurring Role Power commit.");
            }

            var recurringCommitCorrelated =
                recurringEntry.SourceRole switch
                {
                    MainRoleType.BigBadWolf =>
                        RoleListenerDispatch
                            .TryValidateRecurringCommittedRecoveryBoundary(
                                Listener(MainRoleType.BigBadWolf),
                                admissions,
                                (id, factory) =>
                                    session.GetOrCreateListener(id, factory),
                                session,
                                startingInstruction,
                                input,
                                recurringEntry,
                                nextInstruction),
                    MainRoleType.Defender =>
                        RoleListenerDispatch
                            .TryValidateRecurringCommittedRecoveryBoundary(
                                Listener(MainRoleType.Defender),
                                admissions,
                                (id, factory) =>
                                    session.GetOrCreateListener(id, factory),
                                session,
                                startingInstruction,
                                input,
                                recurringEntry,
                                nextInstruction),
                    MainRoleType.WhiteWerewolf =>
                        RoleListenerDispatch
                            .TryValidateRecurringCommittedRecoveryBoundary(
                                Listener(MainRoleType.WhiteWerewolf),
                                admissions,
                                (id, factory) =>
                                    session.GetOrCreateListener(id, factory),
                                session,
                                startingInstruction,
                                input,
                                recurringEntry,
                                nextInstruction),
                    MainRoleType.Piper =>
                        RoleListenerDispatch
							.TryValidateRecurringCommittedRecoveryBoundary(
								Listener(MainRoleType.Piper),
								admissions,
								(id, factory) =>
									session.GetOrCreateListener(id, factory),
                            session,
                            startingInstruction,
                            input,
                            recurringEntry,
                            nextInstruction),
                    _ => false
                };
            if (!recurringCommitCorrelated)
            {
                throw new InvalidOperationException(
                    "The recurring native Role Power commit has no owning Role recovery contract.");
            }

            var powerIdentity = recurringEntry.PowerIdentity;
            return new DomainRecoveryCursor
            {
                Version = DomainRecoveryCursor.CurrentVersion,
                Kind =
                    DomainRecoveryCursorKind.RecurringNativeRolePowerCommit,
                SourceRole = powerIdentity.SourceRole,
                CommittedActionType = recurringEntry.ActionType,
                ActingPlayerId = powerIdentity.ActingPlayerId,
                SourcePowerIdentifier =
                    powerIdentity.SourcePowerIdentifier,
                PowerInstanceId = powerIdentity.PowerInstanceId,
                PowerInstanceOrigin =
                    powerIdentity.PowerInstanceOrigin,
                OneUseResourceId = Guid.Empty,
                CommittedTargetIds = recurringTargetIds.ToList(),
                NextInstructionSemantic = nextInstruction.Semantic,
                NextInstructionId = nextInstruction.InstructionId
            };
        }

        if (newCommittedEntries is not [var committedEntry] ||
            committedEntry.TargetIds is not { Count: 1 })
        {
            throw new InvalidOperationException(
                "One accepted response must produce exactly one atomic One-Use Resource commit.");
        }

        var committedTargetId = committedEntry.TargetIds[0];
        var roleOwnedCommitCorrelated =
            committedEntry.SourceRole is
                MainRoleType.AccursedWolfFather or MainRoleType.Witch &&
            RoleListenerDispatch.TryValidateOneUseCommittedRecoveryBoundary(
                Listener(committedEntry.SourceRole),
                admissions,
                (id, factory) =>
                    session.GetOrCreateListener(id, factory),
                session,
                startingInstruction,
                input,
                committedEntry,
                nextInstruction);
        if (!roleOwnedCommitCorrelated &&
            (startingInstruction is not SelectPlayersInstruction ||
             input.SelectedPlayerIds is not
                 { Count: 1 } selectedPlayerIds ||
             selectedPlayerIds.Single() != committedTargetId))
        {
            throw new InvalidOperationException(
                "A One-Use Resource commit must correlate to one accepted Player or semantic option selection.");
        }

        var resourceIdentity = committedEntry.ResourceIdentity;
        return new DomainRecoveryCursor
        {
            Version = DomainRecoveryCursor.CurrentVersion,
            Kind = DomainRecoveryCursorKind.OneUseRolePowerCommit,
            SourceRole = resourceIdentity.SourceRole,
            CommittedActionType = committedEntry.ActionType,
            ActingPlayerId = resourceIdentity.ActingPlayerId,
            SourcePowerIdentifier = resourceIdentity.SourcePowerIdentifier,
            PowerInstanceId = resourceIdentity.PowerInstanceId,
            PowerInstanceOrigin = resourceIdentity.PowerInstanceOrigin,
            OneUseResourceId = resourceIdentity.OneUseResourceId,
            CommittedTargetIds = [committedTargetId],
            NextInstructionSemantic = nextInstruction.Semantic,
            NextInstructionId = nextInstruction.InstructionId
        };
    }

    private static bool IsAcceptedObservation(ModeratorInstruction? instruction)
        => instruction?.Semantic is
            ModeratorInstructionSemantic.IdentifyRoleHolders or
            ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup or
            ModeratorInstructionSemantic.ObserveVillagerVillagerFromDeal or
            ModeratorInstructionSemantic.ObserveScapegoatHolderForTie or
            ModeratorInstructionSemantic.RevealScapegoatForTie or
            ModeratorInstructionSemantic.SelectScapegoatPermittedVoters or
            ModeratorInstructionSemantic.AnnounceScapegoatPermittedVoters or
            ModeratorInstructionSemantic.EstablishStutteringJudgeSignal or
            ModeratorInstructionSemantic.ObserveStutteringJudgeSignal or
            ModeratorInstructionSemantic.SelectWildChildModel or
            ModeratorInstructionSemantic.ChooseWolfHoundAlignment or
            ModeratorInstructionSemantic.ChooseThiefOffer or
			ModeratorInstructionSemantic.ChooseActorSetupCard or
            ModeratorInstructionSemantic.AnnounceDawnVictims or
            ModeratorInstructionSemantic.AssignDawnVictimRoles or
            ModeratorInstructionSemantic.AssignDayVoteTargetRole or
            ModeratorInstructionSemantic.AssignEliminationCascadeRoles or
            ModeratorInstructionSemantic.AnnounceBearTamerGrowl or
            ModeratorInstructionSemantic.RecognizeLovers;

		private static bool IsEliminationCascadeReactionInput(
			ModeratorInstruction instruction) =>
			instruction.Semantic is
				ModeratorInstructionSemantic.AnnounceDawnVictims or
				ModeratorInstructionSemantic.SelectHunterFinalShotTarget or
				ModeratorInstructionSemantic.ResolveDevotedServantVoteWindow or
				ModeratorInstructionSemantic.RecordDevotedServantAcquiredCard;

    private static AcceptedObservationRecoveryCursor?
        CreateAcceptedObservationRecoveryCursor(
	        GameSession session,
            ModeratorInstruction? startingInstruction,
            ListenerIdentifier? startingListener,
            ModeratorInstruction nextInstruction,
            IRoleAdmissionSource admissions)
    {
        var execution = session.Execution;
        if (execution.CurrentPhase != GamePhase.Night ||
            !IsNightStartSubPhase(execution) ||
            !TryGetAcceptedObservationRole(
                startingInstruction,
                startingListener,
                out var acceptedObservationSemantic,
                out var observedRole))
        {
            return null;
        }

        var currentListener = execution.CurrentListener;
        if (currentListener == null)
        {
            return null;
        }

        var continuationRole = (MainRoleType)currentListener;
		var cursor = new AcceptedObservationRecoveryCursor
		{
			Version = AcceptedObservationRecoveryCursor.CurrentVersion,
			AcceptedObservationSemantic = acceptedObservationSemantic,
			ObservedRole = observedRole,
			ContinuationRole = continuationRole,
			RetainedLittleGirlGuidanceDecision = null,
			NextInstructionSemantic = nextInstruction.Semantic,
			NextInstructionId = nextInstruction.InstructionId
		};
		if (RetainsLittleGirlGuidanceDecision(cursor))
        {
            if (!session.TryGetExistingListener<SimpleWerewolfRole>(
                    Listener(SimpleWerewolf),
                    out var werewolfListener))
            {
                throw new InvalidOperationException(
                    "The accepted observation requires its Simple Werewolf listener.");
            }

			cursor.RetainedLittleGirlGuidanceDecision =
                werewolfListener.LittleGirlGuidanceDecision;
        }

		ValidateAcceptedObservationRecoverySemantics(
			session,
			execution,
			cursor,
			nextInstruction,
			admissions);
		var continuation = ResolvePendingInstructionContinuation(
			Listener(continuationRole),
			NightMainActionLoop,
			session,
			nextInstruction,
			admissions,
			cursor);
        if (continuation == null)
        {
            throw new InvalidOperationException(
                $"Unsupported accepted observation continuation '{acceptedObservationSemantic}:{observedRole}:{continuationRole}:{nextInstruction.Semantic}'.");
        }

		return cursor;
	}

    private static bool TryGetAcceptedObservationRole(
        ModeratorInstruction? startingInstruction,
        ListenerIdentifier? startingListener,
        out ModeratorInstructionSemantic acceptedObservationSemantic,
        out MainRoleType observedRole)
    {
        acceptedObservationSemantic = default;
        observedRole = default;
        if (!IsAcceptedObservation(startingInstruction))
        {
            return false;
        }

        acceptedObservationSemantic = startingInstruction!.Semantic;
        switch (startingInstruction)
        {
            case SelectPlayersInstruction
            {
                Semantic: ModeratorInstructionSemantic.IdentifyRoleHolders,
                RoleIdentification: { } identifiedRole
            }:
                observedRole = identifiedRole;
                return true;
            case SelectPlayersInstruction
            {
                Semantic:
                    ModeratorInstructionSemantic
                        .ObserveWerewolfFactionAgentGroup,
                RoleIdentification: null
            }:
                observedRole = SimpleWerewolf;
                return true;
            default:
                if (startingListener == null)
                {
                    return false;
                }

                observedRole = (MainRoleType)startingListener;
                return true;
        }
    }

    private static void ValidateAcceptedObservationRecoverySemantics(
        GameSession session,
        ExecutionView execution,
        AcceptedObservationRecoveryCursor cursor,
        ModeratorInstruction pendingInstruction,
        IRoleAdmissionSource admissions)
    {
        var continuationRole = cursor.ContinuationRole ?? cursor.ObservedRole;
        if (execution.CurrentPhase != GamePhase.Night ||
            !IsNightStartSubPhase(execution))
        {
            throw new InvalidOperationException(
                $"Unsupported accepted observation continuation '{cursor.AcceptedObservationSemantic}:{cursor.ObservedRole}:{continuationRole}:{cursor.NextInstructionSemantic}'.");
        }

        if (pendingInstruction.InstructionId != cursor.NextInstructionId ||
            pendingInstruction.Semantic != cursor.NextInstructionSemantic)
        {
            throw new InvalidOperationException(
                "The Pending Instruction does not match the accepted observation continuation.");
        }

		var hasCentralObservationContract =
			cursor.AcceptedObservationSemantic is
				ModeratorInstructionSemantic.IdentifyRoleHolders or
				ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup ||
			(cursor.AcceptedObservationSemantic ==
				 ModeratorInstructionSemantic
					 .EstablishStutteringJudgeSignal &&
			 continuationRole != StutteringJudge);
		var matchesCommittedObservation =
            cursor.AcceptedObservationSemantic switch
            {
                ModeratorInstructionSemantic.IdentifyRoleHolders =>
					 RoleFactionKnowledge.HasAcceptedRoleIdentification(
						 session,
						 cursor.ObservedRole) &&
					 (cursor.ObservedRole is not
						  (WhiteWerewolf or MainRoleType.Piper or
						   MainRoleType.PrejudicedManipulator) ||
					  InitialBeneficiaryClosureRules
                         .HasConsistentInitialBeneficiaryClosure(session)),
                ModeratorInstructionSemantic
                    .ObserveWerewolfFactionAgentGroup
                    when cursor.ObservedRole == SimpleWerewolf &&
                         continuationRole == SimpleWerewolf =>
					RoleFactionKnowledge
						.TryGetAcceptedInitialWerewolfAgentGroup(
							session,
							out var agentPlayerIds) &&
					pendingInstruction.AffectedPlayerIds is
						{ } affectedPlayerIds &&
					agentPlayerIds.SetEquals(affectedPlayerIds) &&
                    InitialBeneficiaryClosureRules
                        .HasConsistentInitialBeneficiaryClosure(session),
				ModeratorInstructionSemantic
					.EstablishStutteringJudgeSignal
					when cursor.ObservedRole == StutteringJudge &&
					     continuationRole != StutteringJudge =>
					StutteringJudgeRole.HasValidEstablishedSignal(session),
                _ => false
            };
		if (!matchesCommittedObservation)
		{
			if (!hasCentralObservationContract &&
			    RoleListenerDispatch.ValidateDeclaredWorkflowRecovery(
				    Listener(continuationRole),
				    NightMainActionLoop,
				    admissions,
				    (id, factory) =>
					    session.GetOrCreateListener(id, factory),
				    session,
				    pendingInstruction,
				    cursor))
			{
				return;
			}

			throw new InvalidOperationException(
				"The accepted observation recovery cursor does not match its committed observation.");
        }

		if (!LittleGirlRole.HasValidRetainedGuidanceDecision(
				session,
				RetainsLittleGirlGuidanceDecision(cursor),
				cursor.RetainedLittleGirlGuidanceDecision))
		{
			throw new InvalidOperationException(
				"The accepted observation recovery cursor has an invalid retained Little Girl guidance decision.");
		}

		_ = RoleListenerDispatch.ValidateDeclaredWorkflowRecovery(
			Listener(continuationRole),
			NightMainActionLoop,
			admissions,
			(id, factory) => session.GetOrCreateListener(id, factory),
			session,
			pendingInstruction,
			cursor);

        if (continuationRole is WildChild or WolfHound &&
            pendingInstruction.Semantic is ModeratorInstructionSemantic.IdentifyRoleHolders or
                ModeratorInstructionSemantic.WakeRole)
        {
            // Different calls can have identical selection constraints. Start after
            // the authenticated observation and use the same order as live dispatch.
            var expected = NextNightCall(session, Listener(cursor.ObservedRole), admissions);
            if (expected != Listener(continuationRole))
            {
                throw new InvalidOperationException(
                    "The accepted observation continuation does not match the next first-night Role call.");
            }
        }
    }

    private static ListenerIdentifier? NextNightCall(
        GameSession session, ListenerIdentifier source, IRoleAdmissionSource admissions) =>
        HookListeners[NightMainActionLoop]
            .SkipWhile(listener => listener != source)
            .Skip(1)
            .FirstOrDefault(listener => RequiresNightCall(session, listener, admissions));

    private static bool RequiresNightCall(
        GameSession session, ListenerIdentifier listener, IRoleAdmissionSource admissions)
    {
        if (listener.ListenerType != GameHookListenerType.MainRole ||
            admissions.GetAdmission(listener) != RoleAdmissionKind.Active)
        {
            return false;
        }

        var role = (MainRoleType)listener;
        if (role == SimpleWerewolf)
        {
            // The collective belongs to the Agents, even without a printed Simple Werewolf.
            return !SimpleWerewolfRole.TryGetKnownLivingWerewolfAgents(session, out var agents) ||
                   agents.Count > 0;
        }

        // Earlier calls still take precedence over a later Night's wake.
        if (session.TurnNumber > 1)
        {
            if (role is WildChild or WolfHound or BearTamer)
            {
                return false;
            }

            if (role is TwoSisters or ThreeBrothers &&
                admissions.TryGetListenerFactory(listener, out var siblingFactory) &&
                session.GetOrCreateListener(listener, siblingFactory) is CardinalityRoleHolderNightHookListener siblings)
            {
                return siblings.IsSleepCadence(session);
            }

            if (role is Cupid or StutteringJudge)
            {
                return session.GetModeratorActiveActorBorrowedRolePowerActivation()?.SourceRole == role;
            }
        }

        if (GameSessionQueries.GetExpectedLivingRoleHolderCount(session, role) == 0 &&
            session.GetModeratorActiveActorBorrowedRolePowerActivation()?.SourceRole != role)
        {
            return false;
        }

        return role switch
        {
            // Elder has no Night call. Little Girl needs only identification.
            Elder => false,
            LittleGirl => !GameSessionQueries.IsCompleteLivingRoleHolderSetKnown(session, role),
            BigBadWolf => BigBadWolfRole.CanStartCall(session),
            Witch when admissions.TryGetListenerFactory(listener, out var factory) &&
                       session.GetOrCreateListener(listener, factory) is WitchRole witch =>
                !witch.HasSpentBothPotions(session),
            _ => true
        };
    }

    private static bool RetainsLittleGirlGuidanceDecision(
        AcceptedObservationRecoveryCursor cursor)
    {
        var continuationRole = cursor.ContinuationRole ?? cursor.ObservedRole;
        return cursor.AcceptedObservationSemantic ==
                   ModeratorInstructionSemantic
                       .ObserveWerewolfFactionAgentGroup ||
               continuationRole == SimpleWerewolf &&
               cursor.NextInstructionSemantic is
                   ModeratorInstructionSemantic
                       .ObserveWerewolfFactionAgentGroup or
                   ModeratorInstructionSemantic.WakeRole;
    }

    internal static void RestoreDurableContinuation(
        GameSession session,
        IRoleAdmissionSource admissions)
    {
		KnightWithTheRustySwordRole
			.ValidateBorrowedPendingRustySwordRecoveryInstruction(session);

        var execution = session.Execution;
        var domainCursor = execution.DomainRecoveryCursor;
        if (domainCursor != null)
        {
            RestoreDomainContinuation(session, domainCursor, admissions);
            return;
        }

		var followsWhiteAttack = HasCommittedWhiteWerewolfAttack(session);
	        var cursor = execution.AcceptedObservationRecoveryCursor;
	        if (cursor == null)
	        {
		        HunterRole.ValidateBorrowedPendingFinalShotRecoveryInstruction(
			        session);
		        ElderRole
			        .ValidateBorrowedPendingSuppressionRecoveryInstruction(
				        session);
		        ScapegoatRole.ValidatePendingRecoveryInstruction(
			        session);
		        VillageIdiotRole
			        .ValidateBorrowedPendingPardonRecoveryInstruction(session);
		        RestorePendingHookListenerContinuation(session, admissions, followsWhiteAttack);
	            return;
	        }

        var continuationRole = cursor.ContinuationRole ?? cursor.ObservedRole;
        var pendingInstruction = execution.PendingInstruction
            ?? throw new InvalidOperationException(
                "The accepted observation continuation requires one Pending Instruction.");
        ValidateAcceptedObservationRecoverySemantics(
            session,
            execution,
            cursor,
            pendingInstruction,
            admissions);
		var continuation = ResolvePendingInstructionContinuation(
			Listener(continuationRole),
			NightMainActionLoop,
			session,
			pendingInstruction,
			admissions,
			cursor);
        if (continuation == null)
        {
            throw new InvalidOperationException(
                "The Pending Instruction does not match the accepted observation continuation.");
        }

        if (RetainsLittleGirlGuidanceDecision(cursor))
        {
            if (!session.TryGetExistingListener<SimpleWerewolfRole>(
                    Listener(SimpleWerewolf),
                    out var werewolfListener))
            {
                throw new InvalidOperationException(
                    "The active Simple Werewolf listener is unavailable for observation recovery.");
            }

            werewolfListener.RestoreLittleGirlGuidanceDecision(
                cursor.RetainedLittleGirlGuidanceDecision);
        }

		if (followsWhiteAttack)
		{
			ValidateLaterNightContinuation(session, continuation);
		}

		session.RestoreTransientContinuation(
			Key,
			execution,
			continuation.Value.ActiveSubPhaseStage,
			continuation.Value.Listener,
			continuation.Value.ListenerState);
	    }

	    private static void RestorePendingHookListenerContinuation(
		    GameSession session,
		    IRoleAdmissionSource admissions,
		    bool followsWhiteAttack)
	    {
		    var execution = session.Execution;
		    var pendingInstruction = execution.PendingInstruction;
		    if (pendingInstruction == null)
		    {
			    return;
		    }

		    PendingHookListenerContinuation? continuation = null;
		    if (followsWhiteAttack)
		    {
			    // Reject a displaced or malformed call before a declared wait
			    // can report the Actor's private source in a type or cursor error.
			    if (pendingInstruction.Semantic is (ModeratorInstructionSemantic.WakeRole or
			            ModeratorInstructionSemantic.PutRoleToSleep) &&
			        pendingInstruction is not ConfirmationInstruction ||
			        pendingInstruction.Semantic == ModeratorInstructionSemantic.IdentifyRoleHolders &&
			        pendingInstruction is not SelectPlayersInstruction ||
			        pendingInstruction.Semantic != ModeratorInstructionSemantic.PutRoleToSleep &&
			        SeerRole.HasPendingFeedbackSleep(session))
			    {
				    throw new InvalidOperationException(
					    "The pending instruction does not match the current Night call.");
			    }

			    var previous = session.GameHistoryLog.Last() switch
			    {
				    RecurringRolePowerCommittedLogEntry { SourceRole: WhiteWerewolf or BigBadWolf } wolf =>
					    wolf.SourceRole,
				    OneUseRolePowerCommittedLogEntry { SourceRole: Witch } => Witch,
				    ActorBorrowedRolePowerCommittedLogEntry
					    when WitchRole.HasLatestBorrowedPotionDecision(session) => Witch,
				    _ => (MainRoleType?)null
			    };
			    if (previous is { } role)
			    {
				    continuation = ResolveCallAfterCommit(session, role, pendingInstruction, admissions);
			    }
		    }

		    if (continuation == null)
		    {
			    // An Actor spend or protection can leave a stable wake for the same
			    // Player's collective or individual call. Whatever Role call is
			    // pending, even without its audience, only the next call in Night
			    // order may own it.
			    var previous = IsNightStartSubPhase(execution) &&
			                   session.TurnNumber > 1 &&
			                   pendingInstruction is not StartGameConfirmationInstruction &&
			                   SimpleWerewolfRole.TryGetKnownLivingWerewolfAgents(session, out var agents) &&
			                   agents.Count > 0
				    ? session.GameHistoryLog.LastOrDefault() switch
				    {
					    ActorSetupCardSpendCommittedLogEntry spend
						    when spend.TurnNumber == session.TurnNumber && spend.CurrentPhase == GamePhase.Night => Actor,
					    _ when DefenderRole.HasLatestCommittedProtection(session) => Defender,
					    _ => (MainRoleType?)null
				    }
				    : null;
			    if (previous is { } source)
			    {
				    if (source == Actor && !ActorRole.TryResolveCommittedSetupCardSpend(session, out _))
				    {
					    throw new InvalidOperationException(GameStrings.ActorBorrowedRolePowerInvalidResponse);
				    }

				    // Refuse a malformed cue here, before its owner can name it.
				    var next = pendingInstruction is not ConfirmationInstruction &&
				               pendingInstruction.Semantic is ModeratorInstructionSemantic.WakeRole or
					               ModeratorInstructionSemantic.PutRoleToSleep
					    ? null
					    : NextNightCall(session, Listener(source), admissions);
				    continuation = next == null ? null : ResolvePendingInstructionContinuation(
					    next, NightMainActionLoop, session, pendingInstruction, admissions);
				    if (continuation == null)
				    {
					    throw new InvalidOperationException(
						    session.GetModeratorActiveActorBorrowedRolePowerActivation() != null
							    ? GameStrings.ActorBorrowedRolePowerInvalidResponse
							    : "The pending instruction does not belong to the next Night call.");
				    }

				    // A Defender sleep after the spend must not skip a possible protection.
				    if (next is { } call && call == Listener(Defender) &&
				        pendingInstruction.Semantic == ModeratorInstructionSemantic.PutRoleToSleep &&
				        admissions.TryGetListenerFactory(call, out var defenderFactory) &&
				        session.GetOrCreateListener(call, defenderFactory) is DefenderRole defender)
				    {
					    defender.ValidateRecoveredSleepHasNoChoice(session);
				    }
			    }
			    else if (pendingInstruction is ConfirmationInstruction
			             {
				             Semantic: ModeratorInstructionSemantic.PutRoleToSleep
			             } &&
			             session.GetModeratorActiveActorBorrowedRolePowerActivation() is
				             { } actorActivation)
			    {
				    continuation = ResolvePendingInstructionContinuation(
					    Listener(actorActivation.SourceRole),
					    NightMainActionLoop,
					    session,
					    pendingInstruction,
					    admissions);
			    }
		    }

		    continuation ??= ResolvePendingInstructionContinuation(
			    session,
			    pendingInstruction,
			    admissions);
		    if (followsWhiteAttack)
		    {
			    ValidateLaterNightContinuation(session, continuation);
		    }

		    if (continuation == null)
		    {
			    return;
		    }

		    var listeners = HookListeners[NightMainActionLoop];
		    if (continuation.Value.ActiveSubPhaseStage == NightMainActionLoop.ToString() &&
		        pendingInstruction.Semantic is (ModeratorInstructionSemantic.WakeRole or
		            ModeratorInstructionSemantic.SelectWerewolfVictim) &&
		        listeners.IndexOf(continuation.Value.Listener) <= listeners.IndexOf(Listener(SimpleWerewolf)) &&
		        SimpleWerewolfRole.HasExpectedAffectedWerewolfAgents(session, pendingInstruction) &&
		        !SimpleWerewolfRole.HasExpectedVictimBoundary(session, expected: false))
		    {
			    throw new InvalidOperationException(
				    "An earlier Night call cannot reopen after the collective chooses a victim.");
		    }

		    session.RestoreTransientContinuation(
			    Key,
			    execution,
			    continuation.Value.ActiveSubPhaseStage,
			    continuation.Value.Listener,
			    continuation.Value.ListenerState);
	    }

	private static bool HasCommittedWhiteWerewolfAttack(GameSession session)
	{
		var execution = session.Execution;
		if (execution.CurrentPhase != GamePhase.Night)
		{
			return false;
		}

		var attack = GameSessionQueries.FindLogEntries<NightActionLogEntry>(
				session,
				NumberRangeConstraint.Exact(session.TurnNumber),
				filter: entry =>
					entry.ActionType ==
						NightActionType.WhiteWerewolfVictimSelection ||
					entry is RecurringRolePowerCommittedLogEntry recurring &&
					recurring.SourceRole == MainRoleType.WhiteWerewolf &&
					StringComparer.Ordinal.Equals(
						recurring.SourcePowerIdentifier,
						WhiteWerewolfRole.SoloAttackPowerIdentifier.Value))
			.SingleOrDefault();
		if (attack == null)
		{
			return false;
		}

		if (attack is not RecurringRolePowerCommittedLogEntry commit ||
		    !IsNightStartSubPhase(execution) ||
		    execution.PendingInstruction == null)
		{
			throw new InvalidOperationException(
				"The White Werewolf attack requires an owned Night commitment and a pending instruction.");
		}

		WhiteWerewolfRole.ValidateCommittedAttack(session, commit);
		return true;
	}

	private static void ValidateLaterNightContinuation(
		GameSession session,
		PendingHookListenerContinuation? continuation)
	{
		var listeners = HookListeners[NightMainActionLoop];
		if (continuation is not { } next ||
		    next.ActiveSubPhaseStage != NightMainActionLoop.ToString() ||
		    listeners.IndexOf(next.Listener) <= listeners.IndexOf(Listener(WhiteWerewolf)))
		{
			throw new InvalidOperationException(
				"A committed White Werewolf attack requires its sleep cursor or a later Night continuation.");
		}

		var semantic = session.Execution.PendingInstruction?.Semantic;
		if (semantic == ModeratorInstructionSemantic.IdentifyRoleHolders &&
		    GameSessionQueries.IsCompleteLivingRoleHolderSetKnown(session, (MainRoleType)next.Listener))
		{
			throw new InvalidOperationException(
				"The next Night Role is already known to the Moderator.");
		}

		var lastAction = session.GameHistoryLog.OfType<NightActionLogEntry>().Last();
		var lastOwner = lastAction switch
		{
			RecurringRolePowerCommittedLogEntry action => action.SourceRole,
			OneUseRolePowerCommittedLogEntry action => action.SourceRole,
			_ => WhiteWerewolf
		};
		// With no domain cursor, the same owner may only finish a heal
		// after declining poison or recognize the Players just Charmed.
		var sameOwner = next.Listener == Listener(lastOwner);
		if (listeners.IndexOf(next.Listener) < listeners.IndexOf(Listener(lastOwner)) ||
		    sameOwner && (lastAction.ActionType, semantic) is not
			    ((NightActionType.WitchSave, ModeratorInstructionSemantic.PutRoleToSleep) or
			     (NightActionType.PiperCharm, ModeratorInstructionSemantic.RecognizeCharmedPlayers)) ||
		    !sameOwner && lastOwner == Witch &&
		    semantic is not (ModeratorInstructionSemantic.WakeRole or
			    ModeratorInstructionSemantic.IdentifyRoleHolders))
		{
			throw new InvalidOperationException(
				"The pending instruction would reopen a settled Night action.");
		}

		// After the Seer's feedback, the stable prompt is still the Seer's
		// sleep until another action or observation is committed.
		if (SeerRole.HasPendingFeedbackSleep(session) &&
		    (next.Listener != Listener(Seer) ||
		     semantic != ModeratorInstructionSemantic.PutRoleToSleep))
		{
			throw new InvalidOperationException(
				"The current Night call still requires its sleep instruction.");
		}
	}

	private static PendingHookListenerContinuation ResolveCallAfterCommit(
		GameSession session,
		MainRoleType previous,
		ModeratorInstruction pending,
		IRoleAdmissionSource admissions)
	{
		// The last domain response leaves either a replayable Witch sleep
		// or the first eligible call. Its declared wait authenticates the prompt.
		var source = Listener(previous);
		var sleep = previous == Witch &&
		    admissions.TryGetListenerFactory(source, out var factory) &&
		    session.GetOrCreateListener(source, factory) is WitchRole witch &&
		    witch.HasReplayableSleepAfterHealing(session);
		var expected = sleep ? source : NextNightCall(session, source, admissions);
		if (expected == null || (sleep
		    ? pending.Semantic != ModeratorInstructionSemantic.PutRoleToSleep
		    : pending.Semantic is not (ModeratorInstructionSemantic.WakeRole or
		        ModeratorInstructionSemantic.IdentifyRoleHolders)))
		{
			throw new InvalidOperationException(
				"The pending instruction does not follow the committed Night action.");
		}

		return ResolvePendingInstructionContinuation(
			expected, NightMainActionLoop, session, pending, admissions)
			?? throw new InvalidOperationException(
				"The pending instruction does not belong to the next Night Role.");
	}

    private static void RestoreDomainContinuation(
        GameSession session,
        DomainRecoveryCursor cursor,
        IRoleAdmissionSource admissions)
    {
        var execution = session.Execution;
        var sourceRole = cursor.SourceRole
            ?? throw new InvalidOperationException(
                "The domain recovery cursor is structurally invalid.");
		if (cursor.Kind == DomainRecoveryCursorKind
			.ActorBorrowedStutteringJudgeSignalObservationCommit)
		{
			var expectedVoteInstruction =
				DayPhaseHandlers.CreateRecordDayVoteInstruction(session);
			if (sourceRole != MainRoleType.StutteringJudge ||
				cursor.CommittedActionType != NightActionType.Unknown ||
				cursor.CommittedDayActionType != DayPowerType.JudgeExtraVote ||
				execution.CurrentPhase != GamePhase.Day ||
				execution.GetSubPhase<DaySubPhases>() !=
					DaySubPhases.NormalVoting ||
				execution.PendingInstruction is not
					SelectPlayersInstruction pendingVoteInstruction ||
				pendingVoteInstruction.Semantic !=
					expectedVoteInstruction.Semantic ||
				!StringComparer.Ordinal.Equals(
					pendingVoteInstruction.PublicAnnouncement,
					expectedVoteInstruction.PublicAnnouncement) ||
				!StringComparer.Ordinal.Equals(
					pendingVoteInstruction.PrivateInstruction,
					expectedVoteInstruction.PrivateInstruction) ||
				(pendingVoteInstruction.AffectedPlayerIds is null) !=
					(expectedVoteInstruction.AffectedPlayerIds is null) ||
				pendingVoteInstruction.AffectedPlayerIds is { } affectedPlayerIds &&
					!affectedPlayerIds.SequenceEqual(
						expectedVoteInstruction.AffectedPlayerIds!) ||
				!pendingVoteInstruction.SoundEffects.SequenceEqual(
					expectedVoteInstruction.SoundEffects) ||
				!pendingVoteInstruction.SelectablePlayerIds.SetEquals(
					expectedVoteInstruction.SelectablePlayerIds) ||
				pendingVoteInstruction.CountConstraint !=
					expectedVoteInstruction.CountConstraint ||
				pendingVoteInstruction.RoleIdentification !=
					expectedVoteInstruction.RoleIdentification ||
				!StringComparer.Ordinal.Equals(
					pendingVoteInstruction.EmptySelectionOptionLabel,
					expectedVoteInstruction.EmptySelectionOptionLabel))
			{
				throw new InvalidOperationException(
					"The Actor borrowed Stuttering Judge recovery cursor does not match the canonical Record Day Vote instruction.");
			}

			return;
		}

		if (cursor.Kind == DomainRecoveryCursorKind.ActorSetupCardSpendCommit)
		{
			if (execution.CurrentPhase != GamePhase.Night ||
			    !IsNightStartSubPhase(execution))
			{
				throw new InvalidOperationException(
					"The Actor setup-card spend recovery cursor is outside the Night schedule.");
			}

			var actorPendingInstruction = execution.PendingInstruction
				?? throw new InvalidOperationException(
					"The Actor setup-card spend recovery cursor requires one Pending Instruction.");
			var actorContinuation = ResolvePendingInstructionContinuation(
				Listener(MainRoleType.Actor),
				NightMainActionLoop,
				session,
				actorPendingInstruction,
				admissions,
				domainRecoveryCursor: cursor);
			if (actorContinuation == null ||
			    actorContinuation.Value.Listener != Listener(MainRoleType.Actor))
			{
				throw new InvalidOperationException(
					"The Actor setup-card spend recovery cursor does not match its pending continuation.");
			}

			session.RestoreTransientContinuation(
				Key,
				execution,
				actorContinuation.Value.ActiveSubPhaseStage,
				actorContinuation.Value.Listener,
				actorContinuation.Value.ListenerState);
			return;
		}

        if (cursor.Kind is not
                (DomainRecoveryCursorKind.OneUseRolePowerCommit or
                 DomainRecoveryCursorKind.RecurringNativeRolePowerCommit or
                 DomainRecoveryCursorKind.TargetPrivateRolePowerCommit or
				 DomainRecoveryCursorKind.ActorBorrowedWitchPotionUseCommit or
				 DomainRecoveryCursorKind.ActorBorrowedWitchPotionDeclineCommit) ||
            execution.CurrentPhase != GamePhase.Night ||
            !IsNightStartSubPhase(execution))
        {
            throw new InvalidOperationException(
                $"Unsupported domain continuation '{sourceRole}:{cursor.CommittedActionType}:{cursor.NextInstructionSemantic}'.");
        }

        if (cursor.Kind ==
            DomainRecoveryCursorKind.OneUseRolePowerCommit &&
            cursor.ResourceIdentity == null)
        {
            throw new InvalidOperationException(
                "The domain recovery cursor is structurally invalid.");
        }

        var pendingInstruction = execution.PendingInstruction
            ?? throw new InvalidOperationException(
                "The committed domain continuation requires one Pending Instruction.");
        if (cursor.Kind ==
                DomainRecoveryCursorKind.TargetPrivateRolePowerCommit &&
            !RoleListenerDispatch
                .TryValidateTargetPrivateRecoveryCursorIdentity(
				session,
                Listener(sourceRole),
                NightMainActionLoop,
                admissions,
                (id, factory) =>
                    session.GetOrCreateListener(id, factory),
				pendingInstruction,
                cursor))
        {
            throw new InvalidOperationException(
                $"Unsupported target-private Role Power continuation '{sourceRole}'.");
        }

        if (cursor.Kind ==
            DomainRecoveryCursorKind.RecurringNativeRolePowerCommit)
        {
            switch (sourceRole)
            {
                case MainRoleType.BigBadWolf:
                case MainRoleType.Cupid:
                case MainRoleType.Defender:
                case MainRoleType.Piper:
                case MainRoleType.WhiteWerewolf:
					if (!RoleListenerDispatch
					    .TryValidateDeclaredDomainRecoveryCursorIdentity(
						    session,
						    Listener(sourceRole),
						    NightMainActionLoop,
						    admissions,
						    (id, factory) =>
							    session.GetOrCreateListener(id, factory),
						    pendingInstruction,
						    cursor))
					{
						throw new InvalidOperationException(
							$"Unsupported {sourceRole} recurring Role Power continuation.");
					}
					break;
                default:
                    throw new InvalidOperationException(
                        $"Unsupported recurring Role Power continuation '{sourceRole}'.");
            }

			var hasMatchingRecurringCommit =
				sourceRole == MainRoleType.Cupid &&
				cursor.PowerInstanceOrigin == RolePowerInstanceOrigin.Borrowed
					? session.GetActorBorrowedCupidLoversCommits()
						.Any(commit =>
							commit.PowerIdentity == cursor.PowerIdentity &&
							commit.CurrentPhase == GamePhase.Night &&
							commit.TurnNumber == session.TurnNumber &&
							commit.PlayerIds.SequenceEqual(
								cursor.CommittedTargetIds))
					: sourceRole == MainRoleType.Defender &&
				cursor.PowerInstanceOrigin == RolePowerInstanceOrigin.Borrowed
					? session.GetActorBorrowedDefenderProtectionCommits()
						.Any(commit =>
							commit.PowerIdentity == cursor.PowerIdentity &&
							commit.CurrentPhase == GamePhase.Night &&
							commit.TurnNumber == session.TurnNumber &&
							cursor.CommittedTargetIds is
								[var committedTargetId] &&
							commit.TargetPlayerId == committedTargetId)
					: sourceRole == MainRoleType.Cupid
                    ? GameSessionQueries.GetCommittedLoversPair(session) is
                        { } entry &&
                            cursor.CommittedActionType ==
                                NightActionType.CupidLink &&
                            entry.PowerIdentity == cursor.PowerIdentity &&
                            entry.CurrentPhase == GamePhase.Night &&
                            entry.TurnNumber == session.TurnNumber &&
                            entry.PlayerIds.SequenceEqual(
                                cursor.CommittedTargetIds)
                    : session.GameHistoryLog
                        .OfType<RecurringRolePowerCommittedLogEntry>()
                        .Any(entry =>
                            entry.ActionType == cursor.CommittedActionType &&
                            entry.PowerIdentity == cursor.PowerIdentity &&
                            entry.CurrentPhase == GamePhase.Night &&
                            entry.TurnNumber == session.TurnNumber &&
                            entry.TargetIds is { Count: > 0 } targetIds &&
                            targetIds.SequenceEqual(
                                cursor.CommittedTargetIds));
            if (!hasMatchingRecurringCommit)
            {
				throw new InvalidOperationException(
					"The domain recovery cursor does not match the latest recurring native Role Power action.");
            }
        }

        var listenerContinuation = ResolvePendingInstructionContinuation(
            Listener(sourceRole),
            NightMainActionLoop,
            session,
            pendingInstruction,
			admissions,
			domainRecoveryCursor: cursor);
        if (listenerContinuation != null)
        {
            if (listenerContinuation.Value.Listener !=
                Listener(sourceRole))
            {
                throw new InvalidOperationException(
                    "The committed domain continuation resolved to a different listener.");
            }

			session.RestoreTransientContinuation(
				Key,
				execution,
				listenerContinuation.Value.ActiveSubPhaseStage,
				listenerContinuation.Value.Listener,
				listenerContinuation.Value.ListenerState);
            return;
        }

        throw new InvalidOperationException(
            $"Unsupported domain continuation '{sourceRole}:{cursor.CommittedActionType}:{cursor.NextInstructionSemantic}'.");
    }

    private static bool IsNightStartSubPhase(ExecutionView execution)
    {
        var subPhaseId = execution.SubPhaseId;
        var nightSubPhase = execution.GetSubPhase<NightSubPhases>();

        return (subPhaseId == null || nightSubPhase != null) &&
            (nightSubPhase ?? NightSubPhases.Start) == NightSubPhases.Start;
    }

    private static bool TryGetVictoryInstructions(GameSession session, GamePhase oldPhase, GamePhase newPhase,
		out ModeratorInstruction? nextInstructionToSend)
    {
        nextInstructionToSend = null;
		// --- Post-Processing: Victory Check ---
		// Check victory ONLY at the starting point of Day and Night phases
		if (oldPhase != newPhase && newPhase is GamePhase.Day or GamePhase.Night)
        {
            var window = newPhase == GamePhase.Day
                ? VictoryCheckWindow.Dawn
                : VictoryCheckWindow.PreNight;
            var gameResult = CheckVictoryConditions(
                session,
                window,
                out var angelVictoryEligible);
            if (gameResult != null)
            {
                session.VictoryConditionMet(gameResult, window);
                AngelLifecycleRules.ExpireAfterResolvedWindow(
                    session,
                    window,
                    angelVictoryEligible);

                var finalInstruction = new FinishedGameConfirmationInstruction(
                    gameResult,
                    window);
                nextInstructionToSend = finalInstruction; // Override instruction
                return true;
            }

            AngelLifecycleRules.ExpireAfterResolvedWindow(
                session,
                window,
                angelVictoryEligible);
        }

		return false;
    }

    private static PhaseExecutionResult RouteInputToPhaseHandler(GameSession session, ModeratorResponse input)
    {
        var currentPhase = session.Execution.CurrentPhase;

        if (!PhaseDefinitions.TryGetValue(currentPhase, out var phaseDef))
        {
            throw new InvalidOperationException($"No phase definition found for phase: {currentPhase}");
        }

        return phaseDef.ProcessInputAndUpdatePhase(session, input);
    }

    private static void EnsureVictoryFactsReady(
        GameSession session,
        ModeratorResponse _) =>
        RequireLivingFactionBeneficiarySnapshot(session);

    private static LivingFactionBeneficiarySnapshot[]
        RequireLivingFactionBeneficiarySnapshot(
        GameSession session)
    {
        if (!InitialBeneficiaryClosureRules.HasCommitted(session))
        {
            throw new InvalidOperationException(
                "Required Faction facts are not ready.");
        }

		var committedLoverIds =
			GameSessionQueries.GetCommittedLoversPlayerIds(session)?
			.ToHashSet() ?? [];
        return session.GetPlayers()
            .WithHealth(PlayerHealth.Alive)
			.Select(player => new LivingFactionBeneficiarySnapshot(
				session.RequireKnownFactionBeneficiary(player.Id),
				player.State.HasStatusEffect(StatusEffectTypes.Charmed),
				player.State.DurableVotingPower,
				committedLoverIds.Contains(player.Id),
				player.Id))
            .ToArray();
    }

    private static GameResult? CheckVictoryConditions(
        GameSession session,
        VictoryCheckWindow window,
        out bool angelVictoryEligible)
    {
        var livingPlayers =
            RequireLivingFactionBeneficiarySnapshot(session);
		angelVictoryEligible = AngelLifecycleRules.IsVictoryEligible(
			session,
			window);
			var satisfiedFactions = FactionVictoryPredicates
				.Evaluate(livingPlayers, session.PublicGroupPartition)
			.Concat(angelVictoryEligible ? [Faction.Angel] : []);

        return GameResultSelection.Select(
            satisfiedFactions,
            allPlayersEliminated: livingPlayers.Length == 0);
    }

	#endregion
}
