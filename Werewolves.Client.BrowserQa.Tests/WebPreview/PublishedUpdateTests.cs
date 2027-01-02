using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;
using Werewolves.Client.BrowserQaHost;
using Werewolves.Client.Resources;
using Werewolves.Client.Testing;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Extensions;
using Xunit;

namespace Werewolves.Client.BrowserQa.Tests.WebPreview;

public sealed class PublishedUpdateTests : PlaywrightTest
{
	private const string First = "WEREWOLVES_WEB_PREVIEW_FIRST";
	private const string Second = "WEREWOLVES_WEB_PREVIEW_SECOND";

	private sealed class PublishedUpdateFactAttribute : FactAttribute
	{
		public PublishedUpdateFactAttribute()
		{
			if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(First))
				|| string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Second)))
				Skip = $"Set {First} and {Second} to published wwwroot directories with distinct revisions.";
		}
	}

	[PublishedUpdateFact]
	public async Task Update_KeepsWorkingCopyUntilApprovedAloneOnLanding_AndRetainsStagedLobby()
	{
		BrowserQaHostCulture.UsePortuguese();
		using var first = PublishedFiles(First);
		using var second = PublishedFiles(Second);
		var deployment = new Deployment();
		await using var server = deployment.CreateServer(first, second);
		await server.StartAsync();
		var origin = server.Urls.Single() + "/";
		await using var browser = await Playwright.Chromium.LaunchAsync();
		await using var context = await browser.NewContextAsync();
		await context.RouteAsync("**/*", route => route.Request.Url.StartsWith(origin, StringComparison.Ordinal)
			? route.ContinueAsync() : route.AbortAsync());
		var page = await context.NewPageAsync();
		var revision = page.GetByTestId("preview-revision");
		var check = page.GetByTestId("preview-check");
		var apply = page.GetByTestId("preview-apply");
		var status = page.GetByTestId("preview-update-status");
		var newGame = page.GetByTestId(ModeratorUiTestIds.LandingNewGameButton);
		await page.GotoAsync(origin);
		await Expect(status).ToHaveAttributeAsync("data-update", "ready", new() { Timeout = 30_000 });
		var original = await revision.InnerTextAsync();
		original.Should().NotBeNullOrWhiteSpace();

		// Fail one asset during installation. A fresh offline navigation still boots the first build.
		deployment.Candidate = new Download();
		await check.ClickAsync();
		await deployment.Candidate.Requested.Task.WaitAsync(TimeSpan.FromSeconds(30));
		deployment.Candidate.Available.SetResult(false);
		await Expect(status).ToHaveAttributeAsync("data-update", "unavailable");
		await context.SetOfflineAsync(true);
		(await page.ReloadAsync())!.FromServiceWorker.Should().BeTrue();
		await Expect(revision).ToHaveTextAsync(original);
		await Expect(newGame).ToBeEnabledAsync();
		var other = await context.NewPageAsync();
		await other.GotoAsync(origin);
		await Expect(other.GetByTestId("preview-window-busy")).ToBeVisibleAsync();
		await Expect(other.GetByTestId(ModeratorUiTestIds.LandingShell)).ToHaveCountAsync(0);

		// Let installation finish with a draft name in the owner's editor.
		deployment.Candidate = new Download();
		await context.SetOfflineAsync(false);
		await check.ClickAsync();
		await deployment.Candidate.Requested.Task.WaitAsync(TimeSpan.FromSeconds(30));
		await newGame.ClickAsync();
		string[] players = ["Ana", "Lourenço", "Leonor", "Afonso", "Rosa"];
		var input = page.GetByLabel(ClientStrings.LobbyRoster_PlayerNameLabel);
		await input.FillAsync(players[0]);
		deployment.Candidate.Available.SetResult(true);
		await page.WaitForFunctionAsync("async () => !!(await navigator.serviceWorker.ready).waiting");
		await Expect(input).ToHaveValueAsync(players[0]);
		await Expect(apply).ToHaveCountAsync(0);
		await StageLobbyAsync(page, players, input);
		await Expect(status).ToHaveAttributeAsync("data-update", "waiting");
		await Expect(page.GetByTestId("preview-draft-warning")).ToHaveCountAsync(0);
		await apply.ClickAsync();
		await Expect(status).ToHaveAttributeAsync("data-update", "busy");
		await Expect(revision).ToHaveTextAsync(original);

		await other.CloseAsync();
		await server.StopAsync();
		await context.SetOfflineAsync(true);
		var navigation = await page.RunAndWaitForResponseAsync(() => apply.ClickAsync(),
			response => response.Request.IsNavigationRequest && response.Url == origin);
		navigation.FromServiceWorker.Should().BeTrue();
		await Expect(revision).Not.ToHaveTextAsync(original);
		var updated = await revision.InnerTextAsync();
		updated.Should().NotBeNullOrWhiteSpace().And.NotBe(original);
		(await page.ReloadAsync())!.FromServiceWorker.Should().BeTrue();
		await Expect(revision).ToHaveTextAsync(updated);
		await newGame.ClickAsync();
		var seats = page.GetByRole(AriaRole.Listitem);
		await Expect(seats).ToHaveCountAsync(players.Length);
		await Expect(seats).ToContainTextAsync(players);
	}

	private static async Task StageLobbyAsync(IPage page, string[] players, ILocator input)
	{
		await input.PressAsync("Enter");
		foreach (var player in players.Skip(1))
		{
			await input.FillAsync(player);
			await input.PressAsync("Enter");
		}
		await page.GetByRole(AriaRole.Button, new() { Name = ClientStrings.LobbyRoster_ContinueToRolesButton }).ClickAsync();

		// Ordinary Role Lock-In persists the roster before Actor Setup Cards are requested.
		ILocator Add(MainRoleType role) => page.GetByRole(AriaRole.Button,
			new() { Name = string.Format(ClientStrings.RoleSelection_AddRoleAriaFormat, role.GetPublicName()), Exact = true });
		await Add(MainRoleType.SimpleWerewolf).ClickAsync();
		for (var i = 0; i < 3; i++)
			await Add(MainRoleType.SimpleVillager).ClickAsync();
		await page.GetByRole(AriaRole.Button, new() { Name = MainRoleType.Actor.GetPublicName(), Exact = true }).ClickAsync();
		await page.GetByTestId(ModeratorUiTestIds.RoleSelectionStartGame).ClickAsync();
		await page.GetByTestId(ModeratorUiTestIds.ActorSetupBack).ClickAsync();
		await page.GetByRole(AriaRole.Button, new() { Name = ClientStrings.Common_Back }).ClickAsync();
		await page.GetByTestId(ModeratorUiTestIds.LobbyRosterBack).ClickAsync();
	}

	private static PhysicalFileProvider PublishedFiles(string variable)
	{
		var path = Environment.GetEnvironmentVariable(variable);
		if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)
			|| !File.Exists(Path.Combine(path, "service-worker-assets.js")))
			throw new ArgumentException($"{variable} must be the absolute path to a published wwwroot.");
		return new PhysicalFileProvider(path);
	}

	private sealed class Download
	{
		public TaskCompletionSource Requested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public TaskCompletionSource<bool> Available { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
	}

	private sealed class Deployment
	{
		public volatile Download? Candidate;

		public WebApplication CreateServer(IFileProvider first, IFileProvider second)
		{
			var builder = WebApplication.CreateSlimBuilder();
			builder.Logging.ClearProviders();
			builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
			var app = builder.Build();
			app.Use(async (http, next) =>
			{
				http.Response.Headers.CacheControl = "no-store";
				if (http.Request.Path == "/") http.Request.Path = "/index.html";
				await next(http);
			});
			app.MapWhen(_ => Candidate is not null, branch =>
			{
				branch.Use(async (http, next) =>
				{
					if (http.Request.Path == "/index.html" && Candidate is { } download)
					{
						download.Requested.TrySetResult();
						if (!await download.Available.Task.WaitAsync(http.RequestAborted))
						{
							http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
							return;
						}
					}
					await next(http);
				});
				branch.UseStaticFiles(new StaticFileOptions { FileProvider = second, ServeUnknownFileTypes = true });
			});
			app.UseStaticFiles(new StaticFileOptions { FileProvider = first, ServeUnknownFileTypes = true });
			return app;
		}
	}
}
