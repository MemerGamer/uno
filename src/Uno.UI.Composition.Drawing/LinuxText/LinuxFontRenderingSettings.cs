#nullable enable

using System;

namespace Uno.UI.Composition.Drawing;

internal enum LinuxFontHinting { None, Slight, Normal, Full }

// A startup snapshot: cached fonts and recorded pictures cannot follow live fontconfig changes.
internal sealed record LinuxFontRenderingSettings(bool Antialias, LinuxFontHinting Hinting, DisplaySubpixelOrder PixelGeometry, int LcdFilter, bool ForceAutoHinting)
{
	internal static readonly LinuxFontRenderingSettings Default = new(true, LinuxFontHinting.Normal, DisplaySubpixelOrder.Unknown, 1, false);

	internal static readonly LinuxFontRenderingSettings Unavailable = Default with { HasFontConfig = false };

	internal static bool Enabled { get; } = OperatingSystem.IsLinux()
		&& Environment.GetEnvironmentVariable("UNO_SKIA_TEXT_LCD") == "on";

	internal static LinuxFontRenderingSettings Current { get; } = Enabled
		? FontConfig.ReadDefault().WithOverrides(
			Environment.GetEnvironmentVariable("UNO_SKIA_TEXT_HINTING"),
			Environment.GetEnvironmentVariable("UNO_SKIA_TEXT_RGBA"),
			Environment.GetEnvironmentVariable("UNO_SKIA_TEXT_GAMMA"))
		: Unavailable;

	internal bool HasFontConfig { get; init; } = true;
	internal bool HintingOverridden { get; init; }
	internal LinuxTextGeometrySource GeometrySource { get; init; }
	internal bool ExplicitNone { get; init; }

	internal LinuxTextGeometry GetConfiguredGeometry(LinuxTextGeometry? desktop = null)
		=> PixelGeometry != DisplaySubpixelOrder.Unknown || ExplicitNone
			? new(PixelGeometry, GeometrySource, ExplicitNone) : desktop ?? LinuxTextGeometry.Unknown;

	internal DisplaySubpixelOrder GetPreferredGeometry(LinuxTextGeometry? desktop = null)
	{
		var configured = GetConfiguredGeometry(desktop);
		return !Antialias || configured.ExplicitNone
			? DisplaySubpixelOrder.Unknown
			: configured.PixelGeometry;
	}

	// Skia darkens or lightens glyph coverage per text colour (SK_GAMMA_EXPONENT/SK_GAMMA_CONTRAST); FreeType consumers
	// such as Qt and cairo blend the raw coverage. Linear coverage matches them, which matters most for dark text at 1x.
	internal bool LinearCoverage { get; init; } = true;

	internal static LinuxFontRenderingSettings FromPattern(bool? antialias, bool? hinting, int? hintstyle, int? rgba, int? lcdFilter, bool? autohint)
		=> new(antialias ?? Default.Antialias,
			hinting == false ? LinuxFontHinting.None : hintstyle switch
			{
				0 => LinuxFontHinting.None,
				1 => LinuxFontHinting.Slight,
				2 => LinuxFontHinting.Normal,
				3 => LinuxFontHinting.Full,
				_ => Default.Hinting,
			},
			rgba switch
			{
				1 => DisplaySubpixelOrder.HorizontalRgb,
				2 => DisplaySubpixelOrder.HorizontalBgr,
				3 => DisplaySubpixelOrder.VerticalRgb,
				4 => DisplaySubpixelOrder.VerticalBgr,
				_ => DisplaySubpixelOrder.Unknown,
			},
			lcdFilter ?? Default.LcdFilter, autohint ?? Default.ForceAutoHinting)
		{
			GeometrySource = rgba is >= 1 and <= 5 ? LinuxTextGeometrySource.FontConfig : LinuxTextGeometrySource.Unknown,
			ExplicitNone = rgba == 5,
		};

	// Startup overrides: UNO_SKIA_TEXT_HINTING=none|slight|normal|full, UNO_SKIA_TEXT_RGBA=none|rgb|bgr|vrgb|vbgr and
	// UNO_SKIA_TEXT_GAMMA=linear|skia. Invalid values keep the current preference.
	internal LinuxFontRenderingSettings WithOverrides(string? hinting, string? rgba, string? gamma = null)
	{
		var geometry = LinuxTextGeometry.Parse(rgba, LinuxTextGeometrySource.Environment);
		return this with
		{
			GeometrySource = geometry?.Source ?? GeometrySource,
			ExplicitNone = geometry?.ExplicitNone ?? ExplicitNone,
			LinearCoverage = gamma?.Trim().ToLowerInvariant() switch
			{
				"linear" => true,
				"skia" => false,
				_ => LinearCoverage,
			},
			HintingOverridden = HintingOverridden || hinting?.Trim().ToLowerInvariant() is "none" or "slight" or "normal" or "full",
			Hinting = hinting?.Trim().ToLowerInvariant() switch
			{
				"none" => LinuxFontHinting.None,
				"slight" => LinuxFontHinting.Slight,
				"normal" => LinuxFontHinting.Normal,
				"full" => LinuxFontHinting.Full,
				_ => Hinting,
			},
			PixelGeometry = geometry?.PixelGeometry ?? PixelGeometry,
		};
	}

}
