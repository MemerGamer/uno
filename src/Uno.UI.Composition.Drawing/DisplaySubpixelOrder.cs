#nullable enable

namespace Uno.UI.Composition.Drawing;

/// <summary>Order of the display subpixels in an untransformed framebuffer.</summary>
internal enum DisplaySubpixelOrder
{
	Unknown,
	HorizontalRgb,
	HorizontalBgr,
	VerticalRgb,
	VerticalBgr,
}

/// <summary>
/// Implemented by render targets whose host can prove the framebuffer reaches the panel without resampling, so Skia
/// may rasterize LCD (subpixel) text for that order. Targets that don't implement it are presented with grayscale text.
/// </summary>
internal interface ISubpixelRenderTarget
{
	DisplaySubpixelOrder SubpixelOrder { get; }
}
