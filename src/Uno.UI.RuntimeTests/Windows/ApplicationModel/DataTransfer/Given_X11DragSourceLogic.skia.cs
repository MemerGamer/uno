#nullable enable

using Uno.UI.Runtime.X11;
using Windows.ApplicationModel.DataTransfer;

namespace Uno.UI.RuntimeTests.Tests;

// The pure parts of the X11 host's XDND source, linked into this project: they run on every Skia host.
[TestClass]
public sealed class Given_X11DragSourceLogic
{
	private const DataPackageOperation All = DataPackageOperation.Copy | DataPackageOperation.Move | DataPackageOperation.Link;

	[TestMethod]
	[DataRow(5, All, All)]
	[DataRow(4, All, DataPackageOperation.Copy | DataPackageOperation.Link)] // a version 4 target can't report a failed move
	[DataRow(4, DataPackageOperation.Move, DataPackageOperation.Copy)] // a move-only drag copies
	[DataRow(3, DataPackageOperation.None, DataPackageOperation.Copy)]
	public void When_A_Target_Version_Limits_The_Operations(int version, DataPackageOperation allowed, DataPackageOperation expected)
		=> Assert.AreEqual(expected, X11DragActions.SourceAllowed(allowed, version));

	[TestMethod]
	public void When_A_Version_4_Target_Answers_A_Shift_Drag_With_Move()
	{
		var allowed = X11DragActions.SourceAllowed(All, version: 4);
		var requested = X11DragActions.Choose(X11DragActions.ShiftMask, allowed);
		Assert.AreEqual(DataPackageOperation.Copy, requested, "A version 4 target was asked to move.");

		var state = new X11DragSourceState();
		state.PositionChanged();
		state.PositionSent(now: 0, requested);
		state.Status(accepted: true, DataPackageOperation.Move, allowed);
		Assert.IsFalse(state.Accepted, "A move answering a copy request was taken.");

		state.Status(accepted: true, DataPackageOperation.Copy, allowed);
		state.Release(now: 0);
		state.Drop(now: 0);
		// Before version 5 XdndFinished carries no result: the status action counts, never Move.
		Assert.IsTrue(state.Finished(4, accepted: false, DataPackageOperation.None, allowed));
		Assert.AreEqual(DataPackageOperation.Copy, state.Result);
	}

	[TestMethod]
	public void When_Status_Answers_The_Sent_Position()
	{
		var state = new X11DragSourceState();
		state.PositionChanged();
		Assert.IsTrue(state.CanSendPosition(now: 0));
		state.PositionSent(now: 0, DataPackageOperation.Copy);
		Assert.IsTrue(state.Outstanding);

		state.PositionChanged(); // a newer move waits behind the outstanding position
		Assert.IsFalse(state.CanSendPosition(now: 0));

		state.Status(accepted: true, DataPackageOperation.Copy, All);
		Assert.IsFalse(state.Outstanding);
		Assert.IsTrue(state.Accepted);
		Assert.AreEqual(DataPackageOperation.Copy, state.StatusAction);
		Assert.IsTrue(state.CanSendPosition(now: 0));
	}

	[TestMethod]
	public void When_Unsolicited_Status_Changes_The_Answer()
	{
		var state = Answered(accepted: false, requested: DataPackageOperation.Move);
		Assert.IsFalse(state.Accepted);

		// The target accepts later, while the pointer rests: no position is outstanding.
		state.Status(accepted: true, DataPackageOperation.Move, All);

		Assert.IsTrue(state.Accepted);
		Assert.AreEqual(DataPackageOperation.Move, state.StatusAction);
		state.Release(now: 100);
		Assert.AreEqual(X11DragReleaseDecision.Drop, state.ReleaseDecision(now: 100));
	}

	[TestMethod]
	public void When_Unsolicited_Status_Refuses()
	{
		var state = Answered(accepted: true);

		state.Status(accepted: false, DataPackageOperation.None, All);

		Assert.IsFalse(state.Accepted);
		state.Release(now: 100);
		Assert.AreEqual(X11DragReleaseDecision.Leave, state.ReleaseDecision(now: 100));
	}

