#nullable enable

#if __SKIA__
using Uno.UI.Composition.Drawing;

namespace Uno.UI.RuntimeTests.Tests.Windows_UI_Composition;

[TestClass]
public sealed class Given_LinuxTextGeometry
{
	// Raw fontconfig FC_RGBA: unknown, rgb, bgr, vrgb, vbgr, none.
	[TestMethod]
	[DataRow(0, DisplaySubpixelOrder.Unknown, false)]
	[DataRow(1, DisplaySubpixelOrder.HorizontalRgb, false)]
	[DataRow(2, DisplaySubpixelOrder.HorizontalBgr, false)]
	[DataRow(3, DisplaySubpixelOrder.VerticalRgb, false)]
	[DataRow(4, DisplaySubpixelOrder.VerticalBgr, false)]
	[DataRow(5, DisplaySubpixelOrder.Unknown, true)]
	public void When_Decoding_FontConfig_Rgba(int raw, object expected, bool explicitNone)
	{
		var settings = LinuxFontRenderingSettings.FromPattern(true, true, 1, raw, false);
		Assert.AreEqual((DisplaySubpixelOrder)expected, settings.PixelGeometry);
		Assert.AreEqual(explicitNone, settings.ExplicitNone);
	}

	// display order, fontconfig/env rgba ("" = unset), antialias, expected
	[TestMethod]
	[DataRow(DisplaySubpixelOrder.HorizontalRgb, "", true, DisplaySubpixelOrder.HorizontalRgb)]
	[DataRow(DisplaySubpixelOrder.HorizontalRgb, "rgb", true, DisplaySubpixelOrder.HorizontalRgb)]
	[DataRow(DisplaySubpixelOrder.HorizontalRgb, "bgr", true, DisplaySubpixelOrder.Unknown)] // preference conflicts
	[DataRow(DisplaySubpixelOrder.HorizontalRgb, "none", true, DisplaySubpixelOrder.Unknown)] // user opted out
	[DataRow(DisplaySubpixelOrder.HorizontalRgb, "", false, DisplaySubpixelOrder.Unknown)] // antialiasing off
	[DataRow(DisplaySubpixelOrder.Unknown, "rgb", true, DisplaySubpixelOrder.Unknown)] // a preference can't enable LCD
	public void When_Applying_Preferences_To_Display_Geometry(object display, string rgba, bool antialias, object expected)
	{
		var settings = LinuxFontRenderingSettings.FromPattern(antialias, true, 1, null, false).WithOverrides(null, rgba);
		Assert.AreEqual((DisplaySubpixelOrder)expected, LinuxTextGeometry.Apply((DisplaySubpixelOrder)display, settings));
	}
}
#endif
