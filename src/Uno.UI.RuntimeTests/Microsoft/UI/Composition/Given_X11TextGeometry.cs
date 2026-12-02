#nullable enable

using System;
using System.Drawing;
using System.Reflection;
using Uno.UI.Composition.Drawing;

namespace Uno.UI.RuntimeTests.Tests.Windows_UI_Composition;

[TestClass]
[PlatformCondition(ConditionMode.Include, RuntimeTestPlatforms.SkiaX11)]
public sealed class Given_X11TextGeometry
{
	[TestMethod]
	[DataRow(10, DisplaySubpixelOrder.HorizontalRgb, DisplaySubpixelOrder.HorizontalRgb)]
	[DataRow(10, DisplaySubpixelOrder.HorizontalBgr, DisplaySubpixelOrder.Unknown)]
	[DataRow(1900, DisplaySubpixelOrder.HorizontalRgb, DisplaySubpixelOrder.Unknown)]
	public void When_Resolving_Overlapping_Outputs(int windowX, DisplaySubpixelOrder otherOrder, DisplaySubpixelOrder expected)
	{
		var policy = Assembly.Load("Uno.UI.Runtime.X11").GetType("Uno.UI.Runtime.X11.X11TextPixelGeometryPolicy", throwOnError: true)!;
		var output = policy.GetNestedType("Output", BindingFlags.NonPublic)!;
		var outputs = Array.CreateInstance(output, 2);
		var monitor = new Rectangle(0, 0, 1920, 1080);
		var preference = DisplaySubpixelOrder.HorizontalRgb;
		outputs.SetValue(Activator.CreateInstance(output, [monitor, preference]), 0);
		outputs.SetValue(Activator.CreateInstance(output, [monitor, otherOrder]), 1);

		var resolve = policy.GetMethod("GetGeometry", BindingFlags.Static | BindingFlags.NonPublic)!;
		Assert.AreEqual(expected, (DisplaySubpixelOrder)resolve.Invoke(null, [new Rectangle(windowX, 10, 200, 100), outputs, preference])!);
	}
}
