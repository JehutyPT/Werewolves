using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Werewolves.Client.Components.Pages;
using Werewolves.Client.Fixtures;
using Werewolves.Client.Resources;
using Werewolves.Client.Services;
using Werewolves.Client.Testing;
using Werewolves.Client.Tests.Helpers;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Models.Instructions;
using Werewolves.Core.StateModels.Resources;
using Xunit;
using PlayerNames = Werewolves.Client.Tests.Helpers.ClientTestReferences.PlayerNames;

namespace Werewolves.Client.Tests.Components;

public sealed class DashboardAudioBunitTests
{
	[Fact]
	public void BearGrowl_OffersRecordingOrImitationOnlyWhilePlayable()
	{
		using var context = new ModeratorComponentTestContext();
		var audio = new RecordingAudio();
		audio.Ready.SetResult();
		context.Services.AddSingleton<IInstructionAudioPlayback>(audio);
		var game = context.Services.GetRequiredService<GameClientManager>();
		var night = StartNight(game, MainRoleType.BearTamer);
		var seats = game.CurrentSession!.GetPlayers().Select(player => player.Id).ToArray();
		game.ProcessInput(night.CreateResponse());
		Select(seats[1]); // Identify the Bear Tamer beside a wolf.
		Select(seats[0]);
		Select(seats[3]);
		Confirm();
		Confirm();
		var reveal = game.CurrentInstruction.Should().BeOfType<AssignRolesInstruction>().Subject;
		game.ProcessInput(reveal.CreateResponse(reveal.PlayersForAssignment.ToDictionary(id => id, _ => MainRoleType.SimpleVillager)));
		var growl = game.CurrentInstruction.Should().BeOfType<ConfirmationInstruction>().Subject;
		growl.PrivateInstruction.Should().Be(GameStrings.BearTamerGrowlInstruction);
		var dashboard = context.RenderModeratorComponent<DashboardPage>();

		dashboard.Find("main").TextContent.Should().Contain(ClientStrings.Dashboard_BearGrowlGuidance)
			.And.NotContain(GameStrings.BearTamerGrowlInstruction);
		dashboard.FindAll("button").Single(button => button.TextContent.Trim() == ClientStrings.Dashboard_BearGrowl).Click();
		audio.Played.Should().Equal((growl.InstructionId, SoundEffectsEnum.BearGrowl));
		game.CurrentInstruction.Should().BeSameAs(growl);
		dashboard.Find($"button[aria-label='{ClientStrings.Dashboard_AudioMute}']").Click();
		dashboard.Find("main").TextContent.Should().Contain(GameStrings.BearTamerGrowlInstruction)
			.And.NotContain(ClientStrings.Dashboard_BearGrowlGuidance);

		void Select(Guid player) => game.ProcessInput(((SelectPlayersInstruction)game.CurrentInstruction!).CreateResponse([player]));
		void Confirm() => game.ProcessInput(((ConfirmationInstruction)game.CurrentInstruction!).CreateResponse());
	}

	[Fact]
	public void VolumeSliders_ChangeEachChannelIndependently_AndDoNotUnmute()
	{
		using var context = new ModeratorComponentTestContext();
		var audio = new RecordingAudio();
		context.Services.AddSingleton<IInstructionAudioPlayback>(audio);
		var game = context.Services.GetRequiredService<GameClientManager>();
		StartNight(game);
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		dashboard.Find($"button[aria-label='{ClientStrings.Dashboard_AudioMute}']").Click();

		void SetLevel(string label, string value) =>
			dashboard.Find($"input[aria-label='{label}']").Input(value);

		SetLevel(ClientStrings.Dashboard_AudioMusic, "40");
		audio.MusicVolume.Should().Be(0.4);
		audio.EffectsVolume.Should().Be(0.7);
		SetLevel(ClientStrings.Dashboard_AudioEffects, "90");
		audio.MusicVolume.Should().Be(0.4);
		audio.EffectsVolume.Should().Be(0.9);
		audio.IsMuted.Should().BeTrue();
	}

	[Fact]
	public void ContinuedWolfCall_ChecksAvailableFilesWithoutPlaying()
	{
		using var previous = new ModeratorComponentTestContext();
		var before = previous.Services.GetRequiredService<GameClientManager>();
		var night = StartNight(before, MainRoleType.LittleGirl);
		before.ProcessInput(night.CreateResponse());
		// The accepted identification makes the following pack call a stable checkpoint.
		var identify = before.CurrentInstruction.Should().BeOfType<SelectPlayersInstruction>().Subject;
		before.ProcessInput(identify.CreateResponse([identify.SelectablePlayerIds.First()])).IsSuccess.Should().BeTrue();
		using var context = new ModeratorComponentTestContext();
		context.Services.AddSingleton(previous.Services.GetRequiredService<IGameSessionSaveStore>());
		var audio = new RecordingAudio();
		audio.Ready.SetResult();
		context.Services.AddSingleton<IInstructionAudioPlayback>(audio);
		var game = context.Services.GetRequiredService<GameClientManager>();
		game.CurrentInstruction!.InstructionId.Should().Be(before.CurrentInstruction!.InstructionId);

		var dashboard = context.RenderModeratorComponent<DashboardPage>();

		dashboard.FindAll("button").Should().ContainSingle(button => button.TextContent.Trim() == ClientStrings.Dashboard_WolfHowl);
		audio.Played.Should().BeEmpty();
	}

