using System;
using System.Collections.Generic;
using System.Linq;
using DLS.Description;
using DLS.Graphics;
using DLS.SaveSystem;
using Seb.Types;
using UnityEngine;

namespace DLS.Game
{
	// "Clean" button: arranges the chip in columns by signal flow and re-routes wires with right angles.
	public static class ChipCleaner
	{
		public class Snapshot
		{
			public int[] ids;
			public Vector2[] positions;
			public WireDescription[] wires;
		}

		public static Snapshot Capture(DevChipInstance chip)
		{
			DescriptionCreator.UpdateWireIndicesForDescriptionCreation(chip);
			return new Snapshot
			{
				ids = chip.Elements.Select(e => e.ID).ToArray(),
				positions = chip.Elements.Select(e => e.Position).ToArray(),
				wires = chip.Wires.Select(DescriptionCreator.CreateWireDescription).ToArray()
			};
		}

		public static void Restore(DevChipInstance chip, Snapshot s)
		{
			// Load all wires first (a wire may depend on another wire), and only then modify the chip
			WireInstance[] loaded = new WireInstance[s.wires.Length];

			WireInstance Load(int i)
			{
				if (loaded[i] != null) return loaded[i];
				int dep = s.wires[i].ConnectedWireIndex;
				if (dep >= 0) Load(dep);
				(WireInstance wire, bool failed) = DevChipInstance.TryLoadWireFromDescription(s.wires[i], i, chip, loaded);
				if (failed) throw new Exception("Clean: failed to rebuild wire");
				loaded[i] = wire;
				return wire;
			}

			for (int i = 0; i < loaded.Length; i++) Load(i);

			Dictionary<int, IMoveable> byId = chip.Elements.ToDictionary(e => e.ID);
			for (int i = 0; i < s.ids.Length; i++) byId[s.ids[i]].Position = s.positions[i];

			chip.Wires.Clear();
			chip.Wires.AddRange(loaded);
		}

		public static bool CanClean(DevChipInstance chip)
		{
			return chip.Elements.Count > 0 && chip.Wires.All(w => w.IsFullyConnected);
		}

		public static void Clean(Project project)
		{
			DevChipInstance chip = project.ViewedChip;
			if (!project.CanEditViewedChip || !CanClean(chip)) return;

			// With two or more things selected, only those get tidied
			List<IMoveable> selection = project.controller.SelectedElements.Count >= 2 ? project.controller.SelectedElements.ToList() : null;
			project.controller.CancelEverything();
			Snapshot before = Capture(chip);

			try
			{
				Snapshot after = CreateCleanLayout(chip, before, selection);
				Restore(chip, after);
				chip.UndoController.RecordClean(before, Capture(chip));
			}
			catch (Exception e)
			{
				Debug.LogError(e);
				Restore(chip, before);
			}
		}

		// True if any part of the route passes underneath a sub-chip
		internal static bool HitsChip(DevChipInstance chip, WireInstance wire, List<Vector2> pts)
		{
			foreach (SubChipInstance sub in chip.GetSubchips())
			{
				Vector2 half = sub.Size / 2 + Vector2.one * 0.03f;
				Vector2 min = sub.Position - half, max = sub.Position + half;

				for (int i = 0; i < pts.Count - 1; i++)
				{
					// The first and last segments are allowed to touch the chip they plug into
					if (i == 0 && ReferenceEquals(sub, wire.SourcePin.parent) && LeavesOutwards(wire.SourcePin, pts[0], pts[1])) continue;
					if (i == pts.Count - 2 && ReferenceEquals(sub, wire.TargetPin.parent) && LeavesOutwards(wire.TargetPin, pts[^1], pts[^2])) continue;

					Vector2 lo = Vector2.Min(pts[i], pts[i + 1]), hi = Vector2.Max(pts[i], pts[i + 1]);
					if (hi.x > min.x && lo.x < max.x && hi.y > min.y && lo.y < max.y) return true;
				}
			}

			return false;
		}

		// The wire through which this wire joins a drawn bus line (itself, or one it branches off), or null
		static WireInstance FindBusTap(WireInstance wire)
		{
			for (WireInstance w = wire; w.ConnectedWire != null; w = w.ConnectedWire)
			{
				if (w.ConnectedWire.IsBusWire) return w;
			}

			return null;
		}

		static bool LeavesOutwards(PinInstance pin, Vector2 pinPoint, Vector2 next) => (next.x - pinPoint.x) * pin.ForwardDir.x >= -0.001f;

