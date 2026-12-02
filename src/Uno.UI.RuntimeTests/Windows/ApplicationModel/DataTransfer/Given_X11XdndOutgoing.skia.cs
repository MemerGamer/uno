#nullable enable

using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Uno.UI.RuntimeTests.Helpers;
using Windows.ApplicationModel.DataTransfer;
using static Uno.UI.RuntimeTests.Tests.Given_X11XdndIncoming;
using static Uno.UI.RuntimeTests.Tests.X11XdndPeer;

namespace Uno.UI.RuntimeTests.Tests;

// Drags from the app to another X11 client: the peer is an XDND target window, the pointer is driven through XTest.
[TestClass]
[PlatformCondition(ConditionMode.Include, RuntimeTestPlatforms.SkiaX11)]
public sealed class Given_X11XdndOutgoing
{
	private const string Payload = "Dragged to another X client ✓";

	[TestMethod]
	[RunsOnUIThread]
	[DataRow("XdndActionCopy", false, DataPackageOperation.Copy)]
	[DataRow("XdndActionMove", true, DataPackageOperation.Move)] // Shift asks for a move
	public async Task When_Dropped_On_Peer(string action, bool shift, DataPackageOperation expected)
	{
		await using var peer = Open();
		var source = await DragSource.Load(Payload);
		var target = await DragOnto(peer, source, TargetMode.Accept, action, shift);

		Assert.IsTrue(await WaitFor(peer, () => target.Positions > 0, 5000), "The peer got no XdndPosition.");
		Assert.AreEqual(action, target.RequestedActions[^1], "The source requested another action.");
		peer.Button(down: false);

		Assert.IsTrue(await WaitFor(peer, () => target.SentFinished, 10000), "The peer got no XdndDrop or could not read the data.");
		Assert.AreEqual(Payload, target.Text);
		Assert.AreEqual(expected, await ResultOf(peer, source));

		// The source gives XdndSelection up shortly after XdndFinished.
		Assert.IsTrue(await WaitFor(peer, () => peer.SelectionOwner("XdndSelection") == IntPtr.Zero, 10000), "The source kept XdndSelection.");
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Large_Text_Is_Dropped_On_Peer()
	{
		await using var peer = Open();
		var payload = string.Concat(Enumerable.Repeat("fedcba9876543210", 200 * 1024 / 16));
		var source = await DragSource.Load(payload);
		var target = await DragOnto(peer, source, TargetMode.Accept);

		Assert.IsTrue(await WaitFor(peer, () => target.Positions > 0, 5000), "The peer got no XdndPosition.");
		peer.Button(down: false);

		Assert.IsTrue(await WaitFor(peer, () => target.SentFinished, 15000), "The peer could not read the INCR transfer.");
		Assert.AreEqual(payload.Length, target.Text?.Length);
		Assert.AreEqual(payload, target.Text);
		Assert.AreEqual(DataPackageOperation.Copy, await ResultOf(peer, source));
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Peer_Refuses()
	{
		await using var peer = Open();
		var source = await DragSource.Load(Payload);
		var target = await DragOnto(peer, source, TargetMode.Reject);

		Assert.IsTrue(await WaitFor(peer, () => target.Positions > 0, 5000), "The peer got no XdndPosition.");
		peer.Button(down: false);

		Assert.AreEqual(DataPackageOperation.None, await ResultOf(peer, source));
		Assert.IsTrue(await WaitFor(peer, () => target.Leaves > 0, 2000), "No XdndLeave after a refused drag.");
		Assert.IsFalse(target.Dropped);
		Assert.IsTrue(await WaitFor(peer, () => peer.SelectionOwner("XdndSelection") == IntPtr.Zero, 2000), "A cancelled drag kept XdndSelection.");
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Peer_Never_Answers()
	{
		await using var peer = Open();
		var source = await DragSource.Load(Payload);
		var target = await DragOnto(peer, source, TargetMode.Silent);

		Assert.IsTrue(await WaitFor(peer, () => target.Positions > 0, 5000), "The peer got no XdndPosition.");
		peer.Button(down: false);

		// Without an answer the release cannot drop: the source leaves.
		Assert.AreEqual(DataPackageOperation.None, await ResultOf(peer, source));
		Assert.IsTrue(await WaitFor(peer, () => target.Leaves > 0, 2000), "No XdndLeave.");
		Assert.IsFalse(target.Dropped);
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Escape_Is_Pressed()
	{
		await using var peer = Open();
		var source = await DragSource.Load(Payload);
		var target = await DragOnto(peer, source, TargetMode.Accept);

		Assert.IsTrue(await WaitFor(peer, () => target.Positions > 0, 5000), "The peer got no XdndPosition.");
		peer.PressEscape();

		Assert.AreEqual(DataPackageOperation.None, await ResultOf(peer, source));
		Assert.IsTrue(await WaitFor(peer, () => target.Leaves > 0, 2000), "No XdndLeave after Escape.");
		peer.Button(down: false);
		await WaitFor(peer, () => false, 300);
		Assert.IsFalse(target.Dropped, "Released after Escape, yet dropped.");
		Assert.IsTrue(await WaitFor(peer, () => peer.SelectionOwner("XdndSelection") == IntPtr.Zero, 2000), "A cancelled drag kept XdndSelection.");
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Peer_Accepts_After_The_Pointer_Stopped()
	{
		await using var peer = Open();
		var source = await DragSource.Load(Payload);
		var target = await DragOnto(peer, source, TargetMode.RejectThenAcceptUnsolicited);

		Assert.IsTrue(await WaitFor(peer, () => target.Positions > 0, 5000), "The peer got no XdndPosition.");
		// Let the positions settle, then change the answer without a new XdndPosition.
		await WaitFor(peer, () => Environment.TickCount64 - target.LastPositionTick > 300, 3000);
		target.AcceptUnsolicited();
		await WaitFor(peer, () => false, 200);
		peer.Button(down: false);

		Assert.IsTrue(await WaitFor(peer, () => target.SentFinished, 10000), "The unsolicited XdndStatus was ignored: no drop.");
		Assert.AreEqual(Payload, target.Text);
		Assert.AreEqual(DataPackageOperation.Copy, await ResultOf(peer, source));
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Peer_Answers_A_Copy_With_Move()
	{
		await using var peer = Open();
		var source = await DragSource.Load(Payload);
		// No modifier: the source asks for a copy, and the peer claims a move it was not offered.
		var target = await DragOnto(peer, source, TargetMode.Accept, "XdndActionMove");

		Assert.IsTrue(await WaitFor(peer, () => target.Positions > 0, 5000), "The peer got no XdndPosition.");
		Assert.AreEqual("XdndActionCopy", target.RequestedActions[^1]);
		peer.Button(down: false);

		Assert.AreEqual(DataPackageOperation.None, await ResultOf(peer, source), "A move answering a copy request was taken.");
		Assert.IsTrue(await WaitFor(peer, () => target.Leaves > 0, 2000), "No XdndLeave after an invalid answer.");
		Assert.IsFalse(target.Dropped);
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Peer_Asks_To_Delete_Moved_Text()
	{
		await using var peer = Open();
		var source = await DragSource.Load(Payload);
		var target = await DragOnto(peer, source, TargetMode.Accept, "XdndActionMove", shift: true);
		// Like targets that convert DELETE after a move of generic data and only then finish, here even when TARGETS
		// does not list it.
		target.RequireDelete = true;
		target.AskDeleteAnyway = true;

		Assert.IsTrue(await WaitFor(peer, () => target.Positions > 0, 5000), "The peer got no XdndPosition.");
		peer.Button(down: false);

		Assert.IsTrue(await WaitFor(peer, () => target.SentFinished, 10000), "The peer got no XdndDrop or no answer to DELETE.");
		Assert.AreEqual(Payload, target.Text);
		// Uno can't confirm that the app deleted its data, so it never claims to have.
		Assert.IsFalse(target.DeleteAdvertised, "TARGETS listed DELETE.");
		Assert.IsFalse(target.Deleted, "DELETE was confirmed without the app's deletion.");
		Assert.AreEqual(DataPackageOperation.None, await ResultOf(peer, source), "A move whose DELETE was refused completed.");
		Assert.IsFalse(source.MovedDataDeleted, "The app was told to delete data the target did not move.");
		await WaitFor(peer, () => false, 300);
		Assert.AreEqual(1, source.Completions, "DropCompleted was not raised exactly once.");
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Peer_Copies_Then_Delete_Is_Not_Offered()
	{
		await using var peer = Open();
		var source = await DragSource.Load(Payload);
		var target = await DragOnto(peer, source, TargetMode.Accept);
		// A target that looks for DELETE after a drop: it finds none and keeps a copy.
		target.RequireDelete = true;

		Assert.IsTrue(await WaitFor(peer, () => target.Positions > 0, 5000), "The peer got no XdndPosition.");
		peer.Button(down: false);

		Assert.IsTrue(await WaitFor(peer, () => target.SentFinished, 10000), "The peer got no XdndDrop or could not read TARGETS.");
		Assert.AreEqual(Payload, target.Text);
		Assert.IsFalse(target.DeleteAdvertised, "TARGETS listed DELETE after a copy.");
		Assert.AreEqual(DataPackageOperation.Copy, await ResultOf(peer, source));
		Assert.IsFalse(source.MovedDataDeleted);
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Peer_Answers_With_An_Unknown_Action()
	{
		await using var peer = Open();
		var source = await DragSource.Load(Payload);
		// An accepting status whose action atom is no XDND action.
		var target = await DragOnto(peer, source, TargetMode.Accept, "XdndActionUnoUnknown");

		Assert.IsTrue(await WaitFor(peer, () => target.Positions > 0, 5000), "The peer got no XdndPosition.");
		peer.Button(down: false);

		Assert.AreEqual(DataPackageOperation.None, await ResultOf(peer, source), "An unknown action was taken as a known one.");
		Assert.IsTrue(await WaitFor(peer, () => target.Leaves > 0, 2000), "No XdndLeave after an unknown action.");
		Assert.IsFalse(target.Dropped);
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_Peer_Finishes_With_An_Unknown_Action()
	{
		await using var peer = Open();
		var source = await DragSource.Load(Payload);
		var target = await DragOnto(peer, source, TargetMode.Accept);
		// The status accepts a copy; the successful XdndFinished then names an atom that is no XDND action.
		target.FinishAction = "XdndActionUnoUnknown";

		Assert.IsTrue(await WaitFor(peer, () => target.Positions > 0, 5000), "The peer got no XdndPosition.");
		peer.Button(down: false);

		Assert.IsTrue(await WaitFor(peer, () => target.SentFinished, 10000), "The peer got no XdndDrop or could not read the data.");
		Assert.AreEqual(DataPackageOperation.None, await ResultOf(peer, source), "A finish with an unknown action counted as a success.");
	}

	[TestMethod]
	[RunsOnUIThread]
	[DataRow("XdndActionMove")] // claims a move, deletion then fails: before version 5 the status action would count
	[DataRow("XdndActionCopy")]
	public async Task When_A_Version_4_Peer_Is_Asked_To_Move(string action)
	{
		await using var peer = Open();
		var source = await DragSource.Load(Payload);
		var target = await DragOnto(peer, source, TargetMode.Accept, action, shift: true, version: 4);
		// A target that moves generic data: DELETE is refused, so it finishes with a failure, which version 4 can't say.
		target.RequireDelete = true;
		target.AskDeleteAnyway = true;

		Assert.IsTrue(await WaitFor(peer, () => target.Positions > 0, 5000), "The peer got no XdndPosition.");
		Assert.AreEqual("XdndActionCopy", target.RequestedActions[^1], "A version 4 target was asked to move.");
		peer.Button(down: false);

		var result = await ResultOf(peer, source);
		Assert.AreNotEqual(DataPackageOperation.Move, result, "A version 4 target completed a move.");
		Assert.IsFalse(source.MovedDataDeleted, "The app was told to delete data a version 4 target may not have taken.");
		if (action == "XdndActionCopy")
		{
			Assert.AreEqual(DataPackageOperation.Copy, result);
			Assert.AreEqual(Payload, target.Text);
		}
		else
		{
			Assert.AreEqual(DataPackageOperation.None, result, "A move answering a copy request was taken.");
			Assert.IsFalse(target.Dropped);
		}
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_The_Peer_Is_Disposed_Right_After_The_Release()
	{
		var peer = Open();
		DragSource source;
		try
		{
			source = await DragSource.Load(Payload);
			var target = await DragOnto(peer, source, TargetMode.Accept);
			Assert.IsTrue(await WaitFor(peer, () => target.Positions > 0, 5000), "The peer got no XdndPosition.");
			peer.Button(down: false);
			Assert.IsFalse(target.Dropped, "The drop was processed before the teardown.");
		}
		finally
		{
			// The XdndDrop is still queued: the cleanup must end the drag, not only a drop the target already saw.
			await peer.DisposeAsync();
		}

		var completed = await Task.WhenAny(source.Result.Task, Task.Delay(10000));
		Assert.AreSame(source.Result.Task, completed, "The drag was left waiting for XdndFinished.");
		Assert.AreNotEqual(DataPackageOperation.Move, await source.Result.Task);
		await using var fresh = Open();
		Assert.AreEqual(IntPtr.Zero, fresh.SelectionOwner("XdndSelection"), "The disposed attempt's drag still holds XdndSelection.");
	}

	[TestMethod]
	[RunsOnUIThread]
	public async Task When_A_Failed_Drop_Is_Torn_Down_Then_XdndFinished_Is_Sent_Once()
	{
		var peer = Open();
		DragSource source;
		TargetRole target;
		try
		{
			source = await DragSource.Load(Payload);
			target = await DragOnto(peer, source, TargetMode.Accept);
			Assert.IsTrue(await WaitFor(peer, () => target.Positions > 0, 5000), "The peer got no XdndPosition.");
			peer.Button(down: false);
			// The drop fails as soon as it arrives, before its data comes back; the teardown then pumps the late reply.
			Assert.IsTrue(await WaitFor(peer, () =>
			{
				if (target.Dropped)
				{
					target.FailPendingDrop();
				}
				return target.SentFinished;
			}, 10000), "The peer got no XdndDrop.");
		}
		finally
		{
			await peer.DisposeAsync();
		}

		Assert.AreEqual(1, target.FinishedCount, "XdndFinished was sent more than once for one drop.");
		var completed = await Task.WhenAny(source.Result.Task, Task.Delay(10000));
		Assert.AreSame(source.Result.Task, completed, "DropCompleted was not raised.");
		Assert.AreEqual(DataPackageOperation.None, await source.Result.Task, "A failed drop completed.");
	}

	// Waits for DropCompleted while pumping the peer: a target that is not pumped never reads the data or finishes, and
	// a drag left waiting for XdndFinished would keep the next test's drag from starting.
	private static async Task<DataPackageOperation> ResultOf(X11XdndPeer peer, DragSource source, int timeoutMs = 10000)
	{
		if (!await WaitFor(peer, () => source.Result.Task.IsCompleted, timeoutMs))
		{
			peer.PressEscape(); // ends a drag that never dropped
			Assert.Fail("DropCompleted was not raised.");
		}
		return await source.Result.Task;
	}

	// Presses on the source element and moves onto a peer target window next to it, button still held.
	private static async Task<TargetRole> DragOnto(X11XdndPeer peer, DragSource source, TargetMode mode, string action = "XdndActionCopy", bool shift = false, int version = 5)
	{
		var (_, startX, startY) = Locate(peer, source.Element);
		var (screenWidth, screenHeight) = peer.ScreenSize;
		const int Size = 200;
		var targetX = startX + 150 + Size <= screenWidth ? startX + 150 : Math.Max(0, startX - 150 - Size);
		var targetY = Math.Clamp(startY - Size / 2, 0, Math.Max(0, screenHeight - Size));
		await Drain(peer);
		var target = peer.StartTarget(targetX, targetY, Size, Size, mode, action, version);
		// Let the window map and the previous test's pointer state settle before pressing: a press that lands too early
		// misses the source element and no drag starts.
		await UITestHelper.WaitForIdle();
		await WaitFor(peer, () => false, 300);
		var before = peer.SelectionOwner("XdndSelection");

		peer.Move(startX, startY);
		await WaitFor(peer, () => false, 100);
		if (shift)
		{
			peer.Shift(down: true);
			await WaitFor(peer, () => false, 50);
		}
		peer.Button(down: true);
		await WaitFor(peer, () => false, 100);

		var endX = targetX + Size / 2;
		var endY = targetY + Size / 2;
		const int Steps = 20;
		for (var i = 1; i <= Steps; i++)
		{
			peer.Move(startX + (endX - startX) * i / Steps, startY + (endY - startY) * i / Steps);
			await WaitFor(peer, () => false, 30);
			if (i == 3)
			{
				// The native drag follows the pointer only once it grabbed it and took XdndSelection; motion before that
				// is Uno's alone. Wait for it near the source, so the motion onto the target reaches the native drag.
				Assert.IsTrue(await WaitFor(peer, () => source.Started, 3000), "DragStarting was not raised.");
				Assert.IsTrue(await WaitFor(peer, () => peer.SelectionOwner("XdndSelection") is var owner && owner != IntPtr.Zero && owner != before, 5000),
					"The native drag never took XdndSelection.");
				peer.DragOwner = peer.SelectionOwner("XdndSelection");
			}
		}
		// Small moves over the target until it hears from the source: XDND sources send a position per motion.
		for (var i = 0; i < 3 || (target.Positions == 0 && i < 40); i++)
		{
			peer.Move(endX + i % 3, endY);
			await WaitFor(peer, () => false, 50);
		}
		return target;
	}

	// The selection a finished drag keeps for late reads is waited out, so each attempt starts a drag of its own. A
	// failed attempt cancels or finishes its drag when its peer is disposed (X11XdndPeer.DisposeAsync).
	private static async Task Drain(X11XdndPeer peer)
	{
		Assert.IsTrue(await WaitFor(peer, () => peer.SelectionOwner("XdndSelection") == IntPtr.Zero, 8000),
			"An earlier drag still holds XdndSelection.");
	}

	private sealed class DragSource
	{
		public Border Element { get; } = new()
		{
			Width = 80,
			Height = 80,
			Background = new SolidColorBrush(Colors.OrangeRed),
			CanDrag = true,
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Top,
			Margin = new Thickness(40),
		};

		public bool Started { get; private set; }

		public TaskCompletionSource<DataPackageOperation> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public int Completions { get; private set; }

		/// <summary>Set by DropCompleted(Move), where the app deletes the data it moved.</summary>
		public bool MovedDataDeleted { get; private set; }

		public static async Task<DragSource> Load(string text)
		{
			var source = new DragSource();
			source.Element.DragStarting += (_, e) =>
			{
				source.Started = true;
				e.Data.SetText(text);
				e.AllowedOperations = DataPackageOperation.Copy | DataPackageOperation.Move;
			};
			source.Element.DropCompleted += (_, e) =>
			{
				source.Completions++;
				if (e.DropResult == DataPackageOperation.Move)
				{
					source.MovedDataDeleted = true;
				}
				source.Result.TrySetResult(e.DropResult);
			};
			var root = new Grid { Width = 400, Height = 300, Background = new SolidColorBrush(Colors.White) };
			root.Children.Add(source.Element);
			await UITestHelper.Load(root);
			return source;
		}
	}
}
