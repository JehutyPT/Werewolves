// Added for IRole
// Added for specific roles
// For thread-safe storage
// Needed for Any()
// Add this line for resource access
// For Debug.Fail

using System.Collections.Concurrent;
using System.Collections.Immutable;
using Werewolves.Core.GameLogic.Models.EliminationCascades;
using Werewolves.Core.GameLogic.Models;
using Werewolves.Core.GameLogic.Models.InternalMessages;
using Werewolves.Core.GameLogic.Queries;
using Werewolves.Core.GameLogic.RolePowers;
using Werewolves.Core.GameLogic.Roles;
using Werewolves.Core.GameLogic.Roles.MainRoles;
using Werewolves.Core.StateModels.Core;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Log;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Models.Instructions;
using Werewolves.Core.StateModels.Models.Simulation;
using Werewolves.Core.StateModels.Resources;
using static Werewolves.Core.StateModels.Enums.ExpectedInputType;

namespace Werewolves.Core.GameLogic.Services;

/// <summary>
/// Orchestrates the game flow based on moderator input and tracked state using a state machine.
/// </summary>
public class GameService
{
	private const string SimulationStartStateFactionFactSourceIdentifier =
		"simulation-start-state";

	// Simple in-memory storage for game sessions. Replaceable with DI.
	private readonly ConcurrentDictionary<Guid, GameSession> _sessions = new();
	private readonly RoleAdmissionCatalog _roleAdmissions;
	private readonly RolePowerAvailabilityGateway _availabilityGateway;
	private readonly IReadOnlyList<EliminationCascadeReactionBinding>
		_eliminationCascadeReactionExtensions;

	public GameService()
		: this(AllowAllRolePowerAvailabilityPolicy.Instance, []) { }

	internal GameService(IRolePowerAvailabilityPolicy rolePowerAvailabilityPolicy)
		: this(rolePowerAvailabilityPolicy, []) { }

	internal GameService(
		IRolePowerAvailabilityPolicy rolePowerAvailabilityPolicy,
		IReadOnlyList<EliminationCascadeReactionBinding>
			eliminationCascadeReactionExtensions)
	{
		ArgumentNullException.ThrowIfNull(rolePowerAvailabilityPolicy);
		ArgumentNullException.ThrowIfNull(
			eliminationCascadeReactionExtensions);
		_availabilityGateway = new RolePowerAvailabilityGateway(
			new VillagerRolePowerSuppressionPolicy(rolePowerAvailabilityPolicy));
		_roleAdmissions = SupportedRoleCatalog.CreateAdmissions(_availabilityGateway);
		_eliminationCascadeReactionExtensions =
			eliminationCascadeReactionExtensions.ToArray();
	}

    public LobbySetupMetadata GetLobbySetupMetadata()
    {
	    return SupportedRoleCatalog.CreateLobbySetupMetadata();
    }

    public StartGameConfirmationInstruction StartNewGame(
        GameSessionConfig config) => StartNewGameCore(
            config,
            stateChangeObserver: null,
            factionFacts: null);

    internal StartGameConfirmationInstruction StartNewSimulationGame(
        GameSessionConfig config,
        IReadOnlyList<SimulationPlayerFactionFacts> factionFacts) =>
        StartNewGameCore(
            config,
            stateChangeObserver: null,
            factionFacts);

    // Overload to accept state change observer for test suite diagnostics
    internal StartGameConfirmationInstruction StartNewGameWithObserver(
        List<string> playerNamesInOrder, 
        List<MainRoleType> rolesInPlay, 
        List<string>? eventCardIdsInDeck = null,
        IStateChangeObserver? stateChangeObserver = null) => StartNewGameCore(
            new GameSessionConfig(playerNamesInOrder, rolesInPlay),
            stateChangeObserver,
            factionFacts: null);

