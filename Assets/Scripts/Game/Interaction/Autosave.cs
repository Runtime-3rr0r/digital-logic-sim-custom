using System;
using System.IO;
using DLS.Description;
using DLS.Graphics;
using DLS.SaveSystem;
using DLS.Simulation;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Game
{
	// Keeps a copy of unsaved work, and offers to restore it next time the project is opened
	public static class Autosave
	{
		const float IntervalSeconds = 10;
		static float nextTime;
		static DevChipInstance lastWritten;
		static ChipDescription pending;
		static string pendingName;
		static bool quitHooked;

		static string PathFor(Project project) => Path.Combine(SavePaths.GetProjectPath(project.description.ProjectName), "Autosave.txt");

		public static void OnProjectOpened(Project project)
		{
			pending = null;
			lastWritten = null;
			nextTime = 0;
			if (!quitHooked)
			{
				quitHooked = true;
				Application.quitting += WriteNow;
			}

			try
			{
				string path = PathFor(project);
				if (!File.Exists(path)) return;
				string data = File.ReadAllText(path);
				int split = data.IndexOf('\n');
				string name = data.Substring(0, split);
				ChipDescription desc = Serializer.DeserializeChipDescription(data.Substring(split + 1));
				if (desc == null) return;
				if (project.chipLibrary.TryGetChipDescription(name, out ChipDescription saved) && !Saver.HasUnsavedChanges(saved, desc)) return;
				pending = desc;
				pendingName = name;
			}
			catch (Exception e)
			{
				Debug.LogError(e);
			}
		}

		public static void Update(Project project)
		{
			if (Time.unscaledTime < nextTime) return;
			nextTime = Time.unscaledTime + IntervalSeconds;
			WriteNow();
		}

		public static void WriteNow()
		{
			Project project = Project.ActiveProject;
			if (project == null || project.controller == null || pending != null || !project.CanEditViewedChip) return;
			if (UIDrawer.ActiveMenu == UIDrawer.MenuType.MainMenu) return;

			try
			{
				DevChipInstance chip = project.ViewedChip;
				string path = PathFor(project);
				if (project.ActiveChipHasUnsavedChanges())
				{
					// Don't snapshot a half-finished move or placement
					if (project.controller.IsPlacingOrMovingElementOrCreatingWire) return;
					string json = Serializer.SerializeChipDescription(DescriptionCreator.CreateChipDescription(chip));
					File.WriteAllText(path + ".tmp", chip.ChipName + "\n" + json);
					if (File.Exists(path)) File.Delete(path);
					File.Move(path + ".tmp", path);
					lastWritten = chip;
				}
				else if (lastWritten == chip)
				{
					// The work has been saved properly since we last wrote it
					if (File.Exists(path)) File.Delete(path);
					lastWritten = null;
				}
			}
			catch (Exception e)
			{
				Debug.LogError(e);
			}
		}

		public static void DrawBanner(Project project)
		{
			if (pending == null) return;

			string what = string.IsNullOrEmpty(pendingName) ? "a new chip" : pendingName;
			Draw.ID panelID = UI.ReservePanel();
			using (UI.BeginBoundsScope(true))
			{
				ButtonTheme theme = MenuHelper.Theme.ButtonTheme;
				float width = 38;
				Vector2 topLeft = new(UI.Centre.x - width / 2, UI.Height - 1.5f);
				UI.Button("Unsaved work found: " + what, DrawSettings.ActiveUITheme.ChipButton, topLeft, new Vector2(width, 2.2f), true, false, false, Anchor.TopLeft, true, 1, true);
				int choice = MenuHelper.DrawButtonPair("RESTORE", "DISMISS", UI.PrevBounds.BottomLeft + Vector2.down * 0.5f, width, false);
				MenuHelper.DrawReservedMenuPanel(panelID, UI.GetCurrentBoundsScope());

				if (choice == 0) Restore(project);
				else if (choice == 1) Resolve(project);
			}
		}

		static void Restore(Project project)
		{
			project.controller.CancelEverything();
			project.chipLibrary.TryGetChipDescription(pendingName, out ChipDescription saved);
			(DevChipInstance chip, _) = DevChipInstance.LoadFromDescriptionTest(pending, project.chipLibrary);
			chip.LastSavedDescription = saved;
			chip.SetSimChip(Simulator.BuildSimChip(pending, project.chipLibrary));
			project.SetNewActiveDevChip(chip);
			Resolve(project);
		}

		// Keep the file around under another name, just in case
		static void Resolve(Project project)
		{
			string path = PathFor(project);
			try
			{
				File.Copy(path, path + ".prev", true);
				File.Delete(path);
			}
			catch (Exception e)
			{
				Debug.LogError(e);
			}

			pending = null;
		}
	}
}
