using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Werewolves.Core.StateModels.Enums;
using Werewolves.Core.StateModels.Models;

namespace Werewolves.Client.Services;

public interface IInstructionAudioPlayback
{
	bool IsMuted { get; }
	bool IsSupported => false;
	Guid? CurrentInstructionId => null;
	IReadOnlyList<SoundEffectsEnum> AvailableEffects => [];
	double MusicVolume => 0;
	double EffectsVolume => 0;
	Task PlayEffectAsync(Guid instructionId, SoundEffectsEnum effect, CancellationToken cancellationToken = default) =>
		Task.CompletedTask;
	Task SetVolumesAsync(double musicVolume, double effectsVolume, CancellationToken cancellationToken = default) =>
		Task.CompletedTask;
	Task ReconcileAsync(ModeratorInstruction? instruction, CancellationToken cancellationToken = default);
	Task SetMutedAsync(bool isMuted, ModeratorInstruction? instruction, CancellationToken cancellationToken = default);
}

public interface IAudioAssetLoader
{
	Task<Stream?> OpenAsync(string fileName, CancellationToken cancellationToken = default);
}

public interface IAudioPlayerFactory
{
	IAudioPlaybackHandle Create(Stream audioStream);
}

public interface IAudioPlaybackHandle : IDisposable
{
	bool IsPlaying { get; }
	bool Loop { get; set; }
	double Volume { get => 1; set { } }
	void Play();
	void Stop();
}

public sealed class DisabledInstructionAudioPlayback : IInstructionAudioPlayback
{
	public static DisabledInstructionAudioPlayback Instance { get; } = new();

	private DisabledInstructionAudioPlayback()
	{
	}

	public bool IsMuted => false;

	public Task ReconcileAsync(ModeratorInstruction? instruction, CancellationToken cancellationToken = default) =>
		Task.CompletedTask;

	public Task SetMutedAsync(bool isMuted, ModeratorInstruction? instruction, CancellationToken cancellationToken = default) =>
		Task.CompletedTask;
}

public sealed class InstructionAudioPlayback : IInstructionAudioPlayback, IDisposable
{
	private readonly IAudioMap _audioMap;
	private readonly IAudioAssetLoader _assetLoader;
	private readonly IAudioPlayerFactory _playerFactory;
	private readonly ILogger<InstructionAudioPlayback> _logger;
	private readonly SemaphoreSlim _gate = new(1, 1);
	private volatile bool _disposed;

	private readonly Dictionary<SoundEffectsEnum, IAudioPlaybackHandle> _effects = [];
	private IAudioPlaybackHandle? _music;
	private string? _track;

	public InstructionAudioPlayback(
		IAudioMap audioMap,
		IAudioAssetLoader assetLoader,
		IAudioPlayerFactory playerFactory,
		ILogger<InstructionAudioPlayback>? logger = null)
	{
		_audioMap = audioMap;
		_assetLoader = assetLoader;
		_playerFactory = playerFactory;
		_logger = logger ?? NullLogger<InstructionAudioPlayback>.Instance;
	}

	public bool IsMuted { get; private set; }
	public bool IsSupported => true;
	public Guid? CurrentInstructionId { get; private set; }
	public IReadOnlyList<SoundEffectsEnum> AvailableEffects { get; private set; } = [];
	public double MusicVolume { get; private set; } = 0.4;
	public double EffectsVolume { get; private set; } = 0.8;