		// Shortest right-angle route from a to b that doesn't pass underneath any sub-chip (null if none found)
		internal static List<Vector2> FindClearRoute(DevChipInstance chip, WireInstance wire, Vector2 a, Vector2 b)
		{
			float grid = DrawSettings.GridSize;
			float dirA = wire.SourcePin.ForwardDir.x, dirB = wire.TargetPin.ForwardDir.x;
			List<float> ys = new() { a.y, b.y };
			foreach (SubChipInstance sub in chip.GetSubchips())
			{
				for (int k = 2; k <= 6; k += 2)
				{
					ys.Add(sub.Position.y + sub.Size.y / 2 + grid * k);
					ys.Add(sub.Position.y - sub.Size.y / 2 - grid * k);
				}
			}

			List<Vector2> best = null;
			float bestLength = float.MaxValue;

			for (int i = 2; i <= 24; i += 2)
			{
				float xa = a.x + dirA * grid * i;
				for (int j = 2; j <= 24; j += 2)
				{
					float xb = b.x + dirB * grid * j;
					foreach (float y in ys)
					{
						float length = Mathf.Abs(xa - a.x) + Mathf.Abs(y - a.y) + Mathf.Abs(xb - xa) + Mathf.Abs(b.y - y) + Mathf.Abs(b.x - xb);
						if (length >= bestLength) continue;

						List<Vector2> pts = new() { a, new(xa, a.y), new(xa, y), new(xb, y), new(xb, b.y), b };
						if (HitsChip(chip, wire, pts)) continue;
						best = pts;
						bestLength = length;
					}
				}
			}

			return best;
		}

		// Nudge re-routed wires so that wires carrying different signals never run along the same line
		static void SeparateOverlappingWires(DevChipInstance chip, WireDescription[] routed, bool[] reroute)
		{
			float grid = DrawSettings.GridSize;
			int count = routed.Length;
			List<Vector2>[] paths = new List<Vector2>[count];
			for (int k = 0; k < count; k++)
			{
				paths[k] = routed[k].Points.ToList();
				if (reroute[k]) Simplify(paths[k]);
				else
				{
					// End points of saved wires are placeholders for the pin positions
					paths[k] = new List<Vector2>();
					for (int i = 0; i < chip.Wires[k].WirePointCount; i++) paths[k].Add(chip.Wires[k].GetWirePoint(i));
				}
			}

			bool SameSignal(int i, int j) => chip.Wires[i].SourcePin.Address.PinOwnerID == chip.Wires[j].SourcePin.Address.PinOwnerID && chip.Wires[i].SourcePin.Address.PinID == chip.Wires[j].SourcePin.Address.PinID;

			float OverlapOf(int k, List<Vector2> pts)
			{
				float total = 0;
				for (int other = 0; other < count; other++)
				{
					if (other == k || SameSignal(k, other)) continue;
					List<Vector2> o = paths[other];
					for (int i = 0; i < pts.Count - 1; i++)
					{
						for (int j = 0; j < o.Count - 1; j++) total += SharedLength(pts[i], pts[i + 1], o[j], o[j + 1], grid * 0.9f);
					}
				}

				return total;
			}

			for (int pass = 0; pass < 8; pass++)
			{
				bool improved = false;
				for (int k = 0; k < count; k++)
				{
					if (!reroute[k]) continue;
					float best = OverlapOf(k, paths[k]);
					if (best < 0.001f) continue;

					WireInstance wire = chip.Wires[k];
					bool hitBefore = HitsChip(chip, wire, paths[k]);
					List<Vector2> bestPath = null;

					// Try shifting each middle segment sideways, smallest shifts first
					for (int step = 1; step <= 40 && best > 0.001f; step++)
					{
						foreach (int sign in new[] { 1, -1 })
						{
							for (int i = 1; i < paths[k].Count - 2; i++)
							{
								List<Vector2> pts = new(paths[k]);
								bool vertical = Mathf.Abs(pts[i].x - pts[i + 1].x) < 0.001f;
								Vector2 shift = (vertical ? Vector2.right : Vector2.up) * (grid * step * sign);
								pts[i] += shift;
								pts[i + 1] += shift;

								if (i == 1 && vertical && (pts[1].x - pts[0].x) * wire.SourcePin.ForwardDir.x < grid) continue;
								if (i == pts.Count - 3 && vertical && (pts[^2].x - pts[^1].x) * wire.TargetPin.ForwardDir.x < grid) continue;
								if (!hitBefore && HitsChip(chip, wire, pts)) continue;

								float overlap = OverlapOf(k, pts);
								if (overlap < best - 0.001f)
								{
									best = overlap;
									bestPath = pts;
								}
							}
						}
					}

					if (bestPath != null)
					{
						paths[k] = bestPath;
						improved = true;
					}
				}

				if (!improved) break;
			}

			for (int k = 0; k < count; k++)
			{
				if (reroute[k]) routed[k].Points = paths[k].ToArray();
			}
		}

