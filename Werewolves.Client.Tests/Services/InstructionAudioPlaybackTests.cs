using FluentAssertions;
using Microsoft.Extensions.Logging;
using Werewolves.Client.Services;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Models;
using Werewolves.Core.StateModels.Resources;
using Xunit;

namespace Werewolves.Client.Tests.Services;

public class InstructionAudioPlaybackTests
{
	private const SoundEffectsEnum FirstEffect = (SoundEffectsEnum)1;
	private const SoundEffectsEnum SecondEffect = (SoundEffectsEnum)2;

	[Fact]
	public async Task ReconcileAsync_WithMappedAvailableEffect_PreparesManualReplayWithoutAutoplay()
	{
		var context = PlaybackContext.Create(
			new Dictionary<SoundEffectsEnum, string> { [FirstEffect] = "noite-lobos.mp3" },
			new Dictionary<string, byte[]> { ["noite-lobos.mp3"] = [1, 2, 3] });

		var instruction = new TestInstruction(FirstEffect);
		IInstructionAudioPlayback playback = context.Playback;
		await playback.ReconcileAsync(instruction);

		context.AssetLoader.OpenedFileNames.Should().Equal("noite-lobos.mp3");
		context.PlayerFactory.CreatedPlayers.Should().ContainSingle();
		var player = context.PlayerFactory.CreatedPlayers.Single();
		player.Loop.Should().BeFalse();
		player.IsPlaying.Should().BeFalse();
		playback.IsSupported.Should().BeTrue();
		playback.CurrentInstructionId.Should().Be(instruction.InstructionId);
		playback.AvailableEffects.Should().Equal(FirstEffect);
		await playback.PlayEffectAsync(instruction.InstructionId, FirstEffect);
		await playback.PlayEffectAsync(instruction.InstructionId, FirstEffect);
		player.IsPlaying.Should().BeTrue();
		player.PlayCount.Should().Be(2);
	}

	[Fact]
	public async Task SetVolumesAsync_UpdatesEachChannelIndependentlyAndPreservesItOnReplay()
	{
		var context = PlaybackContext.Create(
			new Dictionary<SoundEffectsEnum, string> { [FirstEffect] = "howl.mp3" },
			new Dictionary<string, byte[]> { ["night.wav"] = [1], ["howl.mp3"] = [2] });
		IInstructionAudioPlayback playback = context.Playback;
		var cue = new TestInstruction(FirstEffect) { BackgroundMusic = BackgroundMusicCue.Night };
		await playback.SetVolumesAsync(0.2, 0.6);
		await playback.ReconcileAsync(cue);
		await playback.PlayEffectAsync(cue.InstructionId, FirstEffect);
		var music = context.PlayerFactory.CreatedPlayers.Single(player => player.Loop);
		var effect = context.PlayerFactory.CreatedPlayers.Single(player => !player.Loop);
		music.Volume.Should().Be(0.2);
		effect.Volume.Should().Be(0.6);

		await playback.SetVolumesAsync(0.3, 0.9);
		await playback.ReconcileAsync(cue);
		music.Volume.Should().Be(0.3);
		effect.Volume.Should().Be(0.9);
		music.IsPlaying.Should().BeTrue();
		effect.IsPlaying.Should().BeTrue();
		music.PlayCount.Should().Be(1);
		effect.PlayCount.Should().Be(1);
	}