    /// <summary>
    /// Restores a game session from its serialized representation and adds it to the active session collection.
    /// </summary>
    /// <param name="serializedSession">The serialized data representing the game session to be restored. Cannot be null or empty.</param>
    /// <returns>The unique ID of the rehydrated game session.</returns>
    public Guid RehydrateSession(string serializedSession)
    {
        var session = new GameSession(serializedSession);
        PermanentRoleSwapRules.EnforceValidHistory(session);
        ThiefOfferRules.EnforceValidHistory(session);
		DayVoteRules.EnforceValidHistory(session);
		AngelLifecycleRules.EnforceValidHistory(session);
		ElderRole.ValidateBorrowedResistanceRecovery(session);
		RoleFactionKnowledge.EnforceValidHistory(session);
		GameFlowManager.RestoreDurableContinuation(session, _roleAdmissions);
        SeedActiveRoleListeners(session);
        ConfigureEliminationCascadeReactions(session);
        _sessions.TryAdd(session.Id, session);
        return session.Id;
    }

    /// <summary>
    /// Serializes the latest stable recovery snapshot for a registered Game Session.
    /// </summary>
    public string SerializeSession(Guid gameId) =>
        GetRequiredSession(gameId).SerializeRecoverySnapshot();

	internal bool TryRecordPhysicalCharacterCardOwnership(
		Guid gameId,
		long expectedRoleLockInVersion,
		Guid playerId,
		Guid cardId) =>
		_sessions.TryGetValue(gameId, out var session) &&
			session.TryRecordPhysicalCharacterCardOwnership(
			expectedRoleLockInVersion,
			playerId,
			cardId);

	public bool TryCommitPermanentRoleSwap(
		Guid gameId,
		PermanentRoleSwapRequest request) =>
		_sessions.TryGetValue(gameId, out var session) &&
		PermanentRoleSwapRules.CanCommit(session, request) &&
		session.TryCommitPermanentRoleSwap(request);

    internal void CommitScheduledFactionObservation(
        Guid gameId,
        string observationIdentifier,
        IReadOnlyCollection<FactionFact> facts) =>
        CommitNamedFactionFacts(
            gameId,
            FactionFactSourceKind.ScheduledObservation,
            observationIdentifier,
            facts);

    internal void CommitExplicitFactionTransition(
        Guid gameId,
        string transitionIdentifier,
        IReadOnlyCollection<FactionFact> facts) =>
        CommitNamedFactionFacts(
            gameId,
            FactionFactSourceKind.ExplicitTransition,
            transitionIdentifier,
            facts);

    internal InitialBeneficiaryClosureReadiness
        GetInitialBeneficiaryClosureReadiness(
            Guid gameId,
            InitialBeneficiaryClosureRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return InitialBeneficiaryClosureRules.GetReadiness(
            GetRequiredSession(gameId),
            request);
    }

    internal InitialBeneficiaryClosureResult
        TryCommitInitialBeneficiaryClosure(
            Guid gameId,
            InitialBeneficiaryClosureRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return InitialBeneficiaryClosureRules.TryCommit(
            GetRequiredSession(gameId),
            request);
    }

    private void CommitNamedFactionFacts(
        Guid gameId,
        FactionFactSourceKind sourceKind,
        string sourceIdentifier,
        IReadOnlyCollection<FactionFact> facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var source = new FactionFactSource(sourceKind, sourceIdentifier);
        var session = GetRequiredSession(gameId);

        var immutableFacts = facts.ToImmutableArray();
        session.CommitFactionFactBatch(context => new FactionFactsCommittedLogEntry
        {
            Timestamp = context.Timestamp,
            TurnNumber = context.TurnNumber,
            CurrentPhase = context.CurrentPhase,
            Source = source,
            Facts = immutableFacts
        });
    }

    private GameSession GetRequiredSession(Guid gameId)
    {
        if (_sessions.TryGetValue(gameId, out var session))
        {
            return session;
        }

        throw new InvalidOperationException(
            "The Game Session is not available.");
    }

