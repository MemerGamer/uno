// Copyright Edward Rosten 2006--2013.
//
// Redistribution and use in source and binary forms, with or without
// modification, are permitted provided that the following conditions
// are met:
// 1. Redistributions of source code must retain the above copyright
//    notice, this list of conditions and the following disclaimer.
// 2. Redistributions in binary form must reproduce the above copyright
//    notice, this list of conditions and the following disclaimer in the
//    documentation and/or other materials provided with the distribution.
//
// THIS SOFTWARE IS PROVIDED BY THE AUTHOR AND OTHER CONTRIBUTORS ``AS IS''
// AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
// IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
// ARE DISCLAIMED.  IN NO EVENT SHALL THE AUTHOR OR OTHER CONTRIBUTORS BE
// LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR
// CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF
// SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS
// INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN
// CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE)
// ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE
// POSSIBILITY OF SUCH DAMAGE.

// https://github.com/edrosten/x_clipboard/blob/164edd5d530cca12f65f99e22741d9b652e5bc43/paste.cc

using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;
using Windows.ApplicationModel.DataTransfer.DragDrop.Core;
using Windows.Foundation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Uno.Disposables;
using Uno.Extensions;
using Uno.UI.Hosting;
namespace Uno.UI.Runtime.X11;

internal class X11DragDropExtension : IDragDropExtension
{
	private readonly X11XamlRootHost _host;
	private readonly CoreDragDropManager _coreDragDropManager;
	private static readonly TimeSpan _acceptancePollInterval = TimeSpan.FromMilliseconds(50);
	private const int XdndVersion = 5;

	private readonly CancellationTokenSource _closed = new();
	private XdndSession? _currentSession;
	private Timer? _acceptancePoll;

	private IntPtr XdndSelection => X11Helper.GetAtom(_host.RootX11Window.Display, X11Helper.XdndSelection);

