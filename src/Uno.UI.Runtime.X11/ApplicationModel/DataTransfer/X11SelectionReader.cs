// Licensed under the MIT License. See LICENSE in the project root for license information.

#nullable enable

using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using Uno.Foundation.Logging;

namespace Uno.UI.Runtime.X11;

internal readonly record struct X11SelectionData(IntPtr Type, int Format, byte[] Bytes);

/// <summary>
/// Converts X selections (CLIPBOARD, XdndSelection) on a connection of its own, so a read never takes events from a
/// host window's queue and a slow or silent owner only blocks the caller that asked.
/// </summary>
/// <remarks>
/// Every request uses a requestor window and a property of its own and only accepts the SelectionNotify that names
/// them, so a late reply or refusal to an earlier request that gave up is never taken for a later one. Reads are
/// bounded by an overall deadline (INCR included, not restarted per chunk), a byte cap and the caller's cancellation
/// token. A caller that knows which client must own the selection (a drag source) names it, and the read is refused
/// once another client owns it.
/// </remarks>
internal sealed unsafe class X11SelectionReader
{
	internal const int MaxBytes = 64 * 1024 * 1024;
	internal static readonly TimeSpan TargetsTimeout = TimeSpan.FromSeconds(2);
	internal static readonly TimeSpan DataTimeout = TimeSpan.FromSeconds(10);

	// Properties are reused round robin: atoms live as long as the X server, so one per request would leak.
	private const int PropertyCount = 8;
	private const int PollIntervalMS = 50;

	private static readonly Logger _logger = typeof(X11SelectionReader).Log();
	private static readonly Lazy<X11SelectionReader?> _instance = new(Create, LazyThreadSafetyMode.ExecutionAndPublication);

	private readonly SemaphoreSlim _gate = new(1, 1);
	private readonly IntPtr _display;
	private readonly IntPtr _root;
	private readonly int _fd;
	private readonly IntPtr[] _properties;
	private readonly IntPtr _incr;
	private readonly IntPtr _targets;
	private int _nextProperty;

	private X11SelectionReader(IntPtr display)
	{
		_display = display;
		_root = XLib.XDefaultRootWindow(display);
		_properties = new IntPtr[PropertyCount];
		for (var i = 0; i < PropertyCount; i++)
		{
			_properties[i] = X11Helper.GetAtom(display, string.Create(CultureInfo.InvariantCulture, $"_UNO_SELECTION_{i}"));
		}
		_incr = X11Helper.GetAtom(display, X11Helper.INCR);
		_targets = X11Helper.GetAtom(display, X11Helper.TARGETS);
		_fd = XLib.XConnectionNumber(display);
		_ = XLib.XFlush(display);
	}

	/// <summary>The process-wide reader, or null when the X server cannot be reached.</summary>
	public static X11SelectionReader? Instance => _instance.Value;

	private static X11SelectionReader? Create()
	{
		var display = XLib.XOpenDisplay(IntPtr.Zero);
		if (display == IntPtr.Zero)
		{
			if (_logger.IsEnabled(LogLevel.Error))
			{
				_logger.Error("Cannot open an X connection for selection reads.");
			}
			return null;
		}
		using (X11Helper.XLock(display))
		{
			return new X11SelectionReader(display);
		}
	}

	/// <summary>Reads the TARGETS of a selection, or an empty list when the owner refuses or does not answer in time.</summary>
	public IntPtr[] ReadTargets(IntPtr selection, CancellationToken ct = default, IntPtr owner = default, IntPtr time = default)
	{
		if (Read(selection, _targets, TargetsTimeout, ct, owner, time) is not { Format: 32 } data)
		{
			return Array.Empty<IntPtr>();
		}
		return MemoryMarshal.Cast<byte, IntPtr>(data.Bytes.AsSpan()).ToArray();
	}

