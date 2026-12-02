#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace Uno.UI.RuntimeTests.Tests;

/// <summary>
/// A second X11 client for drag and drop tests: an XDND source or target on its own connection, written against
/// libX11 alone (https://freedesktop.org/wiki/Specifications/XDND/, ICCCM 2.4 and 2.7.2). It also drives the real
/// pointer and keyboard through XTest. Events are processed by <see cref="Pump"/>, never on a thread of its own.
/// </summary>
internal sealed class X11XdndPeer : IDisposable, IAsyncDisposable
{
	private const string LibX11 = "libX11.so.6";
	private const string LibXtst = "libXtst.so.6";

	// Event types and offsets in XEvent on LP64.
	private const int PropertyNotify = 28;
	private const int SelectionRequest = 30;
	private const int SelectionNotify = 31;
	private const int ClientMessage = 33;
	private const int EventSize = 192;
	private const long PropertyChangeMask = 1 << 22;
	private const int PropModeReplace = 0;
	private const int PropertyDelete = 1;
	private const int IncrChunk = 16 * 1024;

	private readonly Dictionary<string, IntPtr> _atoms = new();
	private readonly List<IntPtr> _windows = new();
	private readonly IntPtr _event = Marshal.AllocHGlobal(EventSize);
	private bool _buttonDown;
	private bool _shiftDown;

	private X11XdndPeer(IntPtr display)
	{
		Display = display;
		Root = XDefaultRootWindow(display);
	}

	public IntPtr Display { get; }
	public IntPtr Root { get; }

	public SourceRole? Source { get; private set; }
	private readonly List<SourceRole> _sources = new();
	public TargetRole? Target { get; private set; }

	public static X11XdndPeer? TryOpen()
	{
		if (IntPtr.Size != 8)
		{
			return null;
		}
		var display = XOpenDisplay(IntPtr.Zero);
		return display == IntPtr.Zero ? null : new X11XdndPeer(display);
	}

	public IntPtr Atom(string name)
	{
		if (!_atoms.TryGetValue(name, out var atom))
		{
			_atoms[name] = atom = XInternAtom(Display, name, 0);
		}
		return atom;
	}

	public string AtomName(IntPtr atom)
	{
		if (atom == IntPtr.Zero)
		{
			return "None";
		}
		var name = XGetAtomName(Display, atom);
		try
		{
			return Marshal.PtrToStringAnsi(name) ?? "";
		}
		finally
		{
			_ = XFree(name);
		}
	}

	public IntPtr SelectionOwner(string selection) => XGetSelectionOwner(Display, Atom(selection));

	public (int Width, int Height) ScreenSize
	{
		get
		{
			_ = XGetGeometry(Display, Root, out _, out _, out _, out var width, out var height, out _, out _);
			return ((int)width, (int)height);
		}
	}

	/// <summary>The largest XdndAware window of another client: the window of the app under test.</summary>
	public IntPtr FindAppWindow()
	{
		var best = IntPtr.Zero;
		long bestArea = 0;
		var pending = new Stack<IntPtr>();
		pending.Push(Root);
		while (pending.Count > 0)
		{
			var window = pending.Pop();
			if (window != Root && !_windows.Contains(window) && ReadAtoms(window, "XdndAware", "ATOM").Length > 0
				&& XGetGeometry(Display, window, out _, out _, out _, out var width, out var height, out _, out _) != 0
				&& (long)width * height > bestArea)
			{
				best = window;
				bestArea = (long)width * height;
			}
			if (XQueryTree(Display, window, out _, out _, out var children, out var count) != 0 && children != IntPtr.Zero)
			{
				for (var i = 0; i < count; i++)
				{
					pending.Push(Marshal.ReadIntPtr(children, i * IntPtr.Size));
				}
				_ = XFree(children);
			}
		}
		return best;
	}

	public (int X, int Y) ToRoot(IntPtr window, int x, int y)
	{
		_ = XTranslateCoordinates(Display, window, Root, x, y, out var rootX, out var rootY, out _);
		return (rootX, rootY);
	}

	public IntPtr CreateWindow(int x, int y, int width, int height, bool mapped)
	{
		var window = XCreateSimpleWindow(Display, Root, x, y, (uint)width, (uint)height, 0, IntPtr.Zero, (IntPtr)0xFFFFFF);
		_windows.Add(window);
		_ = XSelectInput(Display, window, (IntPtr)PropertyChangeMask);
		if (mapped)
		{
			// Placed exactly where asked and above the app: no window manager involved.
			var attributes = Marshal.AllocHGlobal(112);
			try
			{
				for (var i = 0; i < 112; i += 8)
				{
					Marshal.WriteInt64(attributes, i, 0);
				}
				Marshal.WriteInt32(attributes, 88, 1); // override_redirect
				_ = XChangeWindowAttributes(Display, window, (IntPtr)(1 << 9) /* CWOverrideRedirect */, attributes);
			}
			finally
			{
				Marshal.FreeHGlobal(attributes);
			}
			_ = XMapRaised(Display, window);
		}
		_ = XSync(Display, 0);
		return window;
	}

