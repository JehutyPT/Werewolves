using FluentAssertions;
using Werewolves.Core.GameLogic.Services;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Log;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Models.Instructions;
using Werewolves.Core.StateModels.Resources;
using Werewolves.Core.Tests.Helpers;
using Xunit;
using Xunit.Abstractions;

namespace Werewolves.Core.Tests.Integration;

public sealed class ElderSuppressionIntegrationTests(ITestOutputHelper output)
	: DiagnosticTestBase(output)
{
	[Fact]
	public void PendingAnnouncement_RecoversExactIdentity_RejectsInvalidResponses_AndAcknowledgesExactlyOnce()
	{
		var builder = CreateBuilder()
			.WithPlayers(6)
			.WithRoles(
				MainRoleType.SimpleWerewolf,
				MainRoleType.Elder,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager);
		builder.StartGame();
		var players = builder.GetGameState()!.GetPlayers().ToArray();
		var werewolf = players[0];
		var elder = players[1];
		builder.ArrangeKnownPhysicalRole(elder.Id, MainRoleType.Elder);
		builder.ConfirmGameStart();
		builder.CompleteNightPhase([werewolf.Id], elder.Id);
		builder.CompleteDawnPhase();
		var debate = InstructionAssert.ExpectType<ConfirmationInstruction>(
			builder.GetCurrentInstruction());
		var vote = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			builder.Process(debate.CreateResponse()));
		var reveal = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.Process(vote.CreateResponse([elder.Id])));
		var elimination =
			InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
				builder.Process(reveal.CreateResponse()));
		var announcement =
			InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
				builder.Process(elimination.CreateResponse()));

		announcement.Semantic.Should().Be(
			ModeratorInstructionSemantic.AnnounceVillagerRolePowerSuppression);
		announcement.InstructionId.Should().NotBeEmpty();
		var committed = builder.GetGameState()!.GameHistoryLog
			.OfType<VillagerRolePowerSuppressionCommittedLogEntry>()
			.Should().ContainSingle().Subject;
		committed.AnnouncementInstructionId.Should().Be(
			announcement.InstructionId);
		builder.GetGameState()!.GameHistoryLog
			.OfType<
				VillagerRolePowerSuppressionAnnouncementAcknowledgedLogEntry>()
			.Should().BeEmpty();

		var recoveredService = new GameService();
		var recoveredId = recoveredService.RehydrateSession(
			builder.SerializeSession());
		var recoveredAnnouncement = recoveredService
			.GetCurrentInstruction(recoveredId)
			.Should().BeOfType<ConfirmationInstruction>().Subject;
		recoveredAnnouncement.InstructionId.Should().Be(announcement.InstructionId);
		recoveredAnnouncement.Semantic.Should().Be(
			ModeratorInstructionSemantic.AnnounceVillagerRolePowerSuppression);

		var invalidResponses = new ModeratorResponse[]
		{
			new()
			{
				InstructionId = Guid.NewGuid(),
				Type = ExpectedInputType.Continue
			},
			new()
			{
				InstructionId = recoveredAnnouncement.InstructionId,
				Type = ExpectedInputType.PlayerSelection,
				SelectedPlayerIds = new HashSet<Guid> { players[2].Id }
			},
			new()
			{
				InstructionId = recoveredAnnouncement.InstructionId,
				Type = ExpectedInputType.Continue,
				SelectedPlayerIds = new HashSet<Guid> { players[2].Id }
			}
		};
		foreach (var invalidResponse in invalidResponses)
		{
			var before = PublicGameSessionSnapshot.Capture(
				recoveredService,
				recoveredId);
			Action process = () => recoveredService.ProcessInstruction(
				recoveredId,
				invalidResponse);

			process.Should().Throw<InvalidOperationException>();
			PublicGameSessionSnapshot.Capture(recoveredService, recoveredId)
				.Should().BeEquivalentTo(
					before,
					options => options.WithStrictOrdering());
		}

		var afterAcknowledgment = recoveredService.ProcessInstruction(
			recoveredId,
			recoveredAnnouncement.CreateResponse());
		afterAcknowledgment.IsSuccess.Should().BeTrue();
		afterAcknowledgment.ModeratorInstruction.Should().NotBeNull();
		var nextInstruction = afterAcknowledgment.ModeratorInstruction!;
		nextInstruction.Semantic.Should().NotBe(
			ModeratorInstructionSemantic.AnnounceVillagerRolePowerSuppression);
		var acknowledged = recoveredService.GetGameStateView(recoveredId)!;
		acknowledged.GameHistoryLog
			.OfType<VillagerRolePowerSuppressionCommittedLogEntry>()
			.Should().ContainSingle()
			.Which.AnnouncementInstructionId.Should().Be(
				recoveredAnnouncement.InstructionId);
		acknowledged.GameHistoryLog
			.OfType<
				VillagerRolePowerSuppressionAnnouncementAcknowledgedLogEntry>()
			.Should().ContainSingle()
			.Which.AnnouncementInstructionId.Should().Be(
				recoveredAnnouncement.InstructionId);

		var afterAckService = new GameService();
		var afterAckId = afterAckService.RehydrateSession(
			recoveredService.SerializeSession(recoveredId));
		var restoredNext = afterAckService.GetCurrentInstruction(afterAckId)!;
		restoredNext.InstructionId.Should().Be(
			nextInstruction.InstructionId);
		restoredNext.Semantic.Should().Be(
			nextInstruction.Semantic);
		var restoredState = afterAckService.GetGameStateView(afterAckId)!;
		restoredState.GameHistoryLog
			.OfType<VillagerRolePowerSuppressionCommittedLogEntry>()
			.Should().ContainSingle();
		restoredState.GameHistoryLog
			.OfType<
				VillagerRolePowerSuppressionAnnouncementAcknowledgedLogEntry>()
			.Should().ContainSingle();
		MarkTestCompleted();
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void LaterTie_AsksForUnknownScapegoatOnlyWithoutElderSuppression(bool voteOutElder)
	{
		var builder = CreateBuilder()
			.WithPlayers(8)
			.WithRoles(
				MainRoleType.SimpleWerewolf,
				MainRoleType.SimpleWerewolf,
				MainRoleType.Elder,
				MainRoleType.Scapegoat,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager);
		builder.StartGame();
		builder.ConfirmGameStart();
		var players = builder.GetGameState()!.GetPlayers().ToArray();
		var wolves = new HashSet<Guid> { players[0].Id, players[1].Id };
		var elder = players[2];
		var scapegoat = players[3];
		var identify = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			builder.CompleteNightPhase(wolves, elder.Id));
		identify.RoleIdentification.Should().Be(MainRoleType.Elder);
		builder.Process(identify.CreateResponse([elder.Id])).IsSuccess.Should().BeTrue();
		builder.CompleteDawnPhase();
		var target = voteOutElder ? elder : players[4];
		builder.CompleteDayPhaseWithLynch(target.Id, new()
		{
			[target.Id] = voteOutElder ? MainRoleType.Elder : MainRoleType.SimpleVillager
		});
		target.State.Health.Should().Be(PlayerHealth.Dead);
		builder.CompleteNightPhase(wolves, players[7].Id);
		var debate = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.CompleteDawnPhase(new() { [players[7].Id] = MainRoleType.SimpleVillager }));
		var vote = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			builder.Process(debate.CreateResponse()));

		var afterTie = builder.Process(vote.CreateResponse([]));

		var history = builder.GetGameState()!.GameHistoryLog;
		history.OfType<VoteOutcomeReportedLogEntry>()
			.Select(entry => entry.ReportedOutcomePlayerId).Should().Equal(target.Id, Guid.Empty);
		history.OfType<VillagerRolePowerSuppressionCommittedLogEntry>()
			.Should().HaveCount(voteOutElder ? 1 : 0);
		if (voteOutElder)
		{
			InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(afterTie)
				.Semantic.Should().Be(ModeratorInstructionSemantic.StartNight);
			scapegoat.State.Health.Should().Be(PlayerHealth.Alive);
			scapegoat.State.CurrentRole.Should().BeNull();
			scapegoat.State.ModeratorKnownRole.Should().BeNull();
			scapegoat.State.PubliclyRevealedRole.Should().BeNull();
			history.OfType<ScapegoatTieReplacementLogEntry>().Should().BeEmpty();
			history.OfType<VoterEligibilityRestrictionCommittedLogEntry>().Should().BeEmpty();
		}
		else
		{
			var observation = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
				afterTie);
			observation.Semantic.Should().Be(
				ModeratorInstructionSemantic.ObserveScapegoatHolderForTie);
			InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
					builder.Process(observation.CreateResponse([scapegoat.Id])))
				.Semantic.Should().Be(ModeratorInstructionSemantic.SelectScapegoatPermittedVoters);
			scapegoat.State.Health.Should().Be(PlayerHealth.Dead);
			scapegoat.State.PubliclyRevealedRole.Should().Be(MainRoleType.Scapegoat);
		}
		MarkTestCompleted();
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void CommittedConsecutiveVote_AfterSuppression_PreservesServantAndSkipsScapegoat(bool tie)
	{
		var builder = CreateBuilder()
			.WithPlayers(8)
			.WithRoles(
				MainRoleType.SimpleWerewolf,
				MainRoleType.SimpleWerewolf,
				MainRoleType.Elder,
				MainRoleType.Scapegoat,
				MainRoleType.StutteringJudge,
				MainRoleType.DevotedServant,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager);
		builder.StartGame();
		builder.ConfirmGameStart();
		var players = builder.GetGameState()!.GetPlayers().ToArray();
		var elder = players[2].Id;
		var scapegoat = players[3].Id;
		var judge = players[4].Id;
		var servant = players[5].Id;
		var identifyJudge = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			builder.ConfirmNightStart());
		var setup = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.Process(identifyJudge.CreateResponse([judge])));
		builder.Process(setup.CreateResponse()).IsSuccess.Should().BeTrue();
		var finish = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.CompleteWerewolfNightAction([players[0].Id, players[1].Id], elder));
		var identifyElder = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			builder.Process(finish.CreateResponse()));
		builder.Process(identifyElder.CreateResponse([elder])).IsSuccess.Should().BeTrue();
		var debate = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.CompleteDawnPhase());
		var conduct = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.Process(debate.CreateResponse()));
		var signal = InstructionAssert.ExpectSuccessWithType<SelectOptionsInstruction>(
			builder.Process(conduct.CreateResponse()));
		var first = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			builder.Process(signal.CreateResponse(StutteringJudgeSignalOptionIds.Occurred)));
		var firstWindow =
			InstructionAssert.ExpectSuccessWithType<DevotedServantVoteWindowInstruction>(
				builder.Process(first.CreateResponse([elder])));
		var obsoleteResponse = firstWindow.CreatePublicSelfRevealResponse(servant);
		var reveal = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.Process(firstWindow.CreateContinueResponse()));
		var elimination = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.Process(reveal.CreateResponse()));
		var announcement = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.Process(elimination.CreateResponse()));

		var restored = new GameService();
		var id = restored.RehydrateSession(builder.SerializeSession());
		var suppression = InstructionAssert.ExpectType<ConfirmationInstruction>(
			restored.GetCurrentInstruction(id));
		suppression.InstructionId.Should().Be(announcement.InstructionId);
		suppression.Semantic.Should().Be(
			ModeratorInstructionSemantic.AnnounceVillagerRolePowerSuppression);
		suppression.PublicAnnouncement.Should().Be(
			GameStrings.VillagerRolePowerSuppressionAnnouncement);
		var consecutive = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			restored.ProcessInstruction(id, suppression.CreateResponse()));

		var second = new GameService();
		var secondId = second.RehydrateSession(restored.SerializeSession(id));
		var vote = InstructionAssert.ExpectType<SelectPlayersInstruction>(
			second.GetCurrentInstruction(secondId));
		vote.InstructionId.Should().Be(consecutive.InstructionId);
		vote.Semantic.Should().Be(ModeratorInstructionSemantic.RecordDayVote);
		vote.PublicAnnouncement.Should().Be(GameStrings.VoteStartsPublicInstruction);
		vote.SelectablePlayerIds.Should().BeEquivalentTo(
			players.Select(player => player.Id).Where(playerId => playerId != elder));
		var stale = () => second.ProcessInstruction(secondId, obsoleteResponse);
		stale.Should().Throw<InvalidOperationException>();
		second.GetCurrentInstruction(secondId)!.InstructionId.Should().Be(vote.InstructionId);

		var result = second.ProcessInstruction(secondId, vote.CreateResponse(tie ? [] : [scapegoat]));
		if (!tie)
		{
			var window =
				InstructionAssert.ExpectSuccessWithType<DevotedServantVoteWindowInstruction>(result);
			window.VoteTargetId.Should().Be(scapegoat);
			var assignment = InstructionAssert.ExpectSuccessWithType<AssignRolesInstruction>(
				second.ProcessInstruction(secondId, window.CreatePublicSelfRevealResponse(servant)));
			assignment.Semantic.Should().Be(
				ModeratorInstructionSemantic.RecordDevotedServantAcquiredCard);
			var death = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
				second.ProcessInstruction(secondId, assignment.CreateObservedRoleResponse(new()
				{
					[scapegoat] = MainRoleType.Scapegoat
				})));
			death.Semantic.Should().Be(ModeratorInstructionSemantic.AnnounceDayElimination);
			result = second.ProcessInstruction(secondId, death.CreateResponse());
		}

		InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(result)
			.Semantic.Should().Be(ModeratorInstructionSemantic.StartNight);
		var state = second.GetGameStateView(secondId)!;
		var history = state.GameHistoryLog;
		history.OfType<OneUseRolePowerDayActionCommittedLogEntry>()
			.Should().ContainSingle(entry => entry.ActionType == DayPowerType.JudgeExtraVote)
			.Which.ResourceIdentity.ActingPlayerId.Should().Be(judge);
		history.OfType<VillagerRolePowerSuppressionAnnouncementAcknowledgedLogEntry>()
			.Should().ContainSingle().Which.AnnouncementInstructionId
			.Should().Be(announcement.InstructionId);
		history.OfType<VoteOutcomeReportedLogEntry>().Select(entry => entry.ReportedOutcomePlayerId)
			.Should().Equal(elder, tie ? Guid.Empty : scapegoat);
		state.GetPlayerState(elder).Health.Should().Be(PlayerHealth.Dead);
		state.GetPlayerState(scapegoat).Health.Should().Be(
			tie ? PlayerHealth.Alive : PlayerHealth.Dead);
		history.OfType<DevotedServantPublicSelfRevealCommittedLogEntry>()
			.Should().HaveCount(tie ? 0 : 1);
		history.OfType<DevotedServantRoleTakenCommittedLogEntry>().Should().HaveCount(tie ? 0 : 1);

		var next = GameTestBuilder.ForExistingGame(second, secondId);
		next.CompleteNightPhase([players[0].Id, players[1].Id], players[7].Id);
		var nextDebate = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			next.CompleteDawnPhase(new() { [players[7].Id] = MainRoleType.SimpleVillager }));
		var nextVote = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			next.Process(nextDebate.CreateResponse()));
		InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
				next.Process(nextVote.CreateResponse([])))
			.Semantic.Should().Be(ModeratorInstructionSemantic.StartNight);
		var holder = state.GetPlayerState(tie ? scapegoat : servant);
		holder.Health.Should().Be(PlayerHealth.Alive);
		holder.CurrentRole.Should().Be(tie ? null : MainRoleType.Scapegoat);
		holder.PubliclyRevealedRole.Should().NotBe(MainRoleType.Scapegoat);
		state.GameHistoryLog.OfType<ScapegoatTieReplacementLogEntry>().Should().BeEmpty();
		MarkTestCompleted();
	}

	[Fact]
	public void DevotedServantAcquiredElder_SameDayConsecutiveVote_ShowsHeldCardThenSuppresses()
	{
		var builder = CreateBuilder()
			.WithPlayers(7)
			.WithRoles(
				MainRoleType.StutteringJudge,
				MainRoleType.SimpleWerewolf,
				MainRoleType.DevotedServant,
				MainRoleType.Elder,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager);
		builder.StartGame();
		var players = builder.GetGameState()!.GetPlayers().ToArray();
		var judge = players[0];
		var werewolf = players[1];
		var servant = players[2];
		var elderTarget = players[3];
		var nightVictim = players[6];
		builder.ArrangeKnownRole(judge.Id, MainRoleType.StutteringJudge);
		builder.ArrangeKnownPhysicalRole(elderTarget.Id, MainRoleType.Elder);
		builder.ConfirmGameStart();
		var judgeWake = InstructionAssert
			.ExpectSuccessWithType<ConfirmationInstruction>(
				builder.ConfirmNightStart());
		var judgeSetup = InstructionAssert
			.ExpectSuccessWithType<ConfirmationInstruction>(
				builder.Process(judgeWake.CreateResponse()));
		builder.Process(judgeSetup.CreateResponse()).IsSuccess.Should().BeTrue();
		var finishNight = InstructionAssert
			.ExpectSuccessWithType<ConfirmationInstruction>(
				builder.CompleteWerewolfNightAction(
					[werewolf.Id],
					nightVictim.Id));
		builder.Process(finishNight.CreateResponse()).IsSuccess.Should().BeTrue();
		builder.CompleteDawnPhase(new()
		{
			[nightVictim.Id] = MainRoleType.SimpleVillager
		});
		var debate = InstructionAssert.ExpectType<ConfirmationInstruction>(
			builder.GetCurrentInstruction());
		var conductVote = InstructionAssert
			.ExpectSuccessWithType<ConfirmationInstruction>(
				builder.Process(debate.CreateResponse()));
		var signal = InstructionAssert.ExpectSuccessWithType<SelectOptionsInstruction>(
			builder.Process(conductVote.CreateResponse()));
		var firstVote = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			builder.Process(signal.CreateResponse(
				StutteringJudgeSignalOptionIds.Occurred)));
		var window = builder.Process(firstVote.CreateResponse([elderTarget.Id]))
			.ModeratorInstruction.Should()
			.BeOfType<DevotedServantVoteWindowInstruction>().Subject;
		var acquiredCard = builder.Process(
				window.CreatePublicSelfRevealResponse(servant.Id))
			.ModeratorInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;
		var firstAnnouncement = builder.Process(
				acquiredCard.CreateResponse(new()
				{
					[elderTarget.Id] = MainRoleType.Elder
				}))
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		var consecutiveVote = builder.Process(firstAnnouncement.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<SelectPlayersInstruction>().Subject;

		servant.State.CurrentRole.Should().Be(MainRoleType.Elder);
		builder.GetGameState()!.GameHistoryLog
			.OfType<VillagerRolePowerSuppressionCommittedLogEntry>()
			.Should().BeEmpty();
		var reveal = builder.Process(
				consecutiveVote.CreateResponse([servant.Id]))
			.ModeratorInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		reveal.Semantic.Should().Be(
			ModeratorInstructionSemantic.AssignDayVoteTargetRole);
		reveal.AffectedPlayerIds.Should().Equal(servant.Id);
		servant.State.Health.Should().Be(PlayerHealth.Alive);
		var service = new GameService();
		var restoredId = service.RehydrateSession(builder.SerializeSession());
		service.GetCurrentInstruction(restoredId).Should().BeEquivalentTo(reveal);
		builder = GameTestBuilder.ForExistingGame(service, restoredId);
		servant = builder.GetGameState()!.GetPlayer(servant.Id);

		var instruction = builder.Process(reveal.CreateResponse())
			.ModeratorInstruction!;
		while (instruction.Semantic !=
			ModeratorInstructionSemantic.AnnounceVillagerRolePowerSuppression)
		{
			instruction.Semantic.Should().NotBe(
				ModeratorInstructionSemantic.StartNight);
			instruction = builder.Process(
					instruction.Should().BeOfType<ConfirmationInstruction>()
						.Subject.CreateResponse())
				.ModeratorInstruction!;
		}

		servant.State.Health.Should().Be(PlayerHealth.Dead);
		var history = builder.GetGameState()!.GameHistoryLog.ToList();
		var revealIndex = history.FindIndex(entry =>
			entry is RoleRevealLogEntry roleReveal &&
			roleReveal.RevealedRoles.GetValueOrDefault(servant.Id) ==
				MainRoleType.Elder);
		revealIndex.Should().BeGreaterThan(-1);
		history.FindIndex(entry =>
				entry is VillagerRolePowerSuppressionCommittedLogEntry)
			.Should().BeGreaterThan(revealIndex);
		history.OfType<VillagerRolePowerSuppressionCommittedLogEntry>()
			.Should().ContainSingle();
		history.OfType<RoleRevealLogEntry>()
			.Should().NotContain(entry =>
				entry.RevealedRoles.ContainsKey(elderTarget.Id));
		MarkTestCompleted();
	}

	[Fact]
	public void VoteCascade_CompletesHunterReactionBeforeSuppression_ThenResumesCommittedConsecutiveVote()
	{
		var builder = CreateBuilder()
			.WithPlayers(8)
			.WithRoles(
				MainRoleType.StutteringJudge,
				MainRoleType.SimpleWerewolf,
				MainRoleType.Cupid,
				MainRoleType.Elder,
				MainRoleType.Hunter,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager);
		builder.StartGame();
		var players = builder.GetGameState()!.GetPlayers().ToArray();
		var judge = players[0];
		var werewolf = players[1];
		var cupid = players[2];
		var elder = players[3];
		var hunter = players[4];
		var shotTarget = players[5];
		var nightVictim = players[7];
		builder.ArrangeKnownRole(judge.Id, MainRoleType.StutteringJudge);
		builder.ArrangeKnownRole(cupid.Id, MainRoleType.Cupid);
		builder.ArrangeKnownPhysicalRole(elder.Id, MainRoleType.Elder);
		builder.ArrangeKnownPhysicalRole(hunter.Id, MainRoleType.Hunter);
		builder.ConfirmGameStart();
		var cupidWake = InstructionAssert
			.ExpectSuccessWithType<ConfirmationInstruction>(
				builder.ConfirmNightStart());
		var loverSelection = InstructionAssert
			.ExpectSuccessWithType<SelectPlayersInstruction>(
				builder.Process(cupidWake.CreateResponse()));
		var recognition = InstructionAssert
			.ExpectSuccessWithType<ConfirmationInstruction>(
				builder.Process(loverSelection.CreateResponse(
					[elder.Id, hunter.Id])));
		var loversSleep = InstructionAssert
			.ExpectSuccessWithType<ConfirmationInstruction>(
				builder.Process(recognition.CreateResponse()));
		var judgeWake = InstructionAssert
			.ExpectSuccessWithType<ConfirmationInstruction>(
				builder.Process(loversSleep.CreateResponse()));
		var judgeSetup = InstructionAssert
			.ExpectSuccessWithType<ConfirmationInstruction>(
				builder.Process(judgeWake.CreateResponse()));
		builder.Process(judgeSetup.CreateResponse()).IsSuccess.Should().BeTrue();
		var finishNight = InstructionAssert
			.ExpectSuccessWithType<ConfirmationInstruction>(
				builder.CompleteWerewolfNightAction(
					[werewolf.Id],
					nightVictim.Id));
		builder.Process(finishNight.CreateResponse()).IsSuccess.Should().BeTrue();
		builder.CompleteDawnPhase(new()
		{
			[nightVictim.Id] = MainRoleType.SimpleVillager
		});
		var debate = InstructionAssert.ExpectType<ConfirmationInstruction>(
			builder.GetCurrentInstruction());
		var conductVote = InstructionAssert
			.ExpectSuccessWithType<ConfirmationInstruction>(
				builder.Process(debate.CreateResponse()));
		var signal = InstructionAssert.ExpectSuccessWithType<SelectOptionsInstruction>(
			builder.Process(conductVote.CreateResponse()));
		var firstVote = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			builder.Process(signal.CreateResponse(
				StutteringJudgeSignalOptionIds.Occurred)));
		builder.GetGameState()!.GameHistoryLog
			.OfType<OneUseRolePowerDayActionCommittedLogEntry>()
			.Should().ContainSingle(entry =>
				entry.ActionType == DayPowerType.JudgeExtraVote);

		var firstCascade = builder.Process(firstVote.CreateResponse([elder.Id]));
		SelectPlayersInstruction? finalShot = null;
		for (var step = 0; step < 12 && finalShot == null; step++)
		{
			if (firstCascade.ModeratorInstruction is SelectPlayersInstruction
				{
					Semantic:
						ModeratorInstructionSemantic.SelectHunterFinalShotTarget
				} shot)
			{
				finalShot = shot;
				break;
			}

			builder.GetGameState()!.GameHistoryLog
				.OfType<VillagerRolePowerSuppressionCommittedLogEntry>()
				.Should().BeEmpty();
			firstCascade = firstCascade.ModeratorInstruction switch
			{
				AssignRolesInstruction assignment => builder.Process(
					assignment.CreateResponse(
						assignment.PlayersForAssignment.ToDictionary(
							id => id,
							id => id == elder.Id
								? MainRoleType.Elder
								: id == hunter.Id
									? MainRoleType.Hunter
									: MainRoleType.SimpleVillager))),
				ConfirmationInstruction confirmation =>
					builder.Process(confirmation.CreateResponse()),
				var instruction => throw new InvalidOperationException(
					$"Unexpected first-cascade instruction: {instruction?.Semantic}.")
			};
		}
		finalShot.Should().NotBeNull();
		var pendingShot = finalShot!;
		var beforeShot = builder.GetGameState()!;
		beforeShot.GameHistoryLog
			.OfType<VillagerRolePowerSuppressionCommittedLogEntry>()
			.Should().BeEmpty();
		beforeShot.GameHistoryLog
			.OfType<PlayerEliminatedLogEntry>()
			.Should().ContainSingle(entry =>
				entry.PlayerId == elder.Id &&
				entry.Reason == EliminationReason.DayVote);
		beforeShot.GameHistoryLog
			.OfType<PlayerEliminatedLogEntry>()
			.Should().ContainSingle(entry =>
				entry.PlayerId == hunter.Id &&
				entry.Reason == EliminationReason.LoversHeartbreak);

		var afterShot = builder.Process(
			pendingShot.CreateResponse([shotTarget.Id]));
		ConfirmationInstruction? suppression = null;
		for (var step = 0; step < 12 && suppression == null; step++)
		{
			if (afterShot.ModeratorInstruction is ConfirmationInstruction
				{
					Semantic:
						ModeratorInstructionSemantic
							.AnnounceVillagerRolePowerSuppression
				} announcement)
			{
				suppression = announcement;
				break;
			}

			afterShot = afterShot.ModeratorInstruction switch
			{
				AssignRolesInstruction assignment => builder.Process(
					assignment.CreateResponse(
						assignment.PlayersForAssignment.ToDictionary(
							id => id,
							_ => MainRoleType.SimpleVillager))),
				ConfirmationInstruction confirmation =>
					builder.Process(confirmation.CreateResponse()),
				var instruction => throw new InvalidOperationException(
					$"Unexpected post-shot instruction: {instruction?.Semantic}.")
			};
		}
		suppression.Should().NotBeNull();
		var suppressionAnnouncement = suppression!;
		var suppressed = builder.GetGameState()!;
		suppressed.GameHistoryLog
			.OfType<PlayerEliminatedLogEntry>()
			.Should().ContainSingle(entry =>
				entry.PlayerId == shotTarget.Id &&
				entry.Reason == EliminationReason.HunterShot);
		suppressed.GameHistoryLog
			.OfType<EliminationCascadeCompletedLogEntry>()
			.Should().ContainSingle(entry =>
				entry.ScopeId == "Day:1:Vote:1");
		suppressed.GameHistoryLog
			.OfType<VillagerRolePowerSuppressionCommittedLogEntry>()
			.Should().ContainSingle()
			.Which.AnnouncementInstructionId.Should().Be(
				suppressionAnnouncement.InstructionId);
		suppressed.GameHistoryLog
			.OfType<
				VillagerRolePowerSuppressionAnnouncementAcknowledgedLogEntry>()
			.Should().BeEmpty();
		suppressed.GameHistoryLog
			.OfType<VoteOutcomeReportedLogEntry>()
			.Should().ContainSingle();

		var consecutiveVote = builder.Process(
				suppressionAnnouncement.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<SelectPlayersInstruction>().Subject;

		consecutiveVote.Semantic.Should().Be(
			ModeratorInstructionSemantic.RecordDayVote);
		var resumed = builder.GetGameState()!;
		resumed.GameHistoryLog
			.OfType<VillagerRolePowerSuppressionCommittedLogEntry>()
			.Should().ContainSingle();
		resumed.GameHistoryLog
			.OfType<
				VillagerRolePowerSuppressionAnnouncementAcknowledgedLogEntry>()
			.Should().ContainSingle()
			.Which.AnnouncementInstructionId.Should().Be(
				suppressionAnnouncement.InstructionId);
		MarkTestCompleted();
	}

	[Fact]
	public void PendingSuppressionAnnouncement_WithForgedAnnouncementCorrelation_IsRejectedBeforeAUsableSession()
	{
		var builder = ArrangePendingSuppressionAnnouncement(out _);

		var forged = RecoveryPayloadTestDriver
			.Parse(builder.SerializeSession())
			.RewritePendingConfirmationInstructionId(Guid.NewGuid())
			.Serialize();
		var recoveredService = new GameService();
		Action rehydrate = () => recoveredService.RehydrateSession(forged);

		rehydrate.Should().Throw<InvalidOperationException>();
		MarkTestCompleted();
	}

	[Fact]
	public void PendingSuppressionAnnouncement_WithForgedAnnouncementShape_IsRejectedBeforeAUsableSession()
	{
		var builder = ArrangePendingSuppressionAnnouncement(out _);
		var bystander = builder.GetGameState()!.GetPlayers()
			.First(player => player.State.Health == PlayerHealth.Alive);

		var forged = RecoveryPayloadTestDriver
			.Parse(builder.SerializeSession())
			.RewritePendingConfirmationAffectedPlayer(bystander.Id)
			.Serialize();
		var recoveredService = new GameService();
		Action rehydrate = () => recoveredService.RehydrateSession(forged);

		rehydrate.Should().Throw<InvalidOperationException>();
		MarkTestCompleted();
	}

	private GameTestBuilder ArrangePendingSuppressionAnnouncement(
		out ConfirmationInstruction announcement)
	{
		var builder = CreateBuilder()
			.WithPlayers(6)
			.WithRoles(
				MainRoleType.SimpleWerewolf,
				MainRoleType.Elder,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager);
		builder.StartGame();
		var players = builder.GetGameState()!.GetPlayers().ToArray();
		var werewolf = players[0];
		var elder = players[1];
		builder.ArrangeKnownPhysicalRole(elder.Id, MainRoleType.Elder);
		builder.ConfirmGameStart();
		builder.CompleteNightPhase([werewolf.Id], elder.Id);
		builder.CompleteDawnPhase();
		var debate = InstructionAssert.ExpectType<ConfirmationInstruction>(
			builder.GetCurrentInstruction());
		var vote = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			builder.Process(debate.CreateResponse()));
		var reveal = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			builder.Process(vote.CreateResponse([elder.Id])));
		var elimination =
			InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
				builder.Process(reveal.CreateResponse()));
		announcement =
			InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
				builder.Process(elimination.CreateResponse()));
		announcement.Semantic.Should().Be(
			ModeratorInstructionSemantic.AnnounceVillagerRolePowerSuppression);
		return builder;
	}
}
