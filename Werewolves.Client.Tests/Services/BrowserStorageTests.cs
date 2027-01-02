using FluentAssertions;
using Microsoft.JSInterop;
using Werewolves.Client.Services;
using Werewolves.Client.Tests.Helpers;
using Werewolves.Client.Web.Storage;
using Werewolves.Core.GameLogic.Services;
using Werewolves.Core.GameLogic.Simulation;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Models.Instructions;
using Werewolves.Core.StateModels.Models.Simulation;
using Xunit;

namespace Werewolves.Client.Tests.Services;

public sealed class BrowserStorageTests
{
	private static readonly string[] Names = ["Ana", "Bruno", "Cláudia", "Duarte", "Eva"];
	private static readonly MainRoleType[] Roles =
	[
		MainRoleType.SimpleWerewolf, MainRoleType.SimpleVillager,
		MainRoleType.SimpleVillager, MainRoleType.SimpleVillager, MainRoleType.SimpleVillager
	];

	[Fact]
	public void BlockedStorage_ResumesOnRetryWithoutLosingTheExistingSave()
	{
		var origin = new LocalStorage();
		var lobby = CreateLobby();
		var first = new GameClientManager(new GameService(), saveStore: new BrowserGameSessionSaveStore(origin));
		first.TryEnsureStagedRoleLockIn(lobby).Should().BeTrue();

		origin.DenyReads = true;
		var restored = LobbySetupMetadataFixture.DefaultState();
		var second = new GameClientManager(new GameService(),
			saveStore: new BrowserGameSessionSaveStore(origin), lobbySetupState: restored);
		second.RecoveryReadFailed.Should().BeTrue();
		second.TryClearSession().Should().BeFalse();
		origin.DenyReads = false;
		second.RetryRecovery();

		second.RecoveryReadFailed.Should().BeFalse();
		restored.PlayerNames.Should().Equal(Names);
		restored.AcceptedRoleLockIn.Should().NotBeNull();
	}

	[Fact]
	public void QuotaFailure_PreservesStagingThenRetriesActiveSaveWithoutRepeatingTheResponse()
	{
		var origin = new LocalStorage();
		var lobby = CreateLobby();
		using var evaluation = new LobbyEvaluationCoordinator(
			lobby, new InMemoryTerminalLobbyCacheStore(), DisabledLobbyTerminalEvaluator.Instance,
			new LobbyEvaluationSettings(SimulatorCapability.SafetyScreening, LobbyEvaluationDepth.DegenerateScreeningOnly),
			new ManualTimeProvider(), (_, _) => new LobbyScenarioSupport(true, true, false));
		var recents = new BrowserRecentSetupStore(origin, new ManualTimeProvider());
		var manager = new GameClientManager(new GameService(),
			saveStore: new BrowserGameSessionSaveStore(origin), lobbySetupState: lobby,
			recentSetupStore: recents, lobbyEvaluation: evaluation);
		manager.TryEnsureStagedRoleLockIn(lobby).Should().BeTrue();
		origin.DenyWrites = _ => true;
		manager.AttemptLobbyExit().Should().BeOfType<LobbyExitOutcome.ActiveRecoveryWriteFailed>();
		manager.HasActiveSession.Should().BeFalse();
		var reopenedLobby = LobbySetupMetadataFixture.DefaultState();
		_ = new GameClientManager(new GameService(),
			saveStore: new BrowserGameSessionSaveStore(origin), lobbySetupState: reopenedLobby);
		reopenedLobby.PlayerNames.Should().Equal(Names);

		var recoveryKey = origin.Items.Keys.Single();
		origin.DenyWrites = key => key != recoveryKey;
		manager.AttemptLobbyExit().Should().BeOfType<LobbyExitOutcome.Started>();
		recents.Load().Should().BeEmpty();
		var start = manager.CurrentInstruction.Should().BeOfType<StartGameConfirmationInstruction>().Which;
		origin.DenyWrites = _ => true;
		manager.ProcessInput(start.CreateResponse()).IsSuccess.Should().BeTrue();
		manager.SavePaused.Should().BeTrue();
		var next = manager.CurrentInstruction!;
		next.InstructionId.Should().NotBe(start.InstructionId);
		Reopen().CurrentInstruction!.InstructionId.Should().Be(start.InstructionId);

		origin.DenyWrites = _ => false;
		manager.RetrySave(manager.SaveFailure!);
		manager.SavePaused.Should().BeFalse();
		var resumed = Reopen();
		resumed.ActiveGameId.Should().Be(manager.ActiveGameId);
		resumed.CurrentInstruction!.InstructionId.Should().Be(next.InstructionId);
		var confirmation = resumed.CurrentInstruction.Should().BeAssignableTo<ConfirmationInstruction>().Which;
		resumed.ProcessInput(confirmation.CreateResponse()).IsSuccess.Should().BeTrue();
		resumed.CurrentInstruction!.InstructionId.Should().NotBe(next.InstructionId);

		GameClientManager Reopen() => new(new GameService(), saveStore: new BrowserGameSessionSaveStore(origin));
	}

