#nullable enable

using System;
using System.Threading;

namespace Uno.UI.Composition.Drawing;

internal enum LinuxFontHinting { None, Slight, Normal, Full }

// The desktop's default font rendering preferences, read once from fontconfig: cached fonts and recorded pictures
// cannot follow live configuration changes.
internal sealed record LinuxFontRenderingSettings(bool Antialias, LinuxFontHinting Hinting, DisplaySubpixelOrder PixelGeometry, bool ForceAutoHinting)
{
	internal static readonly LinuxFontRenderingSettings Default = new(true, LinuxFontHinting.Normal, DisplaySubpixelOrder.Unknown, false);

	internal static readonly LinuxFontRenderingSettings Unavailable = Default with { HasFontConfig = false };

	private static int _enabled;
	private static LinuxFontRenderingSettings? _current;

	/// <summary>True once a Linux host builder opted in, before the first font is created.</summary>
	internal static bool Enabled => Volatile.Read(ref _enabled) != 0;

	internal static void Enable()
	{
		if (OperatingSystem.IsLinux())
		{
			Volatile.Write(ref _enabled, 1);
		}
	}

	internal static LinuxFontRenderingSettings Current
		=> Enabled
			? LazyInitializer.EnsureInitialized(ref _current, static () => FontConfig.ReadDefault().WithOverrides(
				Environment.GetEnvironmentVariable("UNO_SKIA_TEXT_HINTING"),
				Environment.GetEnvironmentVariable("UNO_SKIA_TEXT_RGBA")) with
			{
				UniformCoverage = IsUniformGamma(Environment.GetEnvironmentVariable("UNO_SKIA_TEXT_GAMMA")),
			})
			: Unavailable;

	internal bool HasFontConfig { get; init; } = true;

	internal bool HintingOverridden { get; init; }

	/// <summary>
	/// UNO_SKIA_TEXT_GAMMA=uniform: blend glyph coverage with Skia's neutral mid-grey correction instead of its
	/// luminance-dependent one. Not linear coverage: Skia still applies the correction it uses for a mid-grey colour.
	/// </summary>
	internal bool UniformCoverage { get; init; }

	// "linear" is the value's first name, kept as an alias.
	internal static bool IsUniformGamma(string? value)
		=> value?.Trim() is { } trimmed
			&& (trimmed.Equals("uniform", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("linear", StringComparison.OrdinalIgnoreCase));

	/// <summary>UNO_SKIA_TEXT_RGBA set the preference: the desktop environment's one is then ignored.</summary>
	internal bool RgbaOverridden { get; init; }

	/// <summary>The user explicitly asked for no subpixel rendering (fontconfig rgba=none or UNO_SKIA_TEXT_RGBA=none).</summary>
	internal bool ExplicitNone { get; init; }

	internal static LinuxFontRenderingSettings FromPattern(bool? antialias, bool? hinting, int? hintstyle, int? rgba, bool? autohint)
		=> new(antialias ?? Default.Antialias,
			hinting == false ? LinuxFontHinting.None : hintstyle switch
			{
				0 => LinuxFontHinting.None,
				1 => LinuxFontHinting.Slight,
				2 => LinuxFontHinting.Normal,
				3 => LinuxFontHinting.Full,
				_ => Default.Hinting,
			},
			LinuxTextGeometry.FromFontConfigRgba(rgba ?? LinuxTextGeometry.FcRgbaUnknown),
			autohint ?? Default.ForceAutoHinting)
		{
			ExplicitNone = rgba == LinuxTextGeometry.FcRgbaNone,
		};

	// Diagnostic overrides: UNO_SKIA_TEXT_HINTING=none|slight|normal|full and UNO_SKIA_TEXT_RGBA=none|rgb|bgr|vrgb|vbgr.
	// They replace the fontconfig preference only; an rgba override cannot enable LCD text for an order the display
	// server does not report. Invalid values keep the current preference.
	internal LinuxFontRenderingSettings WithOverrides(string? hinting, string? rgba)
	{
		var settings = this;
		if (LinuxTextGeometry.TryParse(rgba, out var order, out var explicitNone))
		{
			settings = settings with { PixelGeometry = order, ExplicitNone = explicitNone, RgbaOverridden = true };
		}

		LinuxFontHinting? parsedHinting = hinting?.Trim().ToLowerInvariant() switch
		{
			"none" => LinuxFontHinting.None,
			"slight" => LinuxFontHinting.Slight,
			"normal" => LinuxFontHinting.Normal,
			"full" => LinuxFontHinting.Full,
			_ => null,
		};
		return parsedHinting is { } value ? settings with { Hinting = value, HintingOverridden = true } : settings;
	}
}
