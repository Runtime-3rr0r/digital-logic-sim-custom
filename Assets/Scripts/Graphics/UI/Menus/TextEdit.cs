using System;
using System.Collections.Generic;
using Seb.Helpers;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	// Caret, selection and the usual editing keys for the custom text boxes (Chip's input, the command bar)
	public class TextEdit
	{
		int caret, anchor, firstLine;
		string last = "";
		KeyCode repeatKey;
		float repeatAt, activeAt;
		bool dragging;
		readonly List<(int start, int length)> lines = new();

		bool HasSelection => caret != anchor;
		int SelStart => Math.Min(caret, anchor);
		int SelEnd => Math.Max(caret, anchor);

		bool Pressed(KeyCode key)
		{
			if (InputHelper.IsKeyDownThisFrame(key))
			{
				repeatKey = key;
				repeatAt = Time.unscaledTime + 0.4f;
				return true;
			}

			if (repeatKey == key && InputHelper.IsKeyHeld(key) && Time.unscaledTime > repeatAt)
			{
				repeatAt = Time.unscaledTime + 0.035f;
				return true;
			}

			return false;
		}

		void Sync(string text)
		{
			// Text was replaced from outside (cleared, autocompleted...): put the caret at the end
			if (text != last) caret = anchor = text.Length;
			last = text;
		}

		void Layout(string text, int maxChars)
		{
			lines.Clear();
			int i = 0;
			while (maxChars > 0 && text.Length - i > maxChars)
			{
				int space = text.LastIndexOf(' ', i + maxChars - 1, maxChars);
				int end = space > i ? space + 1 : i + maxChars;
				lines.Add((i, end - i));
				i = end;
			}

			lines.Add((i, text.Length - i));
		}

		int LineOf(int index)
		{
			for (int l = lines.Count - 1; l > 0; l--)
			{
				if (index >= lines[l].start) return l;
			}

			return 0;
		}

		int IndexOn(int line, int column)
		{
			(int start, int length) = lines[line];
			int max = line == lines.Count - 1 ? length : Math.Max(0, length - 1);
			return start + Mathf.Clamp(column, 0, max);
		}

		static int WordLeft(string text, int i)
		{
			while (i > 0 && !char.IsLetterOrDigit(text[i - 1])) i--;
			while (i > 0 && char.IsLetterOrDigit(text[i - 1])) i--;
			return i;
		}

		static int WordRight(string text, int i)
		{
			while (i < text.Length && char.IsLetterOrDigit(text[i])) i++;
			while (i < text.Length && !char.IsLetterOrDigit(text[i])) i++;
			return i;
		}

		void Replace(ref string text, int from, int to, string with, int maxLength)
		{
			int room = maxLength - (text.Length - (to - from));
			if (with.Length > room) with = with.Substring(0, Math.Max(0, room));
			text = text.Substring(0, from) + with + text.Substring(to);
			caret = anchor = from + with.Length;
		}

		// maxChars is the wrap width in characters, or 0 for a single-line box
		public void HandleKeys(ref string text, int maxLength, int maxChars, bool allowLeadingSpace = true)
		{
			Sync(text);
			Layout(text, maxChars);
			int oldCaret = caret;
			string oldText = text;
			bool ctrl = InputHelper.CtrlIsHeld && !InputHelper.AltIsHeld, shift = InputHelper.ShiftIsHeld;
			int? moveTo = null;

			if (Pressed(KeyCode.LeftArrow)) moveTo = HasSelection && !shift ? SelStart : ctrl ? WordLeft(text, caret) : Math.Max(0, caret - 1);
			else if (Pressed(KeyCode.RightArrow)) moveTo = HasSelection && !shift ? SelEnd : ctrl ? WordRight(text, caret) : Math.Min(text.Length, caret + 1);
			else if (Pressed(KeyCode.Home)) moveTo = ctrl ? 0 : lines[LineOf(caret)].start;
			else if (Pressed(KeyCode.End)) moveTo = ctrl ? text.Length : IndexOn(LineOf(caret), int.MaxValue);
			else if (maxChars > 0 && Pressed(KeyCode.UpArrow))
			{
				int l = LineOf(caret);
				moveTo = l == 0 ? 0 : IndexOn(l - 1, caret - lines[l].start);
			}
			else if (maxChars > 0 && Pressed(KeyCode.DownArrow))
			{
				int l = LineOf(caret);
				moveTo = l == lines.Count - 1 ? text.Length : IndexOn(l + 1, caret - lines[l].start);
			}

			if (moveTo is int target)
			{
				caret = target;
				if (!shift) anchor = caret;
			}

			if (Pressed(KeyCode.Backspace))
			{
				if (HasSelection) Replace(ref text, SelStart, SelEnd, "", maxLength);
				else if (caret > 0) Replace(ref text, ctrl ? WordLeft(text, caret) : caret - 1, caret, "", maxLength);
			}
			else if (Pressed(KeyCode.Delete))
			{
				if (HasSelection) Replace(ref text, SelStart, SelEnd, "", maxLength);
				else if (caret < text.Length) Replace(ref text, caret, ctrl ? WordRight(text, caret) : caret + 1, "", maxLength);
			}

			if (ctrl)
			{
				if (InputHelper.IsKeyDownThisFrame(KeyCode.A))
				{
					anchor = 0;
					caret = text.Length;
				}
				else if (InputHelper.IsKeyDownThisFrame(KeyCode.C) && HasSelection) InputHelper.CopyToClipboard(text.Substring(SelStart, SelEnd - SelStart));
				else if (InputHelper.IsKeyDownThisFrame(KeyCode.X) && HasSelection)
				{
					InputHelper.CopyToClipboard(text.Substring(SelStart, SelEnd - SelStart));
					Replace(ref text, SelStart, SelEnd, "", maxLength);
				}
				else if (InputHelper.IsKeyDownThisFrame(KeyCode.V))
				{
					string paste = (InputHelper.GetClipboardContents() ?? "").Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
					Replace(ref text, SelStart, SelEnd, paste, maxLength);
				}
			}
			else
			{
				foreach (char c in InputHelper.InputStringThisFrame)
				{
					if (char.IsControl(c) || (c == ' ' && !allowLeadingSpace && text.Length == 0)) continue;
					Replace(ref text, SelStart, SelEnd, c.ToString(), maxLength);
				}
			}

			if (caret != oldCaret || text != oldText) activeAt = Time.unscaledTime;
			last = text;
		}

		// Draws selection, text and caret, and handles click / drag / shift-click in the box.
		// topLeft is the top of the first text row, at the x where text starts.
		public void Draw(string text, Bounds2D box, Vector2 topLeft, FontType font, float fontSize, float lineHeight, int maxChars, int maxLines, bool focused)
		{
			Sync(text);
			Layout(text, maxChars);
			float charWidth = UI.CalculateTextSize("MMMMMMMMMM", fontSize, font).x / 10;
			int visible = Math.Min(lines.Count, maxLines);
			int caretLine = LineOf(caret);
			firstLine = Mathf.Clamp(firstLine, Math.Max(0, caretLine - maxLines + 1), caretLine);
			firstLine = Mathf.Clamp(firstLine, 0, lines.Count - visible);

			Vector2 mouse = UI.ScreenToUISpace(InputHelper.MousePos);
			bool inside = mouse.x > box.Left && mouse.x < box.Right && mouse.y > box.Bottom && mouse.y < box.Top;
			if (inside && InputHelper.IsMouseDownThisFrame(MouseButton.Left)) dragging = true;
			if (!InputHelper.IsMouseHeld(MouseButton.Left)) dragging = false;
			if (dragging)
			{
				int line = Mathf.Clamp(firstLine + Mathf.FloorToInt((topLeft.y - mouse.y) / lineHeight), 0, lines.Count - 1);
				caret = IndexOn(line, Mathf.RoundToInt((mouse.x - topLeft.x) / charWidth));
				if (InputHelper.IsMouseDownThisFrame(MouseButton.Left) && !InputHelper.ShiftIsHeld) anchor = caret;
				activeAt = Time.unscaledTime;
			}

			for (int row = 0; row < visible; row++)
			{
				(int start, int length) = lines[firstLine + row];
				float y = topLeft.y - (row + 0.5f) * lineHeight;
				int a = Math.Max(start, SelStart), b = Math.Min(start + length, SelEnd);
				if (focused && b > a)
				{
					UI.DrawPanel(new Bounds2D(new Vector2(topLeft.x + (a - start) * charWidth, y - lineHeight * 0.48f), new Vector2(topLeft.x + (b - start) * charWidth, y + lineHeight * 0.48f)), new Color(0.35f, 0.6f, 1, 0.4f));
				}

				if (length > 0) UI.DrawText(text.Substring(start, length), font, fontSize, new Vector2(topLeft.x, y), Anchor.TextCentreLeft, Color.white);
			}

			bool blink = Time.unscaledTime - activeAt < 0.5f || Time.unscaledTime % 1 < 0.6f;
			if (focused && blink)
			{
				float x = topLeft.x + (caret - lines[caretLine].start) * charWidth;
				float y = topLeft.y - (caretLine - firstLine + 0.5f) * lineHeight;
				UI.DrawPanel(new Bounds2D(new Vector2(x - 0.07f, y - fontSize * 0.55f), new Vector2(x + 0.07f, y + fontSize * 0.55f)), Color.white);
			}
		}

		public int LineCount(string text, int maxChars)
		{
			Layout(text, maxChars);
			return lines.Count;
		}
	}
}
