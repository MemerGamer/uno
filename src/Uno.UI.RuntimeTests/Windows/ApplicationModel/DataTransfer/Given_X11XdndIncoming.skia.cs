#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Uno.UI.RuntimeTests.Helpers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using static Uno.UI.RuntimeTests.Tests.X11XdndPeer;

namespace Uno.UI.RuntimeTests.Tests;

// Drops from another X11 client into the app: the peer is the XDND source and owns XdndSelection.
[TestClass]
[PlatformCondition(ConditionMode.Include, RuntimeTestPlatforms.SkiaX11)]
public sealed class Given_X11XdndIncoming
{
	private const string Payload = "Dropped from another X client ✓";

	[TestMethod]
	[RunsOnUIThread]
	[DataRow("XdndActionCopy", DataPackageOperation.Copy, "XdndActionCopy")]
	[DataRow("XdndActionMove", DataPackageOperation.Move, "XdndActionCopy")] // a move of text completes as a copy
	public async Task When_Peer_Drops_Text(string requested, DataPackageOperation accept, string finished)
	{
		using var peer = Open();
		var target = await DropTarget.Load(accept);
		var source = peer.StartSource(Payload, SourceMode.Serve, "XdndActionCopy", "XdndActionMove");
		var (app, x, y) = Locate(peer, target.Element);

		source.Enter(app);
		source.Position(app, x, y, requested);

		// The first answer may refuse: Uno only sets the accepted operation from DragOver. The poll then accepts
		// with an unsolicited XdndStatus, without another XdndPosition.
		Assert.IsTrue(await WaitFor(peer, () => source.LastStatus is { Accepted: true }, 5000), "No accepting XdndStatus.");
		Assert.AreEqual(requested, peer.AtomName(source.LastStatus!.Action));

		source.Drop(app);

		Assert.IsTrue(await WaitFor(peer, () => source.Finished is not null, 15000), "No XdndFinished.");
		Assert.IsTrue(source.Finished!.Accepted);
		Assert.AreEqual(finished, peer.AtomName(source.Finished.Action));
		Assert.AreEqual(Payload, await target.Text.Task.WaitAsync(TimeSpan.FromSeconds(5)));
		CollectionAssert.AreEqual(new[] { "XdndFinished" }, source.Log.ToArray(), "DELETE after a drop of text.");
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Target_Refuses()
	{
		using var peer = Open();
		var target = await DropTarget.Load(DataPackageOperation.None);
		var source = peer.StartSource(Payload, SourceMode.Serve, "XdndActionCopy");
		var (app, x, y) = Locate(peer, target.Element);

		source.Enter(app);
		source.Position(app, x, y, "XdndActionCopy");
		Assert.IsTrue(await WaitFor(peer, () => source.LastStatus is not null, 5000), "No XdndStatus.");
		await WaitFor(peer, () => false, 300);
		Assert.IsTrue(source.Statuses.All(status => !status.Accepted), "A refusing target accepted.");

		source.Drop(app);

		Assert.IsTrue(await WaitFor(peer, () => source.Finished is not null, 5000), "No XdndFinished.");
		Assert.IsFalse(source.Finished!.Accepted);
		Assert.IsFalse(target.Text.Task.IsCompleted, "Drop ran on a refusing target.");
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Peer_Sends_Large_Text_Incrementally()
	{
		using var peer = Open();
		var target = await DropTarget.Load(DataPackageOperation.Copy);
		var payload = string.Concat(Enumerable.Repeat("0123456789abcdef", 300 * 1024 / 16));
		var source = peer.StartSource(payload, SourceMode.Incremental, "XdndActionCopy");
		var (app, x, y) = Locate(peer, target.Element);

		source.Enter(app);
		source.Position(app, x, y, "XdndActionCopy");
		Assert.IsTrue(await WaitFor(peer, () => source.LastStatus is { Accepted: true }, 5000), "No accepting XdndStatus.");
		source.Drop(app);

		Assert.IsTrue(await WaitFor(peer, () => source.Finished is not null, 15000), "No XdndFinished.");
		Assert.IsTrue(source.Finished!.Accepted);
		var text = await target.Text.Task.WaitAsync(TimeSpan.FromSeconds(5));
		Assert.AreEqual(payload.Length, text?.Length);
		Assert.AreEqual(payload, text);
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Peer_Never_Sends_The_Data()
	{
		using var peer = Open();
		var target = await DropTarget.Load(DataPackageOperation.Copy);
		var source = peer.StartSource(Payload, SourceMode.Silent, "XdndActionCopy");
		var (app, x, y) = Locate(peer, target.Element);

		source.Enter(app);
		source.Position(app, x, y, "XdndActionCopy");
		Assert.IsTrue(await WaitFor(peer, () => source.LastStatus is { Accepted: true }, 5000), "No accepting XdndStatus.");
		var watch = Stopwatch.StartNew();
		source.Drop(app);

		// The read gives up at its deadline instead of blocking the drop forever.
		Assert.IsTrue(await WaitFor(peer, () => source.Finished is not null, 20000), "No XdndFinished after a silent owner.");
		Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(15), $"The drop took {watch.Elapsed}.");
		Assert.IsTrue(source.Requests > 0, "The data was never requested.");
		Assert.IsFalse(source.Finished!.Accepted, "A drop whose data never arrived was reported as done.");
		Assert.AreEqual(IntPtr.Zero, source.Finished.Action);
		// GetTextAsync either returns nothing or fails: both are fine, a hang is not.
		var text = await target.Text.Task.WaitAsync(TimeSpan.FromSeconds(5)).ContinueWith(task => task.Exception is null ? task.Result : null);
		Assert.IsTrue(string.IsNullOrEmpty(text));
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Message_Comes_From_Another_Source()
	{
		using var peer = Open();
		var target = await DropTarget.Load(DataPackageOperation.Copy);
		var source = peer.StartSource(Payload, SourceMode.Serve, "XdndActionCopy");
		var stranger = peer.CreateWindow(0, 0, 1, 1, mapped: false);
		var (app, x, y) = Locate(peer, target.Element);

		source.Enter(app);
		source.Position(app, x, y, "XdndActionCopy", from: stranger);
		await WaitFor(peer, () => false, 500);
		Assert.AreEqual(0, source.Statuses.Count, "The position of another window was answered to the source.");
		Assert.AreEqual(0, peer.Unexpected.Count, $"Answered a stranger: {string.Join(", ", peer.Unexpected)}");

		source.Position(app, x, y, "XdndActionCopy");
		Assert.IsTrue(await WaitFor(peer, () => source.LastStatus is { Accepted: true }, 5000), "No accepting XdndStatus.");
		source.Leave(app);
		await WaitFor(peer, () => false, 200);
		Assert.IsFalse(target.Text.Task.IsCompleted);
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_A_Drag_Starts_While_A_Drop_Holds_Its_Deferral()
	{
		using var peer = Open();
		var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		// A failed assertion must not leave the drop holding its deferral for the next test.
		try
		{
			var target = await DropTarget.Load(DataPackageOperation.Copy, hold.Task);
			var first = peer.StartSource("First", SourceMode.Serve, "XdndActionCopy");
			var (app, x, y) = Locate(peer, target.Element);

			first.Enter(app);
			first.Position(app, x, y, "XdndActionCopy");
			Assert.IsTrue(await WaitFor(peer, () => first.LastStatus is { Accepted: true }, 5000), "No accepting XdndStatus for the first drag.");
			first.Drop(app);
			// The peer answers the read only while it is pumped.
			Assert.IsTrue(await WaitFor(peer, () => target.Text.Task.IsCompleted, 10000), "The first drop never read its data.");
			Assert.AreEqual("First", await target.Text.Task);
			Assert.IsNull(first.Finished, "The first drop finished while its handler held the deferral.");

			// The first drop's managed operation is still alive; the second drag must get operations of its own.
			var second = peer.StartSource("Second", SourceMode.Serve, "XdndActionCopy");
			second.Enter(app);
			second.Position(app, x, y, "XdndActionCopy");
			Assert.IsTrue(await WaitFor(peer, () => target.Enters >= 2, 5000), "The second drag never entered the target.");
			Assert.IsTrue(await WaitFor(peer, () => second.LastStatus is { Accepted: true }, 5000), "No accepting XdndStatus for the second drag.");
			second.Drop(app);
			Assert.IsTrue(await WaitFor(peer, () => second.Finished is not null, 15000), "No XdndFinished for the second drag.");
			Assert.IsTrue(second.Finished!.Accepted);

			hold.SetResult();
			Assert.IsTrue(await WaitFor(peer, () => first.Finished is not null, 15000), "No XdndFinished for the first drag.");
			Assert.IsTrue(first.Finished!.Accepted);
			CollectionAssert.AreEqual(new[] { "First", "Second" }, target.Texts.ToArray());
		}
		finally
		{
			hold.TrySetResult();
		}
	}


	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Source_Lists_Its_Types_In_A_Property()
	{
		using var peer = Open();
		var target = await DropTarget.Load(DataPackageOperation.Copy);
		var source = peer.StartSource(Payload, SourceMode.Serve, "XdndActionCopy");
		var (app, x, y) = Locate(peer, target.Element);

		source.EnterWithTypeList(app, "text/html", "application/x-uno-test");
		source.Position(app, x, y, "XdndActionCopy");
		Assert.IsTrue(await WaitFor(peer, () => source.LastStatus is { Accepted: true }, 5000), "No accepting XdndStatus.");
		// The list belongs to the source: every target of the drag reads it.
		Assert.AreEqual(4, peer.ReadAtoms(source.Window, "XdndTypeList", "ATOM").Length, "The target deleted the source's XdndTypeList.");

		source.Drop(app);
		Assert.IsTrue(await WaitFor(peer, () => source.Finished is not null, 15000), "No XdndFinished.");
		Assert.AreEqual(Payload, await target.Text.Task.WaitAsync(TimeSpan.FromSeconds(5)));
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_An_Enter_Uses_A_Later_Version_Then_The_Drag_Goes_On()
	{
		using var peer = Open();
		var target = await DropTarget.Load(DataPackageOperation.Copy);
		var source = peer.StartSource(Payload, SourceMode.Serve, "XdndActionCopy");
		var stranger = peer.CreateWindow(0, 0, 1, 1, mapped: false);
		var (app, x, y) = Locate(peer, target.Element);

		source.Enter(app);
		source.Position(app, x, y, "XdndActionCopy");
		Assert.IsTrue(await WaitFor(peer, () => source.LastStatus is { Accepted: true }, 5000), "No accepting XdndStatus.");

		// The app announces version 5: an XdndEnter of version 6 is not for it and must not replace the drag.
		source.Enter(app, from: stranger, version: 6);
		var statuses = source.Statuses.Count;
		source.Position(app, x, y, "XdndActionCopy");
		Assert.IsTrue(await WaitFor(peer, () => source.Statuses.Count > statuses, 5000), "The drag was replaced by an XdndEnter of version 6.");

		source.Drop(app);
		Assert.IsTrue(await WaitFor(peer, () => source.Finished is not null, 15000), "No XdndFinished.");
		Assert.AreEqual(Payload, await target.Text.Task.WaitAsync(TimeSpan.FromSeconds(5)));
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Source_Uses_Version_4_Then_XdndFinished_Has_No_Version_5_Fields()
	{
		using var peer = Open();
		var target = await DropTarget.Load(DataPackageOperation.Copy);
		var source = peer.StartSource(Payload, SourceMode.Serve, "XdndActionCopy");
		var (app, x, y) = Locate(peer, target.Element);

		source.Enter(app, version: 4);
		source.Position(app, x, y, "XdndActionCopy");
		Assert.IsTrue(await WaitFor(peer, () => source.LastStatus is { Accepted: true }, 5000), "No accepting XdndStatus.");
		source.Drop(app);

		Assert.IsTrue(await WaitFor(peer, () => source.Finished is not null, 15000), "No XdndFinished.");
		Assert.AreEqual(Payload, await target.Text.Task.WaitAsync(TimeSpan.FromSeconds(5)));
		// data.l[1] bit 0 and data.l[2] were added in version 5.
		Assert.IsFalse(source.Finished!.Accepted, "Version 4 XdndFinished carries no success bit.");
		Assert.AreEqual(IntPtr.Zero, source.Finished.Action, "Version 4 XdndFinished carries no action.");
	}

	[TestMethod]
	[RunsOnUIThread]
	[DataRow(false)]
	[DataRow(true)] // the source also offers files, yet the handler only takes the text
	public async Task When_A_Version_4_Source_Asks_To_Move_Text_Then_Only_A_Copy_Is_Accepted(bool withFiles)
	{
		using var peer = Open();
		var target = await DropTarget.Load(DataPackageOperation.Copy | DataPackageOperation.Move);
		var source = peer.StartSource(Payload, SourceMode.Serve, "XdndActionCopy", "XdndActionMove");
		if (withFiles)
		{
			source.UriList = "file:///tmp/uno-xdnd-test.txt\r\n";
		}
		var (app, x, y) = Locate(peer, target.Element);

		// Before version 5, XdndFinished can't report a failed DELETE: the source would take any finish after a Move
		// status as a completed move.
		source.Enter(app, version: 4);
		source.Position(app, x, y, "XdndActionMove");
		Assert.IsTrue(await WaitFor(peer, () => source.LastStatus is { Accepted: true }, 5000), "No accepting XdndStatus.");
		Assert.AreEqual("XdndActionCopy", peer.AtomName(source.LastStatus!.Action), "A version 4 source was offered a move of text.");
		source.Drop(app);

		Assert.IsTrue(await WaitFor(peer, () => source.Finished is not null, 15000), "No XdndFinished.");
		Assert.AreEqual(Payload, await target.Text.Task.WaitAsync(TimeSpan.FromSeconds(5)));
		CollectionAssert.AreEqual(new[] { "XdndFinished" }, source.Log.ToArray(), "DELETE after a copy.");
		// The handler could not move either: no Move was requested, allowed or carried into Drop.
		Assert.AreEqual(DataPackageOperation.Copy, target.SeenRequested, "The handler saw a requested move.");
		Assert.AreEqual(DataPackageOperation.None, target.SeenAllowed & DataPackageOperation.Move, "The handler was allowed to move.");
		Assert.AreEqual(DataPackageOperation.None, target.SeenAccepted & DataPackageOperation.Move, "A move was carried into Drop.");
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_A_Move_Reads_Nothing_Then_It_Completes_As_A_Copy()
	{
		using var peer = Open();
		// DragOver accepts a move and Drop keeps it, but the drop never takes the data.
		var target = await DropTarget.Load(DataPackageOperation.Move, readText: false);
		var source = peer.StartSource(Payload, SourceMode.Serve, "XdndActionCopy", "XdndActionMove");
		var (app, x, y) = Locate(peer, target.Element);

		source.Enter(app);
		source.Position(app, x, y, "XdndActionMove");
		Assert.IsTrue(await WaitFor(peer, () => source.LastStatus is { Accepted: true }, 5000), "No accepting XdndStatus.");
		source.Drop(app);

		Assert.IsTrue(await WaitFor(peer, () => source.Finished is not null, 15000), "No XdndFinished.");
		CollectionAssert.AreEqual(new[] { "XdndFinished" }, source.Log.ToArray(), "DELETE for data the drop never read.");
		Assert.AreNotEqual("XdndActionMove", peer.AtomName(source.Finished!.Action), "A move that read nothing was reported.");
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Files_Are_Previewed_And_Text_Is_Moved_Then_It_Completes_As_A_Copy()
	{
		using var peer = Open();
		// DragOver previews the file list; the drop then reads and moves only the text.
		var target = await DropTarget.Load(DataPackageOperation.Move, previewFiles: true);
		var source = peer.StartSource(Payload, SourceMode.Serve, "XdndActionCopy", "XdndActionMove");
		source.UriList = "file:///tmp/uno-xdnd-test.txt\r\n";
		var (app, x, y) = Locate(peer, target.Element);

		source.Enter(app);
		source.Position(app, x, y, "XdndActionMove");
		Assert.IsTrue(await WaitFor(peer, () => source.LastStatus is { Accepted: true }, 5000), "No accepting XdndStatus.");
		source.Position(app, x + 1, y, "XdndActionMove");
		Assert.IsTrue(await WaitFor(peer, () => source.Log.Contains("text/uri-list"), 5000), "DragOver did not preview the file list.");
		source.Drop(app);

		Assert.IsTrue(await WaitFor(peer, () => source.Finished is not null, 15000), "No XdndFinished.");
		Assert.AreEqual(Payload, await target.Text.Task.WaitAsync(TimeSpan.FromSeconds(5)));
		CollectionAssert.AreEqual(new[] { "text/uri-list", "XdndFinished" }, source.Log.ToArray(), "DELETE after a move of text.");
		Assert.AreEqual("XdndActionCopy", peer.AtomName(source.Finished!.Action), "The file-list preview made a move of text count as a move of files.");
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_The_Handler_Moves_After_Accepting_A_Copy_Then_No_Delete_Is_Asked()
	{
		using var peer = Open();
		// DragOver accepts a copy, Drop then reports a move.
		var target = await DropTarget.Load(DataPackageOperation.Copy, acceptOnDrop: DataPackageOperation.Move);
		var source = peer.StartSource(Payload, SourceMode.Serve, "XdndActionCopy", "XdndActionMove");
		var (app, x, y) = Locate(peer, target.Element);

		source.Enter(app);
		source.Position(app, x, y, "XdndActionMove");
		Assert.IsTrue(await WaitFor(peer, () => source.LastStatus is { Accepted: true }, 5000), "No accepting XdndStatus.");
		Assert.AreEqual("XdndActionCopy", peer.AtomName(source.LastStatus!.Action));
		source.Drop(app);

		Assert.IsTrue(await WaitFor(peer, () => source.Finished is not null, 15000), "No XdndFinished.");
		Assert.AreEqual(Payload, await target.Text.Task.WaitAsync(TimeSpan.FromSeconds(5)));
		CollectionAssert.AreEqual(new[] { "XdndFinished" }, source.Log.ToArray(), "DELETE after the user saw a copy.");
		Assert.IsTrue(source.Finished!.Accepted);
		Assert.AreEqual("XdndActionCopy", peer.AtomName(source.Finished.Action));
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Text_Is_Moved_From_A_Source_That_Also_Offers_Files_Then_It_Completes_As_A_Copy()
	{
		using var peer = Open();
		// The handler only reads the text: the move is of generic data, whatever else the source offered, and is not deleted.
		var target = await DropTarget.Load(DataPackageOperation.Move);
		var source = peer.StartSource(Payload, SourceMode.Serve, "XdndActionCopy", "XdndActionMove");
		source.UriList = "file:///tmp/uno-xdnd-test.txt\r\n";
		var (app, x, y) = Locate(peer, target.Element);

		source.Enter(app);
		source.Position(app, x, y, "XdndActionMove");
		Assert.IsTrue(await WaitFor(peer, () => source.LastStatus is { Accepted: true }, 5000), "No accepting XdndStatus.");
		source.Drop(app);

		Assert.IsTrue(await WaitFor(peer, () => source.Finished is not null, 15000), "No XdndFinished.");
		Assert.AreEqual(Payload, await target.Text.Task.WaitAsync(TimeSpan.FromSeconds(5)));
		CollectionAssert.AreEqual(new[] { "XdndFinished" }, source.Log.ToArray(), "DELETE after a move of text.");
		Assert.IsTrue(source.Finished!.Accepted);
		Assert.AreEqual("XdndActionCopy", peer.AtomName(source.Finished.Action), "Offered files made a move of text count as a move of files.");
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Text_Is_Moved_Then_It_Completes_As_A_Copy_Without_Delete()
	{
		using var peer = Open();
		var target = await DropTarget.Load(DataPackageOperation.Move);
		var source = peer.StartSource(Payload, SourceMode.Serve, "XdndActionCopy", "XdndActionMove");
		var (app, x, y) = Locate(peer, target.Element);

		source.Enter(app);
		source.Position(app, x, y, "XdndActionMove");
		Assert.IsTrue(await WaitFor(peer, () => source.LastStatus is { Accepted: true }, 5000), "No accepting XdndStatus.");
		source.Drop(app);

		Assert.IsTrue(await WaitFor(peer, () => source.Finished is not null, 15000), "No XdndFinished.");
		Assert.AreEqual(Payload, await target.Text.Task.WaitAsync(TimeSpan.FromSeconds(5)));
		Assert.IsTrue(source.Finished!.Accepted);
		Assert.AreEqual("XdndActionCopy", peer.AtomName(source.Finished.Action));
		CollectionAssert.AreEqual(new[] { "XdndFinished" }, source.Log.ToArray(), "DELETE after a move of text.");
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Text_Is_Previewed_In_The_DragOver_After_The_Drop_Then_It_Completes_As_A_Copy()
	{
		using var peer = Open();
		// Every DragOver reads the text, the one Uno raises after the drop included. The Drop handler takes nothing and
		// holds its deferral until that read returned, so the read is done while the drop is still running.
		var hold = new TaskCompletionSource();
		var target = await DropTarget.Load(DataPackageOperation.Move, hold: hold.Task, readText: false, previewText: true);
		var source = peer.StartSource(Payload, SourceMode.Serve, "XdndActionCopy", "XdndActionMove");
		var (app, x, y) = Locate(peer, target.Element);

		source.Enter(app);
		source.Position(app, x, y, "XdndActionMove");
		Assert.IsTrue(await WaitFor(peer, () => source.LastStatus is { Accepted: true }, 5000), "No accepting XdndStatus.");
		target.DropSent = true;
		source.Drop(app);
		Assert.IsTrue(await WaitFor(peer, () => target.DropStarted.Task.IsCompleted, 5000), "The Drop handler did not run.");
		await WaitFor(peer, () => false, 500); // the peer serves the preview read meanwhile
		hold.TrySetResult();

		Assert.IsTrue(await WaitFor(peer, () => source.Finished is not null, 15000), "No XdndFinished.");
		Assert.IsTrue(target.TextPreviewsAfterDrop > 0, "No DragOver read the text after the drop.");
		CollectionAssert.AreEqual(new[] { "XdndFinished" }, source.Log.ToArray(), "A DragOver preview made the source delete its data.");
		Assert.AreNotEqual("XdndActionMove", peer.AtomName(source.Finished!.Action));
	}

	internal static X11XdndPeer Open()
	{
		X11XdndPeer? peer;
		try
		{
			peer = X11XdndPeer.TryOpen();
		}
		catch (DllNotFoundException error)
		{
			Assert.Inconclusive($"libX11 or libXtst is missing: {error.Message}");
			throw;
		}
		if (peer is null)
		{
			Assert.Inconclusive("No X server for a second client.");
		}
		return peer!;
	}

	internal static (IntPtr App, int X, int Y) Locate(X11XdndPeer peer, FrameworkElement element)
	{
		var app = peer.FindAppWindow();
		Assert.AreNotEqual(IntPtr.Zero, app, "The app has no XdndAware window.");
		var center = element.TransformToVisual(null).TransformPoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
		var scale = element.XamlRoot!.RasterizationScale;
		var (x, y) = peer.ToRoot(app, (int)Math.Round(center.X * scale), (int)Math.Round(center.Y * scale));
		return (app, x, y);
	}

	internal static async Task<bool> WaitFor(X11XdndPeer peer, Func<bool> condition, int timeoutMs)
	{
		var watch = Stopwatch.StartNew();
		while (watch.ElapsedMilliseconds < timeoutMs)
		{
			peer.Pump();
			if (condition())
			{
				return true;
			}
			await Task.Delay(10);
		}
		peer.Pump();
		return condition();
	}

	internal sealed class DropTarget
	{
		private int _drops;
		private bool _previewed;
		// Set by a test as it sends XdndDrop.
		public bool DropSent { get; set; }

		// DragOver text previews made once the test sent XdndDrop.
		public int TextPreviewsAfterDrop { get; private set; }

		// What the first drop's handler saw.
		public DataPackageOperation SeenAllowed { get; private set; }
		public DataPackageOperation SeenRequested { get; private set; }
		public DataPackageOperation SeenAccepted { get; private set; }

		public Border Element { get; } = new()
		{
			Width = 240,
			Height = 240,
			Background = new SolidColorBrush(Colors.SteelBlue),
			AllowDrop = true,
		};

		// The text of the first drop.
		public TaskCompletionSource<string?> Text { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public TaskCompletionSource DropStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		// Set just before a drop asks for its text.
		public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public List<string?> Texts { get; } = new();

		public int Enters { get; private set; }

		/// <param name="hold">When set, the first drop keeps its deferral until it completes.</param>
		/// <param name="readAfterHold">The first drop reads its data only once <paramref name="hold"/> completed.</param>
		/// <param name="acceptOnDrop">When set, Drop reports this operation instead of <paramref name="accept"/>.</param>
		/// <param name="readText">When false, the drop reads nothing.</param>
		/// <param name="previewFiles">DragOver reads the file list once, as a preview.</param>
		/// <param name="previewText">Every DragOver reads the text, as a preview.</param>
		public static async Task<DropTarget> Load(DataPackageOperation accept, Task? hold = null, bool readAfterHold = false, DataPackageOperation? acceptOnDrop = null,
			bool readText = true, bool previewFiles = false, bool previewText = false)
		{
			var target = new DropTarget();
			// Like a handler that honours what the drag allows.
			target.Element.DragEnter += (_, e) =>
			{
				target.Enters++;
				e.AcceptedOperation = accept & e.AllowedOperations;
			};
			target.Element.DragOver += (_, e) =>
			{
				e.AcceptedOperation = accept & e.AllowedOperations;
				if (previewFiles && !target._previewed && e.DataView.Contains(StandardDataFormats.StorageItems))
				{
					target._previewed = true;
					_ = e.DataView.GetStorageItemsAsync().AsTask();
				}
				if (previewText && e.DataView.Contains(StandardDataFormats.Text))
				{
					if (target.DropSent)
					{
						target.TextPreviewsAfterDrop++; // the DragOver Uno raises once the drop arrived
					}
					_ = e.DataView.GetTextAsync().AsTask();
				}
			};
			target.Element.Drop += async (_, e) =>
			{
				target.SeenAllowed = e.AllowedOperations;
				target.SeenRequested = e.DataView.RequestedOperation;
				target.SeenAccepted = e.AcceptedOperation;
				if (acceptOnDrop is { } onDrop)
				{
					e.AcceptedOperation = onDrop;
				}
				var deferral = e.GetDeferral();
				var held = ++target._drops == 1 ? hold : null;
				var view = e.DataView;
				try
				{
					target.DropStarted.TrySetResult();
					if (held is not null && readAfterHold)
					{
						await held;
					}
					try
					{
						target.ReadStarted.TrySetResult();
						var text = readText && view.Contains(StandardDataFormats.Text) ? await view.GetTextAsync() : null;
						target.Texts.Add(text);
						target.Text.TrySetResult(text);
					}
					catch (Exception error)
					{
						target.Texts.Add(null);
						target.Text.TrySetException(error);
					}
					if (held is not null && !readAfterHold)
					{
						await held;
					}
				}
				finally
				{
					deferral.Complete();
				}
			};
			await UITestHelper.Load(target.Element);
			return target;
		}
	}
}
