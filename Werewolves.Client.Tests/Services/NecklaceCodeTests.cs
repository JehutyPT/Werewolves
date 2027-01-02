using FluentAssertions;
using Werewolves.Client.Services;
using Werewolves.Core.StateModels.Models;
using Xunit;

namespace Werewolves.Client.Tests.Services;

public class NecklaceCodeTests
{
	[Fact]
	public void PrintedCodesRoundTripForEverySupportedSeat()
	{
		int[] codes = [
			11, 12, 13, 14, 15, 21, 22, 23, 24, 25,
			31, 32, 33, 34, 35, 41, 42, 43, 44, 45,
			51, 52, 53, 54, 55, 61, 62, 63, 64, 65
		];

		codes.Should().HaveCount(GameSessionConfig.MaximumPlayerCount);
		for (var i = 0; i < codes.Length; i++)
		{
			NecklaceCode.FromSeat(i + 1).Should().Be(codes[i]);
			NecklaceCode.TryToSeat(codes[i], out var seat).Should().BeTrue();
			seat.Should().Be(i + 1);
		}
	}

	[Theory]
	[InlineData(-11)]
	[InlineData(0)]
	[InlineData(5)]
	[InlineData(10)]
	[InlineData(16)]
	[InlineData(20)]
	[InlineData(29)]
	[InlineData(66)]
	[InlineData(71)]
	[InlineData(int.MaxValue)]
	public void InvalidCodeDoesNotAliasARealSeat(int code)
	{
		NecklaceCode.TryToSeat(code, out var seat).Should().BeFalse();
		seat.Should().Be(0);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(31)]
	public void InvalidSeatIsRejected(int seat)
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => NecklaceCode.FromSeat(seat));
	}
}
