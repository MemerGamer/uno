#nullable enable

using System;
using System.Reflection;
using Uno.UI.Composition.Drawing;

namespace Uno.UI.RuntimeTests.Tests.Windows_UI_Composition;

[TestClass]
[PlatformCondition(ConditionMode.Include, RuntimeTestPlatforms.SkiaWayland)]
public sealed class Given_WaylandTextGeometry
{
	[TestMethod]
	[DataRow(2, 0, 1, 2, 1.0, DisplaySubpixelOrder.HorizontalRgb)]
	[DataRow(3, 0, 2, 3, 2.0, DisplaySubpixelOrder.HorizontalBgr)]
	[DataRow(4, 0, 1, 4, 1.0, DisplaySubpixelOrder.VerticalRgb)]
	[DataRow(5, 0, 1, 5, 1.0, DisplaySubpixelOrder.VerticalBgr)]
	[DataRow(1, 0, 1, 2, 1.0, DisplaySubpixelOrder.Unknown)]
	[DataRow(2, 1, 1, 2, 1.0, DisplaySubpixelOrder.Unknown)]
	[DataRow(2, 0, 1, 2, 1.25, DisplaySubpixelOrder.Unknown)]
	[DataRow(2, 0, 1, 2, 2.0, DisplaySubpixelOrder.Unknown)]
	[DataRow(2, 0, 1, 3, 1.0, DisplaySubpixelOrder.Unknown)]
	public void When_Resolving_Physical_Subpixel_Order(
		int subpixel, int transform, int outputScale, int otherSubpixel, double surfaceScale, DisplaySubpixelOrder expected)
	{
		var wayland = Assembly.Load("Uno.UI.Runtime.Wayland");
		var outputInfo = wayland.GetType("Uno.UI.Runtime.Wayland.WaylandOutputInfo", throwOnError: true)!;
		var outputs = Array.CreateInstance(outputInfo, 2);
		outputs.SetValue(CreateOutput(subpixel, transform), 0);
		outputs.SetValue(CreateOutput(otherSubpixel, 0), 1);

		var resolver = wayland.GetType("Uno.UI.Runtime.Wayland.Rendering.WaylandTextGeometry", throwOnError: true)!
			.GetMethod("Resolve", BindingFlags.Static | BindingFlags.NonPublic)!;
		Assert.AreEqual(expected, (DisplaySubpixelOrder)resolver.Invoke(null, [outputs, surfaceScale, null])!);

		object CreateOutput(int order, int rotation)
		{
			var output = Activator.CreateInstance(outputInfo, ["", "", 0, 0, 0, 0, outputScale])!;
			outputInfo.GetProperty("Subpixel", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(output, order);
			outputInfo.GetProperty("Transform", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(output, rotation);
			return output;
		}
	}
}
