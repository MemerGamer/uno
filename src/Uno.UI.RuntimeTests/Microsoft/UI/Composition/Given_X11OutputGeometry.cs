#nullable enable

#if __SKIA__
using Rectangle = System.Drawing.Rectangle;
using Uno.UI.Composition.Drawing;

namespace Uno.UI.RuntimeTests.Tests.Windows_UI_Composition;

[TestClass]
public sealed class Given_X11OutputGeometry
{
	// Raw X Render SubPixel as XRRGetOutputInfo reports it: Unknown, HorizontalRGB, HorizontalBGR, VerticalRGB,
	// VerticalBGR, None.
	[TestMethod]
	[DataRow(0, DisplaySubpixelOrder.Unknown)]
	[DataRow(1, DisplaySubpixelOrder.HorizontalRgb)]
	[DataRow(2, DisplaySubpixelOrder.HorizontalBgr)]
	[DataRow(3, DisplaySubpixelOrder.VerticalRgb)]
	[DataRow(4, DisplaySubpixelOrder.VerticalBgr)]
	[DataRow(5, DisplaySubpixelOrder.Unknown)]
	[DataRow(6, DisplaySubpixelOrder.Unknown)]
	public void When_Decoding_RandR_SubPixel(int raw, object expected)
		=> Assert.AreEqual((DisplaySubpixelOrder)expected, X11OutputGeometry.FromSubPixel(raw));

	// window x, other output's raw SubPixel, expected
	[TestMethod]
	[DataRow(10, 1, DisplaySubpixelOrder.HorizontalRgb)] // cloned outputs agree
	[DataRow(10, 2, DisplaySubpixelOrder.Unknown)] // cloned outputs disagree
	[DataRow(10, 0, DisplaySubpixelOrder.Unknown)] // cloned output with an unknown layout
	[DataRow(10, 5, DisplaySubpixelOrder.Unknown)] // cloned output without subpixels
	[DataRow(1900, 1, DisplaySubpixelOrder.Unknown)] // the window spans past the only covering output
	public void When_Resolving_RandR_Outputs(int windowX, int otherSubPixel, object expected)
	{
		var monitor = new Rectangle(0, 0, 1920, 1080);
		X11OutputGeometry.Output[] outputs = [new(monitor, X11OutputGeometry.SubPixelHorizontalRgb), new(monitor, otherSubPixel)];
		Assert.AreEqual((DisplaySubpixelOrder)expected, X11OutputGeometry.Resolve(new Rectangle(windowX, 10, 200, 100), outputs));
	}

	[TestMethod]
	public void When_RandR_Output_Beside_The_Window_Disagrees()
	{
		X11OutputGeometry.Output[] outputs =
		[
			new(new Rectangle(0, 0, 1920, 1080), X11OutputGeometry.SubPixelHorizontalRgb),
			new(new Rectangle(1920, 0, 1920, 1080), X11OutputGeometry.SubPixelHorizontalBgr),
		];
		Assert.AreEqual(DisplaySubpixelOrder.HorizontalRgb, X11OutputGeometry.Resolve(new Rectangle(10, 10, 200, 100), outputs));
		Assert.AreEqual(DisplaySubpixelOrder.Unknown, X11OutputGeometry.Resolve(new Rectangle(1800, 10, 200, 100), outputs));
	}
}
#endif
