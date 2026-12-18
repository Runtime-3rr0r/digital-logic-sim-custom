using System;
using System.Collections.Generic;
using System.Linq;
using DLS.Description;
using DLS.Game;
using Seb.Helpers;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	// Wires up two sets of pins in one go: box the first set, box the second, then pick how they pair up from a pie menu.
	public static class ConnectTool
	{
		enum Stage { Off, FirstSet, SecondSet, Preview }

		static Stage stage;
		static int closedFrame = -10;
		public static bool Active => stage != Stage.Off;
		// Scrolling shifts the wires during the preview; before that it pans and zooms as usual
		public static bool Previewing => stage == Stage.Preview;
		// Input belongs to the tool while it's running, and on the frame it ends (so the last click/Esc doesn't leak)
		public static bool Blocks => Active || Time.frameCount - closedFrame <= 1;

		static DevChipInstance chip;
		static List<PinInstance> first = new();
		static List<PinInstance> sources = new(), targets = new();
		static bool dragging;
		static Vector2 dragStart;
		static int offset;
		static float scrollAccum;
		static Vector2 ringCentre;
		static int defaultMode;
		static string message;
		static int startFrame;
		// Mode can also be typed, AutoCAD style. A typed mode holds until the mouse is moved off to pick from the pie instead.
		static string typed = "";
		static int typedMode = -1;
		static int presetMode = -1;
		static Vector2 typedMousePos;

		static int ParseMode(string word)
		{
			word = new string(word.Where(char.IsLetter).Select(char.ToLowerInvariant).ToArray());
			if (word.Length == 0) return -1;
			string[][] words = { new[] { "topdown", "td" }, new[] { "name", "byname" }, new[] { "reversed" }, new[] { "onetoall", "all" } };
			for (int i = 0; i < words.Length; i++)
			{
				if (words[i].Any(w => w.StartsWith(word))) return i;
			}

			return -1;
		}

		static readonly string[] Modes = { "TOP-DOWN", "BY NAME", "REVERSED", "ONE TO ALL" };
		const int TopDown = 0, ByName = 1, Reversed = 2, OneToAll = 3;

		// Returns an error message, or null on success. 'mode' is optional, e.g. "r" from "cn r".
		public static string BeginWithMode(Project project, string mode)
		{
			if (!project.CanEditViewedChip) return "You're only viewing this chip";
			int parsed = ParseMode(mode);
			if (parsed == -1 && mode.Trim().Length > 0) return "Modes: t (top-down), n (by name), r (reversed), o (one to all)";
			Begin(project, parsed);
			return null;
		}

		public static void Begin(Project project, int mode = -1)
		{
			if (!project.CanEditViewedChip) return;
			presetMode = mode;
			List<IMoveable> selection = project.controller.SelectedElements.ToList();
			project.controller.CancelEverything();
			chip = project.ViewedChip;
			stage = Stage.FirstSet;
			startFrame = Time.frameCount;
			first.Clear();
			dragging = false;
			message = null;

			if (TrySplitSelection(selection, out List<PinInstance> src, out List<PinInstance> dst)) StartPreview(src, dst);
		}

		static void Cancel()
		{
			stage = Stage.Off;
			closedFrame = Time.frameCount;
			chip = null;
		}

		static bool IsFree(PinInstance pin) => !chip.Wires.Any(w => w.IsFullyConnected && ReferenceEquals(w.TargetPin, pin));

		static IEnumerable<PinInstance> PinsOf(IMoveable element)
		{
			if (element is DevPinInstance dev) return new[] { dev.Pin };
			if (element is SubChipInstance sub && !sub.IsBus) return sub.InputPins.Concat(sub.OutputPins);
			return Array.Empty<PinInstance>();
		}

		// Things that were already selected when the tool started: work out which side is which, if it's obvious
		static bool TrySplitSelection(List<IMoveable> selection, out List<PinInstance> src, out List<PinInstance> dst)
		{
			src = new List<PinInstance>();
			dst = new List<PinInstance>();
			List<SubChipInstance> subs = selection.OfType<SubChipInstance>().Where(s => !s.IsBus).ToList();
			List<DevPinInstance> ins = selection.OfType<DevPinInstance>().Where(p => p.IsInputPin).ToList();
			List<DevPinInstance> outs = selection.OfType<DevPinInstance>().Where(p => !p.IsInputPin).ToList();

			if (subs.Count == 2 && ins.Count == 0 && outs.Count == 0)
			{
				subs = subs.OrderBy(s => s.Position.x).ToList();
				src.AddRange(subs[0].OutputPins);
				dst.AddRange(subs[1].InputPins);
			}
			else if (ins.Count > 0 && outs.Count == 0 && subs.Count > 0)
			{
				src.AddRange(ins.Select(p => p.Pin));
				dst.AddRange(subs.SelectMany(s => s.InputPins));
			}
			else if (outs.Count > 0 && ins.Count == 0 && subs.Count > 0)
			{
				src.AddRange(subs.SelectMany(s => s.OutputPins));
				dst.AddRange(outs.Select(p => p.Pin));
			}
			else if (ins.Count > 0 && outs.Count > 0 && subs.Count == 0)
			{
				src.AddRange(ins.Select(p => p.Pin));
				dst.AddRange(outs.Select(p => p.Pin));
			}

			return src.Count > 0 && dst.Any(IsFree);
		}

		static List<PinInstance> Sorted(IEnumerable<PinInstance> pins) => pins.Distinct().OrderByDescending(p => Mathf.Round(p.GetWorldPos().y * 1000)).ThenBy(p => p.GetWorldPos().x).ToList();

		static List<PinInstance> PinsInBox(Vector2 a, Vector2 b)
		{
			Vector2 min = Vector2.Min(a, b), max = Vector2.Max(a, b);
			List<PinInstance> all = chip.Elements.SelectMany(PinsOf).ToList();
			// A click (rather than a drag) picks the single nearest pin
			if ((max - min).magnitude < 0.08f)
			{
				return all.Where(p => (p.GetWorldPos() - b).magnitude < 0.3f).OrderBy(p => (p.GetWorldPos() - b).magnitude).Take(1).ToList();
			}

			return all.Where(p =>
			{
				Vector2 w = p.GetWorldPos();
				return w.x >= min.x && w.x <= max.x && w.y >= min.y && w.y <= max.y;
			}).ToList();
		}

		static void StartPreview(List<PinInstance> src, List<PinInstance> dst)
		{
			sources = Sorted(src);
			targets = Sorted(dst.Where(IsFree));
			stage = Stage.Preview;
			offset = 0;
			scrollAccum = 0;
			typed = "";
			typedMode = presetMode;
			typedMousePos = InputHelper.MousePos;
			message = null;

			int named = Pair(ByName, 0).Count;
			defaultMode = named > 0 && named * 2 >= Math.Min(sources.Count, targets.Count) ? ByName : TopDown;

			Vector2 mouse = UI.ScreenToUISpace(InputHelper.MousePos);
			Vector2 margin = new(17, 13);
			ringCentre = new Vector2(Mathf.Clamp(mouse.x, margin.x, UI.Width - margin.x), Mathf.Clamp(mouse.y, margin.y + BottomBarUI.barHeight, UI.Height - margin.y));
		}

		static string NameKey(PinInstance pin)
		{
			string name = pin.Name;
			return new string((name ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
		}

		static List<(PinInstance src, PinInstance dst)> Pair(int mode, int shift)
		{
			List<(PinInstance, PinInstance)> pairs = new();
			int ns = sources.Count, nt = targets.Count;

			if (mode == ByName)
			{
				List<PinInstance> free = new(targets);
				foreach (PinInstance s in sources)
				{
					string key = NameKey(s);
					if (key.Length == 0) continue;
					int i = free.FindIndex(t => t.bitCount == s.bitCount && NameKey(t) == key);
					if (i < 0) continue;
					pairs.Add((s, free[i]));
					free.RemoveAt(i);
				}
			}
			else if (mode == OneToAll)
			{
				if (ns > 0)
				{
					PinInstance s = sources[((shift % ns) + ns) % ns];
					pairs.AddRange(targets.Where(t => t.bitCount == s.bitCount).Select(t => (s, t)));
				}
			}
			else
			{
				for (int i = 0; i < ns; i++)
				{
					int j = (mode == Reversed ? nt - 1 - i : i) + shift;
					if (j < 0 || j >= nt || sources[i].bitCount != targets[j].bitCount) continue;
					pairs.Add((sources[i], targets[j]));
				}
			}

			return pairs;
		}

		// Right-angle routes. Each wire gets its own vertical lane, ordered so that parallel wires don't cross.
		static List<WireInstance> BuildWires(List<(PinInstance src, PinInstance dst)> pairs)
		{
			List<WireInstance> wires = new();
			int order = chip.Wires.Count > 0 ? chip.Wires[^1].spawnOrder + 1 : 0;
			float grid = DrawSettings.GridSize;

			List<PinInstance> lanes = pairs
				.OrderBy(p => p.dst.GetWorldPos().y > p.src.GetWorldPos().y ? 0 : 1)
				.ThenBy(p => p.dst.GetWorldPos().y > p.src.GetWorldPos().y ? -p.src.GetWorldPos().y : p.src.GetWorldPos().y)
				.Select(p => p.src).Distinct().ToList();

			foreach ((PinInstance src, PinInstance dst) in pairs)
			{
				Vector2 a = src.GetWorldPos(), b = dst.GetWorldPos();
				List<Vector2> pts = new() { a };
				if (Mathf.Abs(a.y - b.y) > 0.001f)
				{
					float spacing = Mathf.Min(grid * 2, Mathf.Abs(b.x - a.x) / (lanes.Count + 1));
					float x = (a.x + b.x) / 2 + (lanes.IndexOf(src) - (lanes.Count - 1) / 2f) * spacing;
					pts.Add(new Vector2(x, a.y));
					pts.Add(new Vector2(x, b.y));
				}

				pts.Add(b);
				WireInstance wire = Make(src, dst, pts, order);
				if (ChipCleaner.HitsChip(chip, wire, pts))
				{
					List<Vector2> clear = ChipCleaner.FindClearRoute(chip, wire, a, b);
					if (clear != null) wire = Make(src, dst, clear, order);
				}

				wires.Add(wire);
				order++;
			}

			return wires;

			static WireInstance Make(PinInstance src, PinInstance dst, List<Vector2> pts, int order) => new(new WireInstance.ConnectionInfo { pin = src }, new WireInstance.ConnectionInfo { pin = dst }, pts.ToArray(), order);
		}

		static void Commit(List<(PinInstance src, PinInstance dst)> pairs)
		{
			List<WireInstance> wires = BuildWires(pairs);
			UndoController undo = chip.UndoController;
			undo.BeginGroup();
			foreach (WireInstance wire in wires)
			{
				chip.AddWire(wire, false);
				undo.RecordAddWire(wire);
			}

			undo.EndGroup();
			Cancel();
		}

		static Vector2 WorldToUI(Vector2 world) => UI.ScreenToUISpace(InputHelper.WorldCam.WorldToScreenPoint(world));

		static void Ring(Vector2 world, Color col)
		{
			Vector2 c = WorldToUI(world);
			UI.DrawCircle(c, 0.75f, col);
		}

		public static void Draw(Project project)
		{
			if (!Active) return;
			if (UIDrawer.ActiveMenu != UIDrawer.MenuType.None || project.ViewedChip != chip || !project.CanEditViewedChip)
			{
				Cancel();
				return;
			}

			bool fresh = Time.frameCount == startFrame; // ignore the click/key that started the tool
			if (!fresh && !CommandBar.CapturesKeys && (InputHelper.IsKeyDownThisFrame(KeyCode.Escape) || InputHelper.IsMouseDownThisFrame(MouseButton.Right)))
			{
				Cancel();
				return;
			}

			Color blue = new(0.35f, 0.6f, 1, 0.75f);
			string help;
			if (stage == Stage.Preview)
			{
				help = DrawPreview(fresh);
				if (!Active) return;
			}
			else
			{
				foreach (PinInstance pin in first) Ring(pin.GetWorldPos(), blue);
				Vector2 mouseWorld = InputHelper.MousePosWorld;

				if (!fresh && InputHelper.IsMouseDownThisFrame(MouseButton.Left) && !InputHelper.AltIsHeld && !InteractionState.MouseIsOverUI)
				{
					dragging = true;
					dragStart = mouseWorld;
					message = null;
				}

				if (dragging)
				{
					List<PinInstance> boxed = PinsInBox(dragStart, mouseWorld);
					Vector2 p0 = WorldToUI(dragStart), p1 = WorldToUI(mouseWorld);
					UI.DrawPanel(new Bounds2D(Vector2.Min(p0, p1), Vector2.Max(p0, p1)), new Color(0.35f, 0.6f, 1, 0.14f));
					foreach (PinInstance pin in boxed) Ring(pin.GetWorldPos(), new Color(1, 0.8f, 0.3f, 0.75f));

					if (InputHelper.IsMouseUpThisFrame(MouseButton.Left))
					{
						dragging = false;
						if (boxed.Count == 0) message = "No pins in that box, try again";
						else if (stage == Stage.FirstSet)
						{
							first = boxed;
							stage = Stage.SecondSet;
						}
						else
						{
							// Whichever way round gives more outputs-to-inputs is the direction
							List<PinInstance> srcA = first.Where(p => p.IsSourcePin).ToList(), dstB = boxed.Where(p => !p.IsSourcePin && IsFree(p)).ToList();
							List<PinInstance> srcB = boxed.Where(p => p.IsSourcePin).ToList(), dstA = first.Where(p => !p.IsSourcePin && IsFree(p)).ToList();
							int forward = Math.Min(srcA.Count, dstB.Count), backward = Math.Min(srcB.Count, dstA.Count);
							if (forward == 0 && backward == 0) message = "Need outputs in one box and unwired inputs in the other";
							else if (forward >= backward) StartPreview(srcA, dstB);
							else StartPreview(srcB, dstA);
						}
					}
				}

				help = message ?? (stage == Stage.FirstSet ? "CONNECT: drag a box over the first set of pins   (Esc to cancel)" : $"CONNECT: {first.Count} pin{(first.Count == 1 ? "" : "s")}. Now drag a box over the second set   (Esc to cancel)");
			}

			Vector2 helpPos = new(UI.HalfWidth, BottomBarUI.barHeight + 2);
			UI.DrawPanel(new Bounds2D(helpPos - new Vector2(49, 1.3f), helpPos + new Vector2(49, 1.3f)), new Color(0.09f, 0.09f, 0.1f, 0.95f));
			UI.DrawText(help, DrawSettings.ActiveUITheme.FontBold, 0.95f, helpPos, Anchor.TextCentre, message != null ? new Color(1, 0.6f, 0.45f) : Color.white);
		}

		static string DrawPreview(bool fresh)
		{
			scrollAccum -= InputHelper.MouseScrollDelta.y;
			while (scrollAccum >= 1)
			{
				offset++;
				scrollAccum--;
			}

			while (scrollAccum <= -1)
			{
				offset--;
				scrollAccum++;
			}

			if (InputHelper.IsKeyDownThisFrame(KeyCode.DownArrow)) offset++;
			if (InputHelper.IsKeyDownThisFrame(KeyCode.UpArrow)) offset--;
			int limit = Math.Max(sources.Count, targets.Count);
			offset = Mathf.Clamp(offset, -limit + 1, limit - 1);

			Vector2 mouse = UI.ScreenToUISpace(InputHelper.MousePos);
			Vector2 delta = mouse - ringCentre;
			int hovered = -1;
			if (delta.magnitude > 1.2f)
			{
				float slice = Mathf.PI * 2 / Modes.Length;
				float fromTop = Mathf.Repeat(Mathf.PI / 2 - Mathf.Atan2(delta.y, delta.x) + slice / 2, Mathf.PI * 2);
				hovered = Mathf.Min(Modes.Length - 1, (int)(fromTop / slice));
			}

			if (!fresh && !CommandBar.CapturesKeys)
			{
				string before = typed;
				if (InputHelper.IsKeyDownThisFrame(KeyCode.Backspace) && typed.Length > 0) typed = typed.Substring(0, typed.Length - 1);
				foreach (char c in InputHelper.InputStringThisFrame)
				{
					if (char.IsLetter(c) && typed.Length < 12) typed += c;
				}

				if (typed != before)
				{
					typedMode = ParseMode(typed);
					typedMousePos = InputHelper.MousePos;
				}
			}

			if (typedMode != -1 && (InputHelper.MousePos - typedMousePos).magnitude > 40)
			{
				typedMode = -1;
				typed = "";
			}

			if (typedMode != -1) hovered = typedMode;
			int mode = hovered == -1 ? defaultMode : hovered;
			List<(PinInstance src, PinInstance dst)> pairs = Pair(mode, offset);

			foreach (WireInstance wire in BuildWires(pairs))
			{
				for (int i = 0; i < wire.WirePointCount - 1; i++) UI.DrawLine(WorldToUI(wire.GetWirePoint(i)), WorldToUI(wire.GetWirePoint(i + 1)), 0.22f, new Color(0.5f, 0.75f, 1, 0.65f));
			}

			foreach (PinInstance pin in sources.Concat(targets)) Ring(pin.GetWorldPos(), new Color(1, 1, 1, 0.15f));
			foreach ((PinInstance src, PinInstance dst) in pairs)
			{
				Ring(src.GetWorldPos(), new Color(0.35f, 0.6f, 1, 0.75f));
				Ring(dst.GetWorldPos(), new Color(1, 0.8f, 0.3f, 0.75f));
			}

			UI.DrawCircle(ringCentre, 0.9f, new Color(1, 1, 1, 0.25f));
			Vector2[] spots = { new(0, 8.5f), new(11.5f, 0), new(0, -8.5f), new(-11.5f, 0) };
			Vector2 size = new(10, 2.4f);
			for (int i = 0; i < Modes.Length; i++)
			{
				Vector2 pos = ringCentre + spots[i];
				UI.Button(Modes[i], DrawSettings.ActiveUITheme.MenuButtonTheme, pos, size, true, false, false, Anchor.Centre, ignoreInputs: true);
				if (i == mode)
				{
					Bounds2D bounds = UI.PrevBounds;
					UI.DrawPanel(bounds, new Color(0.35f, 0.6f, 1, i == hovered ? 0.55f : 0.3f));
					UI.DrawText(Modes[i], DrawSettings.ActiveUITheme.FontBold, DrawSettings.ActiveUITheme.MenuButtonTheme.fontSize, bounds.Centre, Anchor.TextCentre, Color.white);
				}
			}

			bool confirmKey = !CommandBar.CapturesKeys && (InputHelper.IsKeyDownThisFrame(KeyCode.Return) || InputHelper.IsKeyDownThisFrame(KeyCode.KeypadEnter) || InputHelper.IsKeyDownThisFrame(KeyCode.Space));
			if (!fresh && (InputHelper.IsMouseDownThisFrame(MouseButton.Left) || confirmKey))
			{
				if (pairs.Count > 0)
				{
					Commit(pairs);
					return "";
				}

				message = "Nothing lines up in that mode";
			}

			if (pairs.Count > 0) message = null;
			if (message != null) return message;
			string counts = $"{sources.Count} output{(sources.Count == 1 ? "" : "s")}, {targets.Count} free input{(targets.Count == 1 ? "" : "s")}";
			string shift = offset != 0 ? $"   offset {offset:+#;-#}" : "";
			return $"{counts}   {pairs.Count} wire{(pairs.Count == 1 ? "" : "s")}{shift}   type t / n / r / o{(typed.Length > 0 ? " > " + typed : "")}   Enter or click: place   scroll: shift   Esc: cancel";
		}
	}
}
