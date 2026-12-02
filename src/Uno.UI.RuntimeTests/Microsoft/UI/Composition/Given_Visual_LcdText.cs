#nullable enable

#if UNO_DRAWING_SKIA
using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition;
using SkiaSharp;
using Uno.UI.Composition;
using Uno.UI.Composition.Drawing;
using Uno.UI.Helpers;

namespace Uno.UI.RuntimeTests.Tests.Windows_UI_Composition;

// A visual's content is recorded in local coordinates and replayed under its TotalMatrix, and every frame is itself a
// recording replayed onto the target. These tests go through that whole path, like the hosts do, onto a software
// target that reports an RGB panel.
[TestClass]
[RunsOnUIThread]
public class Given_Visual_LcdText
{
	private const int Width = 128;
	private const int Height = 64;

	[TestMethod]
	public void When_Text_Is_Upright_Then_It_Uses_Lcd_Coverage()
	{
		using var scene = new Scene();

		AssertLcd(scene.Render());
	}

	[TestMethod]
	public void When_Text_Is_Rotated_Then_It_Is_Grayscale()
	{
		using var scene = new Scene();
		scene.Text.RotationAngleInDegrees = 30;

		AssertGrayscale(scene.Render());
	}

	[TestMethod]
	public void When_Text_Is_Mirrored_Then_It_Is_Grayscale()
	{
		using var scene = new Scene();
		scene.Text.Scale = new Vector3(-1, 1, 1);

		AssertGrayscale(scene.Render());
	}

	[TestMethod]
	public void When_Text_Rotates_After_Its_Content_Was_Recorded_Then_It_Is_Grayscale()
	{
		using var scene = new Scene();
		AssertLcd(scene.Render());

		scene.Text.RotationAngleInDegrees = 30;
		AssertGrayscale(scene.Render());

		scene.Text.RotationAngleInDegrees = 0;
		AssertLcd(scene.Render());
	}

	[TestMethod]
	public void When_A_Collapsed_Subtree_Rotates_Then_Its_Text_Is_Grayscale()
	{
		using var scene = new Scene(collapsible: true);
		for (var frame = 0; frame <= Visual.PictureCollapsingOptimizationFrameThreshold + 5; frame++)
		{
			scene.Render();
		}

		// Changing the owner invalidates its ancestors, so the owner, whose children are stable, is collapsed next.
		scene.Owner.Offset = new Vector3(0, 1, 0);
		AssertLcd(scene.Render());
		Assert.IsNotNull(scene.Owner.ChildrenContentForTesting, "The owner's children should have been collapsed.");

		scene.Owner.RotationAngleInDegrees = 30;
		AssertGrayscale(scene.Render());
	}

	[TestMethod]
	public void When_A_Collapsed_Owner_Keeps_Rotating_Then_Its_Recording_Is_Replayed()
	{
		using var scene = new Scene(collapsible: true);
		for (var frame = 0; frame <= Visual.PictureCollapsingOptimizationFrameThreshold + 5; frame++)
		{
			scene.Render();
		}
		scene.Owner.Offset = new Vector3(0, 1, 0);
		scene.Render();

		// Starting to rotate re-records the subtree once, in grayscale.
		scene.Owner.RotationAngleInDegrees = 30;
		AssertGrayscale(scene.Render());
		var recorded = scene.Owner.ChildrenContentForTesting;
		Assert.IsNotNull(recorded, "The rotated owner's children should be collapsed again.");

		// Every further step of the animation replays that recording instead of walking the subtree.
		scene.Owner.RotationAngleInDegrees = 40;
		AssertGrayscale(scene.Render());
		Assert.AreSame(recorded, scene.Owner.ChildrenContentForTesting, "A rotation step re-recorded the collapsed subtree.");

		scene.Owner.RotationAngleInDegrees = 50;
		AssertGrayscale(scene.Render());
		Assert.AreSame(recorded, scene.Owner.ChildrenContentForTesting, "A rotation step re-recorded the collapsed subtree.");

		// Back upright, the subtree is recorded again with LCD text.
		scene.Owner.RotationAngleInDegrees = 0;
		AssertLcd(scene.Render());
	}