	/// <summary>Starts a drag source that takes XdndSelection. Sources started earlier keep receiving their messages.</summary>
	public SourceRole StartSource(string text, SourceMode mode, params string[] actions)
	{
		var source = CreateSource(text, mode);
		source.Own(actions);
		return source;
	}

	/// <summary>Creates a source window without taking XdndSelection yet (see <see cref="SourceRole.TakeSelection"/>).</summary>
	public SourceRole CreateSource(string text, SourceMode mode)
	{
		Source = new SourceRole(this, CreateWindow(0, 0, 1, 1, mapped: false), text, mode);
		_sources.Add(Source);
		// Atoms are cached: TakeSelection then needs no reply from the server.
		_ = Atom("XdndSelection");
		_ = Atom("NULL");
		_ = Atom("DELETE");
		return Source;
	}

	/// <summary>
	/// The native XdndSelection owner of this attempt's drag from the app, once it took the selection: <see cref="DisposeAsync"/>
	/// waits for it to give the selection up, whatever the target saw.
	/// </summary>
	public IntPtr DragOwner { get; set; }

	public TargetRole StartTarget(int x, int y, int width, int height, TargetMode mode, string action = "XdndActionCopy", int version = 5)
	{
		var window = CreateWindow(x, y, width, height, mapped: true);
		ChangeProperty(window, Atom("XdndAware"), Atom("ATOM"), new IntPtr[] { version });
		_ = XSync(Display, 0);
		Target = new TargetRole(this, window, mode, action);
		return Target;
	}

	public void SendClientMessage(IntPtr window, string type, IntPtr l0, IntPtr l1 = default, IntPtr l2 = default, IntPtr l3 = default, IntPtr l4 = default)
	{
		Clear();
		Marshal.WriteInt32(_event, 0, ClientMessage);
		Marshal.WriteIntPtr(_event, 24, Display);
		Marshal.WriteIntPtr(_event, 32, window);
		Marshal.WriteIntPtr(_event, 40, Atom(type));
		Marshal.WriteInt32(_event, 48, 32);
		Marshal.WriteIntPtr(_event, 56, l0);
		Marshal.WriteIntPtr(_event, 64, l1);
		Marshal.WriteIntPtr(_event, 72, l2);
		Marshal.WriteIntPtr(_event, 80, l3);
		Marshal.WriteIntPtr(_event, 88, l4);
		_ = XSendEvent(Display, window, 0, IntPtr.Zero, _event);
		_ = XFlush(Display);
	}

	/// <summary>Processes every queued event. Returns once the queue is empty.</summary>
	public void Pump()
	{
		while (XPending(Display) > 0)
		{
			_ = XNextEvent(Display, _event);
			var type = Marshal.ReadInt32(_event, 0);
			switch (type)
			{
				case ClientMessage:
					var window = Marshal.ReadIntPtr(_event, 32);
					var message = AtomName(Marshal.ReadIntPtr(_event, 40));
					var data = new IntPtr[5];
					for (var i = 0; i < 5; i++)
					{
						data[i] = Marshal.ReadIntPtr(_event, 56 + i * 8);
					}
					if (_sources.Find(s => s.Window == window) is { } source)
					{
						source.OnMessage(message, data);
					}
					else if (Target is { } target && window == target.Window)
					{
						target.OnMessage(message, data);
					}
					else
					{
						Unexpected.Add($"{message} to {window:X}");
					}
					break;
				case SelectionRequest:
					var owner = Marshal.ReadIntPtr(_event, 32);
					_sources.Find(s => s.Window == owner)?.OnSelectionRequest(
						requestor: Marshal.ReadIntPtr(_event, 40),
						selection: Marshal.ReadIntPtr(_event, 48),
						target: Marshal.ReadIntPtr(_event, 56),
						property: Marshal.ReadIntPtr(_event, 64),
						time: Marshal.ReadIntPtr(_event, 72));
					break;
				case SelectionNotify:
					Target?.OnSelectionNotify(target: Marshal.ReadIntPtr(_event, 48), property: Marshal.ReadIntPtr(_event, 56));
					break;
				case PropertyNotify:
					var changed = Marshal.ReadIntPtr(_event, 32);
					var atom = Marshal.ReadIntPtr(_event, 40);
					var state = Marshal.ReadInt32(_event, 56);
					foreach (var each in _sources)
					{
						each.OnPropertyNotify(changed, atom, state);
					}
					Target?.OnPropertyNotify(changed, atom, state);
					break;
			}
		}
	}