	public X11DragDropExtension(DragDropManager manager)
	{
		if (manager.ContentRoot.GetOrCreateXamlRoot().HostWindow is not { } window)
		{
			throw new InvalidOperationException($"Couldn't find a window associated with the {nameof(X11DragDropExtension)}");
		}
		_host = X11XamlRootHost.GetHostFromWindow(window) ?? throw new InvalidOperationException($"Couldn't find an {nameof(X11XamlRootHost)} associated with the {nameof(X11DragDropExtension)}");
		_coreDragDropManager = XamlRoot.GetCoreDragDropManager(((IXamlRootHost)_host).RootElement!.XamlRoot);

		var display = _host.RootX11Window.Display;
		using var lockDiposable = X11Helper.XLock(display);
		_ = XLib.XChangeProperty(
			display,
			_host.RootX11Window.Window,
			X11Helper.GetAtom(display, X11Helper.XdndAware),
			X11Helper.GetAtom(display, X11Helper.XA_ATOM),
			32,
			PropertyMode.Replace,
			new IntPtr[] { XdndVersion },
			1);
		_ = XLib.XFlush(display);

		_host.SetDragDropExtension(this);
		// Once the window closed, queued UI work may no longer run: the poll timer is stopped and the reads of every
		// session are cancelled from the closing thread.
		_ = _host.Closed.ContinueWith(_ =>
		{
			StopAcceptancePoll();
			_closed.Cancel();
		}, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
	}

	public void ProcessXdndMessage(XClientMessageEvent ev)
	{
		try
		{
			ProcessXdndMessageCore(ev);
		}
		catch (Exception error)
		{
			if (X11DragDiagnostics.IsEnabled)
			{
				X11DragDiagnostics.Trace($"XDnd: handling the message failed: {error}");
			}
			throw;
		}
	}

	private void ProcessXdndMessageCore(XClientMessageEvent ev)
	{
		using var lockDiposable = X11Helper.XLock(_host.RootX11Window.Display);

		// XDND messages are 32-bit client messages sent to the XdndAware window.
		if (ev.format != 32 || ev.window != _host.RootX11Window.Window)
		{
			if (X11DragDiagnostics.IsEnabled)
			{
				X11DragDiagnostics.Trace($"XDnd: ignoring a message with format {ev.format} for window {ev.window:X}");
			}
			return;
		}

		if (X11DragDiagnostics.IsEnabled)
		{
			X11DragDiagnostics.Trace($"XDnd EVENT for window {ev.window}: message_type={XLib.GetAtomName(_host.RootX11Window.Display, ev.message_type)} data: {ev.ptr1.ToString("X", CultureInfo.InvariantCulture)}, {ev.ptr2.ToString("X", CultureInfo.InvariantCulture)}, {ev.ptr3.ToString("X", CultureInfo.InvariantCulture)}, {ev.ptr4.ToString("X", CultureInfo.InvariantCulture)}, {ev.ptr5.ToString("X", CultureInfo.InvariantCulture)}");
		}

		if (ev.message_type == X11Helper.GetAtom(_host.RootX11Window.Display, X11Helper.XdndEnter))
		{
			ProcessXdndEnter(ev);
		}
		else if (ev.message_type == X11Helper.GetAtom(_host.RootX11Window.Display, X11Helper.XdndPosition))
		{
			ProcessXdndPosition(ev);
		}
		else if (ev.message_type == X11Helper.GetAtom(_host.RootX11Window.Display, X11Helper.XdndLeave))
		{
			ProcessXdndLeave(ev);
		}
		else if (ev.message_type == X11Helper.GetAtom(_host.RootX11Window.Display, X11Helper.XdndDrop))
		{
			ProcessXdndDrop(ev);
		}
		else
		{
			throw new ArgumentException($"{nameof(ProcessXdndMessage)} only accepts XDnD messages.");
		}
	}

	private unsafe void ProcessXdndEnter(XClientMessageEvent ev)
	{
		var sourceWindow = ev.ptr1;
		var version = ev.ptr2 >> 24;

		// XdndAware announces version 5: a source must not use a later one. Such a message doesn't replace the drag.
		if (version > XdndVersion)
		{
			if (X11DragDiagnostics.IsEnabled)
			{
				X11DragDiagnostics.Trace($"XDndEnter: ignoring version {version} from {sourceWindow:X}");
			}
			return;
		}

		if (X11DragDiagnostics.IsEnabled)
		{
			X11DragDiagnostics.Trace($"XDndEnter: version={version}, sourceWindow={sourceWindow}, types in message: [{GetAtomNameSafe(ev.ptr3)}, {GetAtomNameSafe(ev.ptr4)}, {GetAtomNameSafe(ev.ptr5)}]");
		}

		IntPtr[] formats;
		if ((ev.ptr2 & 1) == 0)
		{
			formats = new[] { ev.ptr3, ev.ptr4, ev.ptr5 };
		}
		else
		{
			_ = XLib.XGetWindowProperty(
				_host.RootX11Window.Display,
				sourceWindow,
				X11Helper.GetAtom(_host.RootX11Window.Display, X11Helper.XdndTypeList),
				IntPtr.Zero,
				X11Helper.LONG_LENGTH,
				false, // The source owns the list; other targets of the same drag read it too.
				X11Helper.AnyPropertyType,
				out IntPtr actualType,
				out var actualFormat,
				out var nitems,
				out var _,
				out var prop);
			using var propDisposable = new DisposableStruct<IntPtr>(static p => { _ = XLib.XFree(p); }, prop);

			if (nitems == 0 || actualFormat != 32 || actualType != X11Helper.GetAtom(_host.RootX11Window.Display, X11Helper.XA_ATOM))
			{
				formats = Array.Empty<IntPtr>();
			}
			else
			{
				formats = new Span<IntPtr>((void*)prop, (int)nitems).ToArray();
			}
		}

		formats = formats.Where(t => t != IntPtr.Zero).ToArray();

		if (X11DragDiagnostics.IsEnabled)
		{
			X11DragDiagnostics.Trace($"XDndEnter: total types received {string.Join(", ", formats.Select(GetAtomNameSafe))}");
		}

		// A source that crashed or skipped XdndLeave leaves its session behind: abort it before the new drag starts.
		AbortSession();
		_currentSession = new XdndSession(version, sourceWindow, formats, ReadSourceActions(sourceWindow), _closed.Token);
	}

	// The XdndActionList of the source, when it publishes one, lists every action it can perform.
	private unsafe DataPackageOperation ReadSourceActions(IntPtr sourceWindow)
	{
		var display = _host.RootX11Window.Display;
		_ = XLib.XGetWindowProperty(display, sourceWindow, X11Helper.GetAtom(display, "XdndActionList"), IntPtr.Zero, X11Helper.LONG_LENGTH, false,
			X11Helper.GetAtom(display, X11Helper.XA_ATOM), out var actualType, out var actualFormat, out var nitems, out _, out var prop);
		using var propDisposable = new DisposableStruct<IntPtr>(static p => { _ = XLib.XFree(p); }, prop);
		var operations = DataPackageOperation.None;
		if (prop != IntPtr.Zero && actualFormat == 32 && actualType == X11Helper.GetAtom(display, X11Helper.XA_ATOM))
		{
			foreach (var action in new Span<IntPtr>((void*)prop, (int)nitems))
			{
				operations |= X11DragActions.FromTargetActionName(GetAtomNameSafe(action));
			}
		}
		return operations;
	}

	private void ProcessXdndPosition(XClientMessageEvent ev)
	{
		if (!TryGetSession(ev, out var session))
		{
			return;
		}

		var display = _host.RootX11Window.Display;

		var (rootX, rootY) = X11XdndMessages.DecodeRootPosition(ev.ptr3);
		XLib.XTranslateCoordinates(display, XLib.XDefaultRootWindow(display), _host.RootX11Window.Window, rootX, rootY, out var x, out var y, out _);
		var scale = ((IXamlRootHost)_host).RootElement?.XamlRoot?.RasterizationScale ?? 1;
		var position = new Point(x / scale, y / scale);
		// Versions before 2 carry no action; the source then copies.
		session.Requested = session.Version >= 2
			? X11DragActions.TargetRequested(X11DragActions.FromTargetActionName(GetAtomNameSafe(ev.ptr5)), (int)session.Version)
			: DataPackageOperation.Copy;
		session.Position = position;
		if (session.Version >= 1 && ev.ptr4 != IntPtr.Zero)
		{
			session.Time = ev.ptr4;
		}

		if (session.Info is null)
		{
			// The data is read only when a handler asks for it, off the UI thread and before XdndFinished, so answering
			// XdndPosition never waits for a selection transfer.
			var package = new DataPackage();
			var formats = session.AvailableFormats;
			// Reads only take data from this drag's source, at the time of its latest message, and stop with the drag.
			IntPtr uriList;
			using (X11Helper.XLock(_host.RootX11Window.Display))
			{
				uriList = X11Helper.GetAtom(_host.RootX11Window.Display, X11FileUris.UriListMimeType);
			}
			var selection = new X11SelectionSource(XdndSelection, session.SourceWindow, () => session.Time, session.Token, session.MarkReadFailed,
				// Only reads that start after XdndDrop count: a DragOver preview that completes after it does not.
				target => !session.Dropped ? (Action<byte[]>?)null : bytes => session.MarkRead(target == uriList
					? (X11DragActions.HasLocalFiles(Encoding.UTF8.GetString(bytes)) ? X11DropRead.Files : X11DropRead.None)
					: (bytes.Length > 0 ? X11DropRead.Data : X11DropRead.None)));
			X11ClipboardExtension.FillDataPackage(_host.RootX11Window, selection, package, formats, eager: false);

			// Before version 5 nothing is moved (see TargetOperations): the handlers never see a Move to honour.
			var version = (int)session.Version;
			var (data, operations) = X11DragActions.CreateTargetData(package, X11DragActions.TargetOperations(session.SourceActions, version), session.Requested);
			operations = X11DragActions.TargetOperations(operations, version);
			var info = new CoreDragInfo(new DragEventSource(position, session.PointerId), data, operations);
			info.RegisterCompletedCallback(result => Complete(session, result));
			session.Info = info;

			if (X11DragDiagnostics.IsEnabled)
			{
				X11DragDiagnostics.Trace($"XDndPosition: first position event, firing DragStarted with available operations {operations} (source actions {session.SourceActions}, requested {session.Requested}). Found available formats {string.Join(", ", formats.Select(GetAtomNameSafe))}.");
			}

			_coreDragDropManager.DragStarted(info);
			_acceptancePoll = new Timer(_ => X11XamlRootHost.QueueAction(_host, PollAcceptance), null, _acceptancePollInterval, _acceptancePollInterval);
		}
		else
		{
			session.Info.Data.RequestedOperation = session.Requested;
		}

		UpdateStatus(session, _coreDragDropManager.ProcessMoved(new DragEventSource(position, session.PointerId)), force: true);
	}

	// Uno answers the first move over an element with DragEnter and only a later one with DragOver, where apps set the
	// accepted operation. A source sends the next XdndPosition only when the pointer moves, so the answer is polled and
	// a change is sent as an unsolicited XdndStatus (a drop right after entering would otherwise be refused).
	private void PollAcceptance()
	{
		if (_host.Closed.IsCompleted)
		{
			StopAcceptancePoll();
			_currentSession = null;
			return;
		}
		if (_currentSession is not { Info: not null, Dropped: false } session)
		{
			return;
		}
		var display = _host.RootX11Window.Display;
		using (X11Helper.XLock(display))
		{
			// A source that ended its drag without XdndLeave no longer owns the selection.
			if (XLib.XGetSelectionOwner(display, XdndSelection) != session.SourceWindow)
			{
				if (X11DragDiagnostics.IsEnabled)
				{
					X11DragDiagnostics.Trace("XDnd: the source no longer owns XdndSelection, ending the drag");
				}
				StopAcceptancePoll();
				_currentSession = null;
				session.Cancel();
				_coreDragDropManager.ProcessAborted(session.PointerId);
				return;
			}
		}
		var source = session.Accepted == DataPackageOperation.None
			? new DragEventSource(session.Position, session.PointerId)
			: new DragEventSource(session.Position, session.PointerId, frameId: 0);
		UpdateStatus(session, _coreDragDropManager.ProcessMoved(source), force: false);
	}

	private void UpdateStatus(XdndSession session, DataPackageOperation accepted, bool force)
	{
		var operations = X11DragActions.TargetOperations(accepted & session.Info!.AllowedOperations, (int)session.Version);
		var action = X11DragActions.ChooseTargetAction(operations, session.Requested);
		if (!force && action == session.Accepted)
		{
			return;
		}
		session.Accepted = action;

		var display = _host.RootX11Window.Display;
		using var lockDisposable = X11Helper.XLock(display);
		XClientMessageEvent m = default;
		m.type = XEventName.ClientMessage;
		m.display = display;
		m.window = session.SourceWindow;
		m.message_type = X11Helper.GetAtom(display, X11Helper.XdndStatus);
		m.format = 32;
		m.ptr1 = _host.RootX11Window.Window;
		// Bit 1 asks for XdndPosition on every motion: the answer depends on the element under the pointer.
		m.ptr2 = (action != DataPackageOperation.None ? 1 : 0) | 2;
		m.ptr3 = 0;
		m.ptr4 = 0;
		m.ptr5 = action != DataPackageOperation.None ? X11Helper.GetAtom(display, X11DragActions.ToName(action)) : X11Helper.None;

		XEvent xev = default;
		xev.ClientMessageEvent = m;
		_ = XLib.XSendEvent(display, session.SourceWindow, false, IntPtr.Zero /* NoEventMask */, ref xev);
		_ = XLib.XFlush(display);

		if (X11DragDiagnostics.IsEnabled)
		{
			X11DragDiagnostics.Trace($"XDndStatus: to {session.SourceWindow:X} from {_host.RootX11Window.Window:X} at {session.Position} accepted={accepted} action={action} requested={session.Requested}{(force ? "" : " (update)")}");
		}
	}

	// Position, leave and drop only apply to the drag their source window started with XdndEnter.
	private bool TryGetSession(XClientMessageEvent ev, [NotNullWhen(true)] out XdndSession? session)
	{
		session = _currentSession;
		if (session is not null && X11XdndMessages.IsFromSource(ev.ptr1, session.SourceWindow))
		{
			return true;
		}
		if (X11DragDiagnostics.IsEnabled)
		{
			X11DragDiagnostics.Trace($"XDnd: ignoring {GetAtomNameSafe(ev.message_type)} from {ev.ptr1:X}; the active source is {session?.SourceWindow ?? IntPtr.Zero:X}");
		}
		session = null;
		return false;
	}

	private void AbortSession()
	{
		StopAcceptancePoll();
		var session = _currentSession;
		_currentSession = null;
		if (session is { Dropped: false })
		{
			session.Cancel();
			if (session.Info is not null)
			{
				_coreDragDropManager.ProcessAborted(session.PointerId);
			}
		}
	}

	private void StopAcceptancePoll() => Interlocked.Exchange(ref _acceptancePoll, null)?.Dispose();

	private void ProcessXdndLeave(XClientMessageEvent ev)
	{
		if (!TryGetSession(ev, out _))
		{
			return;
		}
		AbortSession();

		if (X11DragDiagnostics.IsEnabled)
		{
			X11DragDiagnostics.Trace($"XDndLeave: aborted current dragging session.");
		}
	}

	private void ProcessXdndDrop(XClientMessageEvent ev)
	{
		if (!TryGetSession(ev, out var session))
		{
			return;
		}
		StopAcceptancePoll();
		_currentSession = null;
		session.Dropped = true;
		if (ev.ptr3 != IntPtr.Zero)
		{
			session.Time = ev.ptr3;
		}
		if (session.Info is null)
		{
			Complete(session, DataPackageOperation.None);
			return;
		}
		// The source drops on what the last XdndStatus told it: a drop after a refusal is never delivered, even when a
		// handler accepted since (the poll had not told the source yet).
		if (session.Accepted == DataPackageOperation.None)
		{
			if (X11DragDiagnostics.IsEnabled)
			{
				X11DragDiagnostics.Trace("XDndDrop: the last XdndStatus refused, aborting the drop");
			}
			_coreDragDropManager.ProcessAborted(session.PointerId);
			Complete(session, DataPackageOperation.None);
			return;
		}
		var acceptedOperation = _coreDragDropManager.ProcessDropped(new DragEventSource(session.Position, session.PointerId));

		if (X11DragDiagnostics.IsEnabled)
		{
			X11DragDiagnostics.Trace($"XDndDrop: called DragDropManager.ProcessDropped and received acceptedOperation={acceptedOperation}.");
		}
	}

	// Runs once the drop handlers completed (or the drag was aborted). XdndFinished only follows a drop, and only once the
	// handlers are done: the source may release the data as soon as it receives it.
	private void Complete(XdndSession session, DataPackageOperation result)
	{
		if (!session.Dropped || session.Finished)
		{
			return;
		}
		session.Finished = true;
		var action = X11DragActions.FinishedAction(result, session.Requested, session.Accepted, session.ReadFailed);
		if (action == DataPackageOperation.Move && X11DragActions.CompleteMove(session.DropReads) != X11DropRead.Files)
		{
			// Only a move of local files the drop read stands: the target moved them itself. A move of generic data would
			// need the source to DELETE it, which is only safe for data the Drop handler took, and Uno raises one more
			// DragOver after the drop that the host can't tell apart from the Drop handler. A drop that read nothing, or
			// files and other data, is just as unclear. All of them complete as a copy: the source keeps its data.
			action = DataPackageOperation.Copy;
		}
		SendFinished(session, action);
	}

	private void SendFinished(XdndSession session, DataPackageOperation action)
	{
		// The drag is over: reads a handler left running give up.
		session.Cancel();
		if (_host.Closed.IsCompleted)
		{
			return;
		}
		var display = _host.RootX11Window.Display;
		using var lockDisposable = X11Helper.XLock(display);
		XClientMessageEvent m = default;
		m.type = XEventName.ClientMessage;
		m.display = display;
		m.window = session.SourceWindow;
		m.message_type = X11Helper.GetAtom(display, X11Helper.XdndFinished);
		m.format = 32;
		m.ptr1 = _host.RootX11Window.Window;
		// The success bit and the performed action were added in version 5; earlier versions leave both zero.
		if (session.Version >= 5)
		{
			m.ptr2 = action != DataPackageOperation.None ? 1 : 0;
			m.ptr3 = action != DataPackageOperation.None ? X11Helper.GetAtom(display, X11DragActions.ToName(action)) : X11Helper.None;
		}

		XEvent xev = default;
		xev.ClientMessageEvent = m;
		_ = XLib.XSendEvent(display, session.SourceWindow, false, IntPtr.Zero /* NoEventMask */, ref xev);
		_ = XLib.XFlush(display);

		if (X11DragDiagnostics.IsEnabled)
		{
			X11DragDiagnostics.Trace($"XDndFinished: version={session.Version} action={action} readFailed={session.ReadFailed}");
		}
	}

	public bool StartsNativeDragImmediately => true;

	public bool StartNativeDrag(CoreDragInfo info, Action<DataPackageOperation> onCompleted)
	{
		// Drags from other apps use ids of unknown pointers (bit 63 set): only a mouse drag of this app goes native.
		if (info.SourceId < 0 || (Windows.Devices.Input.PointerDeviceType)(info.SourceId >> 32) != Windows.Devices.Input.PointerDeviceType.Mouse
			|| _host.PointerSource is null || _host.Closed.IsCompleted)
		{
			return false;
		}
		var formats = X11DragFormats.GetDragMimeTypes(info.Data);
		if (formats.Count == 0)
		{
			return false;
		}
		uint button;
		using (X11Helper.XLock(_host.TopX11Window.Display))
		{
			if (!X11Helper.XQueryPointer(_host.TopX11Window.Display, _host.TopX11Window.Window,
				out _, out _, out _, out _, out _, out _, out var mask) || (button = X11DragActions.ChooseButton(mask)) == 0)
			{
				return false;
			}
		}
		var scale = ((IXamlRootHost)_host).RootElement?.XamlRoot?.RasterizationScale ?? 1;
		return X11DragSource.Instance.TryStart(_host, _coreDragDropManager, info, formats, scale, button, onCompleted);
	}

	private readonly struct DragEventSource : IDragEventSource
	{
		private static long _nextFrameId;
		private readonly Point _location;

		public DragEventSource(Point location, long pointerId)
			: this(location, pointerId, (uint)Interlocked.Increment(ref _nextFrameId))
		{
		}

		// Frame id 0 is never newer than a processed frame: it only reads the operation accepted by the latest DragOver.
		public DragEventSource(Point location, long pointerId, uint frameId)
		{
			_location = location;
			Id = pointerId;
			FrameId = frameId;
		}

		public long Id { get; }

		public uint FrameId { get; }

		/// <inheritdoc />
		public (Point location, DragDropModifiers modifier) GetState() => (_location, DragDropModifiers.None);

		/// <inheritdoc />
		public Point GetPosition(object? relativeTo)
		{
			if (relativeTo is null)
			{
				return _location;
			}

			if (relativeTo is UIElement elt)
			{
				var eltToRoot = UIElement.GetTransform(elt, null);
				var rootToElt = eltToRoot.Inverse();

				return rootToElt.Transform(_location);
			}

			throw new InvalidOperationException("The relative to must be a UIElement.");
		}
	}

	private string GetAtomNameSafe(IntPtr atom) => atom == IntPtr.Zero ? "NULL" : XLib.GetAtomName(_host.RootX11Window.Display, atom);

	// From the spec: "If (the target window) retrieved the data, it should cache it so it does not need to be retrieved again when the actual drop occurs.
	// XdndEnter doesn't provide pointer coords, so we fire DragEntered with the first XdndPosition that comes after XdndEnter.
	// The last position is kept because XdndLeave and XdndDrop don't send coordinates. All members are used on the UI thread.
	// Each session has a pointer id of its own: a drop whose handlers still hold a deferral keeps its managed drag
	// operation, and the next drag's moves must not reach it.
	private sealed class XdndSession
	{
		private readonly CancellationTokenSource _cancellation;
		private volatile bool _readFailed;
		private bool _dropped;
		private int _dropReads;

		public XdndSession(IntPtr version, IntPtr sourceWindow, IntPtr[] availableFormats, DataPackageOperation sourceActions, CancellationToken closed)
		{
			Version = version;
			SourceWindow = sourceWindow;
			AvailableFormats = availableFormats;
			SourceActions = sourceActions;
			_cancellation = CancellationTokenSource.CreateLinkedTokenSource(closed);
			Token = _cancellation.Token;
		}

		public long PointerId { get; } = Pointer.CreateUniqueIdForUnknownPointer();
		// Cancels the reads of this drag once it is aborted or finished, or the window closed. The source is disposed
		// when the drag ends; the token stays usable.
		public CancellationToken Token { get; }
		// The timestamp of the latest XdndPosition or of XdndDrop, for selection requests (CurrentTime until known).
		public IntPtr Time { get; set; }
		public bool ReadFailed => _readFailed;
		public IntPtr Version { get; }
		public IntPtr SourceWindow { get; }
		public IntPtr[] AvailableFormats { get; }
		public DataPackageOperation SourceActions { get; }
		public CoreDragInfo? Info { get; set; }
		public Point Position { get; set; }
		public DataPackageOperation Requested { get; set; }
		// The action of the last XdndStatus, None when refused.
		public DataPackageOperation Accepted { get; set; }
		public bool Dropped
		{
			get => Volatile.Read(ref _dropped);
			set => Volatile.Write(ref _dropped, value);
		}
		public bool Finished { get; set; }

		public void MarkReadFailed() => _readFailed = true;

		// What the reads started after XdndDrop returned, with data: a preview while dragging does not count, even when
		// it completes after the drop. Set from reads off the UI thread.
		public X11DropRead DropReads => (X11DropRead)Volatile.Read(ref _dropReads);

		public void MarkRead(X11DropRead read)
		{
			if (read != X11DropRead.None && Dropped)
			{
				Interlocked.Or(ref _dropReads, (int)read);
			}
		}

		// Idempotent. Disposing also drops the link to the window's token, so finished drags don't pile up on it.
		public void Cancel()
		{
			try
			{
				_cancellation.Cancel();
				_cancellation.Dispose();
			}
			catch (ObjectDisposedException)
			{
			}
		}
	}
}
