using System;
using System.Collections.Generic;
using Uno.UI.Composition.Drawing;

namespace Uno.UI.Runtime.Wayland.Rendering;

internal static class WaylandTextGeometry
{
	internal static DisplaySubpixelOrder Resolve(IReadOnlyCollection<WaylandOutputInfo> outputs, double scale, LinuxTextGeometry? configured = null)
	{
		if (!double.IsFinite(scale) || scale < 1 || scale != Math.Truncate(scale))
		{
			return DisplaySubpixelOrder.Unknown;
		}

		var order = DisplaySubpixelOrder.Unknown;
		foreach (var output in outputs)
		{
			if (output.Transform != 0 || output.Scale != scale)
			{
				return DisplaySubpixelOrder.Unknown;
			}

			var candidate = output.Subpixel switch
			{
				2 => DisplaySubpixelOrder.HorizontalRgb,
				3 => DisplaySubpixelOrder.HorizontalBgr,
				4 => DisplaySubpixelOrder.VerticalRgb,
				5 => DisplaySubpixelOrder.VerticalBgr,
				_ => DisplaySubpixelOrder.Unknown,
			};
			if (configured is { Source: LinuxTextGeometrySource.Environment, PixelGeometry: not DisplaySubpixelOrder.Unknown })
			{
				candidate = configured.PixelGeometry;
			}
			else if (output.Subpixel == 0 && configured is { } fallback)
			{
				candidate = fallback.PixelGeometry;
			}
			if (candidate == DisplaySubpixelOrder.Unknown || (order != DisplaySubpixelOrder.Unknown && candidate != order))
			{
				return DisplaySubpixelOrder.Unknown;
			}

			order = candidate;
		}
		return order;
	}
}