	/// <summary>Messages sent to a window of this peer that no role owns (for example a second source window).</summary>
	public List<string> Unexpected { get; } = new();

	public void Move(int x, int y)
	{
		_ = XTestFakeMotionEvent(Display, -1, x, y, IntPtr.Zero);
		_ = XFlush(Display);
	}

	public void Button(bool down)
	{
		_buttonDown = down;
		_ = XTestFakeButtonEvent(Display, 1, down ? 1 : 0, IntPtr.Zero);
		_ = XFlush(Display);
	}

	/// <summary>Holds or releases Shift, which asks an XDND source to move.</summary>
	public void Shift(bool down)
	{
		_shiftDown = down;
		var keycode = XKeysymToKeycode(Display, (IntPtr)0xffe1);
		_ = XTestFakeKeyEvent(Display, keycode, down ? 1 : 0, IntPtr.Zero);
		_ = XFlush(Display);
	}

	public void PressEscape()
	{
		var keycode = XKeysymToKeycode(Display, (IntPtr)0xff1b);
		_ = XTestFakeKeyEvent(Display, keycode, 1, IntPtr.Zero);
		_ = XTestFakeKeyEvent(Display, keycode, 0, IntPtr.Zero);
		_ = XFlush(Display);
	}

	/// <summary>
	/// Ends this attempt's drag before the windows go, so the next attempt starts a drag of its own: cancels while the
	/// source still holds its grabs, then pumps, failing any drop the target got (one may still be queued), until the
	/// drag's owner gave XdndSelection up. A drag that keeps it throws here, in the attempt that left it. It waits with
	/// Task.Delay, so the UI thread keeps running and the app ends its side of the drag meanwhile.
	/// </summary>
	public async ValueTask DisposeAsync()
	{
		var dragOwner = DragOwner;
		var settle = MustSettle(dragOwner);
		if (_buttonDown)
		{
			PressEscape();
			await SettleAsync(200);
			Button(down: false);
		}
		if (_shiftDown)
		{
			Shift(down: false);
		}
		var kept = IntPtr.Zero;
		if (settle)
		{
			// A finished drag keeps the selection 5 s for late reads, a pending read at most 5 s more.
			var deadline = Environment.TickCount64 + 15000;
			while (HeldBy(dragOwner) is var owner && owner != IntPtr.Zero)
			{
				if (Environment.TickCount64 >= deadline)
				{
					kept = owner;
					break;
				}
				await SettleAsync(50);
			}
		}
		Close();
		if (kept != IntPtr.Zero)
		{
			throw new InvalidOperationException($"The drag of this attempt still holds XdndSelection (owner {kept:X}) after its cleanup.");
		}
	}

	/// <summary>The synchronous cleanup, for tests whose peer is only a source: it blocks the calling thread.</summary>
	public void Dispose()
	{
		var dragOwner = DragOwner;
		var settle = MustSettle(dragOwner);
		if (_buttonDown)
		{
			PressEscape();
			Settle(200);
			Button(down: false);
		}
		if (_shiftDown)
		{
			Shift(down: false);
		}
		if (settle)
		{
			var deadline = Environment.TickCount64 + 8000;
			while (Environment.TickCount64 < deadline && HeldBy(dragOwner) != IntPtr.Zero)
			{
				Settle(50);
			}
		}
		Close();
	}

	private bool MustSettle(IntPtr dragOwner)
		=> _buttonDown || Target is { Dropped: true, SentFinished: false }
			|| (dragOwner != IntPtr.Zero && SelectionOwner("XdndSelection") == dragOwner);

	// The client of another process that still holds XdndSelection: the drag's owner when known, else anyone.
	private IntPtr HeldBy(IntPtr dragOwner)
		=> SelectionOwner("XdndSelection") is var owner && owner != IntPtr.Zero && !_windows.Contains(owner)
			&& (dragOwner == IntPtr.Zero || owner == dragOwner) ? owner : IntPtr.Zero;

	private bool _closed;

	private void Close()
	{
		if (_closed)
		{
			return;
		}
		_closed = true;
		foreach (var window in _windows)
		{
			_ = XDestroyWindow(Display, window);
		}
		_ = XCloseDisplay(Display);
		Marshal.FreeHGlobal(_event);
	}

