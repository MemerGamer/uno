#nullable enable

using System;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;
using Uno.Foundation.Logging;
using Uno.UI.Composition.Drawing;
using Uno.UI.Runtime.Linux.DBus;

namespace Uno.UI.Runtime.Linux;

internal static class LinuxDesktopTextGeometry
{
	internal static Task<LinuxTextGeometry> Current { get; } = ReadAsync();

	// Render again if the portal response arrives after the window's first frame.
	internal static async Task InvalidateWhenReadyAsync(Action invalidate)
	{
		if (!Current.IsCompleted && await Current.ConfigureAwait(false) != LinuxTextGeometry.Unknown)
		{
			invalidate();
		}
	}

	private static async Task<LinuxTextGeometry> ReadAsync()
	{
		if (!LinuxFontRenderingSettings.Enabled || LinuxFontRenderingSettings.Current.GetConfiguredGeometry() != LinuxTextGeometry.Unknown)
		{
			return LinuxTextGeometry.Unknown;
		}

		if (KdeTextGeometry.IsDesktop("KDE") && KdeTextGeometry.Read() is { } kde && kde != LinuxTextGeometry.Unknown)
		{
			return kde;
		}

		if (!KdeTextGeometry.IsDesktop("GNOME") || DBusAddress.Session is not { } address)
		{
			return LinuxTextGeometry.Unknown;
		}

		try
		{
			using var connection = new DBusConnection(address);
			await connection.ConnectAsync().ConfigureAwait(false);
			var settings = new DBusService(connection, "org.freedesktop.portal.Desktop").CreateSettings("/org/freedesktop/portal/desktop");
			const string Interface = "org.gnome.desktop.interface";
			var antialias = (await settings.ReadOneAsync(Interface, "font-antialiasing").ConfigureAwait(false)).GetString();
			if (antialias is "grayscale" or "none")
			{
				return new(DisplaySubpixelOrder.Unknown, LinuxTextGeometrySource.Gnome, ExplicitNone: true);
			}
			if (antialias == "rgba")
			{
				var order = (await settings.ReadOneAsync(Interface, "font-rgba-order").ConfigureAwait(false)).GetString();
				return LinuxTextGeometry.Parse(order, LinuxTextGeometrySource.Gnome) ?? LinuxTextGeometry.Unknown;
			}
		}
		catch (Exception error)
		{
			var log = typeof(LinuxDesktopTextGeometry).Log();
			if (log.IsEnabled(LogLevel.Debug))
			{
				log.Debug($"Could not read the desktop text geometry from the settings portal: {error}");
			}
		}

		return LinuxTextGeometry.Unknown;
	}
}