	[TestMethod]
	public void When_A_Non_Planar_Collapsed_Owner_Moves_Then_Its_Text_Is_Decided_Again()
	{
		using var scene = new Scene(collapsible: true);
		// The owner keeps its own X and Y but its Z reaches W (M34). The child's W term (M14) cancels that for now,
		// so the text is upright; once the owner's matrix carries a Y translation, the child's W term turns it into
		// a skew of the child's X into Y.
		var owner = Matrix4x4.Identity;
		owner.M34 = 1f / 8;
		scene.Owner.TransformMatrix = owner;
		var child = Matrix4x4.Identity;
		child.M13 = -1f / 2;
		child.M14 = 1f / 16;
		scene.Text.TransformMatrix = child;
		for (var frame = 0; frame <= Visual.PictureCollapsingOptimizationFrameThreshold + 5; frame++)
		{
			scene.Render();
		}
		scene.Owner.Offset = new Vector3(0, 1, 0);
		AssertLcd(scene.Render());
		Assert.IsNotNull(scene.Owner.ChildrenContentForTesting, "The owner's children should have been collapsed.");
		Assert.IsTrue(Visual.IsLcdTextMatrix(scene.Text.TotalMatrix), "The text should start upright.");

		owner.M42 = 4;
		scene.Owner.TransformMatrix = owner;
		Assert.IsFalse(Visual.IsLcdTextMatrix(scene.Text.TotalMatrix), "The owner's move should skew the text.");
		AssertGrayscale(scene.Render());
	}

	[TestMethod]
	public void When_A_Shadow_Caster_Is_Rotated_By_Its_Parent_Then_Its_Fallback_Recording_Is_Replayed()
	{
		// The text casts the shadow; its parent rotates. A caster's own transform change re-records its fallback anyway.
		using var scene = new Scene(shadow: true);
		AssertLcd(scene.Render());
		Assert.IsNotNull(scene.Text.ShadowFallbackContentForTesting, "Text should cast its shadow through the fallback recording.");

		scene.Owner.RotationAngleInDegrees = 30;
		AssertGrayscale(scene.Render());
		var recorded = scene.Text.ShadowFallbackContentForTesting;
		Assert.IsNotNull(recorded, "The rotated caster should keep a fallback recording.");

		scene.Owner.RotationAngleInDegrees = 40;
		AssertGrayscale(scene.Render());
		Assert.AreSame(recorded, scene.Text.ShadowFallbackContentForTesting, "A rotation step re-recorded the shadow fallback.");

		scene.Owner.RotationAngleInDegrees = 0;
		AssertLcd(scene.Render());
	}

	private static void AssertLcd((int Inked, int Coloured) pixels)
	{
		if (pixels.Inked == 0)
		{
			Assert.Inconclusive("No font rasterized any glyph on this machine.");
		}
		Assert.IsTrue(pixels.Coloured > 0, "Upright text on an RGB target should use LCD coverage.");
	}

	private static void AssertGrayscale((int Inked, int Coloured) pixels)
	{
		Assert.IsTrue(pixels.Inked > 0, "The text should still be drawn.");
		Assert.AreEqual(0, pixels.Coloured, "Transformed text must not carry LCD colour fringes.");
	}

	private sealed class Scene : IDisposable
	{
		private readonly bool _wasTracking = Visual.TrackLcdTextForTesting;
		private readonly ContainerVisual _root;
		private readonly IDrawingFactory _factory;