	private async Task SettleAsync(int ms)
	{
		var until = Environment.TickCount64 + ms;
		do
		{
			Pump();
			Target?.FailPendingDrop();
			await Task.Delay(10);
		}
		while (Environment.TickCount64 < until);
	}

	// Pumps for a while, failing a drop the target got but has not finished.
	private void Settle(int ms)
	{
		var until = Environment.TickCount64 + ms;
		do
		{
			Pump();
			Target?.FailPendingDrop();
			System.Threading.Thread.Sleep(10);
		}
		while (Environment.TickCount64 < until);
	}

	internal IntPtr[] ReadAtoms(IntPtr window, string property, string type)
	{
		if (XGetWindowProperty(Display, window, Atom(property), 0, 1024, 0, Atom(type), out var actualType, out var format,
			out var count, out _, out var data) != 0 || data == IntPtr.Zero)
		{
			return Array.Empty<IntPtr>();
		}
		try
		{
			if (actualType != Atom(type) || format != 32)
			{
				return Array.Empty<IntPtr>();
			}
			var result = new IntPtr[(int)count];
			Marshal.Copy(data, result, 0, result.Length);
			return result;
		}
		finally
		{
			_ = XFree(data);
		}
	}

	// Reads and deletes a property of 8-bit data. Null when it does not exist.
	internal (IntPtr Type, byte[] Data)? TakeProperty(IntPtr window, IntPtr property)
	{
		if (XGetWindowProperty(Display, window, property, 0, 0x7FFFFFFF, 1, IntPtr.Zero /* AnyPropertyType */, out var type, out var format,
			out var count, out _, out var data) != 0)
		{
			return null;
		}
		try
		{
			if (type == IntPtr.Zero)
			{
				return null;
			}
			var size = format == 32 ? 8 : format / 8;
			var bytes = new byte[(int)count * size];
			if (bytes.Length > 0)
			{
				Marshal.Copy(data, bytes, 0, bytes.Length);
			}
			return (type, bytes);
		}
		finally
		{
			if (data != IntPtr.Zero)
			{
				_ = XFree(data);
			}
		}
	}

	internal void ChangeProperty(IntPtr window, IntPtr property, IntPtr type, IntPtr[] items)
		=> _ = XChangeProperty32(Display, window, property, type, 32, PropModeReplace, items, items.Length);

	internal void ChangeProperty(IntPtr window, IntPtr property, IntPtr type, byte[] bytes, int offset, int count)
	{
		var chunk = new byte[count];
		Array.Copy(bytes, offset, chunk, 0, count);
		_ = XChangeProperty8(Display, window, property, type, 8, PropModeReplace, chunk, count);
	}

	internal void SendSelectionNotify(IntPtr requestor, IntPtr selection, IntPtr target, IntPtr property, IntPtr time)
	{
		Clear();
		Marshal.WriteInt32(_event, 0, SelectionNotify);
		Marshal.WriteIntPtr(_event, 24, Display);
		Marshal.WriteIntPtr(_event, 32, requestor);
		Marshal.WriteIntPtr(_event, 40, selection);
		Marshal.WriteIntPtr(_event, 48, target);
		Marshal.WriteIntPtr(_event, 56, property);
		Marshal.WriteIntPtr(_event, 64, time);
		_ = XSendEvent(Display, requestor, 0, IntPtr.Zero, _event);
		_ = XFlush(Display);
	}

	internal void SelectPropertyChanges(IntPtr window) => _ = XSelectInput(Display, window, (IntPtr)PropertyChangeMask);

	internal void ConvertSelection(IntPtr selection, IntPtr target, IntPtr property, IntPtr requestor, IntPtr time)
	{
		_ = XConvertSelection(Display, selection, target, property, requestor, time);
		_ = XFlush(Display);
	}

	internal void SetSelectionOwner(IntPtr selection, IntPtr owner)
	{
		_ = XSetSelectionOwner(Display, selection, owner, IntPtr.Zero);
		_ = XFlush(Display);
	}

	internal void Flush() => _ = XFlush(Display);

	private void Clear()
	{
		for (var i = 0; i < EventSize; i += 8)
		{
			Marshal.WriteInt64(_event, i, 0);
		}
	}

	public enum SourceMode
	{
		/// <summary>Answers each conversion in one property.</summary>
		Serve,
		/// <summary>Answers with an INCR transfer in small chunks.</summary>
		Incremental,
		/// <summary>Never answers a conversion.</summary>
		Silent,
	}

	public enum DeleteReply
	{
		/// <summary>Deletes the data and answers with an empty NULL property.</summary>
		Confirm,
		/// <summary>Answers with property None.</summary>
		Refuse,
		/// <summary>Never answers.</summary>
		Silent,
		/// <summary>Answers with an empty property of another type than NULL.</summary>
		WrongType,
		/// <summary>Answers with a NULL property that is not empty.</summary>
		NonEmptyNull,
	}

