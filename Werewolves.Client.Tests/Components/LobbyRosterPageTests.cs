using System.Globalization;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Werewolves.Client.Components.Pages;
using Werewolves.Client.Resources;
using Werewolves.Client.Services;
using Werewolves.Client.Tests.Helpers;
using Xunit;

namespace Werewolves.Client.Tests.Components;

public class LobbyRosterPageTests
{
	[Fact]
	public void RosterDrop_MovesThePlayerOnceAndIgnoresARepeatFromTheOldOrder()
	{
		using var context = new ModeratorComponentTestContext();
		var lobby = context.Services.GetRequiredService<LobbySetupState>();
		foreach (var name in new[] { "Ana", "Bruno", "Carla", "Diana", "Eva", "Filipe" })
		{
			lobby.AddPlayer(name);
		}
		var cut = context.RenderModeratorComponent<LobbyRosterPage>();
		cut.Find("#player-name").Input("Inês");
		var drop = new RosterDropEventArgs
		{
			Order = lobby.PlayerRoster.Select(player => player.Id).ToArray(),
			From = 5,
			To = 0
		};

		cut.Find("ol").TriggerEvent("onrosterdrop", drop);
		cut.Find("ol").TriggerEvent("onrosterdrop", drop);

		cut.FindAll(".ww-player-name").Select(row => row.TextContent)
			.Should().Equal("Filipe", "Ana", "Bruno", "Carla", "Diana", "Eva");
		cut.FindAll(".ww-seat-number").Select(seat => seat.TextContent.Trim())
			.Should().Equal("11", "12", "13", "14", "15", "21");
		cut.Find("#player-name").GetAttribute("value").Should().Be("Inês");
	}

	[Fact]
	public void NecklacesStayWithSeatsWhenPlayersMoveOrLeave()
	{
		using var context = new ModeratorComponentTestContext();
		var lobby = context.Services.GetRequiredService<LobbySetupState>();
		foreach (var name in new[] { "Ana", "Bruno", "Carla", "Diana", "Eva", "Filipe" })
		{
			lobby.AddPlayer(name).Should().Be(AddPlayerResult.Success);
		}
		var cut = context.RenderModeratorComponent<LobbyRosterPage>();

		string[] Labels() => cut.FindAll(".ww-seat-number").Select(seat => seat.TextContent.Trim()).ToArray();
		Labels().Should().Equal("11", "12", "13", "14", "15", "21");

		cut.Find($"button[aria-label='{Format(ClientStrings.LobbyRoster_MoveUpAriaFormat, "Filipe")}']").Click();
		Labels().Should().Equal("11", "12", "13", "14", "15", "21");
		cut.FindAll(".ww-player-name").Select(row => row.TextContent)
			.Should().Equal("Ana", "Bruno", "Carla", "Diana", "Filipe", "Eva");

		cut.Find($"button[aria-label='{Format(ClientStrings.LobbyRoster_RemoveAriaFormat, "Filipe")}']").Click();
		Labels().Should().Equal("11", "12", "13", "14", "15");
		cut.FindAll(".ww-player-name").Last().TextContent.Should().Be("Eva");
	}

	[Fact]
	public void AddControl_AddsPlayerWithIconOnlyLabelAndKeepsLocalizedRosterActions()
	{
		using var context = new ModeratorComponentTestContext();
		var cut = context.RenderModeratorComponent<LobbyRosterPage>();
		var addButton = cut.Find(".ww-add-row button[type='submit']");

		addButton.TextContent.Trim().Should().Be("+");
		addButton.GetAttribute("aria-label").Should().Be(ClientStrings.LobbyRoster_AddButton);
		addButton.GetAttribute("title").Should().Be(ClientStrings.LobbyRoster_AddButton);

		const string playerName = "Alexandra da Silva com um nome muito comprido";
		cut.Find("#player-name").Input(playerName);
		addButton.Click();

		cut.Find(".ww-player-name").TextContent.Should().Be(playerName);
		cut.Find($"button[aria-label='{Format(ClientStrings.LobbyRoster_MoveUpAriaFormat, playerName)}']")
			.HasAttribute("disabled").Should().BeTrue();
		cut.Find($"button[aria-label='{Format(ClientStrings.LobbyRoster_MoveDownAriaFormat, playerName)}']")
			.HasAttribute("disabled").Should().BeTrue();
		cut.Find($"button[aria-label='{Format(ClientStrings.LobbyRoster_RemoveAriaFormat, playerName)}']")
			.Should().NotBeNull();
	}

	[Fact]
	public void Submit_ClearsAndRefocusesAfterSuccessButRetainsInvalidDraft()
	{
		using var context = new ModeratorComponentTestContext();
		var cut = context.RenderModeratorComponent<LobbyRosterPage>();
		var form = cut.Find(".ww-roster-form");
		var input = cut.Find("#player-name");

		input.Input("Alice");
		form.Submit();

		cut.Find("#player-name").GetAttribute("value").Should().BeEmpty();
		context.JSInterop.VerifyFocusAsyncInvoke();

		cut.Find("#player-name").Input("Alice");
		form.Submit();

		cut.Find("#player-name").GetAttribute("value").Should().Be("Alice");
		cut.Find("[role='alert']").TextContent.Should().Be(ClientStrings.Validation_DuplicatePlayerName);
		context.JSInterop.VerifyFocusAsyncInvoke(calledTimes: 1);
	}

	[Theory]
	[InlineData("João", "Joa\u0303o", "Joao")]
	[InlineData("Ana Rita", "Ana  Rita", "Ana Rita P.")]
	public void Submit_EquivalentNameRetainsDraftUntilCorrection(
		string first, string duplicate, string correction)
	{
		using var context = new ModeratorComponentTestContext();
		var cut = context.RenderModeratorComponent<LobbyRosterPage>();
		var form = cut.Find(".ww-roster-form");
		cut.Find("#player-name").Input(first);
		form.Submit();

		cut.Find("#player-name").Input(duplicate);
		form.Submit();

		cut.Find("[role='alert']").TextContent.Should().Be(ClientStrings.Validation_DuplicatePlayerName);
		cut.Find("#player-name").GetAttribute("value").Should().Be(duplicate);
		cut.FindAll(".ww-player-name").Single().TextContent.Should().Be(first);

		cut.Find("#player-name").Input(correction);
		form.Submit();

		cut.FindAll("[role='alert']").Should().BeEmpty();
		cut.Find("#player-name").GetAttribute("value").Should().BeEmpty();
		cut.FindAll(".ww-player-name").Select(row => row.TextContent).Should().Equal(first, correction);
	}

	[Fact]
	public void PlayerLimit_DisablesAddAndDescribesWhy()
	{
		using var context = new ModeratorComponentTestContext();
		var lobby = context.Services.GetRequiredService<LobbySetupState>();
		for (var number = 1; number <= 30; number++)
		{
			lobby.AddPlayer($"Player {number}").Should().Be(AddPlayerResult.Success);
		}
		var cut = context.RenderModeratorComponent<LobbyRosterPage>();

		var addButton = cut.Find(".ww-add-row button[type='submit']");
		addButton.HasAttribute("disabled").Should().BeTrue();
		var descriptionId = addButton.GetAttribute("aria-describedby");
		descriptionId.Should().NotBeNullOrWhiteSpace();
		cut.Find($"#{descriptionId}").TextContent
			.Should().Be(ClientStrings.Validation_PlayerLimitReached);
	}

	private static string Format(string format, params object[] args) =>
		string.Format(CultureInfo.CurrentCulture, format, args);
}
