using DLS.Game;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	public static class NoteEditMenu
	{
		const int MaxLength = 60;
		static readonly UIHandle ID_TextField = new("NoteEditMenu_TextField");
		static readonly string[] ButtonNames = { "CANCEL", "DELETE", "SAVE" };
		static readonly bool[] StatesNew = { true, false, true };
		static readonly bool[] StatesExisting = { true, true, true };

		public static void OnMenuOpened()
		{
			InputFieldState state = UI.GetInputFieldState(ID_TextField);
			state.SetText(StickyNotes.EditTarget?.Text ?? string.Empty);
			state.SelectAll();
		}

		public static void DrawMenu()
		{
			UI.DrawFullscreenPanel(DrawSettings.ActiveUITheme.MenuBackgroundOverlayCol);
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			InputFieldTheme inputTheme = theme.ChipNameInputField;
			Draw.ID panelID = UI.ReservePanel();

			using (UI.BeginBoundsScope(true))
			{
				Vector2 size = new(UI.Width * 0.6f, 4);
				string placeholder = "Type your note";
				InputFieldState state = UI.InputField(ID_TextField, inputTheme, UI.Centre + Vector2.up * 5, size, placeholder, Anchor.Centre, 1, s => s.Length <= MaxLength, true);
				Bounds2D fieldBounds = UI.PrevBounds;

				int button = UI.HorizontalButtonGroup(ButtonNames, StickyNotes.EditTarget == null ? StatesNew : StatesExisting, theme.ButtonTheme, fieldBounds.BottomLeft + Vector2.down * 0.8f, fieldBounds.Width, DrawSettings.DefaultButtonSpacing, 0, Anchor.TopLeft);
				MenuHelper.DrawReservedMenuPanel(panelID, UI.GetCurrentBoundsScope());

				if (KeyboardShortcuts.CancelShortcutTriggered || button == 0) Close();
				else if (button == 1)
				{
					StickyNotes.Delete();
					Close();
				}
				else if (KeyboardShortcuts.ConfirmShortcutTriggered || button == 2)
				{
					StickyNotes.Commit(state.text);
					Close();
				}
			}
		}

		static void Close() => UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
	}
}
