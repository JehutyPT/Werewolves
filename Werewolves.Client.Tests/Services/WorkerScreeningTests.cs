using System.Text;
using FluentAssertions;
using Microsoft.JSInterop;
using Werewolves.Client.Services;
using Werewolves.Client.Tests.Helpers;
using Werewolves.Client.Web.Screening;
using Werewolves.Core.GameLogic.Simulation;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Models.Simulation;
using Xunit;
using static Werewolves.Core.StateModels.Enums.MainRoleType;

namespace Werewolves.Client.Tests.Services;

public class WorkerScreeningTests
{
	private static readonly SimulatorCapability Safety = SimulatorCapability.SafetyScreening;
	private const LobbyEvaluationDepth Depth = LobbyEvaluationDepth.DegenerateScreeningOnly;

	[Fact]
	public void RequestRetainsBothOffersConditionalSetupAndBranchPolicy()
	{
		MainRoleType[] pool = [Thief, SimpleWerewolf, SimpleVillager, SimpleVillager, SimpleVillager];
		var scenario = new SimulationScenario(
			5, [.. pool, Actor, PrejudicedManipulator], pool, Actor, PrejudicedManipulator,
			new ActorSetupCards([Seer, Witch, Hunter]),
			publicGroupPartition: CanonicalPublicGroupPartition.Create(5, [1, 4], [2, 3, 5]));
		var request = Safety.CreateCompatibilityIdentity(scenario);
		var decoded = ScreeningProtocol.ReadScenario(request.ToString());
		decoded.ToCanonical().Should().Be(scenario.ToCanonical());
		decoded.ThiefOfferBranchPolicy!.Branches.Should().HaveCount(3);

		var foreign = () => ScreeningProtocol.ReadScenario(
			SimulatorCapability.FullProbability.CreateCompatibilityIdentity(scenario).ToString());
		foreign.Should().Throw<FormatException>();
	}

	[Fact]
	public async Task PassReleasesExitWithoutPersistingEvidence()
	{
		var cache = new InMemoryTerminalLobbyCacheStore();
		using var coordinator = await ResolveAsync(Lobby(1), cache, ScreeningProtocol.Passed);
		coordinator.State.Kind.Should().Be(LobbyEvaluationStateKind.ScreeningPassed);
		coordinator.TryRequestLobbyExit().Should().BeTrue();
		(await cache.ReadAsync()).GetValueOrDefault().IsEmpty.Should().BeTrue();
	}

	[Theory]
	[InlineData(2, LobbyEvaluationStateKind.Degenerate)]
	[InlineData(3, LobbyEvaluationStateKind.AlreadyDecided)]
	public async Task ExactTerminalEvidenceBlocksAndPersists(int wolves, LobbyEvaluationStateKind expected)
	{
		var lobby = Lobby(wolves);
		var cache = new InMemoryTerminalLobbyCacheStore();
		using var coordinator = await ResolveAsync(lobby, cache,
			request => wolves == 3 ? ScreeningProtocol.Evaluate(request) : DegenerateRecord(request));
		coordinator.State.Kind.Should().Be(expected);
		coordinator.TryRequestLobbyExit().Should().BeFalse();
		var bytes = await cache.ReadAsync();
		var document = TerminalLobbyCache.ReadDocument(bytes!.Value.Span, SimulatorCapabilityRegistry.Production);
		document.IsUsable.Should().BeTrue();
		document.Document!.Records.Should().ContainSingle()
			.Which.CompatibilityIdentity.Should().Be(Safety.CreateCompatibilityIdentity(lobby.CreateSimulationScenario()));
	}

	[Fact]
	public async Task MalformedForeignOrIncompatibleEvidenceNeverPassesOrPersists()
	{
		var scenario = Lobby(1).CreateSimulationScenario();
		var other = Safety.CreateCompatibilityIdentity(Lobby(2).CreateSimulationScenario()).ToString();
		var full = SimulatorCapability.FullProbability.CreateCompatibilityIdentity(scenario);
		var current = DegenerateRecord(Safety.CreateCompatibilityIdentity(scenario).ToString());
		var malformed = current[..^1];
		var incomplete = current.Replace("\"completed\":1000", "\"completed\":999");
		foreach (var reply in new string?[]
		{
			null, "", malformed, incomplete, DegenerateRecord(other),
			ScreeningProtocol.Passed(other), ScreeningProtocol.Passed(full.ToString())
		})
		{
			var cache = new InMemoryTerminalLobbyCacheStore();
			using var coordinator = await ResolveAsync(Lobby(1), cache, _ => reply);
			coordinator.State.Kind.Should().Be(LobbyEvaluationStateKind.CouldNotEvaluate);
			coordinator.TryRequestLobbyExit().Should().BeTrue();
			(await cache.ReadAsync()).GetValueOrDefault().IsEmpty.Should().BeTrue();
		}

		using var decided = await ResolveAsync(Lobby(3), new InMemoryTerminalLobbyCacheStore(), ScreeningProtocol.Passed);
		decided.State.Kind.Should().Be(LobbyEvaluationStateKind.CouldNotEvaluate);
	}

