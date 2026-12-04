// Licensed under the MIT License. See LICENSE in the project root for license information.

#nullable enable

using System;
using System.IO;

namespace Uno.UI.Runtime.X11;

/// <summary>The X requests that start a conversion. The reader sends them on its own connection; tests replace them.</summary>
internal interface IX11ConversionRequests
{
	void GrabServer();
	void UngrabServer();
	IntPtr GetSelectionOwner(IntPtr selection);
	void ConvertSelection(X11SelectionTransfer transfer, IntPtr time);
}

// The bookkeeping of one selection conversion (ICCCM 2.4 and 2.7.2), free of Xlib calls.
internal sealed class X11SelectionTransfer(IntPtr requestor, IntPtr selection, IntPtr target, IntPtr property, int maxBytes)
{
	private MemoryStream? _incremental;

	public IntPtr Requestor { get; } = requestor;
	public IntPtr Selection { get; } = selection;
	public IntPtr Target { get; } = target;
	public IntPtr Property { get; } = property;
	public int MaxBytes { get; } = maxBytes;

	public bool IsIncremental => _incremental is not null;

	/// <summary>
	/// A SelectionNotify answers this request only when it names the same requestor, selection and target, and either
	/// our property or None (a refusal). Each request uses its own requestor window and property, so a late reply or
	/// refusal to an earlier request that timed out is not taken for this one.
	/// </summary>
	public bool IsReply(IntPtr requestor, IntPtr selection, IntPtr target, IntPtr property)
		=> requestor == Requestor && selection == Selection && target == Target && (property == Property || IsRefusal(property));

	/// <summary>
	/// Sends the conversion when the selection has an owner, and only to <paramref name="expectedOwner"/> when one is named.
	/// Another client could take the selection between the owner check and the conversion, which the server would then
	/// send to the new owner: for an owner-bound read, the server is grabbed for those two requests and nothing else. A
	/// read of whoever owns the selection (the clipboard) needs no grab. False when nothing was sent.
	/// </summary>
	public bool ConvertIfOwned(IX11ConversionRequests requests, IntPtr expectedOwner, IntPtr time, Func<bool> stillWanted)
	{
		var bound = expectedOwner != IntPtr.Zero;
		if (bound)
		{
			requests.GrabServer();
		}
		try
		{
			var owner = requests.GetSelectionOwner(Selection);
			// The owner round trip took time: a read cancelled or past its deadline meanwhile sends nothing.
			if (owner == IntPtr.Zero || (bound && owner != expectedOwner) || !stillWanted())
			{
				return false;
			}
			requests.ConvertSelection(this, time);
			return true;
		}
		finally
		{
			if (bound)
			{
				requests.UngrabServer();
			}
		}
	}

	/// <summary>
	/// Records the type and format of one INCR chunk, the zero-length end included. ICCCM wants every chunk of a transfer
	/// to have the same type; false when this one differs from the earlier ones.
	/// </summary>
	public static bool TryAddChunkType(ref (IntPtr Type, int Format)? stream, IntPtr type, int format)
	{
		if (stream is { } known)
		{
			return known.Type == type && known.Format == format;
		}
		stream = (type, format);
		return true;
	}

	/// <summary>An owner that cannot convert answers with property None; one that converted names our property.</summary>
	public static bool IsRefusal(IntPtr replyProperty) => replyProperty == IntPtr.Zero;

	/// <summary>Size in memory of one item of a property of the given format: Xlib returns 32-bit items as C longs.</summary>
	public static int ItemSize(int format) => format switch
	{
		8 => 1,
		16 => sizeof(short),
		32 => IntPtr.Size,
		_ => 0,
	};

	/// <summary>How many more bytes the transfer may read.</summary>
	public long RemainingBytes => MaxBytes - (_incremental?.Length ?? 0);

	/// <summary>Whether a property of the given size can be read without passing the byte cap.</summary>
	public bool Fits(long bytes) => bytes >= 0 && bytes <= MaxBytes - (_incremental?.Length ?? 0);

	/// <summary>Starts an INCR transfer whose owner announced at least <paramref name="lowerBound"/> bytes.</summary>
	public bool BeginIncremental(long lowerBound)
	{
		if (!Fits(lowerBound))
		{
			return false;
		}
		_incremental = new MemoryStream((int)Math.Min(Math.Max(lowerBound, 0), 1024 * 1024));
		return true;
	}

	/// <summary>Appends one INCR chunk. False when the transfer would pass the byte cap.</summary>
	public bool TryAppend(ReadOnlySpan<byte> chunk)
	{
		if (_incremental is null)
		{
			throw new InvalidOperationException("Not an incremental transfer.");
		}
		if (!Fits(chunk.Length))
		{
			return false;
		}
		_incremental.Write(chunk);
		return true;
	}

	public byte[] IncrementalData => _incremental?.ToArray() ?? Array.Empty<byte>();
}
