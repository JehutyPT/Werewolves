using Microsoft.JSInterop;
using Werewolves.Client.Services;
using Werewolves.Core.GameLogic.Simulation;
using Werewolves.Core.StateModels.Models.Simulation;

namespace Werewolves.Client.Web.Screening;

public sealed class BrowserLobbyEvaluator(IJSRuntime runtime, TimeProvider clock) : ILobbyTerminalEvaluator
{
	private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(120);

	public async Task<LobbyEvaluationResult> EvaluateAsync(
		SimulationScenario scenario,
		SimulatorCapability capability,
		LobbyEvaluationDepth depth,
		CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (depth != LobbyEvaluationDepth.DegenerateScreeningOnly ||
			capability != SimulatorCapability.SafetyScreening)
		{
			return new CouldNotEvaluateLobbyEvaluation();
		}

		var id = Guid.NewGuid().ToString("N");
		var request = capability.CreateCompatibilityIdentity(scenario).ToString();
		try
		{
			var reply = await runtime.InvokeAsync<string?>(
				"werewolvesScreening.evaluate", id, request, Deadline.TotalMilliseconds)
				.AsTask().WaitAsync(Deadline, clock, cancellationToken);
			cancellationToken.ThrowIfCancellationRequested();
			return ScreeningProtocol.ReadResponse(scenario, reply);
		}
		catch
		{
			// Stopping the managed wait alone would leave the CPU-bound worker
			// running. Close only this request, even if a newer one has started.
			try
			{
				await runtime.InvokeVoidAsync("werewolvesScreening.cancel", id);
			}
			catch (Exception)
			{
				// The bridge may be unavailable. The script also enforces the deadline.
			}
			cancellationToken.ThrowIfCancellationRequested();
			return new CouldNotEvaluateLobbyEvaluation();
		}
	}
}
