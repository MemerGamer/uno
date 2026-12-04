// Licensed under the MIT License. See LICENSE in the project root for license information.

#nullable enable

using System;
using System.Threading;

namespace Uno.UI.Runtime.X11;

/// <summary>
/// Where the formats of a data package are read from: a selection and, for a drag, the client that must own it, the
/// timestamp of the request and a token that ends the drag's reads. A failed read is reported to <c>failed</c>. When a
/// read starts, <c>read</c> is asked for what gets the data if it succeeds (null: nothing does).
/// </summary>
internal sealed class X11SelectionSource(IntPtr selection, IntPtr owner = default, Func<IntPtr>? time = null, CancellationToken lifetime = default, Action? failed = null, Func<IntPtr, Action<byte[]>?>? read = null)
{
	public IntPtr Selection { get; } = selection;

	/// <summary>Converts the selection to <paramref name="target"/>; null when it can't, which is reported as a failure.</summary>
	public byte[]? Read(IntPtr target, TimeSpan timeout, CancellationToken ct)
	{
		var succeeded = read?.Invoke(target);
		byte[]? bytes;
		if (lifetime.CanBeCanceled)
		{
			using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
			bytes = X11SelectionReader.Instance?.Read(Selection, target, timeout, linked.Token, owner, time?.Invoke() ?? IntPtr.Zero)?.Bytes;
		}
		else
		{
			bytes = X11SelectionReader.Instance?.Read(Selection, target, timeout, ct, owner, time?.Invoke() ?? IntPtr.Zero)?.Bytes;
		}
		if (bytes is null)
		{
			failed?.Invoke();
		}
		else
		{
			succeeded?.Invoke(bytes);
		}
		return bytes;
	}
}
