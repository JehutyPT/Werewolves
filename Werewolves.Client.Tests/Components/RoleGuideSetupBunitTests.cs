using System.Globalization;
using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Werewolves.Client.Components;
using Werewolves.Client.Components.Game.Views;
using Werewolves.Client.Components.Pages;
using Werewolves.Client.Resources;
using Werewolves.Client.Services;
using Werewolves.Client.Testing;
using Werewolves.Client.Tests.Helpers;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Extensions;
using Xunit;

namespace Werewolves.Client.Tests.Components;

public sealed class RoleGuideSetupBunitTests
{
	[Fact]
	public void FailedGuideInitialization_ReleasesTheDeckWithoutChangingIt()
	{
		using var context = new ModeratorComponentTestContext();
		const string path = "./_content/Werewolves.Client.Shared/js/encyclopedia.js";
		context.JSInterop.SetupModule(path).SetupVoid("show", _ => true)
			.SetException(new JSException("Guide unavailable"));
		var lobby = context.Services.GetRequiredService<LobbySetupState>();
		var cut = context.RenderModeratorComponent<RoleSelectionPage>();
		var name = MainRoleType.Actor.GetPublicName();
		var toggle = $"button[aria-label='{name}']";
		cut.Find(toggle).Click();
		cut.FindAll("button[aria-haspopup='dialog']").Single(b => b.TextContent.Trim() == name).Click();

		cut.WaitForAssertion(() => cut.FindAll("main[inert], dialog").Should().BeEmpty());
		lobby.GetSelectedRoles().Should().Equal(MainRoleType.Actor);
		cut.Find(toggle).Click();
		lobby.GetSelectedRoles().Should().BeEmpty();
	}

