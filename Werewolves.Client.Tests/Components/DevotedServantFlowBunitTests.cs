using System.Reflection;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Werewolves.Client.Fixtures;
using Werewolves.Client.Components.Game.Views;
using Werewolves.Client.Components.Pages;
using Werewolves.Client.Resources;
using Werewolves.Client.Services;
using Werewolves.Client.Testing;
using Werewolves.Client.Tests.Helpers;
using Werewolves.Core.GameLogic.Services;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Extensions;
using Werewolves.Core.StateModels.Log;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Models.Instructions;
using Werewolves.Core.StateModels.Resources;
using Xunit;
using Html = Werewolves.Client.Tests.Helpers.ClientTestReferences.Html;
using PlayerNames = Werewolves.Client.Tests.Helpers.ClientTestReferences.PlayerNames;

namespace Werewolves.Client.Tests.Components;

public sealed class DevotedServantFlowBunitTests
{
	private const string GroupRole = "group";

	[Fact]
	public async Task PublicVoteWindow_DashboardRefreshesKeepTheSelectedServantUntilTheReveal()
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var game = context.Services.GetRequiredService<GameClientManager>();
		var scenario = AdvanceToVoteWindow(game);
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		Servant().Click();

		dashboard.Find($"[aria-label='{ClientStrings.Dashboard_AudioMute}']").Click();
		Servant().GetAttribute(Html.Attributes.AriaSelected).Should().Be(Html.AriaValues.True);
		dashboard.Find($"[aria-label='{ClientStrings.Dashboard_AudioUnmute}']").Click();
		dashboard.Find($"[data-testid='{ModeratorUiTestIds.InstructionBlock}']").Click();
		foreach (var tab in new[] { ClientStrings.Dashboard_TabStats, ClientStrings.Dashboard_TabRoster })
		{
			ClickTab(tab);
			ClickTab(ClientStrings.Dashboard_TabAction);
			Servant().GetAttribute(Html.Attributes.AriaSelected).Should().Be(Html.AriaValues.True);
		}

		var button = dashboard.Find($"[data-testid='{ModeratorUiTestIds.HoldButton}']");
		button.TextContent.Should().Contain(ClientStrings.SelectPlayers_SubmitButton);
		var hold = RenderedHoldButtonDriver.StartHoldAsync(button);
		await RenderedHoldButtonDriver.FlushAsync(dashboard);
		dashboard.FindButtonByAccessibleName(ClientStrings.Dashboard_AudioMute).Click();
		timing.AdvanceBy(RenderedHoldButtonDriver.HoldDuration - TimeSpan.FromMilliseconds(1));
		await RenderedHoldButtonDriver.FlushAsync(dashboard);
		game.CurrentInstruction!.InstructionId.Should().Be(scenario.Window.InstructionId);
		Servant().GetAttribute(Html.Attributes.AriaSelected).Should().Be(Html.AriaValues.True);
		timing.AdvanceBy(TimeSpan.FromMilliseconds(1));
		await RenderedHoldButtonDriver.FlushAsync(dashboard);

		game.CurrentSession!.GameHistoryLog.OfType<DevotedServantPublicSelfRevealCommittedLogEntry>()
			.Should().ContainSingle().Which.ActingPlayerId.Should().Be(scenario.ActorId);
		game.CurrentInstruction.Semantic.Should().Be(ModeratorInstructionSemantic.RecordDevotedServantAcquiredCard);
		timing.AdvanceBy(RenderedHoldButtonDriver.SuccessFlashDuration);
		await hold;

		AngleSharp.Dom.IElement Servant() =>
			dashboard.FindAll(Html.Selectors.ElementWithRole(Html.Elements.ListItem, Html.Roles.Option))
				.Single(player => player.TextContent.Contains(PlayerNames.Diana, StringComparison.CurrentCulture));

