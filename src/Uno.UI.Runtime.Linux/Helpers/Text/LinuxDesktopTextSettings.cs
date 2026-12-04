#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;
using Uno.Foundation.Logging;
using Uno.UI.Composition.Drawing;
using Uno.UI.Runtime.Linux.DBus;

namespace Uno.UI.Runtime.Linux;

/// <summary>
/// Reads the desktop environment's subpixel preference once, for hosts that follow the desktop font settings: KDE's
/// kdeglobals, or GNOME's interface settings through the settings portal. It only refines what fontconfig says.
/// </summary>
internal static class LinuxDesktopTextSettings
{
	// Nothing waits for the answer: it is applied whenever it arrives. The deadline only ends a call that never returns.
	private static readonly TimeSpan PortalDeadline = TimeSpan.FromSeconds(30);
	private static Task<LinuxDesktopTextPreference>? _read;

	/// <summary>The preference once read; <see cref="LinuxDesktopTextPreference.Unset"/> until then or when there is none.</summary>
	internal static LinuxDesktopTextPreference Current
		=> Volatile.Read(ref _read) is { IsCompletedSuccessfully: true } read ? read.Result : LinuxDesktopTextPreference.Unset;

	/// <summary>Starts the read. <paramref name="invalidate"/> runs if a preference arrives after this call.</summary>
	internal static void Start(Action invalidate)
	{
		if (!LinuxFontRenderingSettings.Enabled)
		{
			return;
		}
		var read = LazyInitializer.EnsureInitialized(ref _read, static () => Task.Run(ReadAsync));
		if (!read.IsCompleted)
		{
			_ = read.ContinueWith(
				task =>
				{
					if (task.IsCompletedSuccessfully && task.Result.IsSet)
					{
						// Nothing observes this continuation: a window closed in the meantime mustn't surface as an
						// unobserved task exception.
						try
						{
							invalidate();
						}
						catch (Exception error)
						{
							var log = typeof(LinuxDesktopTextSettings).Log();
							if (log.IsEnabled(LogLevel.Debug))
							{
								log.Debug($"Could not redraw for the desktop subpixel preference: {error.Message}");
							}
						}
					}
				},
				CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
		}
	}

	private static async Task<LinuxDesktopTextPreference> ReadAsync()
	{
		try
		{
			if (IsDesktop("KDE"))
			{
				return ReadKde();
			}
			if (IsDesktop("GNOME"))
			{
				return await ReadGnomeAsync().ConfigureAwait(false);
			}
		}
		catch (Exception error)
		{
			var log = typeof(LinuxDesktopTextSettings).Log();
			if (log.IsEnabled(LogLevel.Debug))
			{
				log.Debug($"Could not read the desktop subpixel preference: {error.Message}");
			}
		}
		return LinuxDesktopTextPreference.Unset;
	}

	private static bool IsDesktop(string name)
		=> Array.Exists((Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? string.Empty).Split(':'),
			part => part.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));

	private static LinuxDesktopTextPreference ReadKde()
	{
		var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
		if (string.IsNullOrEmpty(configHome))
		{
			var home = Environment.GetEnvironmentVariable("HOME");
			if (string.IsNullOrEmpty(home))
			{
				return LinuxDesktopTextPreference.Unset;
			}
			configHome = Path.Combine(home, ".config");
		}
		// KConfig's cascade, lowest priority first: the system directories, Plasma's kdedefaults (the highest-priority
		// system directory, inside the user's configuration), then the user's file.
		var dirs = Environment.GetEnvironmentVariable("XDG_CONFIG_DIRS");
		var files = new List<string>();
		foreach (var dir in Enumerable.Reverse((string.IsNullOrEmpty(dirs) ? "/etc/xdg" : dirs).Split(':', StringSplitOptions.RemoveEmptyEntries)))
		{
			AddIfExists(files, Path.Combine(dir, "kdeglobals"));
		}
		AddIfExists(files, Path.Combine(configHome, "kdedefaults", "kdeglobals"));
		AddIfExists(files, Path.Combine(configHome, "kdeglobals"));
		return LinuxDesktopTextPreference.FromKdeGlobals(files);

		static void AddIfExists(List<string> files, string path)
		{
			if (File.Exists(path))
			{
				files.Add(File.ReadAllText(path));
			}
		}
	}

	private static async Task<LinuxDesktopTextPreference> ReadGnomeAsync()
	{
		if (DBusAddress.Session is not { } address)
		{
			return LinuxDesktopTextPreference.Unset;
		}
		using var connection = new DBusConnection(address);
		// Disposing the connection fails the pending call, so a portal that never answers doesn't keep it open.
		using var deadline = new CancellationTokenSource(PortalDeadline);
		using var registration = deadline.Token.Register(connection.Dispose);
		await connection.ConnectAsync().ConfigureAwait(false);
		var settings = new DBusService(connection, "org.freedesktop.portal.Desktop").CreateSettings("/org/freedesktop/portal/desktop");
		const string Interface = "org.gnome.desktop.interface";
		var antialiasing = (await settings.ReadOneAsync(Interface, "font-antialiasing").ConfigureAwait(false)).GetString();
		var order = antialiasing == "rgba"
			? (await settings.ReadOneAsync(Interface, "font-rgba-order").ConfigureAwait(false)).GetString()
			: null;
		return LinuxDesktopTextPreference.FromGnome(antialiasing, order);
	}
}