	[Fact]
	public async Task WorkerFailureReleasesExitWithoutAValidResult()
	{
		using var coordinator = await ResolveAsync(Lobby(1), new InMemoryTerminalLobbyCacheStore(),
			_ => throw new JSException("Worker unavailable"));
		coordinator.State.Kind.Should().Be(LobbyEvaluationStateKind.CouldNotEvaluate);
		coordinator.TryRequestLobbyExit().Should().BeTrue();
	}

	[Fact]
	public async Task DeadlineStopsWorkerAndRejectsLateEvidence()
	{
		var clock = new ManualTimeProvider();
		var worker = new WorkerRuntime();
		var evaluator = new BrowserLobbyEvaluator(worker, clock);
		var result = evaluator.EvaluateAsync(Lobby(1).CreateSimulationScenario(), Safety, Depth);
		clock.Advance(TimeSpan.FromSeconds(119));
		result.IsCompleted.Should().BeFalse();
		clock.Advance(TimeSpan.FromSeconds(1));
		(await result.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeOfType<CouldNotEvaluateLobbyEvaluation>();
		worker.Stopped.IsCompleted.Should().BeTrue();
	}

	[Fact]
	public async Task ChangedScenarioStopsObsoleteWorkerWithoutCachingItsLateTerminalResult()
	{
		var worker = new WorkerRuntime();
		var cache = new InMemoryTerminalLobbyCacheStore();
		var lobby = Lobby(2);
		using var coordinator = new LobbyEvaluationCoordinator(
			lobby, cache, new BrowserLobbyEvaluator(worker, TimeProvider.System),
			new LobbyEvaluationSettings(Safety, Depth));
		coordinator.TryRequestLobbyExit().Should().BeFalse();
		await worker.Started.WaitAsync(TimeSpan.FromSeconds(5));
		lobby.DecrementRole(SimpleWerewolf);
		await worker.Stopped.WaitAsync(TimeSpan.FromSeconds(5));
		coordinator.State.Kind.Should().Be(LobbyEvaluationStateKind.NotApplicable);
		(await cache.ReadAsync()).GetValueOrDefault().IsEmpty.Should().BeTrue();
	}

	private static async Task<LobbyEvaluationCoordinator> ResolveAsync(
		LobbySetupState lobby, InMemoryTerminalLobbyCacheStore cache, Func<string, string?> reply)
	{
		var coordinator = new LobbyEvaluationCoordinator(
			lobby, cache, new BrowserLobbyEvaluator(new WorkerRuntime(reply), TimeProvider.System),
			new LobbyEvaluationSettings(Safety, Depth));
		var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		coordinator.StateChanged += (_, _) => settled.TrySetResult();
		coordinator.TryRequestLobbyExit();
		if (coordinator.State.Kind == LobbyEvaluationStateKind.Pending)
		{
			await settled.Task.WaitAsync(TimeSpan.FromSeconds(5));
		}
		return coordinator;
	}

	private static LobbySetupState Lobby(int wolves)
	{
		var lobby = LobbySetupMetadataFixture.StateWithRoles(SimpleWerewolf, SimpleVillager);
		for (var i = 0; i < 5; i++)
		{
			lobby.AddPlayer($"Player {i + 1}");
			lobby.IncrementRole(i < wolves ? SimpleWerewolf : SimpleVillager);
		}
		return lobby;
	}

	private static string DegenerateRecord(string request)
	{
		const int runs = TerminalLobbyEvaluator.ScreeningAttemptCount;
		var winner = new SingleFactionGameResult(Faction.Werewolf);
		return Encoding.UTF8.GetString(TerminalLobbyCache.Write(new DegenerateTerminalCacheRecord(
			SimulationCompatibilityIdentity.Parse(request),
			[new(winner, runs, runs), new(new SingleFactionGameResult(Faction.Villager), 0, runs),
				new(new NoWinnerGameResult(), 0, runs)],
			[new(winner, 1, VictoryCheckWindow.Dawn, runs, runs)], Safety)));
	}

	private sealed class WorkerRuntime(Func<string, string?>? reply = null) : IJSRuntime
	{
		private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private string? _id;
		public Task Started => _started.Task;
		public Task Stopped => _stopped.Task;

		public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
			InvokeAsync<T>(identifier, CancellationToken.None, args);

		public async ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args)
		{
			if (identifier == "werewolvesScreening.cancel" && (string?)args![0] == _id)
			{
				_stopped.TrySetResult();
				return default!;
			}
			_id = (string)args![0]!;
			var request = (string)args[1]!;
			_started.TrySetResult();
			if (reply is not null)
			{
				return (T)(object)reply(request)!;
			}
			await _stopped.Task;
			return (T)(object)DegenerateRecord(request);
		}
	}
}
