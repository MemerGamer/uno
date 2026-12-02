#nullable enable


namespace Uno.UI.Composition.Drawing;

internal enum LinuxTextGeometrySource
{
	Unknown,
	Environment,
	FontConfig,
	Kde,
	Gnome,
}

internal sealed record LinuxTextGeometry(DisplaySubpixelOrder PixelGeometry, LinuxTextGeometrySource Source, bool ExplicitNone = false)
{
	internal static readonly LinuxTextGeometry Unknown = new(DisplaySubpixelOrder.Unknown, LinuxTextGeometrySource.Unknown);

	internal static LinuxTextGeometry? Parse(string? value, LinuxTextGeometrySource source)
		=> value?.Trim().ToLowerInvariant() switch
		{
			"rgb" => new(DisplaySubpixelOrder.HorizontalRgb, source),
			"bgr" => new(DisplaySubpixelOrder.HorizontalBgr, source),
			"vrgb" => new(DisplaySubpixelOrder.VerticalRgb, source),
			"vbgr" => new(DisplaySubpixelOrder.VerticalBgr, source),
			"none" => new(DisplaySubpixelOrder.Unknown, source, ExplicitNone: true),
			_ => null,
		};
}