	private static ConfirmationInstruction StartNight(GameClientManager game, MainRoleType second = MainRoleType.SimpleVillager)
	{
		var start = game.StartPreparedGame(PlayerNames.DefaultFive,
			[
				MainRoleType.SimpleWerewolf,
				second,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager,
				MainRoleType.SimpleVillager
			]);
		game.ProcessInput(start.CreateResponse());
		return game.CurrentInstruction.Should().BeOfType<ConfirmationInstruction>().Subject;
	}

	[Fact]
	public void WolfCall_OffersReplayOnlyWhenReady_WithoutSubmittingTheSelection()
	{
		using var context = new ModeratorComponentTestContext();
		var audio = new RecordingAudio();
		context.Services.AddSingleton<IInstructionAudioPlayback>(audio);
		var game = context.Services.GetRequiredService<GameClientManager>();
		var night = StartNight(game);
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		game.ProcessInput(night.CreateResponse());
		var call = game.CurrentInstruction.Should().BeOfType<SelectPlayersInstruction>().Subject;
		dashboard.Markup.Should().NotContain(ClientStrings.Dashboard_WolfHowl);

		audio.Ready.SetResult();

		dashboard.WaitForAssertion(() => dashboard.FindAll("button")
			.Should().ContainSingle(button => button.TextContent.Trim() == ClientStrings.Dashboard_WolfHowl));
		dashboard.FindAll($"[data-testid='{ModeratorUiTestIds.DashboardActionZone}']").Should().ContainSingle();
		PlayHowl();
		PlayHowl();
		audio.Played.Should().Equal((call.InstructionId, SoundEffectsEnum.WolfHowl), (call.InstructionId, SoundEffectsEnum.WolfHowl));
		game.CurrentInstruction.Should().BeSameAs(call);

		void PlayHowl() => dashboard.FindAll("button").Single(button => button.TextContent.Trim() == ClientStrings.Dashboard_WolfHowl).Click();
	}

	[Fact]
	public void EncyclopediaDuringWolfCall_DoesNotReplayOrRemountThePendingCall()
	{
		using var context = new ModeratorComponentTestContext();
		context.JSInterop.SetupModule("./_content/Werewolves.Client.Shared/js/encyclopedia.js").Mode = JSRuntimeMode.Loose;
		var audio = new RecordingAudio();
		audio.Ready.SetResult();
		context.Services.AddSingleton<IInstructionAudioPlayback>(audio);
		var game = context.Services.GetRequiredService<GameClientManager>();
		var night = StartNight(game);
		game.ProcessInput(night.CreateResponse()).IsSuccess.Should().BeTrue();
		var call = game.CurrentInstruction!;
		var dashboard = context.RenderModeratorComponent<DashboardPage>();
		var reconciliations = audio.Reconciliations;

		dashboard.FindButtonByAccessibleName(ClientStrings.Guide_Open).Click();
		// Delayed input from the obscured dashboard cannot play an effect or change the mute setting.
		dashboard.FindAll("main button").Single(button => button.TextContent.Trim() == ClientStrings.Dashboard_WolfHowl).Click();
		dashboard.FindButtonByAccessibleName(ClientStrings.Dashboard_AudioMute).Click();
		dashboard.FindAll("dialog button").Single(button => button.TextContent.Trim() == ClientStrings.Guide_ReturnGame).Click();

		game.CurrentInstruction.Should().BeSameAs(call);
		audio.IsMuted.Should().BeFalse();
		audio.Reconciliations.Should().Be(reconciliations);
		audio.Played.Should().BeEmpty();
		dashboard.FindAll("button").Single(button => button.TextContent.Trim() == ClientStrings.Dashboard_WolfHowl).Click();
		audio.Played.Should().Equal((call.InstructionId, SoundEffectsEnum.WolfHowl));
	}

	private sealed class RecordingAudio : IInstructionAudioPlayback
	{
		public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public bool IsSupported => true;
		public bool IsMuted { get; private set; }
		public double MusicVolume { get; private set; } = 0.3;
		public double EffectsVolume { get; private set; } = 0.7;
		public Guid? CurrentInstructionId { get; private set; }
		public IReadOnlyList<SoundEffectsEnum> AvailableEffects { get; private set; } = [];
		public List<(Guid, SoundEffectsEnum)> Played { get; } = [];
		public int Reconciliations { get; private set; }

		public Task SetVolumesAsync(double musicVolume, double effectsVolume, CancellationToken cancellationToken = default)
		{
			MusicVolume = musicVolume;
			EffectsVolume = effectsVolume;
			return Task.CompletedTask;
		}

		public async Task ReconcileAsync(ModeratorInstruction? instruction, CancellationToken cancellationToken = default)
		{
			Reconciliations++;
			if (instruction is { SoundEffects.Count: > 0 })
			{
				await Ready.Task;
			}
			CurrentInstructionId = instruction?.InstructionId;
			AvailableEffects = instruction?.SoundEffects ?? [];
		}

		public Task PlayEffectAsync(Guid instructionId, SoundEffectsEnum effect, CancellationToken cancellationToken = default)
		{
			Played.Add((instructionId, effect));
			return Task.CompletedTask;
		}

		public Task SetMutedAsync(bool isMuted, ModeratorInstruction? instruction, CancellationToken cancellationToken = default)
		{
			IsMuted = isMuted;
			return Task.CompletedTask;
		}
	}
}