		// Remove repeated points and points in the middle of a straight run
		static void Simplify(List<Vector2> pts)
		{
			for (int i = pts.Count - 2; i > 0; i--)
			{
				Vector2 p = pts[i - 1], q = pts[i], r = pts[i + 1];
				bool straight = (Mathf.Abs(p.x - q.x) < 0.001f && Mathf.Abs(q.x - r.x) < 0.001f) || (Mathf.Abs(p.y - q.y) < 0.001f && Mathf.Abs(q.y - r.y) < 0.001f);
				if (straight) pts.RemoveAt(i);
			}
		}

		// Length over which two axis-aligned segments run along (nearly) the same line
		static float SharedLength(Vector2 a0, Vector2 a1, Vector2 b0, Vector2 b1, float tolerance)
		{
			for (int axis = 0; axis < 2; axis++)
			{
				int across = 1 - axis;
				if (Mathf.Abs(a0[across] - a1[across]) > 0.001f || Mathf.Abs(b0[across] - b1[across]) > 0.001f) continue;
				if (Mathf.Abs(a0[across] - b0[across]) > tolerance) continue;
				float lo = Mathf.Max(Mathf.Min(a0[axis], a1[axis]), Mathf.Min(b0[axis], b1[axis]));
				float hi = Mathf.Min(Mathf.Max(a0[axis], a1[axis]), Mathf.Max(b0[axis], b1[axis]));
				if (hi - lo > 0.01f) return hi - lo;
			}

			return 0;
		}

