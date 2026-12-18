using System.Collections.Generic;
using System.Linq;

namespace DLS.Game
{
	// Renames the selected input/output pins from a pattern: "A#" -> A0, A1, A2... or a list: "sum, carry"
	// Options after the pattern: r = count from the bottom, 4 = start at 4, +2 = step by 2, x2 = double each time
	public static class PatternRename
	{
		const int MaxNameLength = 16;

		public static bool HasTargets(Project project) => project.controller.SelectedElements.OfType<DevPinInstance>().Any();

		// New name for each selected pin. Returns an error message, or null on success.
		static string Plan(Project project, string input, out List<(DevPinInstance pin, string name)> plan)
		{
			plan = new List<(DevPinInstance, string)>();
			if (!project.CanEditViewedChip) return "You're only viewing this chip";

			List<DevPinInstance> pins = project.controller.SelectedElements.OfType<DevPinInstance>().ToList();
			if (pins.Count == 0) return "Select the input or output pins to rename first";

			List<string> words = input.Trim().Split(' ').Where(w => w.Length > 0).ToList();
			bool reversed = false;
			int? startAt = null;
			int add = 1, multiply = 1;
			while (words.Count > 1)
			{
				string last = words[^1];
				if (last is "r" or "R") reversed = true;
				else if (last.Length > 1 && last[0] is 'x' or 'X' or '*' && int.TryParse(last.Substring(1), out int factor) && factor > 1) multiply = factor;
				else if (last.Length > 1 && last[0] == '+' && int.TryParse(last.Substring(1), out int step) && step > 0) add = step;
				else if (int.TryParse(last, out int n)) startAt = n;
				else break;
				words.RemoveAt(words.Count - 1);
			}

			// (doubling from 0 would go nowhere, so multiplying starts at 1 unless told otherwise)
			int start = startAt ?? (multiply > 1 ? 1 : 0);
			string pattern = string.Join(" ", words);
			if (pattern.Length == 0) return "Type a pattern, like A#  (options: r from the bottom, 4 start at 4, +2 step, x2 double)";

			string[] list = pattern.Contains(',') ? pattern.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray() : null;
			if (list == null && !pattern.Contains('#')) pattern += "#";

			// Inputs and outputs are numbered separately, each from the top (or the bottom with 'r')
			foreach (IGrouping<bool, DevPinInstance> side in pins.GroupBy(p => p.IsInputPin))
			{
				List<DevPinInstance> ordered = side.OrderByDescending(p => p.Position.y).ThenBy(p => p.Position.x).ToList();
				if (reversed) ordered.Reverse();
				long value = start;
				for (int i = 0; i < ordered.Count; i++, value = multiply > 1 ? value * multiply : value + add)
				{
					if (list != null && i >= list.Length) break;
					string name = list != null ? list[i] : pattern.Replace("#", value.ToString());
					if (name.Length > MaxNameLength) name = name.Substring(0, MaxNameLength);
					plan.Add((ordered[i], name));
				}
			}

			return null;
		}

		public static string Preview(Project project, string input)
		{
			string error = Plan(project, input, out var plan);
			if (error != null) return error;
			string shown = string.Join("   ", plan.Take(5).Select(t => t.pin.Pin.Name + " > " + t.name));
			return plan.Count > 5 ? shown + "   +" + (plan.Count - 5) + " more" : shown;
		}

		public static string Apply(Project project, string input)
		{
			string error = Plan(project, input, out var plan);
			if (error != null) return error;

			int[] ids = plan.Select(t => t.pin.ID).ToArray();
			string[] before = plan.Select(t => t.pin.Pin.Name).ToArray();
			string[] after = plan.Select(t => t.name).ToArray();
			foreach ((DevPinInstance pin, string name) in plan) pin.Pin.Name = name;
			project.ViewedChip.UndoController.RecordRename(ids, before, after);
			return null;
		}
	}
}