	/// <summary>
	/// Starts a new game session.
	/// </summary>
	/// <param name="playerNamesInOrder">List of player names in clockwise seating order.</param>
	/// <param name="rolesInPlay">List of RoleTypes included in the game.</param>
	/// <param name="eventCardIdsInDeck">Optional list of event card IDs included.</param>
	/// <param name="stateChangeObserver">Optional observer for state change diagnostics.</param>
	/// <returns>The unique ID for the newly created game session.</returns>
    private StartGameConfirmationInstruction StartNewGameCore(
        GameSessionConfig config,
        IStateChangeObserver? stateChangeObserver,
        IReadOnlyList<SimulationPlayerFactionFacts>? factionFacts)
    {
        ArgumentNullException.ThrowIfNull(config);
	    EnforceRolesAreSupported(config.RoleLockIn.RoleComposition
		    .Select(card => card.PrintedRole)
		    .ToArray());
		if (factionFacts != null
			&& (factionFacts.Count != config.PlayerRoster.Count
                || !factionFacts
                    .Select(facts => facts.SeatNumber)
                    .SequenceEqual(Enumerable.Range(1, config.PlayerRoster.Count))))
        {
            throw new ArgumentException(
                "Simulation Faction facts must cover every Player seat in order.",
                nameof(factionFacts));
        }

        // 1. Generate the game ID
        var gameId = Guid.NewGuid();
        
        // 2. Get the initial instruction from GameFlowManager (pure function)
        var initialInstruction = GameFlowManager.GetInitialInstruction(
	        config.RoleLockIn.DealPool
		        .Select(card => card.PrintedRole)
		        .ToList(),
	        gameId);
        
        // 3. Create the session with both the ID and instruction
        var session = new GameSession(gameId, initialInstruction, config, stateChangeObserver);
        if (factionFacts != null)
        {
            SeedSimulationFactionFacts(session, factionFacts);
        }
        SeedActiveRoleListeners(session);
        ConfigureEliminationCascadeReactions(session);
        
        // 4. Store the session
        _sessions.TryAdd(session.Id, session);
        
        // 5. Return the same instruction that was passed to the session
        return initialInstruction;
    }

    private static void SeedSimulationFactionFacts(
        GameSession session,
        IReadOnlyList<SimulationPlayerFactionFacts> factionFacts)
    {
        var players = session.GetPlayers().ToArray();
        session.CommitFactionFactBatch(context =>
        {
            var boundary = new FactionFactEffectiveBoundary(
                context.TurnNumber,
                context.CurrentPhase,
                order: 0);
            var facts = factionFacts
                .SelectMany(seed =>
                {
                    var playerId = players[seed.SeatNumber - 1].Id;
                    return new[]
                        {
                            FactionFact.Beneficiary(
                                playerId,
                                seed.Beneficiary.Faction!.Value,
                                boundary)
                        }
                        .Concat(FactionFactFactions.All.Select(faction =>
                            FactionFact.Agent(
                                playerId,
                                faction,
                                seed.GetAgentKnowledge(faction),
                                boundary)));
                })
                .ToImmutableArray();

            return new FactionFactsCommittedLogEntry
            {
                Timestamp = context.Timestamp,
                TurnNumber = context.TurnNumber,
                CurrentPhase = context.CurrentPhase,
                Source = new FactionFactSource(
                    FactionFactSourceKind.SimulationStartState,
                    SimulationStartStateFactionFactSourceIdentifier),
                Facts = facts
            };
        });
    }

    private void SeedActiveRoleListeners(GameSession session)
    {
	    foreach (var (listenerId, listenerFactory) in
	             _roleAdmissions.ListenerFactories)
	    {
		    session.GetOrCreateListener(listenerId, listenerFactory);
	    }
    }

	private void ConfigureEliminationCascadeReactions(GameSession session)
	{
		var roleReactions = GameFlowManager
			.EliminationCascadeReactionRegistrations
			.Where(registration =>
			{
				var role = (MainRoleType)registration.Listener;
				return session.RoleLockIn.RoleComposition.Any(card => card.PrintedRole == role) ||
					session.GetModeratorActorSetupCards().PrintedRoles.Contains(role);
			})
			.Select(registration =>
				CreateEliminationCascadeReactionBinding(
					session,
					registration));
		EliminationCascadeRuntimeStore.Configure(
			session,
			roleReactions
				.Concat(_eliminationCascadeReactionExtensions)
				.ToArray());
	}

	private EliminationCascadeReactionBinding
		CreateEliminationCascadeReactionBinding(
			GameSession session,
			EliminationCascadeReactionRegistration registration)
	{
		if (!_roleAdmissions.ListenerFactories.TryGetValue(
				registration.Listener,
				out var listenerFactory) ||
			session.GetOrCreateListener(
				registration.Listener,
				listenerFactory) is not IEliminationCascadeReaction reaction)
		{
			throw new InvalidOperationException(
				$"Elimination Cascade reaction '{registration.ReactionId}' has no admitted listener adapter.");
		}

		if (!string.Equals(
			reaction.ReactionId,
			registration.ReactionId,
			StringComparison.Ordinal))
		{
			throw new InvalidOperationException(
				$"Elimination Cascade registration '{registration.ReactionId}' does not match adapter '{reaction.ReactionId}'.");
		}

		return new EliminationCascadeReactionBinding(
			reaction,
			registration.Boundary);
	}

