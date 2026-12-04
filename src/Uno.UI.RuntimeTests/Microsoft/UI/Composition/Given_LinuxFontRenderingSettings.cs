#nullable enable

#if __SKIA__
using Uno.UI.Composition.Drawing;

namespace Uno.UI.RuntimeTests.Tests.Windows_UI_Composition;

[TestClass]
public sealed class Given_LinuxFontRenderingSettings
{
	[TestMethod]
	public void When_Fontconfig_Disables_Antialiasing_And_Hinting()
	{
		var settings = LinuxFontRenderingSettings.FromPattern(false, false, 3, LinuxTextGeometry.FcRgbaRgb, true);
		Assert.IsFalse(settings.Antialias);
		Assert.AreEqual(LinuxFontHinting.None, settings.Hinting);
		Assert.IsTrue(settings.ForceAutoHinting);
		Assert.AreEqual(DisplaySubpixelOrder.Unknown, LinuxTextGeometry.Apply(DisplaySubpixelOrder.HorizontalRgb, settings));
	}

	[TestMethod]
	public void When_Environment_Overrides_Fontconfig()
	{
		var settings = LinuxFontRenderingSettings.FromPattern(true, true, 3, LinuxTextGeometry.FcRgbaRgb, false)
			.WithOverrides("slight", "vbgr");
		Assert.AreEqual(LinuxFontHinting.Slight, settings.Hinting);
		Assert.IsTrue(settings.HintingOverridden);
		Assert.AreEqual(DisplaySubpixelOrder.VerticalBgr, settings.PixelGeometry);
	}

	[TestMethod]
	public void When_Overrides_Are_Invalid_Then_Fontconfig_Is_Kept()
	{
		var fontconfig = LinuxFontRenderingSettings.FromPattern(true, true, 2, LinuxTextGeometry.FcRgbaBgr, false);
		Assert.AreEqual(fontconfig, fontconfig.WithOverrides("extreme", "diagonal"));
		Assert.AreEqual(fontconfig, fontconfig.WithOverrides(null, null));
	}
}
#endif