	[TestMethod]
	public void When_Status_Comes_Before_Any_Position()
	{
		var state = new X11DragSourceState();

		state.Status(accepted: true, DataPackageOperation.Copy, All);

		Assert.IsFalse(state.Accepted);
	}

	[TestMethod]
	public void When_Status_Comes_After_The_Drop()
	{
		var state = Answered(accepted: true);
		state.Release(now: 0);
		state.Drop(now: 0);

		state.Status(accepted: false, DataPackageOperation.None, All);

		Assert.IsTrue(state.Accepted, "The drop used the answer it was sent with.");
	}

	[TestMethod]
	public void When_Status_Action_Is_Not_Allowed()
	{
		var state = new X11DragSourceState();
		state.PositionChanged();
		state.PositionSent(now: 0, DataPackageOperation.Copy);

		state.Status(accepted: true, DataPackageOperation.Move, DataPackageOperation.Copy);

		Assert.IsFalse(state.Accepted);
		Assert.AreEqual(DataPackageOperation.None, state.StatusAction);
	}

	[TestMethod]
	[DataRow(DataPackageOperation.Copy, DataPackageOperation.Copy, true)]
	[DataRow(DataPackageOperation.Move, DataPackageOperation.Move, true)]
	[DataRow(DataPackageOperation.Move, DataPackageOperation.Copy, true)] // every source can fall back to a copy
	[DataRow(DataPackageOperation.Copy, DataPackageOperation.Move, false)] // a move that was not requested
	[DataRow(DataPackageOperation.Copy, DataPackageOperation.Link, false)]
	[DataRow(DataPackageOperation.Move, DataPackageOperation.Link, false)]
	[DataRow(DataPackageOperation.Copy, DataPackageOperation.None, false)] // None, also what an unknown atom decodes to (see Given_X11XdndOutgoing)
	public void When_Status_Answers_The_Requested_Action(DataPackageOperation requested, DataPackageOperation action, bool accepted)
	{
		var state = new X11DragSourceState();
		state.PositionChanged();
		state.PositionSent(now: 0, requested);

		state.Status(accepted: true, action, All);

		Assert.AreEqual(accepted, state.Accepted);
		Assert.AreEqual(accepted ? action : DataPackageOperation.None, state.StatusAction);
	}

	[TestMethod]
	public void When_Released_With_A_Position_Outstanding()
	{
		var state = new X11DragSourceState();
		state.PositionChanged();
		state.PositionSent(now: 0, DataPackageOperation.Copy);
		state.Release(now: 0);

		Assert.AreEqual(X11DragReleaseDecision.Wait, state.ReleaseDecision(now: 499));
		Assert.AreEqual(X11DragReleaseDecision.Leave, state.ReleaseDecision(now: 500), "A target that never answers is left.");
	}

	[TestMethod]
	[DataRow(5, DataPackageOperation.Move, true, DataPackageOperation.Move, DataPackageOperation.Move)]
	[DataRow(5, DataPackageOperation.Copy, true, DataPackageOperation.Copy, DataPackageOperation.Copy)]
	[DataRow(5, DataPackageOperation.Copy, false, DataPackageOperation.Copy, DataPackageOperation.None)]
	[DataRow(5, DataPackageOperation.Copy, true, DataPackageOperation.Move, DataPackageOperation.None)] // a move that was not requested
	[DataRow(5, DataPackageOperation.Move, true, DataPackageOperation.None, DataPackageOperation.None)] // success without a known action
	[DataRow(4, DataPackageOperation.Move, false, DataPackageOperation.None, DataPackageOperation.Move)] // before version 5, the status action counts
	public void When_Target_Finishes(int version, DataPackageOperation requested, bool accepted, DataPackageOperation action, DataPackageOperation expected)
	{
		var state = Answered(accepted: true, requested);
		state.Release(now: 0);
		state.Drop(now: 0);

		Assert.IsTrue(state.Finished(version, accepted, action, All));
		Assert.AreEqual(expected, state.Result);
		Assert.IsFalse(state.Finished(version, accepted, action, All), "A second XdndFinished is ignored.");
	}