	private static LobbySetupState CreateLobby()
	{
		var lobby = LobbySetupMetadataFixture.DefaultState();
		foreach (var name in Names) lobby.AddPlayer(name);
		foreach (var role in Roles) lobby.IncrementRole(role);
		return lobby;
	}

	[Fact]
	public void RecentSetups_ReopenWithOnlyTheTopicsCapturedForEachSetup()
	{
		var origin = new LocalStorage();
		var clock = new ManualTimeProvider();
		var counts = Roles.GroupBy(role => role).ToDictionary(group => group.Key, group => group.Count());
		var recent = new BrowserRecentSetupStore(origin, clock);
		var witch = GameGuide.ForRole(MainRoleType.Witch).Id;
		var seer = GameGuide.ForRole(MainRoleType.Seer).Id;
		var status = GameGuide.Entries.First(entry => entry.Section == GuideSection.Statuses).Id;
		recent.Capture(Names, counts, [witch, status]);
		recent.Capture(Names.Reverse().ToArray(), counts, [status]);
		recent.Capture(Names, counts, [seer, seer, Guid.NewGuid().ToString()]);

		var reopened = new BrowserRecentSetupStore(origin, clock);
		reopened.Load().Should().SatisfyRespectively(
			newest => newest.CoveredTopicIds.Should().Equal(seer),
			earlier => earlier.CoveredTopicIds.Should().Equal(status));

		origin.DenyWrites = _ => true;
		FluentActions.Invoking(() => reopened.Capture(Names, counts, [witch])).Should().Throw<IOException>();
		new BrowserRecentSetupStore(origin, clock).Load().First().CoveredTopicIds.Should().Equal(seer);
	}

	[Fact]
	public void RecentSetups_ReopenWithNormalizedCountsAndSupportIndependentFailureAndDeletion()
	{
		var origin = new LocalStorage();
		var clock = new ManualTimeProvider();
		var counts = Roles.GroupBy(role => role).ToDictionary(group => group.Key, group => group.Count());
		var recent = new BrowserRecentSetupStore(origin, clock);
		recent.Capture(Names, counts);
		counts[MainRoleType.Hunter] = 0;
		clock.Advance(TimeSpan.FromMinutes(5));
		recent.Capture(Names, counts);

		var reopened = new BrowserRecentSetupStore(origin, clock);
		var stored = reopened.Load().Should().ContainSingle().Which;
		stored.PlayerNames.Should().Equal(Names);
		stored.RoleCounts.Should().NotContainKey(MainRoleType.Hunter);
		stored.RoleCounts[MainRoleType.SimpleVillager].Should().Be(4);
		stored.CapturedAtUtc.Should().Be(clock.GetUtcNow());

		var recovery = new BrowserGameSessionSaveStore(origin);
		recovery.Save("untouched");
		origin.DenyReads = true;
		reopened.Load().Should().BeEmpty();
		FluentActions.Invoking(() => reopened.Capture(Names.Reverse().ToArray(), counts))
			.Should().Throw<IOException>();
		origin.DenyReads = false;
		origin.DenyWrites = _ => true;
		FluentActions.Invoking(() => reopened.Delete(stored)).Should().Throw<IOException>();
		reopened.Load().Should().ContainSingle().Which.PlayerNames.Should().Equal(Names);
		origin.DenyWrites = _ => false;
		reopened.Delete(stored);
		recent.Load().Should().BeEmpty();
		recovery.Load().Should().Be("untouched");
	}

