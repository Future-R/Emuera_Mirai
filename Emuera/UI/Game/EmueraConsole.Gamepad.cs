using MinorShift.Emuera.Runtime;
using MinorShift.Emuera.Runtime.Config;
using MinorShift.Emuera.Runtime.Utils.EvilMask;
using MinorShift.Emuera.UI.Game;
using System;
using System.Collections.Generic;
using System.Drawing;

namespace MinorShift.Emuera.GameView;

internal enum GamepadNavigationDirection
{
	Left,
	Right,
	Up,
	Down,
}

internal sealed partial class EmueraConsole : IDisposable
{
	private enum GamepadSelectionSource
	{
		None,
		Mouse,
		Gamepad,
	}

	private readonly struct GamepadButtonCandidate
	{
		public GamepadButtonCandidate(ConsoleButtonString button, Rectangle bounds, int order)
		{
			Button = button;
			Bounds = bounds;
			Order = order;
			Anchor = new Point(bounds.Left, bounds.Top + bounds.Height / 2);
		}

		public ConsoleButtonString Button { get; }
		public Rectangle Bounds { get; }
		public int Order { get; }
		public Point Anchor { get; }
	}

	private GamepadSelectionSource gamepadSelectionSource;
	private ConsoleButtonString gamepadSelectingButton;

	private bool IsSelectableButtonForCurrentState(ConsoleButtonString button)
	{
		if (button == null || !button.IsButton)
			return false;
		if (button.Generation != lastButtonGeneration)
			return false;
		if (state == ConsoleState.Error)
			return true;
		if (state != ConsoleState.WaitInput || inputReq == null || !inputReq.NeedValue)
			return false;
		if (!button.IsInteger
			&& (inputReq.InputType == InputType.IntValue || inputReq.InputType == InputType.IntButton))
			return false;
		return true;
	}

	private void ValidateGamepadSelectionState()
	{
		if (gamepadSelectingButton != null && !IsSelectableButtonForCurrentState(gamepadSelectingButton))
		{
			var invalidSelection = gamepadSelectingButton;
			gamepadSelectingButton = null;
			if (gamepadSelectionSource == GamepadSelectionSource.Gamepad)
			{
				gamepadSelectionSource = GamepadSelectionSource.None;
				if (ReferenceEquals(selectingButton, invalidSelection))
					selectingButton = null;
			}
		}
	}

	private ConsoleButtonString ResolveSelectionAfterMouseMove(ConsoleButtonString mouseSelection, bool canSelect)
	{
		ValidateGamepadSelectionState();
		if (canSelect)
		{
			gamepadSelectionSource = GamepadSelectionSource.Mouse;
			return mouseSelection;
		}
		if (gamepadSelectionSource == GamepadSelectionSource.Gamepad && gamepadSelectingButton != null)
			return gamepadSelectingButton;
		return null;
	}

	private ConsoleButtonString RestoreGamepadSelectionAfterMouseLeave()
	{
		ValidateGamepadSelectionState();
		if (gamepadSelectingButton != null)
		{
			gamepadSelectionSource = GamepadSelectionSource.Gamepad;
			selectingButton = gamepadSelectingButton;
			return selectingButton;
		}
		if (gamepadSelectionSource == GamepadSelectionSource.Mouse)
			gamepadSelectionSource = GamepadSelectionSource.None;
		selectingButton = null;
		return null;
	}

	internal bool SetGamepadSelection(ConsoleButtonString button)
	{
		ValidateGamepadSelectionState();
		if (button == null)
			return false;
		if (!IsSelectableButtonForCurrentState(button))
			return false;

		gamepadSelectingButton = button;
		gamepadSelectionSource = GamepadSelectionSource.Gamepad;
		if (ReferenceEquals(selectingButton, button))
			return false;

		selectingButton = button;
		return true;
	}

	internal ConsoleButtonString FindLastVisibleGamepadButtonContaining(params string[] keywords)
	{
		if (keywords == null || keywords.Length == 0)
			return null;

		var candidates = CollectVisibleGamepadButtons();
		for (int i = candidates.Count - 1; i >= 0; i--)
		{
			var text = candidates[i].Button.ToString();
			if (string.IsNullOrEmpty(text))
				continue;
			foreach (var keyword in keywords)
			{
				if (!string.IsNullOrEmpty(keyword) && text.Contains(keyword, StringComparison.Ordinal))
					return candidates[i].Button;
			}
		}
		return null;
	}

	internal Point GetGamepadActivationPoint(ConsoleButtonString button)
	{
		if (button != null && TryGetGamepadButtonBounds(button, out var bounds))
			return new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
		return Point.Empty;
	}

