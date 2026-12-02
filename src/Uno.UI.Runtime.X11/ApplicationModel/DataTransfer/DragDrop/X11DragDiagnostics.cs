// Licensed under the MIT License. See LICENSE in the project root for license information.

#nullable enable

using Uno.Foundation.Logging;

namespace Uno.UI.Runtime.X11;

// XDND trace for both directions. Callers check IsEnabled before building the message.
internal static class X11DragDiagnostics
{
	internal static bool IsEnabled => typeof(X11DragDiagnostics).Log().IsEnabled(LogLevel.Trace);

	internal static void Trace(string message)
	{
		if (IsEnabled)
		{
			typeof(X11DragDiagnostics).Log().Trace(message);
		}
	}
}
