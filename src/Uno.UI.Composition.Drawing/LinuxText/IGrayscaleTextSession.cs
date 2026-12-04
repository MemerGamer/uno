#nullable enable

namespace Uno.UI.Composition.Drawing;

/// <summary>
/// A drawing session that can be told to draw text with grayscale coverage. A visual's content is recorded in local
/// coordinates and replayed under the visual's transform, so the recorder cannot see a rotation, skew or mirror
/// that would turn LCD coverage into colour fringes; the visual tells it instead.
/// </summary>
internal interface IGrayscaleTextSession
{
	bool GrayscaleText { get; set; }
}
