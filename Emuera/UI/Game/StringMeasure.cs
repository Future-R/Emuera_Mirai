using MinorShift.Emuera.Runtime.Config;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace MinorShift.Emuera.UI.Game;

/// <summary>
/// テキスト長計測装置
/// 1819 必要になるたびにCreateGraphicsする方式をやめてあらかじめGraphicsを用意しておくことにする
/// </summary>
internal sealed class StringMeasure : IDisposable
{
	public StringMeasure()
	{
		textDrawingMode = Config.TextDrawingMode;
		layoutSize = new Size(Config.WindowX * 2, Config.LineHeight);
		layoutRect = new RectangleF(0, 0, Config.WindowX * 2, Config.LineHeight);
		fontDisplaySize = Config.DefaultFont.Size / 2 * 1.04f;//実際には指定したフォントより若干幅をとる？
															  //bmp = new Bitmap(Config.WindowX, Config.LineHeight, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
		bmp = new Bitmap(16, 16, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
		graph = Graphics.FromImage(bmp);
	}

	readonly TextDrawingMode textDrawingMode;
	readonly StringFormat sf = new(StringFormatFlags.MeasureTrailingSpaces);
	readonly CharacterRange[] ranges = [new(0, 1)];
	readonly Size layoutSize;
	readonly RectangleF layoutRect;
	readonly float fontDisplaySize;
	readonly Graphics graph;
	readonly Bitmap bmp;
	readonly Dictionary<MeasureKey, int> measureCache = [];
	readonly Queue<MeasureKey> measureCacheOrder = [];

	const int MeasureCacheLimit = 4096;
	const int CachedStringLengthLimit = 256;

	readonly record struct MeasureKey(
		string Text,
		string FontName,
		float FontSize,
		FontStyle FontStyle,
		GraphicsUnit GraphicsUnit,
		TextDrawingMode DrawingMode);

	public int GetDisplayLength(ReadOnlySpan<char> chars, Font f)
	{
		if (textDrawingMode == TextDrawingMode.TEXTRENDERER)
		{
			var size = TextRenderer.MeasureText(graph, chars, f, layoutSize, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
			return size.Width;
		}
		else
		{
			return GetDisplayLength(chars.ToString(), f);
		}
	}

	public int GetDisplayLength(string s, Font font)
	{
		if (string.IsNullOrEmpty(s))
			return 0;
		if (textDrawingMode == TextDrawingMode.GRAPHICS && s.Contains('\t'))
			s = s.Replace("\t", "        ");

		if (s.Length <= CachedStringLengthLimit)
		{
			var key = new MeasureKey(s, font.Name, font.Size, font.Style, font.Unit, textDrawingMode);
			if (measureCache.TryGetValue(key, out var cached))
				return cached;

			var measured = MeasureDisplayLengthCore(s, font);
			AddMeasureCache(key, measured);
			return measured;
		}

		return MeasureDisplayLengthCore(s, font);
	}

	private void AddMeasureCache(MeasureKey key, int value)
	{
		if (measureCache.ContainsKey(key))
			return;
		if (measureCache.Count >= MeasureCacheLimit && measureCacheOrder.Count > 0)
		{
			var oldest = measureCacheOrder.Dequeue();
			measureCache.Remove(oldest);
		}
		measureCache[key] = value;
		measureCacheOrder.Enqueue(key);
	}

	private int MeasureDisplayLengthCore(string s, Font font)
	{
		if (textDrawingMode == TextDrawingMode.GRAPHICS)
		{
			ranges[0].Length = s.Length;
			sf.SetMeasurableCharacterRanges(ranges);
			Region[] regions = graph.MeasureCharacterRanges(s, font, layoutRect, sf);
			RectangleF rectF = regions[0].GetBounds(graph);
			return (int)((int)((rectF.Width - 1) / fontDisplaySize + 0.95f) * fontDisplaySize);
		}
		else if (textDrawingMode == TextDrawingMode.TEXTRENDERER)
		{
			Size size = TextRenderer.MeasureText(graph, s.AsSpan(), font, layoutSize, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
			return size.Width;
		}
		else
		{
			throw new Exception("WIN32APIモードはサポートされていません");
		}
	}

	bool disposed;
	public void Dispose()
	{
		if (disposed)
			return;
		disposed = true;
		measureCache.Clear();
		measureCacheOrder.Clear();
		graph.Dispose();
		bmp.Dispose();
		sf.Dispose();
	}
}
