#nullable enable

using System;
using Uno.UI.Runtime.X11;
using Windows.ApplicationModel.DataTransfer;

namespace Uno.UI.RuntimeTests.Tests;

// The pure parts of the X11 host's drag and drop, linked into this project: they run on every Skia host.
[TestClass]
public sealed class Given_X11XdndLogic
{
	[TestMethod]
	[DataRow(0x0010_0020, 16, 32)]
	[DataRow(0x7FFF_7FFF, 32767, 32767)]
	[DataRow(0xFFFF_FFFF, -1, -1)] // one pixel left of and above the origin
	[DataRow(0xFF38_0064, -200, 100)] // a monitor left of the primary one
	[DataRow(0x0064_FF38, 100, -200)]
	public void When_Decoding_Position(long packed, int x, int y)
		=> Assert.AreEqual((x, y), X11XdndMessages.DecodeRootPosition((IntPtr)packed));

	[TestMethod]
	public void When_Message_Source_Matches_Session()
	{
		Assert.IsTrue(X11XdndMessages.IsFromSource(0x1200001, 0x1200001));
		Assert.IsFalse(X11XdndMessages.IsFromSource(0x1400001, 0x1200001));
		Assert.IsFalse(X11XdndMessages.IsFromSource(0x1200001, null));
		Assert.IsFalse(X11XdndMessages.IsFromSource(IntPtr.Zero, IntPtr.Zero));
	}

	[TestMethod]
	[DataRow("XdndActionCopy", DataPackageOperation.Copy)]
	[DataRow("XdndActionPrivate", DataPackageOperation.Copy)]
	[DataRow("XdndActionMove", DataPackageOperation.Move)]
	[DataRow("XdndActionLink", DataPackageOperation.Link)]
	[DataRow("XdndActionAsk", DataPackageOperation.None)]
	[DataRow(null, DataPackageOperation.None)]
	public void When_Source_Requests_An_Action(string? atom, DataPackageOperation expected)
	{
		var requested = X11DragActions.FromTargetActionName(atom);
		var allowed = DataPackageOperation.Copy | DataPackageOperation.Move | DataPackageOperation.Link;

		var (data, operations) = X11DragActions.CreateTargetData(new DataPackage(), allowed, requested);

		Assert.AreEqual(expected, requested);
		Assert.AreEqual(expected, data.RequestedOperation);
		Assert.AreEqual(allowed, operations);
	}

	[TestMethod]
	public void When_Source_Publishes_No_Action_List()
	{
		// KWin's bridge for Wayland sources publishes none: every action stays allowed.
		Assert.AreEqual(
			DataPackageOperation.Copy | DataPackageOperation.Move | DataPackageOperation.Link,
			X11DragActions.TargetAllowed(DataPackageOperation.None, DataPackageOperation.Move));
		Assert.AreEqual(
			DataPackageOperation.Copy | DataPackageOperation.Move,
			X11DragActions.TargetAllowed(DataPackageOperation.Copy, DataPackageOperation.Move));
	}

	[TestMethod]
	[DataRow(DataPackageOperation.Move, DataPackageOperation.Move, DataPackageOperation.Move)]
	[DataRow(DataPackageOperation.Copy | DataPackageOperation.Move, DataPackageOperation.Move, DataPackageOperation.Move)]
	[DataRow(DataPackageOperation.Copy, DataPackageOperation.Move, DataPackageOperation.Copy)]
	[DataRow(DataPackageOperation.Move, DataPackageOperation.Copy, DataPackageOperation.None)] // a Move that was not requested
	[DataRow(DataPackageOperation.None, DataPackageOperation.Copy, DataPackageOperation.None)]
	public void When_Target_Chooses_The_Reported_Action(DataPackageOperation accepted, DataPackageOperation requested, DataPackageOperation expected)
		=> Assert.AreEqual(expected, X11DragActions.ChooseTargetAction(accepted, requested));

	[TestMethod]
	[DataRow(5, DataPackageOperation.Copy | DataPackageOperation.Move, DataPackageOperation.Copy | DataPackageOperation.Move)]
	[DataRow(4, DataPackageOperation.Copy | DataPackageOperation.Move, DataPackageOperation.Copy)] // nothing is moved before version 5
	[DataRow(3, DataPackageOperation.Move, DataPackageOperation.None)]
	public void When_Target_Limits_A_Move_By_Version(int version, DataPackageOperation accepted, DataPackageOperation expected)
		=> Assert.AreEqual(expected, X11DragActions.TargetOperations(accepted, version));

