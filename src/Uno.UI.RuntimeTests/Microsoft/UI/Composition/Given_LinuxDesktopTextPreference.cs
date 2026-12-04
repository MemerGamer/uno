#nullable enable

#if __SKIA__
using Uno.UI.Composition.Drawing;

namespace Uno.UI.RuntimeTests.Tests.Windows_UI_Composition;

[TestClass]
public sealed class Given_LinuxDesktopTextPreference
{
	[TestMethod]
	[DataRow("[General]\nXftSubPixel=rgb\n", DisplaySubpixelOrder.HorizontalRgb, false)]
	[DataRow("[General]\nXftAntialias=true\nXftSubPixel = vbgr\n", DisplaySubpixelOrder.VerticalBgr, false)]
	[DataRow("[General]\nXftSubPixel=none\n", DisplaySubpixelOrder.Unknown, true)]
	[DataRow("[KDE]\nXftSubPixel=rgb\n[General]\nfont=Noto Sans\n", DisplaySubpixelOrder.Unknown, false)] // another group
	[DataRow("# [General]\n[General]\n;XftSubPixel=rgb\n", DisplaySubpixelOrder.Unknown, false)] // comments
	[DataRow("[General]\nXftSubPixel=diagonal\n", DisplaySubpixelOrder.Unknown, false)]
	[DataRow("[General]\nXftSubPixel[$i]=bgr\n", DisplaySubpixelOrder.HorizontalBgr, false)] // KConfig flags on the key
	[DataRow("[General][$i]\nXftSubPixel=none\n", DisplaySubpixelOrder.Unknown, true)] // and on the group
	public void When_Reading_KdeGlobals(string contents, object order, bool explicitNone)
	{
		var preference = LinuxDesktopTextPreference.FromKdeGlobals(contents);
		Assert.AreEqual((DisplaySubpixelOrder)order, preference.Order);
		Assert.AreEqual(explicitNone, preference.ExplicitNone);
	}

	// system file, user file, expected
	[TestMethod]
	[DataRow("[General]\nXftSubPixel=rgb\n", "[General]\nXftSubPixel=bgr\n", DisplaySubpixelOrder.HorizontalBgr, false)] // the user's file wins
	[DataRow("[General]\nXftSubPixel=rgb\n", "[General]\nfont=Noto Sans\n", DisplaySubpixelOrder.HorizontalRgb, false)] // unless it doesn't set it
	[DataRow("[General]\nXftSubPixel[$i]=none\n", "[General]\nXftSubPixel=rgb\n", DisplaySubpixelOrder.Unknown, true)] // a locked entry wins
	[DataRow("[General][$i]\nXftSubPixel=none\n", "[General]\nXftSubPixel=rgb\n", DisplaySubpixelOrder.Unknown, true)] // so does a locked group
	[DataRow("[$i]\n[General]\nXftSubPixel=none\n", "[General]\nXftSubPixel=rgb\n", DisplaySubpixelOrder.Unknown, true)] // and a locked file
	[DataRow("[$i]\n[KDE]\nfont=Noto Sans\n", "[General]\nXftSubPixel=rgb\n", DisplaySubpixelOrder.Unknown, false)] // even without the entry
	public void When_Reading_A_KdeGlobals_Cascade(string system, string user, object order, bool explicitNone)
	{
		var preference = LinuxDesktopTextPreference.FromKdeGlobals([system, user]);
		Assert.AreEqual((DisplaySubpixelOrder)order, preference.Order);
		Assert.AreEqual(explicitNone, preference.ExplicitNone);
	}

	[TestMethod]
	public void When_Plasma_Defaults_Sit_Between_The_System_And_The_User()
	{
		// /etc/xdg, then ~/.config/kdedefaults, then ~/.config: each overrides the one before.
		const string systemFile = "[General]\nXftSubPixel=rgb\n";
		const string defaultsFile = "[General]\nXftSubPixel=bgr\n";
		Assert.AreEqual(DisplaySubpixelOrder.HorizontalBgr, LinuxDesktopTextPreference.FromKdeGlobals([systemFile, defaultsFile]).Order);
		Assert.AreEqual(DisplaySubpixelOrder.VerticalRgb, LinuxDesktopTextPreference.FromKdeGlobals([systemFile, defaultsFile, "[General]\nXftSubPixel=vrgb\n"]).Order);
	}