		public Scene(bool collapsible = false, bool shadow = false)
		{
			Visual.TrackLcdTextForTesting = true;
			// The detached tree renders with the main window's backend: nothing process-wide holds one.
			_factory = Private.Infrastructure.TestServices.WindowHelper.XamlRoot!.VisualTree.RootElement!.Visual.CompositionTarget!.Renderer!;
			var compositor = Compositor.GetSharedCompositor();

			_root = compositor.CreateContainerVisual();
			_root.Size = new Vector2(Width, Height);

			// LCD coverage needs opaque pixels below it: the frame starts with a transparent clear.
			var background = compositor.CreateSpriteVisual();
			background.Brush = compositor.CreateColorBrush(Colors.White);
			background.Size = new Vector2(Width, Height);
			_root.Children.InsertAtTop(background);

			Owner = compositor.CreateContainerVisual();
			Owner.Size = new Vector2(Width, Height);
			Owner.CenterPoint = new Vector3(Width / 2f, Height / 2f, 0);
			_root.Children.InsertAtTop(Owner);

			if (collapsible)
			{
				// Enough visuals for the owner's children to qualify for collapsing; white on white adds no colour.
				for (var i = 0; i < Visual.PictureCollapsingOptimizationVisualCountThreshold; i++)
				{
					var filler = compositor.CreateSpriteVisual();
					filler.Brush = compositor.CreateColorBrush(Colors.White);
					filler.Size = new Vector2(1, 1);
					Owner.Children.InsertAtTop(filler);
				}
			}

			Text = new GlyphVisual(compositor)
			{
				Size = new Vector2(Width, Height),
				CenterPoint = new Vector3(Width / 2f, Height / 2f, 0),
			};
			if (shadow)
			{
				// Glyphs have no analytic silhouette, so the shadow is drawn from a recording of the subtree.
				Text.ShadowState = new Uno.UI.Composition.Composition.ShadowState(0, 4, 4, 4, Colors.Black);
			}
			Owner.Children.InsertAtTop(Text);
		}

		public ContainerVisual Owner { get; }

		public GlyphVisual Text { get; }

		public (int Inked, int Coloured) Render()
		{
			var recording = _factory.CreateRecording();
			FrameRenderHelper.RecordFrame(recording, Width, Height, _root, invertPath: false);
			using var frame = recording.Finish();

			var pixels = GC.AllocateArray<byte>(Width * Height * 4, pinned: true);
			using (var target = new RgbSoftwareTarget(Marshal.UnsafeAddrOfPinnedArrayElement(pixels, 0), Width, Height))
			using (var session = SkiaPresentSession.ForSoftware(target, _factory))
			{
				frame.Replay(session);
			}

			int inked = 0, coloured = 0;
			for (var i = 0; i < pixels.Length; i += 4)
			{
				int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
				if (Math.Min(r, Math.Min(g, b)) < 250)
				{
					inked++;
				}
				if (Math.Abs(r - g) > 8 || Math.Abs(g - b) > 8)
				{
					coloured++;
				}
			}
			return (inked, coloured);
		}

		public void Dispose() => Visual.TrackLcdTextForTesting = _wasTracking;
	}

	// Draws "Wayland" with a subpixel-antialiased font, the way text controls draw glyph runs.
	private sealed class GlyphVisual : ContainerVisual
	{
		private const string Text = "Wayland";
		private static readonly SkiaFont _font = new(
			new SKFont(SKTypeface.Default, 28) { Edging = SKFontEdging.SubpixelAntialias, Subpixel = true },
			new SkiaFontFace(SKTypeface.Default));

		public GlyphVisual(Compositor compositor) : base(compositor)
		{
		}

		internal override bool CanPaint() => true;

		internal override void Paint(in PaintingSession session)
		{
			Span<ushort> glyphs = stackalloc ushort[Text.Length];
			Span<Vector2> positions = stackalloc Vector2[Text.Length];
			for (var i = 0; i < Text.Length; i++)
			{
				glyphs[i] = _font.GetGlyphIndex(Text[i]);
				positions[i] = new Vector2(8 + i * 16, 0);
			}
			session.Session.DrawGlyphRun(_font, glyphs, positions, 40, Colors.Black);
		}
	}

	private sealed class RgbSoftwareTarget(nint pixels, int width, int height) : ISoftwareRenderTarget, ISubpixelRenderTarget
	{
		public int Width => width;
		public int Height => height;
		public GraphicsColorFormat ColorFormat => GraphicsColorFormat.Bgra8888;
		public nint Pixels => pixels;
		public int RowBytes => width * 4;
		public DisplaySubpixelOrder SubpixelOrder => DisplaySubpixelOrder.HorizontalRgb;
		public void Dispose() { }
	}
}
#endif
