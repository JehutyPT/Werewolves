using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Werewolves.Client.Components;
using Werewolves.Client.Resources;
using Werewolves.Client.Services;
using Werewolves.Client.Testing;
using Werewolves.Client.Tests.Helpers;
using Werewolves.Client.Web.Rehearsal;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Models.Instructions;
using Xunit;

namespace Werewolves.Client.Tests.Services;

public sealed class BrowserRehearsalTests
{
	[Theory]
	[InlineData("")]
	[InlineData("#?qa=victory")]
	[InlineData("?scenario=lobby")]
	[InlineData("?qa=")]
	[InlineData("?qa=1")]
	[InlineData("?qa=unknown")]
	[InlineData("?qa=lobby&qa=dashboard")]
	[InlineData("?qa=victory&other=true")]
	public void OnlyExplicitRehearsalLinksOptIn(string suffix)
	{
		PreviewScenario.FromUri($"https://preview.invalid/{suffix}").Should().BeNull();
	}

	[Fact]
	public void LobbyOpensAnEditableFivePlayerSetupWithoutAGame()
	{
		using var context = new ModeratorComponentTestContext();
		var game = Prepare(context, "lobby");
		var lobby = context.Services.GetRequiredService<LobbySetupState>();

		game.HasActiveSession.Should().BeFalse();
		lobby.PlayerRoster.Should().HaveCount(5);
		lobby.GetRoleCount(MainRoleType.SimpleWerewolf).Should().Be(1);
		lobby.GetRoleCount(MainRoleType.SimpleVillager).Should().Be(4);
		lobby.HasRoleConfigIssues(out _).Should().BeFalse();
		game.TryMoveStagedPlayerDown(lobby, 0).Should().BeTrue();
	}

	[Fact]
	public async Task DashboardOpensNightAndCanContinueToThePackObservation()
	{
		using var context = new ModeratorComponentTestContext();
		var game = Prepare(context, "dashboard");

		var cut = context.RenderModeratorComponent<Routes>(parameters => parameters
			.Add(component => component.OpenPreparedSession, true));
		cut.FindAll($"[data-testid='{ModeratorUiTestIds.DashboardShell}']").Should().ContainSingle();
		var night = game.CurrentInstruction.Should().BeOfType<ConfirmationInstruction>().Subject;
		night.Semantic.Should().Be(ModeratorInstructionSemantic.StartNight);
		var result = await cut.InvokeAsync(() => game.ProcessInput(night.CreateResponse()));
		result.IsSuccess.Should().BeTrue();
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.ObserveWerewolfFactionAgentGroup);
	}

	[Fact]
	public void VictimOpensAfterThePackObservationAndCanCommitOneEligibleVictim()
	{
		using var context = new ModeratorComponentTestContext();
		var game = Prepare(context, "victim");

		var choice = game.CurrentInstruction.Should().BeOfType<SelectPlayersInstruction>().Subject;
		choice.Semantic.Should().Be(ModeratorInstructionSemantic.SelectWerewolfVictim);
		var nonAgents = game.CurrentSession!.GetPlayers().Skip(2).Select(player => player.Id).ToArray();
		choice.SelectablePlayerIds.Should().BeEquivalentTo(nonAgents);
		game.ProcessInput(choice.CreateResponse([nonAgents[0]])).IsSuccess.Should().BeTrue();
		game.CurrentInstruction!.Semantic.Should().Be(ModeratorInstructionSemantic.PutRoleToSleep);
	}

	[Fact]
	public void VictoryProvidesAFinishedGameWithoutCreatingARecentSetup()
	{
		using var context = new ModeratorComponentTestContext();
		var game = Prepare(context, "victory");

		game.CurrentInstruction.Should().BeOfType<FinishedGameConfirmationInstruction>();
		var cut = context.RenderModeratorComponent<Routes>(parameters => parameters
			.Add(component => component.OpenPreparedSession, true));
		cut.Find("h1").TextContent.Should().Be(ClientStrings.Victory_Title);
		context.Services.GetRequiredService<IRecentSetupStore>().Load().Should().BeEmpty();
		cut.FindAll("button").Single(button =>
			button.TextContent.Trim() == ClientStrings.Victory_ReturnToLobbyButton).Click();
		cut.Find("h1").TextContent.Should().Be(ClientStrings.LobbyRoster_Title);
		game.HasActiveSession.Should().BeFalse();
		context.Services.GetRequiredService<LobbySetupState>().PlayerRoster.Should().HaveCount(5);
	}

	[Fact]
	public void ARehearsalCannotReplaceAnExistingSession()
	{
		using var context = new ModeratorComponentTestContext();
		var game = Prepare(context, "dashboard");
		var saved = context.Services.GetRequiredService<IGameSessionSaveStore>();
		var before = saved.Load();
		var instruction = game.CurrentInstruction;

		Action replace = () => Prepare(context, "victory");

		replace.Should().Throw<InvalidOperationException>();
		saved.Load().Should().Be(before);
		game.CurrentInstruction.Should().BeSameAs(instruction);
	}

	[Fact]
	public void ARehearsalCannotReplaceAnEditedLobby()
	{
		using var context = new ModeratorComponentTestContext();
		var lobby = context.Services.GetRequiredService<LobbySetupState>();
		lobby.AddPlayer("Rita");

		Action replace = () => Prepare(context, "dashboard");

		replace.Should().Throw<InvalidOperationException>();
		lobby.PlayerNames.Should().Equal("Rita");
		context.Services.GetRequiredService<IGameSessionSaveStore>().Load().Should().BeNull();
	}

	private static GameClientManager Prepare(ModeratorComponentTestContext context, string query)
	{
		var game = context.Services.GetRequiredService<GameClientManager>();
		var lobby = context.Services.GetRequiredService<LobbySetupState>();
		var scenario = PreviewScenario.FromUri($"https://preview.invalid/?qa={query}");
		scenario.Should().HaveValue();
		PreviewScenario.Seed(scenario!.Value, lobby, game);
		return game;
	}
}
