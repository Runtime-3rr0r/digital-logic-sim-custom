using DLS.Game;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	// Renames a pin on one placed sub-chip only (the saved chip's own pin name is untouched)
	public static class PinLabelMenu
	{
		const int MaxLength = 24;
		static readonly UIHandle ID_NameField = new("PinLabelMenu_NameField");
		static readonly string[] ButtonNames = { "CANCEL", "RESET", "SAVE" };
		static readonly bool[] ButtonStates = { true, true, true };
		static PinInstance pin;

		public static void OnMenuOpened()
		{
			pin = (PinInstance)ContextMenu.interactionContext;
			InputFieldState state = UI.GetInputFieldState(ID_NameField);
			state.SetText(pin.Name);
			state.SelectAll();
		}

		public static void DrawMenu()
		{
			UI.DrawFullscreenPanel(DrawSettings.ActiveUITheme.MenuBackgroundOverlayCol);
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			Draw.ID panelID = UI.ReservePanel();

			using (UI.BeginBoundsScope(true))
			{
				Vector2 size = new(UI.Width * 0.4f, 4);
				InputFieldState state = UI.InputField(ID_NameField, theme.ChipNameInputField, UI.Centre + Vector2.up * 5, size, pin.DefaultName, Anchor.Centre, 1, s => s.Length <= MaxLength, true);
				Bounds2D fieldBounds = UI.PrevBounds;

				int button = UI.HorizontalButtonGroup(ButtonNames, ButtonStates, theme.ButtonTheme, fieldBounds.BottomLeft + Vector2.down * 0.8f, fieldBounds.Width, DrawSettings.DefaultButtonSpacing, 0, Anchor.TopLeft);
				MenuHelper.DrawReservedMenuPanel(panelID, UI.GetCurrentBoundsScope());

				if (KeyboardShortcuts.CancelShortcutTriggered || button == 0) Close();
				else if (button == 1)
				{
					pin.Name = pin.DefaultName;
					Close();
				}
				else if (KeyboardShortcuts.ConfirmShortcutTriggered || button == 2)
				{
					pin.Name = string.IsNullOrWhiteSpace(state.text) ? pin.DefaultName : state.text.Trim();
					Close();
				}
			}
		}

		static void Close() => UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
	}
}
