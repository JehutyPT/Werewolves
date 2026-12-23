using FluentAssertions;
using Werewolves.Core.StateModels.Core;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Log;
using Xunit;

namespace Werewolves.Core.Tests.Unit;

/// <summary>
/// Invalid controls for which committed reveals count as an Actor already shown
/// before a later borrowed Vote consequence. The accepted sequences are proven
/// through public Game Service scenarios in ActorBorrowedDayVoteTests.
/// </summary>
public sealed class ActorCardRevealHistoryTests
{
	private const int Turn = 3;
	private static readonly Guid Actor = Guid.NewGuid();
	private static readonly Guid Other = Guid.NewGuid();

	[Fact]
	public void EarlierActorReveal_OfTheSamePlayer_Counts()
	{
		List<GameLogEntryBase> history = [Reveal(Actor, MainRoleType.Actor, 2), Marker(), Marker()];

		IsShown(history, voteIndex: 1).Should().BeTrue();
	}

	[Fact]
	public void TodaysDayRevealInsideTheConsequenceWindow_Counts()
	{
		List<GameLogEntryBase> history = [Marker(), Reveal(Actor, MainRoleType.Actor, Turn), Marker()];

		IsShown(history, voteIndex: 0, upperIndex: 2).Should().BeTrue();
	}

	[Fact]
	public void MissingReveal_DoesNotCount()
	{
		List<GameLogEntryBase> history = [Marker(), Marker(), Marker()];

		IsShown(history, voteIndex: 1).Should().BeFalse();
	}

	[Fact]
	public void ServantSelfRevealOnly_DoesNotCount()
	{
		List<GameLogEntryBase> history = [Reveal(Actor, MainRoleType.DevotedServant, 2), Marker(), Marker()];

		IsShown(history, voteIndex: 1).Should().BeFalse();
	}

	[Fact]
	public void LaterRevealOfAnotherRole_MakesTheEarlierActorRevealStale()
	{
		List<GameLogEntryBase> history =
		[
			Reveal(Actor, MainRoleType.Actor, 1),
			Reveal(Actor, MainRoleType.VillageIdiot, 2),
			Marker(),
			Marker()
		];

		IsShown(history, voteIndex: 2).Should().BeFalse();
	}

	[Fact]
	public void PermanentRoleSwapAfterTheReveal_MakesItStale()
	{
		List<GameLogEntryBase> history =
		[
			Reveal(Actor, MainRoleType.Actor, 1),
			Swap(Actor),
			Marker(),
			Marker()
		];

		IsShown(history, voteIndex: 2).Should().BeFalse();
	}

	[Fact]
	public void PermanentRoleSwapOfAnotherPlayer_KeepsTheReveal()
	{
		List<GameLogEntryBase> history =
		[
			Reveal(Actor, MainRoleType.Actor, 1),
			Swap(Other),
			Marker(),
			Marker()
		];

		IsShown(history, voteIndex: 2).Should().BeTrue();
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void ServantTakeInvolvingThePlayerAfterTheReveal_MakesItStale(bool playerIsServant)
	{
		List<GameLogEntryBase> history =
		[
			Reveal(Actor, MainRoleType.Actor, 1),
			playerIsServant ? ServantTake(Actor, Other) : ServantTake(Other, Actor),
			Marker(),
			Marker()
		];

		IsShown(history, voteIndex: 2).Should().BeFalse();
	}

	[Fact]
	public void AnotherPlayersActorReveal_DoesNotCount()
	{
		List<GameLogEntryBase> history = [Reveal(Other, MainRoleType.Actor, 2), Marker(), Marker()];

		IsShown(history, voteIndex: 1).Should().BeFalse();
	}

	[Theory]
	[InlineData(Turn - 1, GamePhase.Day)]
	[InlineData(Turn, GamePhase.Night)]
	public void InWindowRevealFromAnotherTurnOrPhase_DoesNotCount(int turn, GamePhase phase)
	{
		List<GameLogEntryBase> history = [Marker(), Reveal(Actor, MainRoleType.Actor, turn, phase), Marker()];

		IsShown(history, voteIndex: 0, upperIndex: 2).Should().BeFalse();
	}

	[Fact]
	public void RevealAtOrAfterTheUpperBound_DoesNotCount()
	{
		List<GameLogEntryBase> history = [Marker(), Marker(), Reveal(Actor, MainRoleType.Actor, Turn)];

		IsShown(history, voteIndex: 0, upperIndex: 2).Should().BeFalse();
	}

	[Theory]
	[InlineData(-1, 2)]
	[InlineData(1, 1)]
	[InlineData(0, 4)]
	public void InvalidBounds_DoNotCount(int voteIndex, int upperIndex)
	{
		List<GameLogEntryBase> history = [Reveal(Actor, MainRoleType.Actor, 1), Marker(), Marker()];

		IsShown(history, voteIndex, upperIndex).Should().BeFalse();
	}

	private static bool IsShown(
		IReadOnlyList<GameLogEntryBase> history,
		int voteIndex,
		int? upperIndex = null) =>
		ActorCardRevealHistory.IsShownBefore(
			history,
			Actor,
			Turn,
			voteIndex,
			upperIndex ?? voteIndex + 1);

	private static RoleRevealLogEntry Reveal(
		Guid playerId,
		MainRoleType role,
		int turn,
		GamePhase phase = GamePhase.Day) => new()
	{
		Timestamp = DateTimeOffset.UnixEpoch,
		TurnNumber = turn,
		CurrentPhase = phase,
		RevealedRoles = new() { [playerId] = role }
	};

	private static RoleRevealLogEntry Marker() => new()
	{
		Timestamp = DateTimeOffset.UnixEpoch,
		TurnNumber = Turn,
		CurrentPhase = GamePhase.Day,
		RevealedRoles = []
	};

	// Only the Servant and Vote Target identities matter to the reveal-history check.
	private static DevotedServantRoleTakenCommittedLogEntry ServantTake(Guid servantId, Guid voteTargetId) => new()
	{
		Timestamp = DateTimeOffset.UnixEpoch,
		TurnNumber = 2,
		CurrentPhase = GamePhase.Day,
		RoleLockInVersion = 1,
		ActingPlayerId = servantId,
		VoteTargetId = voteTargetId,
		ObservedPrintedRole = MainRoleType.Actor,
		NewCurrentRole = MainRoleType.Actor,
		ExpectedTargetCurrentRole = MainRoleType.Actor,
		PhysicalCards = null!,
		Policy = null!,
		StateChanges = null!,
		Source = null!,
		Facts = [],
		NewPowerInstanceId = Guid.NewGuid(),
		PowerInstanceOrigin = RolePowerInstanceOrigin.Swapped
	};

	// Only the swapped Player identity matters to the reveal-history check.
	private static PermanentRoleSwapCommittedLogEntry Swap(Guid playerId) => new()
	{
		Timestamp = DateTimeOffset.UnixEpoch,
		TurnNumber = 2,
		CurrentPhase = GamePhase.Night,
		RoleLockInVersion = 1,
		PlayerId = playerId,
		ExpectedCurrentRole = MainRoleType.Actor,
		NewCurrentRole = MainRoleType.SimpleVillager,
		PhysicalCards = null!,
		Policy = null!,
		StateChanges = null!,
		Source = null!,
		Facts = [],
		NewPowerInstanceId = Guid.NewGuid(),
		PowerInstanceOrigin = RolePowerInstanceOrigin.Swapped
	};
}
