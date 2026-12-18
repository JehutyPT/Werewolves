using FluentAssertions;
using Werewolves.Core.GameLogic.Services;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Extensions;
using Werewolves.Core.StateModels.Log;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Models.Instructions;
using Werewolves.Core.StateModels.Resources;
using Werewolves.Core.Tests.Helpers;
using Xunit;

namespace Werewolves.Core.Tests.Integration;

public sealed class FirstNightRoleHandoffTests
{
	[Theory]
	[InlineData(MainRoleType.PrejudicedManipulator)]
	[InlineData(MainRoleType.LittleGirl)]
	[InlineData(MainRoleType.BearTamer)]
	public void IdentificationOnlyCall_PrivatelyReturnsThePlayerToSleepBeforeTheWolves(MainRoleType role)
	{
		var service = new GameService();
		var start = service.StartNewGame(CreateFiveSeatGame(
			role, MainRoleType.SimpleWerewolf, MainRoleType.SimpleVillager,
			MainRoleType.SimpleVillager, MainRoleType.SimpleVillager));
		var gameId = start.GameGuid;
		var players = service.GetGameStateView(gameId)!.GetPlayers().ToArray();
		var night = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			service.ProcessInstruction(gameId, start.CreateResponse()));
		var identification = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, night.CreateResponse()));

		identification.RoleIdentification.Should().Be(role);
		identification.PublicAnnouncement.Should().Be(GameStrings.RoleWakesUp.Format(role.GetPublicName()));
		identification.PrivateInstruction.Should().Be(
			GameStrings.RoleIdentificationAndSleepPrompt.Format(role.GetPublicName()));

		var group = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, identification.CreateResponse([players[0].Id])));
		group.Semantic.Should().Be(ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup);
		var attack = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, group.CreateResponse([players[1].Id])));
		attack.Semantic.Should().Be(ModeratorInstructionSemantic.SelectWerewolfVictim);
	}

	[Theory]
	[InlineData(MainRoleType.LittleGirl, false)]
	[InlineData(MainRoleType.LittleGirl, true)]
	[InlineData(MainRoleType.StutteringJudge, false)]
	[InlineData(MainRoleType.StutteringJudge, true)]
	[InlineData(MainRoleType.PrejudicedManipulator, true)]
	public void WildChild_ChoosesOneOtherPlayerBeforeWerewolfObservation(
		MainRoleType firstRole,
		bool restore)
	{
		var (service, gameId, identification) = StartAtSecondIdentification(
			firstRole, MainRoleType.WildChild, restore);
		var session = service.GetGameStateView(gameId)!;
		var players = session.GetPlayers().ToArray();
		var child = players[1];
		var model = players[3];

		var selection = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, identification.CreateResponse([child.Id])));
		selection.Semantic.Should().Be(ModeratorInstructionSemantic.SelectWildChildModel);
		selection.SelectablePlayerIds.Should().BeEquivalentTo(
			players.Where(player => player.Id != child.Id).Select(player => player.Id));
		selection.CountConstraint.Should().Be(NumberRangeConstraint.Single);

		var sleep = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			service.ProcessInstruction(gameId, selection.CreateResponse([model.Id])));
		sleep.Semantic.Should().Be(ModeratorInstructionSemantic.PutRoleToSleep);
		session.GameHistoryLog.OfType<NightActionLogEntry>()
			.Should().ContainSingle(entry => entry.ActionType == NightActionType.WildChildModel)
			.Which.TargetIds.Should().Equal(model.Id);
		var observation = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, sleep.CreateResponse()));
		observation.Semantic.Should().Be(ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup);
		observation.CountConstraint.Should().Be(NumberRangeConstraint.Single);

		child.State.PubliclyRevealedRole.Should().BeNull();
		var victim = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, observation.CreateResponse([players[2].Id])));
		session.RequireKnownFactionBeneficiary(child.Id).Should().Be(Faction.Villager);
		var wolfSleep = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			service.ProcessInstruction(gameId, victim.CreateResponse([model.Id])));
		var finishNight = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			service.ProcessInstruction(gameId, wolfSleep.CreateResponse()));
		var reveal = InstructionAssert.ExpectSuccessWithType<AssignRolesInstruction>(
			service.ProcessInstruction(gameId, finishNight.CreateResponse()));
		service.ProcessInstruction(gameId, reveal.CreateObservedRoleResponse(
			new() { [model.Id] = MainRoleType.SimpleVillager })).IsSuccess.Should().BeTrue();
		session.RequireKnownFactionBeneficiary(child.Id).Should().Be(Faction.Werewolf);
	}

	[Theory]
	[InlineData(MainRoleType.LittleGirl, Faction.Villager, false)]
	[InlineData(MainRoleType.LittleGirl, Faction.Villager, true)]
	[InlineData(MainRoleType.LittleGirl, Faction.Werewolf, false)]
	[InlineData(MainRoleType.LittleGirl, Faction.Werewolf, true)]
	[InlineData(MainRoleType.StutteringJudge, Faction.Villager, false)]
	[InlineData(MainRoleType.StutteringJudge, Faction.Villager, true)]
	[InlineData(MainRoleType.StutteringJudge, Faction.Werewolf, false)]
	[InlineData(MainRoleType.StutteringJudge, Faction.Werewolf, true)]
	[InlineData(MainRoleType.PrejudicedManipulator, Faction.Werewolf, true)]
	public void WolfHound_ChoiceDeterminesMembershipOfTheWerewolfGroup(
		MainRoleType firstRole,
		Faction faction,
		bool restore)
	{
		var (service, gameId, identification) = StartAtSecondIdentification(
			firstRole, MainRoleType.WolfHound, restore);
		var session = service.GetGameStateView(gameId)!;
		var players = session.GetPlayers().ToArray();
		var hound = players[1];
		var wolf = players[2];

		var choice = InstructionAssert.ExpectSuccessWithType<SelectOptionsInstruction>(
			service.ProcessInstruction(gameId, identification.CreateResponse([hound.Id])));
		choice.Semantic.Should().Be(ModeratorInstructionSemantic.ChooseWolfHoundAlignment);
		choice.PublicAnnouncement.Should().BeNull();
		choice.SelectionRange.Should().Be(NumberRangeConstraint.Single);
		var option = faction == Faction.Werewolf
			? WolfHoundAlignmentOptionIds.Werewolves
			: WolfHoundAlignmentOptionIds.Villagers;
		var sleep = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			service.ProcessInstruction(gameId, choice.CreateResponse(option)));
		sleep.Semantic.Should().Be(ModeratorInstructionSemantic.PutRoleToSleep);

		var observation = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, sleep.CreateResponse()));
		observation.Semantic.Should().Be(ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup);
		HashSet<Guid> agents = faction == Faction.Werewolf ? [wolf.Id, hound.Id] : [wolf.Id];
		observation.CountConstraint.Should().Be(NumberRangeConstraint.Exact(agents.Count));
		var victim = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, observation.CreateResponse(agents)));
		victim.Semantic.Should().Be(ModeratorInstructionSemantic.SelectWerewolfVictim);
		victim.AffectedPlayerIds.Should().BeEquivalentTo(agents);
		session.RequireKnownFactionBeneficiary(hound.Id).Should().Be(faction);
		hound.State.PubliclyRevealedRole.Should().BeNull();
		session.GameHistoryLog.OfType<FactionFactsCommittedLogEntry>()
			.Should().ContainSingle(entry => entry.Source.Kind == FactionFactSourceKind.ExplicitTransition);
	}

	[Theory]
	[InlineData(MainRoleType.LittleGirl)]
	[InlineData(MainRoleType.StutteringJudge)]
	public void Defender_StillOffersProtectionAfterRehydration(MainRoleType firstRole)
	{
		var (service, gameId, identification) = StartAtSecondIdentification(
			firstRole, MainRoleType.Defender, restore: true);
		var players = service.GetGameStateView(gameId)!.GetPlayers().ToArray();
		var protection = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, identification.CreateResponse([players[1].Id])));
		protection.Semantic.Should().Be(ModeratorInstructionSemantic.SelectDefenderTarget);
		var sleep = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			service.ProcessInstruction(gameId, protection.CreateResponse([players[3].Id])));
		sleep.Semantic.Should().Be(ModeratorInstructionSemantic.PutRoleToSleep);
		var observation = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, sleep.CreateResponse()));
		observation.Semantic.Should().Be(ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup);
	}

	[Theory]
	[InlineData(MainRoleType.LittleGirl, MainRoleType.WildChild, ModeratorInstructionSemantic.SelectWildChildModel)]
	[InlineData(MainRoleType.LittleGirl, MainRoleType.WolfHound, ModeratorInstructionSemantic.ChooseWolfHoundAlignment)]
	[InlineData(MainRoleType.StutteringJudge, MainRoleType.WildChild, ModeratorInstructionSemantic.SelectWildChildModel)]
	[InlineData(MainRoleType.StutteringJudge, MainRoleType.WolfHound, ModeratorInstructionSemantic.ChooseWolfHoundAlignment)]
	public void KnownHolder_ResumesWakeWithoutRepeatingIdentification(
		MainRoleType firstRole,
		MainRoleType acquiredRole,
		ModeratorInstructionSemantic choiceSemantic)
	{
		var (service, gameId, wake) = StartAtKnownHolderWake(firstRole, acquiredRole);
		var restored = new GameService();
		restored.RehydrateSession(service.SerializeSession(gameId));
		var pending = InstructionAssert.ExpectType<ConfirmationInstruction>(
			restored.GetCurrentInstruction(gameId));
		pending.InstructionId.Should().Be(wake.InstructionId);
		var choice = restored.ProcessInstruction(gameId, pending.CreateResponse());
		choice.IsSuccess.Should().BeTrue();
		choice.ModeratorInstruction!.Semantic.Should().Be(choiceSemantic);
		var holder = restored.GetGameStateView(gameId)!.GetPlayers().ElementAt(1);
		choice.ModeratorInstruction.AffectedPlayerIds.Should().Equal(holder.Id);
	}

	[Theory]
	[InlineData(MainRoleType.WildChild, false)]
	[InlineData(MainRoleType.WildChild, true)]
	[InlineData(MainRoleType.WolfHound, false)]
	[InlineData(MainRoleType.WolfHound, true)]
	public void Rehydration_RejectsJudgeIdentificationInPlaceOfSignalSetup(
		MainRoleType nextRole, bool knownHolder)
	{
		const MainRoleType judge = MainRoleType.StutteringJudge;
		GameService service;
		Guid gameId;
		if (knownHolder)
		{
			(service, gameId, _) = StartAtKnownHolderWake(judge, nextRole);
		}
		else
		{
			(service, gameId, _) = StartAtSecondIdentification(judge, nextRole, restore: false);
		}
		var payload = RecoveryPayloadTestDriver.Parse(service.SerializeSession(gameId));
		var cursor = payload.AcceptedObservationRecoveryCursor!;
		cursor.AcceptedObservationSemantic.Should().Be(
			ModeratorInstructionSemantic.EstablishStutteringJudgeSignal);
		cursor.AcceptedObservationSemantic = ModeratorInstructionSemantic.IdentifyRoleHolders;

		AssertRejected(payload, gameId);
	}

	[Theory]
	[InlineData(MainRoleType.WildChild)]
	[InlineData(MainRoleType.WolfHound)]
	public void Rehydration_RejectsUnrelatedPublicWakeAnnouncement(MainRoleType nextRole)
	{
		var (service, gameId, _) = StartAtKnownHolderWake(MainRoleType.LittleGirl, nextRole);
		var payload = RecoveryPayloadTestDriver.Parse(service.SerializeSession(gameId));
		payload.RewritePendingConfirmationLocalizedText("The Seer wakes up.", null);

		AssertRejected(payload, gameId);
	}

	[Theory]
	[InlineData(MainRoleType.WildChild)]
	[InlineData(MainRoleType.WolfHound)]
	public void Rehydration_RejectsAnEarlierCompletedIdentification(MainRoleType nextRole)
	{
		var service = new GameService();
		var start = service.StartNewGame(CreateFiveSeatGame(
			MainRoleType.PrejudicedManipulator, MainRoleType.LittleGirl, nextRole,
			MainRoleType.SimpleWerewolf, MainRoleType.SimpleVillager));
		var gameId = start.GameGuid;
		var players = service.GetGameStateView(gameId)!.GetPlayers().ToArray();
		var night = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			service.ProcessInstruction(gameId, start.CreateResponse()));
		var manipulator = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, night.CreateResponse()));
		manipulator.RoleIdentification.Should().Be(MainRoleType.PrejudicedManipulator);
		var girl = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, manipulator.CreateResponse([players[0].Id])));
		girl.RoleIdentification.Should().Be(MainRoleType.LittleGirl);
		var next = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, girl.CreateResponse([players[1].Id])));
		next.RoleIdentification.Should().Be(nextRole);

		var payload = RecoveryPayloadTestDriver.Parse(service.SerializeSession(gameId));
		var cursor = payload.AcceptedObservationRecoveryCursor!;
		cursor.ObservedRole.Should().Be(MainRoleType.LittleGirl);
		cursor.ObservedRole = MainRoleType.PrejudicedManipulator;

		AssertRejected(payload, gameId);
	}

	[Theory]
	[InlineData(MainRoleType.WildChild)]
	[InlineData(MainRoleType.WolfHound)]
	public void Rehydration_RejectsAnUnrelatedObservationBeforeIdentification(MainRoleType nextRole)
	{
		var (service, gameId, _) = StartAtSecondIdentification(
			MainRoleType.LittleGirl, nextRole, restore: false);
		var payload = RecoveryPayloadTestDriver.Parse(service.SerializeSession(gameId));
		payload.AcceptedObservationRecoveryCursor!.AcceptedObservationSemantic =
			ModeratorInstructionSemantic.ChooseWolfHoundAlignment;

		AssertRejected(payload, gameId);
	}

	[Fact]
	public void Rehydration_CannotRedirectTheWildChildCallToWolfHound()
	{
		var service = new GameService();
		var start = service.StartNewGame(CreateFiveSeatGame(
			MainRoleType.LittleGirl, MainRoleType.WildChild, MainRoleType.WolfHound,
			MainRoleType.SimpleWerewolf, MainRoleType.SimpleVillager));
		var gameId = start.GameGuid;
		var players = service.GetGameStateView(gameId)!.GetPlayers().ToArray();
		var night = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			service.ProcessInstruction(gameId, start.CreateResponse()));
		var girl = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, night.CreateResponse()));
		girl.RoleIdentification.Should().Be(MainRoleType.LittleGirl);
		var child = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, girl.CreateResponse([players[0].Id])));
		child.Semantic.Should().Be(ModeratorInstructionSemantic.IdentifyRoleHolders);
		child.RoleIdentification.Should().Be(MainRoleType.WildChild);
		var save = service.SerializeSession(gameId);

		var restored = new GameService();
		restored.RehydrateSession(save).Should().Be(gameId);
		var pending = InstructionAssert.ExpectType<SelectPlayersInstruction>(
			restored.GetCurrentInstruction(gameId));
		pending.InstructionId.Should().Be(child.InstructionId);
		pending.RoleIdentification.Should().Be(MainRoleType.WildChild);
		var model = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			restored.ProcessInstruction(gameId, pending.CreateResponse([players[1].Id])));
		model.Semantic.Should().Be(ModeratorInstructionSemantic.SelectWildChildModel);
		var sleep = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			restored.ProcessInstruction(gameId, model.CreateResponse([players[4].Id])));
		var hound = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			restored.ProcessInstruction(gameId, sleep.CreateResponse()));
		hound.RoleIdentification.Should().Be(MainRoleType.WolfHound);
		restored.GetGameStateView(gameId)!.GameHistoryLog.OfType<NightActionLogEntry>()
			.Should().ContainSingle(entry => entry.ActionType == NightActionType.WildChildModel);

		AssertRedirectRejected(save, gameId, child, MainRoleType.WolfHound);
	}

	[Fact]
	public void Rehydration_CannotSkipTheJudgeWhenBothChoiceRolesArePresent()
	{
		var (service, gameId, judge) = StartAtSecondIdentification(
			MainRoleType.LittleGirl, MainRoleType.StutteringJudge, restore: false,
			extraRole: MainRoleType.WildChild, otherRole: MainRoleType.WolfHound);
		var save = service.SerializeSession(gameId);
		var restored = new GameService();
		restored.RehydrateSession(save).Should().Be(gameId);
		var pending = InstructionAssert.ExpectType<SelectPlayersInstruction>(
			restored.GetCurrentInstruction(gameId));
		pending.InstructionId.Should().Be(judge.InstructionId);
		pending.RoleIdentification.Should().Be(MainRoleType.StutteringJudge);
		var holder = restored.GetGameStateView(gameId)!.GetPlayers().ElementAt(1);
		var signal = IdentifyFirstHolder(restored, gameId, pending, holder.Id);
		var child = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			restored.ProcessInstruction(gameId, signal));
		child.RoleIdentification.Should().Be(MainRoleType.WildChild);

		AssertRedirectRejected(save, gameId, judge, MainRoleType.WildChild);
		AssertRedirectRejected(save, gameId, judge, MainRoleType.WolfHound);
	}

	[Theory]
	[InlineData(MainRoleType.LittleGirl, MainRoleType.StutteringJudge, MainRoleType.WildChild)]
	[InlineData(MainRoleType.LittleGirl, MainRoleType.StutteringJudge, MainRoleType.WolfHound)]
	[InlineData(MainRoleType.LittleGirl, MainRoleType.Cupid, MainRoleType.WildChild)]
	[InlineData(MainRoleType.LittleGirl, MainRoleType.Cupid, MainRoleType.WolfHound)]
	[InlineData(MainRoleType.PrejudicedManipulator, MainRoleType.LittleGirl, MainRoleType.WildChild)]
	[InlineData(MainRoleType.PrejudicedManipulator, MainRoleType.LittleGirl, MainRoleType.WolfHound)]
	public void Rehydration_CannotSkipRequiredIdentification(
		MainRoleType firstRole, MainRoleType requiredRole, MainRoleType redirectedRole)
	{
		var (service, gameId, pending) = StartAtSecondIdentification(
			firstRole, requiredRole, restore: false, extraRole: redirectedRole);
		var save = service.SerializeSession(gameId);
		var restored = new GameService();
		restored.RehydrateSession(save).Should().Be(gameId);
		var required = InstructionAssert.ExpectType<SelectPlayersInstruction>(
			restored.GetCurrentInstruction(gameId));
		required.InstructionId.Should().Be(pending.InstructionId);
		required.RoleIdentification.Should().Be(requiredRole);
		var holder = restored.GetGameStateView(gameId)!.GetPlayers().ElementAt(1);
		var response = IdentifyFirstHolder(restored, gameId, required, holder.Id);
		if (requiredRole == MainRoleType.Cupid)
		{
			var wake = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
				restored.ProcessInstruction(gameId, response));
			wake.Semantic.Should().Be(ModeratorInstructionSemantic.WakeRole);
			response = wake.CreateResponse();
		}
		var next = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			restored.ProcessInstruction(gameId, response));
		if (requiredRole == MainRoleType.Cupid)
		{
			next.Semantic.Should().Be(ModeratorInstructionSemantic.SelectCupidLovers);
		}
		else
		{
			next.RoleIdentification.Should().Be(redirectedRole);
		}

		AssertRedirectRejected(save, gameId, pending, redirectedRole);
	}

	[Theory]
	[InlineData(MainRoleType.WildChild)]
	[InlineData(MainRoleType.WolfHound)]
	public void Elder_HasNoFirstNightCallBeforeIdentification(MainRoleType nextRole)
	{
		var (service, gameId, pending) = StartAtSecondIdentification(
			MainRoleType.StutteringJudge, nextRole, restore: true, extraRole: MainRoleType.Elder);
		var holder = service.GetGameStateView(gameId)!.GetPlayers().ElementAt(1);
		var result = service.ProcessInstruction(gameId, pending.CreateResponse([holder.Id]));
		result.IsSuccess.Should().BeTrue();
		result.ModeratorInstruction!.Semantic.Should().Be(nextRole == MainRoleType.WildChild
			? ModeratorInstructionSemantic.SelectWildChildModel
			: ModeratorInstructionSemantic.ChooseWolfHoundAlignment);
	}

	[Theory]
	[InlineData(MainRoleType.PrejudicedManipulator)]
	[InlineData(MainRoleType.LittleGirl)]
	[InlineData(MainRoleType.BearTamer)]
	public void ThiefAcquiringIdentificationOnlyRole_SkipsStraightToDefender(MainRoleType role)
	{
		var (service, gameId, defender) = StartAfterThiefExchange(
			MainRoleType.Defender, role, MainRoleType.SimpleVillager);
		var players = service.GetGameStateView(gameId)!.GetPlayers().ToArray();
		players[1].State.ModeratorKnownRole.Should().Be(role);
		defender.PrivateInstruction.Should().Be(
			GameStrings.RoleSingleIdentificationPrompt.Format(MainRoleType.Defender.GetPublicName()));

		var target = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, defender.CreateResponse([players[0].Id])));
		target.Semantic.Should().Be(ModeratorInstructionSemantic.SelectDefenderTarget);
	}

	[Fact]
	public void ThiefAcquiringJudge_ReturnsToSleepAtPrivateSignalSetup()
	{
		var (service, gameId, wake) = StartAtKnownHolderWake(
			MainRoleType.LittleGirl, MainRoleType.StutteringJudge);
		var judge = service.GetGameStateView(gameId)!.GetPlayers().ElementAt(1);
		wake.PublicAnnouncement.Should().Be(
			GameStrings.RoleWakesUp.Format(GameStrings.StutteringJudgeRoleName));
		var setup = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			service.ProcessInstruction(gameId, wake.CreateResponse()));

		setup.Semantic.Should().Be(ModeratorInstructionSemantic.EstablishStutteringJudgeSignal);
		setup.PublicAnnouncement.Should().BeNull();
		setup.PrivateInstruction.Should().Be(GameStrings.StutteringJudgeSignalSetupAndSleepInstruction);
		setup.AffectedPlayerIds.Should().Equal(judge.Id);

		var group = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, setup.CreateResponse()));
		group.Semantic.Should().Be(ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup);
		service.GetGameStateView(gameId)!.GameHistoryLog
			.OfType<StutteringJudgeSignalEstablishedLogEntry>()
			.Should().ContainSingle().Which.JudgePlayerId.Should().Be(judge.Id);
	}

	[Theory]
	[InlineData(MainRoleType.WildChild)]
	[InlineData(MainRoleType.WolfHound)]
	public void PrejudicedManipulator_SkipsAlreadyKnownLittleGirl(MainRoleType nextRole)
	{
		var (service, gameId, manipulator) = StartAfterThiefExchange(
			MainRoleType.PrejudicedManipulator, MainRoleType.LittleGirl, nextRole);
		var players = service.GetGameStateView(gameId)!.GetPlayers().ToArray();
		players[1].State.ModeratorKnownRole.Should().Be(MainRoleType.LittleGirl);
		var next = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, manipulator.CreateResponse([players[0].Id])));
		next.RoleIdentification.Should().Be(nextRole);
		var restored = new GameService();
		restored.RehydrateSession(service.SerializeSession(gameId)).Should().Be(gameId);
		var pending = InstructionAssert.ExpectType<SelectPlayersInstruction>(
			restored.GetCurrentInstruction(gameId));
		pending.InstructionId.Should().Be(next.InstructionId);
		pending.RoleIdentification.Should().Be(nextRole);
		var result = restored.ProcessInstruction(gameId, pending.CreateResponse([players[3].Id]));
		result.IsSuccess.Should().BeTrue();
		result.ModeratorInstruction!.Semantic.Should().Be(nextRole == MainRoleType.WildChild
			? ModeratorInstructionSemantic.SelectWildChildModel
			: ModeratorInstructionSemantic.ChooseWolfHoundAlignment);
	}

	private static void AssertRedirectRejected(
		string save, Guid gameId, SelectPlayersInstruction pending, MainRoleType redirectedRole)
	{
		var payload = RecoveryPayloadTestDriver.Parse(save);
		payload.AcceptedObservationRecoveryCursor!.ContinuationRole = redirectedRole;
		payload.WithPendingInstruction(new SelectPlayersInstruction(
			pending.Semantic, pending.SelectablePlayerIds.ToHashSet(), pending.CountConstraint,
			pending.PublicAnnouncement, pending.PrivateInstruction, pending.AffectedPlayerIds,
			redirectedRole, pending.InstructionId));

		AssertRejected(payload, gameId);
	}

	private static GameSessionConfig CreateFiveSeatGame(params MainRoleType[] roles)
	{
		var (roster, partition) = CreateRoster(roles);
		return new GameSessionConfig(roster, [.. roles], publicGroupPartition: partition);
	}

	private static (GameSessionPlayerConfig[] Roster, PublicGroupPartition? Partition)
		CreateRoster(MainRoleType[] roles)
	{
		string[] names = ["Ana", "Bruno", "Clara", "Diogo", "Eva"];
		var roster = names.Select(name => new GameSessionPlayerConfig(Guid.NewGuid(), name)).ToArray();
		var partition = roles.Contains(MainRoleType.PrejudicedManipulator)
			? PublicGroupPartition.Create(
				roster.Select(player => player.Id),
				roster.Take(2).Select(player => player.Id),
				roster.Skip(2).Select(player => player.Id))
			: null;
		return (roster, partition);
	}

	private static (GameService Service, Guid GameId, SelectPlayersInstruction First)
		StartAfterThiefExchange(MainRoleType firstRole, MainRoleType acquiredRole, MainRoleType otherRole)
	{
		MainRoleType[] roles =
		[
			firstRole, MainRoleType.Thief, MainRoleType.SimpleWerewolf,
			otherRole, MainRoleType.SimpleVillager,
			acquiredRole, MainRoleType.SimpleVillager
		];
		var cards = roles.Select(role => new PhysicalCharacterCard(Guid.NewGuid(), role)).ToArray();
		var lockIn = new RoleLockIn(1, 5, cards, cards.Take(5).Select(card => card.Id),
			cards[5].Id, cards[6].Id);
		var (roster, partition) = CreateRoster(roles);
		var service = new GameService();
		var start = service.StartNewGame(new GameSessionConfig(
			roster, lockIn, publicGroupPartition: partition));
		var gameId = start.GameGuid;
		var players = service.GetGameStateView(gameId)!.GetPlayers().ToArray();
		var night = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			service.ProcessInstruction(gameId, start.CreateResponse()));
		var thief = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, night.CreateResponse()));
		var offer = InstructionAssert.ExpectSuccessWithType<SelectOptionsInstruction>(
			service.ProcessInstruction(gameId, thief.CreateResponse([players[1].Id])));
		var sleep = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			service.ProcessInstruction(gameId, offer.CreateResponse(ThiefOfferOptionIds.Offer1)));
		var first = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, sleep.CreateResponse()));
		first.RoleIdentification.Should().Be(firstRole);
		return (service, gameId, first);
	}

	private static (GameService Service, Guid GameId, ConfirmationInstruction Wake)
		StartAtKnownHolderWake(MainRoleType firstRole, MainRoleType acquiredRole)
	{
		var (service, gameId, first) = StartAfterThiefExchange(
			firstRole, acquiredRole, MainRoleType.SimpleVillager);
		var players = service.GetGameStateView(gameId)!.GetPlayers().ToArray();
		var response = IdentifyFirstHolder(service, gameId, first, players[0].Id);
		var wake = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			service.ProcessInstruction(gameId, response));
		wake.Semantic.Should().Be(ModeratorInstructionSemantic.WakeRole);
		return (service, gameId, wake);
	}

	private static void AssertRejected(RecoveryPayloadTestDriver payload, Guid gameId)
	{
		var restored = new GameService();
		Action rehydrate = () => restored.RehydrateSession(payload.Serialize());
		rehydrate.Should().Throw<InvalidOperationException>();
		restored.GetGameStateView(gameId).Should().BeNull();
	}

	private static ModeratorResponse IdentifyFirstHolder(
		GameService service, Guid gameId, SelectPlayersInstruction first, Guid firstId)
	{
		var response = first.CreateResponse([firstId]);
		if (first.RoleIdentification == MainRoleType.StutteringJudge)
		{
			var setup = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
				service.ProcessInstruction(gameId, response));
			setup.Semantic.Should().Be(ModeratorInstructionSemantic.EstablishStutteringJudgeSignal);
			response = setup.CreateResponse();
		}

		return response;
	}

	private static (GameService Service, Guid GameId, SelectPlayersInstruction Identification)
		StartAtSecondIdentification(MainRoleType firstRole, MainRoleType secondRole,
			bool restore, MainRoleType extraRole = MainRoleType.SimpleVillager,
			MainRoleType otherRole = MainRoleType.SimpleVillager)
	{
		var service = new GameService();
		var start = service.StartNewGame(CreateFiveSeatGame(
			firstRole, secondRole, MainRoleType.SimpleWerewolf, otherRole, extraRole));
		var gameId = start.GameGuid;
		var firstId = service.GetGameStateView(gameId)!.GetPlayers().First().Id;
		var night = InstructionAssert.ExpectSuccessWithType<ConfirmationInstruction>(
			service.ProcessInstruction(gameId, start.CreateResponse()));
		var first = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, night.CreateResponse()));
		first.RoleIdentification.Should().Be(firstRole);
		var response = IdentifyFirstHolder(service, gameId, first, firstId);
		var second = InstructionAssert.ExpectSuccessWithType<SelectPlayersInstruction>(
			service.ProcessInstruction(gameId, response));
		second.Semantic.Should().Be(ModeratorInstructionSemantic.IdentifyRoleHolders);
		second.RoleIdentification.Should().Be(secondRole);
		second.CountConstraint.Should().Be(NumberRangeConstraint.Single);
		if (restore)
		{
			var payload = service.SerializeSession(gameId);
			service = new GameService();
			service.RehydrateSession(payload).Should().Be(gameId);
		}

		var pending = InstructionAssert.ExpectType<SelectPlayersInstruction>(
			service.GetCurrentInstruction(gameId));
		pending.InstructionId.Should().Be(second.InstructionId);
		pending.RoleIdentification.Should().Be(secondRole);
		pending.SelectablePlayerIds.Should().BeEquivalentTo(second.SelectablePlayerIds);
		var session = service.GetGameStateView(gameId)!;
		session.GetPlayerState(firstId).ModeratorKnownRole.Should().Be(firstRole);
		session.GetPlayerState(firstId).PubliclyRevealedRole.Should().BeNull();
		session.GameHistoryLog.OfType<RoleIdentificationLogEntry>()
			.Should().ContainSingle().Which.PlayerIds.Should().Equal(firstId);
		if (firstRole == MainRoleType.StutteringJudge)
		{
			session.GameHistoryLog.OfType<StutteringJudgeSignalEstablishedLogEntry>()
				.Should().ContainSingle().Which.JudgePlayerId.Should().Be(firstId);
		}
		var history = session.GameHistoryLog.ToArray();
		Action stale = () => service.ProcessInstruction(gameId, response);
		stale.Should().Throw<InvalidOperationException>();
		Action mismatched = () => service.ProcessInstruction(gameId, new ModeratorResponse
		{
			InstructionId = pending.InstructionId,
			Type = ExpectedInputType.Continue
		});
		mismatched.Should().Throw<InvalidOperationException>();
		service.GetCurrentInstruction(gameId)!.InstructionId.Should().Be(pending.InstructionId);
		session.GameHistoryLog.Should().Equal(history);
		return (service, gameId, pending);
	}
}