	public enum TargetMode
	{
		Accept,
		Reject,
		/// <summary>Never answers XdndPosition.</summary>
		Silent,
		/// <summary>Refuses every position, then accepts once with an unsolicited XdndStatus when asked to.</summary>
		RejectThenAcceptUnsolicited,
	}

	public sealed record Status(bool Accepted, IntPtr Action);

	public sealed record Finished(bool Accepted, IntPtr Action);

	/// <summary>The default text formats of a source; <see cref="SourceRole.EnterWithTypeList"/> adds more.</summary>
	internal static readonly string[] TextTypes = { "text/plain;charset=utf-8", "UTF8_STRING" };

	/// <summary>The peer as XDND source: owns XdndSelection and sends Enter, Position, Leave and Drop.</summary>
	public sealed class SourceRole(X11XdndPeer peer, IntPtr window, string text, SourceMode mode)
	{
		private readonly byte[] _data = Encoding.UTF8.GetBytes(text);
		private (IntPtr Requestor, IntPtr Property, IntPtr Type, int Offset)? _incremental;

		public IntPtr Window { get; } = window;
		public List<Status> Statuses { get; } = new();
		public Status? LastStatus => Statuses.Count > 0 ? Statuses[^1] : null;
		public Finished? Finished { get; private set; }
		public int Requests { get; private set; }
		/// <summary>The DELETE conversions and the XdndFinished, in the order they arrived.</summary>
		public List<string> Log { get; } = new();
		/// <summary>Gives up XdndSelection as soon as XdndFinished arrives, like sources that free the data then.</summary>
		public bool ReleaseOnFinished { get; set; }
		/// <summary>How the source answers a DELETE conversion.</summary>
		public DeleteReply Delete { get; set; }

		/// <summary>Takes XdndSelection with requests that need no reply, so it can run while another client grabs the server.</summary>
		public void TakeSelection()
		{
			peer.SetSelectionOwner(peer.Atom("XdndSelection"), Window);
		}

		internal void Own(string[] actions)
		{
			peer.SetSelectionOwner(peer.Atom("XdndSelection"), Window);
			var actionAtoms = Array.ConvertAll(actions, peer.Atom);
			peer.ChangeProperty(Window, peer.Atom("XdndActionList"), peer.Atom("ATOM"), actionAtoms);
			peer.Flush();
		}

		/// <summary>When set, the source also offers this text/uri-list.</summary>
		public string? UriList { get; set; }

		public void Enter(IntPtr target, IntPtr? from = null, int version = 5)
			=> peer.SendClientMessage(target, "XdndEnter", from ?? Window, (IntPtr)((long)version << 24),
				peer.Atom(TextTypes[0]), peer.Atom(TextTypes[1]), UriList is null ? IntPtr.Zero : peer.Atom("text/uri-list"));

		/// <summary>Sends XdndEnter with more than three types: they are listed in XdndTypeList on the source window.</summary>
		public void EnterWithTypeList(IntPtr target, params string[] extraTypes)
		{
			var types = new List<IntPtr>();
			foreach (var type in TextTypes)
			{
				types.Add(peer.Atom(type));
			}
			foreach (var type in extraTypes)
			{
				types.Add(peer.Atom(type));
			}
			peer.ChangeProperty(Window, peer.Atom("XdndTypeList"), peer.Atom("ATOM"), types.ToArray());
			peer.SendClientMessage(target, "XdndEnter", Window, (IntPtr)((5L << 24) | 1), types[0], types[1], types[2]);
		}

		public void Position(IntPtr target, int rootX, int rootY, string action, IntPtr? from = null)
			=> peer.SendClientMessage(target, "XdndPosition", from ?? Window, IntPtr.Zero,
				(IntPtr)(((long)(ushort)rootX << 16) | (ushort)rootY), IntPtr.Zero, peer.Atom(action));

		public void Leave(IntPtr target) => peer.SendClientMessage(target, "XdndLeave", Window);

		public void Drop(IntPtr target) => peer.SendClientMessage(target, "XdndDrop", Window);

		internal void OnMessage(string message, IntPtr[] data)
		{
			if (message == "XdndStatus")
			{
				Statuses.Add(new Status(((long)data[1] & 1) != 0, data[4]));
			}
			else if (message == "XdndFinished")
			{
				Finished = new Finished(((long)data[1] & 1) != 0, data[2]);
				Log.Add("XdndFinished");
				if (ReleaseOnFinished && peer.SelectionOwner("XdndSelection") == Window)
				{
					peer.SetSelectionOwner(peer.Atom("XdndSelection"), IntPtr.Zero);
				}
			}
		}

