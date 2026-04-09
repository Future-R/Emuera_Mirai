using MinorShift.Emuera.GameView;
using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MinorShift.Emuera.Forms;

internal readonly struct XInputDigitalState
{
	public XInputDigitalState(
		GamepadNavigationDirection? direction,
		Keys? numpadKey,
		bool aPressed,
		bool bPressed,
		bool yPressed,
		bool xPressed,
		bool menuPressed,
		bool leftShoulderPressed,
		bool rightShoulderPressed,
		bool rightThumbPressed)
	{
		Direction = direction;
		NumpadKey = numpadKey;
		APressed = aPressed;
		BPressed = bPressed;
		YPressed = yPressed;
		XPressed = xPressed;
		MenuPressed = menuPressed;
		LeftShoulderPressed = leftShoulderPressed;
		RightShoulderPressed = rightShoulderPressed;
		RightThumbPressed = rightThumbPressed;
	}

	public GamepadNavigationDirection? Direction { get; }
	public Keys? NumpadKey { get; }
	public bool APressed { get; }
	public bool BPressed { get; }
	public bool YPressed { get; }
	public bool XPressed { get; }
	public bool MenuPressed { get; }
	public bool LeftShoulderPressed { get; }
	public bool RightShoulderPressed { get; }
	public bool RightThumbPressed { get; }
}

internal static class XInputGamepad
{
	private delegate uint XInputGetStateDelegate(uint dwUserIndex, out XInputState state);

	private const ushort XInputGamepadDPadUp = 0x0001;
	private const ushort XInputGamepadDPadDown = 0x0002;
	private const ushort XInputGamepadDPadLeft = 0x0004;
	private const ushort XInputGamepadDPadRight = 0x0008;
	private const ushort XInputGamepadStart = 0x0010;
	private const ushort XInputGamepadRightThumb = 0x0080;
	private const ushort XInputGamepadLeftShoulder = 0x0100;
	private const ushort XInputGamepadRightShoulder = 0x0200;
	private const ushort XInputGamepadA = 0x1000;
	private const ushort XInputGamepadB = 0x2000;
	private const ushort XInputGamepadX = 0x4000;
	private const ushort XInputGamepadY = 0x8000;
	private const int LeftThumbDeadzone = 12000;
	private const double RightThumbDeadzone = 0.15;
	private const double ThumbAxisScale = 32768.0;

	private static readonly (nint Handle, XInputGetStateDelegate GetState) Api = LoadApi();

	public static bool TryGetState(out XInputDigitalState state)
	{
		state = default;
		if (Api.GetState == null)
			return false;

		for (uint userIndex = 0; userIndex < 4; userIndex++)
		{
			if (Api.GetState(userIndex, out var nativeState) != 0)
				continue;

			state = ToDigitalState(nativeState.Gamepad);
			return true;
		}

		return false;
	}

	private static XInputDigitalState ToDigitalState(XInputGamepadState gamepad)
	{
		var direction = GetDPadDirection(gamepad.wButtons);
		if (direction == null)
			direction = GetLeftStickDirection(gamepad.sThumbLX, gamepad.sThumbLY);
		var numpadKey = GetRightStickNumpadKey(gamepad.sThumbRX, gamepad.sThumbRY);

		return new XInputDigitalState(
			direction,
			numpadKey,
			(gamepad.wButtons & XInputGamepadA) != 0,
			(gamepad.wButtons & XInputGamepadB) != 0,
			(gamepad.wButtons & XInputGamepadY) != 0,
			(gamepad.wButtons & XInputGamepadX) != 0,
			(gamepad.wButtons & XInputGamepadStart) != 0,
			(gamepad.wButtons & XInputGamepadLeftShoulder) != 0,
			(gamepad.wButtons & XInputGamepadRightShoulder) != 0,
			(gamepad.wButtons & XInputGamepadRightThumb) != 0);
	}

	private static GamepadNavigationDirection? GetDPadDirection(ushort buttons)
	{
		bool up = (buttons & XInputGamepadDPadUp) != 0;
		bool down = (buttons & XInputGamepadDPadDown) != 0;
		bool left = (buttons & XInputGamepadDPadLeft) != 0;
		bool right = (buttons & XInputGamepadDPadRight) != 0;

		if (left && !right && !up && !down)
			return GamepadNavigationDirection.Left;
		if (right && !left && !up && !down)
			return GamepadNavigationDirection.Right;
		if (up && !down && !left && !right)
			return GamepadNavigationDirection.Up;
		if (down && !up && !left && !right)
			return GamepadNavigationDirection.Down;
		return null;
	}

	private static GamepadNavigationDirection? GetLeftStickDirection(short thumbLX, short thumbLY)
	{
		int absX = Math.Abs((int)thumbLX);
		int absY = Math.Abs((int)thumbLY);
		if (absX < LeftThumbDeadzone && absY < LeftThumbDeadzone)
			return null;
		if (absX >= absY)
			return thumbLX < 0 ? GamepadNavigationDirection.Left : GamepadNavigationDirection.Right;
		return thumbLY < 0 ? GamepadNavigationDirection.Down : GamepadNavigationDirection.Up;
	}

	private static Keys? GetRightStickNumpadKey(short thumbRX, short thumbRY)
	{
		double normalizedX = thumbRX / ThumbAxisScale;
		double normalizedY = thumbRY / ThumbAxisScale;
		double magnitudeSquared = normalizedX * normalizedX + normalizedY * normalizedY;
		if (magnitudeSquared < RightThumbDeadzone * RightThumbDeadzone)
			return null;

		double angle = Math.Atan2(thumbRY, thumbRX) * 180.0 / Math.PI;
		if (angle >= -22.5 && angle < 22.5)
			return Keys.NumPad6;
		if (angle >= 22.5 && angle < 67.5)
			return Keys.NumPad9;
		if (angle >= 67.5 && angle < 112.5)
			return Keys.NumPad8;
		if (angle >= 112.5 && angle < 157.5)
			return Keys.NumPad7;
		if (angle >= 157.5 || angle < -157.5)
			return Keys.NumPad4;
		if (angle >= -157.5 && angle < -112.5)
			return Keys.NumPad1;
		if (angle >= -112.5 && angle < -67.5)
			return Keys.NumPad2;
		return Keys.NumPad3;
	}

	private static (nint Handle, XInputGetStateDelegate GetState) LoadApi()
	{
		string[] libraryNames = ["xinput1_4.dll", "xinput1_3.dll", "xinput9_1_0.dll"];
		foreach (var libraryName in libraryNames)
		{
			if (!NativeLibrary.TryLoad(libraryName, out var handle))
				continue;
			if (!NativeLibrary.TryGetExport(handle, "XInputGetState", out var export))
			{
				NativeLibrary.Free(handle);
				continue;
			}
			return (handle, Marshal.GetDelegateForFunctionPointer<XInputGetStateDelegate>(export));
		}

		return (IntPtr.Zero, null);
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct XInputState
	{
		public uint dwPacketNumber;
		public XInputGamepadState Gamepad;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct XInputGamepadState
	{
		public ushort wButtons;
		public byte bLeftTrigger;
		public byte bRightTrigger;
		public short sThumbLX;
		public short sThumbLY;
		public short sThumbRX;
		public short sThumbRY;
	}
}
