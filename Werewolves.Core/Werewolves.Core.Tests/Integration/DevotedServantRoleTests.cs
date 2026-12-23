using FluentAssertions;
using System.Collections.Immutable;
using Werewolves.Core.GameLogic.Models.EliminationCascades;
using Werewolves.Core.GameLogic.RolePowers;
using Werewolves.Core.StateModels.Core;
using Werewolves.Core.GameLogic.Models.InternalMessages;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Log;
using Werewolves.Core.StateModels.Models.Instructions;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Models.Simulation;
using Werewolves.Core.GameLogic.Services;
using Werewolves.Core.Tests.Helpers;
using Xunit;

namespace Werewolves.Core.Tests.Integration;

public sealed class DevotedServantRoleTests
{
	[Fact]
	public void NonTiedVote_WithUnknownDealPoolHolder_OpensPublicWindowBeforeRoleReveal()
	{
		var builder = GameTestBuilder.Create()
			.WithPlayers(6)
			.WithRoles(
				MainRoleType.SimpleWerewolf,
				MainRoleType.DevotedServant,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager);
		builder.StartGame();
		builder.ConfirmGameStart();
		var players = builder.GetGameState()!.GetPlayers().ToArray();
		var werewolf = players[0];
		var dawnVictim = players[5];
		var voteTarget = players[2];

		builder.CompleteNightPhase([werewolf.Id], dawnVictim.Id);
		builder.CompleteDawnPhase(new()
		{
			[dawnVictim.Id] = MainRoleType.SimpleVillager
		});
		var debate = builder.GetCurrentInstruction()
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		var vote = builder.Process(debate.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<SelectPlayersInstruction>().Subject;

		var staleVoteResponse = vote.CreateResponse([voteTarget.Id]);
		var window = builder.Process(staleVoteResponse)
			.ModeratorInstruction.Should()
			.BeOfType<DevotedServantVoteWindowInstruction>().Subject;
		var expectedSelectablePlayerIds = new[]
		{
			players[1].Id, players[3].Id, players[4].Id
		};

		window.Semantic.Should().Be(
			ModeratorInstructionSemantic.ResolveDevotedServantVoteWindow);
		window.VoteTargetId.Should().Be(voteTarget.Id);
		werewolf.State.ModeratorKnownRole.Should().BeNull();
		builder.GameService.GetPossibleRoles(builder.GameId, werewolf.Id)
			.Should().Equal(MainRoleType.SimpleWerewolf);
		window.SelectablePlayerIds.Should().BeEquivalentTo(
			expectedSelectablePlayerIds);
		builder.GetGameState()!.GameHistoryLog
			.OfType<RoleRevealLogEntry>()
			.Should().NotContain(entry =>
				entry.RevealedRoles.ContainsKey(voteTarget.Id));
		voteTarget.State.Health.Should().Be(PlayerHealth.Alive);

		var recoveredService = new GameService();
		var recoveredId = recoveredService.RehydrateSession(
			builder.SerializeSession());
		var recoveredWindow = recoveredService
			.GetCurrentInstruction(recoveredId)
			.Should().BeOfType<DevotedServantVoteWindowInstruction>().Subject;
		recoveredWindow.InstructionId.Should().Be(window.InstructionId);
		recoveredWindow.Semantic.Should().Be(window.Semantic);
		recoveredWindow.VoteTargetId.Should().Be(window.VoteTargetId);
		recoveredWindow.SelectablePlayerIds.Should().BeEquivalentTo(
			window.SelectablePlayerIds);
		var continueResponse = recoveredWindow.CreateContinueResponse();
		continueResponse.InstructionId.Should().Be(window.InstructionId);
		continueResponse.Type.Should().Be(ExpectedInputType.Continue);
		var revealingPlayerId = expectedSelectablePlayerIds[0];
		var revealResponse = recoveredWindow.CreatePublicSelfRevealResponse(
			revealingPlayerId);
		revealResponse.InstructionId.Should().Be(window.InstructionId);
		revealResponse.Type.Should().Be(ExpectedInputType.PlayerSelection);
		revealResponse.SelectedPlayerIds.Should().Equal(revealingPlayerId);
		var stale = () => recoveredService.ProcessInstruction(
			recoveredId,
			staleVoteResponse);
		stale.Should().Throw<InvalidOperationException>()
			.WithMessage("*pending Moderator Instruction*");
		recoveredService.GetCurrentInstruction(recoveredId)!.InstructionId
			.Should().Be(window.InstructionId);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void PublicSelfReveal_CommitsAtomicIdentityAndSpend_ThenRecoversPrivateCardRecord(
		bool submitContradictions)
	{
		var builder = GameTestBuilder.Create()
			.WithPlayers(6)
			.WithRoles(
				MainRoleType.SimpleWerewolf,
				MainRoleType.DevotedServant,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager);
		builder.StartGame();
		builder.ConfirmGameStart();
		var players = builder.GetGameState()!.GetPlayers().ToArray();
		var werewolf = players[0];
		var dawnVictim = players[5];
		var voteTarget = players[2];
		var servant = players[1];
		builder.CompleteNightPhase([werewolf.Id], dawnVictim.Id);
		builder.CompleteDawnPhase(new()
		{
			[dawnVictim.Id] = MainRoleType.SimpleVillager
		});
		var debate = builder.GetCurrentInstruction()
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		var vote = builder.Process(debate.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<SelectPlayersInstruction>().Subject;
		var window = builder.Process(vote.CreateResponse([voteTarget.Id]))
			.ModeratorInstruction.Should()
			.BeOfType<DevotedServantVoteWindowInstruction>().Subject;
		if (submitContradictions)
		{
			AssertRejectedWithoutMutation(builder, new ModeratorResponse
			{
				InstructionId = window.InstructionId,
				Type = ExpectedInputType.PlayerSelection,
				SelectedPlayerIds = ImmutableHashSet.Create(werewolf.Id)
			});
		}

		var acquiredCard = builder.Process(
				window.CreatePublicSelfRevealResponse(servant.Id))
			.ModeratorInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;

		acquiredCard.Semantic.Should().Be(
			ModeratorInstructionSemantic.RecordDevotedServantAcquiredCard);
		acquiredCard.PlayersForAssignment.Should().Equal(voteTarget.Id);
		acquiredCard.AffectedPlayerIds.Should().Equal(
			servant.Id,
			voteTarget.Id);
		servant.State.CurrentRole.Should().Be(MainRoleType.DevotedServant);
		servant.State.ModeratorKnownRole.Should().Be(
			MainRoleType.DevotedServant);
		servant.State.PubliclyRevealedRole.Should().Be(
			MainRoleType.DevotedServant);
		servant.State.PhysicalCharacterCardRole.Should().Be(
			MainRoleType.DevotedServant);
		voteTarget.State.Health.Should().Be(PlayerHealth.Alive);
		voteTarget.State.PubliclyRevealedRole.Should().BeNull();
		builder.GetGameState()!.GameHistoryLog
			.OfType<RoleIdentificationLogEntry>()
			.Should().NotContain(entry =>
				entry.Role == MainRoleType.DevotedServant);
		builder.GetGameState()!.GameHistoryLog
			.OfType<DevotedServantPublicSelfRevealCommittedLogEntry>()
			.Should().ContainSingle(entry =>
				entry.ActingPlayerId == servant.Id &&
				entry.VoteTargetId == voteTarget.Id);

		var possible = builder.GameService.GetPossibleRoles(builder.GameId, voteTarget.Id);
		possible.Should().Equal(Enumerable.Repeat(MainRoleType.SimpleVillager, 3));
		acquiredCard.SelectableRolesForPlayers[voteTarget.Id].Should().Equal(possible);
		acquiredCard.PublicAnnouncement.Should().BeNull();
		var beforeCards = builder.GetGameState()!.GetModeratorPhysicalCharacterCards()
			.Select(state => state.Card).ToArray();
		if (submitContradictions)
		{
			AssertRejectedWithoutMutation(builder, new ModeratorResponse
			{
				InstructionId = acquiredCard.InstructionId,
				Type = ExpectedInputType.AssignPlayerRoles,
				AssignedPlayerRoles = new Dictionary<Guid, MainRoleType>
				{
					[voteTarget.Id] = MainRoleType.SimpleWerewolf
				}
			});
		}

		var recoveredService = new GameService();
		var recoveredId = recoveredService.RehydrateSession(
			builder.SerializeSession());
		var recoveredInstruction = recoveredService
			.GetCurrentInstruction(recoveredId)
			.Should().BeOfType<AssignRolesInstruction>().Subject;
		recoveredInstruction.InstructionId.Should().Be(
			acquiredCard.InstructionId);
		recoveredInstruction.Semantic.Should().Be(
			ModeratorInstructionSemantic.RecordDevotedServantAcquiredCard);
		recoveredInstruction.SelectableRolesForPlayers[voteTarget.Id].Should().Equal(possible);
		var legal = recoveredInstruction.CreateResponse(new()
		{
			[voteTarget.Id] = MainRoleType.SimpleVillager
		});
		var announcement = recoveredService.ProcessInstruction(recoveredId, legal)
			.ModeratorInstruction.Should().BeOfType<ConfirmationInstruction>().Subject;
		announcement.Semantic.Should().Be(
			ModeratorInstructionSemantic.AnnounceDayElimination);
		var recovered = recoveredService.GetGameStateView(recoveredId)!;
		recovered.GameHistoryLog
			.OfType<DevotedServantPublicSelfRevealCommittedLogEntry>()
			.Should().ContainSingle();
		recovered.GameHistoryLog.OfType<DevotedServantRoleTakenCommittedLogEntry>()
			.Should().ContainSingle(entry =>
				entry.ActingPlayerId == servant.Id && entry.VoteTargetId == voteTarget.Id);
		recovered.GameHistoryLog.OfType<EliminationCascadeBatchResolvedLogEntry>()
			.SelectMany(entry => entry.CommittedEliminations)
			.Should().ContainSingle(entry => entry.PlayerId == voteTarget.Id);
		recovered.GetPlayer(voteTarget.Id).State.Health.Should().Be(PlayerHealth.Dead);
		recovered.GetPlayer(voteTarget.Id).State.PubliclyRevealedRole.Should().BeNull();
		var holder = recovered.GetPlayer(servant.Id);
		holder.State.CurrentRole.Should().Be(MainRoleType.SimpleVillager);
		holder.State.PubliclyRevealedRole.Should().Be(MainRoleType.DevotedServant);
		var cards = recovered.GetModeratorPhysicalCharacterCards();
		cards.Select(state => state.Card).Should().BeEquivalentTo(beforeCards);
		cards.Should().ContainSingle(state =>
			state.Zone == PhysicalCharacterCardZone.Discarded &&
			state.Card.PrintedRole == MainRoleType.DevotedServant);
		cards.Should().ContainSingle(state =>
			state.OwnerPlayerId == servant.Id &&
			state.Card.PrintedRole == MainRoleType.SimpleVillager);
		recoveredService.ProcessInstruction(recoveredId, announcement.CreateResponse())
			.ModeratorInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.StartNight);
	}

	[Fact]
	public void AcquiredCard_RejectsStaleClaimOnLastCopyAndAcceptsRemainingRole()
	{
		var (builder, players) = CreateDayOneScenario(
			MainRoleType.SimpleWerewolf,
			MainRoleType.DevotedServant,
			MainRoleType.VillageIdiot,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager);
		var target = players[2];
		var servant = players[3];
		var window = OpenWindow(builder, target.Id);
		var acquired = builder.Process(window.CreatePublicSelfRevealResponse(servant.Id))
			.ModeratorInstruction.Should().BeOfType<AssignRolesInstruction>().Subject;
		acquired.SelectableRolesForPlayers[target.Id].Should().BeEquivalentTo(new[]
		{
			MainRoleType.VillageIdiot, MainRoleType.SimpleVillager, MainRoleType.SimpleVillager
		});
		var stale = acquired.CreateResponse(new() { [target.Id] = MainRoleType.VillageIdiot });
		builder.ArrangeKnownRole(players[4].Id, MainRoleType.VillageIdiot);
		builder.GameService.GetPossibleRoles(builder.GameId, target.Id)
			.Should().Equal(MainRoleType.SimpleVillager, MainRoleType.SimpleVillager);

		AssertRejectedWithoutMutation(builder, stale);

		builder.Process(acquired.CreateResponse(new() { [target.Id] = MainRoleType.SimpleVillager }))
			.IsSuccess.Should().BeTrue();
		servant.State.CurrentRole.Should().Be(MainRoleType.SimpleVillager);
		target.State.Health.Should().Be(PlayerHealth.Dead);
	}

	[Fact]
	public void SelfReveal_WithNoPossibleTargetCard_DoesNotSpendOrRevealTheServant()
	{
		var (builder, players) = CreateDayOneScenario(
			MainRoleType.SimpleWerewolf,
			MainRoleType.DevotedServant,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager);
		var target = players[0];
		var servant = players[3];
		builder.ArrangeKnownRole(players[4].Id, MainRoleType.SimpleWerewolf);
		var window = OpenWindow(builder, target.Id);
		builder.GameService.GetPossibleRoles(builder.GameId, target.Id).Should().BeEmpty();

		AssertRejectedWithoutMutation(builder, window.CreatePublicSelfRevealResponse(servant.Id));
		servant.State.PubliclyRevealedRole.Should().BeNull();
	}

	[Fact]
	public void KnownRoleWithoutBoundCard_AcquiredCardInstructionOffersOnlyKnownRole()
	{
		var (_, target, _, acquiredCard) =
			CreateKnownRoleTakeScenario(MainRoleType.Seer);

		target.State.PhysicalCharacterCardId.Should().BeNull();
		acquiredCard.PlayersForAssignment.Should().Equal(target.Id);
		acquiredCard.SelectableRolesForPlayers[target.Id].Should().ContainSingle()
			.Which.Should().Be(MainRoleType.Seer);
	}

	[Fact]
	public void ConflictingTakeAgainstKnownRoleWithoutBoundCard_IsRejectedWithoutMutation()
	{
		var (builder, target, servant, _) =
			CreateKnownRoleTakeScenario(MainRoleType.Seer);
		var session = (GameSession)builder.GetGameState()!;
		var servantBefore = CapturePlayerState(servant);
		var targetBefore = CapturePlayerState(target);
		var historyBefore = session.GameHistoryLog.ToArray();
		var cardsBefore = session.GetModeratorPhysicalCharacterCards().ToArray();
		var conflictingRequest =
			PermanentRoleSwapRules.CreateDevotedServantRoleTakeRequest(
				session,
				servant.Id,
				target.Id,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager);

		session.TryCommitDevotedServantRoleTake(conflictingRequest)
			.Should().BeFalse();

		CapturePlayerState(servant).Should().BeEquivalentTo(servantBefore);
		CapturePlayerState(target).Should().BeEquivalentTo(targetBefore);
		session.GameHistoryLog.Should().Equal(historyBefore);
		session.GetModeratorPhysicalCharacterCards().Should().Equal(cardsBefore);
		session.GameHistoryLog
			.OfType<DevotedServantRoleTakenCommittedLogEntry>()
			.Should().BeEmpty();
	}

	[Fact]
	public void AcquiredCardRecord_TransfersPrivatelyAndEliminatesTargetWithoutItsRoleBehavior()
	{
		var builder = GameTestBuilder.Create()
			.WithPlayers(6)
			.WithRoles(
				MainRoleType.SimpleWerewolf,
				MainRoleType.DevotedServant,
				MainRoleType.VillageIdiot,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager);
		builder.StartGame();
		var players = builder.GetGameState()!.GetPlayers().ToArray();
		var werewolf = players[0];
		var dawnVictim = players[1];
		var voteTarget = players[2];
		var servant = players[3];
		builder.ArrangeKnownPhysicalRole(
			voteTarget.Id,
			MainRoleType.VillageIdiot);
		var targetCardId = voteTarget.State.PhysicalCharacterCardId!.Value;
		builder.ConfirmGameStart();
		builder.CompleteNightPhase([werewolf.Id], dawnVictim.Id);
		builder.CompleteDawnPhase(new()
		{
			[dawnVictim.Id] = MainRoleType.SimpleVillager
		});
		var debate = builder.GetCurrentInstruction()
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		var vote = builder.Process(debate.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<SelectPlayersInstruction>().Subject;
		var window = builder.Process(vote.CreateResponse([voteTarget.Id]))
			.ModeratorInstruction.Should()
			.BeOfType<DevotedServantVoteWindowInstruction>().Subject;
		var acquiredCard = builder.Process(
				window.CreatePublicSelfRevealResponse(servant.Id))
			.ModeratorInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;
		var servantCardId = servant.State.PhysicalCharacterCardId!.Value;

		var announcement = builder.Process(acquiredCard.CreateResponse(new()
			{
				[voteTarget.Id] = MainRoleType.VillageIdiot
			}))
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;

		announcement.Semantic.Should().Be(
			ModeratorInstructionSemantic.AnnounceDayElimination);
		voteTarget.State.Health.Should().Be(PlayerHealth.Dead);
		voteTarget.State.CurrentRole.Should().BeNull();
		voteTarget.State.PhysicalCharacterCardId.Should().BeNull();
		servant.State.CurrentRole.Should().Be(MainRoleType.VillageIdiot);
		servant.State.ModeratorKnownRole.Should().Be(
			MainRoleType.VillageIdiot);
		servant.State.PubliclyRevealedRole.Should().Be(
			MainRoleType.DevotedServant);
		servant.State.PhysicalCharacterCardRole.Should().Be(
			MainRoleType.VillageIdiot);
		var cardStates = builder.GetGameState()!
			.GetModeratorPhysicalCharacterCards();
		cardStates.Single(state => state.Card.Id == servantCardId)
			.Should().Be(new PhysicalCharacterCardState(
				cardStates.Single(state => state.Card.Id == servantCardId).Card,
				PhysicalCharacterCardZone.Discarded,
				OwnerPlayerId: null));
		cardStates.Single(state => state.Card.Id == targetCardId)
			.Zone.Should().Be(PhysicalCharacterCardZone.PlayerOwned);
		cardStates.Single(state => state.Card.Id == targetCardId)
			.OwnerPlayerId.Should().Be(servant.Id);
		builder.GetGameState()!.GameHistoryLog
			.OfType<RoleRevealLogEntry>()
			.Should().NotContain(entry =>
				entry.RevealedRoles.ContainsKey(voteTarget.Id));
		builder.GetGameState()!.GameHistoryLog
			.OfType<VillageIdiotPardonCommittedLogEntry>()
			.Should().BeEmpty();
		var session = builder.GetGameState()!;
		var roleTake = session.GameHistoryLog
			.OfType<DevotedServantRoleTakenCommittedLogEntry>()
			.Should().ContainSingle(entry =>
				entry.ActingPlayerId == servant.Id &&
				entry.VoteTargetId == voteTarget.Id).Subject;
		roleTake.Facts.Should().ContainSingle(fact =>
			fact.PlayerId == servant.Id &&
			fact.Type == FactionFactType.Beneficiary &&
			fact.Faction == Faction.Villager);
		var agentFacts = roleTake.Facts
			.Where(fact => fact.Type == FactionFactType.Agent)
			.ToArray();
		agentFacts.Should().HaveCount(FactionFactFactions.All.Count);
		foreach (var faction in FactionFactFactions.All)
		{
			agentFacts.Should().ContainSingle(fact =>
				fact.PlayerId == servant.Id &&
				fact.Faction == faction &&
				fact.AgentKnowledge == FactionAgentKnowledge.KnownNonAgent);
			session.GetFactionAgentKnowledge(servant.Id, faction).Should().Be(
				FactionAgentKnowledge.KnownNonAgent);
		}
		session.GetFactionBeneficiaryKnowledge(servant.Id).Should().Be(
			FactionBeneficiaryKnowledge.Known(Faction.Villager));
	}

	[Fact]
	public void Continue_ResumesOrdinaryVoteRevealWithoutIdentityCardOrSpendMutation()
	{
		var (builder, players) = CreateDayOneScenario(
			MainRoleType.SimpleWerewolf,
			MainRoleType.DevotedServant,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager);
		var voteTarget = players[2];
		var beforeCards = builder.GetGameState()!
			.GetModeratorPhysicalCharacterCards()
			.ToArray();
		var window = OpenWindow(builder, voteTarget.Id);

		var reveal = builder.Process(window.CreateContinueResponse())
			.ModeratorInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;

		reveal.PlayersForAssignment.Should().Contain(voteTarget.Id);
		builder.GetGameState()!.GameHistoryLog
			.OfType<DevotedServantPublicSelfRevealCommittedLogEntry>()
			.Should().BeEmpty();
		builder.GetGameState()!.GameHistoryLog
			.OfType<DevotedServantRoleTakenCommittedLogEntry>()
			.Should().BeEmpty();
		builder.GetGameState()!.GetModeratorPhysicalCharacterCards()
			.Should().Equal(beforeCards);
		players.Should().OnlyContain(player =>
			player.State.PubliclyRevealedRole != MainRoleType.DevotedServant);
	}

	[Fact]
	public void InvalidStaleTargetAndLoverSelfRevealResponses_AreSideEffectFree()
	{
		var (builder, players) = CreateDayOneScenario(
			MainRoleType.SimpleWerewolf,
			MainRoleType.DevotedServant,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager);
		var voteTarget = players[2];
		var lover = players[3];
		builder.ArrangeStatusEffect(lover.Id, StatusEffectTypes.Lovers);
		builder.ArrangeKnownPhysicalRole(
			players[4].Id,
			MainRoleType.SimpleVillager);
		var window = OpenWindow(builder, voteTarget.Id);
		window.SelectablePlayerIds.Should().NotContain(lover.Id);
		var beforeHistory = builder.GetGameState()!.GameHistoryLog.ToArray();
		var beforeCards = builder.GetGameState()!
			.GetModeratorPhysicalCharacterCards()
			.ToArray();
		var invalidResponses = new[]
		{
			new ModeratorResponse
			{
				InstructionId = Guid.NewGuid(),
				Type = ExpectedInputType.PlayerSelection,
				SelectedPlayerIds = ImmutableHashSet.Create(players[4].Id)
			},
			new ModeratorResponse
			{
				InstructionId = window.InstructionId,
				Type = ExpectedInputType.PlayerSelection,
				SelectedPlayerIds = ImmutableHashSet.Create(players[4].Id)
			},
			new ModeratorResponse
			{
				InstructionId = window.InstructionId,
				Type = ExpectedInputType.PlayerSelection,
				SelectedPlayerIds = ImmutableHashSet.Create(voteTarget.Id)
			},
			new ModeratorResponse
			{
				InstructionId = window.InstructionId,
				Type = ExpectedInputType.PlayerSelection,
				SelectedPlayerIds = ImmutableHashSet.Create(lover.Id)
			}
		};

		foreach (var response in invalidResponses)
		{
			var act = () => builder.Process(response);
			act.Should().Throw<InvalidOperationException>();
			builder.GetCurrentInstruction()!.InstructionId.Should().Be(
				window.InstructionId);
			builder.GetGameState()!.GameHistoryLog.Should().Equal(beforeHistory);
			builder.GetGameState()!.GetModeratorPhysicalCharacterCards()
				.Should().Equal(beforeCards);
		}
	}

	[Fact]
	public void TiedVote_OmitsDevotedServantWindow()
	{
		var (builder, _) = CreateDayOneScenario(
			MainRoleType.SimpleWerewolf,
			MainRoleType.DevotedServant,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager);
		var debate = builder.GetCurrentInstruction()
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		var vote = builder.Process(debate.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<SelectPlayersInstruction>().Subject;

		var afterTie = builder.Process(vote.CreateResponse([]))
			.ModeratorInstruction;

		afterTie.Should().NotBeOfType<DevotedServantVoteWindowInstruction>();
		builder.GetGameState()!.GameHistoryLog
			.OfType<DevotedServantPublicSelfRevealCommittedLogEntry>()
			.Should().BeEmpty();
	}

	[Fact]
	public void DawnElimination_DoesNotOpenWindowOrSpendDevotedServant()
	{
		var builder = GameTestBuilder.Create()
			.WithPlayers(6)
			.WithRoles(
				MainRoleType.SimpleWerewolf,
				MainRoleType.SimpleVillager,
				MainRoleType.DevotedServant,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager);
		builder.StartGame();
		builder.ConfirmGameStart();
		var players = builder.GetGameState()!.GetPlayers().ToArray();

		builder.CompleteNightPhase([players[0].Id], players[1].Id);
		builder.CompleteDawnPhase(new()
		{
			[players[1].Id] = MainRoleType.SimpleVillager
		});

		builder.GetCurrentInstruction().Should()
			.NotBeOfType<DevotedServantVoteWindowInstruction>();
		builder.GetGameState()!.GameHistoryLog
			.OfType<DevotedServantPublicSelfRevealCommittedLogEntry>()
			.Should().BeEmpty();
		builder.GetGameState()!.GameHistoryLog
			.OfType<DevotedServantRoleTakenCommittedLogEntry>()
			.Should().BeEmpty();
		builder.GetGameState()!.GetModeratorPhysicalCharacterCards()
			.Should().ContainSingle(state =>
				state.Card.PrintedRole == MainRoleType.DevotedServant &&
				state.Zone == PhysicalCharacterCardZone.DealPool);
	}

	[Fact]
	public void ScapegoatTieReplacement_OmitsWindowAndFollowingDayRestrictionSurvivesSwap()
	{
		var builder = GameTestBuilder.Create()
			.WithPlayers(8)
			.WithRoles(
				MainRoleType.SimpleWerewolf,
				MainRoleType.Scapegoat,
				MainRoleType.DevotedServant,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager);
		builder.StartGame();
		var players = builder.GetGameState()!.GetPlayers().ToArray();
		var scapegoat = players[1];
		var servant = players[2];
		var voteTarget = players[3];
		builder.ArrangeKnownPhysicalRole(scapegoat.Id, MainRoleType.Scapegoat);
		builder.ConfirmGameStart();
		builder.CompleteNightPhase([players[0].Id], players[7].Id);
		builder.CompleteDawnPhase(new()
		{
			[players[7].Id] = MainRoleType.SimpleVillager
		});
		var debate = builder.GetCurrentInstruction()
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		var firstVote = builder.Process(debate.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<SelectPlayersInstruction>().Subject;

		var scapegoatReveal = builder.Process(firstVote.CreateResponse([]))
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;

		scapegoatReveal.Semantic.Should().Be(
			ModeratorInstructionSemantic.RevealScapegoatForTie);
		var voterChoice = builder.Process(scapegoatReveal.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<SelectPlayersInstruction>().Subject;
		voterChoice.Semantic.Should().Be(
			ModeratorInstructionSemantic.SelectScapegoatPermittedVoters);
		var restrictionAnnouncement = builder.Process(
				voterChoice.CreateResponse([servant.Id]))
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		_ = builder.Process(restrictionAnnouncement.CreateResponse());
		builder.GetGameState()!.GameHistoryLog
			.OfType<DevotedServantPublicSelfRevealCommittedLogEntry>()
			.Should().BeEmpty();

		builder.ConfirmNightStart();
		_ = builder.CompleteWerewolfNightActionSubsequentNight(players[5].Id);
		var nightEnd = builder.GetCurrentInstruction()
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		_ = builder.Process(nightEnd.CreateResponse());
		builder.CompleteDawnPhase(new()
		{
			[players[5].Id] = MainRoleType.SimpleVillager
		});
		var activeBefore = DayVoteRules.GetActiveVoterEligibilityRestriction(
			builder.GetGameState()!);
		activeBefore.Should().NotBeNull();
		activeBefore!.PermittedVoterIds.Should().Equal(servant.Id);

		var window = OpenWindow(builder, voteTarget.Id);
		var acquired = builder.Process(
				window.CreatePublicSelfRevealResponse(servant.Id))
			.ModeratorInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;
		_ = builder.Process(acquired.CreateResponse(new()
		{
			[voteTarget.Id] = MainRoleType.SimpleVillager
		}));

		var session = builder.GetGameState()!;
		var transaction = session.GameHistoryLog
			.OfType<DevotedServantRoleTakenCommittedLogEntry>()
			.Should().ContainSingle().Subject;
		transaction.Policy.Restrictions.Should().Be(
			PermanentRoleSwapDisposition.Preserve);
		transaction.StateChanges.RestrictionScopeIdsToClear.Should().BeEmpty();
		DayVoteRules.GetActiveVoterEligibilityRestriction(session)
			.Should().Be(activeBefore);
		session.GameHistoryLog
			.OfType<VoterEligibilityRestrictionExpiredLogEntry>()
			.Should().BeEmpty();
	}

	[Fact]
	public void AlreadyPublicVoteTarget_OmitsDevotedServantWindow()
	{
		var (builder, players) = CreateDayOneScenario(
			MainRoleType.SimpleWerewolf,
			MainRoleType.DevotedServant,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager);
		var voteTarget = players[2];
		builder.ArrangeKnownPhysicalRole(voteTarget.Id, MainRoleType.SimpleVillager)
			.ArrangePubliclyRevealedRole(
				voteTarget.Id,
				MainRoleType.SimpleVillager);

		var afterVote = SubmitVote(builder, voteTarget.Id).ModeratorInstruction;

		afterVote.Should().NotBeOfType<DevotedServantVoteWindowInstruction>();
		builder.GetGameState()!.GameHistoryLog
			.OfType<DevotedServantPublicSelfRevealCommittedLogEntry>()
			.Should().BeEmpty();
	}

	[Fact]
	public void SamePrintedCards_BindAnyUnusedMatchWithoutAllocationOrderContract()
	{
		var (builder, players) = CreateDayOneScenario(
			MainRoleType.SimpleWerewolf,
			MainRoleType.DevotedServant,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager);
		var voteTarget = players[2];
		var servant = players[3];
		var unusedMatchingCardIds = builder.GetGameState()!
			.GetModeratorPhysicalCharacterCards()
			.Where(state =>
				state.Zone == PhysicalCharacterCardZone.DealPool &&
				state.Card.PrintedRole == MainRoleType.SimpleVillager)
			.Select(state => state.Card.Id)
			.ToHashSet();
		var window = OpenWindow(builder, voteTarget.Id);
		var acquired = builder.Process(
				window.CreatePublicSelfRevealResponse(servant.Id))
			.ModeratorInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;

		_ = builder.Process(acquired.CreateResponse(new()
		{
			[voteTarget.Id] = MainRoleType.SimpleVillager
		}));

		servant.State.PhysicalCharacterCardId.Should().NotBeNull();
		unusedMatchingCardIds.Should().Contain(
			servant.State.PhysicalCharacterCardId!.Value);
		servant.State.PhysicalCharacterCardRole.Should().Be(
			MainRoleType.SimpleVillager);
		voteTarget.State.PhysicalCharacterCardId.Should().BeNull();
	}

	[Fact]
	public void SuccessfulSwap_ClearsNamedOldIdentityStateAndRecoversExactlyOnce()
	{
		var (builder, players) = CreateDayOneScenario(
			MainRoleType.SimpleWerewolf,
			MainRoleType.DevotedServant,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager);
		var voteTarget = players[2];
		var servant = players[3];
		builder.ArrangeStatusEffect(servant.Id, StatusEffectTypes.Charmed)
			.ArrangeStatusEffect(servant.Id, StatusEffectTypes.Sheriff)
			.ArrangeStatusEffect(servant.Id, StatusEffectTypes.TownCrier)
			.ArrangeStatusEffect(
				servant.Id,
				StatusEffectTypes.LycanthropyInfection)
			.ArrangeVotingRight(servant.Id, hasVotingRight: false);
		var infectedBoundary = new FactionFactEffectiveBoundary(
			builder.GetGameState()!.TurnNumber,
			builder.GetGameState()!.GetCurrentPhase(),
			builder.GetGameState()!.GameHistoryLog.Count());
		builder.ArrangeExplicitFactionTransition(
			"test-infected-devoted-servant",
			FactionFact.Beneficiary(
				servant.Id,
				Faction.Werewolf,
				infectedBoundary),
			FactionFact.Agent(
				servant.Id,
				Faction.Werewolf,
				FactionAgentKnowledge.KnownAgent,
				infectedBoundary));
		builder.GetGameState()!.GetFactionBeneficiaryKnowledge(servant.Id)
			.Should().Be(FactionBeneficiaryKnowledge.Known(Faction.Werewolf));
		var window = OpenWindow(builder, voteTarget.Id);
		var acquired = builder.Process(
				window.CreatePublicSelfRevealResponse(servant.Id))
			.ModeratorInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;
		var announcement = builder.Process(acquired.CreateResponse(new()
		{
			[voteTarget.Id] = MainRoleType.SimpleVillager
		})).ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;

		servant.State.HasStatusEffect(StatusEffectTypes.Charmed).Should().BeFalse();
		servant.State.HasStatusEffect(StatusEffectTypes.Sheriff).Should().BeFalse();
		servant.State.HasStatusEffect(StatusEffectTypes.TownCrier).Should().BeFalse();
		servant.State.HasStatusEffect(StatusEffectTypes.LycanthropyInfection)
			.Should().BeTrue();
		builder.GetGameState()!.GetFactionBeneficiaryKnowledge(servant.Id)
			.Should().Be(FactionBeneficiaryKnowledge.Known(Faction.Werewolf));
		servant.State.HasVotingRight.Should().BeFalse();
		servant.State.DurableVotingPower.Should().Be(0);
		var transaction = builder.GetGameState()!.GameHistoryLog
			.OfType<DevotedServantRoleTakenCommittedLogEntry>()
			.Should().ContainSingle().Subject;
		transaction.StateChanges.StatusEffectsToClear.Should().BeEquivalentTo(new[]
		{
			StatusEffectTypes.Charmed,
			StatusEffectTypes.Sheriff,
			StatusEffectTypes.TownCrier
		});

		var recoveredService = new GameService();
		var recoveredId = recoveredService.RehydrateSession(
			builder.SerializeSession());
		var recovered = recoveredService.GetGameStateView(recoveredId)!;
		var recoveredServant = recovered.GetPlayer(servant.Id);
		var recoveredTarget = recovered.GetPlayer(voteTarget.Id);
		var recoveredAnnouncement = recoveredService
			.GetCurrentInstruction(recoveredId)
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		recoveredAnnouncement.InstructionId.Should().Be(
			announcement.InstructionId);
		recoveredServant.State.CurrentRole.Should().Be(MainRoleType.SimpleVillager);
		recoveredServant.State.PubliclyRevealedRole.Should().Be(
			MainRoleType.DevotedServant);
		recoveredServant.State.HasStatusEffect(
			StatusEffectTypes.LycanthropyInfection).Should().BeTrue();
		recovered.GetFactionBeneficiaryKnowledge(servant.Id).Should().Be(
			FactionBeneficiaryKnowledge.Known(Faction.Werewolf));
		recoveredServant.State.HasVotingRight.Should().BeFalse();
		recoveredServant.State.DurableVotingPower.Should().Be(0);
		recoveredTarget.State.Health.Should().Be(PlayerHealth.Dead);
		recovered.GameHistoryLog
			.OfType<DevotedServantRoleTakenCommittedLogEntry>()
			.Should().ContainSingle();
	}

	[Fact]
	public void ConsecutiveVote_OpensFreshDevotedServantWindow()
	{
		var (builder, players, firstVote) = CreateSignalledJudgeDayOneVote();
		var firstTarget = players[3];
		var consecutiveTarget = players[4];
		builder.ArrangeKnownPhysicalRole(
				firstTarget.Id,
				MainRoleType.SimpleVillager)
			.ArrangePubliclyRevealedRole(
				firstTarget.Id,
				MainRoleType.SimpleVillager);
		var firstAnnouncement = builder.Process(
				firstVote.CreateResponse([firstTarget.Id]))
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		var consecutiveVote = builder.Process(
				firstAnnouncement.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<SelectPlayersInstruction>().Subject;

		var window = builder.Process(
				consecutiveVote.CreateResponse([consecutiveTarget.Id]))
			.ModeratorInstruction.Should()
			.BeOfType<DevotedServantVoteWindowInstruction>().Subject;

		window.VoteTargetId.Should().Be(consecutiveTarget.Id);
		builder.GetGameState()!.GameHistoryLog
			.OfType<VoteOutcomeReportedLogEntry>()
			.Where(entry => entry.CurrentPhase == GamePhase.Day)
			.Should().HaveCount(2);
	}

	[Theory]
	[InlineData(true, false)]
	[InlineData(false, false)]
	[InlineData(true, true)]
	[InlineData(false, true)]
	public void AcquiredWildChild_DoesNotInheritModelEliminatedByConsecutiveVoteOrNextNight(
		bool sisterAIsModel,
		bool recoverAfterTransfer)
	{
		var builder = GameTestBuilder.Create()
			.WithPlayers(7)
			.WithRoles(
				MainRoleType.SimpleWerewolf,
				MainRoleType.DevotedServant,
				MainRoleType.WildChild,
				MainRoleType.StutteringJudge,
				MainRoleType.TwoSisters,
				MainRoleType.SimpleVillager,
				MainRoleType.TwoSisters);
		builder.StartGame();
		builder.ConfirmGameStart();
		var players = builder.GetGameState()!.GetPlayers().ToArray();
		var wolf = players[0].Id;
		var servant = players[1].Id;
		var child = players[2].Id;
		var judge = players[3].Id;
		var sisterA = players[4].Id;
		var victim = players[5].Id;
		var sisterB = players[6].Id;

		var identifyJudge = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			builder.ConfirmNightStart());
		var setup = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.Process(identifyJudge.CreateResponse([judge])));
		var identifySisters = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			builder.Process(setup.CreateResponse()));
		var recognition = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.Process(identifySisters.CreateResponse([sisterA, sisterB])));
		var sistersSleep = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.Process(recognition.CreateResponse()));
		var identifyChild = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			builder.Process(sistersSleep.CreateResponse()));
		var selectModel = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			builder.Process(identifyChild.CreateResponse([child])));
		selectModel.Semantic.Should().Be(ModeratorInstructionSemantic.SelectWildChildModel);
		var childSleep = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.Process(selectModel.CreateResponse([sisterAIsModel ? sisterA : sisterB])));
		builder.Process(childSleep.CreateResponse()).IsSuccess.Should().BeTrue();
		var finishNight = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.CompleteWerewolfNightAction([wolf], victim));
		builder.Process(finishNight.CreateResponse()).IsSuccess.Should().BeTrue();
		var debate = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.CompleteDawnPhase(new() { [victim] = MainRoleType.SimpleVillager }));

		var conduct = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.Process(debate.CreateResponse()));
		var signal = InstructionAssert.ExpectSuccessWithType<SelectOptionsInstruction>(
			builder.Process(conduct.CreateResponse()));
		signal.Semantic.Should().Be(ModeratorInstructionSemantic.ObserveStutteringJudgeSignal);
		var vote = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			builder.Process(signal.CreateResponse(StutteringJudgeSignalOptionIds.Occurred)));
		var window = InstructionAssert.ExpectSuccessWithType<DevotedServantVoteWindowInstruction>(
			builder.Process(vote.CreateResponse([child])));
		var take = InstructionAssert.ExpectSuccessWithType<AssignRolesInstruction>(
			builder.Process(window.CreatePublicSelfRevealResponse(servant)));
		var announcement = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.Process(take.CreateResponse(new() { [child] = MainRoleType.WildChild })));
		announcement.Semantic.Should().Be(ModeratorInstructionSemantic.AnnounceDayElimination);

		if (recoverAfterTransfer)
		{
			var service = new GameService();
			var id = service.RehydrateSession(builder.SerializeSession());
			builder = GameTestBuilder.ForExistingGame(service, id);
			var recovered = InstructionAssert.ExpectType<ConfirmationInstruction>(
				builder.GetCurrentInstruction());
			recovered.InstructionId.Should().Be(announcement.InstructionId);
			recovered.Semantic.Should().Be(announcement.Semantic);
			announcement = recovered;
		}

		var consecutive = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			builder.Process(announcement.CreateResponse()));
		var sisterReveal = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.Process(consecutive.CreateResponse([sisterA])));
		sisterReveal.Semantic.Should().Be(ModeratorInstructionSemantic.AssignDayVoteTargetRole);
		var elimination = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.Process(sisterReveal.CreateResponse()));
		elimination.Semantic.Should().Be(ModeratorInstructionSemantic.AnnounceDayElimination);
		var session = builder.GetGameState()!;
		AssertAcquiredWildChildHasNoModelEffect(session, servant);
		var afterVote = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.Process(elimination.CreateResponse()));

		session.GameHistoryLog.OfType<DevotedServantPublicSelfRevealCommittedLogEntry>()
			.Should().ContainSingle(entry =>
				entry.ActingPlayerId == servant && entry.VoteTargetId == child);
		session.GameHistoryLog.OfType<VoteOutcomeReportedLogEntry>()
			.Select(entry => entry.ReportedOutcomePlayerId).Should().Equal(child, sisterA);
		session.GameHistoryLog.OfType<PlayerEliminatedLogEntry>()
			.Select(entry => entry.PlayerId).Should().Equal(victim, child, sisterA);
		session.GetPlayers().Where(player => player.State.Health == PlayerHealth.Alive)
			.Select(player => session.RequireKnownFactionBeneficiary(player.Id))
			.Should().Equal(Faction.Werewolf, Faction.Villager, Faction.Villager, Faction.Villager);
		afterVote.Semantic.Should().Be(ModeratorInstructionSemantic.StartNight);
		session.TurnNumber.Should().Be(2);

		builder.CompleteNightPhase([wolf], sisterB).IsSuccess.Should().BeTrue();
		var nextDay = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.CompleteDawnPhase(new() { [sisterB] = MainRoleType.TwoSisters }));
		nextDay.Semantic.Should().Be(ModeratorInstructionSemantic.StartDayDebate);
		session.GetPlayerState(sisterB).Health.Should().Be(PlayerHealth.Dead);
		AssertAcquiredWildChildHasNoModelEffect(session, servant);
	}

	private static void AssertAcquiredWildChildHasNoModelEffect(
		IGameSession session,
		Guid servant)
	{
		session.GetPlayerState(servant).CurrentRole.Should().Be(MainRoleType.WildChild);
		session.GetFactionBeneficiaryKnowledge(servant).Should().Be(
			FactionBeneficiaryKnowledge.Known(Faction.Villager));
		session.GetFactionAgentKnowledge(servant, Faction.Werewolf).Should().Be(
			FactionAgentKnowledge.KnownNonAgent);
		session.GetPlayerState(servant).HasStatusEffect(StatusEffectTypes.WildChildChanged)
			.Should().BeFalse();
		session.GameHistoryLog.OfType<IFactionFactBatchLogEntry>()
			.Where(entry => entry.Source.Kind == FactionFactSourceKind.ExplicitTransition)
			.SelectMany(entry => entry.Facts)
			.Should().ContainSingle(fact =>
				fact.PlayerId == servant && fact.Type == FactionFactType.Beneficiary)
			.Which.Faction.Should().Be(Faction.Villager);
	}

	[Fact]
	public void AcquiredVillageIdiot_SameDayConsecutiveVote_ShowsHeldCardThenPardons()
	{
		var (builder, servant, consecutiveVote) =
			AcquireRoleBeforeSignalledConsecutiveVote(
				MainRoleType.VillageIdiot);
		var session = builder.GetGameState()!;
		session.GameHistoryLog
			.OfType<VillageIdiotPardonCommittedLogEntry>()
			.Should().BeEmpty("the original Vote Target leaves without a pardon");

		var reveal = builder.Process(
				consecutiveVote.CreateResponse([servant.Id]))
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;

		reveal.Semantic.Should().Be(
			ModeratorInstructionSemantic.AssignDayVoteTargetRole);
		reveal.AffectedPlayerIds.Should().Equal(servant.Id);
		servant.State.HasVotingRight.Should().BeTrue();
		session.GameHistoryLog
			.OfType<VillageIdiotPardonCommittedLogEntry>()
			.Should().BeEmpty();
		AssertRejectedWithoutMutation(
			builder,
			consecutiveVote.CreateResponse([servant.Id]));

		var pardon = builder.Process(reveal.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;

		pardon.Semantic.Should().Be(
			ModeratorInstructionSemantic.AnnounceVillageIdiotPardon);
		var history = session.GameHistoryLog.ToList();
		var pardonIndex = history.FindIndex(entry =>
			entry is VillageIdiotPardonCommittedLogEntry committed &&
			committed.PlayerId == servant.Id);
		pardonIndex.Should().BeGreaterThan(
			IndexOfReveal(history, servant.Id, MainRoleType.VillageIdiot));
		history.OfType<VillageIdiotPardonCommittedLogEntry>()
			.Should().ContainSingle();
		servant.State.Health.Should().Be(PlayerHealth.Alive);
		servant.State.HasVotingRight.Should().BeFalse();
		builder.Process(pardon.CreateResponse()).ModeratorInstruction!
			.Semantic.Should().Be(ModeratorInstructionSemantic.StartNight);
	}

	[Fact]
	public void AcquiredHunter_SameDayConsecutiveVote_ShowsHeldCardThenShoots()
	{
		var (builder, servant, consecutiveVote) =
			AcquireRoleBeforeSignalledConsecutiveVote(MainRoleType.Hunter);
		var session = builder.GetGameState()!;
		var shotTarget = session.GetPlayers().ToArray()[4];

		var reveal = builder.Process(
				consecutiveVote.CreateResponse([servant.Id]))
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		reveal.Semantic.Should().Be(
			ModeratorInstructionSemantic.AssignDayVoteTargetRole);
		reveal.AffectedPlayerIds.Should().Equal(servant.Id);
		var shot = AdvanceConfirmationsUntil<SelectPlayersInstruction>(
			builder,
			reveal.CreateResponse(),
			ModeratorInstructionSemantic.SelectHunterFinalShotTarget);

		shot.AffectedPlayerIds.Should().Equal(servant.Id);
		var shotVictimCard = builder.Process(
				shot.CreateResponse([shotTarget.Id]))
			.ModeratorInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;
		shotVictimCard.SelectableRolesForPlayers.Keys
			.Should().Contain(shotTarget.Id);
		AdvanceConfirmationsUntil<ConfirmationInstruction>(
			builder,
			shotVictimCard.CreateResponse(shotVictimCard.PlayersForAssignment
				.ToDictionary(
					playerId => playerId,
					_ => MainRoleType.SimpleVillager)),
			ModeratorInstructionSemantic.StartNight);

		var history = session.GameHistoryLog.ToList();
		var servantElimination = history.FindIndex(entry =>
			entry is PlayerEliminatedLogEntry elimination &&
			elimination.PlayerId == servant.Id);
		servantElimination.Should().BeGreaterThan(
			IndexOfReveal(history, servant.Id, MainRoleType.Hunter));
		history.OfType<PlayerEliminatedLogEntry>()
			.Where(entry => entry.Reason == EliminationReason.HunterShot)
			.Should().ContainSingle()
			.Which.PlayerId.Should().Be(shotTarget.Id);
		shotTarget.State.Health.Should().Be(PlayerHealth.Dead);
	}

	[Fact]
	public void AcquiredScapegoat_SameDayConsecutiveTie_ShowsHeldCardThenSacrificesAndSelectsVoters()
	{
		var (builder, servant, consecutiveVote) =
			AcquireRoleBeforeSignalledConsecutiveVote(MainRoleType.Scapegoat);
		var session = builder.GetGameState()!;
		var permittedVoter = session.GetPlayers().ToArray()[4];

		var reveal = builder.Process(consecutiveVote.CreateResponse([]))
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		reveal.Semantic.Should().Be(
			ModeratorInstructionSemantic.RevealScapegoatForTie);
		reveal.AffectedPlayerIds.Should().Equal(servant.Id);
		servant.State.Health.Should().Be(PlayerHealth.Alive);
		var voters = AdvanceConfirmationsUntil<SelectPlayersInstruction>(
			builder,
			reveal.CreateResponse(),
			ModeratorInstructionSemantic.SelectScapegoatPermittedVoters);
		AdvanceConfirmationsUntil<ConfirmationInstruction>(
			builder,
			voters.CreateResponse([permittedVoter.Id]),
			ModeratorInstructionSemantic.StartNight);

		var history = session.GameHistoryLog.ToList();
		var sacrifice = history.FindIndex(entry =>
			entry is PlayerEliminatedLogEntry
			{
				Reason: EliminationReason.ScapegoatSacrifice
			} elimination &&
			elimination.PlayerId == servant.Id);
		sacrifice.Should().BeGreaterThan(
			IndexOfReveal(history, servant.Id, MainRoleType.Scapegoat));
		history.OfType<ScapegoatTieReplacementLogEntry>()
			.Should().ContainSingle();
		history.OfType<VoterEligibilityRestrictionCommittedLogEntry>()
			.Should().ContainSingle();
	}

	[Fact]
	public void AcquiredSeer_ActivatesNextNightWithFreshSwapLineage()
	{
		var policy = new RecordingPolicy(RolePowerAvailabilityResult.Allowed);
		var builder = GameTestBuilder.Create()
			.WithRolePowerAvailabilityPolicy(policy)
			.WithPlayers(7)
			.WithRoles(
				MainRoleType.SimpleWerewolf,
				MainRoleType.SimpleVillager,
				MainRoleType.Seer,
				MainRoleType.DevotedServant,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager);
		builder.StartGame();
		var players = builder.GetGameState()!.GetPlayers().ToArray();
		var voteTarget = players[2];
		var servant = players[3];
		builder.ConfirmGameStart();
		builder.CompleteNightPhase(
			[players[0].Id],
			players[1].Id,
			seerId: voteTarget.Id,
			seerTargetId: players[4].Id);
		builder.CompleteDawnPhase(new()
		{
			[players[1].Id] = MainRoleType.SimpleVillager
		});
		voteTarget.State.PhysicalCharacterCardId.Should().BeNull(
			"the printed card remains unbound until the vote observation");
		policy.ObservedAttempts.Should().NotContain(attempt =>
			attempt.SourceRole == MainRoleType.Seer &&
			attempt.ActingPlayer.Id == servant.Id);
		var window = OpenWindow(builder, voteTarget.Id);
		var acquired = builder.Process(
				window.CreatePublicSelfRevealResponse(servant.Id))
			.ModeratorInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;
		var announcement = builder.Process(acquired.CreateResponse(new()
		{
			[voteTarget.Id] = MainRoleType.Seer
		})).ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		var transaction = builder.GetGameState()!.GameHistoryLog
			.OfType<DevotedServantRoleTakenCommittedLogEntry>()
			.Should().ContainSingle().Subject;

		_ = builder.Process(announcement.CreateResponse());
		builder.ConfirmNightStart();
		var seerWake = builder.CompleteWerewolfNightActionSubsequentNight(
			players[4].Id)
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		var selectSeerTarget = builder.Process(seerWake.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<SelectPlayersInstruction>().Subject;

		selectSeerTarget.Semantic.Should().Be(
			ModeratorInstructionSemantic.SelectSeerTarget);
		selectSeerTarget.AffectedPlayerIds.Should().ContainSingle()
			.Which.Should().Be(servant.Id);
		var seerAttempt = policy.ObservedAttempts
			.Where(attempt =>
				attempt.SourceRole == MainRoleType.Seer &&
				attempt.ActingPlayer.Id == servant.Id)
			.Should().ContainSingle().Subject;
		seerAttempt.ActingPlayer.Id.Should().Be(servant.Id);
		seerAttempt.PowerInstance.Id.Should().Be(
			transaction.NewPowerInstanceId);
		seerAttempt.PowerInstance.Id.Should().NotBe(servant.Id);
		seerAttempt.PowerInstance.Origin.Should().Be(
			RolePowerInstanceOrigin.Swapped);
	}

	[Fact]
	public void AcquiredElder_OriginalVoteSuppressesNothingAndResistsOnNextNight()
	{
		var builder = GameTestBuilder.Create()
			.WithPlayers(7)
			.WithRoles(
				MainRoleType.SimpleWerewolf,
				MainRoleType.SimpleVillager,
				MainRoleType.Elder,
				MainRoleType.DevotedServant,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager);
		builder.StartGame();
		var players = builder.GetGameState()!.GetPlayers().ToArray();
		var werewolf = players[0];
		var nightVictim = players[1];
		var elderVoteTarget = players[2];
		var servant = players[3];
		builder.ArrangeKnownPhysicalRole(
			elderVoteTarget.Id,
			MainRoleType.Elder);
		builder.ConfirmGameStart();
		builder.CompleteNightPhase([werewolf.Id], nightVictim.Id);
		builder.CompleteDawnPhase(new()
		{
			[nightVictim.Id] = MainRoleType.SimpleVillager
		});
		var window = OpenWindow(builder, elderVoteTarget.Id);
		var assignment = builder.Process(
				window.CreatePublicSelfRevealResponse(servant.Id))
			.ModeratorInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;
		var announcement = builder.Process(assignment.CreateResponse(new()
			{
				[elderVoteTarget.Id] = MainRoleType.Elder
			}))
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;

		servant.State.CurrentRole.Should().Be(MainRoleType.Elder);
		servant.State.HasStatusEffect(StatusEffectTypes.ElderProtectionLost)
			.Should().BeFalse();
		builder.GetGameState()!.GameHistoryLog
			.OfType<VillagerRolePowerSuppressionCommittedLogEntry>()
			.Should().BeEmpty();
		var elderIdentificationCount = builder.GetGameState()!.GameHistoryLog
			.OfType<RoleIdentificationLogEntry>()
			.Count(entry => entry.Role == MainRoleType.Elder);

		var startNight = builder.Process(announcement.CreateResponse());
		startNight.ModeratorInstruction!.Semantic.Should().Be(
			ModeratorInstructionSemantic.StartNight);
		builder.ConfirmNightStart();
		var finishNight = builder.CompleteWerewolfNightActionSubsequentNight(
			servant.Id).ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		builder.Process(finishNight.CreateResponse()).IsSuccess.Should().BeTrue();

		servant.State.Health.Should().Be(PlayerHealth.Alive);
		servant.State.HasStatusEffect(StatusEffectTypes.ElderProtectionLost)
			.Should().BeTrue();
		builder.GetGameState()!.GameHistoryLog
			.OfType<DawnVictimDeterminedLogEntry>()
			.Should().NotContain(entry => entry.PlayerId == servant.Id);
		builder.GetGameState()!.GameHistoryLog
			.OfType<RoleIdentificationLogEntry>()
			.Count(entry => entry.Role == MainRoleType.Elder)
			.Should().Be(elderIdentificationCount);
		builder.GetGameState()!.GameHistoryLog
			.OfType<VillagerRolePowerSuppressionCommittedLogEntry>()
			.Should().BeEmpty();
	}

	[Fact]
	public void AcquiredAngel_NewHolderKilledOnNightTwoShowsHeldAngelBeforeVictory()
	{
		var builder = GameTestBuilder.Create()
			.WithPlayers(8)
			.WithRoles(
				MainRoleType.SimpleWerewolf,
				MainRoleType.SimpleVillager,
				MainRoleType.Angel,
				MainRoleType.DevotedServant,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager);
		builder.StartGame();
		var players = builder.GetGameState()!.GetPlayers().ToArray();
		var formerAngelHolder = players[2];
		var servant = players[3];
		builder.ArrangeKnownPhysicalRole(
			formerAngelHolder.Id,
			MainRoleType.Angel);
		builder.ConfirmGameStart();
		builder.CompleteNightPhase([players[0].Id], players[1].Id);
		builder.CompleteDawnPhase(new()
		{
			[players[1].Id] = MainRoleType.SimpleVillager
		});
		var window = OpenWindow(builder, formerAngelHolder.Id);
		var acquired = builder.Process(
				window.CreatePublicSelfRevealResponse(servant.Id))
			.ModeratorInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;
		var announcement = builder.Process(acquired.CreateResponse(new()
		{
			[formerAngelHolder.Id] = MainRoleType.Angel
		})).ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;

		servant.State.CurrentRole.Should().Be(MainRoleType.Angel);
		servant.State.PubliclyRevealedRole.Should().Be(
			MainRoleType.DevotedServant);
		formerAngelHolder.State.Health.Should().Be(PlayerHealth.Dead);
		_ = builder.Process(announcement.CreateResponse());
		builder.GetGameState()!.GameHistoryLog
			.OfType<VictoryConditionMetLogEntry>()
			.Should().BeEmpty(
				"the former physical Angel holder no longer qualifies after transfer");

		builder.ConfirmNightStart();
		_ = builder.CompleteWerewolfNightActionSubsequentNight(servant.Id);
		var nightEnd = builder.GetCurrentInstruction()
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		var reveal = builder.Process(nightEnd.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;

		reveal.Semantic.Should().Be(
			ModeratorInstructionSemantic.AssignDawnVictimRoles);
		reveal.AffectedPlayerIds.Should().Equal(servant.Id);
		builder.GetGameState()!.GameHistoryLog.OfType<VictoryConditionMetLogEntry>()
			.Should().BeEmpty("the held card is shown before the victory");
		builder = RestoreFresh(builder);
		_ = builder.Process(reveal.CreateResponse());
		builder = RestoreFresh(builder);

		var session = builder.GetGameState()!;
		servant = session.GetPlayer(servant.Id);
		var history = session.GameHistoryLog.ToList();
		var victory = history.OfType<VictoryConditionMetLogEntry>()
			.Should().ContainSingle().Subject;
		victory.GameResult.Should().Be(
			new SingleFactionGameResult(Faction.Angel));
		victory.VictoryCheckWindow.Should().Be(VictoryCheckWindow.Dawn);
		history.IndexOf(victory).Should().BeGreaterThan(
			IndexOfReveal(history, servant.Id, MainRoleType.Angel));
		history.OfType<DevotedServantPublicSelfRevealCommittedLogEntry>()
			.Should().ContainSingle();
		history.OfType<RoleRevealLogEntry>()
			.Should().NotContain(entry =>
				entry.RevealedRoles.ContainsKey(formerAngelHolder.Id),
				"the original Vote Target is never revealed retroactively");
		servant.State.PubliclyRevealedRole.Should().Be(MainRoleType.Angel);
	}

	[Fact]
	public void AcquiredAngel_AfterNightTwoDawnBehavesAsSimpleVillagerAndShowsPrintedAngelOnDeath()
	{
		var builder = GameTestBuilder.Create()
			.WithPlayers(8)
			.WithRoles(
				MainRoleType.SimpleWerewolf,
				MainRoleType.SimpleVillager,
				MainRoleType.Angel,
				MainRoleType.DevotedServant,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager);
		builder.StartGame();
		var players = builder.GetGameState()!.GetPlayers().ToArray();
		var expiredAngelHolder = players[2];
		var servant = players[3];
		builder.ArrangeKnownPhysicalRole(
			expiredAngelHolder.Id,
			MainRoleType.Angel);
		builder.ConfirmGameStart();
		builder.CompleteNightPhase([players[0].Id], players[1].Id);
		builder.CompleteDawnPhase(new()
		{
			[players[1].Id] = MainRoleType.SimpleVillager
		});
		_ = builder.CompleteDayPhaseWithTie();
		builder.ConfirmNightStart();
		_ = builder.CompleteWerewolfNightActionSubsequentNight(players[4].Id);
		var nightEnd = builder.GetCurrentInstruction()
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		_ = builder.Process(nightEnd.CreateResponse());
		builder.CompleteDawnPhase(new()
		{
			[players[4].Id] = MainRoleType.SimpleVillager
		});
		expiredAngelHolder.State.CurrentRole.Should().Be(
			MainRoleType.SimpleVillager);

		var window = OpenWindow(builder, expiredAngelHolder.Id);
		var acquired = builder.Process(
				window.CreatePublicSelfRevealResponse(servant.Id))
			.ModeratorInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;
		acquired.SelectableRolesForPlayers[expiredAngelHolder.Id]
			.Should().ContainSingle()
			.Which.Should().Be(MainRoleType.Angel);
		var announcement = builder.Process(acquired.CreateResponse(new()
		{
			[expiredAngelHolder.Id] = MainRoleType.Angel
		})).ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		_ = builder.Process(announcement.CreateResponse());

		servant.State.PhysicalCharacterCardRole.Should().Be(MainRoleType.Angel);
		servant.State.CurrentRole.Should().Be(MainRoleType.SimpleVillager);
		servant.State.ModeratorKnownRole.Should().Be(
			MainRoleType.SimpleVillager);
		servant.State.PubliclyRevealedRole.Should().Be(
			MainRoleType.DevotedServant);
		builder.GetGameState()!.GameHistoryLog
			.OfType<VictoryConditionMetLogEntry>()
			.Should().BeEmpty();
		builder.GetGameState()!.GameHistoryLog.OfType<RoleRevealLogEntry>()
			.Should().NotContain(entry =>
				entry.RevealedRoles.GetValueOrDefault(servant.Id) ==
				MainRoleType.Angel);

		builder.ConfirmNightStart();
		_ = builder.CompleteWerewolfNightActionSubsequentNight(servant.Id);
		var laterNightEnd = builder.GetCurrentInstruction()
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		var reveal = builder.Process(laterNightEnd.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		reveal.Semantic.Should().Be(
			ModeratorInstructionSemantic.AssignDawnVictimRoles);
		reveal.AffectedPlayerIds.Should().Equal(servant.Id);
		_ = builder.Process(reveal.CreateResponse());

		var history = builder.GetGameState()!.GameHistoryLog.ToList();
		history.FindIndex(entry =>
				entry is PlayerEliminatedLogEntry elimination &&
				elimination.PlayerId == servant.Id)
			.Should().BeGreaterThan(
				IndexOfReveal(history, servant.Id, MainRoleType.Angel));
		history.OfType<VictoryConditionMetLogEntry>().Should().BeEmpty(
			"an expired printed Angel keeps Villager mechanics");
		servant.State.PubliclyRevealedRole.Should().Be(MainRoleType.Angel);
		servant.State.CurrentRole.Should().Be(MainRoleType.SimpleVillager);
		servant.State.Health.Should().Be(PlayerHealth.Dead);
	}

	[Fact]
	public void AcquiredCard_LaterDawnDeath_AsksForHeldCardBeforeElimination()
	{
		var (builder, players) = CreateDayOneScenario(
			MainRoleType.SimpleWerewolf,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.DevotedServant,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager);
		var target = players[2];
		var servant = players[3];
		var announcement = TakeCard(
			builder,
			target.Id,
			servant.Id,
			MainRoleType.SimpleVillager);
		_ = builder.Process(announcement.CreateResponse());
		builder.ConfirmNightStart();
		_ = builder.CompleteWerewolfNightActionSubsequentNight(servant.Id);
		var nightEnd = builder.GetCurrentInstruction()
			.Should().BeOfType<ConfirmationInstruction>().Subject;

		var reveal = builder.Process(nightEnd.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;

		reveal.Semantic.Should().Be(
			ModeratorInstructionSemantic.AssignDawnVictimRoles);
		reveal.AffectedPlayerIds.Should().Equal(servant.Id);
		servant.State.Health.Should().Be(PlayerHealth.Alive);
		var session = builder.GetGameState()!;
		session.GameHistoryLog.OfType<RoleRevealLogEntry>()
			.Should().NotContain(entry =>
				entry.RevealedRoles.ContainsKey(servant.Id));

		var next = builder.Process(reveal.CreateResponse()).ModeratorInstruction!;

		next.Semantic.Should().Be(ModeratorInstructionSemantic.StartDayDebate);
		var history = session.GameHistoryLog.ToList();
		var revealIndex = history.FindIndex(entry =>
			entry is RoleRevealLogEntry revealEntry &&
			revealEntry.RevealedRoles.GetValueOrDefault(servant.Id) ==
				MainRoleType.SimpleVillager);
		var eliminationIndex = history.FindIndex(entry =>
			entry is PlayerEliminatedLogEntry elimination &&
			elimination.PlayerId == servant.Id);
		revealIndex.Should().BeGreaterThan(-1);
		eliminationIndex.Should().BeGreaterThan(revealIndex);
		history.OfType<DevotedServantPublicSelfRevealCommittedLogEntry>()
			.Should().ContainSingle()
			.Which.ActingPlayerId.Should().Be(servant.Id);
		history.OfType<RoleRevealLogEntry>()
			.Should().NotContain(entry =>
				entry.RevealedRoles.ContainsKey(target.Id));
		servant.State.PubliclyRevealedRole.Should().Be(
			MainRoleType.SimpleVillager);
		servant.State.Health.Should().Be(PlayerHealth.Dead);
	}

	[Theory]
	[InlineData(MainRoleType.VillageIdiot)]
	[InlineData(MainRoleType.Hunter)]
	[InlineData(MainRoleType.Scapegoat)]
	public void AcquiredDayPower_FreshServiceAtEveryCheckpoint_MatchesUninterruptedPlay(
		MainRoleType acquiredRole)
	{
		var uninterrupted = PlayAcquiredDayPower(acquiredRole, restore: false);
		var restored = PlayAcquiredDayPower(acquiredRole, restore: true);

		restored.Should().Equal(uninterrupted);
	}

	[Fact]
	public void AcquiredVillageIdiot_LaterDayVote_ShowsHeldCardThenPardonsAndLaterEliminationDoesNotAskAgain()
	{
		var (builder, players) = CreateDayOneScenario(
			MainRoleType.SimpleWerewolf,
			MainRoleType.SimpleVillager,
			MainRoleType.VillageIdiot,
			MainRoleType.DevotedServant,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager);
		var (target, servant) = (players[2], players[3]);
		builder.ArrangeKnownPhysicalRole(target.Id, MainRoleType.VillageIdiot);
		var announcement = TakeCard(
			builder, target.Id, servant.Id, MainRoleType.VillageIdiot);
		_ = builder.Process(announcement.CreateResponse());
		builder.GetGameState()!.GameHistoryLog
			.OfType<VillageIdiotPardonCommittedLogEntry>()
			.Should().BeEmpty();
		PlayNight(builder, players[4].Id);

		var reveal = SubmitVote(builder, servant.Id).ModeratorInstruction
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		reveal.Semantic.Should().Be(
			ModeratorInstructionSemantic.AssignDayVoteTargetRole);
		reveal.AffectedPlayerIds.Should().Equal(servant.Id);
		var pardon = builder.Process(reveal.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		pardon.Semantic.Should().Be(
			ModeratorInstructionSemantic.AnnounceVillageIdiotPardon);
		servant.State.Health.Should().Be(PlayerHealth.Alive);
		servant.State.HasVotingRight.Should().BeFalse();
		_ = builder.Process(pardon.CreateResponse());
		PlayNight(builder, players[5].Id);

		var elimination = SubmitVote(builder, servant.Id).ModeratorInstruction
			.Should().BeOfType<ConfirmationInstruction>().Subject;

		elimination.Semantic.Should().Be(
			ModeratorInstructionSemantic.AnnounceDayElimination);
		servant.State.Health.Should().Be(PlayerHealth.Dead);
		var history = builder.GetGameState()!.GameHistoryLog.ToList();
		IndexOfReveal(history, servant.Id, MainRoleType.VillageIdiot)
			.Should().BeLessThan(history.FindIndex(entry =>
				entry is VillageIdiotPardonCommittedLogEntry));
		history.OfType<VillageIdiotPardonCommittedLogEntry>()
			.Should().ContainSingle();
		history.OfType<RoleRevealLogEntry>().Should().NotContain(entry =>
			entry.RevealedRoles.ContainsKey(target.Id));
	}

	private static void PlayNight(GameTestBuilder builder, Guid victimId)
	{
		builder.ConfirmNightStart();
		_ = builder.CompleteWerewolfNightActionSubsequentNight(victimId);
		var nightEnd = builder.GetCurrentInstruction()
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		_ = builder.Process(nightEnd.CreateResponse());
		builder.CompleteDawnPhase(new()
		{
			[victimId] = MainRoleType.SimpleVillager
		});
	}

	private static IReadOnlyList<string> PlayAcquiredDayPower(
		MainRoleType acquiredRole,
		bool restore)
	{
		var (builder, servant, vote) =
			AcquireRoleBeforeSignalledConsecutiveVote(acquiredRole);
		var servantId = servant.Id;
		var otherId = builder.GetGameState()!.GetPlayers().ToArray()[4].Id;
		var trace = new List<string>();
		if (restore)
		{
			builder = RestoreFresh(builder);
		}

		var response = vote.CreateResponse(
			acquiredRole == MainRoleType.Scapegoat ? [] : [servantId]);
		while (true)
		{
			builder.Process(response).IsSuccess.Should().BeTrue();
			var instruction = builder.GetCurrentInstruction()!;
			trace.Add($"{instruction.GetType().Name}:{instruction.Semantic}");
			if (restore &&
				instruction.Semantic ==
					ModeratorInstructionSemantic.RevealScapegoatForTie)
			{
				// Ordinary play reopens an unaccepted tie reveal at the Vote; see
				// NeverSwappedScapegoat_PendingTieReveal_ReopensAtTheVote.
				builder = RestoreAt(
					builder,
					ModeratorInstructionSemantic.RecordDayVote);
				builder.Process(builder.GetCurrentInstruction()
						.Should().BeOfType<SelectPlayersInstruction>().Subject
						.CreateResponse([]))
					.IsSuccess.Should().BeTrue();
				builder.GetCurrentInstruction()!.Semantic.Should().Be(
					ModeratorInstructionSemantic.RevealScapegoatForTie);
				instruction = builder.GetCurrentInstruction()!;
			}
			else if (restore)
			{
				builder = RestoreFresh(builder);
			}

			if (instruction.Semantic is ModeratorInstructionSemantic.StartNight
				or ModeratorInstructionSemantic.FinishedGame)
			{
				break;
			}

			response = instruction switch
			{
				ConfirmationInstruction confirmation => confirmation.CreateResponse(),
				SelectPlayersInstruction select => select.CreateResponse([otherId]),
				AssignRolesInstruction assign => assign.CreateResponse(
					assign.PlayersForAssignment.ToDictionary(
						playerId => playerId,
						_ => MainRoleType.SimpleVillager)),
				_ => throw new InvalidOperationException(
					$"Unexpected {instruction.Semantic}.")
			};
		}

		var session = builder.GetGameState()!;
		var history = session.GameHistoryLog.ToList();
		_ = IndexOfReveal(history, servantId, acquiredRole);
		trace.AddRange(history.Select(entry => entry.GetType().Name));
		var state = session.GetPlayerState(servantId);
		trace.Add($"{state.PubliclyRevealedRole}/{state.CurrentRole}/{state.Health}/{state.HasVotingRight}");
		return trace;
	}

	[Fact]
	public void NeverSwappedScapegoat_PendingTieReveal_ReopensAtTheVote()
	{
		var (builder, players, firstVote) =
			CreateSignalledJudgeDayOneVote(MainRoleType.Scapegoat);
		builder.ArrangeKnownPhysicalRole(players[3].Id, MainRoleType.Scapegoat);
		var window = builder.Process(firstVote.CreateResponse([players[4].Id]))
			.ModeratorInstruction.Should()
			.BeOfType<DevotedServantVoteWindowInstruction>().Subject;
		var reveal = builder.Process(window.CreateContinueResponse())
			.ModeratorInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;
		var announcement = builder.Process(reveal.CreateResponse(new()
			{
				[players[4].Id] = MainRoleType.SimpleVillager
			}))
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		var consecutiveVote = builder.Process(announcement.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<SelectPlayersInstruction>().Subject;
		builder.Process(consecutiveVote.CreateResponse([])).ModeratorInstruction!
			.Semantic.Should().Be(
				ModeratorInstructionSemantic.RevealScapegoatForTie);

		_ = RestoreAt(builder, ModeratorInstructionSemantic.RecordDayVote);
	}

	private static GameTestBuilder RestoreAt(
		GameTestBuilder builder,
		ModeratorInstructionSemantic semantic)
	{
		var service = new GameService();
		var id = service.RehydrateSession(builder.SerializeSession());
		service.GetCurrentInstruction(id)!.Semantic.Should().Be(semantic);
		return GameTestBuilder.ForExistingGame(service, id);
	}

	private static GameTestBuilder RestoreFresh(GameTestBuilder builder)
	{
		var service = new GameService();
		var id = service.RehydrateSession(builder.SerializeSession());
		service.GetCurrentInstruction(id).Should().BeEquivalentTo(
			builder.GetCurrentInstruction());
		return GameTestBuilder.ForExistingGame(service, id);
	}

	private static int IndexOfReveal(
		IReadOnlyList<GameLogEntryBase> history,
		Guid playerId,
		MainRoleType role)
	{
		var index = history.ToList().FindIndex(entry =>
			entry is RoleRevealLogEntry reveal &&
			reveal.RevealedRoles.TryGetValue(playerId, out var revealed) &&
			revealed == role);
		index.Should().BeGreaterThan(-1);
		history.OfType<RoleRevealLogEntry>()
			.Count(reveal => reveal.RevealedRoles.ContainsKey(playerId))
			.Should().Be(1, "the held card is physically shown once");
		return index;
	}

	private static TInstruction AdvanceConfirmationsUntil<TInstruction>(
		GameTestBuilder builder,
		ModeratorResponse response,
		ModeratorInstructionSemantic semantic)
		where TInstruction : ModeratorInstruction
	{
		var instruction = builder.Process(response).ModeratorInstruction!;
		while (instruction.Semantic != semantic)
		{
			instruction = builder.Process(
					instruction.Should().BeOfType<ConfirmationInstruction>()
						.Subject.CreateResponse())
				.ModeratorInstruction!;
		}

		return instruction.Should().BeOfType<TInstruction>().Subject;
	}

	private static ConfirmationInstruction TakeCard(
		GameTestBuilder builder,
		Guid targetId,
		Guid servantId,
		MainRoleType printedRole)
	{
		var window = OpenWindow(builder, targetId);
		var acquired = builder.Process(
				window.CreatePublicSelfRevealResponse(servantId))
			.ModeratorInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;
		return builder.Process(acquired.CreateResponse(new()
			{
				[targetId] = printedRole
			}))
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
	}

	private static void AssertRejectedWithoutMutation(
		GameTestBuilder builder,
		ModeratorResponse response)
	{
		var session = builder.GetGameState()!;
		var before = session.GameHistoryLog.ToArray();
		var cards = session.GetModeratorPhysicalCharacterCards().ToArray();
		var players = session.GetPlayers().Select(CapturePlayerState).ToArray();
		var checkpoint = builder.SerializeSession();
		var pending = builder.GetCurrentInstruction()!;

		var submit = () => builder.Process(response);
		submit.Should().Throw<InvalidOperationException>();

		builder.GetCurrentInstruction()!.InstructionId.Should().Be(pending.InstructionId);
		session.GameHistoryLog.Should().Equal(before);
		session.GetModeratorPhysicalCharacterCards().Should().Equal(cards);
		session.GetPlayers().Select(CapturePlayerState).Should().BeEquivalentTo(players,
			options => options.WithStrictOrdering());
		builder.SerializeSession().Should().Be(checkpoint);
	}

	private static (GameTestBuilder Builder, IPlayer[] Players)
		CreateDayOneScenario(params MainRoleType[] roles)
	{
		var builder = GameTestBuilder.Create()
			.WithPlayers(roles.Length)
			.WithRoles(roles);
		builder.StartGame();
		builder.ConfirmGameStart();
		var players = builder.GetGameState()!.GetPlayers().ToArray();
		builder.CompleteNightPhase([players[0].Id], players[1].Id);
		builder.CompleteDawnPhase(new()
		{
			[players[1].Id] = MainRoleType.SimpleVillager
		});
		return (builder, players);
	}

	private static ProcessResult SubmitVote(
		GameTestBuilder builder,
		Guid voteTargetId)
	{
		var debate = builder.GetCurrentInstruction()
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		var vote = builder.Process(debate.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<SelectPlayersInstruction>().Subject;
		return builder.Process(vote.CreateResponse([voteTargetId]));
	}

	private static DevotedServantVoteWindowInstruction OpenWindow(
		GameTestBuilder builder,
		Guid voteTargetId) =>
		SubmitVote(builder, voteTargetId)
			.ModeratorInstruction.Should()
			.BeOfType<DevotedServantVoteWindowInstruction>().Subject;

	private static (
		GameTestBuilder Builder,
		IPlayer[] Players,
		SelectPlayersInstruction FirstVote) CreateSignalledJudgeDayOneVote(
		MainRoleType firstAcquiredRole = MainRoleType.SimpleVillager)
	{
		var builder = GameTestBuilder.Create()
			.WithPlayers(7)
			.WithRoles(
				MainRoleType.StutteringJudge,
				MainRoleType.SimpleWerewolf,
				MainRoleType.DevotedServant,
				firstAcquiredRole,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager);
		builder.StartGame();
		var players = builder.GetGameState()!.GetPlayers().ToArray();
		builder.ArrangeKnownRole(players[0].Id, MainRoleType.StutteringJudge);
		builder.ConfirmGameStart();
		var judgeWake = builder.ConfirmNightStart()
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		var judgeSetup = builder.Process(judgeWake.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		_ = builder.Process(judgeSetup.CreateResponse());
		var finishNight = builder.CompleteWerewolfNightAction(
				[players[1].Id],
				players[6].Id)
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		_ = builder.Process(finishNight.CreateResponse());
		builder.CompleteDawnPhase(new()
		{
			[players[6].Id] = MainRoleType.SimpleVillager
		});
		var debate = builder.GetCurrentInstruction()
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		var conductVote = builder.Process(debate.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		var signal = builder.Process(conductVote.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<SelectOptionsInstruction>().Subject;
		var firstVote = builder.Process(signal.CreateResponse(
				StutteringJudgeSignalOptionIds.Occurred))
			.ModeratorInstruction.Should()
			.BeOfType<SelectPlayersInstruction>().Subject;
		return (builder, players, firstVote);
	}

	private static (
		GameTestBuilder Builder,
		IPlayer Target,
		IPlayer Servant,
		AssignRolesInstruction AcquiredCard)
		CreateKnownRoleTakeScenario(MainRoleType knownRole)
	{
		var (builder, players) = CreateDayOneScenario(
			MainRoleType.SimpleWerewolf,
			MainRoleType.DevotedServant,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager);
		var target = players[2];
		var servant = players[3];
		builder.ArrangeKnownRole(target.Id, knownRole);
		var window = OpenWindow(builder, target.Id);
		var acquiredCard = builder.Process(
				window.CreatePublicSelfRevealResponse(servant.Id))
			.ModeratorInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;
		return (builder, target, servant, acquiredCard);
	}

	private static PlayerStateSnapshot CapturePlayerState(IPlayer player) => new(
		player.State.CurrentRole,
		player.State.PhysicalCharacterCardId,
		player.State.PhysicalCharacterCardRole,
		player.State.ModeratorKnownRole,
		player.State.PubliclyRevealedRole,
		player.State.Health,
		player.State.HasVotingRight,
		player.State.DurableVotingPower,
		player.State.GetActiveStatusEffects().Order().ToImmutableArray(),
		player.State.FactionBeneficiary,
		Enum.GetValues<Faction>().ToImmutableDictionary(
			faction => faction,
			player.State.GetFactionAgentKnowledge));

	private static (
		GameTestBuilder Builder,
		IPlayer Servant,
		SelectPlayersInstruction ConsecutiveVote)
		AcquireRoleBeforeSignalledConsecutiveVote(MainRoleType acquiredRole)
	{
		var (builder, players, firstVote) =
			CreateSignalledJudgeDayOneVote(acquiredRole);
		var voteTarget = players[3];
		var servant = players[2];
		builder.ArrangeKnownPhysicalRole(voteTarget.Id, acquiredRole);
		var window = builder.Process(firstVote.CreateResponse([voteTarget.Id]))
			.ModeratorInstruction.Should()
			.BeOfType<DevotedServantVoteWindowInstruction>().Subject;
		var acquired = builder.Process(
				window.CreatePublicSelfRevealResponse(servant.Id))
			.ModeratorInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;
		var firstAnnouncement = builder.Process(acquired.CreateResponse(new()
		{
			[voteTarget.Id] = acquiredRole
		})).ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		var consecutiveVote = builder.Process(
				firstAnnouncement.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<SelectPlayersInstruction>().Subject;
		return (builder, servant, consecutiveVote);
	}

	private sealed class RecordingPolicy(RolePowerAvailabilityResult result)
		: IRolePowerAvailabilityPolicy
	{
		public List<RolePowerAttempt> ObservedAttempts { get; } = [];

		public RolePowerAvailabilityResult Evaluate(RolePowerAttempt attempt)
		{
			ObservedAttempts.Add(attempt);
			return result;
		}
	}

	private sealed record PlayerStateSnapshot(
		MainRoleType? CurrentRole,
		Guid? PhysicalCharacterCardId,
		MainRoleType? PhysicalCharacterCardRole,
		MainRoleType? ModeratorKnownRole,
		MainRoleType? PubliclyRevealedRole,
		PlayerHealth Health,
		bool HasVotingRight,
		int DurableVotingPower,
		ImmutableArray<StatusEffectTypes> StatusEffects,
		FactionBeneficiaryKnowledge FactionBeneficiary,
		ImmutableDictionary<Faction, FactionAgentKnowledge> FactionAgents);
}
