#nullable enable

#if __SKIA__
using Uno.UI.Composition.Drawing;

namespace Uno.UI.RuntimeTests.Tests.Windows_UI_Composition;

[TestClass]
public sealed class Given_WaylandOutputGeometry
{
	// Raw wl_output.subpixel: unknown, none, horizontal_rgb, horizontal_bgr, vertical_rgb, vertical_bgr.
	[TestMethod]
	[DataRow(0, DisplaySubpixelOrder.Unknown)]
	[DataRow(1, DisplaySubpixelOrder.Unknown)]
	[DataRow(2, DisplaySubpixelOrder.HorizontalRgb)]
	[DataRow(3, DisplaySubpixelOrder.HorizontalBgr)]
	[DataRow(4, DisplaySubpixelOrder.VerticalRgb)]
	[DataRow(5, DisplaySubpixelOrder.VerticalBgr)]
	[DataRow(6, DisplaySubpixelOrder.Unknown)]
	public void When_Decoding_Wayland_Subpixel(int raw, object expected)
		=> Assert.AreEqual((DisplaySubpixelOrder)expected, WaylandOutputGeometry.FromSubpixel(raw));

	// subpixel, transform, output scale, other output's subpixel, surface scale, expected
	[TestMethod]
	[DataRow(2, 0, 1, 2, 1.0, DisplaySubpixelOrder.HorizontalRgb)]
	[DataRow(3, 0, 2, 3, 2.0, DisplaySubpixelOrder.HorizontalBgr)]
	[DataRow(4, 0, 1, 4, 1.0, DisplaySubpixelOrder.VerticalRgb)]
	[DataRow(5, 0, 1, 5, 1.0, DisplaySubpixelOrder.VerticalBgr)]
	[DataRow(2, 0, 1, 0, 1.0, DisplaySubpixelOrder.Unknown)] // the other output's layout is unknown
	[DataRow(2, 0, 1, 1, 1.0, DisplaySubpixelOrder.Unknown)] // the other output has no subpixels
	[DataRow(2, 0, 1, 3, 1.0, DisplaySubpixelOrder.Unknown)] // the outputs disagree
	[DataRow(2, 1, 1, 2, 1.0, DisplaySubpixelOrder.Unknown)] // rotated output
	[DataRow(2, -1, 1, 2, 1.0, DisplaySubpixelOrder.Unknown)] // no geometry event yet
	[DataRow(2, 0, 1, 2, 1.25, DisplaySubpixelOrder.Unknown)] // fractional scale
	[DataRow(2, 0, 1, 2, 2.0, DisplaySubpixelOrder.Unknown)] // buffer scale differs from the output's
	public void When_Resolving_Wayland_Outputs(int subpixel, int transform, int outputScale, int otherSubpixel, double surfaceScale, object expected)
	{
		WaylandOutputGeometry.Output[] outputs = [new(subpixel, transform, outputScale), new(otherSubpixel, 0, outputScale)];
		Assert.AreEqual((DisplaySubpixelOrder)expected, WaylandOutputGeometry.Resolve(outputs, surfaceScale));
	}

	[TestMethod]
	public void When_Wayland_Surface_Has_Entered_No_Output()
		=> Assert.AreEqual(DisplaySubpixelOrder.Unknown, WaylandOutputGeometry.Resolve([], 1));
}
#endif
