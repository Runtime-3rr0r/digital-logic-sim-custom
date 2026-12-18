using System;
using System.Collections.Generic;
using System.Linq;
using DLS.Description;
using DLS.Game;
using DLS.SaveSystem;
using DLS.Simulation;
using Seb.Helpers;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;
using Draw = Seb.Vis.Draw;

namespace DLS.Graphics
{
	// Shows the circuits inside the chip's sub-chips, nested in zones, down to a chosen number of levels
	public static class ViewAllMenu
	{
		const int MaxNodes = 6000;
		const float Pad = 1.2f;
		const float TitleHeight = 0.9f;

		class Node
		{
			public string label;
			public Vector2 size;
			public Vector2 pos; // bottom-left, relative to parent node
			public Color colour;
			public bool isPin, isZone;
			public PinDescription[] inputs, outputs;
			public int depth;
			public readonly List<Node> children = new();
			public readonly List<Link> links = new();
			// Port positions (relative to this node's bottom-left), keyed by pin ID
			public readonly Dictionary<int, Vector2> ports = new();
		}

		struct Link
		{
			public Vector2[] points;
			public SimPin source;
		}

		static Node root;
		static int levels = 1, maxLevels = 1, nodeCount;
		static bool tooBig;
		static Vector2 pan;
		static float zoom = 1;
		static bool dragging, needsFit;
		static Vector2 touchPanRemaining;
		static float touchZoomRemaining;
		static Vector2 dragMousePrev;

		// Image export
		static int captureFrame = -1;
		static string capturePath;
		static string message;
		static bool copyOnly;
		static float messageUntil;

		public static void OnMenuOpened()
		{
			Project project = Project.ActiveProject;
			ChipDescription desc = DescriptionCreator.CreateChipDescription(project.ViewedChip);
			maxLevels = Mathf.Max(1, MaxDepth(desc, project.chipLibrary, 0));
			levels = Mathf.Min(2, maxLevels);
			Rebuild();
			needsFit = true; // UI size is only known while drawing
			touchPanRemaining = Vector2.zero;
			touchZoomRemaining = 0;
			// Drop any trackpad movement from before the view opened
			TouchpadReader.Consume(out _, out _, out _);
			TrackpadInput.Consume(out _, out _);
		}

		static int MaxDepth(ChipDescription desc, ChipLibrary library, int guard)
		{
			int deepest = 0;
			if (guard > 32) return 0;
			foreach (SubChipDescription sub in desc.SubChips)
			{
				if (library.TryGetChipDescription(sub.Name, out ChipDescription d) && d.ChipType == ChipType.Custom)
				{
					deepest = Mathf.Max(deepest, MaxDepth(d, library, guard + 1));
				}
			}

			return deepest + 1;
		}

		static void Rebuild()
		{
			Project project = Project.ActiveProject;
			ChipDescription desc = DescriptionCreator.CreateChipDescription(project.ViewedChip);
			nodeCount = 0;
			tooBig = false;
			root = Build(desc, project.ViewedChip.SimChip, project.chipLibrary, 0);
			root.label = string.IsNullOrEmpty(desc.Name) ? "(unsaved chip)" : desc.Name;
		}