	[Fact]
	public async Task PlayEffectAsync_RejectsStalePressesAfterAdvanceAndRemovesBrokenEffectOnly()
	{
		var context = PlaybackContext.Create(
			new Dictionary<SoundEffectsEnum, string>
			{
				[FirstEffect] = "one.mp3",
				[SecondEffect] = "two.mp3"
			},
			new Dictionary<string, byte[]> { ["one.mp3"] = [1], ["two.mp3"] = [2] });
		var first = new TestInstruction(FirstEffect);
		await context.Playback.ReconcileAsync(first);
		await context.Playback.PlayEffectAsync(first.InstructionId, FirstEffect);
		var firstPlayer = context.PlayerFactory.CreatedPlayers.Single();

		var next = new TestInstruction(FirstEffect, SecondEffect, SecondEffect);
		await context.Playback.ReconcileAsync(next);
		firstPlayer.IsDisposed.Should().BeTrue();
		firstPlayer.IsPlaying.Should().BeFalse();
		await context.Playback.PlayEffectAsync(first.InstructionId, FirstEffect);
		context.PlayerFactory.CreatedPlayers.Should().HaveCount(3).And.OnlyContain(player => !player.IsPlaying);

		var brokenPlayer = context.PlayerFactory.CreatedPlayers[1];
		brokenPlayer.Failure = nameof(IAudioPlaybackHandle.Play);
		await context.Playback.PlayEffectAsync(next.InstructionId, FirstEffect);
		brokenPlayer.IsDisposed.Should().BeTrue();
		context.Playback.AvailableEffects.Should().Equal(SecondEffect);
		await context.Playback.PlayEffectAsync(next.InstructionId, SecondEffect);
		context.PlayerFactory.CreatedPlayers[2].IsPlaying.Should().BeTrue();
		await context.Playback.ReconcileAsync(null);
		context.Playback.AvailableEffects.Should().BeEmpty();
		context.PlayerFactory.CreatedPlayers.Should().OnlyContain(player => player.IsDisposed);
	}

	[Fact]
	public async Task ReconcileAsync_RepeatedNightAndNullContinueLoop_ResumeOnlyIfPaused_UntilSilence()
	{
		var context = PlaybackContext.Create(
			new Dictionary<SoundEffectsEnum, string>(),
			new Dictionary<string, byte[]> { ["night.wav"] = [1] });

		var night = new TestInstruction { BackgroundMusic = BackgroundMusicCue.Night };
		await context.Playback.ReconcileAsync(night);
		var player = context.PlayerFactory.CreatedPlayers.Single();
		player.Loop.Should().BeTrue();
		await context.Playback.ReconcileAsync(night);
		await context.Playback.ReconcileAsync(new TestInstruction());
		player.IsPlaying.Should().BeTrue();
		player.PlayCount.Should().Be(1);
		player.Pause();

		await context.Playback.ReconcileAsync(new TestInstruction());

		context.PlayerFactory.CreatedPlayers.Should().ContainSingle();
		player.IsPlaying.Should().BeTrue();
		player.PlayCount.Should().Be(2);
		await context.Playback.ReconcileAsync(new TestInstruction { BackgroundMusic = BackgroundMusicCue.Silence });
		await context.Playback.ReconcileAsync(new TestInstruction());
		player.IsDisposed.Should().BeTrue();
		context.PlayerFactory.CreatedPlayers.Should().ContainSingle();
	}

	[Fact]
	public async Task ReconcileAsync_DifferentTrackReplacesPreviousAndExitClearsFutureIntent()
	{
		const BackgroundMusicCue second = (BackgroundMusicCue)100;
		var context = PlaybackContext.Create(
			new Dictionary<SoundEffectsEnum, string>(),
			new Dictionary<string, byte[]> { ["one.wav"] = [1], ["two.wav"] = [2] },
			new Dictionary<BackgroundMusicCue, string>
			{
				[BackgroundMusicCue.Night] = "one.wav",
				[second] = "two.wav"
			});
		await context.Playback.ReconcileAsync(new TestInstruction { BackgroundMusic = BackgroundMusicCue.Night });
		await context.Playback.ReconcileAsync(new TestInstruction { BackgroundMusic = second });
		context.AssetLoader.OpenedFileNames.Should().Equal("one.wav", "two.wav");
		context.PlayerFactory.CreatedPlayers.First().IsDisposed.Should().BeTrue();
		context.PlayerFactory.CreatedPlayers.Last().IsPlaying.Should().BeTrue();
		await context.Playback.ReconcileAsync(null);
		await context.Playback.ReconcileAsync(new TestInstruction());
		context.PlayerFactory.CreatedPlayers.Should().HaveCount(2).And.OnlyContain(player => player.IsDisposed);
	}

