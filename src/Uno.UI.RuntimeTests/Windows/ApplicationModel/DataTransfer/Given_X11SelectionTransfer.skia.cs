#nullable enable

using System;
using System.Linq;
using Uno.UI.Runtime.X11;

namespace Uno.UI.RuntimeTests.Tests;

// The bookkeeping of X11 selection reads, linked into this project: it runs on every Skia host.
[TestClass]
public sealed class Given_X11SelectionTransfer
{
	[TestMethod]
	public void When_Reply_Matches_Request()
	{
		var transfer = new X11SelectionTransfer(requestor: 10, selection: 20, target: 30, property: 40, maxBytes: 100);

		Assert.IsTrue(transfer.IsReply(10, 20, 30, 40));
		Assert.IsTrue(transfer.IsReply(10, 20, 30, IntPtr.Zero), "A refusal names property None.");
		Assert.IsFalse(transfer.IsReply(10, 20, 30, 41), "A late reply to an earlier request names another property.");
		Assert.IsFalse(transfer.IsReply(11, 20, 30, 40), "A reply to another requestor.");
		Assert.IsFalse(transfer.IsReply(10, 21, 30, 40), "A reply for another selection.");
		Assert.IsFalse(transfer.IsReply(10, 20, 31, 40), "A reply for another target.");
		Assert.IsTrue(X11SelectionTransfer.IsRefusal(IntPtr.Zero));
	}

	[TestMethod]
	public void When_Another_Client_Takes_The_Selection_During_The_Owner_Check()
	{
		var transfer = new X11SelectionTransfer(requestor: 10, selection: 20, target: 30, property: 40, maxBytes: 100);
		var server = new RacingServer(owner: 100, other: 200);

		Assert.IsTrue(transfer.ConvertIfOwned(server, expectedOwner: 100, time: 0, () => true));

		Assert.AreEqual((IntPtr?)100, server.ConvertedFor, "The conversion went to the client that took the selection after the owner check.");
		Assert.AreEqual((IntPtr)200, server.Owner, "The other client's request was lost instead of delayed.");
	}

	[TestMethod]
	public void When_The_Expected_Owner_Lost_The_Selection()
	{
		var transfer = new X11SelectionTransfer(10, 20, 30, 40, maxBytes: 100);
		var server = new RacingServer(owner: 200, other: 200);

		Assert.IsFalse(transfer.ConvertIfOwned(server, expectedOwner: 100, time: 0, () => true));
		Assert.IsNull(server.ConvertedFor);
		Assert.IsFalse(server.Grabbed, "The server stayed grabbed.");
	}

	[TestMethod]
	public void When_A_Read_Is_Not_Bound_To_An_Owner()
	{
		var transfer = new X11SelectionTransfer(10, 20, 30, 40, maxBytes: 100);
		var server = new RacingServer(owner: 100, other: 200);

		// The clipboard reads whoever owns the selection: no grab pauses the desktop for it.
		Assert.IsTrue(transfer.ConvertIfOwned(server, expectedOwner: IntPtr.Zero, time: 0, () => true));
		Assert.AreEqual(0, server.Grabs);
		Assert.IsFalse(transfer.ConvertIfOwned(server, expectedOwner: 100, time: 0, () => false), "A read cancelled during the owner check was sent.");
	}

	[TestMethod]
	public void When_Incremental_Chunks_Change_Type()
	{
		(IntPtr Type, int Format)? stream = null;
		Assert.IsTrue(X11SelectionTransfer.TryAddChunkType(ref stream, 5, 8));
		Assert.IsTrue(X11SelectionTransfer.TryAddChunkType(ref stream, 5, 8), "The zero-length end has the chunks' type.");
		Assert.IsFalse(X11SelectionTransfer.TryAddChunkType(ref stream, 6, 8), "A chunk of another type.");
		Assert.IsFalse(X11SelectionTransfer.TryAddChunkType(ref stream, 5, 32), "A chunk of another format.");

		// An empty transfer takes its type from the zero-length chunk actually read.
		(IntPtr Type, int Format)? empty = null;
		Assert.IsTrue(X11SelectionTransfer.TryAddChunkType(ref empty, 7, 32));
		Assert.AreEqual(((IntPtr)7, 32), empty!.Value);
	}

	// An X server and another client whose request to take the selection arrives right after our owner check. A grab
	// holds it back until the ungrab, as the server does with other clients' requests.
	private sealed class RacingServer(IntPtr owner, IntPtr other) : IX11ConversionRequests
	{
		private bool _otherPending;

		public IntPtr Owner { get; private set; } = owner;
		public IntPtr? ConvertedFor { get; private set; }
		public bool Grabbed { get; private set; }
		public int Grabs { get; private set; }

		public void GrabServer()
		{
			Grabbed = true;
			Grabs++;
		}

		public void UngrabServer()
		{
			Grabbed = false;
			ProcessOther();
		}

		public IntPtr GetSelectionOwner(IntPtr selection)
		{
			var current = Owner;
			_otherPending = true;
			if (!Grabbed)
			{
				ProcessOther();
			}
			return current;
		}

		public void ConvertSelection(X11SelectionTransfer transfer, IntPtr time) => ConvertedFor = Owner;

		private void ProcessOther()
		{
			if (_otherPending)
			{
				Owner = other;
				_otherPending = false;
			}
		}
	}

	[TestMethod]
	public void When_Property_Formats_Are_Sized()
	{
		Assert.AreEqual(1, X11SelectionTransfer.ItemSize(8));
		Assert.AreEqual(2, X11SelectionTransfer.ItemSize(16));
		Assert.AreEqual(IntPtr.Size, X11SelectionTransfer.ItemSize(32), "Xlib returns 32-bit items as C longs.");
		Assert.AreEqual(0, X11SelectionTransfer.ItemSize(7));
	}

	[TestMethod]
	public void When_Transfer_Passes_The_Byte_Cap()
	{
		var transfer = new X11SelectionTransfer(1, 2, 3, 4, maxBytes: 10);

		Assert.IsTrue(transfer.Fits(10));
		Assert.IsFalse(transfer.Fits(11));
		Assert.IsFalse(transfer.Fits(-1));
		Assert.IsFalse(transfer.BeginIncremental(11), "An INCR owner that announces more than the cap is refused up front.");

		Assert.IsTrue(transfer.BeginIncremental(4));
		Assert.IsTrue(transfer.TryAppend(new byte[] { 1, 2, 3, 4, 5, 6 }));
		Assert.IsTrue(transfer.TryAppend(new byte[] { 7, 8, 9, 10 }));
		Assert.IsFalse(transfer.TryAppend(new byte[] { 11 }), "One byte more than the cap.");
		CollectionAssert.AreEqual(Enumerable.Range(1, 10).Select(i => (byte)i).ToArray(), transfer.IncrementalData);
	}
}