		static Node Build(ChipDescription desc, SimChip sim, ChipLibrary library, int depth)
		{
			Node zone = new() { label = desc.Name, isZone = true, depth = depth, colour = desc.Colour };
			List<Node> nodes = new();
			Dictionary<int, int> indexOf = new();
			PinDescription[] inputs = desc.InputPins ?? Array.Empty<PinDescription>();
			PinDescription[] outputs = desc.OutputPins ?? Array.Empty<PinDescription>();

			void Add(int id, Node node)
			{
				indexOf[id] = nodes.Count;
				nodes.Add(node);
				nodeCount++;
			}

			foreach (PinDescription p in inputs) Add(p.ID, PinNode(p, depth));
			foreach (SubChipDescription sub in desc.SubChips)
			{
				if (!library.TryGetChipDescription(sub.Name, out ChipDescription subDesc)) continue;
				bool expand = subDesc.ChipType == ChipType.Custom && depth + 1 < levels;
				if (expand && nodeCount > MaxNodes)
				{
					expand = false;
					tooBig = true;
				}

				SimChip subSim = null;
				if (sim != null) (_, subSim) = sim.TryGetSubChipFromID(sub.ID);
				Add(sub.ID, expand ? Build(subDesc, subSim, library, depth + 1) : BoxNode(subDesc, depth + 1));
			}

			foreach (PinDescription p in outputs) Add(p.ID, PinNode(p, depth));

			int n = nodes.Count;
			List<int>[] next = new List<int>[n];
			List<int>[] prev = new List<int>[n];
			for (int i = 0; i < n; i++)
			{
				next[i] = new List<int>();
				prev[i] = new List<int>();
			}

			WireDescription[] wires = desc.Wires ?? Array.Empty<WireDescription>();
			foreach (WireDescription w in wires)
			{
				if (indexOf.TryGetValue(w.SourcePinAddress.PinOwnerID, out int s) && indexOf.TryGetValue(w.TargetPinAddress.PinOwnerID, out int t)) next[s].Add(t);
			}

			int[] mark = new int[n];
			List<int> order = new();

			void Visit(int v)
			{
				mark[v] = 1;
				foreach (int t in next[v])
				{
					if (mark[t] == 1) continue; // feedback
					prev[t].Add(v);
					if (mark[t] == 0) Visit(t);
				}

				mark[v] = 2;
				order.Add(v);
			}

			for (int i = 0; i < n; i++)
			{
				if (mark[i] == 0) Visit(i);
			}

			order.Reverse();
			int firstOutput = n - outputs.Length;
			int[] layer = new int[n];
			int last = 1;
			foreach (int v in order)
			{
				if (v < inputs.Length || v >= firstOutput) continue;
				int l = 1;
				foreach (int p in prev[v]) l = Mathf.Max(l, layer[p] + 1);
				layer[v] = l;
				last = Mathf.Max(last, l + 1);
			}

			for (int i = firstOutput; i < n; i++) layer[i] = last;

			List<int>[] columns = new List<int>[last + 1];
			for (int c = 0; c <= last; c++) columns[c] = new List<int>();
			for (int i = 0; i < n; i++) columns[layer[i]].Add(i);

			const float gapY = 0.9f;
			float[] heights = columns.Select(col => col.Sum(i => nodes[i].size.y) + gapY * Mathf.Max(0, col.Count - 1)).ToArray();
			float innerHeight = Mathf.Max(1.5f, heights.Max());

			float[] centreY = new float[n];
			float x = Pad;
			for (int c = 0; c <= last; c++)
			{
				List<int> col = columns[c];
				if (c > 0) col = col.OrderByDescending(i => prev[i].Count > 0 ? prev[i].Average(p => centreY[p]) : 0).ToList();

				float width = col.Count > 0 ? col.Max(i => nodes[i].size.x) : 0;
				float y = Pad + (innerHeight + heights[c]) / 2;
				foreach (int i in col)
				{
					Node child = nodes[i];
					y -= child.size.y;
					child.pos = new Vector2(x + (width - child.size.x) / 2, y);
					centreY[i] = y + child.size.y / 2;
					y -= gapY;
				}

				x += width + (c < last ? 2.5f + 0.12f * Mathf.Min(40, col.Count) : 0);
			}

			float nameWidth = (zone.label?.Length ?? 0) * 0.34f + 1;
			zone.size = new Vector2(Mathf.Max(x + Pad, nameWidth), innerHeight + Pad * 2 + TitleHeight);
			zone.children.AddRange(nodes);

			// Ports on the zone's edges line up with the pins inside it
			for (int i = 0; i < inputs.Length; i++) zone.ports[inputs[i].ID] = new Vector2(0, centreY[i]);
			for (int i = 0; i < outputs.Length; i++) zone.ports[outputs[i].ID] = new Vector2(zone.size.x, centreY[firstOutput + i]);

			Vector2 Port(PinAddress address, out bool ok)
			{
				ok = indexOf.TryGetValue(address.PinOwnerID, out int i);
				if (!ok) return default;
				Node node = nodes[i];
				int key = node.isPin ? 0 : address.PinID;
				ok = node.ports.TryGetValue(key, out Vector2 local);
				if (node.isZone && ok)
				{
					return node.pos + local;
				}

				return node.pos + local;
			}

			foreach (WireDescription w in wires)
			{
				Vector2 a = Port(w.SourcePinAddress, out bool okA);
				Vector2 b = Port(w.TargetPinAddress, out bool okB);
				if (!okA || !okB) continue;

				Vector2[] points;
				if (b.x > a.x)
				{
					float midX = Mathf.Lerp(a.x, b.x, 0.5f);
					points = new[] { a, new Vector2(midX, a.y), new Vector2(midX, b.y), b };
				}
				else
				{
					float low = Pad * 0.5f;
					points = new[] { a, new Vector2(a.x + 0.6f, a.y), new Vector2(a.x + 0.6f, low), new Vector2(b.x - 0.6f, low), new Vector2(b.x - 0.6f, b.y), b };
				}

				SimPin source = null;
				if (sim != null)
				{
					try
					{
						source = sim.GetSimPinFromAddress(w.SourcePinAddress);
					}
					catch (Exception)
					{
						// Sim may briefly be out of sync; the wire is just drawn unpowered
					}
				}

				zone.links.Add(new Link { points = points, source = source });

				// Connect the zone's edge port to the pin node inside it
				if (indexOf.TryGetValue(w.TargetPinAddress.PinOwnerID, out int ti) && nodes[ti].isZone)
				{
					Node inner = nodes[ti].children.FirstOrDefault(ch => ch.isPin && ch.ports.ContainsKey(-1 - w.TargetPinAddress.PinID));
					if (inner != null) nodes[ti].links.Add(new Link { points = new[] { nodes[ti].ports[w.TargetPinAddress.PinID], inner.pos + new Vector2(0, inner.size.y / 2) }, source = source });
				}

				if (indexOf.TryGetValue(w.SourcePinAddress.PinOwnerID, out int si) && nodes[si].isZone)
				{
					Node inner = nodes[si].children.FirstOrDefault(ch => ch.isPin && ch.ports.ContainsKey(-1 - w.SourcePinAddress.PinID));
					if (inner != null) nodes[si].links.Add(new Link { points = new[] { inner.pos + new Vector2(inner.size.x, inner.size.y / 2), nodes[si].ports[w.SourcePinAddress.PinID] }, source = source });
				}
			}

			return zone;

			Node PinNode(PinDescription p, int d)
			{
				bool isInput = inputs.Contains(p);
				string name = string.IsNullOrWhiteSpace(p.Name) ? (isInput ? "IN" : "OUT") : p.Name;
				Node node = new() { label = name, isPin = true, depth = d, size = new Vector2(Mathf.Max(1.4f, name.Length * 0.3f + 0.6f), 0.7f), colour = new Color(0.1f, 0.1f, 0.1f) };
				node.ports[0] = new Vector2(isInput ? node.size.x : 0, node.size.y / 2);
				node.ports[-1 - p.ID] = Vector2.zero; // lets the parent find this pin by ID
				return node;
			}
		}