	public async Task SetVolumesAsync(double musicVolume, double effectsVolume, CancellationToken cancellationToken = default)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			MusicVolume = double.IsFinite(musicVolume) ? Math.Clamp(musicVolume, 0, 1) : MusicVolume;
			EffectsVolume = double.IsFinite(effectsVolume) ? Math.Clamp(effectsVolume, 0, 1) : EffectsVolume;
			if (_music is not null)
			{
				TryAudio(() => _music.Volume = MusicVolume);
			}
			foreach (var player in _effects.Values)
			{
				TryAudio(() => player.Volume = EffectsVolume);
			}
		}
		finally
		{
			_gate.Release();
		}
	}

	public async Task PlayEffectAsync(Guid instructionId, SoundEffectsEnum effect, CancellationToken cancellationToken = default)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			if (_disposed || IsMuted || instructionId != CurrentInstructionId ||
				!_effects.TryGetValue(effect, out var player))
			{
				return;
			}

			if (!TryAudio(player.Play))
			{
				Stop(player);
				_effects.Remove(effect);
				AvailableEffects = _effects.Keys.ToArray();
			}
		}
		finally
		{
			_gate.Release();
		}
	}

	public async Task ReconcileAsync(ModeratorInstruction? instruction, CancellationToken cancellationToken = default)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			await ReconcileCoreAsync(instruction, cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			_gate.Release();
		}
	}

	public async Task SetMutedAsync(
		bool isMuted,
		ModeratorInstruction? instruction,
		CancellationToken cancellationToken = default)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			IsMuted = isMuted;
			await ReconcileCoreAsync(instruction, cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			_gate.Release();
		}
	}

	public void Dispose()
	{
		// Serialize cleanup behind any pending package read without blocking the UI.
		_disposed = true;
		_ = ReconcileAsync(null);
	}

	private async Task ReconcileCoreAsync(
		ModeratorInstruction? instruction,
		CancellationToken cancellationToken)
	{
		if (_disposed || instruction is null)
		{
			_track = null;
			ResetPlayers();
			return;
		}

		if (instruction.BackgroundMusic is { } cue)
		{
			var next = _audioMap.Resolve(cue);
			if (_track != next)
			{
				Stop(_music);
				_music = null;
				_track = next;
			}
		}

		if (IsMuted)
		{
			ResetPlayers();
			return;
		}

		if (_track is not null)
		{
			_music ??= await OpenPlayerAsync(_track, true, cancellationToken).ConfigureAwait(false);
			if (_music is null || !TryAudio(ResumeMusic))
			{
				Stop(_music);
				_music = null;
				_track = null;
			}
		}

		if (_disposed || CurrentInstructionId == instruction.InstructionId)
		{
			return;
		}

		ResetEffects();
		foreach (var effect in instruction.SoundEffects.Distinct())
		{
			if (_audioMap.Resolve(effect) is { } fileName &&
				await OpenPlayerAsync(fileName, false, cancellationToken).ConfigureAwait(false) is { } player)
			{
				_effects.Add(effect, player);
			}
		}

		AvailableEffects = _effects.Keys.ToArray();
		CurrentInstructionId = instruction.InstructionId;
	}

	private void ResumeMusic()
	{
		if (!_disposed && _music is { IsPlaying: false })
		{
			_music.Play();
		}
	}

	private async Task<IAudioPlaybackHandle?> OpenPlayerAsync(
		string fileName, bool loop, CancellationToken cancellationToken)
	{
		IAudioPlaybackHandle? player = null;
		try
		{
			using var stream = await _assetLoader.OpenAsync(fileName, cancellationToken).ConfigureAwait(false);
			cancellationToken.ThrowIfCancellationRequested();
			if (_disposed)
			{
				return null;
			}
			if (stream is null)
			{
				_logger.LogWarning("Audio file {AudioFileName} was not found.", fileName);
				return null;
			}

			player = _playerFactory.Create(stream);
			player.Loop = loop;
			player.Volume = loop ? MusicVolume : EffectsVolume;
			return player;
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			Stop(player);
			if (loop)
			{
				_track = null;
			}
			ResetEffects();
			throw;
		}
		catch (Exception exception)
		{
			Stop(player);
			_logger.LogWarning(exception, "Could not load {AudioFileName}.", fileName);
			return null;
		}
	}

	private void ResetPlayers()
	{
		Stop(_music);
		_music = null;
		ResetEffects();
	}

	private void ResetEffects()
	{
		CurrentInstructionId = null;
		AvailableEffects = [];
		foreach (var player in _effects.Values)
		{
			Stop(player);
		}
		_effects.Clear();
	}

	private void Stop(IAudioPlaybackHandle? player)
	{
		if (player is null)
		{
			return;
		}

		TryAudio(player.Stop);
		TryAudio(player.Dispose);
	}

	private bool TryAudio(Action operation)
	{
		try
		{
			operation();
			return true;
		}
		catch (Exception exception)
		{
			_logger.LogWarning(exception, "Audio player operation failed.");
			return false;
		}
	}
}