	[Fact]
	public async Task SetMutedAsync_PreservesOnlyCurrentMusicIntentThroughNullCuesWithoutReplayingEffects()
	{
		var context = PlaybackContext.Create(
			new Dictionary<SoundEffectsEnum, string> { [FirstEffect] = "howl.mp3" },
			new Dictionary<string, byte[]> { ["night.wav"] = [1], ["howl.mp3"] = [2] });
		var cue = new TestInstruction(FirstEffect);
		await context.Playback.SetMutedAsync(true, new TestInstruction { BackgroundMusic = BackgroundMusicCue.Night });
		await context.Playback.ReconcileAsync(cue);
		context.PlayerFactory.CreatedPlayers.Should().BeEmpty();

		await context.Playback.SetMutedAsync(false, cue);
		var players = context.PlayerFactory.CreatedPlayers;
		players.Should().ContainSingle(player => player.Loop && player.IsPlaying);
		players.Should().ContainSingle(player => !player.Loop && !player.IsPlaying);
		await context.Playback.PlayEffectAsync(cue.InstructionId, FirstEffect);
		await context.Playback.SetMutedAsync(true, cue);
		await context.Playback.PlayEffectAsync(cue.InstructionId, FirstEffect);
		players.Should().OnlyContain(player => player.IsDisposed && !player.IsPlaying);

		await context.Playback.ReconcileAsync(new TestInstruction { BackgroundMusic = BackgroundMusicCue.Silence });
		await context.Playback.SetMutedAsync(false, new TestInstruction());
		players.Should().HaveCount(2);
	}

	[Fact]
	public async Task Dispose_DuringPackageReadDoesNotStartPlaybackOrFaultThePendingTask()
	{
		var context = PlaybackContext.Create(new Dictionary<SoundEffectsEnum, string>(), new Dictionary<string, byte[]>());
		var load = new TaskCompletionSource<Stream?>(TaskCreationOptions.RunContinuationsAsynchronously);
		context.AssetLoader.PendingRead = load.Task;
		var pending = context.Playback.ReconcileAsync(new TestInstruction { BackgroundMusic = BackgroundMusicCue.Night });
		context.Playback.Dispose();
		load.SetResult(new MemoryStream([1]));
		await pending;
		context.PlayerFactory.CreatedPlayers.Should().BeEmpty();
	}

	[Fact]
	public async Task ReconcileAsync_CancellationDuringPackageReadNeverStartsDelayedAudio()
	{
		var context = PlaybackContext.Create(new Dictionary<SoundEffectsEnum, string>(), new Dictionary<string, byte[]>());
		using var cancellation = new CancellationTokenSource();
		var load = new TaskCompletionSource<Stream?>(TaskCreationOptions.RunContinuationsAsynchronously);
		context.AssetLoader.PendingRead = load.Task;
		var pending = context.Playback.ReconcileAsync(
			new TestInstruction { BackgroundMusic = BackgroundMusicCue.Night }, cancellation.Token);
		cancellation.Cancel();
		var stream = new MemoryStream([1]);
		load.SetResult(stream);
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
		await context.Playback.ReconcileAsync(new TestInstruction());
		stream.CanRead.Should().BeFalse();
		context.PlayerFactory.CreatedPlayers.Should().BeEmpty();
	}

	[Fact]
	public async Task ReconcileAsync_WhenMappedFileIsMissing_LogsWarningAndTreatsInstructionAsSilent()
	{
		var context = PlaybackContext.Create(
			new Dictionary<SoundEffectsEnum, string> { [FirstEffect] = "noite-lobos.mp3" },
			new Dictionary<string, byte[]>());

		await context.Playback.ReconcileAsync(new TestInstruction(FirstEffect));

		context.PlayerFactory.CreatedPlayers.Should().BeEmpty();
		context.Logger.Entries.Should().Contain(entry =>
				entry.Level == LogLevel.Warning &&
				entry.Message.Contains("noite-lobos.mp3", StringComparison.Ordinal));
	}

	[Fact]
	public async Task ReconcileAsync_WhenEffectIsUnmapped_TreatsInstructionAsSilentWithoutLoading()
	{
		var context = PlaybackContext.Create(
			new Dictionary<SoundEffectsEnum, string>(),
			new Dictionary<string, byte[]>());

		await context.Playback.ReconcileAsync(new TestInstruction(FirstEffect));

		context.AssetLoader.OpenedFileNames.Should().BeEmpty();
		context.PlayerFactory.CreatedPlayers.Should().BeEmpty();
		context.Logger.Entries.Should().BeEmpty();
	}

