using Uno.UI.Composition.Drawing;

namespace Uno.UI.RuntimeTests.Tests.Windows_UI_Composition;

[TestClass]
public sealed class Given_LinuxFontRenderingSettings
{
	[TestMethod]
	public void When_Fontconfig_Disables_Antialiasing_And_Hinting()
	{
		var settings = LinuxFontRenderingSettings.FromPattern(false, false, 3, 1, null, true);
		Assert.AreEqual(LinuxFontHinting.None, settings.Hinting);
		Assert.AreEqual(DisplaySubpixelOrder.Unknown, settings.GetPreferredGeometry());
		Assert.IsTrue(settings.ForceAutoHinting);
	}

	[TestMethod]
	public void When_Environment_Overrides_Fontconfig()
	{
		var settings = LinuxFontRenderingSettings.FromPattern(true, true, 3, 1, null, false)
			.WithOverrides("slight", "vbgr", "skia");
		Assert.AreEqual(LinuxFontHinting.Slight, settings.Hinting);
		Assert.AreEqual(DisplaySubpixelOrder.VerticalBgr, settings.GetPreferredGeometry());
		Assert.IsFalse(settings.LinearCoverage);
	}
}
