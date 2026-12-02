// Licensed under the MIT License. See LICENSE in the project root for license information.

#nullable enable

using Windows.ApplicationModel.DataTransfer;

namespace Uno.UI.Runtime.X11;

/// <summary>What the reads of a drop returned.</summary>
[System.Flags]
internal enum X11DropRead
{
	None = 0,
	/// <summary>Data other than a file list.</summary>
	Data = 1,
	/// <summary>A file list naming local files.</summary>
	Files = 2,
}

internal static class X11DragActions
{
	internal const uint ShiftMask = 1;
	internal const uint ControlMask = 4;

	internal static uint ChooseButton(uint mask)
		=> (mask & 0x100) != 0 ? 1u : (mask & 0x200) != 0 ? 2u : (mask & 0x400) != 0 ? 3u : 0u;

	internal static bool IsButtonHeld(uint mask, uint button)
		=> button is >= 1 and <= 3 && (mask & (0x100u << (int)(button - 1))) != 0;

	internal static bool IsReleaseButton(uint button, uint initiatingButton)
		=> initiatingButton is >= 1 and <= 3 && button == initiatingButton;

	internal static DataPackageOperation Allowed(DataPackageOperation allowed)
		=> allowed == DataPackageOperation.None ? DataPackageOperation.Copy : allowed;

	/// <summary>
	/// Source side: the operations negotiated with a target of <paramref name="version"/>. A target before version 5
	/// can't report that a move failed, so it is only offered a copy (or a link); a drag that allows only Move copies.
	/// </summary>
	internal static DataPackageOperation SourceAllowed(DataPackageOperation allowed, int version)
	{
		allowed = Allowed(allowed);
		var offered = version < 5 ? allowed & ~DataPackageOperation.Move : allowed;
		return offered == DataPackageOperation.None ? DataPackageOperation.Copy : offered;
	}

	internal static DataPackageOperation Choose(uint modifiers, DataPackageOperation allowed)
	{
		allowed = Allowed(allowed);
		var requested = (modifiers & (ShiftMask | ControlMask)) switch
		{
			ShiftMask | ControlMask => DataPackageOperation.Link,
			ShiftMask => DataPackageOperation.Move,
			ControlMask => DataPackageOperation.Copy,
			_ => DataPackageOperation.None
		};
		return (requested & allowed) != 0 ? requested
			: (allowed & DataPackageOperation.Copy) != 0 ? DataPackageOperation.Copy
			: (allowed & DataPackageOperation.Move) != 0 ? DataPackageOperation.Move
			: (allowed & DataPackageOperation.Link) != 0 ? DataPackageOperation.Link
			: DataPackageOperation.Copy;
	}

	internal static string ToName(DataPackageOperation operation) => operation switch
	{
		DataPackageOperation.Move => "XdndActionMove",
		DataPackageOperation.Link => "XdndActionLink",
		_ => "XdndActionCopy"
	};

	internal static DataPackageOperation FromName(string? name) => name switch
	{
		"XdndActionMove" => DataPackageOperation.Move,
		"XdndActionLink" => DataPackageOperation.Link,
		_ => DataPackageOperation.Copy
	};

	// Target side: an action atom name sent by a source; XdndActionPrivate maps to Copy.
	internal static DataPackageOperation FromTargetActionName(string? name) => name switch
	{
		"XdndActionCopy" or "XdndActionPrivate" => DataPackageOperation.Copy,
		"XdndActionMove" => DataPackageOperation.Move,
		"XdndActionLink" => DataPackageOperation.Link,
		_ => DataPackageOperation.None
	};

	internal static (DataPackageView Data, DataPackageOperation Allowed) CreateTargetData(
		DataPackage package, DataPackageOperation sourceActions, DataPackageOperation requested)
	{
		package.RequestedOperation = requested;
		return (package.GetView(), TargetAllowed(sourceActions, requested));
	}

	// Target side: what a drop may do. A source's XdndActionList lists its actions. Without one (KWin's bridge for Wayland
	// sources publishes none) the requested action can change with the modifiers during the drag, while the operations of
	// Uno's drag are fixed when it starts, so every action is allowed and XdndStatus reports only the requested one or Copy.
	internal static DataPackageOperation TargetAllowed(DataPackageOperation sourceActions, DataPackageOperation requested)
		=> sourceActions != DataPackageOperation.None
			? sourceActions | requested
			: DataPackageOperation.Copy | DataPackageOperation.Move | DataPackageOperation.Link;

	/// <summary>
	/// The operations a target may accept for a drop. A source before XDND version 5 takes XdndFinished after a Move
	/// status as success, even when the move failed, and might then delete its original; whether a move is of files (the
	/// target's own) or of generic data (completed by DELETE) is only known once the handler read the data. So nothing is
	/// moved with those sources: a move becomes a copy.
	/// </summary>
	internal static DataPackageOperation TargetOperations(DataPackageOperation accepted, int version)
		=> version < 5 ? accepted & ~DataPackageOperation.Move : accepted;

	/// <summary>
	/// The action XdndFinished reports for a drop the handlers completed with <paramref name="result"/>. A Move needs the
	/// last XdndStatus to have accepted Move: a handler that accepted a copy while dragging and sets Move on drop reports
	/// a copy, so no DELETE follows the copy feedback the user saw. A drop whose data could not be read failed.
	/// </summary>
	internal static DataPackageOperation FinishedAction(DataPackageOperation result, DataPackageOperation requested, DataPackageOperation status, bool readFailed)
	{
		if (readFailed)
		{
			return DataPackageOperation.None;
		}
		var action = ChooseTargetAction(result, requested);
		return action == DataPackageOperation.Move && status != DataPackageOperation.Move
			? (status == DataPackageOperation.Copy ? DataPackageOperation.Copy : DataPackageOperation.None)
			: action;
	}

	/// <summary>The action a source requested, as the target handles it: nothing is moved before version 5.</summary>
	internal static DataPackageOperation TargetRequested(DataPackageOperation requested, int version)
		=> version < 5 && requested == DataPackageOperation.Move ? DataPackageOperation.Copy : requested;

	/// <summary>
	/// What a Move the drop handlers reported was of, from what the reads after the drop returned: only other data (a
	/// move of generic data), or only a file list naming local files (the target moved the files itself). Anything else,
	/// nothing or both, is <see cref="X11DropRead.None"/>. Only a move of files stands; the others count as a copy.
	/// </summary>
	internal static X11DropRead CompleteMove(X11DropRead reads)
		=> reads is X11DropRead.Data or X11DropRead.Files ? reads : X11DropRead.None;

	/// <summary>Whether a text/uri-list names at least one local file.</summary>
	internal static bool HasLocalFiles(string uriList) => X11FileUris.ParseUriList(uriList).Count > 0; // local paths only

	// Target side: the single action reported in XdndStatus/XdndFinished: the requested action when accepted, otherwise
	// Copy, which every source supports; an accepted Move or Link that was not requested is a refusal.
	internal static DataPackageOperation ChooseTargetAction(DataPackageOperation accepted, DataPackageOperation requested)
		=> (accepted & requested) != 0 ? requested
			: (accepted & DataPackageOperation.Copy) != 0 ? DataPackageOperation.Copy
			: DataPackageOperation.None;

	internal static uint PackPosition(int x, int y) => ((uint)(ushort)x << 16) | (ushort)y;

	internal static uint EnterFlags(int version, int targetCount) => ((uint)version << 24) | (targetCount > 3 ? 1u : 0u);
}
