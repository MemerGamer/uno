// Licensed under the MIT License. See LICENSE in the project root for license information.

#nullable enable

using System;

namespace Uno.UI.Runtime.X11;

// Pure decoding of incoming XDND client messages (https://freedesktop.org/wiki/Specifications/XDND/).
internal static class X11XdndMessages
{
	/// <summary>
	/// XdndPosition data.l[2] packs the pointer's root coordinates as (x &lt;&lt; 16) | y. Both are signed 16-bit
	/// values: a pointer left of or above a monitor at the origin has negative coordinates.
	/// </summary>
	internal static (int X, int Y) DecodeRootPosition(IntPtr packed)
	{
		var value = (long)packed;
		return ((short)((value >> 16) & 0xFFFF), (short)(value & 0xFFFF));
	}

	/// <summary>
	/// XdndPosition, XdndLeave and XdndDrop name their source window in data.l[0]. Only messages from the source of
	/// the active XdndEnter belong to the current drag; others are stale or from a client that lost the drag.
	/// </summary>
	internal static bool IsFromSource(IntPtr messageSource, IntPtr? sessionSource)
		=> sessionSource is { } source && source != IntPtr.Zero && messageSource == source;
}
