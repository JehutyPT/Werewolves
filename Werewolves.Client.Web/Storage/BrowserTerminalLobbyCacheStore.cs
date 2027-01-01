using System.Text;
using Microsoft.JSInterop;
using Werewolves.Client.Services;

namespace Werewolves.Client.Web.Storage;

internal sealed class BrowserTerminalLobbyCacheStore(IJSInProcessRuntime js) : ILocalTerminalLobbyCacheStore
{
	private readonly BrowserStorageSlot _slot = new(js, "werewolves.terminal-cache");
	private string? _snapshot;

	public ValueTask<ReadOnlyMemory<byte>?> ReadAsync(CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		// If reading fails, the coordinator evaluates from a cache miss. Never let
		// that partial document replace records retained from an earlier read.
		_snapshot = null;
		_snapshot = _slot.Read();
		if (_snapshot is null) return ValueTask.FromResult<ReadOnlyMemory<byte>?>(null);
		return ValueTask.FromResult<ReadOnlyMemory<byte>?>(Encoding.UTF8.GetBytes(_snapshot));
	}

	public ValueTask<ILocalTerminalLobbyCacheWrite> StageWriteAsync(
		ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		return ValueTask.FromResult<ILocalTerminalLobbyCacheWrite>(
			new StagedWrite(this, _snapshot, Encoding.UTF8.GetString(bytes.Span), cancellationToken));
	}

	private sealed class StagedWrite(
		BrowserTerminalLobbyCacheStore owner,
		string? previous,
		string payload,
		CancellationToken cancellationToken) : ILocalTerminalLobbyCacheWrite
	{
		private bool _completed;

		public bool TryCommit(Func<Action, bool> commitIfAuthorized)
		{
			ArgumentNullException.ThrowIfNull(commitIfAuthorized);
			ObjectDisposedException.ThrowIf(_completed, this);
			try
			{
				var committed = false;
				var authorized = commitIfAuthorized(() =>
				{
					ObjectDisposedException.ThrowIf(_completed, this);
					cancellationToken.ThrowIfCancellationRequested();
					_completed = true;
					owner._slot.Replace(previous, payload);
					owner._snapshot = payload;
					committed = true;
				});
				if (authorized != committed)
				{
					throw new InvalidOperationException("Commit authorization must reflect the write.");
				}
				return committed;
			}
			finally
			{
				_completed = true;
			}
		}

		public ValueTask DisposeAsync()
		{
			_completed = true;
			return ValueTask.CompletedTask;
		}
	}
}