		internal void OnSelectionRequest(IntPtr requestor, IntPtr selection, IntPtr target, IntPtr property, IntPtr time)
		{
			Requests++;
			if (mode == SourceMode.Silent || selection != peer.Atom("XdndSelection"))
			{
				return;
			}
			if (target == peer.Atom("DELETE"))
			{
				// ICCCM: the owner deletes the data and answers with an empty property of type NULL.
				Log.Add("DELETE");
				if (Delete == DeleteReply.Silent)
				{
					return;
				}
				if (Delete == DeleteReply.Refuse)
				{
					peer.SendSelectionNotify(requestor, selection, target, IntPtr.Zero, time);
					return;
				}
				var reply = Delete switch
				{
					DeleteReply.WrongType => (Type: peer.Atom("STRING"), Bytes: Array.Empty<byte>()),
					DeleteReply.NonEmptyNull => (Type: peer.Atom("NULL"), Bytes: new byte[] { 0 }),
					_ => (Type: peer.Atom("NULL"), Bytes: Array.Empty<byte>()),
				};
				peer.ChangeProperty(requestor, property, reply.Type, reply.Bytes, 0, reply.Bytes.Length);
			}
			else if (target == peer.Atom("TARGETS"))
			{
				peer.ChangeProperty(requestor, property, peer.Atom("ATOM"),
					new[] { peer.Atom("text/plain;charset=utf-8"), peer.Atom("UTF8_STRING"), peer.Atom("TARGETS") });
			}
			else if (target == peer.Atom("text/uri-list") && UriList is not null)
			{
				Log.Add("text/uri-list");
				var uris = Encoding.UTF8.GetBytes(UriList);
				peer.ChangeProperty(requestor, property, target, uris, 0, uris.Length);
			}
			else if (target != peer.Atom("text/plain;charset=utf-8") && target != peer.Atom("UTF8_STRING"))
			{
				peer.SendSelectionNotify(requestor, selection, target, IntPtr.Zero, time);
				return;
			}
			else if (mode == SourceMode.Incremental)
			{
				peer.SelectPropertyChanges(requestor);
				peer.ChangeProperty(requestor, property, peer.Atom("INCR"), new IntPtr[] { _data.Length });
				_incremental = (requestor, property, target, 0);
			}
			else
			{
				peer.ChangeProperty(requestor, property, target, _data, 0, _data.Length);
			}
			peer.SendSelectionNotify(requestor, selection, target, property, time);
		}

		// INCR: every deletion of the property by the requestor asks for the next chunk; a zero-length chunk ends it.
		internal void OnPropertyNotify(IntPtr window, IntPtr atom, int state)
		{
			if (_incremental is not { } send || window != send.Requestor || atom != send.Property || state != PropertyDelete)
			{
				return;
			}
			var count = Math.Min(IncrChunk, _data.Length - send.Offset);
			peer.ChangeProperty(send.Requestor, send.Property, send.Type, _data, send.Offset, count);
			peer.Flush();
			_incremental = count == 0 ? null : (send.Requestor, send.Property, send.Type, send.Offset + count);
		}
	}

	/// <summary>The peer as XDND target: a mapped XdndAware window that answers positions and reads the drop.</summary>
	public sealed class TargetRole(X11XdndPeer peer, IntPtr window, TargetMode mode, string action)
	{
		private MemoryStream? _incremental;
		private IntPtr _source;
		private bool _reading;

		public IntPtr Window { get; } = window;
		public int Enters { get; private set; }
		public int Positions { get; private set; }
		public int Leaves { get; private set; }
		public bool Dropped { get; private set; }
		public string? Text { get; private set; }
		public bool SentFinished { get; private set; }
		/// <summary>How many XdndFinished the target sent: exactly one per drop.</summary>
		public int FinishedCount { get; private set; }
		public long LastPositionTick { get; private set; }
		/// <summary>The action each XdndPosition requested, as an atom name.</summary>
		public List<string> RequestedActions { get; } = new();
		/// <summary>
		/// After reading the data, asks for TARGETS. When it lists DELETE (or with <see cref="AskDeleteAnyway"/>), converts
		/// XdndSelection to DELETE and finishes with its outcome: success only when it was confirmed. When DELETE is not
		/// listed, finishes successfully: the target keeps a copy.
		/// </summary>
		public bool RequireDelete { get; set; }
		public bool Deleted { get; private set; }
		/// <summary>Whether TARGETS listed DELETE after the drop.</summary>
		public bool DeleteAdvertised { get; private set; }
		/// <summary>The type and size of the DELETE reply: ICCCM wants an empty NULL property.</summary>
		public (string Type, int Length)? DeleteReply { get; private set; }
		/// <summary>With <see cref="RequireDelete"/>, converts DELETE even when TARGETS does not list it.</summary>
		public bool AskDeleteAnyway { get; set; }
		/// <summary>Sent as the action of XdndFinished instead of the status action, for example an unknown atom.</summary>
		public string? FinishAction { get; set; }
		private IntPtr _dropTime;

