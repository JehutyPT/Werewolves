using FluentAssertions;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;
using Werewolves.Client.BrowserQaHost;
using Werewolves.Client.Components.Game.Views;
using Werewolves.Client.Resources;
using Werewolves.Client.Testing;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Extensions;
using Werewolves.Core.StateModels.Resources;
using Xunit;

namespace Werewolves.Client.BrowserQa.Tests.WebPreview;

public sealed class PublishedWebPreviewTests : PlaywrightTest
{
	private const string PreviewUrl = "WEREWOLVES_WEB_PREVIEW_URL";

	private sealed class PublishedPreviewFactAttribute : FactAttribute
	{
		public PublishedPreviewFactAttribute()
		{
			if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PreviewUrl)))
				Skip = $"Set {PreviewUrl} to the loopback origin serving the published preview.";
		}
	}

	[PublishedPreviewFact]
	public async Task OfflinePreview_ScreensInWorker_AndKeepsTheNextChoiceAcrossRehearsal()
	{
		if (!Uri.TryCreate(Environment.GetEnvironmentVariable(PreviewUrl), UriKind.Absolute, out var origin)
			|| origin.Scheme is not ("http" or "https") || !origin.IsLoopback
			|| origin.UserInfo.Length != 0 || origin.PathAndQuery != "/" || origin.Fragment.Length != 0)
			throw new ArgumentException($"{PreviewUrl} must be a loopback HTTP(S) origin.");

		BrowserQaHostCulture.UsePortuguese();
		await using var browser = await Playwright.Chromium.LaunchAsync();
		var page = await browser.NewPageAsync(new()
		{
			ViewportSize = new() { Width = 390, Height = 844 },
			HasTouch = true,
			IsMobile = true,
			Locale = "en-US"
		});
		await page.GotoAsync(origin.AbsoluteUri);
		await Expect(page.GetByRole(AriaRole.Heading, new() { Name = ClientStrings.Landing_Title })).ToBeVisibleAsync();
		await page.WaitForFunctionAsync("async () => !!(await navigator.serviceWorker.ready).active");
		await page.Context.SetOfflineAsync(true);
		(await page.ReloadAsync())!.FromServiceWorker.Should().BeTrue();

		var draftWarning = page.GetByTestId("preview-draft-warning");
		var newGame = page.GetByTestId(ModeratorUiTestIds.LandingNewGameButton);
		await Expect(newGame).ToBeVisibleAsync();
		await Expect(draftWarning).ToHaveCountAsync(0);
		await newGame.TapAsync();
		var input = page.GetByLabel(ClientStrings.LobbyRoster_PlayerNameLabel);
		string[] players = ["Inês", "Tiago", "Rita", "Nuno", "Vera"];
		foreach (var player in players)
		{
			await input.FillAsync(player);
			await input.PressAsync("Enter");
			await Expect(input).ToHaveValueAsync(string.Empty);
		}
		await page.GetByTestId(ModeratorUiTestIds.LobbyRosterBack).TapAsync();
		await Expect(draftWarning).ToBeVisibleAsync();
		await newGame.TapAsync();
		await Expect(page.GetByRole(AriaRole.Listitem)).ToContainTextAsync(players);
		await page.GetByRole(AriaRole.Button, new() { Name = ClientStrings.LobbyRoster_ContinueToRolesButton }).TapAsync();
		await ScreenBothCompositionsAsync(page);

		var dashboard = page.GetByTestId(ModeratorUiTestIds.DashboardShell);
		var choices = page.GetByRole(AriaRole.Option);
		await Expect(dashboard).ToContainTextAsync(GameStrings.GameStartPrompt);
		await ConfirmAsync(page);
		await Expect(dashboard).ToContainTextAsync(GameStrings.NightStartsPrompt);
		await ConfirmAsync(page);
		await Expect(choices).ToHaveCountAsync(5);
		await page.GetByRole(AriaRole.Option, new() { Name = players[0] }).TapAsync();
		await ConfirmAsync(page);
		await Expect(dashboard).ToContainTextAsync(GameStrings.WerewolvesChooseVictimPrompt);

		// Isolate a finished rehearsal from the saved game awaiting a victim.
		await page.GotoAsync(new Uri(origin, "?qa=victory").AbsoluteUri);
		await Expect(page.GetByRole(AriaRole.Heading, new() { Name = ClientStrings.Victory_Title })).ToBeVisibleAsync();
		await page.GetByRole(AriaRole.Button, new() { Name = ClientStrings.Victory_ReturnToLobbyButton }).TapAsync();
		await Expect(page.GetByTestId(ModeratorUiTestIds.LobbyRosterBack)).ToBeVisibleAsync();

		await page.GotoAsync(origin.AbsoluteUri);
		await Expect(page.GetByTestId(ModeratorUiTestIds.LandingRecentSetupRow)).ToHaveCountAsync(1);
		await Expect(draftWarning).ToHaveCountAsync(0);
		await page.GetByTestId(ModeratorUiTestIds.LandingContinueButton).TapAsync();
		await Expect(dashboard).ToContainTextAsync(GameStrings.WerewolvesChooseVictimPrompt);
		await Expect(choices).ToContainTextAsync(players[1..]);
		await Expect(choices).ToHaveCountAsync(4);
		await page.GetByRole(AriaRole.Option, new() { Name = players[1] }).TapAsync();
		await ConfirmAsync(page);
		await Expect(dashboard).ToContainTextAsync(
			string.Format(GameStrings.RoleHoldersGoToSleep, GameStrings.WerewolvesGroupName));

		// Leaving a saved game returns its roster in memory, even with an accepted Role Lock-In.
		await page.ReloadAsync();
		await newGame.TapAsync();
		await page.GetByTestId(ModeratorUiTestIds.LandingNewGameConfirm).TapAsync();
		await Expect(page.GetByRole(AriaRole.Listitem)).ToContainTextAsync(players);
		var roles = page.GetByRole(AriaRole.Button, new() { Name = ClientStrings.LobbyRoster_ContinueToRolesButton });
		var prepare = page.GetByTestId(ModeratorUiTestIds.RoleSelectionPrepareBriefing);
		var back = page.GetByRole(AriaRole.Button, new() { Name = ClientStrings.Common_Back, Exact = true });
		var noSuggestions = string.Format(ClientStrings.Briefing_SuggestionCountFormat, 0);
		await roles.TapAsync();
		await Expect(prepare).ToContainTextAsync(noSuggestions);
		await back.TapAsync();

		// Reset this table, then load the snapshot saved before the reset.
		var fresh = page.GetByTestId(ModeratorUiTestIds.LobbyRosterFreshTable);
		await ConfirmAsync(fresh.GetByTestId(ModeratorUiTestIds.HoldButton));
		await Expect(fresh).ToHaveCountAsync(0);
		await roles.TapAsync();
		await Expect(prepare).ToContainTextAsync(string.Format(ClientStrings.Briefing_SuggestionCountFormat, 9));
		await back.TapAsync();
		await page.GetByTestId(ModeratorUiTestIds.LobbyRosterBack).TapAsync();
		await Expect(draftWarning).ToBeVisibleAsync();
		await Expect(page.GetByTestId(ModeratorUiTestIds.LandingContinueButton)).ToHaveCountAsync(0);
		await page.ReloadAsync();
		await page.GetByTestId(ModeratorUiTestIds.LandingRecentSetupSelect).TapAsync();
		await roles.TapAsync();
		await Expect(prepare).ToContainTextAsync(noSuggestions);
	}

	private async Task ScreenBothCompositionsAsync(IPage page)
	{
		ILocator Stepper(string format, MainRoleType role) =>
			page.GetByRole(AriaRole.Button, new() { Name = string.Format(format, role.GetPublicName()), Exact = true });

		var wolf = Stepper(ClientStrings.RoleSelection_AddRoleAriaFormat, MainRoleType.SimpleWerewolf);
		var villager = Stepper(ClientStrings.RoleSelection_AddRoleAriaFormat, MainRoleType.SimpleVillager);
		var start = page.GetByTestId(ModeratorUiTestIds.RoleSelectionStartGame);
		var status = page.GetByTestId(ModeratorUiTestIds.LobbyEvaluationStatus);

		// The last Role completes a supported composition. Start must respond while the worker is busy.
		await wolf.TapAsync();
		await wolf.TapAsync();
		await villager.TapAsync();
		await villager.TapAsync();
		var worker = await page.RunAndWaitForWorkerAsync(() => villager.TapAsync());
		await start.TapAsync();
		await Expect(status).ToHaveTextAsync(ClientStrings.LobbyEvaluation_PendingBlock);
		page.Workers.Should().Contain(worker);
		await Expect(status).ToHaveTextAsync(ClientStrings.LobbyEvaluation_DegenerateBlock, new() { Timeout = 130_000 });
		await Expect(page.GetByTestId(ModeratorUiTestIds.DashboardShell)).ToHaveCountAsync(0);

		await Stepper(ClientStrings.RoleSelection_RemoveRoleAriaFormat, MainRoleType.SimpleWerewolf).TapAsync();
		await villager.TapAsync();
		await page.RunAndWaitForWorkerAsync(() => start.TapAsync());
		await Expect(status).ToHaveTextAsync(ClientStrings.LobbyEvaluation_CheckComplete, new() { Timeout = 130_000 });
		await start.TapAsync();
	}

	private static Task ConfirmAsync(IPage page) =>
		ConfirmAsync(page.GetByTestId(ModeratorUiTestIds.HoldButton));

	private static Task ConfirmAsync(ILocator button) =>
		button.ClickAsync(new()
		{
			Delay = HoldButtonTimingContract.HoldDurationMs + HoldButtonTimingContract.SuccessFlashMs
		});
}
