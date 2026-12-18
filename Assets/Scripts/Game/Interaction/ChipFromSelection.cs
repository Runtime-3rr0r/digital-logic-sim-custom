using System;
using System.Collections.Generic;
using System.Linq;
using DLS.Description;
using DLS.Graphics;
using DLS.SaveSystem;
using UnityEngine;

namespace DLS.Game
{
	// Turns the selected sub-chips into a new chip in the library, and puts that chip where they were.
	// Every connection that crossed the edge of the selection becomes a pin on the new chip.
	public static class ChipFromSelection
	{
		class Port
		{
			public PinInstance inner;
			public List<PinInstance> innerTargets = new();
			public List<PinInstance> outside = new();
			public PinInstance outsideSource;
			public PinDescription pin;
		}

		// Returns an error message, or null on success
		public static string Make(Project p, string nameArg)
		{
			if (!p.CanEditViewedChip) return "You're only viewing this chip";
			DevChipInstance chip = p.ViewedChip;
			List<SubChipInstance> parts = p.controller.SelectedElements.OfType<SubChipInstance>().ToList();
			if (parts.Count == 0) return "Select the chips to turn into a new chip first";
			if (parts.Any(s => s.IsBus)) return "Buses can't go into a new chip this way, leave them out of the selection";

			string name = (nameArg ?? "").Trim();
			if (name.Length == 0) return "Type a name, like: make ADDER";
			if (!ChipSaveMenu.ValidateChipNameInput(name) || !SaveUtils.ValidFileName(name)) return "That name is too long or has characters a chip name can't use";
			if (p.chipLibrary.HasChip(name)) return "There's already a chip called " + name;

			HashSet<int> ids = new(parts.Select(s => s.ID));
			bool Inside(PinInstance pin) => pin.parent is SubChipInstance s && ids.Contains(s.ID);

			List<WireInstance> internalWires = new();
			Dictionary<PinInstance, Port> inputs = new(), outputs = new();
			HashSet<PinInstance> used = new();
			foreach (WireInstance w in chip.Wires)
			{
				if (!w.IsFullyConnected) continue;
				bool from = Inside(w.SourcePin), to = Inside(w.TargetPin);
				if (from) used.Add(w.SourcePin);
				if (to) used.Add(w.TargetPin);

				if (from && to) internalWires.Add(w);
				else if (to)
				{
					if (!inputs.TryGetValue(w.SourcePin, out Port port)) inputs[w.SourcePin] = port = new Port { outsideSource = w.SourcePin, inner = w.TargetPin };
					port.innerTargets.Add(w.TargetPin);
				}
				else if (from)
				{
					if (!outputs.TryGetValue(w.SourcePin, out Port port)) outputs[w.SourcePin] = port = new Port { inner = w.SourcePin };
					port.outside.Add(w.TargetPin);
				}
			}

			List<Port> ins = inputs.Values.ToList(), outs = outputs.Values.ToList();
			// Pins with nothing on them yet become pins of the new chip too
			foreach (SubChipInstance s in parts)
			{
				foreach (PinInstance pin in s.AllPins)
				{
					if (used.Contains(pin)) continue;
					if (pin.IsSourcePin) outs.Add(new Port { inner = pin });
					else
					{
						Port port = new() { inner = pin };
						port.innerTargets.Add(pin);
						ins.Add(port);
					}
				}
			}

			ins = ins.OrderByDescending(x => x.innerTargets.Max(t => t.GetWorldPos().y)).ToList();
			outs = outs.OrderByDescending(x => x.inner.GetWorldPos().y).ToList();

			Vector2 min = new(float.MaxValue, float.MaxValue), max = new(float.MinValue, float.MinValue);
			foreach (SubChipInstance s in parts)
			{
				min = Vector2.Min(min, s.Position - s.Size / 2);
				max = Vector2.Max(max, s.Position + s.Size / 2);
			}

			Vector2 centre = (min + max) / 2;
			float edge = (max.x - min.x) / 2 + 2;

			System.Random rng = new();
			HashSet<int> taken = new(ids);
			int NewId()
			{
				int id;
				do id = rng.Next(1, int.MaxValue);
				while (!taken.Add(id));
				return id;
			}

			string PinName(string preferred, string fallback) => string.IsNullOrWhiteSpace(preferred) ? fallback : preferred;

			float Spread(int i, int count, float wanted) => count <= 8 ? wanted : ((count - 1) / 2f - i) * 0.6f;
			float previous = float.MaxValue;
			for (int i = 0; i < ins.Count; i++)
			{
				Port port = ins[i];
				PinInstance first = port.innerTargets[0];
				string label = port.outsideSource?.parent is DevPinInstance ? PinName(port.outsideSource.Name, first.Name) : first.Name;
				float y = Mathf.Min(first.GetWorldPos().y - centre.y, previous - 0.6f);
				previous = y;
				port.pin = new PinDescription(label, NewId(), new Vector2(-edge, y), first.bitCount, PinColour.Red, PinValueDisplayMode.Off);
			}

			previous = float.MaxValue;
			for (int i = 0; i < outs.Count; i++)
			{
				Port port = outs[i];
				PinInstance named = port.outside.FirstOrDefault(t => t.parent is DevPinInstance);
				string label = named != null ? PinName(named.Name, port.inner.Name) : port.inner.Name;
				float y = Mathf.Min(port.inner.GetWorldPos().y - centre.y, previous - 0.6f);
				previous = y;
				port.pin = new PinDescription(label, NewId(), new Vector2(edge, y), port.inner.bitCount, default, PinValueDisplayMode.Off);
			}

			WireDescription Link(PinAddress source, PinAddress target, Vector2 a, Vector2 b)
			{
				float midX = (a.x + b.x) / 2;
				return new WireDescription
				{
					SourcePinAddress = source,
					TargetPinAddress = target,
					ConnectionType = WireConnectionType.ToPins,
					ConnectedWireIndex = -1,
					ConnectedWireSegmentIndex = -1,
					Points = Mathf.Abs(a.y - b.y) < 0.001f ? new[] { Vector2.zero, Vector2.zero } : new[] { Vector2.zero, new Vector2(midX, a.y), new Vector2(midX, b.y), Vector2.zero }
				};
			}

			List<WireDescription> wires = new();
			foreach (WireInstance w in internalWires) wires.Add(Link(w.SourcePin.Address, w.TargetPin.Address, w.SourcePin.GetWorldPos() - centre, w.TargetPin.GetWorldPos() - centre));
			foreach (Port port in ins)
			{
				foreach (PinInstance t in port.innerTargets.Distinct()) wires.Add(Link(new PinAddress(port.pin.ID, 0), t.Address, port.pin.Position, t.GetWorldPos() - centre));
			}

			foreach (Port port in outs) wires.Add(Link(port.inner.Address, new PinAddress(port.pin.ID, 0), port.inner.GetWorldPos() - centre, port.pin.Position));

			PinDescription[] inPins = ins.Select(x => x.pin).ToArray(), outPins = outs.Select(x => x.pin).ToArray();
			SubChipDescription[] subs = parts.Select(s =>
			{
				SubChipDescription d = DescriptionCreator.CreateSubChipDescription(s);
				d.Position = s.Position - centre;
				return d;
			}).ToArray();

			ChipDescription desc = new()
			{
				DLSVersion = Main.DLSVersion.ToString(),
				Name = name,
				NameLocation = NameDisplayLocation.Centre,
				Size = SubChipInstance.CalculateMinChipSize(inPins, outPins, name),
				Colour = Color.HSVToRGB((float)rng.NextDouble(), 0.65f, 0.7f),
				SubChips = subs,
				InputPins = inPins,
				OutputPins = outPins,
				Wires = wires.ToArray(),
				Displays = null,
				ChipType = ChipType.Custom
			};

			Saver.SaveChip(desc, p.description.ProjectName);
			p.chipLibrary.NotifyChipSaved(desc);
			p.SetStarred(name, true, false, false);
			p.UpdateAndSaveProjectDescription();

			// Swap the parts for the new chip, as one undo step
			p.controller.CancelEverything();
			for (int i = 0; i < parts.Count; i++) p.controller.Select(parts[i], i > 0);
			chip.UndoController.BeginGroup();
			try
			{
				p.controller.RunSelectionCommand("delete");

				int id = IDGenerator.GenerateNewElementID(chip);
				SubChipInstance made = new(desc, DescriptionCreator.CreateBuiltinSubChipDescriptionForPlacement(ChipType.Custom, name, id, centre));
				chip.AddNewSubChip(made, false);
				chip.UndoController.RecordAddElements(new List<IMoveable> { made }, false);

				void Connect(PinInstance src, PinInstance dst)
				{
					if (chip.Wires.Any(x => x.IsFullyConnected && x.SourcePin == src && x.TargetPin == dst)) return;
					Vector2 a = src.GetWorldPos(), b = dst.GetWorldPos();
					float midX = (a.x + b.x) / 2;
					Vector2[] points = Mathf.Abs(a.y - b.y) < 0.001f ? new[] { a, b } : new[] { a, new Vector2(midX, a.y), new Vector2(midX, b.y), b };
					int order = chip.Wires.Count > 0 ? chip.Wires[^1].spawnOrder + 1 : 0;
					WireInstance wire = new(new WireInstance.ConnectionInfo { pin = src }, new WireInstance.ConnectionInfo { pin = dst }, points, order);
					chip.AddWire(wire, false);
					chip.UndoController.RecordAddWire(wire);
				}

				foreach (Port port in ins)
				{
					if (port.outsideSource != null) Connect(port.outsideSource, made.InputPins.First(x => x.Address.PinID == port.pin.ID));
				}

				foreach (Port port in outs)
				{
					foreach (PinInstance t in port.outside) Connect(made.OutputPins.First(x => x.Address.PinID == port.pin.ID), t);
				}
			}
			finally
			{
				chip.UndoController.EndGroup();
			}

			return null;
		}
	}
}
