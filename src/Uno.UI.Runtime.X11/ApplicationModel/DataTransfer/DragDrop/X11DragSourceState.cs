// Licensed under the MIT License. See LICENSE in the project root for license information.

#nullable enable

using Windows.ApplicationModel.DataTransfer;

namespace Uno.UI.Runtime.X11;

internal enum X11DragReleaseDecision
{
	Wait,
	Drop,
	Leave
}

// A status acknowledges the position actually sent, never a newer move waiting behind it.
// Release decisions and the drop use the latest status, solicited or not.
internal sealed class X11DragSourceState
{
	private long _revision;
	private long _sentRevision;
	private long _answeredRevision = -1;
	private long _releaseTick;
	private long _dropTick;

	internal bool Outstanding { get; private set; }
	internal bool Released { get; private set; }
	internal bool Dropped { get; private set; }
	internal bool Completed { get; private set; }
	internal bool Accepted { get; private set; }
	internal DataPackageOperation StatusAction { get; private set; }
	internal DataPackageOperation RequestedAction { get; private set; }
	internal DataPackageOperation Result { get; private set; }

	internal void PositionChanged() => _revision++;

	internal bool CanSendPosition(long now)
		=> !Dropped && !Completed && !Outstanding && _sentRevision != _revision
			&& (!Released || now - _releaseTick < 500);

	internal void PositionSent(long now, DataPackageOperation action)
	{
		if (!CanSendPosition(now))
		{
			return;
		}
		_sentRevision = _revision;
		RequestedAction = action;
		Outstanding = true;
	}

	/// <summary>
	/// Whether a target may answer a position that requested <paramref name="requested"/> with <paramref name="action"/>:
	/// the requested action itself, or Copy (XDND lets a target fall back to Copy or Private, which the source decodes as
	/// Copy: the data stays). Only a single action the app allows counts; anything else is a refusal.
	/// </summary>
	internal static bool IsValidAnswer(DataPackageOperation action, DataPackageOperation requested, DataPackageOperation allowed)
		=> action is DataPackageOperation.Copy or DataPackageOperation.Move or DataPackageOperation.Link
			&& (action & allowed) == action
			&& (action == requested || action == DataPackageOperation.Copy);

	/// <summary>
	/// Records an XdndStatus. It answers the outstanding position, or, when none is outstanding, revises the answer to
	/// the last one: a target may change its mind while the pointer rests (XDND lets it send XdndStatus at any time).
	/// Either way the answer is checked against the action requested by the last position sent.
	/// </summary>
	/// <param name="action">The decoded action, None when the atom is not a known XDND action.</param>
	internal void Status(bool accepted, DataPackageOperation action, DataPackageOperation allowed)
	{
		if (Dropped || Completed)
		{
			return;
		}
		if (Outstanding)
		{
			Outstanding = false;
			_answeredRevision = _sentRevision;
		}
		else if (_answeredRevision != _sentRevision)
		{
			// No position was sent to this target yet.
			return;
		}
		Accepted = accepted && IsValidAnswer(action, RequestedAction, allowed);
		StatusAction = Accepted ? action : DataPackageOperation.None;
	}

	internal void Release(long now)
	{
		Released = true;
		_releaseTick = now;
	}

	internal X11DragReleaseDecision ReleaseDecision(long now)
	{
		if (now - _releaseTick >= 500)
		{
			return X11DragReleaseDecision.Leave;
		}
		if (Outstanding || _answeredRevision != _revision)
		{
			return X11DragReleaseDecision.Wait;
		}
		return Accepted && StatusAction != DataPackageOperation.None ? X11DragReleaseDecision.Drop : X11DragReleaseDecision.Leave;
	}

	internal void Drop(long now)
	{
		Dropped = true;
		_dropTick = now;
	}

	/// <summary>
	/// Records XdndFinished. Before version 5 it carries no result: the action of the last XdndStatus counts. From version
	/// 5 a success must name the performed action, a valid answer to the drop's requested action; otherwise it failed.
	/// The action must also be the one the last XdndStatus accepted, or Copy: a target that accepted a copy can't report a
	/// move, which would let the app delete data the user saw being copied.
	/// </summary>
	/// <param name="action">The decoded action, None when the atom is missing or not a known XDND action.</param>
	internal bool Finished(int version, bool accepted, DataPackageOperation action, DataPackageOperation allowed)
	{
		if (!Dropped || Completed)
		{
			return false;
		}
		var result = version < 5 ? StatusAction
			: accepted && IsValidAnswer(action, RequestedAction, allowed) && (action == StatusAction || action == DataPackageOperation.Copy) ? action
			: DataPackageOperation.None;
		return Complete(result);
	}

	internal static bool IsSelectionTimeValid(uint time, uint ownerTime)
		=> time == 0 || unchecked((int)(time - ownerTime)) >= 0;

	internal bool Timeout(long now) => Dropped && now - _dropTick >= 60_000 && Complete(DataPackageOperation.None);

	internal bool Complete(DataPackageOperation result)
	{
		if (Completed)
		{
			return false;
		}
		Completed = true;
		Result = result;
		return true;
	}
}
