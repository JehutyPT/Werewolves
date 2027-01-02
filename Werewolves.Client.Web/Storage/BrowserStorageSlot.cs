using Microsoft.JSInterop;

namespace Werewolves.Client.Web.Storage;

// The host holds the origin's exclusive play lock. Also reject a stale snapshot
// if the origin was cleared or another window wrote while this one was suspended.
internal sealed class BrowserStorageSlot(IJSInProcessRuntime js, string key)
{
	public string? Read()
	{
		try
		{
			return js.Invoke<string?>("localStorage.getItem", key);
		}
		catch (JSException exception)
		{
			throw new IOException("Browser storage is unavailable.", exception);
		}
	}

	public void Replace(string? expected, string? value)
	{
		if (Read() != expected)
		{
			throw new IOException("The stored value has changed since it was read.");
		}

		try
		{
			if (value is null)
			{
				js.InvokeVoid("localStorage.removeItem", key);
			}
			else
			{
				// A single setItem keeps the previous value intact on quota failure.
				js.InvokeVoid("localStorage.setItem", key, value);
			}
		}
		catch (JSException exception)
		{
			throw new IOException("Browser storage could not be updated.", exception);
		}
	}
}
