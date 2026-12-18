using System;
using System.Collections.Generic;
using System.Linq;
using DLS.Description;
using DLS.Game;
using Seb.Helpers;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	public static class ChipCustomizationMenu
	{
		static readonly string[] nameDisplayOptions =
		{
			"Name: Middle",
			"Name: Top",
			"Name: Hidden"
		};


		// ---- State ----
		static SubChipInstance[] subChipsWithDisplays;
		static string displayLabelString;
		static string colHexCodeString;
		static int tab; // 0 = displays, 1 = input pins, 2 = output pins
		static int pinMoveFrom = -1, pinMoveTo = -1;
		static readonly string[] tabNames = { "DISPLAY", "IN", "OUT" };
		static readonly string[] sortNames = { "SORT", "REVERSE" };
		static readonly bool[] allEnabled = { true, true, true };
		static readonly UIHandle ID_PinsScrollView = new("CustomizeMenu_PinsScroll");
		static readonly UI.ScrollViewDrawElementFunc drawPinScrollEntry = DrawPinScroll;

		static readonly UIHandle ID_DisplaysScrollView = new("CustomizeMenu_DisplaysScroll");
		static readonly UIHandle ID_ColourPicker = new("CustomizeMenu_ChipCol");
		static readonly UIHandle ID_ColourHexInput = new("CustomizeMenu_ChipColHexInput");
		static readonly UIHandle ID_NameDisplayOptions = new("CustomizeMenu_NameDisplayOptions");
		static readonly UI.ScrollViewDrawElementFunc drawDisplayScrollEntry = DrawDisplayScroll;
		static readonly Func<string, bool> hexStringInputValidator = ValidateHexStringInput;

		public static void OnMenuOpened()
		{
			DevChipInstance chip = Project.ActiveProject.ViewedChip;
			subChipsWithDisplays = chip.GetSubchips().Where(c => c.Description.HasDisplay()).OrderBy(c => c.Position.x).ThenBy(c => c.Position.y).ToArray();
			CustomizationSceneDrawer.OnCustomizationMenuOpened();
			displayLabelString = $"DISPLAYS ({subChipsWithDisplays.Length}):";
			tab = 0;

			InitUIFromChipDescription();
		}

		public static void DrawMenu()
		{
			// Don't draw menu when placing display
			if (CustomizationSceneDrawer.IsPlacingDisplay) return;

			const float width = 20;
			const float pad = UILayoutHelper.DefaultSpacing;
			const float pw = width - pad * 2;

			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			UI.DrawPanel(UI.TopLeft, new Vector2(width, UI.Height), theme.MenuPanelCol, Anchor.TopLeft);

			// ---- Cancel/confirm buttons ----
			int cancelConfirmButtonIndex = MenuHelper.DrawButtonPair("CANCEL", "CONFIRM", UI.TopLeft + Vector2.down * pad, pw, false);

			// ---- Chip name UI ----
			int nameDisplayMode = UI.WheelSelector(ID_NameDisplayOptions, nameDisplayOptions, NextPos(), new Vector2(pw, DrawSettings.ButtonHeight), theme.OptionsWheel, Anchor.TopLeft);
			ChipSaveMenu.ActiveCustomizeDescription.NameLocation = (NameDisplayLocation)nameDisplayMode;

			// ---- Chip colour UI ----
			Color newCol = UI.DrawColourPicker(ID_ColourPicker, NextPos(), pw, Anchor.TopLeft);
			InputFieldTheme inputTheme = MenuHelper.Theme.ChipNameInputField;
			inputTheme.fontSize = MenuHelper.Theme.FontSizeRegular;

			InputFieldState hexColInput = UI.InputField(ID_ColourHexInput, inputTheme, NextPos(), new Vector2(pw, DrawSettings.ButtonHeight), "#", Anchor.TopLeft, 1, hexStringInputValidator);

			if (newCol != ChipSaveMenu.ActiveCustomizeDescription.Colour)
			{
				ChipSaveMenu.ActiveCustomizeDescription.Colour = newCol;
				UpdateChipColHexStringFromColour(newCol);
			}
			else if (colHexCodeString != hexColInput.text)
			{
				UpdateChipColFromHexString(hexColInput.text);
			}

			// ---- Displays UI ----
			int tabClicked = UI.HorizontalButtonGroup(tabNames, allEnabled, theme.ButtonTheme, NextPos(1), pw, pad, 0, Anchor.TopLeft);
			if (tabClicked >= 0) tab = tabClicked;

			Color labelCol = ColHelper.Darken(theme.MenuPanelCol, 0.01f);
			string label = tab == 0 ? displayLabelString : tab == 1 ? "INPUTS, TOP TO BOTTOM" : "OUTPUTS, TOP TO BOTTOM";
			UI.TextWithBackground(NextPos(), new Vector2(pw, DrawSettings.ButtonHeight), Anchor.TopLeft, label, theme.FontBold, theme.FontSizeRegular * (tab == 0 ? 1 : 0.8f), Color.white, labelCol);

			float scrollViewSpacing = UILayoutHelper.DefaultSpacing;
			if (tab == 0)
			{
				UI.DrawScrollView(ID_DisplaysScrollView, NextPos(), new Vector2(pw, 17), scrollViewSpacing, Anchor.TopLeft, theme.ScrollTheme, drawDisplayScrollEntry, subChipsWithDisplays.Length);
			}
			else
			{
				int sortClicked = UI.HorizontalButtonGroup(sortNames, allEnabled, theme.ButtonTheme, NextPos(), pw, pad, 0, Anchor.TopLeft);
				if (sortClicked == 0) ReorderPins((a, b) => ComparePinNames(a.Name, b.Name));
				else if (sortClicked == 1) ReversePins();

				UI.DrawScrollView(ID_PinsScrollView, NextPos(), new Vector2(pw, 14), scrollViewSpacing * 0.5f, Anchor.TopLeft, theme.ScrollTheme, drawPinScrollEntry, ActivePins.Length);
				if (pinMoveFrom >= 0) MovePin(pinMoveFrom, pinMoveTo);
				pinMoveFrom = -1;
			}

			Vector2 NextPos(float extraPadding = 0)
			{
				return UI.PrevBounds.BottomLeft + Vector2.down * (pad + extraPadding);
			}

			// Cancel
			if (cancelConfirmButtonIndex == 0)
			{
				RevertChanges();
				UIDrawer.SetActiveMenu(UIDrawer.MenuType.ChipSave);
			}
			// Confirm
			else if (cancelConfirmButtonIndex == 1)
			{
				UpdateCustomizeDescription();
				UIDrawer.SetActiveMenu(UIDrawer.MenuType.ChipSave);
			}
		}

		static PinDescription[] ActivePins => tab == 1 ? ChipSaveMenu.ActiveCustomizeDescription.InputPins : ChipSaveMenu.ActiveCustomizeDescription.OutputPins;

		static void DrawPinScroll(Vector2 pos, float width, int i, bool isLayoutPass)
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			PinDescription pin = ActivePins[i];
			string name = string.IsNullOrWhiteSpace(pin.Name) ? (tab == 1 ? "IN" : "OUT") : pin.Name;
			if (name.Length > 7) name = name.Substring(0, 7);

			const float gap = 0.25f;
			float arrowWidth = width * 0.27f;
			Vector2 arrowSize = new(arrowWidth, DrawSettings.ButtonHeight);
			float nameWidth = width - (arrowWidth + gap) * 2;
			if (UI.Button("UP", theme.ButtonTheme, pos + Vector2.right * (nameWidth + gap), arrowSize, i > 0, false, false, Anchor.TopLeft))
			{
				pinMoveFrom = i;
				pinMoveTo = i - 1;
			}

			if (UI.Button("DN", theme.ButtonTheme, pos + Vector2.right * (nameWidth + gap * 2 + arrowWidth), arrowSize, i < ActivePins.Length - 1, false, false, Anchor.TopLeft))
			{
				pinMoveFrom = i;
				pinMoveTo = i + 1;
			}

			UI.TextWithBackground(pos, new Vector2(nameWidth, DrawSettings.ButtonHeight), Anchor.TopLeft, name, theme.FontBold, theme.FontSizeRegular * 0.85f, Color.white, ColHelper.Darken(theme.MenuPanelCol, 0.03f));
		}

		static void MovePin(int from, int to)
		{
			List<PinDescription> order = ActivePins.ToList();
			(order[from], order[to]) = (order[to], order[from]);
			ApplyPinOrder(order);
		}

		static void ReversePins()
		{
			List<PinDescription> order = ActivePins.ToList();
			order.Reverse();
			ApplyPinOrder(order);
		}

		static void ReorderPins(Comparison<PinDescription> comparison)
		{
			// OrderBy is stable, so pins with the same name stay as they were
			ApplyPinOrder(ActivePins.OrderBy(p => p, Comparer<PinDescription>.Create(comparison)).ToList());
		}

		static int ComparePinNames(string a, string b)
		{
			bool aNum = int.TryParse(a, out int x), bNum = int.TryParse(b, out int y);
			if (aNum && bNum) return x.CompareTo(y);
			return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
		}

		static void ApplyPinOrder(List<PinDescription> order)
		{
			PinDescription[] pins = ActivePins;
			order.CopyTo(pins);
			ChipSaveMenu.ActiveCustomizeDescription.CustomPinOrder = true;

			// Keep the preview chip in step with the description
			SubChipInstance preview = ChipSaveMenu.ActiveCustomizeChip;
			PinInstance[] instances = tab == 1 ? preview.InputPins : preview.OutputPins;
			PinInstance[] sorted = pins.Select(d => instances.First(p => p.Address.PinID == d.ID)).ToArray();
			sorted.CopyTo(instances, 0);
			preview.UpdatePinLayout();
		}

		static void DrawDisplayScroll(Vector2 pos, float width, int i, bool isLayoutPass)
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;

			SubChipInstance subChip = subChipsWithDisplays[i];
			ChipDescription chipDesc = subChip.Description;
			string label = subChip.Label;
			string displayName = string.IsNullOrWhiteSpace(label) ? chipDesc.Name : label;

			// Don't allow adding same display multiple times
			bool enabled = CustomizationSceneDrawer.SelectedDisplay == null || subChip.ID != CustomizationSceneDrawer.SelectedDisplay.Desc.SubChipID; // display is removed from list when selected, so check manually here
			foreach (DisplayInstance d in ChipSaveMenu.ActiveCustomizeChip.Displays)
			{
				if (d.Desc.SubChipID == subChip.ID)
				{
					enabled = false;
					break;
				}
			}

			// Display selected, start placement
			if (UI.Button(displayName, theme.ButtonTheme, pos, new Vector2(width, 0), enabled, false, true, Anchor.TopLeft))
			{
				SubChipDescription subChipDesc = new(chipDesc.Name, subChipsWithDisplays[i].ID, string.Empty, Vector2.zero, null);
				SubChipInstance instance = new(chipDesc, subChipDesc);
				CustomizationSceneDrawer.StartPlacingDisplay(instance);
			}
		}

		static void RevertChanges()
		{
			ChipSaveMenu.RevertCustomizationStateToBeforeEnteringCustomizeMenu();
			InitUIFromChipDescription();
		}

		static void InitUIFromChipDescription()
		{
			// Init col picker to chip colour
			ColourPickerState chipColourPickerState = UI.GetColourPickerState(ID_ColourPicker);
			Color.RGBToHSV(ChipSaveMenu.ActiveCustomizeDescription.Colour, out chipColourPickerState.hue, out chipColourPickerState.sat, out chipColourPickerState.val);
			UpdateChipColHexStringFromColour(chipColourPickerState.GetRGB());

			// Init name display mode
			WheelSelectorState nameDisplayWheelState = UI.GetWheelSelectorState(ID_NameDisplayOptions);
			nameDisplayWheelState.index = (int)ChipSaveMenu.ActiveCustomizeDescription.NameLocation;
		}

		static void UpdateCustomizeDescription()
		{
			List<DisplayInstance> displays = ChipSaveMenu.ActiveCustomizeChip.Displays;
			ChipSaveMenu.ActiveCustomizeDescription.Displays = displays.Select(s => s.Desc).ToArray();
		}

		static void UpdateChipColHexStringFromColour(Color col)
		{
			int colInt = (byte)(col.r * 255) << 16 | (byte)(col.g * 255) << 8 | (byte)(col.b * 255);
			colHexCodeString = "#" + $"{colInt:X6}";
			UI.GetInputFieldState(ID_ColourHexInput).SetText(colHexCodeString, false);
		}

		static void UpdateChipColFromHexString(string hexString)
		{
			colHexCodeString = hexString;
			hexString = hexString.Replace("#", "");
			hexString = hexString.PadRight(6, '0');

			if (ColHelper.TryParseHexCode(hexString, out Color col))
			{
				UI.GetColourPickerState(ID_ColourPicker).SetRGB(col);
				ChipSaveMenu.ActiveCustomizeDescription.Colour = col;
			}
		}

		static bool ValidateHexStringInput(string text)
		{
			if (string.IsNullOrWhiteSpace(text)) return true;

			int numHexDigits = 0;

			for (int i = 0; i < text.Length; i++)
			{
				if (i == 0 && text[i] == '#') continue;

				if (Uri.IsHexDigit(text[i]))
				{
					numHexDigits++;
				}
				else return false;
			}

			return numHexDigits <= 6;
		}
	}
}