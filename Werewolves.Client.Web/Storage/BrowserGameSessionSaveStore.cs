using Microsoft.JSInterop;
using Werewolves.Client.Services;

namespace Werewolves.Client.Web.Storage;

internal sealed class BrowserGameSessionSaveStore(IJSInProcessRuntime js) : IGameSessionSaveStore
{
	private readonly BrowserStorageSlot _slot = new(js, "werewolves.recovery");
	private string? _snapshot;

	public string? Load() => _snapshot = _slot.Read();

	public void Save(string serializedSession)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(serializedSession);
		_slot.Replace(_snapshot, serializedSession);
		_snapshot = serializedSession;
	}

	public void Clear()
	{
		_slot.Replace(_snapshot, null);
		_snapshot = null;
	}
}
