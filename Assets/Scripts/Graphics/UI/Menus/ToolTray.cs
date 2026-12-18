using DLS.Game;
using Seb.Helpers;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	// Extra tools, tucked into a tab in the top-left corner. Hover over the tab to open it.
	public static class ToolTray
	{
		static bool open;
		static Bounds2D openBounds;
		static bool ringOpen;
		static Vector2 ringCentre;

		static string[] Names => new[] { "CLEAN", "SCHEMATIC", "TRUTH TABLE", "NOTE", "FIT", "SEARCH", "ASK CHIP", "CONNECT", "RENAME" };

		static bool[] Enabled(Project project)
		{
			bool canEdit = project.CanEditViewedChip;
			return new[] { canEdit && ChipCleaner.CanClean(project.ViewedChip), true, canEdit, canEdit, true, true, true, canEdit, canEdit && PatternRename.HasTargets(project) };
		}

		public static void RunTool(string name, Project project)
		{
			int index = System.Array.IndexOf(Names, name);
			if (index >= 0 && Enabled(project)[index]) Run(index, project);
		}

		static void Run(int index, Project project)
		{
			if (index == 8)
			{
				CommandBar.OpenWith(project, "rename ");
				return;
			}

			if (index == 7)
			{
				ConnectTool.Begin(project);
				return;
			}

			if (index == 6)
			{
				Assistant.Open();
				return;
			}

			switch (index)
			{
				case 0: ChipCleaner.Clean(project); break;
				case 1: UIDrawer.SetActiveMenu(UIDrawer.MenuType.ViewAll); break;
				case 2: UIDrawer.SetActiveMenu(UIDrawer.MenuType.TruthTable); break;
				case 3: StickyNotes.CreateNew(); break;
				case 4: CameraController.FitView(); break;
				case 5: SearchPanel.Toggle(); break;
			}
		}

		static int ringClosedFrame = -10;
		static bool ctrlTapPending;
		static float ctrlDownTime;

		// While the pie menu is open (and on the frame it closes), clicks belong to it
		public static bool BlocksMouse => ringOpen || Time.frameCount - ringClosedFrame <= 1;

		static void CloseRing()
		{
			ringOpen = false;
			ringClosedFrame = Time.frameCount;
		}

		// Ctrl pressed and released on its own (not held, not part of a shortcut)
		static bool CtrlTapped()
		{
			bool ctrlDown = InputHelper.IsKeyDownThisFrame(KeyCode.LeftControl) || InputHelper.IsKeyDownThisFrame(KeyCode.RightControl);
			if (ctrlDown)
			{
				ctrlTapPending = !InputHelper.ShiftIsHeld && !InputHelper.AltIsHeld && !InputHelper.IsMouseHeld(MouseButton.Left);
				ctrlDownTime = Time.unscaledTime;
				return false;
			}

			if (!ctrlTapPending) return false;
			if (InputHelper.AnyKeyOrMouseDownThisFrame || InputHelper.MouseScrollDelta != Vector2.zero || TrackpadInput.GestureActive)
			{
				ctrlTapPending = false;
				return false;
			}

			if (InputHelper.CtrlIsHeld) return false;
			ctrlTapPending = false;
			return Time.unscaledTime - ctrlDownTime < 0.35f;
		}

		// AutoCAD-style: the tools appear around the mouse, and whichever one you move towards is selected
		static void DrawRing(Project project, bool ignoreInputs)
		{
			Vector2 mouse = UI.ScreenToUISpace(InputHelper.MousePos);
			const float radius = 11;
			Vector2 size = new(10, 2.4f);

			bool busy = project.controller.IsPlacingOrMovingElementOrCreatingWire || CommandBar.IsOpen || ConnectTool.Blocks;
			bool rightClick = InputHelper.IsMouseDownThisFrame(MouseButton.Right);
			bool ctrlTap = CtrlTapped() && !busy;

			if (ringOpen && (rightClick || ctrlTap || KeyboardShortcuts.CancelShortcutTriggered || busy))
			{
				CloseRing();
				return;
			}

			bool openSpace = InteractionState.ElementUnderMouse == null && !InteractionState.MouseIsOverUI && !KeyboardShortcuts.CameraActionKeyHeld;
			if (!ringOpen && !busy && ((rightClick && openSpace) || ctrlTap))
			{
				ringOpen = true;
				Vector2 margin = new(radius + size.x / 2 + 0.3f, radius + size.y / 2 + 0.3f);
				ringCentre = new Vector2(Mathf.Clamp(mouse.x, margin.x, UI.Width - margin.x), Mathf.Clamp(mouse.y, margin.y + BottomBarUI.barHeight, UI.Height - margin.y));
				return;
			}

			if (!ringOpen) return;

			bool[] enabled = Enabled(project);
			string[] names = Names;
			int count = names.Length;
			float slice = Mathf.PI * 2 / count;

			// Selection is by direction from the centre, so a small nudge towards a tool is enough
			Vector2 offset = mouse - ringCentre;
			int selected = -1;
			if (offset.magnitude > 0.7f)
			{
				float fromTop = Mathf.Repeat(Mathf.PI / 2 - Mathf.Atan2(offset.y, offset.x) + slice / 2, Mathf.PI * 2);
				selected = Mathf.Min(count - 1, (int)(fromTop / slice));
			}

			if (selected != -1)
			{
				Color highlight = enabled[selected] ? new Color(0.35f, 0.6f, 1, 0.22f) : new Color(1, 1, 1, 0.07f);
				float mid = Mathf.PI / 2 - selected * slice;
				float outer = radius + 2.6f;
				const int steps = 16;
				Vector2 centreSS = UI.UIToScreenSpace(ringCentre);
				for (int i = 0; i < steps; i++)
				{
					float a0 = mid - slice / 2 + slice * i / steps, a1 = mid - slice / 2 + slice * (i + 1) / steps;
					Vector2 p0 = UI.UIToScreenSpace(ringCentre + new Vector2(Mathf.Cos(a0), Mathf.Sin(a0)) * outer);
					Vector2 p1 = UI.UIToScreenSpace(ringCentre + new Vector2(Mathf.Cos(a1), Mathf.Sin(a1)) * outer);
					Seb.Vis.Draw.Triangle(centreSS, p1, p0, highlight);
				}
			}

			UI.DrawCircle(ringCentre, 0.9f, new Color(1, 1, 1, 0.25f));
			for (int i = 0; i < count; i++)
			{
				float angle = Mathf.PI / 2 - i * slice;
				Vector2 pos = ringCentre + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
				UI.Button(names[i], DrawSettings.ActiveUITheme.MenuButtonTheme, pos, size, enabled[i], false, false, Anchor.Centre, ignoreInputs: true);
				if (i == selected && enabled[i])
				{
					Bounds2D bounds = UI.PrevBounds;
					UI.DrawPanel(bounds, new Color(0.35f, 0.6f, 1, 0.55f));
					UI.DrawText(names[i], DrawSettings.ActiveUITheme.FontBold, DrawSettings.ActiveUITheme.MenuButtonTheme.fontSize, bounds.Centre, Anchor.TextCentre, Color.white);
				}
			}

			if (InputHelper.IsMouseDownThisFrame(MouseButton.Left))
			{
				CloseRing();
				if (selected != -1 && enabled[selected]) Run(selected, project);
			}
		}

		public static void Draw(Project project)
		{
			bool available = UIDrawer.ActiveMenu == UIDrawer.MenuType.None;
			if (!available)
			{
				open = false;
				ringOpen = false;
				return;
			}

			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			bool ignoreInputs = ContextMenu.HasFocus() || InputHelper.IsMouseHeld(MouseButton.Middle);
			Vector2 size = new(10, 2.4f);
			Vector2 pos = new(0.25f, UI.Height - 0.25f);
			DrawRing(project, ignoreInputs);

			Draw.ID panelID = UI.ReservePanel();
			using (UI.BeginBoundsScope(true))
			{
				UI.Button(open ? "TOOLS ▾" : "TOOLS ▸", theme.MenuButtonTheme, pos, size, true, false, false, Anchor.TopLeft, ignoreInputs: ignoreInputs);
				Bounds2D tabBounds = UI.PrevBounds;

				if (open)
				{
					int pressed = -1;
					string[] names = Names;
					bool[] enabled = Enabled(project);

					for (int i = 0; i < names.Length; i++)
					{
						Vector2 buttonPos = UI.PrevBounds.BottomLeft + Vector2.down * 0.2f;
						if (UI.Button(names[i], theme.MenuButtonTheme, buttonPos, size, enabled[i], false, false, Anchor.TopLeft, ignoreInputs: ignoreInputs)) pressed = i;
					}

					Bounds2D all = UI.GetCurrentBoundsScope();
					UI.ModifyPanel(panelID, all.Centre, all.Size + Vector2.one * 0.5f, theme.StarredBarCol);
					openBounds = new Bounds2D(all.Min - Vector2.one * 1.5f, all.Max + Vector2.one * 1.5f);

					if (pressed != -1) open = false;
					if (pressed != -1) Run(pressed, project);

					if (!openBounds.PointInBounds(UI.ScreenToUISpace(InputHelper.MousePos))) open = false;
				}
				else if (UI.MouseInsideBounds(tabBounds) && !InputHelper.IsMouseHeld(MouseButton.Left) && !project.controller.IsPlacingOrMovingElementOrCreatingWire)
				{
					open = true;
				}
			}
		}
	}
}
