#nullable enable

using System;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using static Uno.UI.RuntimeTests.Tests.Given_X11XdndIncoming;
using static Uno.UI.RuntimeTests.Tests.X11XdndPeer;

namespace Uno.UI.RuntimeTests.Tests;

// A drop only reads the data of its own drag source, even when another client takes XdndSelection meanwhile. A class
// of its own, so it can run alone. That no client can take the selection between the reader's owner check and its
// conversion is checked against a scripted server in Given_X11SelectionTransfer.
[TestClass]
[PlatformCondition(ConditionMode.Include, RuntimeTestPlatforms.SkiaX11)]
public sealed class Given_X11XdndSelectionOwner
{
	[TestMethod]
	[RunsOnUIThread]
	public async Task When_A_Drop_Reads_After_Another_Drag_Took_The_Selection()
	{
		using var peer = Open();
		var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		try
		{
			var target = await DropTarget.Load(DataPackageOperation.Copy, hold.Task, readAfterHold: true);
			var first = peer.StartSource("First", SourceMode.Serve, "XdndActionCopy");
			var (app, x, y) = Locate(peer, target.Element);

			first.Enter(app);
			first.Position(app, x, y, "XdndActionCopy");
			Assert.IsTrue(await WaitFor(peer, () => first.LastStatus is { Accepted: true }, 5000), "No accepting XdndStatus.");
			first.Drop(app);
			Assert.IsTrue(await WaitFor(peer, () => target.DropStarted.Task.IsCompleted, 5000), "The drop never reached the handler.");

			// Another drag takes XdndSelection before the first drop reads its data. It keeps answering conversions.
			var second = peer.StartSource("Second", SourceMode.Serve, "XdndActionCopy");
			Assert.AreEqual(second.Window, peer.SelectionOwner("XdndSelection"), "The second source should own XdndSelection.");
			hold.SetResult();

			Assert.IsTrue(await WaitFor(peer, () => target.ReadStarted.Task.IsCompleted, 5000), "The first drop never asked for its text.");
			Assert.IsTrue(await WaitFor(peer, () => first.Finished is not null, 15000), "No XdndFinished.");
			var text = await target.Text.Task.WaitAsync(TimeSpan.FromSeconds(5)).ContinueWith(task => task.Exception is null ? task.Result : null);
			Assert.AreEqual(0, second.Requests, "The first drop's read was sent to the second drag's source.");
			Assert.AreNotEqual("Second", text, "The first drop read the data of the second drag.");
			Assert.IsTrue(string.IsNullOrEmpty(text));
			Assert.IsFalse(first.Finished!.Accepted, "A drop whose data could not be read was reported as done.");
		}
		finally
		{
			hold.TrySetResult();
		}
	}
}
