using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class CustomBuild
{
	// Builds to a folder named "digital-logic-sim-build" next to the project folder.
	public static void Windows()
	{
		string output = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "digital-logic-sim-build", "Digital-Logic-Sim.exe"));
		BuildReport report = BuildPipeline.BuildPlayer(
			new[] { "Assets/Build/DLS.unity" },
			output,
			BuildTarget.StandaloneWindows64,
			BuildOptions.None);
		EditorApplication.Exit(report.summary.result == BuildResult.Succeeded ? 0 : 1);
	}
}
