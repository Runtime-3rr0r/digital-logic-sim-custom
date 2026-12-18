using System;
using System.Diagnostics;
using System.IO;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace DLS.Game
{
	// Opens/closes the community search sidebar (a separate small app which docks itself to the game window)
	public static class SearchPanel
	{
		static Process process;

		public static void Toggle()
		{
			try
			{
				if (process != null && !process.HasExited)
				{
					process.Kill();
					process = null;
					return;
				}

				string exe = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "SearchPanel", "dls-search.exe"));
				int gamePid = Process.GetCurrentProcess().Id;
				process = Process.Start(new ProcessStartInfo(exe, gamePid.ToString()) { UseShellExecute = false });
			}
			catch (Exception e)
			{
				Debug.LogError("Search panel: " + e);
				process = null;
			}
		}
	}
}
