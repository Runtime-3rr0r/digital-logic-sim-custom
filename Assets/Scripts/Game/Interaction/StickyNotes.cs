using System.Text;
using DLS.Description;
using DLS.Graphics;
using Seb.Helpers;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Game
{
	// Text notes that sit on the canvas and are saved with the chip
	public static class StickyNotes
	{
		const float FontSize = 0.25f;
		const float Padding = 0.2f;
		const int WrapAt = 22;

		public static NoteDescription EditTarget;
		static NoteDescription pressed;
		static Vector2 pressMouseScreen;
		static Vector2 dragOffset;
		static bool moved;
		// Bounds as last drawn (text size can only be measured reliably while drawing)
		static readonly System.Collections.Generic.Dictionary<NoteDescription, Bounds2D> drawnBounds = new();

		public static void CreateNew()
		{
			EditTarget = null;
			UIDrawer.SetActiveMenu(UIDrawer.MenuType.NoteEdit);
		}

		public static void Commit(string text)
		{
			DevChipInstance chip = Project.ActiveProject.ViewedChip;
			if (string.IsNullOrWhiteSpace(text)) return;
			if (EditTarget != null) EditTarget.Text = text;
			else chip.Notes.Add(new NoteDescription { Text = text, Position = CameraController.activeView.Pos });
		}

		public static void Delete()
		{
			Project.ActiveProject.ViewedChip.Notes.Remove(EditTarget);
		}

		// Returns true if the mouse is busy with a note (chip interaction should be skipped)
		public static bool Update(Project project)
		{
			ChipInteractionController controller = project.controller;

			if (pressed != null)
			{
				if (!project.ViewedChip.Notes.Contains(pressed) || UIDrawer.ActiveMenu != UIDrawer.MenuType.None)
				{
					pressed = null;
					return false;
				}

				if ((InputHelper.MousePos - pressMouseScreen).magnitude > 4) moved = true;
				if (moved) pressed.Position = InputHelper.MousePosWorld + dragOffset;

				if (!InputHelper.IsMouseHeld(MouseButton.Left))
				{
					if (!moved)
					{
						EditTarget = pressed;
						UIDrawer.SetActiveMenu(UIDrawer.MenuType.NoteEdit);
					}

					pressed = null;
				}

				return true;
			}

			if (UIDrawer.ActiveMenu != UIDrawer.MenuType.None || !project.CanEditViewedChip || ToolTray.BlocksMouse || ConnectTool.Blocks) return false;
			if (InteractionState.MouseIsOverUI || InteractionState.ElementUnderMouse != null || KeyboardShortcuts.CameraActionKeyHeld) return false;
			if (controller.IsPlacingOrMovingElementOrCreatingWire || controller.IsCreatingSelectionBox) return false;
			if (!InputHelper.IsMouseDownThisFrame(MouseButton.Left)) return false;

			var notes = project.ViewedChip.Notes;
			for (int i = notes.Count - 1; i >= 0; i--)
			{
				if (!drawnBounds.TryGetValue(notes[i], out Bounds2D b) || !b.PointInBounds(InputHelper.MousePosWorld)) continue;
				controller.CancelEverything();
				pressed = notes[i];
				pressMouseScreen = InputHelper.MousePos;
				dragOffset = pressed.Position - InputHelper.MousePosWorld;
				moved = false;
				return true;
			}

			return false;
		}

		public static void DrawNotes(DevChipInstance chip)
		{
			drawnBounds.Clear();
			foreach (NoteDescription note in chip.Notes)
			{
				Bounds2D bounds = GetBounds(note, out string text);
				drawnBounds[note] = bounds;
				Draw.Quad(bounds.Centre, bounds.Size, new Color(0.96f, 0.84f, 0.36f, 0.95f));
				Draw.Text(DrawSettings.FontBold, text, FontSize, bounds.Centre, Anchor.TextCentre, new Color(0.14f, 0.12f, 0.03f));
			}
		}

		static Bounds2D GetBounds(NoteDescription note, out string wrapped)
		{
			wrapped = Wrap(note.Text);
			Vector2 size = Draw.CalculateTextBoundsSize(wrapped, FontSize, DrawSettings.FontBold) + Vector2.one * (Padding * 2);
			return Bounds2D.CreateFromCentreAndSize(note.Position, size);
		}

		static string Wrap(string text)
		{
			StringBuilder sb = new();
			int line = 0;
			foreach (string word in text.Split(' '))
			{
				if (line > 0 && line + 1 + word.Length > WrapAt)
				{
					sb.Append('\n');
					line = 0;
				}
				else if (line > 0)
				{
					sb.Append(' ');
					line++;
				}

				sb.Append(word);
				line += word.Length;
			}

			return sb.ToString();
		}
	}
}