	/// <summary>
	/// Converts <paramref name="selection"/> to <paramref name="target"/>. Null when the selection has no owner, the
	/// owner refuses, the deadline passes, the data passes <see cref="MaxBytes"/> or <paramref name="ct"/> is cancelled.
	/// </summary>
	/// <param name="owner">When set, the window that must own the selection; another owner's data is never read.</param>
	/// <param name="time">The timestamp of the event that asked for the data (CurrentTime when zero).</param>
	public X11SelectionData? Read(IntPtr selection, IntPtr target, TimeSpan timeout, CancellationToken ct = default, IntPtr owner = default, IntPtr time = default)
	{
		var deadline = Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
		try
		{
			if (!_gate.Wait(timeout, ct))
			{
				return null;
			}
		}
		catch (OperationCanceledException)
		{
			return null;
		}
		try
		{
			using var xLock = X11Helper.XLock(_display);
			var property = _properties[_nextProperty];
			_nextProperty = (_nextProperty + 1) % PropertyCount;
			// Never mapped. PropertyNotify announces INCR chunks; SelectionNotify is not maskable.
			var requestor = XLib.XCreateSimpleWindow(_display, _root, 0, 0, 1, 1, 0, IntPtr.Zero, IntPtr.Zero);
			_ = XLib.XSelectInput(_display, requestor, (IntPtr)XEventMask.PropertyChangeMask);
			var transfer = new X11SelectionTransfer(requestor, selection, target, property, MaxBytes);
			try
			{
				return ReadCore(transfer, owner, time, deadline, ct);
			}
			finally
			{
				// Also ends an INCR transfer we gave up on: the owner can no longer write to the requestor and stops.
				_ = XLib.XDestroyWindow(_display, requestor);
				_ = XLib.XFlush(_display);
			}
		}
		finally
		{
			_gate.Release();
		}
	}

	private sealed class ConversionRequests(IntPtr display) : IX11ConversionRequests
	{
		public void GrabServer() => _ = XLib.XGrabServer(display);

		public void UngrabServer()
		{
			_ = XLib.XUngrabServer(display);
			_ = XLib.XFlush(display);
		}

		public IntPtr GetSelectionOwner(IntPtr selection) => XLib.XGetSelectionOwner(display, selection);

		public void ConvertSelection(X11SelectionTransfer transfer, IntPtr time)
		{
			_ = XLib.XConvertSelection(display, transfer.Selection, transfer.Target, transfer.Property, transfer.Requestor, time);
			_ = XLib.XFlush(display);
		}
	}

	private X11SelectionData? ReadCore(X11SelectionTransfer transfer, IntPtr expectedOwner, IntPtr time, long deadline, CancellationToken ct)
	{
		// Events left from an earlier request that gave up only concern that request's requestor.
		while (XLib.XPending(_display) > 0)
		{
			_ = XLib.XNextEvent(_display, out _);
		}
		if (ct.IsCancellationRequested || Stopwatch.GetTimestamp() >= deadline)
		{
			return null;
		}

		// The server is grabbed for the owner check and the conversion only, never while waiting for the reply.
		if (!transfer.ConvertIfOwned(new ConversionRequests(_display), expectedOwner, time,
			() => !ct.IsCancellationRequested && Stopwatch.GetTimestamp() < deadline))
		{
			return null;
		}

		XEvent ev;
		while (true)
		{
			if (!WaitForEvent(out ev, deadline, ct, transfer, "SelectionNotify"))
			{
				return null;
			}
			if (ev.type == XEventName.SelectionNotify
				&& transfer.IsReply(ev.SelectionEvent.requestor, ev.SelectionEvent.selection, ev.SelectionEvent.target, ev.SelectionEvent.property))
			{
				break;
			}
		}
		if (X11SelectionTransfer.IsRefusal(ev.SelectionEvent.property))
		{
			return null;
		}

		if (!GetPropertySize(transfer.Requestor, transfer.Property, out var type, out var size))
		{
			return null;
		}

		if (type != _incr)
		{
			if (!transfer.Fits(size))
			{
				LogCap(transfer, size);
				return null;
			}
			return TakeProperty(transfer, out _);
		}

		// INCR (ICCCM 2.7.2): the property holds a lower bound of the size. Deleting it asks for the first chunk.
		_ = XLib.XGetWindowProperty(_display, transfer.Requestor, transfer.Property, IntPtr.Zero, 1, true, X11Helper.AnyPropertyType,
			out _, out var headerFormat, out var headerItems, out _, out var header);
		var lowerBound = header != IntPtr.Zero && headerFormat == 32 && headerItems > 0 ? (long)(uint)Marshal.ReadIntPtr(header) : 0;
		if (header != IntPtr.Zero)
		{
			_ = XLib.XFree(header);
		}
		if (!transfer.BeginIncremental(lowerBound))
		{
			LogCap(transfer, lowerBound);
			return null;
		}
		_ = XLib.XFlush(_display);

		(IntPtr Type, int Format)? stream = null;
		while (true)
		{
			if (!WaitForEvent(out ev, deadline, ct, transfer, "INCR chunk"))
			{
				return null;
			}
			if (ev.type != XEventName.PropertyNotify
				|| ev.PropertyEvent.window != transfer.Requestor
				|| ev.PropertyEvent.atom != transfer.Property
				|| ev.PropertyEvent.state != X11Helper.PropertyNewValue)
			{
				continue;
			}
			if (!GetPropertySize(transfer.Requestor, transfer.Property, out _, out var chunkSize))
			{
				// Already read: the notification of an earlier change.
				continue;
			}
			if (!transfer.Fits(chunkSize))
			{
				LogCap(transfer, chunkSize);
				return null;
			}
			if (TakeProperty(transfer, out var tooLarge) is not { } chunk)
			{
				if (tooLarge)
				{
					// The owner grew the chunk after its size was checked.
					LogCap(transfer, chunkSize);
					return null;
				}
				continue;
			}
			// The type and format come from the chunks actually read, the zero-length end included, and must agree.
			if (!X11SelectionTransfer.TryAddChunkType(ref stream, chunk.Type, chunk.Format))
			{
				return null;
			}
			if (chunk.Bytes.Length == 0)
			{
				// A zero-length chunk ends the transfer.
				return new X11SelectionData(stream!.Value.Type, stream.Value.Format, transfer.IncrementalData);
			}
			if (!transfer.TryAppend(chunk.Bytes))
			{
				LogCap(transfer, chunk.Bytes.Length);
				return null;
			}
			// Reading the chunk deleted the property, which asks the owner for the next one.
			_ = XLib.XFlush(_display);
		}
	}