		void ClickTab(string label) => dashboard.FindAll(Html.Selectors.Button)
			.Single(button => button.TextContent.Trim() == label).Click();
	}

	[Fact]
	public async Task PublicVoteWindow_DeselectingDuringAHoldNeedsAFreshContinueAndLeavesThePowerUnused()
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var game = context.Services.GetRequiredService<GameClientManager>();
		AdvanceToVoteWindow(game);
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		dashboard.FindAll(Html.Selectors.ElementWithRole(Html.Elements.ListItem, Html.Roles.Option))
			.Single(player => player.TextContent.Contains(PlayerNames.Diana, StringComparison.CurrentCulture)).Click();

		await DashboardHoldBunitTests.InterruptHoldBeforeCompletion(dashboard, timing, game,
			() => dashboard.Find("[role=option][aria-selected=true]").Click());

		dashboard.FindAll("[role=option][aria-selected=true]").Should().BeEmpty();
		var button = dashboard.Find($"[data-testid='{ModeratorUiTestIds.HoldButton}']");
		button.TextContent.Should().Contain(ClientStrings.Dashboard_ContinueButton);
		await RenderedHoldButtonDriver.CompleteHoldAsync(dashboard, button, timing);
		game.CurrentSession!.GameHistoryLog.OfType<DevotedServantPublicSelfRevealCommittedLogEntry>().Should().BeEmpty();
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.AssignDayVoteTargetRole);
	}

	[Fact]
	public async Task VoteTarget_ChangingThePrintedRoleRequiresAFreshHoldBeforePublicReveal()
	{
		using var context = new ModeratorComponentTestContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var game = context.Services.GetRequiredService<GameClientManager>();
		var scenario = AdvanceToVoteWindow(game);
		game.ProcessInput(scenario.Window.CreateContinueResponse()).IsSuccess.Should().BeTrue();
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		Role(MainRoleType.DevotedServant).Click();

		await DashboardHoldBunitTests.InterruptHoldBeforeCompletion(dashboard, timing, game,
			() => Role(MainRoleType.SimpleVillager).Click());

		game.CurrentSession!.GetPlayerState(scenario.TargetId).PubliclyRevealedRole.Should().BeNull();
		Role(MainRoleType.SimpleVillager).GetAttribute(Html.Attributes.AriaPressed).Should().Be(Html.AriaValues.True);
		await RenderedHoldButtonDriver.CompleteHoldAsync(dashboard,
			dashboard.Find($"[data-testid='{ModeratorUiTestIds.HoldButton}']"), timing);
		game.CurrentSession.GetPlayerState(scenario.TargetId).PubliclyRevealedRole.Should().Be(MainRoleType.SimpleVillager);
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.AnnounceDayElimination);

		AngleSharp.Dom.IElement Role(MainRoleType role) => dashboard.FindAll(Html.Selectors.Button)
			.Single(button => button.TextContent.Trim() == role.GetPublicName());
	}

	[Fact]
	public async Task PublicVoteWindow_NoActorSelected_RendersOneWayContinueAndSubmitsCorrelatedResponse()
	{
		var timing = new ControlledHoldButtonTiming();
		using var context = new ModeratorComponentTestContext();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var targetId = Guid.NewGuid();
		var firstActorId = Guid.NewGuid();
		var secondActorId = Guid.NewGuid();
		var responses = new List<ModeratorResponse>();
		var instruction = CreateVoteWindowInstruction(
			targetId,
			[firstActorId, secondActorId]);
		var roster = new[]
		{
			CreateRosterEntry(targetId, 1, PlayerNames.Ana),
			CreateRosterEntry(secondActorId, 2, PlayerNames.Bruno),
			CreateRosterEntry(firstActorId, 3, PlayerNames.Carla)
		};

		var cut = RenderInstruction(context, instruction, roster, responses);

		var actorOptions = cut.FindAll(
			$"{Html.Elements.ListItem}[role='{Html.Roles.Option}']");
		actorOptions.Should().HaveCount(2);
		actorOptions[0].TextContent.Should().Contain(PlayerNames.Bruno);
		actorOptions[1].TextContent.Should().Contain(PlayerNames.Carla);
		var holdButton = FindHoldButton(cut);
		holdButton.TextContent.Should().Contain(ClientStrings.Dashboard_ContinueButton);

		await RenderedHoldButtonDriver.CompleteHoldAsync(cut, holdButton, timing);

		var response = responses.Should().ContainSingle().Subject;
		response.InstructionId.Should().Be(instruction.InstructionId);
		response.Type.Should().Be(ExpectedInputType.Continue);
		response.SelectedPlayerIds.Should().BeNull();
		response.AssignedPlayerRoles.Should().BeNull();
		response.SelectedOptionIds.Should().BeNull();
	}

	[Fact]
	public async Task PublicVoteWindow_SelectedActor_SubmitsOnlyThatPublicSelfReveal()
	{
		var timing = new ControlledHoldButtonTiming();
		using var context = new ModeratorComponentTestContext();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var targetId = Guid.NewGuid();
		var actorId = Guid.NewGuid();
		var responses = new List<ModeratorResponse>();
		var instruction = CreateVoteWindowInstruction(targetId, [actorId]);
		var roster = new[]
		{
			CreateRosterEntry(targetId, 1, PlayerNames.Ana),
			CreateRosterEntry(actorId, 11, PlayerNames.Bruno)
		};
		var cut = RenderInstruction(context, instruction, roster, responses);
		var actorOption = cut.Find(
			$"{Html.Elements.ListItem}[role='{Html.Roles.Option}']");

		actorOption.QuerySelector(".ww-seat-number")!.TextContent.Trim().Should().Be("31");
		actorOption.Click();

		actorOption.GetAttribute(Html.Attributes.AriaSelected)
			.Should().Be(Html.AriaValues.True);
		var holdButton = FindHoldButton(cut);
		holdButton.TextContent.Should().Contain(ClientStrings.SelectPlayers_SubmitButton);

		await RenderedHoldButtonDriver.CompleteHoldAsync(cut, holdButton, timing);

		var response = responses.Should().ContainSingle().Subject;
		response.InstructionId.Should().Be(instruction.InstructionId);
		response.Type.Should().Be(ExpectedInputType.PlayerSelection);
		response.SelectedPlayerIds.Should().BeEquivalentTo([actorId]);
		response.AssignedPlayerRoles.Should().BeNull();
		response.SelectedOptionIds.Should().BeNull();
	}

	[Fact]
	public async Task AcceptedSelfReveal_RecoversPrivateFixedTargetRoleRecordingThroughGenericRenderer()
	{
		using var saveDirectory = TemporaryDirectory.Create();
		var manager = new GameClientManager(
			new GameService(),
			saveStore: new FileGameSessionSaveStore(saveDirectory.Path));
		var scenario = AdvanceToVoteWindow(manager);

		manager.ProcessInput(
			scenario.Window.CreatePublicSelfRevealResponse(scenario.ActorId))
			.IsSuccess.Should().BeTrue();

		var resumed = new GameClientManager(
			new GameService(),
			saveStore: new FileGameSessionSaveStore(saveDirectory.Path));
		var acquiredCard = resumed.CurrentInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;
		acquiredCard.Semantic.Should().Be(
			ModeratorInstructionSemantic.RecordDevotedServantAcquiredCard);
		acquiredCard.InstructionId.Should().Be(
			manager.CurrentInstruction!.InstructionId);
		acquiredCard.PlayersForAssignment.Should().Equal(scenario.TargetId);
		acquiredCard.AffectedPlayerIds.Should().Equal(
			scenario.ActorId,
			scenario.TargetId);
		var actor = resumed.CurrentRoster.Single(
			entry => entry.PlayerId == scenario.ActorId);
		actor.RoleLabel.Should().Be(MainRoleType.DevotedServant.GetPublicName());
		actor.RoleVisibility.Should().Be(DashboardRoleVisibility.Public);
		var target = resumed.CurrentRoster.Single(
			entry => entry.PlayerId == scenario.TargetId);
		target.RoleVisibility.Should().Be(DashboardRoleVisibility.Unknown);

		var timing = new ControlledHoldButtonTiming();
		using var context = new ModeratorComponentTestContext();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var responses = new List<ModeratorResponse>();
		var cut = RenderInstruction(
			context,
			acquiredCard,
			resumed.CurrentRoster,
			responses);
		var assignmentGroup = cut.FindAll($"[{Html.Attributes.Role}='{GroupRole}']")
			.Single(group =>
				group.GetAttribute(Html.Attributes.AriaLabel) == ClientStrings.AssignRoles_Title);
		assignmentGroup.TextContent.Should().Contain(target.Name);
		assignmentGroup.TextContent.Should().NotContain(actor.Name);
		var printedRole = MainRoleType.SimpleVillager;
		cut.FindAll(Html.Selectors.Button)
			.Single(button => button.TextContent.Contains(
				printedRole.GetPublicName(),
				StringComparison.CurrentCulture))
			.Click();

		await RenderedHoldButtonDriver.CompleteHoldAsync(
			cut,
			FindHoldButton(cut),
			timing);

		var response = responses.Should().ContainSingle().Subject;
		response.InstructionId.Should().Be(acquiredCard.InstructionId);
		response.Type.Should().Be(ExpectedInputType.AssignPlayerRoles);
		response.AssignedPlayerRoles.Should().ContainSingle();
		response.AssignedPlayerRoles![scenario.TargetId].Should().Be(printedRole);
		response.SelectedPlayerIds.Should().BeNull();
		response.SelectedOptionIds.Should().BeNull();
	}

	[Fact]
	public void AcceptedAcquiredCard_RecoversModeratorPrivateRoleWithoutPublicProjectionLeak()
	{
		using var saveDirectory = TemporaryDirectory.Create();
		var manager = new GameClientManager(
			new GameService(),
			saveStore: new FileGameSessionSaveStore(saveDirectory.Path));
		var scenario = AdvanceToVoteWindow(manager);
		manager.ProcessInput(
			scenario.Window.CreatePublicSelfRevealResponse(scenario.ActorId))
			.IsSuccess.Should().BeTrue();
		var acquiredCard = manager.CurrentInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;
		var acquiredPrintedRole = MainRoleType.SimpleVillager;

		manager.ProcessInput(acquiredCard.CreateResponse(new Dictionary<Guid, MainRoleType>
		{
			[scenario.TargetId] = acquiredPrintedRole
		})).IsSuccess.Should().BeTrue();

		var expectedRecoveredInstruction = manager.CurrentInstruction!;
		var resumed = new GameClientManager(
			new GameService(),
			saveStore: new FileGameSessionSaveStore(saveDirectory.Path));
		resumed.CurrentInstruction.Should().NotBeOfType<AssignRolesInstruction>();
		resumed.CurrentInstruction!.GetType().Should().Be(
			expectedRecoveredInstruction.GetType());
		resumed.CurrentInstruction.InstructionId.Should().Be(
			expectedRecoveredInstruction.InstructionId);
		var actor = resumed.CurrentRoster.Single(
			entry => entry.PlayerId == scenario.ActorId);
		actor.RoleLabel.Should().Be(acquiredPrintedRole.GetPublicName());
		actor.RoleVisibility.Should().Be(DashboardRoleVisibility.ModeratorPrivate);
		var actorState = resumed.CurrentSession!
			.GetPlayerState(scenario.ActorId);
		actorState.ModeratorKnownRole.Should().Be(acquiredPrintedRole);
		actorState.PubliclyRevealedRole.Should().Be(MainRoleType.DevotedServant);
		var target = resumed.CurrentRoster.Single(
			entry => entry.PlayerId == scenario.TargetId);
		target.IsDead.Should().BeTrue();

		var publicStats = DashboardStatsSnapshot.FromSession(resumed.CurrentSession);
		var publicRoles = publicStats.RoleGroups
			.SelectMany(group => group.Roles)
			.ToArray();
		publicRoles.Should().NotContain(
			role => role.Role == MainRoleType.DevotedServant,
			"the discarded Servant card is no longer held");
		publicRoles.Should().NotContain(role => role.Role == acquiredPrintedRole);
	}

	[Fact]
	public void LaterDawnDeath_AsksForTheHeldCardInPortugueseAndOnlyThenCountsItPublicly()
	{
		using var context = new ModeratorComponentTestContext();
		var manager = context.Services.GetRequiredService<GameClientManager>();
		var scenario = AdvanceToVoteWindow(manager);
		manager.ProcessInput(scenario.Window.CreatePublicSelfRevealResponse(scenario.ActorId))
			.IsSuccess.Should().BeTrue();
		var acquiredCard = manager.CurrentInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;
		manager.ProcessInput(acquiredCard.CreateResponse(new Dictionary<Guid, MainRoleType>
		{
			[scenario.TargetId] = MainRoleType.SimpleVillager
		})).IsSuccess.Should().BeTrue();
		var werewolfId = manager.CurrentSession!.GetPlayers().First().Id;

		for (var step = 0;
			manager.CurrentInstruction?.Semantic != ModeratorInstructionSemantic.AssignDawnVictimRoles &&
				step < 30;
			step++)
		{
			switch (manager.CurrentInstruction)
			{
				case ConfirmationInstruction confirmation:
					manager.ProcessInput(confirmation.CreateResponse()).IsSuccess.Should().BeTrue();
					break;
				case SelectPlayersInstruction
				{
					Semantic: ModeratorInstructionSemantic.SelectWerewolfVictim
				} victimSelection:
					manager.ProcessInput(victimSelection.CreateResponse([scenario.ActorId]))
						.IsSuccess.Should().BeTrue();
					break;
				case SelectPlayersInstruction
				{
					Semantic: ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup
				} observation:
					manager.ProcessInput(observation.CreateResponse([werewolfId]))
						.IsSuccess.Should().BeTrue();
					break;
				default:
					throw new InvalidOperationException(
						$"Unexpected instruction {manager.CurrentInstruction?.GetType().Name} " +
						$"({manager.CurrentInstruction?.Semantic}).");
			}
		}

		var reveal = manager.CurrentInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		reveal.Semantic.Should().Be(ModeratorInstructionSemantic.AssignDawnVictimRoles);
		reveal.AffectedPlayerIds.Should().Equal(scenario.ActorId);
		var servantName = manager.CurrentSession!.GetPlayer(scenario.ActorId).Name;
		DashboardStatsSnapshot.FromSession(manager.CurrentSession).RoleGroups
			.SelectMany(group => group.Roles)
			.Should().BeEmpty("neither the discarded nor the held card is public yet");
		var responses = new List<ModeratorResponse>();
		var cut = RenderInstruction(context, reveal, manager.CurrentRoster, responses);

		cut.Markup.Should().Contain(servantName);
		cut.Markup.Should().Contain(MainRoleType.SimpleVillager.GetPublicName());
		cut.Markup.Should().NotContain(MainRoleType.DevotedServant.GetPublicName());

		manager.ProcessInput(reveal.CreateResponse()).IsSuccess.Should().BeTrue();
		var servant = manager.CurrentSession!.GetPlayerState(scenario.ActorId);
		servant.PubliclyRevealedRole.Should().Be(MainRoleType.SimpleVillager);
		servant.Health.Should().Be(PlayerHealth.Dead);
		manager.CurrentSession.GameHistoryLog.OfType<RoleRevealLogEntry>()
			.Should().NotContain(entry => entry.RevealedRoles.ContainsKey(scenario.TargetId));
	}

	[Fact]
	public void HeldVillageIdiot_DashboardSummaryAndBreakdownCountTheSamePublicRoles()
	{
		using var context = new ModeratorComponentTestContext();
		var manager = context.Services.GetRequiredService<GameClientManager>();
		var scenario = AdvanceToVoteWindow(
			manager,
			[
				PlayerNames.Ana,
				PlayerNames.Bruno,
				PlayerNames.Catarina,
				PlayerNames.Diana,
				PlayerNames.Eduardo,
				PlayerNames.Filipe,
				PlayerNames.Eva,
				PlayerNames.Lobo
			],
			[
				MainRoleType.SimpleWerewolf,
				MainRoleType.DevotedServant,
				MainRoleType.VillageIdiot,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager
			]);
		var players = manager.CurrentSession!.GetPlayers().ToArray();
		var werewolfId = players[0].Id;
		manager.ProcessInput(scenario.Window.CreatePublicSelfRevealResponse(scenario.ActorId))
			.IsSuccess.Should().BeTrue();
		var acquiredCard = manager.CurrentInstruction.Should()
			.BeOfType<AssignRolesInstruction>().Subject;
		manager.ProcessInput(acquiredCard.CreateResponse(new Dictionary<Guid, MainRoleType>
		{
			[scenario.TargetId] = MainRoleType.VillageIdiot
		})).IsSuccess.Should().BeTrue();

		var servant = manager.CurrentRoster.Single(entry => entry.PlayerId == scenario.ActorId);
		servant.RoleVisibility.Should().Be(DashboardRoleVisibility.ModeratorPrivate);
		servant.RoleLabel.Should().Be(MainRoleType.VillageIdiot.GetPublicName());
		AssertPublicRoleTotals(context, 0);

		DriveUntil(manager, werewolfId, players[4].Id, ModeratorInstructionSemantic.RecordDayVote);
		var vote = manager.CurrentInstruction.Should().BeOfType<SelectPlayersInstruction>().Subject;
		manager.ProcessInput(vote.CreateResponse([scenario.ActorId])).IsSuccess.Should().BeTrue();
		DriveUntil(manager, werewolfId, players[4].Id, ModeratorInstructionSemantic.StartNight);
		var pardoned = manager.CurrentSession!.GetPlayerState(scenario.ActorId);
		pardoned.Health.Should().Be(PlayerHealth.Alive);
		pardoned.PubliclyRevealedRole.Should().Be(MainRoleType.VillageIdiot);
		pardoned.HasVotingRight.Should().BeFalse();
		AssertPublicRoleTotals(context, 1);

		DriveUntil(manager, werewolfId, scenario.ActorId, ModeratorInstructionSemantic.RecordDayVote);
		manager.CurrentSession!.GetPlayerState(scenario.ActorId).Health.Should().Be(PlayerHealth.Dead);
		AssertPublicRoleTotals(context, 0);
	}

	private static void AssertPublicRoleTotals(ModeratorComponentTestContext context, int expected)
	{
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		var summaryLabel = dashboard.FindAll("span")
			.Single(element => element.TextContent.Trim() == ClientStrings.Dashboard_RevealedStatLabel);
		summaryLabel.ParentElement!.QuerySelector("strong")!.TextContent.Trim()
			.Should().Be(expected.ToString(System.Globalization.CultureInfo.CurrentCulture));
		var breakdownTitle = dashboard.FindAll("span")
			.Single(element => element.TextContent.Trim() == ClientStrings.Dashboard_RolesByFactionTitle);
		breakdownTitle.NextElementSibling!.TextContent.Trim().Should().Be(expected == 1
			? ClientStrings.Dashboard_RevealedRoleCountOne
			: ClientStrings.Dashboard_RevealedRoleCountManyFormat.Format(expected));
	}

	private static void DriveUntil(
		GameClientManager manager,
		Guid werewolfId,
		Guid victimId,
		ModeratorInstructionSemantic stop)
	{
		for (var step = 0; step < 60; step++)
		{
			var instruction = manager.CurrentInstruction!;
			if (instruction.Semantic == stop)
			{
				return;
			}

			ModeratorResponse response = instruction switch
			{
				ConfirmationInstruction confirmation => confirmation.CreateResponse(),
				SelectPlayersInstruction
				{
					Semantic: ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup
				} observation => observation.CreateResponse([werewolfId]),
				SelectPlayersInstruction
				{
					Semantic: ModeratorInstructionSemantic.SelectWerewolfVictim
				} victimSelection => victimSelection.CreateResponse([victimId]),
				AssignRolesInstruction assignRoles => assignRoles.CreateResponse(
					assignRoles.PlayersForAssignment.ToDictionary(
						playerId => playerId,
						_ => MainRoleType.SimpleVillager)),
				_ => throw new InvalidOperationException(
					$"Unexpected instruction {instruction.GetType().Name} ({instruction.Semantic}).")
			};
			manager.ProcessInput(response).IsSuccess.Should().BeTrue();
		}

		throw new InvalidOperationException($"{stop} was not reached.");
	}

	private static IRenderedComponent<InstructionRenderer> RenderInstruction(
		ModeratorComponentTestContext context,
		ModeratorInstruction instruction,
		IReadOnlyList<DashboardRosterEntry> roster,
		ICollection<ModeratorResponse> responses) =>
		context.RenderModeratorComponent<InstructionRenderer>(parameters => parameters
			.Add(component => component.Instruction, instruction)
			.Add(component => component.Roster, roster)
			.Add(
				component => component.OnResponse,
				EventCallback.Factory.Create<ModeratorResponse>(new object(), responses.Add)));

	private static AngleSharp.Dom.IElement FindHoldButton(
		IRenderedComponent<InstructionRenderer> cut) =>
		cut.FindAll(Html.Selectors.Button)
			.Single(button =>
				button.GetAttribute(Html.Attributes.AriaLabel) ==
				ClientStrings.Common_HoldToConfirm);

	private static DevotedServantVoteWindowInstruction CreateVoteWindowInstruction(
		Guid targetId,
		HashSet<Guid> selectablePlayerIds) =>
		(DevotedServantVoteWindowInstruction)VoteWindowConstructor.Invoke(
			[targetId, selectablePlayerIds, GameStrings.DevotedServantVoteWindowAnnouncement]);

	private static DashboardRosterEntry CreateRosterEntry(
		Guid playerId,
		int seatNumber,
		string name) =>
		new(
			playerId,
			seatNumber,
			name,
			DashboardRoster.UnknownRoleLabel,
			IsRoleKnown: false,
			DashboardRoster.HealthLabel(PlayerHealth.Alive),
			IsDead: false,
			StatusEffects: [],
			DashboardRoster.NoStatusEffectsLabel);

	private static VoteWindowScenario AdvanceToVoteWindow(
		GameClientManager manager,
		string[]? names = null,
		MainRoleType[]? roles = null)
	{
		var start = manager.StartPreparedGame(
			names ??
			[
				PlayerNames.Ana,
				PlayerNames.Bruno,
				PlayerNames.Catarina,
				PlayerNames.Diana,
				PlayerNames.Eduardo,
				PlayerNames.Filipe
			],
			roles ??
			[
				MainRoleType.SimpleWerewolf,
				MainRoleType.DevotedServant,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager
			]);
		manager.ProcessInput(start.CreateResponse()).IsSuccess.Should().BeTrue();
		var players = manager.CurrentSession!.GetPlayers().ToArray();
		var werewolfId = players[0].Id;
		var dawnVictimId = players[1].Id;

		for (var step = 0; manager.CurrentPhase == GamePhase.Night && step < 20; step++)
		{
			switch (manager.CurrentInstruction)
			{
				case ConfirmationInstruction confirmation:
					manager.ProcessInput(confirmation.CreateResponse())
						.IsSuccess.Should().BeTrue();
					break;
				case SelectPlayersInstruction
				{
					Semantic: ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup
				} observation:
					manager.ProcessInput(observation.CreateResponse([werewolfId]))
						.IsSuccess.Should().BeTrue();
					break;
				case SelectPlayersInstruction
				{
					Semantic: ModeratorInstructionSemantic.SelectWerewolfVictim
				} victimSelection:
					manager.ProcessInput(victimSelection.CreateResponse([dawnVictimId]))
						.IsSuccess.Should().BeTrue();
					break;
				default:
					throw new InvalidOperationException(
						$"Unexpected Night instruction {manager.CurrentInstruction?.GetType().Name} " +
						$"({manager.CurrentInstruction?.Semantic}).");
			}
		}

		for (var step = 0; manager.CurrentPhase == GamePhase.Dawn && step < 20; step++)
		{
			switch (manager.CurrentInstruction)
			{
				case ConfirmationInstruction confirmation:
					manager.ProcessInput(confirmation.CreateResponse())
						.IsSuccess.Should().BeTrue();
					break;
				case AssignRolesInstruction assignRoles:
					manager.ProcessInput(assignRoles.CreateResponse(
						assignRoles.PlayersForAssignment.ToDictionary(
							playerId => playerId,
							_ => MainRoleType.SimpleVillager)))
						.IsSuccess.Should().BeTrue();
					break;
				default:
					throw new InvalidOperationException(
						$"Unexpected Dawn instruction {manager.CurrentInstruction?.GetType().Name} " +
						$"({manager.CurrentInstruction?.Semantic}).");
			}
		}

		manager.CurrentPhase.Should().Be(GamePhase.Day);
		var debate = manager.CurrentInstruction.Should()
			.BeOfType<ConfirmationInstruction>().Subject;
		var vote = manager.ProcessInput(debate.CreateResponse())
			.ModeratorInstruction.Should()
			.BeOfType<SelectPlayersInstruction>().Subject;
		var targetId = players[2].Id;
		var actorId = players[3].Id;
		var window = manager.ProcessInput(vote.CreateResponse([targetId]))
			.ModeratorInstruction.Should()
			.BeOfType<DevotedServantVoteWindowInstruction>().Subject;
		return new VoteWindowScenario(window, actorId, targetId);
	}

	private sealed record VoteWindowScenario(
		DevotedServantVoteWindowInstruction Window,
		Guid ActorId,
		Guid TargetId);

	private sealed class TemporaryDirectory : IDisposable
	{
		private TemporaryDirectory(string path)
		{
			Path = path;
		}

		public string Path { get; }

		public static TemporaryDirectory Create() =>
			new(Directory.CreateTempSubdirectory("werewolves-devoted-servant-client-").FullName);

		public void Dispose()
		{
			if (Directory.Exists(Path))
			{
				Directory.Delete(Path, recursive: true);
			}
		}
	}

	private static readonly ConstructorInfo VoteWindowConstructor =
		typeof(DevotedServantVoteWindowInstruction)
			.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
			.Single(constructor => constructor.GetParameters().Length == 3);
}
