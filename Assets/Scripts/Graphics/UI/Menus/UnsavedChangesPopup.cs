using System;
using DLS.Game;
using DLS.SaveSystem;
using Seb.Helpers;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	public static class UnsavedChangesPopup
	{
		static Action<bool> onClosedCallback; // false = cancel, true = continue
		static readonly string[] buttonNames = { "SAVE", "DISCARD" };
		static readonly bool[] buttonStates = { true, true };

		public static void DrawMenu()
		{
			MenuHelper.DrawBackgroundOverlay();

			string text = "This chip has unsaved changes.\nSave them before you leave?";
			Vector2 textPos = UI.Centre + Vector2.up * 5;

			using (UI.BeginBoundsScope(true))
			{
				Draw.ID panelID = UI.ReservePanel();
				Draw.ID textBGPanelID = UI.ReservePanel();
				UI.DrawText(text, DrawSettings.ActiveUITheme.FontRegular, DrawSettings.ActiveUITheme.FontSizeRegular, textPos, Anchor.TextCentre, new Color(1, 0.4f, 0.45f));
				UI.ModifyPanel(textBGPanelID, Bounds2D.Grow(UI.PrevBounds, 1.5f), ColHelper.MakeCol(0.11f));

				float width = UI.PrevBounds.Width;
				Vector2 topLeft = UI.PrevBounds.BottomLeft + Vector2.down * 2.5f;
				int button = UI.HorizontalButtonGroup(buttonNames, buttonStates, DrawSettings.ActiveUITheme.ButtonTheme, topLeft, width, DrawSettings.DefaultButtonSpacing, 0, Anchor.TopLeft);
				UI.DrawText("Esc to stay here", DrawSettings.ActiveUITheme.FontRegular, DrawSettings.ActiveUITheme.FontSizeRegular * 0.8f, new Vector2(UI.Centre.x, UI.PrevBounds.Bottom - 2), Anchor.TextCentre, new Color(1, 1, 1, 0.5f));

				MenuHelper.DrawReservedMenuPanel(panelID, UI.GetCurrentBoundsScope());

				if (KeyboardShortcuts.CancelShortcutTriggered) Close(false);
				else if (button == 0 || KeyboardShortcuts.ConfirmShortcutTriggered) SaveAndContinue();
				else if (button == 1) Close(true);
			}
		}

		static void Close(bool proceed)
		{
			UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
			onClosedCallback?.Invoke(proceed);
		}

		static void SaveAndContinue()
		{
			Project project = Project.ActiveProject;
			if (project.ChipHasBeenSavedBefore)
			{
				project.SaveFromDescription(DescriptionCreator.CreateChipDescription(project.ViewedChip));
				Close(true);
			}
			else
			{
				// It needs a name first: finish leaving once the save menu is done
				Action<bool> callback = onClosedCallback;
				ChipSaveMenu.AfterSave = () => callback?.Invoke(true);
				UIDrawer.SetActiveMenu(UIDrawer.MenuType.ChipSave);
			}
		}

		public static void OpenPopup(Action<bool> callback)
		{
			DLS.Game.Autosave.WriteNow();
			ChipSaveMenu.AfterSave = null;
			onClosedCallback = callback;
			UIDrawer.SetActiveMenu(UIDrawer.MenuType.UnsavedChanges);
		}
	}
}