	// The type and size in bytes of a property, without reading it. False when the property does not exist.
	private bool GetPropertySize(IntPtr window, IntPtr property, out IntPtr type, out long size)
	{
		_ = XLib.XGetWindowProperty(_display, window, property, IntPtr.Zero, IntPtr.Zero, false, X11Helper.AnyPropertyType,
			out type, out _, out _, out var bytesAfter, out var prop);
		if (prop != IntPtr.Zero)
		{
			_ = XLib.XFree(prop);
		}
		size = (long)bytesAfter;
		return type != IntPtr.Zero;
	}

	// Reads and deletes a property.
	// Reads and deletes the transfer's property, never more than the byte cap allows: the owner may have grown it since
	// its size was checked, and the server then returns at most the requested length and leaves the rest.
	private X11SelectionData? TakeProperty(X11SelectionTransfer transfer, out bool tooLarge)
	{
		tooLarge = false;
		var units = (IntPtr)Math.Min((transfer.RemainingBytes + 3) / 4, X11Helper.LONG_LENGTH.ToInt64());
		_ = XLib.XGetWindowProperty(_display, transfer.Requestor, transfer.Property, IntPtr.Zero, units, true, X11Helper.AnyPropertyType,
			out var type, out var format, out var nitems, out var bytesAfter, out var prop);
		try
		{
			if (type == IntPtr.Zero)
			{
				return null;
			}
			var length = (long)nitems * X11SelectionTransfer.ItemSize(format);
			if (bytesAfter != IntPtr.Zero || !transfer.Fits(length))
			{
				tooLarge = true;
				// Larger than the cap: the property is left in place and dropped with the requestor window.
				return null;
			}
			var bytes = new byte[(int)length];
			if (length > 0)
			{
				Marshal.Copy(prop, bytes, 0, (int)length);
			}
			return new X11SelectionData(type, format, bytes);
		}
		finally
		{
			if (prop != IntPtr.Zero)
			{
				_ = XLib.XFree(prop);
			}
		}
	}

	// Waits for the next event of this connection. False once the deadline passed or the read was cancelled, checked
	// before every event: an owner that keeps sending unrelated events can't hold the read past its deadline.
	private bool WaitForEvent(out XEvent ev, long deadline, CancellationToken ct, X11SelectionTransfer transfer, string waitingFor)
	{
		while (true)
		{
			var remaining = deadline - Stopwatch.GetTimestamp();
			if (remaining <= 0 || ct.IsCancellationRequested)
			{
				if (remaining <= 0 && _logger.IsEnabled(LogLevel.Warning))
				{
					_logger.Warn($"The owner of {AtomName(transfer.Selection)} did not send the {waitingFor} for {AtomName(transfer.Target)} in time.");
				}
				ev = default;
				return false;
			}
			if (XLib.XPending(_display) > 0)
			{
				_ = XLib.XNextEvent(_display, out ev);
				return true;
			}
			var timeout = (int)Math.Clamp(remaining * 1000 / Stopwatch.Frequency, 1, PollIntervalMS);
			var poll = new X11Helper.Pollfd { fd = _fd, events = X11Helper.POLLIN };
			_ = X11Helper.poll(&poll, 1, timeout);
		}
	}

	private void LogCap(X11SelectionTransfer transfer, long size)
	{
		if (_logger.IsEnabled(LogLevel.Warning))
		{
			_logger.Warn($"Dropped the {AtomName(transfer.Target)} data of {AtomName(transfer.Selection)}: {size} more bytes would pass the {transfer.MaxBytes} byte limit.");
		}
	}

	private string AtomName(IntPtr atom) => atom == IntPtr.Zero ? "None" : XLib.GetAtomName(_display, atom);
}
