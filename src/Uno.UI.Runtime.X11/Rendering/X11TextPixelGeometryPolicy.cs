#nullable enable

using System.Collections.Generic;
using System.Drawing;
using Uno.UI.Composition.Drawing;

namespace Uno.UI.Runtime.X11;

internal static class X11TextPixelGeometryPolicy
{
	internal readonly record struct Output(Rectangle Bounds, DisplaySubpixelOrder Geometry);

	internal static DisplaySubpixelOrder FromSubpixelOrder(ushort order) => order switch
	{
		2 => DisplaySubpixelOrder.HorizontalRgb,
		3 => DisplaySubpixelOrder.HorizontalBgr,
		4 => DisplaySubpixelOrder.VerticalRgb,
		5 => DisplaySubpixelOrder.VerticalBgr,
		_ => DisplaySubpixelOrder.Unknown,
	};

	internal static DisplaySubpixelOrder GetGeometry(Rectangle window, IReadOnlyList<Output> outputs, DisplaySubpixelOrder preference)
	{
		if (preference == DisplaySubpixelOrder.Unknown || window.Width <= 0 || window.Height <= 0)
		{
			return DisplaySubpixelOrder.Unknown;
		}
		var covered = false;
		foreach (var output in outputs)
		{
			if (window.IntersectsWith(output.Bounds))
			{
				if (output.Geometry != preference)
				{
					return DisplaySubpixelOrder.Unknown;
				}
				covered |= output.Bounds.Contains(window);
			}
		}
		// Conservatively require one CRTC to cover the window; gaps and spanning layouts stay grayscale.
		return covered ? preference : DisplaySubpixelOrder.Unknown;
	}
}