	[Fact]
	public async Task ReconcileAsync_WhenAssetLoaderThrows_LogsWarningAndTreatsInstructionAsSilent()
	{
		var context = PlaybackContext.Create(
			new Dictionary<SoundEffectsEnum, string> { [FirstEffect] = "noite-lobos.mp3" },
			new Dictionary<string, byte[]> { ["noite-lobos.mp3"] = [1] });
		context.AssetLoader.OpenException = new IOException("Asset unavailable.");

		await context.Playback.ReconcileAsync(new TestInstruction(FirstEffect));

		context.AssetLoader.OpenedFileNames.Should().Equal("noite-lobos.mp3");
		context.PlayerFactory.CreatedPlayers.Should().BeEmpty();
		context.Logger.Entries.Should().Contain(entry =>
			entry.Level == LogLevel.Warning &&
			entry.Message.Contains("noite-lobos.mp3", StringComparison.Ordinal));
	}

	[Fact]
	public async Task ReconcileAsync_WhenPlayerFactoryThrows_LogsWarningAndTreatsInstructionAsSilent()
	{
		var context = PlaybackContext.Create(
			new Dictionary<SoundEffectsEnum, string> { [FirstEffect] = "noite-lobos.mp3" },
			new Dictionary<string, byte[]> { ["noite-lobos.mp3"] = [1] });
		context.PlayerFactory.CreateException =
			new InvalidOperationException("Player creation failed.");

		await context.Playback.ReconcileAsync(new TestInstruction(FirstEffect));

		context.AssetLoader.OpenedFileNames.Should().Equal("noite-lobos.mp3");
		context.PlayerFactory.CreatedPlayers.Should().BeEmpty();
		context.Logger.Entries.Should().Contain(entry =>
			entry.Level == LogLevel.Warning &&
			entry.Message.Contains("noite-lobos.mp3", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData(nameof(IAudioPlaybackHandle.Play))]
	[InlineData(nameof(IAudioPlaybackHandle.IsPlaying))]
	[InlineData(nameof(IAudioPlaybackHandle.Stop))]
	[InlineData(nameof(IAudioPlaybackHandle.Dispose))]
	[InlineData(nameof(IAudioPlaybackHandle.Volume))]
	public async Task ReconcileAsync_FaultyMusicNeverBlocksAnAvailableEffect(string failure)
	{
		var context = PlaybackContext.Create(
			new Dictionary<SoundEffectsEnum, string> { [FirstEffect] = "howl.mp3" },
			new Dictionary<string, byte[]> { ["night.wav"] = [1], ["howl.mp3"] = [2] });
		await context.Playback.ReconcileAsync(new TestInstruction { BackgroundMusic = BackgroundMusicCue.Night });
		var music = context.PlayerFactory.CreatedPlayers.Single();
		music.Pause();
		music.Failure = failure;
		await context.Playback.SetVolumesAsync(0.1, 0.3);
		var cue = new TestInstruction(FirstEffect);
		await context.Playback.ReconcileAsync(cue);
		await context.Playback.PlayEffectAsync(cue.InstructionId, FirstEffect);
		var effect = context.PlayerFactory.CreatedPlayers.Single(player => !player.Loop);
		effect.IsPlaying.Should().BeTrue();
		effect.Volume.Should().Be(0.3);

		await context.Playback.ReconcileAsync(null);
		effect.IsDisposed.Should().BeTrue();
		context.Logger.Entries.Should().Contain(entry => entry.Level == LogLevel.Warning);
	}

	private sealed record TestInstruction : ModeratorInstruction
	{
		public TestInstruction(params SoundEffectsEnum[] soundEffects)
			: base(privateInstruction: GameStrings.ConfirmNightStarted, soundEffects: soundEffects.ToList())
		{
		}
	}

	private sealed class PlaybackContext
	{
		private PlaybackContext(
			InstructionAudioPlayback playback,
			FakeAudioAssetLoader assetLoader,
			FakeAudioPlayerFactory playerFactory,
			TestLogger<InstructionAudioPlayback> logger)
		{
			Playback = playback;
			AssetLoader = assetLoader;
			PlayerFactory = playerFactory;
			Logger = logger;
		}

		public InstructionAudioPlayback Playback { get; }
		public FakeAudioAssetLoader AssetLoader { get; }
		public FakeAudioPlayerFactory PlayerFactory { get; }
		public TestLogger<InstructionAudioPlayback> Logger { get; }

		public static PlaybackContext Create(
			IReadOnlyDictionary<SoundEffectsEnum, string> mappings,
			IReadOnlyDictionary<string, byte[]> assets,
			IReadOnlyDictionary<BackgroundMusicCue, string>? tracks = null)
		{
			var assetLoader = new FakeAudioAssetLoader(assets);
			var playerFactory = new FakeAudioPlayerFactory();
			var logger = new TestLogger<InstructionAudioPlayback>();
			var playback = new InstructionAudioPlayback(
				new AudioMap(mappings, tracks),
				assetLoader,
				playerFactory,
				logger);

			return new PlaybackContext(playback, assetLoader, playerFactory, logger);
		}
	}

	private sealed class FakeAudioAssetLoader : IAudioAssetLoader
	{
		private readonly IReadOnlyDictionary<string, byte[]> _assets;

		public FakeAudioAssetLoader(IReadOnlyDictionary<string, byte[]> assets)
		{
			_assets = assets;
		}

		public List<string> OpenedFileNames { get; } = [];
		public Exception? OpenException { get; set; }
		public Task<Stream?>? PendingRead { get; set; }

		public Task<Stream?> OpenAsync(string fileName, CancellationToken cancellationToken = default)
		{
			OpenedFileNames.Add(fileName);
			if (OpenException is not null)
			{
				return Task.FromException<Stream?>(OpenException);
			}

			return PendingRead ?? Task.FromResult(_assets.TryGetValue(fileName, out var bytes)
				? new MemoryStream(bytes) as Stream
				: null);
		}
	}

	private sealed class FakeAudioPlayerFactory : IAudioPlayerFactory
	{
		public List<FakeAudioPlayer> CreatedPlayers { get; } = [];
		public Exception? CreateException { get; set; }

		public IAudioPlaybackHandle Create(Stream audioStream)
		{
			if (CreateException is not null)
			{
				throw CreateException;
			}

			var player = new FakeAudioPlayer();
			CreatedPlayers.Add(player);
			return player;
		}
	}

	private sealed class FakeAudioPlayer : IAudioPlaybackHandle
	{
		public bool IsPlaying
		{
			get { CheckFailure(nameof(IsPlaying)); return field; }
			private set;
		}
		public bool Loop { get; set; }
		public double Volume
		{
			get;
			set { CheckFailure(nameof(Volume)); field = value; }
		}
		public int PlayCount { get; private set; }
		public int StopCount { get; private set; }
		public bool IsDisposed { get; private set; }
		public string? Failure { get; set; }

		private void CheckFailure(string operation)
		{
			if (operation == Failure)
			{
				throw new InvalidOperationException(operation);
			}
		}

		public void Play()
		{
			PlayCount++;
			CheckFailure(nameof(Play));

			IsPlaying = true;
		}

		public void Pause()
		{
			IsPlaying = false;
		}

		public void Stop()
		{
			CheckFailure(nameof(Stop));
			StopCount++;
			IsPlaying = false;
		}

		public void Dispose()
		{
			CheckFailure(nameof(Dispose));
			IsDisposed = true;
		}
	}

	private sealed class TestLogger<T> : ILogger<T>
	{
		public List<LogEntry> Entries { get; } = [];

		public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
		public bool IsEnabled(LogLevel logLevel) => true;

		public void Log<TState>(
			LogLevel logLevel,
			EventId eventId,
			TState state,
			Exception? exception,
			Func<TState, Exception?, string> formatter)
		{
			Entries.Add(new LogEntry(logLevel, formatter(state, exception)));
		}

		private sealed class NullScope : IDisposable
		{
			public static NullScope Instance { get; } = new();

			public void Dispose()
			{
			}
		}
	}

	private sealed record LogEntry(LogLevel Level, string Message);
}