		internal void OnMessage(string message, IntPtr[] data)
		{
			switch (message)
			{
				case "XdndEnter":
					Enters++;
					_source = data[0];
					break;
				case "XdndPosition":
					Positions++;
					_source = data[0];
					LastPositionTick = Environment.TickCount64;
					RequestedActions.Add(peer.AtomName(data[4]));
					if (mode == TargetMode.Accept)
					{
						SendStatus(accept: true);
					}
					else if (mode is TargetMode.Reject or TargetMode.RejectThenAcceptUnsolicited)
					{
						SendStatus(accept: false);
					}
					break;
				case "XdndLeave":
					Leaves++;
					break;
				case "XdndDrop":
					Dropped = true;
					_source = data[0];
					_reading = true;
					_dropTime = data[2];
					peer.ConvertSelection(peer.Atom("XdndSelection"), peer.Atom("UTF8_STRING"), peer.Atom("_PEER_DROP"), Window, data[2]);
					break;
			}
		}

		/// <summary>Changes the answer without a new XdndPosition, as a target may at any time.</summary>
		public void AcceptUnsolicited() => SendStatus(accept: true);

		private void SendStatus(bool accept)
			=> peer.SendClientMessage(_source, "XdndStatus", Window, (IntPtr)(accept ? 3 : 2), IntPtr.Zero, IntPtr.Zero,
				accept ? peer.Atom(action) : IntPtr.Zero);

		internal void OnSelectionNotify(IntPtr target, IntPtr property)
		{
			if (target == peer.Atom("TARGETS") && RequireDelete)
			{
				var targets = property == IntPtr.Zero ? Array.Empty<IntPtr>() : peer.ReadAtoms(Window, "_PEER_TARGETS", "ATOM");
				DeleteAdvertised = Array.IndexOf(targets, peer.Atom("DELETE")) >= 0;
				if (DeleteAdvertised || AskDeleteAnyway)
				{
					peer.ConvertSelection(peer.Atom("XdndSelection"), peer.Atom("DELETE"), peer.Atom("_PEER_DELETE"), Window, _dropTime);
				}
				else
				{
					// No DELETE on offer: the data was taken, the source keeps its own.
					SendFinished(true);
				}
				return;
			}
			if (target == peer.Atom("DELETE"))
			{
				Deleted = property != IntPtr.Zero;
				if (Deleted && peer.TakeProperty(Window, property) is { } reply)
				{
					DeleteReply = (peer.AtomName(reply.Type), reply.Data.Length);
				}
				SendFinished(Deleted);
				return;
			}
			if (!_reading)
			{
				return;
			}
			if (property == IntPtr.Zero)
			{
				Finish(null);
				return;
			}
			if (peer.TakeProperty(Window, property) is not { } value)
			{
				return;
			}
			if (value.Type == peer.Atom("INCR"))
			{
				_incremental = new MemoryStream();
				return;
			}
			Finish(Encoding.UTF8.GetString(value.Data));
		}

		internal void OnPropertyNotify(IntPtr window, IntPtr atom, int state)
		{
			if (_incremental is null || window != Window || atom != peer.Atom("_PEER_DROP") || state != 0 /* PropertyNewValue */)
			{
				return;
			}
			if (peer.TakeProperty(Window, atom) is not { } chunk)
			{
				return;
			}
			if (chunk.Data.Length == 0)
			{
				var text = Encoding.UTF8.GetString(_incremental.ToArray());
				_incremental = null;
				Finish(text);
				return;
			}
			_incremental.Write(chunk.Data);
		}

		private void Finish(string? text)
		{
			_reading = false;
			Text = text;
			if (text is not null && RequireDelete)
			{
				// A careful target checks that the source supports DELETE first.
				peer.ConvertSelection(peer.Atom("XdndSelection"), peer.Atom("TARGETS"), peer.Atom("_PEER_TARGETS"), Window, _dropTime);
				return;
			}
			SendFinished(text is not null);
		}

		internal void FailPendingDrop()
		{
			if (Dropped && !SentFinished && _source != IntPtr.Zero)
			{
				SendFinished(false);
			}
		}

