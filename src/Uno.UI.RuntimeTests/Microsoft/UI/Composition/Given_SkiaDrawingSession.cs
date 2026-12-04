#nullable enable

#if UNO_DRAWING_SKIA
using System.Numerics;
using SkiaSharp;
using Uno.UI.Composition.Drawing;

namespace Uno.UI.RuntimeTests.Tests.Windows_UI_Composition;

[TestClass]
[RunsOnUIThread]
public class Given_SkiaDrawingSession
{
	[TestMethod]
	[GitHubWorkItem("https://github.com/unoplatform/uno/issues/25089")]
	public void When_SetMatrix_Flattens_Z_Then_TotalMatrix_Round_Trips()
	{
		// AnimatedAcceptVisualSource's outer transform (the CheckBox glyph): a 1.05 scale that zeroes Z (M33 = 0).
		AssertRoundTrips(new Matrix4x4(
			1.05f, 0, 0, 0,
			0, 1.05f, 0, 0,
			0, 0, 0, 0,
			24, 24, 0, 1));
	}

	[TestMethod]
	public void When_SetMatrix_Rotates_In_3D_Then_TotalMatrix_Round_Trips()
		=> AssertRoundTrips(Matrix4x4.CreateRotationX(0.5f) * Matrix4x4.CreateTranslation(10, 20, 30));

	[TestMethod]
	public void When_Concat_Flattens_Z_Then_TotalMatrix_Keeps_It()
	{
		using var surface = SKSurface.Create(new SKImageInfo(16, 16));
		using var factory = new SkiaDrawingFactory();
		var session = new SkiaDrawingSession(surface.Canvas, factory);
		var parent = Matrix4x4.CreateTranslation(10, 20, 30);
		var flattening = new Matrix4x4(
			2, 0, 0.5f, 0,
			0, 2, 0, 0,
			0, 0, 0, 0,
			4, 8, 0, 1);

		session.SetMatrix(parent);
		session.Concat(flattening);

		Assert.AreEqual(flattening * parent, session.TotalMatrix);
	}

	[TestMethod]
	public void When_Canvas_Transformed_Then_TotalMatrix_Matches()
	{
		using var surface = SKSurface.Create(new SKImageInfo(16, 16));
		surface.Canvas.Translate(10, 20);
		surface.Canvas.Scale(2, 3);
		using var factory = new SkiaDrawingFactory();

		var session = new SkiaDrawingSession(surface.Canvas, factory);

		Assert.AreEqual(Matrix4x4.CreateScale(2, 3, 1) * Matrix4x4.CreateTranslation(10, 20, 0), session.TotalMatrix);
	}

	[TestMethod]
	public void When_Text_Is_Transformed_Or_Uses_Effects_Then_Lcd_Is_Ineligible()
	{
		using var paint = new SKPaint();
		Assert.IsTrue(SkiaDrawingSession.AllowsLcd(SKMatrix.CreateScaleTranslation(2, 2, 10, 20), paint));
		Assert.IsFalse(SkiaDrawingSession.AllowsLcd(SKMatrix.CreateRotationDegrees(30), paint));
		Assert.IsFalse(SkiaDrawingSession.AllowsLcd(SKMatrix.CreateSkew(0.2f, 0), paint));
		Assert.IsFalse(SkiaDrawingSession.AllowsLcd(SKMatrix.CreateScale(-1, 1), paint));
		using var blended = new SKPaint { BlendMode = SKBlendMode.Multiply };
		Assert.IsFalse(SkiaDrawingSession.AllowsLcd(SKMatrix.Identity, blended));
		using var shaded = new SKPaint { Shader = SKShader.CreateColor(SKColors.Red) };
		Assert.IsFalse(SkiaDrawingSession.AllowsLcd(SKMatrix.Identity, shaded));
	}

	[TestMethod]
	[DataRow("uniform", true)]
	[DataRow(" Uniform ", true)]
	[DataRow("linear", true)] // the first name, kept as an alias
	[DataRow("skia", false)]
	[DataRow(null, false)]
	public void When_Parsing_The_Text_Gamma(string? value, bool uniform)
		=> Assert.AreEqual(uniform, LinuxFontRenderingSettings.IsUniformGamma(value));

	[TestMethod]
	public void When_Uniform_Coverage_Is_Off_Then_The_Paint_Is_Kept()
	{
		using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
		Assert.AreSame(paint, SkiaDrawingSession.SelectTextPaint(paint, uniformCoverage: false));
	}

	[TestMethod]
	public void When_Uniform_Coverage_Is_On_Then_All_Antialiased_Text_Uses_The_Neutral_Paint()
	{
		// The recorder doesn't know whether the target is LCD, so grayscale and LCD runs get the same paint.
		using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
		Assert.AreSame(SkiaDrawingSession.GetNeutralCoveragePaint(paint), SkiaDrawingSession.SelectTextPaint(paint, uniformCoverage: true));

		using var aliased = new SKPaint { Color = SKColors.Black, IsAntialias = false };
		Assert.AreSame(aliased, SkiaDrawingSession.SelectTextPaint(aliased, uniformCoverage: true));
	}

	[TestMethod]
	public void When_Text_Paint_Uses_Neutral_Coverage()
	{
		using var paint = new SKPaint { Color = SKColors.Black.WithAlpha(128), IsAntialias = true };
		var neutral = SkiaDrawingSession.GetNeutralCoveragePaint(paint);
		Assert.IsNotNull(neutral);
		Assert.IsNotNull(neutral.Shader);
		Assert.AreEqual(paint.Color, neutral.Color);
		Assert.IsNull(paint.Shader, "The caller's paint is not changed.");

		var shader = neutral.Shader;
		Assert.AreSame(neutral, SkiaDrawingSession.GetNeutralCoveragePaint(paint));
		Assert.AreSame(shader, neutral.Shader, "The shader is reused for the same colour.");

		using var effect = new SKPaint { Color = SKColors.Black, IsAntialias = true, BlendMode = SKBlendMode.Multiply };
		Assert.IsNull(SkiaDrawingSession.GetNeutralCoveragePaint(effect));
	}

	private static void AssertRoundTrips(Matrix4x4 matrix)
	{
		using var surface = SKSurface.Create(new SKImageInfo(16, 16));
		using var factory = new SkiaDrawingFactory();
		var session = new SkiaDrawingSession(surface.Canvas, factory);

		session.SetMatrix(matrix);

		Assert.AreEqual(matrix, session.TotalMatrix);
	}
}
#endif