	[Theory]
	[InlineData("invalid")]
	[InlineData("[null]")]
	[InlineData("[{}]")]
	[InlineData("[{\"PlayerNames\":null,\"RoleCounts\":{},\"CapturedAtUtc\":\"2026-03-01T10:00:00Z\"}]")]
	public void MalformedRecentHistory_IsIgnoredUntilTheNextCapture(string malformed)
	{
		var origin = new LocalStorage();
		var recent = new BrowserRecentSetupStore(origin, new ManualTimeProvider());
		var counts = Roles.GroupBy(role => role).ToDictionary(group => group.Key, group => group.Count());
		recent.Capture(Names, counts);
		var stored = recent.Load().Single();
		origin.Items[origin.Items.Keys.Single()] = malformed;

		recent.Load().Should().BeEmpty();
		FluentActions.Invoking(() => recent.Delete(stored)).Should().Throw<InvalidDataException>();
		origin.Items.Values.Single().Should().Be(malformed);
		recent.Capture(Names, counts);
		recent.Load().Should().ContainSingle().Which.PlayerNames.Should().Equal(Names);
	}

	[Fact]
	public async Task TerminalCache_PublishesOnlyAuthorizedCurrentRecordsAndPreservesPreviousBytesOnFailure()
	{
		var origin = new LocalStorage();
		var cache = new BrowserTerminalLobbyCacheStore(origin);
		(await cache.ReadAsync()).Should().BeNull();
		var scenario = new SimulationScenario(5,
			[MainRoleType.SimpleWerewolf, MainRoleType.SimpleWerewolf, MainRoleType.SimpleWerewolf,
				MainRoleType.SimpleVillager, MainRoleType.SimpleVillager]);
		var capability = SimulatorCapability.SafetyScreening;
		var result = new TerminalLobbyEvaluator().Evaluate(
			scenario, capability, LobbyEvaluationDepth.DegenerateScreeningOnly)
			.Should().BeOfType<AlreadyDecidedTerminalEvaluation>().Which;
		var record = TerminalLobbyCache.Capture(scenario, capability, result);
		var bytes = TerminalLobbyCache.Write(TerminalLobbyCache.CreateDocument([record]));

		await using var rejected = await cache.StageWriteAsync(bytes);
		rejected.TryCommit(_ => false).Should().BeFalse();
		(await cache.ReadAsync()).Should().BeNull();
		await using var staged = await cache.StageWriteAsync(bytes);
		(await cache.ReadAsync()).Should().BeNull();
		staged.TryCommit(Authorize).Should().BeTrue();
		var reopened = new BrowserTerminalLobbyCacheStore(origin);
		var read = await reopened.ReadAsync();
		var document = TerminalLobbyCache.ReadDocument(read!.Value.Span, SimulatorCapabilityRegistry.Production);
		TerminalLobbyCache.TryGet(document.Document!, scenario, capability, out var saved).Should().BeTrue();
		saved.CompatibilityIdentity.Should().Be(record.CompatibilityIdentity);
		TerminalLobbyCache.TryGet(document.Document!, new SimulationScenario(5, Roles), capability, out _).Should().BeFalse();

		origin.DenyWrites = _ => true;
		await using var failed = await cache.StageWriteAsync(TerminalLobbyCache.Write(TerminalLobbyCache.CreateDocument([])));
		FluentActions.Invoking(() => failed.TryCommit(Authorize)).Should().Throw<IOException>();
		(await reopened.ReadAsync())!.Value.ToArray().Should().Equal(bytes);
	}

