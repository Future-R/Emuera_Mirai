using MinorShift.Emuera.Runtime.Config;
using System.Collections.Generic;
using System.Drawing;

namespace MinorShift.Emuera.UI;

internal static class FontFactory
{
	static readonly Dictionary<(string fontname, int fontSize, FontStyle fontStyle), Font> fontDic = [];

	public static Font GetFont(string requestFontName, FontStyle style)
	{
		string fontName = string.IsNullOrEmpty(requestFontName) ? Config.FontName : requestFontName;
		var key = (fontName, Config.FontSize, style);
		if (fontDic.TryGetValue(key, out var cached))
			return cached;

		Font created;
		try
		{
			created = CreateFont(fontName, Config.FontSize, style);
		}
		catch
		{
			return null;
		}

		fontDic[key] = created;
		return created;
	}

	private static Font CreateFont(string fontName, int fontSize, FontStyle style)
	{
		foreach (FontFamily ff in GlobalStatic.Pfc.Families)
		{
			if (ff.Name == fontName)
			{
				return new Font(ff, fontSize, style, GraphicsUnit.Pixel);
			}
		}
		return new Font(fontName, fontSize, style, GraphicsUnit.Pixel);
	}

	public static void ClearFont()
	{
		foreach (var font in fontDic.Values)
			font.Dispose();
		fontDic.Clear();
	}
}
