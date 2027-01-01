using Werewolves.Core.StateModels.Models;

namespace Werewolves.Client.Services;

/// <summary>The top digit is the group, the bottom digit the position within it. Both start at one.</summary>
public static class NecklaceCode
{
	private const int SeatsPerGroup = 5;

	public static int FromSeat(int seatNumber)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(seatNumber, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(seatNumber, GameSessionConfig.MaximumPlayerCount);

		var groupIndex = Math.DivRem(seatNumber - 1, SeatsPerGroup, out var positionIndex);
		return (groupIndex + 1) * 10 + (positionIndex + 1);
	}

	public static bool TryToSeat(int code, out int seatNumber)
	{
		seatNumber = 0;
		var group = Math.DivRem(code, 10, out var position);
		if (group < 1 || position is < 1 or > SeatsPerGroup)
		{
			return false;
		}

		var seat = (group - 1) * SeatsPerGroup + position;
		if (seat > GameSessionConfig.MaximumPlayerCount)
		{
			return false;
		}

		seatNumber = seat;
		return true;
	}
}
