using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DLS.Description;
using DLS.SaveSystem;
using DLS.Simulation;

namespace DLS.Game
{
	// Runs input combinations through a private copy of the chip's simulation.
	// Rows are calculated as they're scrolled into view, so there's no limit on the number of inputs.
	public static class TruthTable
	{
		public static string Header = string.Empty;
		public static string Message; // set instead of rows if there's nothing to show
		public static long RowCount;

		static Project project;
		static ChipDescription desc;
		static DevPinInstance[] inputs, outputs;
		static int[] inWidths, outWidths;
		static int totalBits;
		static readonly Dictionary<long, string> cache = new();

		public static void Compute(Project p)
		{
			project = p;
			cache.Clear();
			Message = null;
			Header = string.Empty;
			RowCount = 0;

			DevChipInstance chip = project.ViewedChip;
			DevPinInstance[] pins = chip.Elements.OfType<DevPinInstance>().ToArray();
			inputs = pins.Where(x => x.IsInputPin).OrderByDescending(x => x.Position.y).ToArray();
			outputs = pins.Where(x => !x.IsInputPin).OrderByDescending(x => x.Position.y).ToArray();

			if (inputs.Length == 0 || outputs.Length == 0)
			{
				Message = "Add at least one input and one output first.";
				return;
			}

			totalBits = inputs.Sum(x => (int)x.BitCount);
			RowCount = 1L << Math.Min(totalBits, 62);

			string[] inNames = Names(inputs, "IN");
			string[] outNames = Names(outputs, "OUT");
			inWidths = inputs.Select((x, i) => Math.Max(inNames[i].Length, (int)x.BitCount)).ToArray();
			outWidths = outputs.Select((x, i) => Math.Max(outNames[i].Length, (int)x.BitCount)).ToArray();
			Header = Row(inNames, inWidths, outNames, outWidths);
			desc = DescriptionCreator.CreateChipDescription(chip);
		}

		// Returns false if the row hasn't been calculated yet and calculating it isn't allowed right now
		public static bool TryGetRow(long index, bool canCalculate, out string row)
		{
			if (cache.TryGetValue(index, out row)) return true;
			if (!canCalculate) return false;

			// Fresh copy for every row, so one row's state doesn't leak into the next
			SimChip sim = Simulator.BuildSimChip(desc, project.chipLibrary);
			uint[] values = new uint[inputs.Length];
			int shift = totalBits;
			for (int i = 0; i < inputs.Length; i++)
			{
				int bits = (int)inputs[i].BitCount;
				shift -= bits;
				values[i] = shift >= 63 ? 0 : (uint)((index >> shift) & ((1L << bits) - 1));
			}

			uint[] result = Simulator.EvaluateIsolated(sim, inputs.Select(x => x.ID).ToArray(), values, outputs.Select(x => x.ID).ToArray(), project.audioState.simAudio, out bool stable);
			string[] inCells = inputs.Select((x, i) => Bits(values[i], (int)x.BitCount)).ToArray();
			string[] outCells = outputs.Select((x, i) => Bits(result[i], (int)x.BitCount)).ToArray();
			row = Row(inCells, inWidths, outCells, outWidths) + (stable ? "" : "  * never settled");

			if (cache.Count > 20000) cache.Clear();
			cache[index] = row;
			return true;
		}

		static string[] Names(DevPinInstance[] pins, string fallback) => pins.Select((p, i) =>
		{
			string name = string.IsNullOrWhiteSpace(p.Pin.Name) ? fallback + (i + 1) : p.Pin.Name;
			return name.Length > 10 ? name.Substring(0, 10) : name;
		}).ToArray();

		static string Bits(uint state, int count)
		{
			StringBuilder sb = new();
			for (int b = count - 1; b >= 0; b--)
			{
				ushort v = PinState.GetBitTristatedValue(state, b);
				sb.Append(v >= 2 ? '-' : (char)('0' + v));
			}

			return sb.ToString();
		}

		static string Row(string[] ins, int[] inWidths, string[] outs, int[] outWidths)
		{
			string left = string.Join("  ", ins.Select((s, i) => s.PadRight(inWidths[i])));
			string right = string.Join("  ", outs.Select((s, i) => s.PadRight(outWidths[i])));
			return left + "  |  " + right;
		}
	}
}
