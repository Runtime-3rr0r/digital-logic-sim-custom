using System;
using System.Collections.Generic;
using System.Linq;
using DLS.Description;
using DLS.Graphics;
using DLS.SaveSystem;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace DLS.Game
{
	// Saving copies of chips, saving without the menu, and sorting the library into collections.
	// Every method returns an error message, or null on success.
	public static class LibraryTools
	{
		static string CheckNewName(Project p, string name)
		{
			if (!ChipSaveMenu.ValidateChipNameInput(name) || !SaveUtils.ValidFileName(name)) return "That name is too long or has characters a chip name can't use";
			if (p.chipLibrary.HasChip(name)) return "There's already a chip called " + name;
			return null;
		}

		public static string QuickSave(Project p, string nameArg)
		{
			if (!p.CanEditViewedChip) return "You're only viewing this chip";
			string name = (nameArg ?? "").Trim();
			ChipDescription desc = DescriptionCreator.CreateChipDescription(p.ViewedChip);

			if (p.ChipHasBeenSavedBefore)
			{
				if (name.Length > 0 && !ChipDescription.NameMatch(name, desc.Name)) return "This chip is already called " + desc.Name + ". For another one use: savecopy " + name;
			}
			else
			{
				if (name.Length == 0) return "This chip needs a name first, like: quicksave ADDER";
				string error = CheckNewName(p, name);
				if (error != null) return error;
				desc.Name = name;
				desc.Size = Vector2.Max(desc.Size, SubChipInstance.CalculateMinChipSize(desc.InputPins, desc.OutputPins, name));
			}

			p.SaveFromDescription(desc);
			return null;
		}

		// Copies the named library chip, or the chip being edited (as it is on screen) if no source is given.
		// Doesn't change which chip is open.
		public static string SaveCopy(Project p, string nameArg, string source)
		{
			ChipDescription original;
			if (source != null)
			{
				if (!p.chipLibrary.TryGetChipDescription(source, out original)) return "No chip called " + source;
				if (p.chipLibrary.IsBuiltinChip(source)) return source + " is built in, so it can't be copied";
			}
			else original = DescriptionCreator.CreateChipDescription(p.ViewedChip);

			string name = (nameArg ?? "").Trim();
			if (name.Length == 0)
			{
				if (string.IsNullOrEmpty(original.Name)) return "Give the copy a name, like: savecopy ADDER";
				for (int i = 2; ; i++)
				{
					string suffix = " " + i;
					int room = ChipSaveMenu.MaxLengthChipName.Length - suffix.Length;
					name = (original.Name.Length > room ? original.Name.Substring(0, room) : original.Name) + suffix;
					if (!p.chipLibrary.HasChip(name)) break;
				}
			}

			string error = CheckNewName(p, name);
			if (error != null) return error;

			ChipDescription copy = Saver.CloneChipDescription(original);
			copy.Name = name;
			copy.Size = Vector2.Max(copy.Size, SubChipInstance.CalculateMinChipSize(copy.InputPins, copy.OutputPins, name));
			Saver.SaveChip(copy, p.description.ProjectName);
			p.chipLibrary.NotifyChipSaved(copy);
			p.SetStarred(name, true, false, false);
			p.UpdateAndSaveProjectDescription();
			return null;
		}

		static string BackupKey(Project p) => "organize_backup|" + p.description.ProjectName;

		// { "MATH": ["ADD3", "4-BIT ADDER"], ... } moves each listed chip into that collection, creating it if needed.
		// Chips that aren't listed stay where they are.
		public static string Organize(Project p, JObject wanted)
		{
			if (wanted == null || !wanted.HasValues) return "no collections given";
			List<ChipCollection> collections = p.description.ChipCollections;

			// Keep the layout from before, so it can be put back
			string backup = JsonConvert.SerializeObject(collections.ToDictionary(c => c.Name, c => c.Chips.ToArray()));
			HashSet<ChipCollection> emptyBefore = new(collections.Where(c => c.Chips.Count == 0));
			bool any = false;

			foreach (JProperty group in wanted.Properties())
			{
				string title = group.Name.Trim();
				if (title.Length == 0 || group.Value is not JArray names) continue;
				List<string> chips = names.Select(t => p.chipLibrary.allChips.Select(c => c.Name).FirstOrDefault(n => ChipDescription.NameMatch(n, (string)t))).Where(n => n != null).Distinct().ToList();
				if (chips.Count == 0) continue;

				foreach (ChipCollection c in collections) c.Chips.RemoveAll(n => chips.Any(x => ChipDescription.NameMatch(x, n)));
				ChipCollection target = collections.FirstOrDefault(c => string.Equals(c.Name, title, StringComparison.OrdinalIgnoreCase));
				if (target == null) collections.Add(target = new ChipCollection(title));
				target.Chips.AddRange(chips);
				any = true;
			}

			if (!any) return "none of those chip names are in the library";

			List<string> unpinned = new();
			foreach (ChipCollection gone in collections.Where(c => c.Chips.Count == 0 && !emptyBefore.Contains(c)).ToList())
			{
				collections.Remove(gone);
				if (p.description.IsStarred(gone.Name, true)) unpinned.Add(gone.Name);
				p.SetStarred(gone.Name, false, true, false);
			}

			PlayerPrefs.SetString(BackupKey(p), backup);
			PlayerPrefs.SetString(BackupKey(p) + "|pins", JsonConvert.SerializeObject(unpinned));
			PlayerPrefs.Save();
			p.UpdateAndSaveProjectDescription();
			return null;
		}

		static string HotbarKey(Project p) => "hotbar_backup|" + p.description.ProjectName;

		// Sets the whole bottom bar, left to right. Chips by name, folders with a slash on the end: ["AND", "NOT", "MATH/"]
		public static string SetHotbar(Project p, JArray items)
		{
			if (items == null) return "no items given";
			List<string> wanted = new();
			List<string> unknown = new();
			foreach (JToken t in items)
			{
				string raw = ((string)t ?? "").Trim();
				bool folder = raw.EndsWith("/");
				string name = folder
					? p.description.ChipCollections.Select(c => c.Name).FirstOrDefault(n => string.Equals(n, raw.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
					: p.chipLibrary.allChips.Select(c => c.Name).FirstOrDefault(n => ChipDescription.NameMatch(n, raw));
				if (name == null) unknown.Add(raw);
				else
				{
					string entry = folder ? name + "/" : name;
					if (!wanted.Contains(entry)) wanted.Add(entry);
				}
			}

			// Change nothing if any name is wrong, so a typo can't empty the bar
			if (unknown.Count > 0) return "these aren't chips or folders (folders end in /): " + string.Join(", ", unknown);

			var starred = p.description.StarredList;
			PlayerPrefs.SetString(HotbarKey(p), JsonConvert.SerializeObject(starred.Select(s => s.IsCollection ? s.Name + "/" : s.Name).ToArray()));
			PlayerPrefs.Save();
			Fill(p, wanted);
			return null;
		}

		static void Fill(Project p, IEnumerable<string> entries)
		{
			var starred = p.description.StarredList;
			starred.Clear();
			foreach (string e in entries) starred.Add(e.EndsWith("/") ? new StarredItem(e.TrimEnd('/'), true) : new StarredItem(e, false));
			p.UpdateAndSaveProjectDescription();
		}

		public static string UndoHotbar(Project p)
		{
			string json = PlayerPrefs.GetString(HotbarKey(p), "");
			if (json.Length == 0) return "There's nothing to put back";
			Fill(p, JsonConvert.DeserializeObject<string[]>(json));
			PlayerPrefs.DeleteKey(HotbarKey(p));
			return null;
		}

		public static string Unorganize(Project p)
		{
			string json = PlayerPrefs.GetString(BackupKey(p), "");
			if (json.Length == 0) return "There's nothing to put back";
			Dictionary<string, string[]> saved = JsonConvert.DeserializeObject<Dictionary<string, string[]>>(json);
			List<ChipCollection> collections = p.description.ChipCollections;

			// Chips made since then stay in the library
			HashSet<string> known = new(saved.Values.SelectMany(v => v), ChipDescription.NameComparer);
			List<string> newer = collections.SelectMany(c => c.Chips).Where(n => !known.Contains(n)).ToList();
			collections.Clear();
			foreach (var pair in saved) collections.Add(new ChipCollection(pair.Key, pair.Value.Where(p.chipLibrary.HasChip).ToArray()));
			if (newer.Count > 0)
			{
				ChipCollection other = collections.FirstOrDefault(c => c.Name == "OTHER");
				if (other == null) collections.Add(other = new ChipCollection("OTHER"));
				other.Chips.AddRange(newer);
			}

			foreach (string name in JsonConvert.DeserializeObject<string[]>(PlayerPrefs.GetString(BackupKey(p) + "|pins", "[]")))
			{
				if (collections.Any(c => c.Name == name)) p.SetStarred(name, true, true, false);
			}

			PlayerPrefs.DeleteKey(BackupKey(p) + "|pins");
			PlayerPrefs.DeleteKey(BackupKey(p));
			p.UpdateAndSaveProjectDescription();
			return null;
		}
	}
}