		static Node BoxNode(ChipDescription desc, int depth)
		{
			int ins = desc.InputPins?.Length ?? 0, outs = desc.OutputPins?.Length ?? 0;
			Node node = new() { label = desc.Name, depth = depth, colour = desc.Colour, inputs = desc.InputPins, outputs = desc.OutputPins };
			int LongestName(PinDescription[] pins) => pins == null || pins.Length == 0 ? 0 : Mathf.Min(8, pins.Max(p => p.Name?.Length ?? 0));
			float pinNameSpace = (LongestName(desc.InputPins) + LongestName(desc.OutputPins)) * 0.19f + 0.5f;
			node.size = new Vector2(Mathf.Max(2.6f, desc.Name.Length * 0.36f + 0.8f + pinNameSpace), Mathf.Max(1.3f, Mathf.Max(ins, outs) * 0.5f + 0.4f));
			for (int i = 0; i < ins; i++) node.ports[desc.InputPins[i].ID] = new Vector2(0, node.size.y * (1 - (i + 0.5f) / ins));
			for (int i = 0; i < outs; i++) node.ports[desc.OutputPins[i].ID] = new Vector2(node.size.x, node.size.y * (1 - (i + 0.5f) / outs));
			return node;
		}

		static void DrawPinNames(Node node, Vector2 min, Color col)
		{
			FontType font = DrawSettings.ActiveUITheme.FontBold;
			col.a = 0.8f;
			string Short(string name) => name == null ? "" : name.Length > 8 ? name.Substring(0, 8) : name;
			foreach (PinDescription p in node.inputs ?? Array.Empty<PinDescription>())
			{
				UI.DrawText(Short(p.Name), font, 0.27f * zoom, min + (node.ports[p.ID] + Vector2.right * 0.15f) * zoom, Anchor.TextCentreLeft, col);
			}

			foreach (PinDescription p in node.outputs ?? Array.Empty<PinDescription>())
			{
				UI.DrawText(Short(p.Name), font, 0.27f * zoom, min + (node.ports[p.ID] + Vector2.left * 0.15f) * zoom, Anchor.TextCentreRight, col);
			}
		}

