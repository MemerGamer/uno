#nullable enable

using System;
using System.Drawing;

namespace Uno.UI.Composition.Drawing;

// Decides the subpixel order of an X11 window from the RandR outputs that intersect it.
internal static class X11OutputGeometry
{
	// XRROutputInfo.subpixel_order carries X Render's SubPixel values (render.h), not wl_output.subpixel's numbering.
	internal const int SubPixelUnknown = 0;
	internal const int SubPixelHorizontalRgb = 1;
	internal const int SubPixelHorizontalBgr = 2;
	internal const int SubPixelVerticalRgb = 3;
	internal const int SubPixelVerticalBgr = 4;
	internal const int SubPixelNone = 5;

	/// <param name="Bounds">The CRTC's rectangle in root window coordinates.</param>
	/// <param name="SubPixel">Raw XRROutputInfo.subpixel_order.</param>
	internal readonly record struct Output(Rectangle Bounds, int SubPixel);

	internal static DisplaySubpixelOrder FromSubPixel(int subPixel) => subPixel switch
	{
		SubPixelHorizontalRgb => DisplaySubpixelOrder.HorizontalRgb,
		SubPixelHorizontalBgr => DisplaySubpixelOrder.HorizontalBgr,
		SubPixelVerticalRgb => DisplaySubpixelOrder.VerticalRgb,
		SubPixelVerticalBgr => DisplaySubpixelOrder.VerticalBgr,
		_ => DisplaySubpixelOrder.Unknown, // SubPixelUnknown, SubPixelNone and out-of-range values.
	};

	/// <summary>
	/// The order every output intersecting the window reports, provided one of them covers the whole window. Unknown
	/// when an intersecting output reports an unknown order or none, outputs disagree, or the window spans a gap.
	/// The caller only passes outputs whose CRTC shows the framebuffer without rotation, scaling or panning.
	/// </summary>
	internal static DisplaySubpixelOrder Resolve(Rectangle window, ReadOnlySpan<Output> outputs)
	{
		if (window.Width <= 0 || window.Height <= 0)
		{
			return DisplaySubpixelOrder.Unknown;
		}

		var order = DisplaySubpixelOrder.Unknown;
		var covered = false;
		foreach (var output in outputs)
		{
			if (!window.IntersectsWith(output.Bounds))
			{
				continue;
			}
			var candidate = FromSubPixel(output.SubPixel);
			if (candidate == DisplaySubpixelOrder.Unknown || (order != DisplaySubpixelOrder.Unknown && candidate != order))
			{
				return DisplaySubpixelOrder.Unknown;
			}
			order = candidate;
			covered |= output.Bounds.Contains(window);
		}
		return covered ? order : DisplaySubpixelOrder.Unknown;
	}
}