	[Theory]
	[InlineData("pt-PT")]
	[InlineData("en-US")]
	public void RoleSelection_ListsEveryRoleByGroupAndLocalizedName(string language)
	{
		using var context = new ModeratorComponentTestContext();
		var ui = CultureInfo.GetCultureInfo(language);
		var previousUi = CultureInfo.CurrentUICulture;
		try
		{
			CultureInfo.CurrentUICulture = ui;
			ClientStrings.Culture = ui;
			var lobby = context.Services.GetRequiredService<LobbySetupState>();
			var cut = context.RenderModeratorComponent<RoleSelectionPage>();
			var links = cut.FindAll("button[aria-haspopup='dialog']");
			var groups = new[] { RoleGroup.Villagers, RoleGroup.Werewolves, RoleGroup.Ambiguous, RoleGroup.Loners };
			var expected = groups.SelectMany(group => lobby.AvailableRoles
				.Where(role => role.GetRoleGroup() == group)
				.Select(role => role.GetPublicName())
				.Order(StringComparer.Create(ui, ignoreCase: true)));

			links.Select(link => link.TextContent.Trim()).Should().Equal(expected);
			links.Should().HaveCount(lobby.AvailableRoles.Count);
		}
		finally
		{
			CultureInfo.CurrentUICulture = previousUi;
			ClientStrings.Culture = ModeratorComponentTestContext.PortugueseCulture;
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RoleSelection_LookupCancelsPendingResetAndLeavesControlsIndependent(bool duringFeedback)
	{
		using var context = GuideContext();
		var timing = new ControlledHoldButtonTiming();
		context.Services.AddSingleton<IHoldButtonTiming>(timing);
		var lobby = context.Services.GetRequiredService<LobbySetupState>();
		var cut = context.RenderModeratorComponent<RoleSelectionPage>();
		var villager = MainRoleType.SimpleVillager;
		var addLabel = string.Format(ClientStrings.RoleSelection_AddRoleAriaFormat, villager.GetPublicName());
		cut.Find($"button[aria-label='{addLabel}']").Click();
		var reset = cut.Find(TestId(ModeratorUiTestIds.HoldButton));
		var hold = RenderedHoldButtonDriver.StartHoldAsync(reset);
		await RenderedHoldButtonDriver.FlushAsync(cut);
		if (duringFeedback)
		{
			timing.AdvanceBy(RenderedHoldButtonDriver.HoldDuration);
			cut.WaitForAssertion(() => reset.TextContent.Should().NotContain(ClientStrings.RoleSelection_ResetButton));
		}

		Consult(cut, MainRoleType.Actor);
		timing.AdvanceBy(RenderedHoldButtonDriver.HoldDuration + RenderedHoldButtonDriver.SuccessFlashDuration);
		await hold;
		await RenderedHoldButtonDriver.FlushAsync(cut);

		lobby.GetSelectedRoles().Should().Equal(villager);
		cut.Find($"button[aria-label='{MainRoleType.Actor.GetPublicName()}']").Click();
		Consult(cut, villager);
		lobby.GetRoleCount(MainRoleType.Actor).Should().Be(1);
		lobby.GetRoleCount(villager).Should().Be(1);
		await RenderedHoldButtonDriver.CompleteHoldAsync(cut, cut.Find(TestId(ModeratorUiTestIds.HoldButton)), timing);
		lobby.GetSelectedRoles().Should().BeEmpty();
	}

	[Fact]
	public void Actor_DraftAndValidationSurviveLookupUntilTheModeratorAcceptsTheCards()
	{
		using var context = GuideContext();
		var lobby = SeedLobby(context, MainRoleType.Actor);
		var cut = OpenEditor(context, ModeratorUiTestIds.RoleSelectionStartGame);
		var recovery = context.Services.GetRequiredService<IGameSessionSaveStore>();
		var staged = recovery.Load();
		staged.Should().NotBeNullOrWhiteSpace();
		IElement Choice(MainRoleType role) => cut.FindAll(TestId(ModeratorUiTestIds.ActorSetupCard))
			.Single(button => button.GetAttribute("aria-label") ==
				string.Format(ClientStrings.ActorSetup_CardChoiceAriaFormat, role.GetPublicName()));
		Choice(MainRoleType.Cupid).Click();
		cut.Find(TestId(ModeratorUiTestIds.ActorSetupCommit)).Click();

		Consult(cut, MainRoleType.Witch);

		cut.Find("[role='alert']").TextContent.Should().Contain(ClientStrings.ActorSetup_IncompleteValidation);
		Choice(MainRoleType.Cupid).GetAttribute("aria-pressed").Should().Be("true");
		Choice(MainRoleType.Witch).GetAttribute("aria-pressed").Should().Be("false");
		lobby.AcceptedActorSetupCards.Version.Should().Be(0);
		recovery.Load().Should().Be(staged);
		Choice(MainRoleType.Witch).Click();
		Choice(MainRoleType.Hunter).Click();
		cut.Find(TestId(ModeratorUiTestIds.ActorSetupCommit)).Click();
		cut.Find(TestId(ModeratorUiTestIds.ActorSetupSummary));
		lobby.AcceptedActorSetupCards.PrintedRoles.Should().BeEquivalentTo(
			[MainRoleType.Cupid, MainRoleType.Witch, MainRoleType.Hunter]);
	}

	[Fact]
	public void Thief_DisabledOfferStillHasReadableRulesAndLeavesItsOtherSlotSelected()
	{
		using var context = GuideContext();
		var lobby = SeedLobby(context, MainRoleType.Thief);
		lobby.IncrementRole(MainRoleType.Seer);
		lobby.IncrementRole(MainRoleType.Witch);
		var cut = OpenEditor(context, ModeratorUiTestIds.RoleSelectionConfigureRoleLockIn);
		IElement Choice(string group, MainRoleType role) => cut.Find(
			$"{TestId(group)} button[aria-label='{role.GetPublicName()}']");
		var first = ModeratorUiTestIds.ThiefOffer1Options;
		var second = ModeratorUiTestIds.ThiefOffer2Options;
		Choice(first, MainRoleType.Seer).Click();
		Choice(second, MainRoleType.Seer).HasAttribute("disabled").Should().BeTrue();

		Consult(cut, MainRoleType.Seer, TestId(second));

		Choice(first, MainRoleType.Seer).GetAttribute("aria-pressed").Should().Be("true");
		Choice(second, MainRoleType.Seer).HasAttribute("disabled").Should().BeTrue();
		lobby.AcceptedRoleLockIn.Should().BeNull();
		Choice(second, MainRoleType.Witch).Click();
		cut.Find(TestId(ModeratorUiTestIds.ThiefRoleLockInCommit)).Click();
		cut.Find(TestId(ModeratorUiTestIds.ThiefRoleLockInSummary));
		lobby.AcceptedRoleLockIn!.Offer1!.PrintedRole.Should().Be(MainRoleType.Seer);
		lobby.AcceptedRoleLockIn.Offer2!.PrintedRole.Should().Be(MainRoleType.Witch);
		var accepted = lobby.AcceptedRoleLockIn;
		var recovery = context.Services.GetRequiredService<IGameSessionSaveStore>();
		var staged = recovery.Load();
		staged.Should().NotBeNullOrWhiteSpace();
		Consult(cut, MainRoleType.Witch);
		lobby.AcceptedRoleLockIn.Should().BeSameAs(accepted);
		recovery.Load().Should().Be(staged);
		cut.Find(TestId(ModeratorUiTestIds.ThiefRoleLockInReview)).Click();
		Choice(first, MainRoleType.Seer).GetAttribute("aria-pressed").Should().Be("true");
		Choice(second, MainRoleType.Witch).GetAttribute("aria-pressed").Should().Be("true");
	}

	private static IRenderedComponent<Routes> OpenEditor(ModeratorComponentTestContext context, string action)
	{
		var cut = context.RenderModeratorComponent<Routes>();
		cut.Find(TestId(ModeratorUiTestIds.LandingNewGameButton)).Click();
		cut.FindAll("button")
			.Single(button => button.TextContent.Contains(ClientStrings.LobbyRoster_ContinueToRolesButton))
			.Click();
		cut.Find(TestId(action)).Click();
		return cut;
	}

	private static void Consult<T>(IRenderedComponent<T> cut, MainRoleType role, string scope = "main")
		where T : Microsoft.AspNetCore.Components.IComponent
	{
		var label = string.Format(ClientStrings.Guide_OpenRole, role.GetPublicName());
		cut.Find($"{scope} button[aria-label='{label}']").Click();
		cut.Find("main").HasAttribute("inert").Should().BeTrue();
		cut.Find("dialog").TextContent.Should().Contain(GameGuide.ForRole(role).Essentials);
		cut.FindAll("dialog button").Single(button => button.TextContent.Trim() == ClientStrings.Guide_ReturnDeck).Click();
		cut.FindAll("dialog").Should().BeEmpty();
		cut.Find("main").HasAttribute("inert").Should().BeFalse();
	}

	private static ModeratorComponentTestContext GuideContext()
	{
		var context = new ModeratorComponentTestContext();
		context.JSInterop.SetupModule("./_content/Werewolves.Client.Shared/js/encyclopedia.js").Mode = JSRuntimeMode.Loose;
		return context;
	}

	private static LobbySetupState SeedLobby(ModeratorComponentTestContext context, MainRoleType role)
	{
		var lobby = context.Services.GetRequiredService<LobbySetupState>();
		foreach (var name in new[] { "Ana", "Bruno", "Catarina", "Diana", "Eduardo" })
		{
			lobby.AddPlayer(name);
		}
		lobby.IncrementRole(role);
		lobby.IncrementRole(MainRoleType.SimpleWerewolf);
		for (var i = 0; i < 3; i++)
		{
			lobby.IncrementRole(MainRoleType.SimpleVillager);
		}
		return lobby;
	}

	private static string TestId(string value) => $"[data-testid='{value}']";
}