		private void SendFinished(bool accepted)
		{
			// A drop failed by the cleanup may still get its data or a TARGETS reply later: it is finished already.
			if (SentFinished)
			{
				return;
			}
			FinishedCount++;
			peer.SendClientMessage(_source, "XdndFinished", Window, (IntPtr)(accepted ? 1 : 0), accepted ? peer.Atom(FinishAction ?? action) : IntPtr.Zero);
			SentFinished = true;
		}
	}

	[DllImport(LibX11)] private static extern IntPtr XOpenDisplay(IntPtr name);
	[DllImport(LibX11)] private static extern int XCloseDisplay(IntPtr display);
	[DllImport(LibX11)] private static extern IntPtr XDefaultRootWindow(IntPtr display);
	[DllImport(LibX11)] private static extern IntPtr XInternAtom(IntPtr display, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int onlyIfExists);
	[DllImport(LibX11)] private static extern IntPtr XGetAtomName(IntPtr display, IntPtr atom);
	[DllImport(LibX11)] private static extern int XFree(IntPtr data);
	[DllImport(LibX11)] private static extern int XFlush(IntPtr display);
	[DllImport(LibX11)] private static extern int XSync(IntPtr display, int discard);
	[DllImport(LibX11)] private static extern int XPending(IntPtr display);
	[DllImport(LibX11)] private static extern int XNextEvent(IntPtr display, IntPtr ev);
	[DllImport(LibX11)] private static extern int XSendEvent(IntPtr display, IntPtr window, int propagate, IntPtr mask, IntPtr ev);
	[DllImport(LibX11)] private static extern IntPtr XCreateSimpleWindow(IntPtr display, IntPtr parent, int x, int y, uint width, uint height, uint borderWidth, IntPtr border, IntPtr background);
	[DllImport(LibX11)] private static extern int XDestroyWindow(IntPtr display, IntPtr window);
	[DllImport(LibX11)] private static extern int XMapRaised(IntPtr display, IntPtr window);
	[DllImport(LibX11)] private static extern int XChangeWindowAttributes(IntPtr display, IntPtr window, IntPtr valueMask, IntPtr attributes);
	[DllImport(LibX11)] private static extern int XSelectInput(IntPtr display, IntPtr window, IntPtr mask);
	[DllImport(LibX11)] private static extern int XQueryTree(IntPtr display, IntPtr window, out IntPtr root, out IntPtr parent, out IntPtr children, out int count);
	[DllImport(LibX11)] private static extern int XGetGeometry(IntPtr display, IntPtr drawable, out IntPtr root, out int x, out int y, out uint width, out uint height, out uint border, out uint depth);
	[DllImport(LibX11)] private static extern int XTranslateCoordinates(IntPtr display, IntPtr source, IntPtr destination, int x, int y, out int destinationX, out int destinationY, out IntPtr child);
	[DllImport(LibX11)] private static extern int XGetWindowProperty(IntPtr display, IntPtr window, IntPtr property, IntPtr offset, IntPtr length, int delete, IntPtr requestedType, out IntPtr actualType, out int actualFormat, out IntPtr count, out IntPtr bytesAfter, out IntPtr data);
	[DllImport(LibX11, EntryPoint = "XChangeProperty")] private static extern int XChangeProperty32(IntPtr display, IntPtr window, IntPtr property, IntPtr type, int format, int mode, IntPtr[] data, int count);
	[DllImport(LibX11, EntryPoint = "XChangeProperty")] private static extern int XChangeProperty8(IntPtr display, IntPtr window, IntPtr property, IntPtr type, int format, int mode, byte[] data, int count);
	[DllImport(LibX11)] private static extern int XSetSelectionOwner(IntPtr display, IntPtr selection, IntPtr owner, IntPtr time);
	[DllImport(LibX11)] private static extern IntPtr XGetSelectionOwner(IntPtr display, IntPtr selection);
	[DllImport(LibX11)] private static extern int XConvertSelection(IntPtr display, IntPtr selection, IntPtr target, IntPtr property, IntPtr requestor, IntPtr time);
	[DllImport(LibX11)] private static extern byte XKeysymToKeycode(IntPtr display, IntPtr keysym);
	[DllImport(LibXtst)] private static extern int XTestFakeMotionEvent(IntPtr display, int screen, int x, int y, IntPtr delay);
	[DllImport(LibXtst)] private static extern int XTestFakeButtonEvent(IntPtr display, uint button, int isPress, IntPtr delay);
	[DllImport(LibXtst)] private static extern int XTestFakeKeyEvent(IntPtr display, uint keycode, int isPress, IntPtr delay);
}