	[TestMethod]
	[DataRow("rgba", "bgr", DisplaySubpixelOrder.HorizontalBgr, false)]
	[DataRow("rgba", "vrgb", DisplaySubpixelOrder.VerticalRgb, false)]
	[DataRow("grayscale", "rgb", DisplaySubpixelOrder.Unknown, true)]
	[DataRow("none", null, DisplaySubpixelOrder.Unknown, true)]
	[DataRow(null, null, DisplaySubpixelOrder.Unknown, false)]
	public void When_Reading_Gnome_Settings(string? antialiasing, string? order, object expected, bool explicitNone)
	{
		var preference = LinuxDesktopTextPreference.FromGnome(antialiasing, order);
		Assert.AreEqual((DisplaySubpixelOrder)expected, preference.Order);
		Assert.AreEqual(explicitNone, preference.ExplicitNone);
	}

	// display order, desktop preference (rgb|bgr|none|"" unset), UNO_SKIA_TEXT_RGBA ("" unset), expected
	[TestMethod]
	[DataRow(DisplaySubpixelOrder.HorizontalRgb, "rgb", "", DisplaySubpixelOrder.HorizontalRgb)]
	[DataRow(DisplaySubpixelOrder.HorizontalRgb, "bgr", "", DisplaySubpixelOrder.Unknown)] // the desktop rules the order out
	[DataRow(DisplaySubpixelOrder.HorizontalRgb, "none", "", DisplaySubpixelOrder.Unknown)] // the desktop opted out
	[DataRow(DisplaySubpixelOrder.HorizontalRgb, "", "", DisplaySubpixelOrder.HorizontalRgb)]
	[DataRow(DisplaySubpixelOrder.Unknown, "rgb", "", DisplaySubpixelOrder.Unknown)] // a desktop preference can't enable LCD
	[DataRow(DisplaySubpixelOrder.HorizontalRgb, "none", "rgb", DisplaySubpixelOrder.HorizontalRgb)] // the override wins
	[DataRow(DisplaySubpixelOrder.HorizontalRgb, "rgb", "none", DisplaySubpixelOrder.Unknown)]
	public void When_Applying_The_Desktop_Preference(object display, string desktop, string rgba, object expected)
	{
		var settings = LinuxFontRenderingSettings.FromPattern(true, true, 1, null, false).WithOverrides(null, rgba);
		var preference = LinuxDesktopTextPreference.FromKdeGlobals($"[General]\nXftSubPixel={desktop}\n");
		Assert.AreEqual((DisplaySubpixelOrder)expected, LinuxTextGeometry.Apply((DisplaySubpixelOrder)display, settings, preference));
	}

	[TestMethod]
	public void When_Fontconfig_And_The_Desktop_Name_Different_Orders_Then_The_Desktop_Wins()
	{
		// fontconfig bgr alone would keep an RGB display grayscale; the desktop's rgb, which the display
		// confirms, replaces it.
		var settings = LinuxFontRenderingSettings.FromPattern(true, true, 1, LinuxTextGeometry.FcRgbaBgr, false);
		Assert.AreEqual(DisplaySubpixelOrder.Unknown, LinuxTextGeometry.Apply(DisplaySubpixelOrder.HorizontalRgb, settings, LinuxDesktopTextPreference.Unset));
		var preference = LinuxDesktopTextPreference.FromGnome("rgba", "rgb");
		Assert.AreEqual(DisplaySubpixelOrder.HorizontalRgb, LinuxTextGeometry.Apply(DisplaySubpixelOrder.HorizontalRgb, settings, preference));
	}

	[TestMethod]
	public void When_Fontconfig_Opted_Out_Then_The_Desktop_Cannot_Opt_In()
	{
		var settings = LinuxFontRenderingSettings.FromPattern(true, true, 1, LinuxTextGeometry.FcRgbaNone, false);
		var preference = LinuxDesktopTextPreference.FromGnome("rgba", "rgb");
		Assert.AreEqual(DisplaySubpixelOrder.Unknown, LinuxTextGeometry.Apply(DisplaySubpixelOrder.HorizontalRgb, settings, preference));
	}
}
#endif
