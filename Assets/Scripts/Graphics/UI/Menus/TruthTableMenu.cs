using System;
using System.Diagnostics;
using DLS.Game;
using Seb.Helpers;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	public static class TruthTableMenu
	{
		const float RowHeight = 2;
		const float BarWidth = 1.4f;
		static double scroll; // index of the row at the top
		static bool draggingBar;
		static readonly Stopwatch budget = new();

		public static void OnMenuOpened()
		{
			TruthTable.Compute(Project.ActiveProject);
			scroll = 0;
			draggingBar = false;
		}

		public static void DrawMenu()
		{
			MenuHelper.DrawBackgroundOverlay();
			Bounds2D area = Bounds2D.CreateFromCentreAndSize(UI.Centre + Vector2.up * 2, new Vector2(UI.Width * 0.8f, UI.Height * 0.72f));
			UI.DrawPanel(area, DrawSettings.ActiveUITheme.StarredBarCol);
			FontType font = DrawSettings.ActiveUITheme.FontBold;

			if (TruthTable.Message != null)
			{
				UI.DrawText(TruthTable.Message, font, 1.4f, area.Centre, Anchor.TextCentre, Color.white);
			}
			else
			{
				DrawTable(area, font);
			}

			bool close = UI.Button("CLOSE", MenuHelper.Theme.ButtonTheme, area.BottomLeft + Vector2.down * 0.75f, new Vector2(area.Width, 0), true, false, true, Anchor.TopLeft);
			if (close || KeyboardShortcuts.CancelShortcutTriggered) UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
		}

		static void DrawTable(Bounds2D area, FontType font)
		{
			long count = TruthTable.RowCount;
			float headerHeight = RowHeight + 0.4f;
			float listTop = area.Top - headerHeight;
			float listHeight = listTop - area.Bottom - 2.2f;
			int visible = Mathf.Max(1, (int)(listHeight / RowHeight));
			double maxScroll = Math.Max(0, count - visible);

			// Scrolling: wheel / two fingers, keys, or drag the bar on the right
			scroll -= InputHelper.MouseScrollDelta.y * 2;
			if (InputHelper.IsKeyDownThisFrame(KeyCode.DownArrow)) scroll++;
			if (InputHelper.IsKeyDownThisFrame(KeyCode.UpArrow)) scroll--;
			if (InputHelper.IsKeyDownThisFrame(KeyCode.PageDown)) scroll += visible;
			if (InputHelper.IsKeyDownThisFrame(KeyCode.PageUp)) scroll -= visible;
			if (InputHelper.IsKeyDownThisFrame(KeyCode.Home)) scroll = 0;
			if (InputHelper.IsKeyDownThisFrame(KeyCode.End)) scroll = maxScroll;

			Vector2 mouse = UI.ScreenToUISpace(InputHelper.MousePos);
			Bounds2D track = new(new Vector2(area.Right - BarWidth, listTop - visible * RowHeight), new Vector2(area.Right, listTop));
			if (InputHelper.IsMouseDownThisFrame(MouseButton.Left) && track.PointInBounds(mouse)) draggingBar = true;
			if (!InputHelper.IsMouseHeld(MouseButton.Left)) draggingBar = false;
			float thumbHeight = Mathf.Max(2, track.Height * Mathf.Min(1, (float)visible / count));
			if (draggingBar)
			{
				float t = Mathf.Clamp01((track.Top - mouse.y - thumbHeight / 2) / Mathf.Max(0.001f, track.Height - thumbHeight));
				scroll = t * maxScroll;
			}

			scroll = Math.Clamp(scroll, 0, maxScroll);
			long first = (long)scroll;

			UI.DrawText(TruthTable.Header, font, 1.2f, new Vector2(area.Left + 1, area.Top - headerHeight / 2), Anchor.TextCentreLeft, new Color(0.46f, 1, 0.54f));

			budget.Restart();
			for (int i = 0; i < visible && first + i < count; i++)
			{
				float y = listTop - (i + 0.5f) * RowHeight;
				if (i % 2 == 0) UI.DrawPanel(new Bounds2D(new Vector2(area.Left, y - RowHeight / 2), new Vector2(area.Right - BarWidth, y + RowHeight / 2)), new Color(1, 1, 1, 0.04f));
				// Only spend a few milliseconds per frame calculating, so big chips don't freeze the screen
				bool ready = TruthTable.TryGetRow(first + i, i == 0 || budget.ElapsedMilliseconds < 12, out string row);
				UI.DrawText(ready ? row : "...", font, 1.2f, new Vector2(area.Left + 1, y), Anchor.TextCentreLeft, Color.white);
			}

			if (count > visible)
			{
				UI.DrawPanel(track, new Color(0, 0, 0, 0.35f));
				float thumbTop = track.Top - (track.Height - thumbHeight) * (float)(scroll / maxScroll);
				UI.DrawPanel(new Bounds2D(new Vector2(track.Left, thumbTop - thumbHeight), new Vector2(track.Right, thumbTop)), new Color(1, 1, 1, draggingBar ? 0.6f : 0.35f));
			}

			string footer = $"rows {first + 1:N0} to {Math.Min(count, first + visible):N0} of {count:N0}";
			UI.DrawText(footer, font, 1, new Vector2(area.Left + 1, area.Bottom + 1.1f), Anchor.TextCentreLeft, new Color(1, 1, 1, 0.45f));
		}
	}
}