    /// <summary>
    /// Retrieves the currently pending instruction for the moderator.
    /// </summary>
    /// <param name="gameId">The ID of the game session.</param>
    /// <returns>The pending instruction, or null if game not found or no instruction pending.</returns>
    public ModeratorInstruction? GetCurrentInstruction(Guid gameId)
    {
        if (_sessions.TryGetValue(gameId, out var session))
        {
            return session.Execution.PendingInstruction;
        }
        return null; // Or throw GameNotFoundException
    }

    public bool DiscardSession(Guid gameId) =>
        _sessions.TryRemove(gameId, out _);

    /// <summary>
    /// Gets a view of the current game state.
    /// Basic implementation returns the session object itself (consider a DTO later).
    /// </summary>
    /// <param name="gameId">The ID of the game session.</param>
    /// <returns>The game session object, or null if not found.</returns>
	public IGameSession? GetGameStateView(Guid gameId)
	{
		_sessions.TryGetValue(gameId, out var session);
		return session; // Or throw GameNotFoundException, or return a dedicated DTO
	}

	/// <summary>
	/// Identifies the Player whose signal the Moderator should watch for.
	/// This is private guidance and does not reveal the Player's Role.
	/// </summary>
	public Guid? GetPendingStutteringJudgePlayerId(Guid gameId) =>
		_sessions.TryGetValue(gameId, out var session)
			? StutteringJudgeRole.GetPendingSignalPlayerId(session, _availabilityGateway)
			: null;

	/// <summary>
	/// Gets the printed Roles still possible for one Player from committed facts.
	/// </summary>
	public IReadOnlyList<MainRoleType> GetPossibleRoles(
		Guid gameId,
		Guid playerId) =>
		RoleFactionKnowledge.GetPossibleRoles(
			GetRequiredSession(gameId),
			playerId);

	/// <summary>
	/// Gets the earliest committed fact that established Werewolf Faction agency.
	/// </summary>
	public FactionAgentFactProvenance? GetEarliestWerewolfAgencyFact(
		Guid gameId,
		Guid playerId) =>
		RoleFactionKnowledge.GetEarliestWerewolfAgencyFact(
			GetRequiredSession(gameId),
			playerId);

	/// <summary>
    /// Processes input provided by the moderator using the state machine.
    /// </summary>
    public ProcessResult ProcessInstruction(Guid gameId, ModeratorResponse? input)
	{
        ArgumentNullException.ThrowIfNull(input);

		if (!_sessions.TryGetValue(gameId, out var session))
		{
			return ProcessResult.Failure(new ConfirmationInstruction(
				ModeratorInstructionSemantic.GameSessionNotFound,
				privateInstruction: GameStrings.GameSessionNotFoundError));
		}

        var pendingInstruction = session.Execution.PendingInstruction
            ?? throw new InvalidOperationException("Internal error: No pending instruction available.");

        if (pendingInstruction is FinishedGameConfirmationInstruction)
        {
            return ProcessResult.Failure(pendingInstruction);
        }

        EnsureResponseMatchesPendingInstruction(pendingInstruction, input);

		return GameFlowManager.HandleInput(session, input, _roleAdmissions);
	}

	// --- Helper Methods ---
	#region Helpers

	private static void EnforceRolesAreSupported(IReadOnlyCollection<MainRoleType> roles)
	{
		var unsupportedRoles = SupportedRoleCatalog.GetUnsupportedRoles(roles);

		if (unsupportedRoles.Count == 0)
		{
			return;
		}

		throw new InvalidOperationException(
			$"Game session configuration contains unsupported Roles: {string.Join(", ", unsupportedRoles)}.");
	}
	
