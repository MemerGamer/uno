#nullable enable

using System;
using System.Collections.Generic;
using System.IO;

namespace Uno.UI.Composition.Drawing;

/// <summary>
/// The subpixel preference of the desktop environment (KDE's kdeglobals, GNOME's interface settings). Like the
/// fontconfig preference, it can only turn LCD text off or rule out an order: the display server decides whether a
/// window gets LCD text at all.
/// </summary>
internal readonly record struct LinuxDesktopTextPreference(DisplaySubpixelOrder Order, bool ExplicitNone)
{
	/// <summary>No preference: the desktop is unknown, did not answer, or does not set one.</summary>
	internal static readonly LinuxDesktopTextPreference Unset;

	internal bool IsSet => ExplicitNone || Order != DisplaySubpixelOrder.Unknown;

	/// <summary>The <c>XftSubPixel</c> entry of the <c>[General]</c> group of a kdeglobals file.</summary>
	internal static LinuxDesktopTextPreference FromKdeGlobals(string contents) => FromKdeGlobals([contents]);

	/// <summary>
	/// The <c>XftSubPixel</c> entry of a KConfig cascade of kdeglobals files, lowest priority first. A later file
	/// overrides an earlier one, unless the earlier one locked the entry, its group or the whole file with <c>[$i]</c>.
	/// </summary>
	internal static LinuxDesktopTextPreference FromKdeGlobals(IEnumerable<string> files)
	{
		var result = Unset;
		foreach (var contents in files)
		{
			var (value, locked) = ReadKdeGlobals(contents);
			if (value is { } preference)
			{
				result = preference;
			}
			if (locked)
			{
				break;
			}
		}
		return result;
	}

	private static (LinuxDesktopTextPreference? Value, bool Locked) ReadKdeGlobals(string contents)
	{
		using var reader = new StringReader(contents);
		var general = false;
		var inGroup = false;
		var groupLocked = false;
		LinuxDesktopTextPreference? value = null;
		var locked = false;
		while (reader.ReadLine() is { } line)
		{
			line = line.Trim();
			if (line.Length == 0 || line[0] is '#' or ';')
			{
				continue;
			}
			if (!inGroup && line.StartsWith("[$", StringComparison.Ordinal))
			{
				// A bare "[$i]" before the first group locks the whole file.
				locked |= line.Contains('i');
			}
			else if (line[0] == '[')
			{
				inGroup = true;
				// "[General]" or "[General][$i]": the flags follow the group name.
				var flags = line.IndexOf("[$", StringComparison.Ordinal);
				general = (flags < 0 ? line : line[..flags]) == "[General]";
				groupLocked = general && flags >= 0 && line[flags..].Contains('i');
				locked |= groupLocked;
			}
			else if (general)
			{
				var separator = line.IndexOf('=');
				if (separator <= 0)
				{
					continue;
				}
				// "XftSubPixel[$i]=none": the flags follow the key.
				var key = line[..separator].Trim();
				var flags = key.IndexOf("[$", StringComparison.Ordinal);
				if ((flags < 0 ? key : key[..flags].TrimEnd()) == "XftSubPixel")
				{
					value = Parse(line[(separator + 1)..]);
					locked |= groupLocked || (flags >= 0 && key[flags..].Contains('i'));
				}
			}
		}
		return (value, locked);
	}

	/// <summary>GNOME's <c>font-antialiasing</c> (none, grayscale, rgba) and <c>font-rgba-order</c> settings.</summary>
	internal static LinuxDesktopTextPreference FromGnome(string? antialiasing, string? rgbaOrder)
		=> antialiasing?.Trim().ToLowerInvariant() switch
		{
			"none" or "grayscale" => new(DisplaySubpixelOrder.Unknown, ExplicitNone: true),
			"rgba" => Parse(rgbaOrder),
			_ => Unset,
		};

	private static LinuxDesktopTextPreference Parse(string? value)
		=> LinuxTextGeometry.TryParse(value, out var order, out var explicitNone) ? new(order, explicitNone) : Unset;
}