	internal bool TryMoveGamepadSelection(GamepadNavigationDirection direction)
	{
		var candidates = CollectVisibleGamepadButtons();
		if (candidates.Count == 0)
			return false;

		GamepadButtonCandidate? current = null;
		for (int i = 0; i < candidates.Count; i++)
		{
			if (ReferenceEquals(candidates[i].Button, selectingButton))
			{
				current = candidates[i];
				break;
			}
		}

		GamepadButtonCandidate target;
		if (current == null)
		{
			target = PickInitialGamepadButton(direction, candidates);
		}
		else if (!TryFindNextGamepadButton(current.Value, direction, candidates, out target))
		{
			return false;
		}

		return SetGamepadSelection(target.Button);
	}

	private List<GamepadButtonCandidate> CollectVisibleGamepadButtons()
	{
		ValidateGamepadSelectionState();

		List<GamepadButtonCandidate> candidates = [];
		if (displayLineList.Count == 0)
			return candidates;

		int bottomLineNo = window.ScrollBar.Value - 1;
		if (displayLineList.Count - 1 < bottomLineNo)
			bottomLineNo = displayLineList.Count - 1;
		int topLineNo = bottomLineNo - (window.MainPicBox.Height / Config.LineHeight);
		if (topLineNo < 0)
			topLineNo = 0;

		Rectangle viewport = new(0, 0, window.MainPicBox.Width, window.MainPicBox.Height);
		int order = 0;
		for (int lineIndex = topLineNo; lineIndex <= bottomLineNo; lineIndex++)
		{
			var line = displayLineList[lineIndex];
			foreach (var button in line.Buttons)
			{
				if (!IsSelectableButtonForCurrentState(button))
				{
					order++;
					continue;
				}
				if (!TryGetGamepadButtonBounds(button, out var bounds))
				{
					order++;
					continue;
				}
				bounds.Intersect(viewport);
				if (bounds.Width <= 0 || bounds.Height <= 0)
				{
					order++;
					continue;
				}
				candidates.Add(new GamepadButtonCandidate(button, bounds, order));
				order++;
			}
		}
		return candidates;
	}

	private bool TryGetGamepadButtonBounds(ConsoleButtonString button, out Rectangle bounds)
	{
		bounds = Rectangle.Empty;
		if (button == null || button.ParentLine == null || button.StrArray == null || button.StrArray.Length == 0)
			return false;

		int lineY = GetLinePointY(button.ParentLine.LineNo);
		int left = button.PointX;
		int right = button.PointX + Math.Max(button.Width, 1);
		int top = lineY;
		int bottom = lineY + Config.LineHeight;
		bool foundDrawablePart = false;

		foreach (var part in button.StrArray)
		{
			if (part == null)
				continue;
			if (part is ConsoleDivPart)
				continue;

			foundDrawablePart = true;
			left = Math.Min(left, part.PointX);
			right = Math.Max(right, part.PointX + Math.Max(part.Width, 1));
			top = Math.Min(top, lineY + part.Top);
			bottom = Math.Max(bottom, lineY + Math.Max(part.Bottom, part.Top + 1));
		}

		if (!foundDrawablePart && button.Width <= 0)
			return false;
		if (right <= left)
			right = left + 1;
		if (bottom <= top)
			bottom = top + 1;

		bounds = Rectangle.FromLTRB(left, top, right, bottom);
		return true;
	}

	private GamepadButtonCandidate PickInitialGamepadButton(GamepadNavigationDirection direction, List<GamepadButtonCandidate> candidates)
	{
		int screenMidX = window.MainPicBox.Width / 2;
		int screenMidY = window.MainPicBox.Height / 2;
		var best = candidates[0];
		long bestPrimary = GetInitialPrimaryMetric(best, direction);
		long bestSecondary = GetInitialSecondaryMetric(best, direction, screenMidX, screenMidY);

		for (int i = 1; i < candidates.Count; i++)
		{
			var candidate = candidates[i];
			long primary = GetInitialPrimaryMetric(candidate, direction);
			long secondary = GetInitialSecondaryMetric(candidate, direction, screenMidX, screenMidY);
			if (primary < bestPrimary
				|| (primary == bestPrimary && secondary < bestSecondary)
				|| (primary == bestPrimary && secondary == bestSecondary && candidate.Order < best.Order))
			{
				best = candidate;
				bestPrimary = primary;
				bestSecondary = secondary;
			}
		}

		return best;
	}

	private static long GetInitialPrimaryMetric(GamepadButtonCandidate candidate, GamepadNavigationDirection direction)
	{
		return direction switch
		{
			GamepadNavigationDirection.Left => -candidate.Bounds.Right,
			GamepadNavigationDirection.Right => candidate.Bounds.Left,
			GamepadNavigationDirection.Up => -candidate.Bounds.Bottom,
			GamepadNavigationDirection.Down => candidate.Bounds.Top,
			_ => candidate.Order,
		};
	}