		static void StartCapture(bool clipboardOnly)
		{
			copyOnly = clipboardOnly;
			string folder = clipboardOnly ? System.IO.Path.GetTempPath() : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Logic Sim");
			System.IO.Directory.CreateDirectory(folder);
			string name = string.Concat(root.label.Split(System.IO.Path.GetInvalidFileNameChars()));
			capturePath = System.IO.Path.Combine(folder, $"{name} level {levels} {DateTime.Now:yyyy-MM-dd HH-mm-ss}.png");
			captureFrame = 0;
			message = null;
		}

		// The screenshot is written at the end of a frame, so the toolbar is hidden for a few frames around it
		static void UpdateCapture()
		{
			captureFrame++;
			if (captureFrame == 2) ScreenCapture.CaptureScreenshot(capturePath);
			if (captureFrame < 6) return;

			bool exists = System.IO.File.Exists(capturePath);
			if (!exists && captureFrame < 300) return;

			captureFrame = -1;
			messageUntil = Time.unscaledTime + 8;
			if (!exists)
			{
				message = copyOnly ? "Couldn't copy the image" : "Couldn't save the image";
				return;
			}

			message = copyOnly ? "Copied. Ctrl+V to paste it." : "Saved to Pictures > Logic Sim, and copied. Ctrl+V to paste it.";
#if UNITY_STANDALONE_WIN
			try
			{
				string quoted = capturePath.Replace("'", "''");
				string script = "Start-Sleep -Milliseconds 700; Add-Type -AssemblyName System.Windows.Forms,System.Drawing; $i=[System.Drawing.Image]::FromFile('" + quoted + "'); [System.Windows.Forms.Clipboard]::SetImage($i); $i.Dispose()";
				if (copyOnly) script += "; Remove-Item -LiteralPath '" + quoted + "'";
				System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe", "-NoProfile -STA -EncodedCommand " + Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script))) { UseShellExecute = false, CreateNoWindow = true });
			}
			catch (Exception)
			{
				message = copyOnly ? "Couldn't copy the image" : "Saved to Pictures > Logic Sim (couldn't copy it)";
			}
#endif
		}

		static void Fit()
		{
			pan = root.size / 2;
			zoom = Mathf.Min(UI.Width * 0.92f / root.size.x, (UI.Height - 9) * 0.95f / root.size.y);
			zoom = Mathf.Min(zoom, 4);
		}

