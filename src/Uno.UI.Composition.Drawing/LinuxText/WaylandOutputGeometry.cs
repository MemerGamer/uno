#nullable enable

using System;

namespace Uno.UI.Composition.Drawing;

// Decides the subpixel order of a Wayland surface from the wl_output events of the outputs it has entered.
internal static class WaylandOutputGeometry
{
	// wl_output.subpixel (wayland.xml).
	internal const int SubpixelUnknown = 0;
	internal const int SubpixelNone = 1;
	internal const int SubpixelHorizontalRgb = 2;
	internal const int SubpixelHorizontalBgr = 3;
	internal const int SubpixelVerticalRgb = 4;
	internal const int SubpixelVerticalBgr = 5;

	// wl_output.transform (wayland.xml).
	internal const int TransformNormal = 0;

	/// <param name="Subpixel">Raw wl_output.geometry subpixel value.</param>
	/// <param name="Transform">Raw wl_output.geometry transform value.</param>
	/// <param name="Scale">wl_output.scale.</param>
	internal readonly record struct Output(int Subpixel, int Transform, int Scale);

	internal static DisplaySubpixelOrder FromSubpixel(int subpixel) => subpixel switch
	{
		SubpixelHorizontalRgb => DisplaySubpixelOrder.HorizontalRgb,
		SubpixelHorizontalBgr => DisplaySubpixelOrder.HorizontalBgr,
		SubpixelVerticalRgb => DisplaySubpixelOrder.VerticalRgb,
		SubpixelVerticalBgr => DisplaySubpixelOrder.VerticalBgr,
		_ => DisplaySubpixelOrder.Unknown, // SubpixelUnknown, SubpixelNone and out-of-range values.
	};

	/// <summary>
	/// The order all entered outputs agree on, or Unknown when there are none, any of them reports an unknown order,
	/// no subpixels, a transform or a scale other than the surface's integer buffer scale, or they disagree.
	/// </summary>
	internal static DisplaySubpixelOrder Resolve(ReadOnlySpan<Output> outputs, double surfaceScale)
	{
		if (!double.IsFinite(surfaceScale) || surfaceScale < 1 || surfaceScale != Math.Truncate(surfaceScale))
		{
			return DisplaySubpixelOrder.Unknown;
		}

		var order = DisplaySubpixelOrder.Unknown;
		foreach (var output in outputs)
		{
			var candidate = FromSubpixel(output.Subpixel);
			if (candidate == DisplaySubpixelOrder.Unknown
				|| output.Transform != TransformNormal
				|| output.Scale != surfaceScale
				|| (order != DisplaySubpixelOrder.Unknown && candidate != order))
			{
				return DisplaySubpixelOrder.Unknown;
			}
			order = candidate;
		}
		return order;
	}
}