	private static long GetInitialSecondaryMetric(GamepadButtonCandidate candidate, GamepadNavigationDirection direction, int screenMidX, int screenMidY)
	{
		return direction switch
		{
			GamepadNavigationDirection.Left or GamepadNavigationDirection.Right => Math.Abs(candidate.Anchor.Y - screenMidY),
			GamepadNavigationDirection.Up or GamepadNavigationDirection.Down => Math.Abs(candidate.Anchor.X - screenMidX),
			_ => candidate.Order,
		};
	}

	private bool TryFindNextGamepadButton(GamepadButtonCandidate current, GamepadNavigationDirection direction, List<GamepadButtonCandidate> candidates, out GamepadButtonCandidate best)
	{
		best = default;
		bool found = false;
		bool requireSameRow = false;

		if (direction is GamepadNavigationDirection.Left or GamepadNavigationDirection.Right)
		{
			for (int i = 0; i < candidates.Count; i++)
			{
				var candidate = candidates[i];
				if (ReferenceEquals(candidate.Button, current.Button))
					continue;
				if (!IsInNavigationCone(current.Anchor, candidate.Anchor, direction))
					continue;
				if (RectanglesOverlapVertically(current.Bounds, candidate.Bounds))
				{
					requireSameRow = true;
					break;
				}
			}
		}

		long bestPrimary = long.MaxValue;
		long bestSecondary = long.MaxValue;
		long bestTertiary = long.MaxValue;

		for (int i = 0; i < candidates.Count; i++)
		{
			var candidate = candidates[i];
			if (ReferenceEquals(candidate.Button, current.Button))
				continue;
			if (!IsInNavigationCone(current.Anchor, candidate.Anchor, direction))
				continue;
			if (requireSameRow && !RectanglesOverlapVertically(current.Bounds, candidate.Bounds))
				continue;

			long primary = GetDirectionalGap(current.Bounds, candidate.Bounds, direction);
			long secondary = GetPerpendicularGap(current, candidate, direction);
			long tertiary = GetAnchorDistanceSquared(current.Anchor, candidate.Anchor);

			if (!found
				|| primary < bestPrimary
				|| (primary == bestPrimary && secondary < bestSecondary)
				|| (primary == bestPrimary && secondary == bestSecondary && tertiary < bestTertiary)
				|| (primary == bestPrimary && secondary == bestSecondary && tertiary == bestTertiary && candidate.Order < best.Order))
			{
				best = candidate;
				bestPrimary = primary;
				bestSecondary = secondary;
				bestTertiary = tertiary;
				found = true;
			}
		}

		return found;
	}

	private static bool IsInNavigationCone(Point currentAnchor, Point candidateAnchor, GamepadNavigationDirection direction)
	{
		int dx = candidateAnchor.X - currentAnchor.X;
		int dy = candidateAnchor.Y - currentAnchor.Y;
		return direction switch
		{
			GamepadNavigationDirection.Left => dx < 0 && Math.Abs(dy) <= -dx,
			GamepadNavigationDirection.Right => dx > 0 && Math.Abs(dy) <= dx,
			GamepadNavigationDirection.Up => dy < 0 && Math.Abs(dx) <= -dy,
			GamepadNavigationDirection.Down => dy > 0 && Math.Abs(dx) <= dy,
			_ => false,
		};
	}

	private static bool RectanglesOverlapVertically(Rectangle left, Rectangle right)
	{
		return left.Top < right.Bottom && right.Top < left.Bottom;
	}

	private static long GetDirectionalGap(Rectangle current, Rectangle candidate, GamepadNavigationDirection direction)
	{
		return direction switch
		{
			GamepadNavigationDirection.Left => Math.Max(0, current.Left - candidate.Right),
			GamepadNavigationDirection.Right => Math.Max(0, candidate.Left - current.Right),
			GamepadNavigationDirection.Up => Math.Max(0, current.Top - candidate.Bottom),
			GamepadNavigationDirection.Down => Math.Max(0, candidate.Top - current.Bottom),
			_ => long.MaxValue,
		};
	}

	private static long GetPerpendicularGap(GamepadButtonCandidate current, GamepadButtonCandidate candidate, GamepadNavigationDirection direction)
	{
		return direction switch
		{
			GamepadNavigationDirection.Left or GamepadNavigationDirection.Right => Math.Abs(candidate.Anchor.Y - current.Anchor.Y),
			GamepadNavigationDirection.Up or GamepadNavigationDirection.Down => Math.Abs(candidate.Anchor.X - current.Anchor.X),
			_ => long.MaxValue,
		};
	}

	private static long GetAnchorDistanceSquared(Point currentAnchor, Point candidateAnchor)
	{
		long dx = candidateAnchor.X - currentAnchor.X;
		long dy = candidateAnchor.Y - currentAnchor.Y;
		return dx * dx + dy * dy;
	}
}