	[Fact]
	public async Task TerminalCache_InvalidatedOrCanceledWorkCannotReplaceNewerRecords()
	{
		var origin = new LocalStorage();
		var cache = new BrowserTerminalLobbyCacheStore(origin);
		using var cancellation = new CancellationTokenSource();
		await using var canceled = await cache.StageWriteAsync("canceled"u8.ToArray(), cancellation.Token);
		cancellation.Cancel();
		FluentActions.Invoking(() => canceled.TryCommit(Authorize)).Should().Throw<OperationCanceledException>();
		(await cache.ReadAsync()).Should().BeNull();

		await using var stale = await cache.StageWriteAsync("stale"u8.ToArray());
		await using var current = await cache.StageWriteAsync("current"u8.ToArray());
		current.TryCommit(Authorize).Should().BeTrue();
		FluentActions.Invoking(() => stale.TryCommit(Authorize)).Should().Throw<IOException>();
		(await cache.ReadAsync())!.Value.ToArray().Should().Equal("current"u8.ToArray());
	}

	[Fact]
	public async Task TerminalCache_ReadFailureCannotOverwriteEarlierHistoryWithAPartialDocument()
	{
		var origin = new LocalStorage();
		var cache = new BrowserTerminalLobbyCacheStore(origin);
		await using var current = await cache.StageWriteAsync("previous"u8.ToArray());
		current.TryCommit(Authorize).Should().BeTrue();

		origin.DenyReads = true;
		await FluentActions.Awaiting(async () => await cache.ReadAsync()).Should().ThrowAsync<IOException>();
		origin.DenyReads = false;
		await using var partial = await cache.StageWriteAsync("partial"u8.ToArray());
		FluentActions.Invoking(() => partial.TryCommit(Authorize)).Should().Throw<IOException>();
		(await cache.ReadAsync())!.Value.ToArray().Should().Equal("previous"u8.ToArray());
	}

	private static bool Authorize(Action commit)
	{
		commit();
		return true;
	}

	[Fact]
	public void Recovery_StaleWindowCannotOverwriteOrClearNewerProgress()
	{
		var origin = new LocalStorage();
		var first = new BrowserGameSessionSaveStore(origin);
		var second = new BrowserGameSessionSaveStore(origin);
		first.Save("previous");
		second.Load().Should().Be("previous");
		first.Save("newer");

		FluentActions.Invoking(() => second.Save("stale")).Should().Throw<IOException>();
		FluentActions.Invoking(second.Clear).Should().Throw<IOException>();
		new BrowserGameSessionSaveStore(origin).Load().Should().Be("newer");
	}

	private sealed class LocalStorage : IJSInProcessRuntime
	{
		public Dictionary<string, string> Items { get; } = [];
		public bool DenyReads { get; set; }
		public Func<string, bool> DenyWrites { get; set; } = _ => false;

		public T Invoke<T>(string identifier, params object?[]? args)
		{
			var key = (string)args![0]!;
			if (identifier == "localStorage.getItem")
			{
				if (DenyReads) throw new JSException("SecurityError");
				return (T)(object)Items.GetValueOrDefault(key)!;
			}
			if (DenyWrites(key)) throw new JSException("QuotaExceededError");
			if (identifier == "localStorage.removeItem") Items.Remove(key);
			else if (identifier == "localStorage.setItem") Items[key] = (string)args[1]!;
			else throw new NotSupportedException(identifier);
			return default!;
		}

		public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
			throw new NotSupportedException();
		public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) =>
			throw new NotSupportedException();
	}
}