	[TestMethod]
	[DataRow(DataPackageOperation.Move, 5, DataPackageOperation.Move)]
	[DataRow(DataPackageOperation.Move, 4, DataPackageOperation.Copy)] // the handlers never see a move a legacy source can't undo
	[DataRow(DataPackageOperation.Link, 4, DataPackageOperation.Link)]
	public void When_A_Legacy_Source_Requests_A_Move(DataPackageOperation requested, int version, DataPackageOperation expected)
		=> Assert.AreEqual(expected, X11DragActions.TargetRequested(requested, version));

	[TestMethod]
	[DataRow((int)X11DropRead.Data, (int)X11DropRead.Data)] // a move of generic data (completed as a copy)
	[DataRow((int)X11DropRead.Files, (int)X11DropRead.Files)] // the target moved the files
	[DataRow((int)X11DropRead.None, (int)X11DropRead.None)] // the drop read nothing: a copy
	[DataRow((int)(X11DropRead.Data | X11DropRead.Files), (int)X11DropRead.None)] // unclear what moved: a copy
	public void When_A_Move_Completes(int reads, int expected) // the enum is internal: a public test takes ints
		=> Assert.AreEqual((X11DropRead)expected, X11DragActions.CompleteMove((X11DropRead)reads));

	[TestMethod]
	[DataRow("file:///tmp/a\r\n", true)]
	[DataRow("# only a comment\r\n", false)]
	[DataRow("", false)]
	[DataRow("file://otherhost/tmp/a\r\n", false)]
	public void When_A_File_List_Is_Checked_For_Local_Files(string uriList, bool expected)
		=> Assert.AreEqual(expected, X11DragActions.HasLocalFiles(uriList));

	[TestMethod]
	[DataRow(DataPackageOperation.Move, DataPackageOperation.Move, DataPackageOperation.Move, false, DataPackageOperation.Move)]
	[DataRow(DataPackageOperation.Move, DataPackageOperation.Move, DataPackageOperation.Copy, false, DataPackageOperation.Copy)] // Move on drop after copy feedback
	[DataRow(DataPackageOperation.Move, DataPackageOperation.Move, DataPackageOperation.None, false, DataPackageOperation.None)]
	[DataRow(DataPackageOperation.Copy, DataPackageOperation.Move, DataPackageOperation.Move, false, DataPackageOperation.Copy)]
	[DataRow(DataPackageOperation.Move, DataPackageOperation.Move, DataPackageOperation.Move, true, DataPackageOperation.None)] // the data could not be read
	public void When_Target_Reports_The_Finished_Action(DataPackageOperation result, DataPackageOperation requested, DataPackageOperation status, bool readFailed, DataPackageOperation expected)
		=> Assert.AreEqual(expected, X11DragActions.FinishedAction(result, requested, status, readFailed));

	[TestMethod]
	[DataRow("file:///tmp/a+b%20c.txt", "/tmp/a+b c.txt")] // '+' is not a space in a URI path
	[DataRow("file://localhost/tmp/x", "/tmp/x")]
	[DataRow("FILE://LOCALHOST/tmp/x", "/tmp/x")]
	[DataRow("file://unohost/tmp/x", "/tmp/x")] // this machine
	[DataRow("file:/tmp/x", "/tmp/x")]
	[DataRow("file:///tmp/%C3%A9t%C3%A9", "/tmp/été")]
	[DataRow("file://otherhost/tmp/x", null)] // another machine's file is not a local path
	[DataRow("file://otherhost", null)]
	[DataRow("file:relative", null)]
	[DataRow("https://example.com/x", null)]
	public void When_Converting_A_File_Uri(string uri, string? expected)
		=> Assert.AreEqual(expected, X11FileUris.ToLocalPath(uri, "unohost"));

	[TestMethod]
	[DataRow("file:///a\r\nfile:///b\r\n")]
	[DataRow("file:///a\nfile:///b\n")] // LF only
	[DataRow("file:///a\nfile:///b")]
	[DataRow("# a comment\r\nfile:///a\r\nhttps://example.com/\r\nfile:///b\r\n\0")] // comments, other schemes, a NUL
	public void When_Parsing_A_Uri_List(string list)
		=> CollectionAssert.AreEqual(new[] { "/a", "/b" }, X11FileUris.ParseUriList(list));
}
