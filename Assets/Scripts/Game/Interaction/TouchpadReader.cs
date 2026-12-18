using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace DLS.Game
{
	// Reads finger positions straight from a Windows precision touchpad (raw HID input).
	// The wheel messages Windows normally sends are axis-locked and coarse; this gives smooth movement at any angle.
	// Runs on its own thread with its own message-only window, so it doesn't interfere with Unity's input handling.
	public static class TouchpadReader
	{
		static readonly object gate = new();
		static float panX, panY, zoom;
		static long lastMultiTouchMs = -100000;
		static readonly Stopwatch clock = Stopwatch.StartNew();
		public static volatile bool SeenTwoFingers;
		public static volatile bool Enabled = true;

		public static bool Active
		{
			get { lock (gate) return clock.ElapsedMilliseconds - lastMultiTouchMs < 350; }
		}

		// Two-finger movement since last call (in touchpad widths), and pinch since last call (log of the spread ratio)
		public static void Consume(out float dx, out float dy, out float pinch)
		{
			lock (gate)
			{
				dx = panX;
				dy = panY;
				pinch = zoom;
				panX = panY = zoom = 0;
			}
		}

		class Device
		{
			public IntPtr preparsed;
			public List<ushort> slots = new();
			public ushort countCollection;
			public float scaleX, scaleY;
			public int remaining;
			public Dictionary<uint, (float x, float y)> frame = new();
		}

		static readonly Dictionary<IntPtr, Device> devices = new();
		static Dictionary<uint, (float x, float y)> previous = new();
		// A two-finger gesture is either a pan or a pinch, decided by its first bit of movement
		enum Gesture { Undecided, Pan, Pinch }
		// Set when the pad is clicked: thumb holding the click + another finger is a drag, not a two-finger gesture
		static bool clickDrag;
		static Gesture gesture;
		static float travelX, travelY, spread;


		[DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr pp, byte[] caps);
		[DllImport("hid.dll")] static extern int HidP_GetValueCaps(int type, byte[] caps, ref ushort count, IntPtr pp);
		[DllImport("hid.dll")] static extern int HidP_GetUsageValue(int type, ushort page, ushort collection, ushort usage, out uint value, IntPtr pp, IntPtr report, uint length);
		[DllImport("hid.dll")] static extern int HidP_GetUsages(int type, ushort page, ushort collection, [Out] ushort[] usages, ref uint count, IntPtr pp, IntPtr report, uint length);
		[DllImport("user32.dll")] static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, uint size);
		[DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr handle, uint command, IntPtr data, ref uint size, uint headerSize);
		[DllImport("user32.dll")] static extern uint GetRawInputDeviceInfoW(IntPtr device, uint command, IntPtr data, ref uint size);
		[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
		[DllImport("user32.dll")] static extern int GetMessageW(out Msg msg, IntPtr hwnd, uint min, uint max);
		[DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref Msg msg);
		[DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
		[DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
		[DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

		[StructLayout(LayoutKind.Sequential)]
		struct RawInputDevice
		{
			public ushort page, usage;
			public uint flags;
			public IntPtr target;
		}

		[StructLayout(LayoutKind.Sequential)]
		struct Msg
		{
			public IntPtr hwnd;
			public uint message;
			public IntPtr wParam, lParam;
			public uint time;
			public int x, y;
			public uint extra;
		}

		const int Ok = 0x00110000;

		public static void Start()
		{
			new Thread(() =>
			{
				try
				{
					Run();
				}
				catch (Exception e)
				{
					UnityEngine.Debug.LogException(e);
				}
			}) { IsBackground = true, Name = "Touchpad" }.Start();
		}

		static void Run()
		{
			IntPtr window = CreateWindowExW(0, "STATIC", "", 0, 0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
			RawInputDevice[] reg = { new() { page = 0x0D, usage = 0x05, flags = 0x100, target = window } };
			bool registered = window != IntPtr.Zero && RegisterRawInputDevices(reg, 1, (uint)Marshal.SizeOf<RawInputDevice>());
			if (!registered) return;

			uint myPid = (uint)Process.GetCurrentProcess().Id;
			IntPtr buffer = Marshal.AllocHGlobal(4096);
			while (GetMessageW(out Msg msg, IntPtr.Zero, 0, 0) > 0)
			{
				if (msg.message == 0xFF)
				{
					uint size = 4096;
					uint read = GetRawInputData(msg.lParam, 0x10000003, buffer, ref size, 24);
					GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
					if (read != uint.MaxValue && read >= 32 && Marshal.ReadInt32(buffer) == 2 && pid == myPid && Enabled)
					{
						Device device = GetDevice(Marshal.ReadIntPtr(buffer, 8));
						int reportSize = Marshal.ReadInt32(buffer, 24), count = Marshal.ReadInt32(buffer, 28);
						for (int i = 0; device != null && i < count; i++) ProcessReport(device, buffer + 32 + i * reportSize, (uint)reportSize);
					}
				}

				DispatchMessageW(ref msg);
			}
		}

		static Device GetDevice(IntPtr handle)
		{
			if (devices.TryGetValue(handle, out Device known)) return known;
			uint size = 0;
			GetRawInputDeviceInfoW(handle, 0x20000005, IntPtr.Zero, ref size);
			Device device = null;
			if (size > 0)
			{
				IntPtr pp = Marshal.AllocHGlobal((int)size);
				GetRawInputDeviceInfoW(handle, 0x20000005, pp, ref size);
				device = CreateDevice(pp);
			}

			devices[handle] = device;
			return device;
		}

		static Device CreateDevice(IntPtr pp)
		{
			byte[] caps = new byte[64];
			if (HidP_GetCaps(pp, caps) != Ok) return null;
			ushort n = BitConverter.ToUInt16(caps, 48);
			byte[] values = new byte[72 * n];
			if (n == 0 || HidP_GetValueCaps(0, values, ref n, pp) != Ok) return null;

			Device device = new() { preparsed = pp };
			float physX = 0, physY = 0;
			for (int i = 0; i < n; i++)
			{
				int o = i * 72;
				ushort page = BitConverter.ToUInt16(values, o), collection = BitConverter.ToUInt16(values, o + 6), usage = BitConverter.ToUInt16(values, o + 56);
				int logicalMax = BitConverter.ToInt32(values, o + 44), physicalMax = BitConverter.ToInt32(values, o + 52);
				if (physicalMax <= 0) physicalMax = logicalMax;
				if (page == 0x01 && usage == 0x30 && logicalMax > 0)
				{
					if (!device.slots.Contains(collection)) device.slots.Add(collection);
					physX = physicalMax;
					device.scaleX = (float)physicalMax / logicalMax;
				}
				else if (page == 0x01 && usage == 0x31 && logicalMax > 0)
				{
					physY = physicalMax;
					device.scaleY = (float)physicalMax / logicalMax;
				}
				else if (page == 0x0D && usage == 0x54) device.countCollection = collection;
			}

			if (device.slots.Count == 0 || physX <= 0 || physY <= 0) return null;
			device.slots.Sort();
			// Both axes in units of touchpad widths
			device.scaleX /= physX;
			device.scaleY /= physX;
			return device;
		}

		static void ProcessReport(Device device, IntPtr report, uint length)
		{
			IntPtr pp = device.preparsed;
			if (HidP_GetUsageValue(0, 0x0D, device.countCollection, 0x54, out uint contactCount, pp, report, length) != Ok) return;
			// A frame may be split over several reports: only the first one carries the contact count
			if (contactCount > 0)
			{
				device.remaining = (int)contactCount;
				device.frame.Clear();
			}

			ushort[] buttons = new ushort[16];
			for (int s = 0; s < device.slots.Count && device.remaining > 0; s++)
			{
				ushort c = device.slots[s];
				device.remaining--;
				uint pressed = 16;
				bool touching = false;
				if (HidP_GetUsages(0, 0x0D, c, buttons, ref pressed, pp, report, length) == Ok)
				{
					for (int b = 0; b < pressed; b++) touching |= buttons[b] == 0x42;
				}

				if (!touching) continue;
				HidP_GetUsageValue(0, 0x0D, c, 0x51, out uint id, pp, report, length);
				HidP_GetUsageValue(0, 0x01, c, 0x30, out uint x, pp, report, length);
				HidP_GetUsageValue(0, 0x01, c, 0x31, out uint y, pp, report, length);
				device.frame[id] = (x * device.scaleX, y * device.scaleY);
			}

			if (device.remaining == 0)
			{
				OnFrame(device.frame);
				device.frame = new Dictionary<uint, (float x, float y)>();
			}
		}

		static void OnFrame(Dictionary<uint, (float x, float y)> contacts)
		{
			if (contacts.Count == 0) clickDrag = false;
			if ((GetAsyncKeyState(1) & 0x8000) != 0 || (GetAsyncKeyState(2) & 0x8000) != 0) clickDrag = true;

			if (contacts.Count == 2 && clickDrag)
			{
				lock (gate) panX = panY = zoom = 0;
			}
			else if (contacts.Count == 2)
			{
				SeenTwoFingers = true;
				uint a = 0, b = 0;
				int k = 0;
				foreach (uint id in contacts.Keys)
				{
					if (k++ == 0) a = id;
					else b = id;
				}

				lock (gate)
				{
					lastMultiTouchMs = clock.ElapsedMilliseconds;
					if (previous.Count == 2 && previous.ContainsKey(a) && previous.ContainsKey(b))
					{
						var (a0, b0, a1, b1) = (previous[a], previous[b], contacts[a], contacts[b]);
						float dx = (a1.x + b1.x - a0.x - b0.x) / 2, dy = (a1.y + b1.y - a0.y - b0.y) / 2;
						if (Math.Abs(dx) > 0.25f || Math.Abs(dy) > 0.25f) dx = dy = 0;

						double d0 = Math.Sqrt(Sq(a0.x - b0.x) + Sq(a0.y - b0.y)), d1 = Math.Sqrt(Sq(a1.x - b1.x) + Sq(a1.y - b1.y));
						if (d0 > 0.02 && d1 > 0.02)
						{
							float step = (float)Math.Log(d1 / d0);
							if (gesture == Gesture.Undecided)
							{
								travelX += dx;
								travelY += dy;
								spread += (float)(d1 - d0);
								float moved = (float)Math.Sqrt(Sq(travelX) + Sq(travelY));
								if (Math.Abs(spread) > 0.035f && Math.Abs(spread) > moved * 1.3f) gesture = Gesture.Pinch;
								else if (moved > 0.012f && Math.Abs(spread) <= moved * 1.3f)
								{
									gesture = Gesture.Pan;
									// Include the movement it took to decide
									dx = travelX;
									dy = travelY;
								}
							}
							else if (gesture == Gesture.Pinch) zoom += step;

							if (gesture == Gesture.Pan)
							{
								panX += dx;
								panY += dy;
							}
						}
					}
				}
			}
			else
			{
				gesture = Gesture.Undecided;
				travelX = travelY = spread = 0;
			}

			previous = new Dictionary<uint, (float x, float y)>(contacts);
		}

		static float Sq(float v) => v * v;
	}
}