	[TestMethod]
	[DataRow(DataPackageOperation.Copy, DataPackageOperation.Move, DataPackageOperation.None)] // the status accepted only a copy
	[DataRow(DataPackageOperation.Copy, DataPackageOperation.Copy, DataPackageOperation.Copy)]
	[DataRow(DataPackageOperation.Move, DataPackageOperation.Copy, DataPackageOperation.Copy)] // a target may still fall back to a copy
	public void When_Target_Finishes_With_Another_Action_Than_Its_Status(DataPackageOperation status, DataPackageOperation finished, DataPackageOperation expected)
	{
		var state = new X11DragSourceState();
		state.PositionChanged();
		state.PositionSent(now: 0, DataPackageOperation.Move);
		state.Status(accepted: true, status, All);
		state.Release(now: 0);
		state.Drop(now: 0);

		Assert.IsTrue(state.Finished(5, accepted: true, finished, All));
		Assert.AreEqual(expected, state.Result);
	}

	[TestMethod]
	public void When_Target_Never_Finishes()
	{
		var state = Answered(accepted: true);
		state.Release(now: 0);
		state.Drop(now: 0);

		Assert.IsFalse(state.Timeout(now: 59_999));
		Assert.IsTrue(state.Timeout(now: 60_000));
		Assert.AreEqual(DataPackageOperation.None, state.Result);
	}

	[TestMethod]
	[DataRow(0u, 1000u, true)] // CurrentTime
	[DataRow(1000u, 1000u, true)]
	[DataRow(999u, 1000u, false)] // a request for an older selection
	[DataRow(5u, 0xFFFF_FFF0u, true)] // the server time wrapped around
	public void When_Selection_Request_Time_Is_Checked(uint time, uint ownerTime, bool valid)
		=> Assert.AreEqual(valid, X11DragSourceState.IsSelectionTimeValid(time, ownerTime));

	[TestMethod]
	[DataRow(0u, DataPackageOperation.Copy | DataPackageOperation.Move, DataPackageOperation.Copy)]
	[DataRow(X11DragActions.ShiftMask, DataPackageOperation.Copy | DataPackageOperation.Move, DataPackageOperation.Move)]
	[DataRow(X11DragActions.ShiftMask | X11DragActions.ControlMask, All, DataPackageOperation.Link)]
	[DataRow(X11DragActions.ShiftMask, DataPackageOperation.Copy, DataPackageOperation.Copy)] // Move is not allowed
	[DataRow(0u, DataPackageOperation.Move, DataPackageOperation.Move)]
	[DataRow(0u, DataPackageOperation.None, DataPackageOperation.Copy)]
	public void When_Source_Chooses_The_Requested_Action(uint modifiers, DataPackageOperation allowed, DataPackageOperation expected)
		=> Assert.AreEqual(expected, X11DragActions.Choose(modifiers, allowed));

	[TestMethod]
	public void When_Buttons_Are_Read()
	{
		Assert.AreEqual(1u, X11DragActions.ChooseButton(0x100));
		Assert.AreEqual(3u, X11DragActions.ChooseButton(0x400));
		Assert.AreEqual(0u, X11DragActions.ChooseButton(0));
		Assert.IsTrue(X11DragActions.IsButtonHeld(0x100, 1));
		Assert.IsFalse(X11DragActions.IsButtonHeld(0x200, 1));
		Assert.IsTrue(X11DragActions.IsReleaseButton(2, 2));
		Assert.IsFalse(X11DragActions.IsReleaseButton(4, 1), "A wheel event is not a release.");
	}

	[TestMethod]
	public void When_Position_And_Enter_Are_Packed()
	{
		Assert.AreEqual(0x0010_0020u, X11DragActions.PackPosition(16, 32));
		Assert.AreEqual(0xFFFF_FF38u, X11DragActions.PackPosition(-1, -200));
		Assert.AreEqual(0x0500_0000u, X11DragActions.EnterFlags(5, 3));
		Assert.AreEqual(0x0500_0001u, X11DragActions.EnterFlags(5, 4), "More than three types are listed in XdndTypeList.");
	}

	private static X11DragSourceState Answered(bool accepted, DataPackageOperation requested = DataPackageOperation.Copy)
	{
		var state = new X11DragSourceState();
		state.PositionChanged();
		state.PositionSent(now: 0, requested);
		state.Status(accepted, accepted ? requested : DataPackageOperation.None, All);
		return state;
	}
}
