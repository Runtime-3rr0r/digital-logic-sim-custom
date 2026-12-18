using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DLS.Description;
using DLS.Game;
using DLS.Simulation;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Seb.Helpers;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	// "Chip", the in-game assistant. The brain is Claude Code (dls-assistant/wake.ps1), which talks to us through
	// json files in the dls-assistant folder (see CHIP.md there). This class is the body: avatar, chat and actions.
	public static class Assistant
	{
		public static bool IsOpen { get; private set; }
		static int typingEndedFrame = -10;
		static bool typing;
		// Keys belong to the chat box while it's focused (and on the frame it loses focus)
		// Only typing to Chip takes the keyboard. While he talks or points, the player can keep building.
		public static bool CapturesKeys => (IsOpen && typing) || Time.frameCount - typingEndedFrame <= 1;

		static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "dev", "dls-assistant");
		static string brainStatus = "";
		static float nextWakeAttempt;

		// Starts the bridge that does Chip's thinking (wake.ps1 does nothing if one is already running)
		static void EnsureBrain()
		{
			if (brainStatus is "starting" or "ready" || Time.unscaledTime < nextWakeAttempt) return;
			nextWakeAttempt = Time.unscaledTime + 15;
			try
			{
				ProcessStartInfo info = new("powershell.exe")
				{
					Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{Path.Combine(Root, "wake.ps1")}\" -GamePid {Process.GetCurrentProcess().Id}",
					WorkingDirectory = Root,
					UseShellExecute = true,
					WindowStyle = ProcessWindowStyle.Hidden
				};
				Process.Start(info);
			}
			catch (Exception e)
			{
				UnityEngine.Debug.LogError(e);
			}
		}

		// ---- Conversation state ----
		static string input = "";
		static readonly TextEdit inputEdit = new();
		static int inputWrap = 30;
		static string bubble;
		static bool waitingForNext;
		static string[] choices;
		static string chosen;
		static float awaitingReplySince = -1;
		static readonly Queue<JObject> actionQueue = new();
		static IEnumerator running;
		static bool Performing => running != null || actionQueue.Count > 0 || bubble != null || choices != null;
		static readonly List<string> notes = new();
		static float nextPoll;
		static bool listenerAlive;
		static bool LearnMode
		{
			get => PlayerPrefs.GetInt("assistant_learn", 1) == 1;
			set => PlayerPrefs.SetInt("assistant_learn", value ? 1 : 0);
		}

		// ---- Body state (UI space) ----
		static Vector2 pos, walkTarget;
		static bool placed;
		static Target pointTarget;
		static string poseName = "idle";
		static float[] customArms;
		static string customEyes, customMouth;
		static bool customHop;
		static float poseUntil;
		static float walkPhase;
		static readonly List<Marker> markers = new();
		static readonly List<Particle> particles = new();

		class Target
		{
			public int el = -1;
			public string pin;
			public Vector2 xy;
		}

		class Marker
		{
			public Target target;
			public string style, label;
			public Color col;
			public JArray shapes;
			public HashSet<WireInstance> wires;
			public float born;
		}

		struct Particle
		{
			public Vector2 pos, vel;
			public Color col;
			public float life;
		}

		public static void Open(string question = null)
		{
			IsOpen = true;
			EnsureBrain();
			typing = string.IsNullOrWhiteSpace(question);
			historyScroll = 0;
			if (!placed)
			{
				placed = true;
				pos = walkTarget = new Vector2(UI.Width - SidebarWidth - 7, -5);
			}

			walkTarget = HomePos;
			SetPose("wave", 1.6f);
			if (!string.IsNullOrWhiteSpace(question)) Ask(question);
		}

		public static void Close()
		{
			StopPerformance();
			IsOpen = false;
			talking = false;
			ForgetCircuit();
			EndTyping();
		}

		static Vector2 HomePos => new(UI.Width - SidebarWidth - 7, BottomBarUI.barHeight + 8);

		static void EndTyping()
		{
			if (typing) typingEndedFrame = Time.frameCount;
			typing = false;
		}

		static void StopPerformance()
		{
			typingEndedFrame = Time.frameCount;
			foreach (JObject skipped in actionQueue)
			{
				if ((string)skipped["do"] == "say") Remember("chip", (string)skipped["text"]);
			}

			actionQueue.Clear();
			running = null;
			bubble = null;
			choices = null;
			waitingForNext = false;
			markers.Clear();
			pointTarget = null;
			walkTarget = HomePos;
			awaitingReplySince = -1;
			SetPose("idle", 0);
		}

		static void SetPose(string name, float seconds)
		{
			poseName = name;
			customArms = null;
			customEyes = customMouth = null;
			customHop = false;
			poseUntil = seconds > 0 ? Time.unscaledTime + seconds : float.MaxValue;
		}

		// ---- Talking to the agent ----
		static void Ask(string text)
		{
			StopPerformance();
			EnsureBrain();
			talking = true;
			ForgetCircuit();
			Send(new JObject { ["event"] = "question", ["text"] = text });
			Remember("you", text);
		}

		static void Send(JObject message)
		{
			try
			{
				message["mode"] = LearnMode ? "learn" : "do";
				message["project"] = Project.ActiveProject.description.ProjectName;
				message["state"] = Snapshot();
				if (!historySent && history.Count > 0)
				{
					message["history"] = new JArray(history.Skip(Math.Max(0, history.Count - 40)).Select(h => h.who + ": " + h.text));
					message["history_note"] = "Your earlier chat with the player in this project. Carry on from it as the same conversation, and ignore chats from any other project.";
				}

				historySent = true;
				string inbox = Path.Combine(Root, "inbox");
				Directory.CreateDirectory(inbox);
				string name = DateTime.UtcNow.Ticks.ToString();
				string tmp = Path.Combine(inbox, name + ".tmp");
				File.WriteAllText(tmp, message.ToString(Formatting.None));
				File.Move(tmp, Path.Combine(inbox, name + ".json"));
				awaitingReplySince = Time.unscaledTime;
			}
			catch (Exception e)
			{
				Remember("chip", "I couldn't send that: " + e.Message);
			}
		}

		// ---- Chat history, kept per project ----
		static readonly List<(string who, string text)> history = new();
		static string historyFile;
		static bool historySent;
		static float historyScroll;

		static void LoadHistory(Project project)
		{
			history.Clear();
			historySent = false;
			historyScroll = 0;
			string name = string.Concat(project.description.ProjectName.Split(Path.GetInvalidFileNameChars()));
			historyFile = Path.Combine(Root, "chats", name + ".jsonl");
			try
			{
				if (!File.Exists(historyFile)) return;
				foreach (string line in File.ReadAllLines(historyFile))
				{
					try
					{
						JObject o = JObject.Parse(line);
						history.Add(((string)o["who"], (string)o["text"] ?? ""));
					}
					catch (JsonException)
					{
						// Skip a half-written line
					}
				}
			}
			catch (IOException e)
			{
				UnityEngine.Debug.LogError(e);
			}
		}

		static void Remember(string who, string text)
		{
			if (string.IsNullOrWhiteSpace(text) || historyFile == null) return;
			history.Add((who, text));
			historyScroll = 0;
			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(historyFile));
				File.AppendAllText(historyFile, new JObject { ["who"] = who, ["text"] = text }.ToString(Formatting.None) + "\n");
			}
			catch (IOException e)
			{
				UnityEngine.Debug.LogError(e);
			}
		}

		// ---- Sidebar: the whole conversation lives here, so only Chip himself is out on the workspace ----
		static float sidebarWidth = -1;
		static bool resizing;
		static float SidebarWidth
		{
			get
			{
				if (sidebarWidth < 0) sidebarWidth = PlayerPrefs.GetFloat("assistant_sidebar_width", 38);
				return Mathf.Clamp(sidebarWidth, 30, UI.Width * 0.6f);
			}
		}

		static readonly Color sideBg = new(0.149f, 0.149f, 0.141f), sideRaised = new(0.188f, 0.188f, 0.180f), sideHover = new(0.235f, 0.235f, 0.222f),
			sideBorder = new(0.29f, 0.29f, 0.275f), sideYou = new(0.085f, 0.085f, 0.08f), sideText = new(0.91f, 0.90f, 0.86f), sideDim = new(0.62f, 0.61f, 0.57f),
			sideAccent = new(0.80f, 0.42f, 0.28f);

		static void RoundRect(Vector2 min, Vector2 max, float r, Color col)
		{
			r = Mathf.Min(r, Mathf.Min(max.x - min.x, max.y - min.y) / 2);
			UI.DrawPanel(new Bounds2D(new Vector2(min.x + r, min.y), new Vector2(max.x - r, max.y)), col);
			UI.DrawPanel(new Bounds2D(new Vector2(min.x, min.y + r), new Vector2(max.x, max.y - r)), col);
			UI.DrawCircle(new Vector2(min.x + r, min.y + r), r, col);
			UI.DrawCircle(new Vector2(max.x - r, min.y + r), r, col);
			UI.DrawCircle(new Vector2(min.x + r, max.y - r), r, col);
			UI.DrawCircle(new Vector2(max.x - r, max.y - r), r, col);
		}

		static bool SoftButton(string label, Vector2 min, Vector2 size, Color fill, Color textCol, bool centred)
		{
			Vector2 max = min + size, mouse = UI.ScreenToUISpace(InputHelper.MousePos);
			bool hover = !resizing && mouse.x > min.x && mouse.x < max.x && mouse.y > min.y && mouse.y < max.y;
			RoundRect(min, max, 0.8f, hover ? Color.Lerp(fill, sideHover, fill == sideBg ? 1 : 0.6f) : fill);
			FontType font = DrawSettings.ActiveUITheme.FontRegular;
			Vector2 centreLeft = new(min.x + 1, min.y + size.y / 2);
			UI.DrawText(label, font, 1.02f, centred ? min + size / 2 : centreLeft, centred ? Anchor.TextCentre : Anchor.TextCentreLeft, textCol);
			return hover && InputHelper.IsMouseDownThisFrame(MouseButton.Left);
		}

		static void SubmitInput()
		{
			if (string.IsNullOrWhiteSpace(input)) return;
			string question = input.Trim();
			input = "";
			EndTyping();
			Ask(question);
		}

		static void DrawSidebar()
		{
			FontType font = DrawSettings.ActiveUITheme.FontRegular;
			const float fontSize = 1.08f, lineHeight = 1.75f, margin = 1.5f, header = 3.6f;
			Vector2 mouse = UI.ScreenToUISpace(InputHelper.MousePos);

			// Drag the left edge to resize
			float width = SidebarWidth;
			float edge = UI.Width - width;
			bool overEdge = Mathf.Abs(mouse.x - edge) < 0.9f && mouse.y > BottomBarUI.barHeight;
			if (overEdge && InputHelper.IsMouseDownThisFrame(MouseButton.Left)) resizing = true;
			if (resizing)
			{
				sidebarWidth = Mathf.Clamp(UI.Width - mouse.x, 30, UI.Width * 0.6f);
				width = SidebarWidth;
				edge = UI.Width - width;
				if (!InputHelper.IsMouseHeld(MouseButton.Left))
				{
					resizing = false;
					PlayerPrefs.SetFloat("assistant_sidebar_width", width);
				}
			}

			Bounds2D box = new(new Vector2(edge, BottomBarUI.barHeight), new Vector2(UI.Width, UI.Height));
			UI.DrawPanel(box, sideBg);
			bool grip = overEdge || resizing;
			UI.DrawPanel(new Bounds2D(new Vector2(edge - (grip ? 0.2f : 0.06f), box.Bottom), new Vector2(edge + (grip ? 0.2f : 0.06f), box.Top)), grip ? sideAccent : sideBorder);

			// Header
			UI.DrawCircle(new Vector2(box.Left + margin + 0.45f, box.Top - header / 2), 0.45f, sideAccent);
			UI.DrawText("Chip", DrawSettings.ActiveUITheme.FontBold, 1.2f, new Vector2(box.Left + margin + 1.6f, box.Top - header / 2), Anchor.TextCentreLeft, sideText);
			if (SoftButton("X", new Vector2(box.Right - 3.6f, box.Top - header / 2 - 1.3f), new Vector2(2.6f, 2.6f), sideBg, sideDim, true))
			{
				Close();
				return;
			}

			float charWidth = UI.CalculateTextSize("MMMMMMMMMM", fontSize, font).x / 10;
			float textWidth = width - margin * 2;
			int maxChars = Mathf.Max(10, (int)(textWidth / charWidth));

			// Composer: text on top, mode and send button underneath, all in one rounded box
			float boldCharWidth = UI.CalculateTextSize("MMMMMMMMMM", fontSize, DrawSettings.ActiveUITheme.FontBold).x / 10;
			inputWrap = Mathf.Max(10, (int)((textWidth - 2) / boldCharWidth));
			int inputLines = Mathf.Min(inputEdit.LineCount(input, inputWrap), 6);
			const float controls = 3.1f;
			Bounds2D composer = new(new Vector2(box.Left + 0.9f, box.Bottom + 0.9f), new Vector2(box.Right - 0.9f, box.Bottom + 0.9f + inputLines * lineHeight + 1.3f + controls));
			Bounds2D field = new(new Vector2(composer.Left, composer.Bottom + controls), composer.Max);
			if (InputHelper.IsMouseDownThisFrame(MouseButton.Left) && !resizing)
			{
				if (mouse.x > field.Left && mouse.x < field.Right && mouse.y > field.Bottom && mouse.y < field.Top) typing = true;
				else EndTyping();
			}

			RoundRect(composer.Min - Vector2.one * 0.12f, composer.Max + Vector2.one * 0.12f, 1.4f, typing ? Color.Lerp(sideBorder, sideDim, 0.5f) : sideBorder);
			RoundRect(composer.Min, composer.Max, 1.3f, sideRaised);
			Vector2 textTopLeft = new(composer.Left + 1.2f, composer.Top - 0.95f);
			if (input.Length == 0 && !typing) UI.DrawText("Reply to Chip...", font, fontSize, new Vector2(textTopLeft.x, textTopLeft.y - lineHeight / 2), Anchor.TextCentreLeft, sideDim);
			else inputEdit.Draw(input, field, textTopLeft, DrawSettings.ActiveUITheme.FontBold, fontSize, lineHeight, inputWrap, 6, typing);

			if (SoftButton(LearnMode ? "Learn mode" : "Do mode", new Vector2(composer.Left + 0.5f, composer.Bottom + 0.5f), new Vector2(11.5f, 2.3f), sideRaised, sideDim, true)) LearnMode = !LearnMode;
			Vector2 sendMin = new(composer.Right - 3.1f, composer.Bottom + 0.5f);
			bool canSend = !string.IsNullOrWhiteSpace(input);
			if (SoftButton("", sendMin, new Vector2(2.6f, 2.3f), canSend ? sideAccent : sideHover, sideText, true) && canSend) SubmitInput();
			Vector2 ac = sendMin + new Vector2(1.3f, 1.15f);
			Color arrow = canSend ? Color.white : sideDim;
			UI.DrawLine(ac + Vector2.down * 0.6f, ac + Vector2.up * 0.6f, 0.13f, arrow);
			UI.DrawLine(ac + Vector2.up * 0.6f, ac + new Vector2(-0.52f, 0.08f), 0.13f, arrow);
			UI.DrawLine(ac + Vector2.up * 0.6f, ac + new Vector2(0.52f, 0.08f), 0.13f, arrow);

			// Choices or the continue button stack just above the composer
			float y = composer.Top + 0.8f;
			int maxButtonChars = Mathf.Max(8, (int)((textWidth - 1) / charWidth));
			if (choices != null)
			{
				for (int i = choices.Length - 1; i >= 0; i--)
				{
					string label = choices[i].Length > maxButtonChars ? choices[i].Substring(0, maxButtonChars - 2) + ".." : choices[i];
					if (SoftButton(label, new Vector2(box.Left + 0.9f, y), new Vector2(width - 1.8f, 2.5f), sideRaised, sideText, false)) chosen = choices[i];
					y += 2.95f;
				}
			}
			else if (waitingForNext)
			{
				bool enter = (InputHelper.IsKeyDownThisFrame(KeyCode.Return) || InputHelper.IsKeyDownThisFrame(KeyCode.KeypadEnter)) && !CommandBar.CapturesKeys && (!typing || input.Length == 0);
				if (SoftButton("Continue", new Vector2(box.Left + 0.9f, y), new Vector2(width - 1.8f, 2.5f), sideRaised, sideText, true) || enter) waitingForNext = false;
				y += 2.95f;
			}

			// Messages: yours in a bubble on the right, Chip's as plain text
			float areaTop = box.Top - header, areaBottom = y;
			List<(string who, List<string> lines, float height)> blocks = new();
			float contentHeight = 0;
			string previous = null;
			foreach ((string who, string text) in history)
			{
				bool you = who == "you";
				List<string> wrapped = Wrap(text, you ? Mathf.Max(8, (int)((textWidth * 0.88f - 2.4f) / charWidth)) : maxChars);
				float h = wrapped.Count * lineHeight + (you ? 1.3f : 0);
				if (previous != null) contentHeight += previous == who ? 0.9f : 1.9f;
				blocks.Add((who, wrapped, h));
				contentHeight += h;
				previous = who;
			}

			bool waitingReply = awaitingReplySince >= 0;
			List<string> statusLines = waitingReply ? Wrap(StatusText(), maxChars - 3) : null;
			if (waitingReply) contentHeight += statusLines.Count * lineHeight + 1.9f;
			contentHeight += 1.4f;

			float areaHeight = areaTop - areaBottom;
			float maxScroll = Mathf.Max(0, contentHeight - areaHeight);
			if (mouse.x > box.Left && mouse.y > areaBottom && mouse.y < areaTop) historyScroll += InputHelper.MouseScrollDelta.y * 2.5f;
			// Scroll is measured up from the newest message
			historyScroll = Mathf.Clamp(historyScroll, 0, maxScroll);

			if (blocks.Count == 0 && !waitingReply)
			{
				float mid = (areaTop + areaBottom) / 2;
				UI.DrawText("What are we building?", DrawSettings.ActiveUITheme.FontBold, 1.3f, new Vector2(box.Centre.x, mid), Anchor.TextCentre, sideText);
			}

			using (UI.CreateMaskScopeMinMax(new Vector2(box.Left + 0.2f, areaBottom), new Vector2(box.Right, areaTop)))
			{
				float top = areaTop - 0.7f + (maxScroll - historyScroll);
				previous = null;
				foreach ((string who, List<string> wrapped, float h) in blocks)
				{
					if (previous != null) top -= previous == who ? 0.9f : 1.9f;
					previous = who;
					if (top - h < areaTop + 1 && top > areaBottom - 1)
					{
						bool you = who == "you";
						float x = box.Left + margin, textTop = top;
						if (you)
						{
							float bubbleWidth = wrapped.Max(l => l.Length) * charWidth + 2.4f;
							Vector2 max = new(box.Right - margin + 0.4f, top);
							RoundRect(new Vector2(max.x - bubbleWidth, top - h), max, 1.3f, sideYou);
							x = max.x - bubbleWidth + 1.2f;
							textTop -= 0.65f;
						}

						for (int i = 0; i < wrapped.Count; i++)
						{
							float lineY = textTop - (i + 0.5f) * lineHeight;
							if (wrapped[i].Length > 0 && lineY < areaTop + 1 && lineY > areaBottom - 1) UI.DrawText(wrapped[i], font, fontSize, new Vector2(x, lineY), Anchor.TextCentreLeft, sideText);
						}
					}

					top -= h;
				}

				if (waitingReply)
				{
					top -= 1.9f;
					float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 4);
					UI.DrawCircle(new Vector2(box.Left + margin + 0.55f, top - lineHeight / 2), 0.38f + 0.2f * pulse, sideAccent);
					for (int i = 0; i < statusLines.Count; i++) UI.DrawText(statusLines[i], font, fontSize, new Vector2(box.Left + margin + 1.9f, top - (i + 0.5f) * lineHeight), Anchor.TextCentreLeft, sideDim);
				}
			}

			if (maxScroll > 0)
			{
				float thumb = Mathf.Max(2, areaHeight * areaHeight / contentHeight);
				float top = areaTop - (areaHeight - thumb) * (1 - historyScroll / maxScroll);
				RoundRect(new Vector2(box.Right - 0.5f, top - thumb), new Vector2(box.Right - 0.15f, top), 0.17f, sideBorder);
			}

			HandleTyping();
		}

		// ---- Whiteboard: step-by-step diagrams drawn over the workspace ----
		static JObject board;
		static int boardFrame;

		static void DrawBoard()
		{
			if (board?["frames"] is not JArray frames || frames.Count == 0) return;
			boardFrame = Mathf.Clamp(boardFrame, 0, frames.Count - 1);
			JToken frame = frames[boardFrame];
			FontType font = DrawSettings.ActiveUITheme.FontRegular, bold = DrawSettings.ActiveUITheme.FontBold;
			const float fontSize = 1.2f, pad = 2;
			float charWidth = UI.CalculateTextSize("MMMMMMMMMM", fontSize, font).x / 10;

			float areaWidth = UI.Width - SidebarWidth;
			float width = Mathf.Min(areaWidth - 4, 64);
			float inner = width - pad * 2;
			int maxChars = Mathf.Max(10, (int)(inner / charWidth));
			List<JToken> rows = (frame["rows"] as JArray)?.Take(8).ToList() ?? new List<JToken>();
			List<string> caption = frame["caption"] != null ? Wrap((string)frame["caption"], maxChars) : new List<string>();

			float RowHeight(JToken row) => row["text"] != null ? Wrap((string)row["text"], maxChars).Count * 1.9f + 0.6f : 4.6f;
			const float header = 4, footer = 4.2f;
			// Sized for the tallest frame, so Back and Next stay put while clicking through
			float height = header + footer + frames.Max(f => ((f["rows"] as JArray)?.Take(8).Sum(RowHeight) ?? 0) + (f["caption"] != null ? Wrap((string)f["caption"], maxChars).Count * 1.9f + 1.2f : 0));
			Vector2 centre = new(areaWidth / 2, (UI.Height + BottomBarUI.barHeight) / 2);
			Vector2 min = centre - new Vector2(width, height) / 2, max = centre + new Vector2(width, height) / 2;

			RoundRect(min - Vector2.one * 0.15f, max + Vector2.one * 0.15f, 1.6f, sideBorder);
			RoundRect(min, max, 1.5f, sideBg);
			UI.DrawText((string)board["title"] ?? "", bold, 1.35f, new Vector2(min.x + pad, max.y - header / 2), Anchor.TextCentreLeft, sideText);
			if (SoftButton("X", new Vector2(max.x - 3.6f, max.y - header / 2 - 1.3f), new Vector2(2.6f, 2.6f), sideBg, sideDim, true))
			{
				board = null;
				return;
			}

			float top = max.y - header;
			foreach (JToken row in rows)
			{
				float h = RowHeight(row), mid = top - h / 2;
				bool hot = (bool?)row["hot"] ?? false;
				if (hot) RoundRect(new Vector2(min.x + 0.9f, top - h + 0.2f), new Vector2(max.x - 0.9f, top - 0.2f), 1, Color.Lerp(sideBg, sideAccent, 0.2f));

				if (row["text"] != null)
				{
					List<string> lines = Wrap((string)row["text"], maxChars);
					for (int i = 0; i < lines.Count; i++) UI.DrawText(lines[i], font, fontSize, new Vector2(min.x + pad, top - 0.3f - (i + 0.5f) * 1.9f), Anchor.TextCentreLeft, sideText);
				}
				else if (row["flow"] is JArray flow && flow.Count > 0)
				{
					// Boxes joined by arrows, shrunk to fit if there are a lot
					string[] steps = flow.Select(t => (string)t ?? "").ToArray();
					const float arrow = 3.2f, boxPad = 1;
					float natural = steps.Sum(t => t.Length * charWidth + boxPad * 2) + arrow * (steps.Length - 1);
					float scale = Mathf.Min(1, inner / natural);
					float x = min.x + pad + (inner - natural * scale) / 2;
					for (int i = 0; i < steps.Length; i++)
					{
						float w = (steps[i].Length * charWidth + boxPad * 2) * scale;
						bool lastBox = i == steps.Length - 1;
						RoundRect(new Vector2(x, mid - 1.6f), new Vector2(x + w, mid + 1.6f), 0.9f, lastBox ? sideAccent : sideRaised);
						UI.DrawText(steps[i], font, fontSize * scale, new Vector2(x + w / 2, mid), Anchor.TextCentre, sideText);
						x += w;
						if (!lastBox)
						{
							Vector2 a = new(x + 0.6f * scale, mid), b = new(x + (arrow - 0.6f) * scale, mid);
							UI.DrawLine(a, b, 0.14f, sideDim);
							UI.DrawLine(b, b + new Vector2(-0.7f, 0.55f) * scale, 0.14f, sideDim);
							UI.DrawLine(b, b + new Vector2(-0.7f, -0.55f) * scale, 0.14f, sideDim);
							x += arrow * scale;
						}
					}
				}
				else
				{
					// A row of bits drawn as lights, like the pins in the game
					string bits = (string)row["bits"] ?? "";
					string label = (string)row["label"] ?? "", value = (string)row["value"] ?? "";
					float labelWidth = 13;
					UI.DrawText(label.Length > 11 ? label.Substring(0, 11) : label, bold, fontSize, new Vector2(min.x + pad, mid), Anchor.TextCentreLeft, hot ? sideText : sideDim);
					float room = inner - labelWidth - (value.Length + 1) * charWidth;
					float step = Mathf.Min(3.3f, room / Mathf.Max(1, bits.Length));
					float r = Mathf.Min(1.35f, step * 0.42f);
					float x = min.x + pad + labelWidth;
					foreach (char bit in bits)
					{
						if (bit == ' ')
						{
							x += step * 0.5f;
							continue;
						}

						Vector2 c = new(x + r, mid);
						bool on = bit == '1';
						UI.DrawCircle(c, r + 0.15f, new Color(0.05f, 0.05f, 0.05f));
						UI.DrawCircle(c, r, on ? new Color(0.95f, 0.31f, 0.31f) : new Color(0.21f, 0.1f, 0.1f));
						UI.DrawText(bit.ToString(), bold, fontSize * r / 1.35f, c, Anchor.TextCentre, on ? Color.white : sideDim);
						x += step;
					}

					if (value.Length > 0) UI.DrawText(value, bold, fontSize * 1.2f, new Vector2(x + 0.8f, mid), Anchor.TextCentreLeft, hot ? sideText : sideDim);
				}

				top -= h;
			}

			for (int i = 0; i < caption.Count; i++) UI.DrawText(caption[i], font, fontSize, new Vector2(min.x + pad, top - 0.8f - (i + 0.5f) * 1.9f), Anchor.TextCentreLeft, sideDim);

			// Step through the frames
			float by = min.y + 0.9f;
			if (frames.Count > 1)
			{
				bool keys = !typing && !CommandBar.CapturesKeys;
				if (SoftButton("Back", new Vector2(min.x + 1, by), new Vector2(9, 2.5f), sideRaised, boardFrame > 0 ? sideText : sideDim, true) || (keys && InputHelper.IsKeyDownThisFrame(KeyCode.LeftArrow))) boardFrame = Math.Max(0, boardFrame - 1);
				bool atEnd = boardFrame == frames.Count - 1;
				if (SoftButton(atEnd ? "Start over" : "Next", new Vector2(max.x - 14, by), new Vector2(13, 2.5f), atEnd ? sideRaised : sideAccent, sideText, true)) boardFrame = atEnd ? 0 : boardFrame + 1;
				else if (keys && !atEnd && InputHelper.IsKeyDownThisFrame(KeyCode.RightArrow)) boardFrame++;
				UI.DrawText((boardFrame + 1) + " / " + frames.Count, font, fontSize, new Vector2(centre.x, by + 1.25f), Anchor.TextCentre, sideDim);
			}
			else if (SoftButton("Got it", new Vector2(max.x - 14, by), new Vector2(13, 2.5f), sideAccent, sideText, true)) board = null;
		}

		// What Chip is doing right now, worked out from where the question has got to in the bridge folder
		static bool questionWaiting, answerWritten;
		static float pickedUpAt = -1;

		static void UpdateProgress()
		{
			bool waiting = Directory.Exists(Path.Combine(Root, "inbox")) && Directory.EnumerateFiles(Path.Combine(Root, "inbox"), "*.json").Any();
			if (waiting) pickedUpAt = -1;
			else if (questionWaiting) pickedUpAt = Time.unscaledTime;
			questionWaiting = waiting;
			answerWritten = File.Exists(Path.Combine(Root, "draft.json"));
		}

		static string StatusText()
		{
			switch (brainStatus)
			{
				case "login": return "Claude Code needs you to sign in. Finish that, then ask me again.";
				case "missing": return "I can't find Claude Code on this laptop. Is the Claude app installed?";
				case "stuck" or "error": return "I'm having trouble waking up. Quit and reopen the game, then ask again.";
			}

			string label;
			if (answerWritten) label = "Writing my answer";
			else if (questionWaiting) label = listenerAlive ? "Reading your message" : brainStatus == "ready" ? "Getting my notes" : "Waking up";
			else if (pickedUpAt >= 0 && Time.unscaledTime - pickedUpAt < 2.5f) label = "Reading your schematic";
			else label = Time.unscaledTime - awaitingReplySince > 45 ? "Still thinking, this one's big" : "Thinking";
			return label + new string('.', 1 + (int)(Time.unscaledTime * 2.5f) % 3);
		}

		// ---- Watching the player build ----
		static bool talking, changeInFlight;
		static float changeSentAt, settledAt = -1;
		static List<string> seenCircuit, lastLook;
		static DevChipInstance seenChip;

		static List<string> CircuitLines()
		{
			DevChipInstance chip = Project.ActiveProject.ViewedChip;
			List<string> lines = new();
			foreach (IMoveable element in chip.Elements)
			{
				if (element is DevPinInstance dev) lines.Add($"{(dev.IsInputPin ? "input" : "output")} {dev.ID} {dev.Pin.Name}");
				else if (element is SubChipInstance sub) lines.Add($"chip {sub.ID} {sub.Description.Name}");
			}

			foreach (WireInstance w in chip.Wires)
			{
				if (w.IsFullyConnected) lines.Add("wire " + Describe(w.SourcePin) + " -> " + Describe(w.TargetPin));
			}

			return lines;
		}

		static void ForgetCircuit() => seenCircuit = lastLook = null;

		static void WatchCircuit()
		{
			if (changeInFlight && Time.unscaledTime - changeSentAt > 90) changeInFlight = false;
			if (!talking || Time.frameCount % 15 != 0) return;

			List<string> now = CircuitLines();
			DevChipInstance chip = Project.ActiveProject.ViewedChip;
			if (seenCircuit == null || !ReferenceEquals(chip, seenChip))
			{
				seenChip = chip;
				seenCircuit = lastLook = now;
				settledAt = -1;
				return;
			}

			if (!now.SequenceEqual(lastLook))
			{
				lastLook = now;
				settledAt = Time.unscaledTime + 1.5f;
			}

			if (settledAt < 0 || Time.unscaledTime < settledAt || changeInFlight || awaitingReplySince >= 0 || !listenerAlive) return;
			settledAt = -1;
			string[] added = now.Except(seenCircuit).ToArray(), removed = seenCircuit.Except(now).ToArray();
			seenCircuit = now;
			if (added.Length + removed.Length == 0) return;

			Send(new JObject
			{
				["event"] = "changed",
				["added"] = new JArray(added),
				["removed"] = new JArray(removed),
				["how"] = "The player edited the circuit while you watch. React only if it matters (they finished your step, made a mistake, or it answers what you were discussing), briefly. Otherwise reply {\"actions\":[{\"do\":\"wait\",\"seconds\":0}]}."
			});
			awaitingReplySince = -1;
			changeInFlight = true;
			changeSentAt = Time.unscaledTime;
		}

		static void Poll()
		{
			if (Time.unscaledTime < nextPoll) return;
			nextPoll = Time.unscaledTime + 0.3f;
			try
			{
				string alive = Path.Combine(Root, "alive");
				listenerAlive = File.Exists(alive) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(alive)).TotalSeconds < 4;
				string statusFile = Path.Combine(Root, "status.txt");
				UpdateProgress();
				brainStatus = File.Exists(statusFile) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(statusFile)).TotalSeconds < 20 ? File.ReadAllText(statusFile).Trim() : "";

				string outbox = Path.Combine(Root, "outbox");
				if (!Directory.Exists(outbox)) return;
				foreach (string file in Directory.GetFiles(outbox, "*.json").OrderBy(f => f))
				{
					string json = File.ReadAllText(file);
					File.Delete(file);
					bool toChange = changeInFlight;
					changeInFlight = false;
					if (!toChange) awaitingReplySince = -1;
					try
					{
						if (JObject.Parse(json)["actions"] is JArray actions)
						{
							if (toChange)
							{
								// A question is queued behind this, or he has nothing to add: stay quiet
								if (awaitingReplySince >= 0 || actions.All(x => (string)x["do"] == "wait")) continue;
								StopPerformance();
							}

							foreach (JObject action in actions.OfType<JObject>()) actionQueue.Enqueue(action);
						}
					}
					catch (JsonException e)
					{
						Send(new JObject { ["event"] = "results", ["notes"] = new JArray("your reply could not be read: " + e.Message) });
					}
				}
			}
			catch (IOException)
			{
				// File is mid-write; try again on the next poll
			}
		}

		static string Bits(PinInstance pin)
		{
			int count = (int)pin.bitCount;
			char[] chars = new char[count];
			for (int b = 0; b < count; b++)
			{
				int v = PinState.GetBitTristatedValue(pin.State, b);
				chars[count - 1 - b] = v >= 2 ? '-' : (char)('0' + v);
			}

			return new string(chars);
		}

		static JObject Snapshot()
		{
			Project project = Project.ActiveProject;
			DevChipInstance chip = project.ViewedChip;
			JArray elements = new();
			foreach (IMoveable element in chip.Elements)
			{
				JObject o = new() { ["id"] = element.ID, ["at"] = new JArray(Math.Round(element.Position.x, 2), Math.Round(element.Position.y, 2)) };
				if (element is DevPinInstance dev)
				{
					o["kind"] = dev.IsInputPin ? "input" : "output";
					o["name"] = dev.Pin.Name;
					o["value"] = Bits(dev.Pin);
				}
				else if (element is SubChipInstance sub)
				{
					o["kind"] = "chip";
					o["name"] = sub.Description.Name;
					if (!string.IsNullOrEmpty(sub.Label)) o["label"] = sub.Label;
					o["in"] = new JArray(sub.InputPins.Select(p => new JObject { ["name"] = p.Name, ["value"] = Bits(p) }));
					o["out"] = new JArray(sub.OutputPins.Select(p => new JObject { ["name"] = p.Name, ["value"] = Bits(p) }));
				}

				elements.Add(o);
			}

			JArray wires = new();
			foreach (WireInstance w in chip.Wires)
			{
				if (w.IsFullyConnected) wires.Add(Describe(w.SourcePin) + " -> " + Describe(w.TargetPin));
			}

			return new JObject
			{
				["chip"] = string.IsNullOrEmpty(chip.ChipName) ? "(unsaved chip)" : chip.ChipName,
				["paused"] = project.simPaused,
				["camera"] = new JObject { ["x"] = CameraController.activeView.Pos.x, ["y"] = CameraController.activeView.Pos.y, ["zoom"] = CameraController.activeView.OrthoSize },
				["selected"] = new JArray(project.controller.SelectedElements.Select(e => e.ID)),
				["elements"] = elements,
				["wires"] = wires,
				["library"] = new JArray(project.chipLibrary.allChips.Select(c => c.Name)),
				["hotbar"] = new JArray(project.description.StarredList.Select(s => s.IsCollection ? s.Name + "/" : s.Name)),
				["collections"] = new JObject(project.description.ChipCollections.Select(c => new JProperty(c.Name, new JArray(c.Chips.ToArray()))))
			};
		}

		static string Describe(PinInstance pin)
		{
			if (pin.parent is not SubChipInstance sub) return pin.Address.PinOwnerID.ToString();
			PinInstance[] pool = pin.IsSourcePin ? sub.OutputPins : sub.InputPins;
			// Pins that share a name are told apart by position, in the same form targets accept
			string name = pool.Count(p => p.Name == pin.Name) > 1 ? (pin.IsSourcePin ? "#" : "in#") + Array.IndexOf(pool, pin) : pin.Name;
			return pin.Address.PinOwnerID + ":" + name;
		}

		// ---- Targets ----
		static Target ParseTarget(JToken token)
		{
			if (token is not JObject o) return null;
			Target t = new();
			if (o["xy"] is JArray xy) t.xy = new Vector2((float)xy[0], (float)xy[1]);
			else if (o["el"] != null)
			{
				t.el = (int)o["el"];
				t.pin = (string)o["pin"];
			}
			else return null;

			return t;
		}

		static IMoveable FindElement(int id) => Project.ActiveProject.ViewedChip.Elements.FirstOrDefault(e => e.ID == id);

		static PinInstance FindPin(Target t, bool wantSource)
		{
			IMoveable element = FindElement(t.el);
			if (element is DevPinInstance dev) return dev.Pin;
			if (element is not SubChipInstance sub) return null;

			PinInstance[] pool = wantSource ? sub.OutputPins : sub.InputPins;
			string name = t.pin;
			if (string.IsNullOrEmpty(name)) return pool.Length > 0 ? pool[0] : null;
			if (name.StartsWith("in#"))
			{
				pool = sub.InputPins;
				name = name.Substring(2);
			}

			if (name.StartsWith("#") && int.TryParse(name.Substring(1), out int index)) return index >= 0 && index < pool.Length ? pool[index] : null;
			return pool.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) ?? sub.AllPins.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
		}

		static bool TryWorldBounds(Target t, out Vector2 centre, out Vector2 size)
		{
			centre = t.xy;
			size = Vector2.one * 0.4f;
			if (t.el < 0) return true;

			IMoveable element = FindElement(t.el);
			if (element == null) return false;
			if (t.pin != null)
			{
				PinInstance pin = FindPin(t, true);
				if (pin != null)
				{
					centre = pin.GetWorldPos();
					size = Vector2.one * 0.3f;
					return true;
				}
			}

			centre = element.BoundingBox.Centre;
			size = element.BoundingBox.Size;
			return true;
		}

		static Vector2 WorldToUI(Vector2 world) => UI.ScreenToUISpace(InputHelper.WorldCam.WorldToScreenPoint(world));

		// ---- Actions ----
		// Names Chip gives to parts he places ("as":"reg1"), so he can wire them up in the same reply
		static readonly Dictionary<string, int> aliases = new(StringComparer.OrdinalIgnoreCase);

		static JToken ResolveId(JToken token)
		{
			if (token == null || token.Type != JTokenType.String) return token;
			string name = (string)token;
			if (aliases.TryGetValue(name, out int id) || int.TryParse(name, out id)) return id;
			return -1;
		}

		static void ResolveAliases(JObject a)
		{
			foreach (JProperty prop in a.DescendantsAndSelf().OfType<JProperty>().ToList())
			{
				if (prop.Name == "el") prop.Value = ResolveId(prop.Value);
				else if (prop.Name == "els" && prop.Value is JArray list) prop.Value = new JArray(list.Select(ResolveId));
			}
		}

		static IEnumerator Perform(JObject a)
		{
			ResolveAliases(a);
			Project project = Project.ActiveProject;
			DevChipInstance chip = project.ViewedChip;
			string kind = (string)a["do"];
			Target at = ParseTarget(a["at"]);
			Color col = new(1, 0.83f, 0.3f);
			if ((string)a["color"] is { } hex && ColorUtility.TryParseHtmlString(hex, out Color parsed)) col = parsed;

			switch (kind)
			{
				case "say":
					bubble = (string)a["text"] ?? "";
					Remember("chip", bubble);
					// Only stop for CONTINUE if something later would change what he's showing right now
					bool moreToShow = actionQueue.Any(x => (string)x["do"] is "highlight" or "board" or "clear" or "camera" or "step" or "set" or "trace" or "draw" or "point" or "walk");
					// In do mode he never stops for CONTINUE, he just gets on with it
					if (!moreToShow || !LearnMode)
					{
						yield return null;
					}
					else if (a["seconds"] != null)
					{
						float until = Time.unscaledTime + (float)a["seconds"];
						while (Time.unscaledTime < until) yield return null;
					}
					else
					{
						waitingForNext = true;
						while (waitingForNext) yield return null;
					}

					bubble = null;
					break;

				case "ask":
					chosen = null;
					choices = (a["choices"] as JArray)?.Select(c => (string)c).Take(4).ToArray();
					if (choices == null || choices.Length == 0)
					{
						choices = null;
						break;
					}

					while (chosen == null) yield return null;
					choices = null;
					actionQueue.Clear();
					Send(new JObject { ["event"] = "answer", ["choice"] = chosen });
					Remember("you", chosen);
					break;

				case "walk":
				{
					Target to = ParseTarget(a["to"]);
					if (to == null || !TryWorldBounds(to, out Vector2 c, out Vector2 s)) break;
					Vector2 ui = WorldToUI(c + new Vector2(s.x / 2, -s.y / 2)) + new Vector2(5, -1);
					walkTarget = new Vector2(Mathf.Clamp(ui.x, 5, UI.Width - SidebarWidth - 5), Mathf.Clamp(ui.y, BottomBarUI.barHeight + 4, UI.Height - 6));
					float timeout = Time.unscaledTime + 4;
					while ((pos - walkTarget).magnitude > 0.3f && Time.unscaledTime < timeout) yield return null;
					break;
				}

				case "point":
					pointTarget = at;
					break;

				case "highlight":
					if (at != null) markers.Add(new Marker { target = at, style = (string)a["style"] ?? "box", label = (string)a["label"], col = col, born = Time.unscaledTime });
					break;

				case "draw":
					if (a["shapes"] is JArray shapes) markers.Add(new Marker { shapes = shapes, col = col, born = Time.unscaledTime });
					break;

				case "trace":
				{
					Target from = ParseTarget(a["from"]) ?? at;
					if (from == null) break;
					HashSet<WireInstance> found = new();
					HashSet<int> visited = new();
					Queue<int> frontier = new();
					frontier.Enqueue(from.el);
					while (frontier.Count > 0)
					{
						int id = frontier.Dequeue();
						if (!visited.Add(id)) continue;
						foreach (WireInstance w in chip.Wires)
						{
							if (!w.IsFullyConnected || w.SourcePin.Address.PinOwnerID != id) continue;
							found.Add(w);
							frontier.Enqueue(w.TargetPin.Address.PinOwnerID);
						}
					}

					markers.Add(new Marker { wires = found, col = col, born = Time.unscaledTime });
					break;
				}

				case "clear":
					markers.Clear();
					pointTarget = null;
					board = null;
					break;

				case "board":
					if (a["frames"] is JArray frames && frames.Count > 0)
					{
						board = a;
						boardFrame = 0;
						Remember("chip", "[drew: " + ((string)a["title"] ?? "a diagram") + "]");
					}
					else notes.Add("board failed: it needs a non-empty frames array");

					break;

				case "camera":
				{
					CameraController.ViewState view = CameraController.activeView;
					Vector2 startPos = view.Pos, endPos = startPos;
					if (at != null && TryWorldBounds(at, out Vector2 c, out _)) endPos = c;
					float startZoom = view.OrthoSize, endZoom = a["zoom"] != null ? Mathf.Clamp((float)a["zoom"], 0.5f, 40) : startZoom;
					for (float t = 0; t < 1; t += Time.unscaledDeltaTime / 0.8f)
					{
						float e = t * t * (3 - 2 * t);
						view.Pos = Vector2.Lerp(startPos, endPos, e);
						view.OrthoSize = Mathf.Lerp(startZoom, endZoom, e);
						yield return null;
					}

					view.Pos = endPos;
					view.OrthoSize = endZoom;
					break;
				}

				case "pause":
				case "resume":
					project.description.Prefs_SimPaused = kind == "pause";
					break;

				case "step":
				{
					project.description.Prefs_SimPaused = true;
					int n = Mathf.Clamp((int?)a["n"] ?? 1, 1, 500);
					float every = (float?)a["every"] ?? 0.8f;
					for (int i = 0; i < n; i++)
					{
						project.advanceSingleSimStep = true;
						float until = Time.unscaledTime + Mathf.Max(0.05f, every);
						while (Time.unscaledTime < until) yield return null;
					}

					break;
				}

				case "set":
				{
					if (a["el"] != null && FindElement((int)a["el"]) is DevPinInstance dev && dev.IsInputPin)
					{
						uint mask = (1u << (int)dev.BitCount) - 1;
						dev.Pin.PlayerInputState = (uint)((int?)a["value"] ?? 0) & mask;
					}
					else notes.Add("set failed: that id is not a top-level input pin");

					break;
				}

				case "wait":
				{
					float until = Time.unscaledTime + Mathf.Clamp((float?)a["seconds"] ?? 1, 0, 30);
					while (Time.unscaledTime < until) yield return null;
					break;
				}

				case "pose":
					SetPose((string)a["name"] ?? "idle", (float?)a["seconds"] ?? 0);
					if (a["arms"] is JArray arms && arms.Count == 2) customArms = new[] { (float)arms[0], (float)arms[1] };
					customEyes = (string)a["eyes"];
					customMouth = (string)a["mouth"];
					customHop = (bool?)a["hop"] ?? false;
					break;

				case "confetti":
					SetPose("dance", 2.5f);
					for (int i = 0; i < 90; i++)
					{
						particles.Add(new Particle
						{
							pos = pos + Vector2.up * 4,
							vel = new Vector2(UnityEngine.Random.Range(-22f, 12f), UnityEngine.Random.Range(8f, 34f)),
							col = Color.HSVToRGB(UnityEngine.Random.value, 0.7f, 1),
							life = UnityEngine.Random.Range(1.2f, 2.6f)
						});
					}

					break;

				case "observe":
					actionQueue.Clear();
					Send(new JObject { ["event"] = "results", ["notes"] = new JArray(notes.ToArray()) });
					notes.Clear();
					break;

				case "place":
				{
					string name = (string)a["chip"] ?? "";
					if (!project.CanEditViewedChip || !project.chipLibrary.TryGetChipDescription(name, out ChipDescription desc) || !chip.CanAddSubchip(desc.Name))
					{
						notes.Add($"place failed: '{name}' can't be placed here");
						break;
					}

					int id = IDGenerator.GenerateNewElementID(chip);
					SubChipDescription subDesc = SaveSystem.DescriptionCreator.CreateBuiltinSubChipDescriptionForPlacement(desc.ChipType, desc.Name, id, ReadXY(a["at"]));
					SubChipInstance sub = new(desc, subDesc);
					chip.AddNewSubChip(sub, false);
					chip.UndoController.RecordAddElements(new List<IMoveable> { sub }, false);
					if ((string)a["as"] is { Length: > 0 } alias) aliases[alias] = id;
					notes.Add($"placed {desc.Name} as id {id}");
					break;
				}

				case "add_pin":
				{
					if (!project.CanEditViewedChip)
					{
						notes.Add("add_pin failed: this chip is view-only");
						break;
					}

					int bits = (int?)a["bits"] ?? 1;
					if (bits != 4 && bits != 8) bits = 1;
					bool isInput = (bool?)a["input"] ?? true;
					int id = IDGenerator.GenerateNewElementID(chip);
					PinDescription pd = new((string)a["name"] ?? (isInput ? "IN" : "OUT"), id, ReadXY(a["at"]), (PinBitCount)bits, PinColour.Red, PinValueDisplayMode.Off);
					DevPinInstance dev = new(pd, isInput);
					chip.AddNewDevPin(dev, false);
					chip.UndoController.RecordAddElements(new List<IMoveable> { dev }, false);
					if ((string)a["as"] is { Length: > 0 } alias) aliases[alias] = id;
					notes.Add($"added {(isInput ? "input" : "output")} pin as id {id}");
					break;
				}

				case "wire":
				{
					Target from = ParseTarget(a["from"]), to = ParseTarget(a["to"]);
					PinInstance src = from == null ? null : FindPin(from, true);
					PinInstance dst = to == null ? null : FindPin(to, false);
					if (!project.CanEditViewedChip || src == null || dst == null || !src.IsSourcePin || dst.IsSourcePin || src.bitCount != dst.bitCount)
					{
						notes.Add("wire failed: 'from' must be an output (or input dev pin), 'to' an input (or output dev pin), with the same bit count. Got " + a.ToString(Formatting.None));
						break;
					}

					Vector2 p0 = src.GetWorldPos(), p1 = dst.GetWorldPos();
					float midX = (p0.x + p1.x) / 2;
					Vector2[] points = Mathf.Abs(p0.y - p1.y) < 0.001f ? new[] { p0, p1 } : new[] { p0, new Vector2(midX, p0.y), new Vector2(midX, p1.y), p1 };
					int order = chip.Wires.Count > 0 ? chip.Wires[^1].spawnOrder + 1 : 0;
					WireInstance wire = new(new WireInstance.ConnectionInfo { pin = src }, new WireInstance.ConnectionInfo { pin = dst }, points, order);
					chip.AddWire(wire, false);
					chip.UndoController.RecordAddWire(wire);
					break;
				}

				case "move":
				{
					IMoveable element = a["el"] != null ? FindElement((int)a["el"]) : null;
					if (!project.CanEditViewedChip || element == null)
					{
						notes.Add("move failed: no such element");
						break;
					}

					element.MoveStartPosition = element.Position;
					element.Position = ReadXY(a["to"]);
					chip.UndoController.RecordMoveElements(new List<IMoveable> { element });
					break;
				}

				case "delete":
				{
					IMoveable element = a["el"] != null ? FindElement((int)a["el"]) : null;
					if (element == null)
					{
						notes.Add("delete failed: no such element");
						break;
					}

					project.controller.CancelEverything();
					project.controller.Select(element, false);
					if (!project.controller.RunSelectionCommand("delete")) notes.Add("delete failed: chip is view-only");
					break;
				}

				case "unwire":
				{
					Target from = ParseTarget(a["from"]), to = ParseTarget(a["to"]);
					PinInstance src = from == null ? null : FindPin(from, true);
					PinInstance dst = to == null ? null : FindPin(to, false);
					if ((from != null && src == null) || (to != null && dst == null) || (src == null && dst == null))
					{
						notes.Add("unwire failed: couldn't find that pin. Got " + a.ToString(Formatting.None));
						break;
					}

					List<WireInstance> matches = chip.Wires.Where(w => w.IsFullyConnected && (src == null || w.SourcePin == src) && (dst == null || w.TargetPin == dst)).ToList();
					if (matches.Count == 0) notes.Add("unwire failed: no wire matches " + a.ToString(Formatting.None));
					else if (!project.controller.DeleteWires(matches)) notes.Add("unwire failed: chip is view-only");
					break;
				}

				case "organize":
				{
					string result = LibraryTools.Organize(project, a["collections"] as JObject);
					if (result != null) notes.Add("organize failed: " + result);
					else Remember("chip", "[organized the library]");
					break;
				}

				case "hotbar":
				{
					string result = LibraryTools.SetHotbar(project, a["items"] as JArray);
					if (result != null) notes.Add("hotbar failed: " + result);
					else Remember("chip", "[changed the hotbar]");
					break;
				}

				case "select":
				{
					project.controller.CancelEverything();
					List<IMoveable> chosen = (a["els"] as JArray)?.Select(t => FindElement((int)t)).Where(e => e != null).ToList() ?? new List<IMoveable>();
					for (int i = 0; i < chosen.Count; i++) project.controller.Select(chosen[i], i > 0);
					if (chosen.Count == 0 && a["els"] is JArray { Count: > 0 }) notes.Add("select failed: none of those ids exist");
					break;
				}

				case "cmd":
				{
					string result = CommandBar.RunFromAssistant(project, (string)a["line"] ?? "");
					if (result != null) notes.Add("cmd failed: " + result);
					break;
				}

				default:
					notes.Add("unknown action: " + kind);
					break;
			}
		}

		static Vector2 ReadXY(JToken token) => token is JArray xy && xy.Count == 2 ? new Vector2((float)xy[0], (float)xy[1]) : CameraController.activeView.Pos;

		static void RunScript()
		{
			if (running == null)
			{
				if (actionQueue.Count == 0)
				{
					// Performance over: if anything went wrong along the way, let the agent know
					if (notes.Any(n => n.Contains("failed")) && awaitingReplySince < 0 && bubble == null)
					{
						Send(new JObject { ["event"] = "results", ["notes"] = new JArray(notes.ToArray()) });
					}

					notes.Clear();
					return;
				}

				running = Perform(actionQueue.Dequeue());
			}

			IEnumerator current = running;
			try
			{
				if (!current.MoveNext() && ReferenceEquals(running, current)) running = null;
			}
			catch (Exception e)
			{
				notes.Add("action failed: " + e.Message);
				running = null;
			}
		}

		// ---- Frame ----
		static Project prewokenFor;

		public static void Draw(Project project)
		{
			// Start waking Chip as soon as a project opens, so he's ready by the time he's asked something
			if (!ReferenceEquals(project, prewokenFor))
			{
				prewokenFor = project;
				StopPerformance();
				board = null;
				talking = false;
				ForgetCircuit();
				LoadHistory(project);
				nextWakeAttempt = 0;
				brainStatus = "";
				EnsureBrain();
			}

			if (!IsOpen) return;
			if (UIDrawer.ActiveMenu is not (UIDrawer.MenuType.None or UIDrawer.MenuType.BottomBarMenuPopup)) return;

			Poll();

			if (InputHelper.IsKeyDownThisFrame(KeyCode.Escape) && !CommandBar.CapturesKeys)
			{
				if (board != null && !typing)
				{
					board = null;
					typingEndedFrame = Time.frameCount;
				}
				else if (Performing || awaitingReplySince >= 0) StopPerformance();
				else if (typing) EndTyping();
				else
				{
					Close();
					typingEndedFrame = Time.frameCount;
					return;
				}
			}

			WatchCircuit();
			List<string> before = talking && running != null ? CircuitLines() : null;
			RunScript();
			// Chip's own edits aren't news to him
			if (before != null && !before.SequenceEqual(CircuitLines())) ForgetCircuit();
			DrawMarkers();
			UpdateBody();
			DrawBody();
			DrawBoard();
			DrawSidebar();
			DrawParticles();
		}

		static void UpdateBody()
		{
			if (running == null && actionQueue.Count == 0 && markers.Count == 0 && pointTarget == null && bubble == null) walkTarget = HomePos;
			Vector2 delta = walkTarget - pos;
			float step = 28 * Time.unscaledDeltaTime;
			if (delta.magnitude > 0.05f)
			{
				pos += Vector2.ClampMagnitude(delta, step);
				walkPhase += Time.unscaledDeltaTime * 14;
			}

			if (Time.unscaledTime > poseUntil) SetPose("idle", 0);
		}

		static Vector2 Dir(float degrees) => new(Mathf.Cos(degrees * Mathf.Deg2Rad), Mathf.Sin(degrees * Mathf.Deg2Rad));

		static void DrawBody()
		{
			float time = Time.unscaledTime;
			bool walking = (walkTarget - pos).magnitude > 0.3f;
			bool thinking = awaitingReplySince >= 0 && !Performing;
			string name = thinking ? "think" : poseName;
			if (!listenerAlive && !thinking && !Performing && name == "idle") name = "sleep";

			float left = -65, right = -115, hop = Mathf.Sin(time * 2.2f) * 0.18f;
			string eyes = "open", mouth = "smile";
			switch (name)
			{
				case "think": right = 70; eyes = "open"; mouth = "flat"; break;
				case "happy": left = 40; right = 140; eyes = "happy"; hop = Mathf.Abs(Mathf.Sin(time * 6)) * 0.8f; break;
				case "wow": left = 75; right = 105; eyes = "wide"; mouth = "o"; break;
				case "sad": left = -85; right = -95; mouth = "frown"; hop = 0; break;
				case "shrug": left = 25; right = 155; mouth = "flat"; break;
				case "wave": right = 70 + Mathf.Sin(time * 11) * 28; eyes = "happy"; break;
				case "dance": left = 50 + Mathf.Sin(time * 9) * 50; right = 130 + Mathf.Sin(time * 9) * 50; eyes = "happy"; mouth = "open"; hop = Mathf.Abs(Mathf.Sin(time * 7)) * 1.3f; break;
				case "sleep": eyes = "closed"; mouth = "flat"; hop = Mathf.Sin(time * 1.3f) * 0.1f; break;
				case "proud": left = -40; right = -140; eyes = "happy"; break;
			}

			if (customArms != null)
			{
				left = customArms[0];
				right = customArms[1];
			}

			if (customEyes != null) eyes = customEyes;
			if (customMouth != null) mouth = customMouth;
			if (customHop) hop = Mathf.Abs(Mathf.Sin(time * 6)) * 0.9f;
			if (bubble != null && customMouth == null && Mathf.Sin(time * 10) > 0.3f) mouth = "open";

			Vector2 c = pos + Vector2.up * hop;
			const float size = 6.2f, half = size / 2, thick = 0.38f;
			Color metal = new(0.78f, 0.8f, 0.84f);

			UI.DrawCircle(pos + Vector2.down * (half + 2.3f), 2.3f, new Color(0, 0, 0, 0.16f));

			// Legs: the bottom pair of chip pins
			for (int side = -1; side <= 1; side += 2)
			{
				float swing = walking ? Mathf.Sin(walkPhase + (side > 0 ? Mathf.PI : 0)) : 0;
				Vector2 hip = c + new Vector2(side * 1.6f, -half);
				Vector2 knee = hip + new Vector2(side * 0.35f, -1.3f);
				Vector2 foot = new(knee.x + swing * 0.9f, pos.y - half - 2.2f + Mathf.Max(0, swing) * 0.8f);
				UI.DrawLine(hip, knee, thick, metal);
				UI.DrawLine(knee, foot, thick, metal);
				UI.DrawLine(foot, foot + Vector2.right * side * 0.9f, thick, metal);
			}

			// Decorative pins down each side
			for (int side = -1; side <= 1; side += 2)
			{
				for (int i = 0; i < 2; i++)
				{
					Vector2 root = c + new Vector2(side * half, -0.7f - i * 1.3f);
					UI.DrawLine(root, root + Vector2.right * side * 0.85f, thick, metal);
				}
			}

			// Arms: the top pair of pins
			for (int side = -1; side <= 1; side += 2)
			{
				Vector2 shoulder = c + new Vector2(side * half, 1.1f);
				float angle = side < 0 ? 180 - left : 180 - right;
				float length = 3.1f;
				bool pointing = false;
				if (pointTarget != null && TryWorldBounds(pointTarget, out Vector2 world, out _))
				{
					Vector2 targetUI = WorldToUI(world);
					if ((targetUI.x < c.x ? -1 : 1) == side)
					{
						Vector2 to = targetUI - shoulder;
						angle = Mathf.Atan2(to.y, to.x) * Mathf.Rad2Deg;
						length = Mathf.Min(to.magnitude - 0.8f, 9 + Mathf.Sin(time * 4) * 0.4f);
						pointing = true;
					}
				}

				if (side > 0 && !pointing) angle = 180 - right;
				Vector2 dir = Dir(angle);
				Vector2 elbow = shoulder + dir * (length * 0.5f) + (pointing ? Vector2.zero : new Vector2(-dir.y, dir.x) * 0.45f * side);
				Vector2 hand = shoulder + dir * length;
				UI.DrawLine(shoulder, elbow, thick, metal);
				UI.DrawLine(elbow, hand, thick, metal);
				UI.DrawCircle(hand, 0.6f, pointing ? new Color(1, 0.83f, 0.3f) : metal);
			}

			// Body
			Color glow = thinking ? new Color(0.35f, 0.6f, 1, 0.20f + 0.12f * Mathf.Sin(time * 5)) : new Color(0.35f, 0.6f, 1, 0.14f);
			UI.DrawPanel(c, Vector2.one * (size + 0.9f), glow);
			UI.DrawPanel(c, Vector2.one * (size + 0.3f), new Color(0.3f, 0.5f, 0.95f));
			UI.DrawPanel(c, Vector2.one * size, new Color(0.11f, 0.12f, 0.15f));
			UI.DrawCircle(c + new Vector2(-half + 0.75f, half - 0.75f), 0.3f, new Color(1, 1, 1, 0.25f));

			// Eyes follow the mouse (or whatever is being pointed at)
			Vector2 lookAt = pointTarget != null && TryWorldBounds(pointTarget, out Vector2 pw, out _) ? WorldToUI(pw) : UI.ScreenToUISpace(InputHelper.MousePos);
			Vector2 look = Vector2.ClampMagnitude((lookAt - c) * 0.03f, 0.28f);
			bool blink = Mathf.Repeat(time, 3.7f) < 0.12f;
			Color face = new(0.55f, 0.95f, 0.75f);
			for (int side = -1; side <= 1; side += 2)
			{
				Vector2 e = c + new Vector2(side * 1.25f, 0.8f);
				if (eyes == "closed" || (blink && eyes == "open")) UI.DrawLine(e + Vector2.left * 0.55f, e + Vector2.right * 0.55f, 0.2f, face);
				else if (eyes == "happy")
				{
					UI.DrawLine(e + new Vector2(-0.6f, -0.2f), e + new Vector2(0, 0.45f), 0.22f, face);
					UI.DrawLine(e + new Vector2(0, 0.45f), e + new Vector2(0.6f, -0.2f), 0.22f, face);
				}
				else UI.DrawCircle(e + look, eyes == "wide" ? 0.78f : 0.57f, face);
			}

			Vector2 m = c + new Vector2(0, -1.35f);
			switch (mouth)
			{
				case "open": UI.DrawCircle(m, 0.62f, face); break;
				case "o": UI.DrawCircle(m, 0.82f, face); UI.DrawCircle(m, 0.48f, new Color(0.11f, 0.12f, 0.15f)); break;
				case "flat": UI.DrawLine(m + Vector2.left * 0.9f, m + Vector2.right * 0.9f, 0.22f, face); break;
				default:
					float curve = mouth == "frown" ? 0.6f : -0.6f;
					Vector2 prev = Vector2.zero;
					for (int i = 0; i <= 8; i++)
					{
						float x = -1.1f + i * 0.275f;
						Vector2 p = m + new Vector2(x, curve * (1 - x * x / 1.21f));
						if (i > 0) UI.DrawLine(prev, p, 0.22f, face);
						prev = p;
					}

					break;
			}

			if (thinking)
			{
				for (int i = 0; i < 3; i++)
				{
					float bob = Mathf.Max(0, Mathf.Sin(time * 5 - i * 0.8f));
					UI.DrawCircle(c + new Vector2(-1 + i, half + 1.3f + bob * 0.8f), 0.32f, Color.white);
				}
			}
		}

		static List<string> Wrap(string text, int maxChars)
		{
			List<string> lines = new();
			foreach (string paragraph in text.Split('\n'))
			{
				string line = "";
				foreach (string word in paragraph.Split(' '))
				{
					string w = word;
					while (w.Length > maxChars)
					{
						if (line.Length > 0) lines.Add(line);
						line = "";
						lines.Add(w.Substring(0, maxChars));
						w = w.Substring(maxChars);
					}

					if (line.Length == 0) line = w;
					else if (line.Length + 1 + w.Length <= maxChars) line += " " + w;
					else
					{
						lines.Add(line);
						line = w;
					}
				}

				lines.Add(line);
			}

			return lines;
		}

		static void HandleTyping()
		{
			if (!typing || CommandBar.IsOpen) return;

			inputEdit.HandleKeys(ref input, 2000, inputWrap);

			if (InputHelper.IsKeyDownThisFrame(KeyCode.Return) || InputHelper.IsKeyDownThisFrame(KeyCode.KeypadEnter)) SubmitInput();
		}

		static void DrawMarkers()
		{
			float time = Time.unscaledTime;
			float pixelsToUI = UI.ScreenToUISpace(Vector2.right).x - UI.ScreenToUISpace(Vector2.zero).x;

			foreach (Marker marker in markers)
			{
				float fade = Mathf.Clamp01((time - marker.born) * 4);
				Color col = marker.col;
				col.a *= fade;

				if (marker.wires != null)
				{
					foreach (WireInstance wire in marker.wires)
					{
						if (!Project.ActiveProject.ViewedChip.Wires.Contains(wire)) continue;
						for (int i = 0; i < wire.WirePointCount - 1; i++)
						{
							Vector2 a = WorldToUI(wire.GetWirePoint(i)), b = WorldToUI(wire.GetWirePoint(i + 1));
							UI.DrawLine(a, b, 0.55f, new Color(col.r, col.g, col.b, 0.35f * fade));
							float length = (b - a).magnitude;
							for (float d = Mathf.Repeat(time * 8, 4); d < length; d += 4) UI.DrawCircle(Vector2.Lerp(a, b, d / length), 0.48f, col);
						}
					}
				}
				else if (marker.shapes != null)
				{
					foreach (JToken shape in marker.shapes)
					{
						try
						{
							if (shape["line"] is JArray line)
							{
								for (int i = 0; i < line.Count - 1; i++) UI.DrawLine(WorldToUI(ReadXY(line[i])), WorldToUI(ReadXY(line[i + 1])), 0.32f, col);
							}
							else if (shape["circle"] is JArray circle && circle.Count == 3)
							{
								Vector2 centre = new((float)circle[0], (float)circle[1]);
								float r = (float)circle[2];
								for (int i = 0; i < 48; i++) UI.DrawLine(WorldToUI(centre + Dir(i * 7.5f) * r), WorldToUI(centre + Dir((i + 1) * 7.5f) * r), 0.32f, col);
							}
							else if (shape["text"] != null)
							{
								float size = 1.6f * (((float?)shape["size"] ?? 0.4f) / 0.4f);
								UI.DrawText((string)shape["text"], DrawSettings.ActiveUITheme.FontBold, size, WorldToUI(ReadXY(shape["at"])), Anchor.TextCentre, col);
							}
						}
						catch (Exception)
						{
							// A malformed shape shouldn't stop the others from drawing
						}
					}
				}
				else if (marker.target != null && TryWorldBounds(marker.target, out Vector2 world, out Vector2 worldSize))
				{
					Vector2 min = WorldToUI(world - worldSize / 2), max = WorldToUI(world + worldSize / 2);
					Vector2 centre = (min + max) / 2;
					Vector2 half = (max - min) / 2 + Vector2.one * 0.9f;
					float radius = half.magnitude;
					float labelY = centre.y + half.y + 1.6f;

					switch (marker.style)
					{
						case "ring":
						case "pulse":
						{
							float r = radius;
							if (marker.style == "pulse")
							{
								float t = Mathf.Repeat(time - marker.born, 1.4f) / 1.4f;
								r += t * 4;
								col.a *= 1 - t;
							}

							for (int i = 0; i < 48; i++) UI.DrawLine(centre + Dir(i * 7.5f) * r, centre + Dir((i + 1) * 7.5f) * r, 0.34f, col);
							labelY = centre.y + radius + 1.6f;
							break;
						}
						case "spotlight":
						{
							Color dark = new(0, 0, 0, 0.62f * fade);
							float far = 400;
							Vector2 lo = centre - half, hi = centre + half;
							DrawRect(new Vector2(-far, hi.y), new Vector2(far, far), dark);
							DrawRect(new Vector2(-far, -far), new Vector2(far, lo.y), dark);
							DrawRect(new Vector2(-far, lo.y), new Vector2(lo.x, hi.y), dark);
							DrawRect(new Vector2(hi.x, lo.y), new Vector2(far, hi.y), dark);
							break;
						}
						case "arrow":
						{
							float bob = Mathf.Sin(time * 5) * 0.7f;
							Vector2 tip = new(centre.x, centre.y + half.y + 0.5f + bob);
							UI.DrawLine(tip, tip + Vector2.up * 4, 0.42f, col);
							UI.DrawLine(tip, tip + new Vector2(-1.4f, 1.6f), 0.42f, col);
							UI.DrawLine(tip, tip + new Vector2(1.4f, 1.6f), 0.42f, col);
							labelY = tip.y + 5.2f;
							break;
						}
						default:
						{
							Vector2 lo = centre - half, hi = centre + half;
							UI.DrawLine(lo, new Vector2(hi.x, lo.y), 0.32f, col);
							UI.DrawLine(new Vector2(hi.x, lo.y), hi, 0.32f, col);
							UI.DrawLine(hi, new Vector2(lo.x, hi.y), 0.32f, col);
							UI.DrawLine(new Vector2(lo.x, hi.y), lo, 0.32f, col);
							break;
						}
					}

					if (!string.IsNullOrEmpty(marker.label)) UI.DrawText(marker.label, DrawSettings.ActiveUITheme.FontBold, 1.2f, new Vector2(centre.x, labelY), Anchor.TextCentre, new Color(marker.col.r, marker.col.g, marker.col.b, fade));
				}
			}

			_ = pixelsToUI;
		}

		// Drawn straight to the renderer, so a full-screen dimmer doesn't count as UI under the mouse
		static void DrawRect(Vector2 min, Vector2 max, Color col)
		{
			Seb.Vis.Draw.QuadMinMax(UI.UIToScreenSpace(min), UI.UIToScreenSpace(max), col);
		}

		static void DrawParticles()
		{
			float dt = Time.unscaledDeltaTime;
			for (int i = particles.Count - 1; i >= 0; i--)
			{
				Particle p = particles[i];
				p.life -= dt;
				p.vel.y -= 38 * dt;
				p.pos += p.vel * dt;
				if (p.life <= 0)
				{
					particles.RemoveAt(i);
					continue;
				}

				particles[i] = p;
				Color c = p.col;
				c.a = Mathf.Clamp01(p.life);
				Vector2 half = Vector2.one * 0.4f;
				DrawRect(p.pos - half, p.pos + half, c);
			}
		}
	}
}
