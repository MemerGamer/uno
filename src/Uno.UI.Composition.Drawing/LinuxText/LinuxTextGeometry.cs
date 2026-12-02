#nullable enable

namespace Uno.UI.Composition.Drawing;

// Decodes the subpixel layouts that Linux display servers and fontconfig report, and combines them with the user's
// preference. The display server is authoritative: LCD text is only used for an order it reports.
internal static class LinuxTextGeometry
{
	// fontconfig FC_RGBA (fontconfig.h) uses the same values as X Render's SubPixel (render.h).
	internal const int FcRgbaUnknown = 0;
	internal const int FcRgbaRgb = 1;
	internal const int FcRgbaBgr = 2;
	internal const int FcRgbaVrgb = 3;
	internal const int FcRgbaVbgr = 4;
	internal const int FcRgbaNone = 5;

	internal static DisplaySubpixelOrder FromFontConfigRgba(int rgba) => rgba switch
	{
		FcRgbaRgb => DisplaySubpixelOrder.HorizontalRgb,
		FcRgbaBgr => DisplaySubpixelOrder.HorizontalBgr,
		FcRgbaVrgb => DisplaySubpixelOrder.VerticalRgb,
		FcRgbaVbgr => DisplaySubpixelOrder.VerticalBgr,
		_ => DisplaySubpixelOrder.Unknown,
	};

	/// <summary>Parses rgb|bgr|vrgb|vbgr|none. Returns false for anything else.</summary>
	internal static bool TryParse(string? value, out DisplaySubpixelOrder order, out bool explicitNone)
	{
		(var parsed, order, explicitNone) = value?.Trim().ToLowerInvariant() switch
		{
			"rgb" => (true, DisplaySubpixelOrder.HorizontalRgb, false),
			"bgr" => (true, DisplaySubpixelOrder.HorizontalBgr, false),
			"vrgb" => (true, DisplaySubpixelOrder.VerticalRgb, false),
			"vbgr" => (true, DisplaySubpixelOrder.VerticalBgr, false),
			"none" => (true, DisplaySubpixelOrder.Unknown, true),
			_ => (false, DisplaySubpixelOrder.Unknown, false),
		};
		return parsed;
	}

	/// <summary>
	/// Combines the order the display server reports for the window with the user's settings. Grayscale (Unknown) when
	/// the display order is unknown, antialiasing or subpixel rendering is turned off, or the configured order differs.
	/// </summary>
	internal static DisplaySubpixelOrder Apply(DisplaySubpixelOrder display, LinuxFontRenderingSettings settings)
		=> Apply(display, settings, LinuxDesktopTextPreference.Unset);

	/// <summary>
	/// As <see cref="Apply(DisplaySubpixelOrder, LinuxFontRenderingSettings)"/>, also honouring the desktop environment's
	/// preference. It replaces the fontconfig order, but not an UNO_SKIA_TEXT_RGBA override, and any opt-out wins.
	/// Neither can enable LCD text for an order the display server does not report.
	/// </summary>
	internal static DisplaySubpixelOrder Apply(DisplaySubpixelOrder display, LinuxFontRenderingSettings settings, LinuxDesktopTextPreference desktop)
	{
		if (display == DisplaySubpixelOrder.Unknown || !settings.Antialias || settings.ExplicitNone)
		{
			return DisplaySubpixelOrder.Unknown;
		}
		var preferred = settings.PixelGeometry;
		if (!settings.RgbaOverridden)
		{
			if (desktop.ExplicitNone)
			{
				return DisplaySubpixelOrder.Unknown;
			}
			if (desktop.Order != DisplaySubpixelOrder.Unknown)
			{
				preferred = desktop.Order;
			}
		}
		return preferred == DisplaySubpixelOrder.Unknown || preferred == display
			? display
			: DisplaySubpixelOrder.Unknown;
	}
}
