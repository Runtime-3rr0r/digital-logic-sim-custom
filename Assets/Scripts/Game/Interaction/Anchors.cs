using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DLS.Game
{
	// Parts the user has pinned in place, so Clean arranges everything else around them. Saved per project and chip.
	public static class Anchors
	{
		static string loadedKey;
		static HashSet<int> ids = new();

		static string Key()
		{
			Project p = Project.ActiveProject;
			return "anchors|" + p.description.ProjectName + "|" + p.ViewedChip.ChipName;
		}

		public static HashSet<int> Current
		{
			get
			{
				string key = Key();
				if (key != loadedKey)
				{
					loadedKey = key;
					ids = new HashSet<int>();
					foreach (string part in PlayerPrefs.GetString(key, "").Split(','))
					{
						if (int.TryParse(part, out int id)) ids.Add(id);
					}
				}

				return ids;
			}
		}

		public static void Set(IEnumerable<IMoveable> elements, bool on)
		{
			HashSet<int> set = Current;
			foreach (IMoveable e in elements)
			{
				if (on) set.Add(e.ID);
				else set.Remove(e.ID);
			}

			if (set.Count == 0) PlayerPrefs.DeleteKey(loadedKey);
			else PlayerPrefs.SetString(loadedKey, string.Join(",", set));
			PlayerPrefs.Save();
		}

		// Returns an error message, or null
		public static string ToggleSelection(Project p)
		{
			if (!p.CanEditViewedChip) return "You're only viewing this chip";
			List<IMoveable> selected = p.controller.SelectedElements.ToList();
			if (selected.Count == 0) return "Select the parts to anchor first";
			Set(selected, !selected.All(e => Current.Contains(e.ID)));
			p.controller.CancelEverything();
			return null;
		}

		public static string ReleaseSelection(Project p)
		{
			if (!p.CanEditViewedChip) return "You're only viewing this chip";
			List<IMoveable> selected = p.controller.SelectedElements.ToList();
			Set(selected.Count > 0 ? selected : p.ViewedChip.Elements.ToList(), false);
			p.controller.CancelEverything();
			return null;
		}
	}
}