		static Snapshot CreateCleanLayout(DevChipInstance chip, Snapshot before, List<IMoveable> selection)
		{
			float grid = DrawSettings.GridSize;
			List<IMoveable> elements = selection ?? chip.Elements.ToList();
			Dictionary<int, int> indexOf = new();
			for (int i = 0; i < elements.Count; i++) indexOf[elements[i].ID] = i;
			int n = elements.Count;
			Vector2[] original = elements.Select(e => e.Position).ToArray();
			HashSet<int> anchorIds = Anchors.Current;
			// A bus with a line drawn between its ends stays put, so the wires tapping into it stay attached
			HashSet<int> busLineEnds = new(chip.Wires.Where(w => w.IsBusWire).SelectMany(w => new[] { w.SourcePin.parent.ID, w.TargetPin.parent.ID }));
			bool[] anchored = elements.Select(e => anchorIds.Contains(e.ID) || busLineEnds.Contains(e.ID)).ToArray();
			bool anyAnchored = anchored.Contains(true);

			List<int>[] next = new List<int>[n];
			List<int>[] prev = new List<int>[n];
			for (int i = 0; i < n; i++)
			{
				next[i] = new List<int>();
				prev[i] = new List<int>();
			}

			bool IsInternal(WireInstance w) => indexOf.ContainsKey(w.SourcePin.parent.ID) && indexOf.ContainsKey(w.TargetPin.parent.ID);
			List<WireInstance> internalWires = chip.Wires.Where(IsInternal).ToList();
			foreach (WireInstance w in internalWires) next[indexOf[w.SourcePin.parent.ID]].Add(indexOf[w.TargetPin.parent.ID]);

			// Depth-first search, ignoring edges that close a loop (feedback), to get a topological order
			int[] mark = new int[n];
			List<int> order = new();

			void Visit(int v)
			{
				mark[v] = 1;
				foreach (int t in next[v])
				{
					if (mark[t] == 1) continue; // feedback edge
					prev[t].Add(v);
					if (mark[t] == 0) Visit(t);
				}

				mark[v] = 2;
				order.Add(v);
			}

			bool IsInput(int i) => elements[i] is DevPinInstance p && p.IsInputPin;
			bool IsOutput(int i) => elements[i] is DevPinInstance p && !p.IsInputPin;

			foreach (int i in Enumerable.Range(0, n).OrderByDescending(IsInput).ThenByDescending(i => elements[i].Position.y))
			{
				if (mark[i] == 0) Visit(i);
			}

			order.Reverse();

			// Column of each element = longest path from the inputs
			int[] layer = new int[n];
			foreach (int v in order)
			{
				if (IsInput(v)) continue;
				int l = 1;
				foreach (int p in prev[v]) l = Mathf.Max(l, layer[p] + 1);
				layer[v] = l;
			}

			int last = 1;
			for (int i = 0; i < n; i++)
			{
				if (!IsOutput(i)) last = Mathf.Max(last, layer[i] + (IsInput(i) ? 1 : 1));
			}

			for (int i = 0; i < n; i++)
			{
				if (IsOutput(i)) layer[i] = last;
			}

			List<int>[] columns = new List<int>[last + 1];
			for (int c = 0; c <= last; c++) columns[c] = new List<int>();
			// Keep the user's top-to-bottom order as the starting point
			foreach (int i in Enumerable.Range(0, n).OrderByDescending(i => elements[i].Position.y)) columns[layer[i]].Add(i);
			if (chip.LastSavedDescription != null && chip.LastSavedDescription.CustomPinOrder)
			{
				List<DevPinInstance> ins = columns[0].Select(i => (DevPinInstance)elements[i]).ToList();
				columns[0] = DescriptionCreator.OrderPins(ins, chip.LastSavedDescription.InputPins).Select(p => indexOf[p.ID]).ToList();
			}

			Vector2 min = new(float.MaxValue, float.MaxValue), max = new(float.MinValue, float.MinValue);
			foreach (IMoveable e in elements)
			{
				min = Vector2.Min(min, e.Position);
				max = Vector2.Max(max, e.Position);
			}

			Vector2 centre = (min + max) / 2;
			float Snap(float v) => Mathf.Round(v / grid) * grid;

			// Place rows
			float gapY = grid * 4;
			float top = float.MinValue, bottom = float.MaxValue;
			float[] y = new float[n];

			void StackColumn(List<int> col)
			{
				// Input/output pins sit close together; chips get more room for wires
				float gap = col.All(i => elements[i] is DevPinInstance) ? grid * 2 : gapY;
				float total = col.Sum(i => elements[i].BoundingBox.Size.y) + gap * Mathf.Max(0, col.Count - 1);
				float cursor = centre.y + total / 2;
				foreach (int i in col)
				{
					float h = elements[i].BoundingBox.Size.y;
					y[i] = Snap(cursor - h / 2);
					cursor -= h + gap;
				}
			}

			for (int c = 0; c <= last; c++)
			{
				List<int> col = columns[c];
				// Internal columns and outputs follow the average height of whatever feeds them (fewer wire crossings)
				if (c == last)
				{
					// Output pins keep their order (it's also their order on the chip), so Clean never jumbles them
					ChipDescription saved = chip.LastSavedDescription;
					PinDescription[] custom = saved != null && saved.CustomPinOrder ? saved.OutputPins : null;
					List<int> sorted = DescriptionCreator.OrderPins(col.Select(i => (DevPinInstance)elements[i]), custom).Select(p => indexOf[p.ID]).ToList();
					col.Clear();
					col.AddRange(sorted);
				}
				else if (c > 0)
				{
					List<int> sorted = col.OrderByDescending(i => prev[i].Count > 0 ? prev[i].Average(p => y[p]) : elements[i].Position.y).ToList();
					col.Clear();
					col.AddRange(sorted);
				}

				StackColumn(col);
				foreach (int i in col)
				{
					float h = elements[i].BoundingBox.Size.y;
					top = Mathf.Max(top, y[i] + h / 2);
					bottom = Mathf.Min(bottom, y[i] - h / 2);
				}
			}

			// Column widths, and the space between columns (scales with the number of wires that need a lane there)
			float[] width = new float[last + 1];
			int[] lanes = new int[last + 1];
			for (int c = 0; c <= last; c++)
			{
				foreach (int i in columns[c]) width[c] = Mathf.Max(width[c], elements[i].BoundingBox.Size.x);
			}

			HashSet<(int gap, int owner, int pin)> laneKeys = new();
			foreach (WireInstance w in internalWires)
			{
				int ls = layer[indexOf[w.SourcePin.parent.ID]], lt = layer[indexOf[w.TargetPin.parent.ID]];
				laneKeys.Add((ls, w.SourcePin.Address.PinOwnerID, w.SourcePin.Address.PinID));
				laneKeys.Add((Mathf.Clamp(lt - 1, 0, last), w.SourcePin.Address.PinOwnerID, w.SourcePin.Address.PinID));
			}

			foreach (var key in laneKeys) lanes[key.gap]++;

			float laneGap = grid * 2;
			float[] x = new float[last + 1];
			float totalWidth = 0;
			float[] channel = new float[last + 1];
			for (int c = 0; c <= last; c++)
			{
				channel[c] = Mathf.Max(grid * 12, (lanes[c] + 4) * laneGap);
				totalWidth += width[c] + (c < last ? channel[c] : 0);
			}

			float left = centre.x - totalWidth / 2;
			for (int c = 0; c <= last; c++)
			{
				x[c] = left + width[c] / 2;
				left += width[c] + channel[c];
			}

			for (int i = 0; i < n; i++)
			{
				IMoveable e = elements[i];
				e.Position = new Vector2(0, 0);
				float offset = e.BoundingBox.Centre.x; // dev pins are not centred on their position
				e.Position = new Vector2(Snap(x[layer[i]] - offset), y[i]);
			}

			// Anchored parts stay where they are, and the rest of the layout bends to meet them
			if (anyAnchored)
			{
				Vector2?[] pull = new Vector2?[last + 1];
				for (int c = 0; c <= last; c++)
				{
					List<int> held = columns[c].Where(i => anchored[i]).ToList();
					if (held.Count == 0) continue;
					Vector2 sum = Vector2.zero;
					foreach (int i in held) sum += original[i] - elements[i].Position;
					pull[c] = sum / held.Count;
				}

				for (int c = 0; c <= last; c++)
				{
					int lo = c, hi = c;
					while (lo >= 0 && pull[lo] == null) lo--;
					while (hi <= last && pull[hi] == null) hi++;
					Vector2 shift;
					if (lo < 0) shift = pull[hi].Value;
					else if (hi > last || lo == hi) shift = pull[lo].Value;
					else shift = Vector2.Lerp(pull[lo].Value, pull[hi].Value, (c - lo) / (float)(hi - lo));
					shift = new Vector2(Snap(shift.x), Snap(shift.y));
					x[c] += shift.x;
					foreach (int i in columns[c]) elements[i].Position += shift;
				}

				for (int c = 0; c < last; c++) channel[c] = Mathf.Max(grid * 4, x[c + 1] - width[c + 1] / 2 - (x[c] + width[c] / 2));
			}

			// Line columns up with what they're wired to: a lone source (like a clock) goes level with the pin it feeds,
			// and the output pins are centred on the pins driving them
			for (int pass = 0; pass < 2; pass++)
			{
				for (int c = 0; c <= last; c++)
				{
					List<int> col = columns[c];
					if (col.Count == 0 || col.Any(i => anchored[i])) continue;
					float shiftY = 0;
					if (c == last)
					{
						List<WireInstance> incoming = internalWires.Where(w => layer[indexOf[w.TargetPin.parent.ID]] == c && layer[indexOf[w.SourcePin.parent.ID]] < c).ToList();
						if (incoming.Count == 0) continue;
						shiftY = incoming.Average(w => w.SourcePin.GetWorldPos().y - w.TargetPin.GetWorldPos().y);
					}
					else if (col.Count == 1 && prev[col[0]].Count == 0)
					{
						List<WireInstance> outgoing = internalWires.Where(w => indexOf[w.SourcePin.parent.ID] == col[0]).ToList();
						if (outgoing.Count == 0 || outgoing.Select(w => w.TargetPin.parent.ID).Distinct().Count() != 1) continue;
						shiftY = outgoing.Average(w => w.TargetPin.GetWorldPos().y - w.SourcePin.GetWorldPos().y);
					}
					else continue;

					foreach (int i in col) elements[i].Position += Vector2.up * shiftY;
				}
			}

			if (anyAnchored)
			{
				List<int> settled = new();
				for (int i = 0; i < n; i++)
				{
					if (!anchored[i]) continue;
					elements[i].Position = original[i];
					settled.Add(i);
				}

				bool Blocked(int i) => settled.Any(j =>
				{
					Bounds2D p = elements[i].BoundingBox, q = elements[j].BoundingBox;
					return Mathf.Abs(p.Centre.x - q.Centre.x) < (p.Size.x + q.Size.x) / 2 + grid && Mathf.Abs(p.Centre.y - q.Centre.y) < (p.Size.y + q.Size.y) / 2 + grid;
				});

				// Anything that landed on top of an anchored part slides to the nearest free spot in its column
				for (int c = 0; c <= last; c++)
				{
					foreach (int i in columns[c])
					{
						if (anchored[i]) continue;
						Vector2 home = elements[i].Position;
						for (int step = 1; step < 2000 && Blocked(i); step++) elements[i].Position = home + Vector2.up * (grid * ((step + 1) / 2) * (step % 2 == 1 ? -1 : 1));
						settled.Add(i);
					}
				}

				top = float.MinValue;
				bottom = float.MaxValue;
			}

			foreach (IMoveable e in elements)
			{
				top = Mathf.Max(top, e.BoundingBox.Centre.y + e.BoundingBox.Size.y / 2);
				bottom = Mathf.Min(bottom, e.BoundingBox.Centre.y - e.BoundingBox.Size.y / 2);
			}

			// One vertical lane per source pin and column gap, so wires from the same pin share a trunk
			Dictionary<(int gap, int owner, int pin), float> laneX = new();
			int[] used = new int[last + 2];

			float LaneFor(int gap, PinAddress src)
			{
				gap = Mathf.Clamp(gap, -1, last);
				var key = (gap, src.PinOwnerID, src.PinID);
				if (laneX.TryGetValue(key, out float lx)) return lx;
				float start;
				if (gap < 0) start = x[0] - width[0] / 2 - grid * 4 - used[gap + 1] * laneGap;
				else start = x[gap] + width[gap] / 2 + laneGap * 2 + used[gap + 1] * laneGap;
				used[gap + 1]++;
				laneX[key] = start;
				return start;
			}

			// Order the lanes so a fan of wires nests instead of crossing: going up, the top wire turns first;
			// going down, the bottom wire turns first. Both fans are centred in the space between the columns.
			for (int gapIndex = 0; gapIndex < last; gapIndex++)
			{
				var bent = internalWires
					.Where(w => layer[indexOf[w.SourcePin.parent.ID]] == gapIndex && layer[indexOf[w.TargetPin.parent.ID]] == gapIndex + 1)
					.GroupBy(w => (w.SourcePin.Address.PinOwnerID, w.SourcePin.Address.PinID))
					.Select(g => (g.Key, from: g.First().SourcePin.GetWorldPos().y, to: g.Average(w => w.TargetPin.GetWorldPos().y)))
					.Where(t => Mathf.Abs(t.to - t.from) > 0.001f)
					.ToList();
				var up = bent.Where(t => t.to > t.from).OrderByDescending(t => t.from).ToList();
				var down = bent.Where(t => t.to < t.from).OrderBy(t => t.from).ToList();
				int count = Mathf.Max(up.Count, down.Count);
				if (count == 0) continue;

				float first = x[gapIndex] + width[gapIndex] / 2 + (channel[gapIndex] - (count - 1) * laneGap) / 2;
				for (int r = 0; r < up.Count; r++) laneX[(gapIndex, up[r].Key.PinOwnerID, up[r].Key.PinID)] = Snap(first + r * laneGap);
				for (int r = 0; r < down.Count; r++) laneX[(gapIndex, down[r].Key.PinOwnerID, down[r].Key.PinID)] = Snap(first + r * laneGap);
				used[gapIndex + 1] = count;
			}

			// Wires that need new routes: anything touching a moved element, plus anything branching off such a wire
			bool[] reroute = new bool[chip.Wires.Count];
			bool changed = true;
			while (changed)
			{
				changed = false;
				for (int k = 0; k < reroute.Length; k++)
				{
					if (reroute[k] || chip.Wires[k].IsBusWire) continue;
					WireInstance w = chip.Wires[k];
					int dep = before.wires[k].ConnectedWireIndex;
					bool touches = indexOf.ContainsKey(w.SourcePin.parent.ID) || indexOf.ContainsKey(w.TargetPin.parent.ID);
					if (touches || (dep >= 0 && reroute[dep]))
					{
						reroute[k] = true;
						changed = true;
					}
				}
			}

			int below = 0, above = 0;
			WireDescription[] routed = new WireDescription[chip.Wires.Count];
			for (int k = 0; k < chip.Wires.Count; k++)
			{
				if (!reroute[k])
				{
					routed[k] = before.wires[k];
					continue;
				}

				WireInstance w = chip.Wires[k];
				Vector2 a = w.SourcePin.GetWorldPos(), b = w.TargetPin.GetWorldPos();

				WireInstance tap = FindBusTap(w);
				if (tap != null)
				{
					bool fromBus = tap.SourceConnectionInfo.IsConnectedAtWire;
					Vector2 join = tap.GetWirePoint(fromBus ? 0 : tap.WirePointCount - 1);
					routed[k] = new WireDescription
					{
						SourcePinAddress = w.SourcePin.Address,
						TargetPinAddress = w.TargetPin.Address,
						ConnectionType = fromBus ? WireConnectionType.ToWireSource : WireConnectionType.ToWireTarget,
						ConnectedWireIndex = chip.Wires.IndexOf(tap.ConnectedWire),
						ConnectedWireSegmentIndex = tap.GetWireConnectionInfo().wireConnectionSegmentIndex,
						Points = fromBus ? new[] { join, new Vector2(join.x, b.y), b } : new[] { a, new Vector2(join.x, a.y), join }
					};
					continue;
				}

				List<Vector2> pts = new() { a };
				bool isInternal = IsInternal(w);
				int ls = 0, lt = 0;
				if (isInternal)
				{
					ls = layer[indexOf[w.SourcePin.parent.ID]];
					lt = layer[indexOf[w.TargetPin.parent.ID]];
				}

				if (!isInternal)
				{
					if (Mathf.Abs(a.y - b.y) > 0.001f)
					{
						float midX = Snap((a.x + b.x) / 2);
						pts.Add(new Vector2(midX, a.y));
						pts.Add(new Vector2(midX, b.y));
					}
				}
				else if (lt == ls + 1)
				{
					if (Mathf.Abs(a.y - b.y) > 0.001f)
					{
						float lx = LaneFor(ls, w.SourcePin.Address);
						if (anyAnchored && b.x > a.x && (lx <= a.x || lx >= b.x)) lx = Snap((a.x + b.x) / 2);
						pts.Add(new Vector2(lx, a.y));
						pts.Add(new Vector2(lx, b.y));
					}
				}
				else
				{
					// Long wires run level with one of their own pins if nothing's in the way, otherwise just under the
					// chips they have to get past (not under the whole circuit). Feedback wires go over the top.
					float x1 = LaneFor(ls, w.SourcePin.Address);
					float x2 = LaneFor(lt - 1, w.SourcePin.Address);
					float trackY;
					if (lt <= ls) trackY = top + gapY + laneGap * above++;
					else
					{
						bool Clear(float ty) => !HitsChip(chip, w, new List<Vector2> { a, new(x1, a.y), new(x1, ty), new(x2, ty), new(x2, b.y), b });
						float first = Mathf.Abs(a.y - b.y) < 0.001f || a.y > b.y ? a.y : b.y, second = first == a.y ? b.y : a.y;
						if (Clear(first)) trackY = first;
						else if (Clear(second)) trackY = second;
						else
						{
							float lowest = Mathf.Min(a.y, b.y);
							for (int c = ls + 1; c < lt; c++)
							{
								foreach (int i in columns[c])
								{
									if (elements[i] is SubChipInstance) lowest = Mathf.Min(lowest, elements[i].BoundingBox.Centre.y - elements[i].BoundingBox.Size.y / 2);
								}
							}

							trackY = Snap(lowest - gapY - laneGap * below++);
						}
					}
					pts.Add(new Vector2(x1, a.y));
					pts.Add(new Vector2(x1, trackY));
					pts.Add(new Vector2(x2, trackY));
					pts.Add(new Vector2(x2, b.y));
				}

				pts.Add(b);
				if (HitsChip(chip, w, pts)) pts = FindClearRoute(chip, w, a, b) ?? pts;
				routed[k] = new WireDescription
				{
					SourcePinAddress = w.SourcePin.Address,
					TargetPinAddress = w.TargetPin.Address,
					ConnectionType = WireConnectionType.ToPins,
					ConnectedWireIndex = -1,
					ConnectedWireSegmentIndex = -1,
					Points = pts.ToArray()
				};
			}

			SeparateOverlappingWires(chip, routed, reroute);

			return new Snapshot
			{
				ids = elements.Select(e => e.ID).ToArray(),
				positions = elements.Select(e => e.Position).ToArray(),
				wires = routed
			};
		}
	}
}