		public static void DrawMenu()
		{
			UI.DrawFullscreenPanel(new Color(0.16f, 0.16f, 0.17f, 0.98f));
			if (needsFit)
			{
				needsFit = false;
				Fit();
			}

			const float barHeight = 4;
			Vector2 viewMin = Vector2.zero, viewMax = new(UI.Width, UI.Height - barHeight);
			Vector2 mouse = UI.ScreenToUISpace(InputHelper.MousePos);
			Vector2 viewCentre = (viewMin + viewMax) / 2;
			bool mouseOverCopyIcon = mouse.x > UI.Width - 4.6f && mouse.y > viewMax.y - 4.4f;
			bool mouseInView = mouse.y < viewMax.y && !mouseOverCopyIcon;

			// Pan and zoom
			if (InputHelper.IsMouseDownThisFrame(MouseButton.Left) && mouseInView)
			{
				dragging = true;
				dragMousePrev = mouse;
			}

			if (!InputHelper.IsMouseHeld(MouseButton.Left) && !InputHelper.IsMouseHeld(MouseButton.Middle)) dragging = false;
			if (InputHelper.IsMouseDownThisFrame(MouseButton.Middle))
			{
				dragging = true;
				dragMousePrev = mouse;
			}

			if (dragging)
			{
				pan -= (mouse - dragMousePrev) / zoom;
				dragMousePrev = mouse;
			}

			// Trackpad: same two-finger pan and pinch as the main canvas
			TrackpadInput.Consume(out float pinchNotches, out Vector2 panNotches);
			TouchpadReader.Consume(out float touchX, out float touchY, out float touchPinch);
			float panSens = TrackpadInput.Multiplier(TrackpadInput.PanSlider);
			touchPanRemaining += new Vector2(-touchX, touchY) * (UI.Width / zoom * panSens) + panNotches * (8 / zoom);
			touchZoomRemaining += touchPinch * 0.75f * TrackpadInput.Multiplier(TrackpadInput.ZoomSlider) + pinchNotches * 0.3f;

			float ease = 1 - Mathf.Exp(-Time.unscaledDeltaTime * 28);
			pan += touchPanRemaining * ease;
			touchPanRemaining *= 1 - ease;
			if (Mathf.Abs(touchZoomRemaining) > 1e-5f)
			{
				Vector2 anchor = pan + (mouse - viewCentre) / zoom;
				zoom = Mathf.Clamp(zoom * Mathf.Exp(touchZoomRemaining * ease), 0.02f, 12);
				pan = anchor - (mouse - viewCentre) / zoom;
				touchZoomRemaining *= 1 - ease;
			}

			float scroll = TrackpadInput.GestureActive ? 0 : InputHelper.MouseScrollDelta.y;
			if (scroll != 0 && mouseInView)
			{
				Vector2 before = pan + (mouse - viewCentre) / zoom;
				zoom = Mathf.Clamp(zoom * Mathf.Pow(1.12f, Mathf.Clamp(scroll, -3, 3)), 0.02f, 12);
				pan = before - (mouse - viewCentre) / zoom;
			}

			using (UI.CreateMaskScopeMinMax(viewMin, viewMax))
			{
				DrawNode(root, Vector2.zero, viewCentre, viewMin, viewMax);
			}

			if (captureFrame >= 0)
			{
				UpdateCapture();
				if (captureFrame >= 0) return; // keep the toolbar out of the picture
			}

			if (message != null && Time.unscaledTime < messageUntil)
			{
				UI.DrawText(message, DrawSettings.ActiveUITheme.FontBold, 1.3f, new Vector2(UI.Width / 2, 2), Anchor.TextCentre, new Color(0.46f, 1, 0.54f));
			}

			// Toolbar
			ButtonTheme theme = DrawSettings.ActiveUITheme.MenuButtonTheme;
			UI.DrawPanel(new Bounds2D(new Vector2(0, UI.Height - barHeight), new Vector2(UI.Width, UI.Height)), DrawSettings.ActiveUITheme.StarredBarCol);
			float y = UI.Height - 0.7f;
			Vector2 size = new(12, 2.6f);
			int change = 0;
			if (UI.Button("LEVEL UP", theme, new Vector2(1, y), size, levels > 1, false, false, Anchor.TopLeft)) change = -1;
			if (UI.Button("LEVEL DOWN", theme, new Vector2(UI.PrevBounds.Right + 0.5f, y), size, levels < maxLevels, false, false, Anchor.TopLeft)) change = 1;
			bool all = UI.Button("ALL LEVELS", theme, new Vector2(UI.PrevBounds.Right + 0.5f, y), size, levels < maxLevels, false, false, Anchor.TopLeft);
			string status = $"Level {levels} of {maxLevels}" + (tooBig ? " (too big to open fully)" : "");
			UI.DrawText(status, DrawSettings.ActiveUITheme.FontBold, 1.5f, new Vector2(UI.PrevBounds.Right + 1.5f, y - size.y / 2), Anchor.TextCentreLeft, Color.white);
			bool fit = UI.Button("FIT", theme, new Vector2(UI.Width - 17.5f, y), new Vector2(8, 2.6f), true, false, false, Anchor.TopLeft);
			bool save = UI.Button("SAVE IMAGE", theme, new Vector2(UI.Width - 30f, y), new Vector2(12, 2.6f), true, false, false, Anchor.TopLeft);
			bool close = UI.Button("CLOSE", theme, new Vector2(UI.Width - 9f, y), new Vector2(8, 2.6f), true, false, false, Anchor.TopLeft);

			if (InputHelper.IsKeyDownThisFrame(KeyCode.UpArrow) && levels > 1) change = -1;
			if (InputHelper.IsKeyDownThisFrame(KeyCode.DownArrow) && levels < maxLevels) change = 1;
			if (all) change = maxLevels - levels;
			if (change != 0)
			{
				levels += change;
				Rebuild();
				Fit();
			}

			if (fit) Fit();
			if (save) StartCapture(false);

			// Copy icon (two overlapping pages) in the top-right corner of the schematic
			Vector2 iconPos = new(UI.Width - 1, UI.Height - barHeight - 0.8f);
			if (UI.Button("", theme, iconPos, new Vector2(3.4f, 3.4f), true, false, false, Anchor.TopRight)) StartCapture(true);
			Vector2 iconCentre = UI.PrevBounds.Centre;
			Vector2 page = new(1.3f, 1.65f), offset = new(0.32f, 0.32f);
			Color fill = new(0.16f, 0.16f, 0.17f);
			foreach (Vector2 c in new[] { iconCentre + offset, iconCentre - offset })
			{
				UI.DrawPanel(new Bounds2D(c - page / 2, c + page / 2), Color.white);
				UI.DrawPanel(new Bounds2D(c - page / 2 + Vector2.one * 0.17f, c + page / 2 - Vector2.one * 0.17f), fill);
			}
			if (close || KeyboardShortcuts.CancelShortcutTriggered) UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
		}

