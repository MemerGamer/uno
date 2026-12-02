#nullable enable

using System.Collections.Generic;
using System.Drawing;
using SkiaSharp;

namespace Uno.WinUI.Runtime.Skia.X11;

internal static class X11TextPixelGeometryPolicy
{
	internal readonly record struct Output(Rectangle Bounds, SKPixelGeometry Geometry);

	// XRROutputInfo.subpixel_order carries X Render's SubPixel values (render.h), not wl_output.subpixel's numbering.
	internal const ushort SubPixelUnknown = 0;
	internal const ushort SubPixelHorizontalRGB = 1;
	internal const ushort SubPixelHorizontalBGR = 2;
	internal const ushort SubPixelVerticalRGB = 3;
	internal const ushort SubPixelVerticalBGR = 4;
	internal const ushort SubPixelNone = 5;

	internal static SKPixelGeometry FromSubpixelOrder(ushort order) => order switch
	{
		SubPixelHorizontalRGB => SKPixelGeometry.RgbHorizontal,
		SubPixelHorizontalBGR => SKPixelGeometry.BgrHorizontal,
		SubPixelVerticalRGB => SKPixelGeometry.RgbVertical,
		SubPixelVerticalBGR => SKPixelGeometry.BgrVertical,
		_ => SKPixelGeometry.Unknown, // SubPixelUnknown, SubPixelNone and out-of-range values stay grayscale.
	};

	internal static SKPixelGeometry GetGeometry(Rectangle window, IReadOnlyList<Output> outputs, SKPixelGeometry preference)
	{
		if (preference == SKPixelGeometry.Unknown || window.Width <= 0 || window.Height <= 0)
		{
			return SKPixelGeometry.Unknown;
		}
		var covered = false;
		foreach (var output in outputs)
		{
			if (window.IntersectsWith(output.Bounds))
			{
				if (output.Geometry != preference)
				{
					return SKPixelGeometry.Unknown;
				}
				covered |= output.Bounds.Contains(window);
			}
		}
		// Conservatively require one CRTC to cover the window; gaps and spanning layouts stay grayscale.
		return covered ? preference : SKPixelGeometry.Unknown;
	}
}
