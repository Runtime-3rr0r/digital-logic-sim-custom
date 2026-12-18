using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace DLS.Game
{
	// Precision touchpads on Windows report a pinch as a wheel message with the Ctrl flag set, and a two-finger
	// scroll as wheel messages with fine-grained deltas. Unity doesn't expose either, so read the messages directly.
	public static class TrackpadInput
	{
		static float pinch;
		static Vector2 pan;
		static float lastGestureTime = -10;
		static int rawPinch, rawX, rawY;

		// True during (and just after) a gesture, when the regular scroll-to-zoom should stay out of the way
		public static bool GestureActive => TouchpadReader.Active || Time.unscaledTime - lastGestureTime < 0.3f;

		public const float DefaultSlider = 0.5f;
		static float panSlider = -1, zoomSlider = -1;

		// Slider positions from 0 to 1, shown in the preferences menu
		public static float PanSlider
		{
			get => panSlider < 0 ? panSlider = PlayerPrefs.GetFloat("Trackpad_Pan", DefaultSlider) : panSlider;
			set => panSlider = Mathf.Clamp01(value);
		}

		public static float ZoomSlider
		{
			get => zoomSlider < 0 ? zoomSlider = PlayerPrefs.GetFloat("Trackpad_Zoom", DefaultSlider) : zoomSlider;
			set => zoomSlider = Mathf.Clamp01(value);
		}

		public static float Multiplier(float slider) => Mathf.Pow(2, (slider - 0.5f) * 4);

		public static void SaveSensitivity()
		{
			PlayerPrefs.SetFloat("Trackpad_Pan", PanSlider);
			PlayerPrefs.SetFloat("Trackpad_Zoom", ZoomSlider);
			PlayerPrefs.Save();
		}

		public static void RevertSensitivity() => panSlider = zoomSlider = -1;

		// Returns the movement since the last call, in units of mouse-wheel notches
		public static void Consume(out float zoomNotches, out Vector2 panNotches)
		{
			zoomNotches = pinch;
			panNotches = pan;
			pinch = 0;
			pan = Vector2.zero;
		}

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
		delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

		[DllImport("user32.dll")] static extern IntPtr SetWindowsHookExW(int id, HookProc proc, IntPtr module, uint threadId);
		[DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
		[DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
		[DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

		static HookProc proc;
		static IntPtr hook;

		[RuntimeInitializeOnLoadMethod]
		static void Install()
		{
			proc = OnMessage;
			hook = SetWindowsHookExW(3, proc, IntPtr.Zero, GetCurrentThreadId()); // WH_GETMESSAGE
			Application.quitting += () => UnhookWindowsHookEx(hook);
			Application.onBeforeRender += Flush;
			TouchpadReader.Start();
		}

		[AOT.MonoPInvokeCallback(typeof(HookProc))]
		static IntPtr OnMessage(int code, IntPtr wParam, IntPtr lParam)
		{
			// MSG layout: hwnd, message, wParam. Only count messages that are being removed from the queue (PM_REMOVE)
			if (code >= 0 && ((long)wParam & 1) != 0)
			{
				int message = Marshal.ReadInt32(lParam, IntPtr.Size);
				bool vertical = message == 0x20A || message == 0x24E;
				bool horizontal = message == 0x20E || message == 0x24F;
				if (vertical || horizontal)
				{
					long w = Marshal.ReadIntPtr(lParam, IntPtr.Size * 2).ToInt64();
					int delta = (short)((w >> 16) & 0xFFFF);
					bool ctrl = message <= 0x20E && (w & 0x8) != 0;
					if (vertical && ctrl) rawPinch += delta;
					else if (horizontal) rawX += delta;
					else rawY += delta;
				}
			}

			return CallNextHookEx(hook, code, wParam, lParam);
		}

		// Called on the main thread outside of the message pump
		static void Flush()
		{
			if (rawPinch == 0 && rawX == 0 && rawY == 0) return;
			// Wheel messages are only a fallback for touchpads that can't be read directly
			if (TouchpadReader.SeenTwoFingers)
			{
				rawPinch = rawX = rawY = 0;
				return;
			}

			// A regular mouse wheel moves in whole notches of 120: leave that as scroll-to-zoom
			bool isGesture = rawPinch != 0 || rawX != 0 || rawY % 120 != 0 || GestureActive;
			if (isGesture)
			{
				lastGestureTime = Time.unscaledTime;
				pinch += rawPinch / 120f;
				pan += new Vector2(rawX, rawY) / 120f;
			}

			rawPinch = rawX = rawY = 0;
		}
#endif
	}
}