		static void DrawNode(Node node, Vector2 parentOrigin, Vector2 viewCentre, Vector2 viewMin, Vector2 viewMax)
		{
			Vector2 origin = parentOrigin + node.pos;
			Vector2 min = viewCentre + (origin - pan) * zoom;
			Vector2 size = node.size * zoom;
			Vector2 max = min + size;
			if (max.x < viewMin.x || min.x > viewMax.x || max.y < viewMin.y || min.y > viewMax.y) return;

			FontType font = DrawSettings.ActiveUITheme.FontBold;
			if (node.isZone)
			{
				float shade = 0.21f + 0.035f * Mathf.Min(node.depth, 6);
				Color border = node.depth == 0 ? new Color(0.45f, 0.45f, 0.5f) : Color.Lerp(node.colour, Color.white, 0.15f);
				float edge = Mathf.Max(0.06f, 0.07f * zoom);
				UI.DrawPanel(new Bounds2D(min - Vector2.one * edge, max + Vector2.one * edge), border);
				UI.DrawPanel(new Bounds2D(min, max), new Color(shade, shade, shade + 0.015f));
				if (zoom * 0.5f > 0.35f) UI.DrawText(node.label, font, 0.5f * zoom, new Vector2(min.x + 0.5f * zoom, max.y - 0.55f * zoom), Anchor.TextCentreLeft, border);

				foreach (Link link in node.links)
				{
					bool high = link.source != null && PinState.FirstBitHigh(link.source.State);
					Color col = high ? new Color(0.95f, 0.3f, 0.31f) : new Color(0.55f, 0.3f, 0.31f);
					for (int i = 0; i < link.points.Length - 1; i++)
					{
						Vector2 a = viewCentre + (origin + link.points[i] - pan) * zoom;
						Vector2 b = viewCentre + (origin + link.points[i + 1] - pan) * zoom;
						UI.DrawLine(a, b, Mathf.Max(0.04f, 0.05f * zoom), col);
					}
				}

				foreach (Node child in node.children) DrawNode(child, origin, viewCentre, viewMin, viewMax);
			}
			else
			{
				UI.DrawPanel(new Bounds2D(min, max), node.colour);
				float fontSize = 0.45f * zoom;
				if (fontSize > 0.35f)
				{
					Color text = node.isPin || node.colour.grayscale < 0.6f ? Color.white : Color.black;
					UI.DrawText(node.label, font, fontSize, (min + max) / 2, Anchor.TextCentre, text);
					if (!node.isPin && zoom * 0.27f > 0.3f) DrawPinNames(node, min, text);
				}
			}
		}
	}
}