    /// <summary>
    /// Revalidates a response against the instruction currently pending at
    /// consumption time, before any session state can change.
    /// </summary>
    private static void EnsureResponseMatchesPendingInstruction(
        ModeratorInstruction pendingInstruction,
        ModeratorResponse response)
    {
        if (response.InstructionId != pendingInstruction.InstructionId)
        {
            throw new InvalidOperationException(
                "Moderator Response does not match the pending Moderator Instruction.");
        }

        if (!DoesResponseTypeMatchInstruction(pendingInstruction, response))
        {
            throw new InvalidOperationException(
                "Moderator Response type does not match the pending Moderator Instruction.");
        }

        try
        {
            RevalidateResponsePayload(pendingInstruction, response);
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException)
        {
            throw new InvalidOperationException(
                "Moderator Response payload is not valid for the pending Moderator Instruction.",
                exception);
        }
    }

    private static void RevalidateResponsePayload(
        ModeratorInstruction instruction,
        ModeratorResponse response)
    {
        switch (instruction)
        {
			case DevotedServantVoteWindowInstruction devotedServantWindow:
				if (response.Type == ExpectedInputType.Continue)
				{
					EnsureNoPayload(response);
					break;
				}

				if (response.SelectedPlayerIds is not { Count: 1 } actorIds ||
					response.AssignedPlayerRoles is not null ||
					response.SelectedOptionIds is not null)
				{
					throw new ArgumentException(
						"Devoted Servant self-reveal payload is malformed.");
				}

				devotedServantWindow.CreatePublicSelfRevealResponse(
					actorIds.Single());
				break;

            case ConfirmationInstruction:
                EnsureNoPayload(response);
                break;

            case SelectPlayersInstruction selectPlayers:
                if (response.SelectedPlayerIds is null ||
                    response.AssignedPlayerRoles is not null ||
                    response.SelectedOptionIds is not null)
                {
                    throw new ArgumentException("Player selection response payload is malformed.");
                }

                selectPlayers.CreateResponse(response.SelectedPlayerIds.ToHashSet());
                break;

			case AssignRolesInstruction assignRoles:
				if (assignRoles.PlayersForAssignment.Count == 0)
				{
					if (response.Type != ExpectedInputType.Continue)
					{
						throw new ArgumentException(
							"Role confirmation response payload is malformed.");
					}

					EnsureNoPayload(response);
					assignRoles.CreateResponse([]);
					break;
				}

				if (response.AssignedPlayerRoles is null ||
					response.SelectedPlayerIds is not null ||
                    response.SelectedOptionIds is not null)
                {
                    throw new ArgumentException("Role assignment response payload is malformed.");
                }

                assignRoles.CreateResponse(response.AssignedPlayerRoles.ToDictionary());
                break;

            case SelectOptionsInstruction selectOptions:
                if (response.SelectedOptionIds is null ||
                    response.SelectedPlayerIds is not null ||
                    response.AssignedPlayerRoles is not null)
                {
                    throw new ArgumentException("Option response payload is malformed.");
                }

                var canonicalResponse = selectOptions.CreateResponse(response.SelectedOptionIds);
                if (!response.SelectedOptionIds.SequenceEqual(
                    canonicalResponse.SelectedOptionIds!,
                    StringComparer.Ordinal))
                {
                    throw new ArgumentException(
                        "Selected option IDs must follow the instruction's semantic order.");
                }
                break;

            default:
                throw new ArgumentException(
                    $"Unsupported Moderator Instruction type: {instruction.GetType().Name}.");
        }
    }

    private static void EnsureNoPayload(ModeratorResponse response)
    {
        if (response.SelectedPlayerIds is not null ||
            response.AssignedPlayerRoles is not null ||
            response.SelectedOptionIds is not null)
        {
            throw new ArgumentException("Continue response must not carry a gameplay payload.");
        }
    }

    private static bool DoesResponseTypeMatchInstruction(ModeratorInstruction instruction, ModeratorResponse response)
    {
        return instruction switch
        {
            StartGameConfirmationInstruction => response.Type == Continue,
            FinishedGameConfirmationInstruction => response.Type == Continue,
            ConfirmationInstruction => response.Type == Continue,
			DevotedServantVoteWindowInstruction =>
				response.Type is Continue or PlayerSelection,
            SelectPlayersInstruction => response.Type == PlayerSelection,
			AssignRolesInstruction assignRoles =>
				response.Type == (assignRoles.PlayersForAssignment.Count == 0
					? Continue
					: AssignPlayerRoles),
            SelectOptionsInstruction => response.Type == OptionSelection,
            _ => false,
        };
    }

	#endregion
}
