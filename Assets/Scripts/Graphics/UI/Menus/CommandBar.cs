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
	// AutoCAD-style command line. Space opens it; type a command or a chip name and press Enter.
	public static class CommandBar
	{
		public static bool IsOpen { get; private set; }
		static int closedFrame = -10;
		// Keys belong to the bar while it's open, and on the frame it closes (so Esc/Enter don't leak into the game)
		public static bool CapturesKeys => IsOpen || Time.frameCount - closedFrame <= 1;

		enum Arg { None, AnyChip, CustomChip }

		class Command
		{
			public string name, hint, shortcut = "";
			public string[] aliases;
			public Arg arg;
			public Func<Project, string, string> run; // returns an error message, or null on success
		}

		class Suggestion
		{
			public string fill, label, hint;
		}

		static string text = "";
		static string lastCommand => Usage.last;

		class UsageData
		{
			public string last;
			public Dictionary<string, int> counts = new();
		}

		const string UsageKey = "commandbar_usage";
		static UsageData usage;
		static UsageData Usage => usage ??= LoadUsage();

		static UsageData LoadUsage()
		{
			try
			{
				UsageData data = Newtonsoft.Json.JsonConvert.DeserializeObject<UsageData>(PlayerPrefs.GetString(UsageKey, ""));
				if (data?.counts != null) return data;
			}
			catch (Exception e)
			{
				Debug.LogWarning(e);
			}

			return new UsageData();
		}

		static void RecordUse(string line)
		{
			Usage.last = line;
			Usage.counts[line] = Usage.counts.TryGetValue(line, out int n) ? n + 1 : 1;
			PlayerPrefs.SetString(UsageKey, Newtonsoft.Json.JsonConvert.SerializeObject(Usage));
			PlayerPrefs.Save();
		}

		// Shown before anything is typed. Row 0 is nearest the bar: the last command, then the most used.
		static void AddFrequentSuggestions(Project p)
		{
			selected = -1;
			bool StillValid(string line) => FindCommand(line.Split(' ')[0]) != null || FindChip(p, line) != null;
			IEnumerable<string> lines = Usage.counts.OrderByDescending(kv => kv.Value).Select(kv => kv.Key);
			if (Usage.last != null) lines = lines.Where(l => l != Usage.last).Prepend(Usage.last);
			foreach (string line in lines.Where(StillValid).Take(7))
			{
				int count = Usage.counts.TryGetValue(line, out int n) ? n : 1;
				suggestions.Add(new Suggestion { fill = line, label = line, hint = line == Usage.last ? "last used" : "used " + count + "x" });
			}
		}
		static string error;
		static int selected;
		static readonly List<Suggestion> suggestions = new();
		static readonly TextEdit edit = new();
		static List<Command> commands;

		static List<Command> Commands => commands ??= new List<Command>
		{
			C("use", "place a chip (add a number for a stack)", "", Arg.AnyChip, (p, a) => Use(p, a), "u"),
			C("open", "open a chip to edit it", "", Arg.CustomChip, (p, a) => Open(p, a), "o"),
			C("new", "start a new chip", "Ctrl+N", (p) => NewChip(p), "nw"),
			C("save", "save this chip", "Ctrl+S", (p) => Menu(p, UIDrawer.MenuType.ChipSave, true), "s"),
			C("library", "browse all chips", "Ctrl+L", (p) => Menu(p, UIDrawer.MenuType.ChipLibrary, true), "l", "lib"),
			C("find", "search your chips", "Ctrl+F", (p) => Menu(p, UIDrawer.MenuType.Search, false), "fd"),
			C("fit", "zoom to fit the whole circuit", "", (p) => Do(CameraController.FitView), "f"),
			C("clean", "tidy up layout and wires", "", (p) => Tool(p, "CLEAN"), "c"),
			C("anchor", "keep the selected parts where they are when you clean", "", (p) => Edit2(p, Anchors.ToggleSelection(p)), "an"),
			C("unanchor", "let the selected parts move again (all parts if none are selected)", "", (p) => Edit2(p, Anchors.ReleaseSelection(p)), "ua"),
			new Command { name = "make", hint = "turn the selected chips into a new chip, e.g. make ADDER", aliases = new[] { "mk" }, run = (p, a) => ChipFromSelection.Make(p, a) },
			new Command { name = "savecopy", hint = "save a copy of this chip (add a name, or get NAME 2)", aliases = new[] { "scp" }, run = (p, a) => LibraryTools.SaveCopy(p, a, null) },
			new Command { name = "quicksave", hint = "save without the menu (a new chip needs a name)", aliases = new[] { "qs" }, run = (p, a) => LibraryTools.QuickSave(p, a) },
			C("unorganize", "put the library back how it was before Chip organised it", "", (p) => LibraryTools.Unorganize(p)),
			C("unhotbar", "put the bottom bar back how it was before Chip changed it", "", (p) => LibraryTools.UndoHotbar(p)),
			C("schematic", "see inside every level, save or copy an image", "", (p) => Tool(p, "SCHEMATIC"), "sc"),
			C("truth", "truth table for this chip", "", (p) => Tool(p, "TRUTH TABLE"), "tt"),
			new Command { name = "connect", hint = "wire two sets of pins together (add t, n, r or o for the mode)", aliases = new[] { "cn" }, run = (p, a) => ConnectTool.BeginWithMode(p, a) },
			new Command { name = "rename", hint = "rename selected pins by pattern, e.g. rn A#", aliases = new[] { "rn" }, run = (p, a) => PatternRename.Apply(p, a) },
			C("note", "add a sticky note", "", (p) => Tool(p, "NOTE"), "n"),
			C("web", "community search sidebar", "", (p) => Tool(p, "SEARCH"), "w"),
			C("all", "select everything", "", (p) => Selection(p, "all"), "a"),
			C("copy", "copy the selection", "Ctrl+C", (p) => Selection(p, "copy"), "cp"),
			C("cut", "cut the selection", "Ctrl+X", (p) => Selection(p, "cut"), "x"),
			C("paste", "paste", "Ctrl+V", (p) => Selection(p, "paste"), "v"),
			C("duplicate", "duplicate the selection", "Shift+D", (p) => Selection(p, "duplicate"), "dup"),
			C("delete", "delete the selection", "Del", (p) => Selection(p, "delete"), "d", "del"),
			C("undo", "undo", "Ctrl+Z", (p) => Edit(p, p.ViewedChip.UndoController.TryUndo), "z"),
			C("redo", "redo", "Ctrl+Shift+Z", (p) => Edit(p, p.ViewedChip.UndoController.TryRedo), "y"),
			C("grid", "show or hide the grid", "Ctrl+G", (p) => Do(() => { p.ToggleGridDisplay(); p.SaveCurrentProjectDescription(); }), "g"),
			C("pause", "pause or resume the simulation", "Ctrl+Space", (p) => Do(() => { p.description.Prefs_SimPaused = !p.description.Prefs_SimPaused; p.SaveCurrentProjectDescription(); }), "run", "ps"),
			C("step", "advance a paused simulation one step", "Space when paused", (p) => Step(p), "st"),
			C("star", "pin a chip to the bottom bar", "", Arg.AnyChip, (p, a) => Star(p, a, true)),
			C("unstar", "take a chip off the bottom bar", "", Arg.AnyChip, (p, a) => Star(p, a, false)),
			new Command { name = "ask", hint = "ask Chip, your assistant", aliases = new[] { "chip", "ai" }, run = (p, a) => Do(() => Assistant.Open(a)) },
			C("prefs", "preferences", "Ctrl+P", (p) => Menu(p, UIDrawer.MenuType.Preferences, false), "p", "settings"),
			C("quit", "back to the main menu", "Ctrl+Q", (p) => Quit(p), "q"),
		};

		static Command C(string name, string hint, string shortcut, Arg arg, Func<Project, string, string> run, params string[] aliases) => new() { name = name, hint = hint, shortcut = shortcut, arg = arg, run = run, aliases = aliases };
		static Command C(string name, string hint, string shortcut, Func<Project, string> run, params string[] aliases) => new() { name = name, hint = hint, shortcut = shortcut, run = (p, _) => run(p), aliases = aliases };

		// ---- Actions ----
		static string Do(Action action)
		{
			action();
			return null;
		}

		static string Edit(Project p, Action action)
		{
			if (!p.CanEditViewedChip) return "You're only viewing this chip";
			action();
			return null;
		}

		static string Edit2(Project p, string error) => error;

		static string Menu(Project p, UIDrawer.MenuType menu, bool needsEdit)
		{
			if (needsEdit && !p.CanEditViewedChip) return "You're only viewing this chip";
			UIDrawer.SetActiveMenu(menu);
			return null;
		}

		static string Tool(Project p, string name) => Do(() => ToolTray.RunTool(name, p));

		static string Selection(Project p, string action)
		{
			if (p.controller.RunSelectionCommand(action)) return null;
			return action == "paste" ? "Nothing to paste" : "Nothing is selected";
		}

		static string Step(Project p)
		{
			if (!p.simPaused) return "Pause the simulation first";
			p.advanceSingleSimStep = true;
			return null;
		}

		static string NewChip(Project p)
		{
			if (!p.CanEditViewedChip) return "You're only viewing this chip";
			Confirmed(p, p.CreateBlankDevChip);
			return null;
		}

		static string Quit(Project p)
		{
			Confirmed(p, () =>
			{
				p.NotifyExit();
				UIDrawer.SetActiveMenu(UIDrawer.MenuType.MainMenu);
			});
			return null;
		}

		static void Confirmed(Project p, Action action)
		{
			if (p.ActiveChipHasUnsavedChanges()) UnsavedChangesPopup.OpenPopup(ok => { if (ok) action(); });
			else action();
		}

		static string FindChip(Project p, string name) => p.chipLibrary.allChips.Select(c => c.Name).FirstOrDefault(n => ChipDescription.NameMatch(n, name.Trim()));

		static string Use(Project p, string arg)
		{
			if (!p.CanEditViewedChip) return "You're only viewing this chip";
			arg = arg.Trim();
			if (arg.Length == 0) return "Type a chip name after 'use'";

			int count = 1;
			string name = FindChip(p, arg);
			int space = arg.LastIndexOf(' ');
			if (name == null && space > 0 && int.TryParse(arg.Substring(space + 1), out int n))
			{
				name = FindChip(p, arg.Substring(0, space));
				count = Mathf.Clamp(n, 1, 64);
			}

			if (name == null) return "No chip called '" + arg + "'";
			if (!p.ViewedChip.CanAddSubchip(name)) return name + " can't be placed inside this chip";

			p.controller.CancelEverything();
			for (int i = 0; i < count; i++) p.controller.StartPlacing(name);
			SearchPopup.AddRecentChip(name);
			return null;
		}

		static string Open(Project p, string arg)
		{
			arg = arg.Trim();
			string name = FindChip(p, arg);
			// A number after the name means nothing for 'open', so don't let it break the command
			int space = arg.LastIndexOf(' ');
			if (name == null && space > 0 && int.TryParse(arg.Substring(space + 1), out _)) name = FindChip(p, arg.Substring(0, space));
			if (name == null) return arg.Trim().Length == 0 ? "Type a chip name after 'open'" : "No chip called '" + arg.Trim() + "'";
			if (p.chipLibrary.IsBuiltinChip(name)) return name + " is built in, so it can't be opened";
			Confirmed(p, () => p.LoadDevChipOrCreateNewIfDoesntExist(name));
			return null;
		}

		static string Star(Project p, string arg, bool star)
		{
			string name = FindChip(p, arg);
			if (name == null) return "No chip called '" + arg.Trim() + "'";
			if (p.description.IsStarred(name, false) != star) p.SetStarred(name, star, false);
			return null;
		}

		// Entry point for the assistant: same commands, minus the ones that leave the project
		public static string RunFromAssistant(Project p, string line)
		{
			string trimmed = line.Trim();
			int space = trimmed.IndexOf(' ');
			Command command = FindCommand(space < 0 ? trimmed : trimmed.Substring(0, space));
			if (command != null && command.name is "quit" or "ask") return "'" + command.name + "' is up to the user";
			return trimmed.Length == 0 ? "empty command" : Execute(p, trimmed);
		}

		// ---- Parsing ----
		static Command FindCommand(string word) => Commands.FirstOrDefault(c => string.Equals(c.name, word, StringComparison.OrdinalIgnoreCase) || c.aliases.Any(a => string.Equals(a, word, StringComparison.OrdinalIgnoreCase)));

		// Runs the line if it's a valid command or chip name. Returns an error message, or null on success.
		static string Execute(Project p, string line)
		{
			string trimmed = line.Trim();
			int space = trimmed.IndexOf(' ');
			string head = space < 0 ? trimmed : trimmed.Substring(0, space);
			string rest = space < 0 ? "" : trimmed.Substring(space + 1);
			Command command = FindCommand(head);
			if (command != null && (command.arg != Arg.None || rest.Length == 0 || command.name is "ask" or "connect" or "rename" or "make" or "savecopy" or "quicksave")) return command.run(p, rest);
			return Use(p, trimmed);
		}

		static IEnumerable<string> MatchingChips(Project p, string query, bool customOnly)
		{
			string Loose(string s) => s.Replace("-", "").Replace(" ", "");
			string q = Loose(query);
			return p.chipLibrary.allChips.Select(c => c.Name)
				.Where(n => !customOnly || !p.chipLibrary.IsBuiltinChip(n))
				.Select(n => (n, rank: Loose(n).StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 0 : Loose(n).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 2))
				.Where(t => t.rank < 2)
				.OrderBy(t => t.rank).ThenBy(t => t.n.Length)
				.Select(t => t.n);
		}

		static void UpdateSuggestions(Project p)
		{
			suggestions.Clear();
			selected = 0;
			if (text.Length == 0)
			{
				AddFrequentSuggestions(p);
				return;
			}

			int space = text.IndexOf(' ');
			Command command = space < 0 ? null : FindCommand(text.Substring(0, space));
			// These take free text after them, so there's nothing to suggest
			if (command != null && command.name is "connect" or "rename" or "make" or "savecopy" or "quicksave") return;
			if (command != null && command.arg != Arg.None)
			{
				string query = text.Substring(space + 1).TrimStart();
				string head = text.Substring(0, space + 1);
				foreach (string chip in MatchingChips(p, query, command.arg == Arg.CustomChip).Take(6))
				{
					suggestions.Add(new Suggestion { fill = head + chip, label = chip, hint = command.hint });
				}

				return;
			}

			string typed = text.TrimStart();
			var matches = Commands
				.Where(c => c.name.StartsWith(typed, StringComparison.OrdinalIgnoreCase) || c.aliases.Any(a => string.Equals(a, typed, StringComparison.OrdinalIgnoreCase)))
				.OrderByDescending(c => c.aliases.Any(a => string.Equals(a, typed, StringComparison.OrdinalIgnoreCase)));
			List<Suggestion> commandRows = matches.Select(c => new Suggestion
			{
				fill = c.arg == Arg.None ? c.name : c.name + " ",
				label = c.name + (c.aliases.Length > 0 ? "  (" + c.aliases[0] + ")" : ""),
				hint = c.hint + (c.shortcut.Length > 0 ? "   " + c.shortcut : "")
			}).ToList();
			List<Suggestion> chipRows = MatchingChips(p, typed, false).Select(n => new Suggestion { fill = n, label = n, hint = "place chip" }).ToList();

			// An exact chip name beats a command that merely starts the same way
			bool exactCommand = FindCommand(typed) != null;
			List<Suggestion> first = exactCommand || chipRows.Count == 0 ? commandRows : chipRows;
			List<Suggestion> second = first == commandRows ? chipRows : commandRows;
			suggestions.AddRange(first.Take(5));
			suggestions.AddRange(second.Take(Math.Max(2, 7 - suggestions.Count)));
		}

		static void Submit(Project p)
		{
			string line = text.Trim();
			if (line.Length == 0 && selected >= 0 && selected < suggestions.Count) line = suggestions[selected].fill;
			if (line.Length == 0)
			{
				Close();
				return;
			}

			int space = line.IndexOf(' ');
			bool isCommand = FindCommand(space < 0 ? line : line.Substring(0, space)) != null;
			bool isChip = FindChip(p, line) != null;

			// Unfinished text: take the highlighted suggestion
			if (text.Length > 0 && suggestions.Count > 0 && !isChip)
			{
				string fill = suggestions[selected].fill;
				bool hasCount = space > 0 && int.TryParse(line.Substring(line.LastIndexOf(' ') + 1), out _);
				if (!isCommand || (space > 0 && !hasCount)) line = fill.Trim();
			}

			Command command = FindCommand(line);
			if (command != null && command.arg != Arg.None)
			{
				text = command.name + " ";
				UpdateSuggestions(p);
				return;
			}

			Close();
			string result = Execute(p, line);
			if (result == null)
			{
				RecordUse(line);
			}
			else
			{
				IsOpen = true;
				error = result;
			}
		}

		public static void OpenWith(Project p, string prefill)
		{
			IsOpen = true;
			text = prefill;
			error = null;
			UpdateSuggestions(p);
		}

		static void Close()
		{
			IsOpen = false;
			closedFrame = Time.frameCount;
			text = "";
			error = null;
			suggestions.Clear();
		}

		static void HandleKeys(Project p)
		{
			if (InputHelper.IsKeyDownThisFrame(KeyCode.Escape))
			{
				if (text.Length > 0 || error != null)
				{
					text = "";
					error = null;
					UpdateSuggestions(p);
				}
				else Close();

				return;
			}

			if (InputHelper.IsKeyDownThisFrame(KeyCode.Return) || InputHelper.IsKeyDownThisFrame(KeyCode.KeypadEnter))
			{
				Submit(p);
				return;
			}

			if (text.Length == 0 && InputHelper.IsKeyDownThisFrame(KeyCode.Space))
			{
				if (selected >= 0 && selected < suggestions.Count)
				{
					Submit(p);
					return;
				}

				string repeat = lastCommand;
				Close();
				if (repeat != null)
				{
					string result = Execute(p, repeat);
					if (result != null)
					{
						IsOpen = true;
						error = result;
					}
				}

				return;
			}

			if (suggestions.Count > 0)
			{
				if (InputHelper.IsKeyDownThisFrame(KeyCode.Tab) && selected >= 0)
				{
					string fill = suggestions[selected].fill;
					text = fill;
					UpdateSuggestions(p);
					return;
				}

				bool up = InputHelper.IsKeyDownThisFrame(KeyCode.UpArrow), down = InputHelper.IsKeyDownThisFrame(KeyCode.DownArrow);
				if (text.Length == 0)
				{
					// Nothing selected until Up is pressed, so Space still repeats the last command
					if (up) selected = Math.Min(selected + 1, suggestions.Count - 1);
					if (down) selected = Math.Max(selected - 1, -1);
				}
				else
				{
					if (up) selected = (selected + 1) % suggestions.Count;
					if (down) selected = (selected + suggestions.Count - 1) % suggestions.Count;
				}
			}

			string before = text;
			edit.HandleKeys(ref text, 120, 0, false);

			if (text != before)
			{
				error = null;
				UpdateSuggestions(p);
			}
		}

		public static void Draw(Project project)
		{
			if (UIDrawer.ActiveMenu != UIDrawer.MenuType.None)
			{
				if (IsOpen) Close();
				return;
			}

			if (!IsOpen)
			{
				bool space = InputHelper.IsKeyDownThisFrame(KeyCode.Space) && !InputHelper.CtrlIsHeld && !InputHelper.AltIsHeld && !InputHelper.ShiftIsHeld;
				// (while the simulation is paused, Space keeps its job of stepping the simulation)
				if (space && !Assistant.CapturesKeys && !ConnectTool.Active && !project.simPaused && Time.frameCount - closedFrame > 1 && !ContextMenu.HasFocus())
				{
					IsOpen = true;
					text = "";
					error = null;
					UpdateSuggestions(project);
				}

				if (!IsOpen) return;
			}
			else
			{
				HandleKeys(project);
				if (!IsOpen) return;
			}

			FontType font = DrawSettings.ActiveUITheme.FontBold;
			const float width = 62, height = 2.8f, fontSize = 1.35f, rowHeight = 2.4f;
			Vector2 min = new(UI.HalfWidth - width / 2, BottomBarUI.barHeight + 0.6f);
			Bounds2D bar = new(min, min + new Vector2(width, height));
			UI.DrawPanel(new Bounds2D(bar.Min - Vector2.one * 0.15f, bar.Max + Vector2.one * 0.15f), new Color(0.35f, 0.6f, 1, 0.9f));
			UI.DrawPanel(bar, new Color(0.09f, 0.09f, 0.1f, 0.97f));

			Vector2 textPos = new(min.x + 1, min.y + height / 2);
			UI.DrawText(">", font, fontSize, textPos, Anchor.TextCentreLeft, Color.white);
			float promptWidth = UI.CalculateTextSize("MMMMMMMMMM", fontSize, font).x / 5;
			edit.Draw(text, bar, new Vector2(textPos.x + promptWidth, textPos.y + height / 2), font, fontSize, height, 0, 1, true);

			string right = null;
			Color rightCol = new(1, 1, 1, 0.35f);
			if (error != null)
			{
				right = error;
				rightCol = new Color(1, 0.45f, 0.4f);
			}
			else if (text.Length == 0) right = lastCommand != null ? "Space: repeat \"" + lastCommand + "\"   Esc: close" : "type a command or chip name   Esc: close";

			if (right != null)
			{
				Vector2 pos = error != null ? new Vector2(UI.HalfWidth, bar.Max.y + 1.5f) : new Vector2(bar.Max.x - 1, textPos.y);
				if (error != null) UI.DrawPanel(new Bounds2D(new Vector2(min.x, bar.Max.y + 0.3f), new Vector2(bar.Max.x, bar.Max.y + 2.7f)), new Color(0.09f, 0.09f, 0.1f, 0.97f));
				UI.DrawText(right, font, 1.05f, pos, error != null ? Anchor.TextCentre : Anchor.TextCentreRight, rightCol);
			}

			int argStart = text.IndexOf(' ');
			if (error == null && argStart > 0 && FindCommand(text.Substring(0, argStart))?.name == "rename")
			{
				Bounds2D previewBox = new(new Vector2(min.x, bar.Max.y + 0.3f), new Vector2(bar.Max.x, bar.Max.y + 2.7f));
				UI.DrawPanel(previewBox, new Color(0.13f, 0.13f, 0.145f, 0.97f));
				UI.DrawText(PatternRename.Preview(project, text.Substring(argStart + 1)), font, 0.95f, previewBox.Centre, Anchor.TextCentre, new Color(0.6f, 0.8f, 1));
			}

			if (error == null)
			{
				for (int i = 0; i < suggestions.Count; i++)
				{
					Vector2 rowMin = new(min.x, bar.Max.y + 0.3f + i * rowHeight);
					Bounds2D row = new(rowMin, rowMin + new Vector2(width, rowHeight));
					UI.DrawPanel(row, i == selected ? new Color(0.22f, 0.36f, 0.6f, 0.97f) : new Color(0.13f, 0.13f, 0.145f, 0.97f));
					float y = rowMin.y + rowHeight / 2;
					UI.DrawText(suggestions[i].label, font, 1.2f, new Vector2(min.x + 1, y), Anchor.TextCentreLeft, Color.white);
					UI.DrawText(suggestions[i].hint + (i == selected ? "   [Tab]" : ""), font, 0.95f, new Vector2(row.Max.x - 1, y), Anchor.TextCentreRight, new Color(1, 1, 1, 0.5f));
				}
			}
		}
	}
}
