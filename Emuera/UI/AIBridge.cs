using MinorShift.Emuera.Forms;
using MinorShift.Emuera.GameProc;
using MinorShift.Emuera.GameView;
using MinorShift.Emuera.Runtime.Config;
using MinorShift.Emuera.Runtime.Script.Parser;
using MinorShift.Emuera.Runtime.Script.Statements.Expression;
using MinorShift.Emuera.Runtime.Utils;
using MinorShift.Emuera.UI.Game;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace MinorShift.Emuera.UI;

/// <summary>
/// 文件式 AI 控制桥。
/// 外部程序在 bridge 目录写入 cmd_000001.txt，本类在主线程定时处理后
/// 生成 res_000001.json，从而无需键盘焦点/坐标即可驱动游戏。
///
/// 命令一览（首词为命令，其余为参数）：
///   state              返回运行状态
///   text [n]           导出最后 n 行显示文本（默认 200）
///   textc [n]          同 text，但每行返回带颜色的分段 [{t,c}]（c 为 #RRGGBB）
///   buttons            导出所有可点击按钮
///   input &lt;文本&gt;     写入输入框并回车
///   enter              回车（空输入）
///   skip               消息跳过（空格/右键语义）
///   key &lt;键名&gt;       发送原始按键（enter/esc/up/down/left/right/pgup/pgdn/tab/space）
///   eval &lt;表达式&gt;     求值（MONEY / FLAG:1 / CSTR:5 / TALENT:0:10 …）
///   vars &lt;名1,名2&gt;    批量求值，返回 name/value 数组
///   dbg &lt;指令或表达式&gt; 走调试窗口同一条通道执行，返回调试控制台输出
///   shot [路径]        画面截图为 png
///   quit               关闭游戏
/// </summary>
internal sealed class AIBridge
{
	static readonly JsonSerializerOptions jsonOpt = new() { WriteIndented = false };

	readonly MainWindow win;
	readonly string dir;
	readonly Timer timer;
	readonly string shotDir;

	public AIBridge(MainWindow window, string bridgeDir)
	{
		win = window;
		dir = Path.GetFullPath(bridgeDir);
		Directory.CreateDirectory(dir);
		shotDir = Path.Combine(dir, "shots");
		Directory.CreateDirectory(shotDir);
		timer = new Timer { Interval = 80 };
		timer.Tick += (_, _) => Pump();
	}

	public void Start()
	{
		timer.Start();
		WriteReady();
	}

	public void Stop() => timer.Stop();

	void WriteReady()
	{
		try
		{
			File.WriteAllText(Path.Combine(dir, "ready.json"),
				JsonSerializer.Serialize(new Dictionary<string, object>
				{
					["ok"] = true,
					["pid"] = Environment.ProcessId,
					["dir"] = dir,
				}, jsonOpt), new UTF8Encoding(false));
		}
		catch { }
	}

	void Pump()
	{
		string[] files;
		try { files = Directory.GetFiles(dir, "cmd_*.txt"); }
		catch { return; }
		if (files.Length == 0)
			return;
		Array.Sort(files, StringComparer.Ordinal);
		foreach (var file in files)
		{
			var seq = Path.GetFileNameWithoutExtension(file)["cmd_".Length..];
			string raw;
			try { raw = File.ReadAllText(file, Encoding.UTF8); }
			catch { continue; }

			Dictionary<string, object> res;
			try { res = Execute(raw); }
			catch (Exception ex)
			{
				res = new() { ["ok"] = false, ["error"] = ex.GetType().Name + ": " + ex.Message };
			}
			res["seq"] = seq;
			try
			{
				File.WriteAllText(Path.Combine(dir, "res_" + seq + ".json"),
					JsonSerializer.Serialize(res, jsonOpt), new UTF8Encoding(false));
				File.Delete(file);
			}
			catch { }
		}
	}

	Dictionary<string, object> Execute(string raw)
	{
		var sw = System.Diagnostics.Stopwatch.StartNew();
		var line = (raw ?? "").Trim();
		var sp = line.IndexOf(' ');
		var cmd = (sp < 0 ? line : line[..sp]).Trim().ToLowerInvariant();
		var arg = sp < 0 ? "" : line[(sp + 1)..];

		var res = Snapshot();
		switch (cmd)
		{
			case "":
			case "state":
				break;
			case "text":
			{
				var n = 200;
				if (int.TryParse(arg.Trim(), out var parsed) && parsed > 0)
					n = parsed;
				res["lines"] = DumpLines(n);
				break;
			}
			case "textc":
			{
				// 文字色つき版。lines:[[{t:文本,c:"#RRGGBB"},...],...]
				// 連続する同色ノードはまとめてあるので、色の切り替わりだけ見ればよい。
				var n = 200;
				if (int.TryParse(arg.Trim(), out var parsed) && parsed > 0)
					n = parsed;
				res["lines"] = DumpLinesColored(n);
				res["defaultColor"] = Hex(Config.ForeColor);
				break;
			}
			case "buttons":
				res["buttons"] = DumpButtons();
				break;
			case "input":
				res["result"] = DoInput(arg);
				break;
			case "enter":
				res["result"] = DoInput("");
				break;
			case "skip":
				res["result"] = DoSkip();
				break;
			case "key":
				res["result"] = DoKey(arg.Trim());
				break;
			case "eval":
				res["value"] = EvalMany(arg.Split(',', StringSplitOptions.RemoveEmptyEntries))[0].Value;
				break;
			case "vars":
			{
				var rows = new List<Dictionary<string, object>>();
				foreach (var kv in EvalMany(arg.Split(',', StringSplitOptions.RemoveEmptyEntries)))
					rows.Add(new Dictionary<string, object>
					{
						["name"] = kv.Key,
						["value"] = kv.Value,
					});
				res["vars"] = rows;
				break;
			}
			case "dbg":
				res["result"] = DoDebug(arg.Trim());
				break;
			case "bench":
			{
				var parts = arg.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
				if (parts.Length < 2 || !int.TryParse(parts[0], out var times) || times <= 0 || times > 100000)
				{
					res["ok"] = false;
					res["error"] = "usage: bench <n> <expr>";
					break;
				}
				res["bench"] = BenchEval(parts[1], times);
				break;
			}
			case "shot":
				res["shot"] = Shot(arg.Trim());
				break;
			case "quit":
				res["result"] = "closing";
				win.BeginInvoke(new Action(() => win.Close()));
				break;
			default:
				res["ok"] = false;
				res["error"] = "unknown command: " + cmd;
				break;
		}
		// 命令在 UI 线程同步执行（PressEnterKey 会一直跑到下一个等待点），
		// 所以这个耗时就等于「发一条指令后脚本+刷新」的真实耗时，可用于性能对比。
		res["ms"] = sw.ElapsedMilliseconds;
		return res;
	}

	Dictionary<string, object> Snapshot()
	{
		var c = win.Console;
		return new Dictionary<string, object>
		{
			["ok"] = true,
			["inProcess"] = c.IsInProcess,
			["waiting"] = !c.IsInProcess,
			["onePhrase"] = c.IsWaintingOnePhrase,
			["title"] = win.Text ?? "",
			["input"] = win.TextBox.Text ?? "",
			["lineCount"] = c.DisplayLineList.Count,
		};
	}

	List<string> DumpLines(int maxLines)
	{
		var list = win.Console.DisplayLineList;
		var from = Math.Max(0, list.Count - maxLines);
		var rows = new List<string>(list.Count - from);
		for (var i = from; i < list.Count; i++)
			rows.Add(LineText(list[i]));
		return rows;
	}

	static string LineText(ConsoleDisplayLine line)
	{
		var sb = new StringBuilder();
		foreach (var button in line.Buttons)
			foreach (var node in button.StrArray)
				sb.Append(node.Text);
		return sb.ToString().TrimEnd();
	}

	static string Hex(Color c) => "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");

	/// <summary>
	/// 文字色つきで表示行を書き出す。
	/// 1 行 = セグメント配列。隣接する同色セグメントは結合する。
	/// </summary>
	List<List<Dictionary<string, object>>> DumpLinesColored(int maxLines)
	{
		var list = win.Console.DisplayLineList;
		var from = Math.Max(0, list.Count - maxLines);
		var rows = new List<List<Dictionary<string, object>>>(list.Count - from);
		for (var i = from; i < list.Count; i++)
		{
			var segs = new List<Dictionary<string, object>>();
			foreach (var button in list[i].Buttons)
			{
				foreach (var node in button.StrArray)
				{
					var text = node.Text;
					if (string.IsNullOrEmpty(text))
						continue;
					var color = node is MinorShift.Emuera.UI.Game.AConsoleColoredPart cp ? Hex(cp.ColorValue) : Hex(Config.ForeColor);
					if (segs.Count > 0 && (string)segs[^1]["c"] == color)
						segs[^1]["t"] = (string)segs[^1]["t"] + text;
					else
						segs.Add(new Dictionary<string, object> { ["t"] = text, ["c"] = color });
				}
			}
			if (segs.Count > 0)
			{
				var last = segs[^1];
				last["t"] = ((string)last["t"]).TrimEnd();
				if ((string)last["t"] == "")
					segs.RemoveAt(segs.Count - 1);
			}
			rows.Add(segs);
		}
		return rows;
	}

	List<Dictionary<string, object>> DumpButtons()
	{
		var list = win.Console.DisplayLineList;
		var rows = new List<Dictionary<string, object>>();
		// 現在の世代のボタンのみ有効（過去ログの無効ボタンを除外）
		var generation = win.Console.LastButtonGeneration;
		// 直近1画面分のみ（過去のログに残る無効ボタンを除外）
		var from = Math.Max(0, list.Count - 38);
		var index = 0;
		for (var i = from; i < list.Count; i++)
		{
			foreach (var button in list[i].Buttons)
			{
				if (!button.IsButton || button.Generation != generation)
					continue;
				rows.Add(new Dictionary<string, object>
				{
					["n"] = index++,
					["input"] = button.Inputs ?? "",
					["text"] = ButtonText(button),
					["color"] = ButtonColor(button),
					["line"] = i,
				});
			}
		}
		return rows;
	}

	static string ButtonText(ConsoleButtonString button)
	{
		var sb = new StringBuilder();
		foreach (var node in button.StrArray)
			sb.Append(node.Text);
		return sb.ToString().Trim();
	}

	static string ButtonColor(ConsoleButtonString button)
	{
		foreach (var node in button.StrArray)
			if (node is MinorShift.Emuera.UI.Game.AConsoleColoredPart cp)
				return Hex(cp.ColorValue);
		return Hex(Config.ForeColor);
	}

	string DoInput(string text)
	{
		var c = win.Console;
		if (c.IsInProcess)
			return "busy";
		// changedByMouse=true: 入力文字列をそのまま渡す（マクロ解析・1文字切り詰めを回避）
		c.PressEnterKey(false, text ?? "", true);
		return "sent";
	}

	string DoSkip()
	{
		var c = win.Console;
		if (c.IsInProcess)
			return "busy";
		c.PressEnterKey(true, "", true);
		return "sent";
	}

	/// <summary>
	/// 与调试窗口「变量监视」同一套求值路径：ExpressionParser + GlobalStatic.EMediator。
	/// 批量求值包在 saveCurrentState / loadPrevState 之间，避免污染运行中的状态。
	/// </summary>
	List<KeyValuePair<string, string>> EvalMany(string[] exprs)
	{
		var result = new List<KeyValuePair<string, string>>();
		var names = new List<string>();
		foreach (var e in exprs)
		{
			var n = (e ?? "").Trim();
			if (n.Length > 0)
				names.Add(n);
		}
		if (names.Count == 0)
		{
			result.Add(new KeyValuePair<string, string>("(empty)", "empty"));
			return result;
		}
		if (win.Console.IsInProcess)
		{
			foreach (var n in names)
				result.Add(new KeyValuePair<string, string>(n, "busy"));
			return result;
		}
		var proc = GlobalStatic.Process;
		var saved = false;
		win.Console.RunERBFromMemory = true;
		try
		{
			if (proc != null)
			{
				proc.saveCurrentState(false);
				saved = true;
			}
			foreach (var n in names)
				result.Add(new KeyValuePair<string, string>(n, EvalExpr(n)));
		}
		catch (Exception ex)
		{
			result.Add(new KeyValuePair<string, string>("(error)", ex.GetType().Name + ": " + ex.Message));
		}
		finally
		{
			win.Console.RunERBFromMemory = false;
			if (saved)
			{
				try
				{
					proc.clearMethodStack();
					proc.loadPrevState();
				}
				catch { }
			}
		}
		return result;
	}

	/// <summary>
	/// 微基准：同一表达式连算 n 次，返回单次均值（微秒）与总值。
	/// 用于量化 GET_NO / FINDELEMENT 这类 ERB 函数的单次开销。
	/// </summary>
	Dictionary<string, object> BenchEval(string expr, int times)
	{
		var proc = GlobalStatic.Process;
		var saved = false;
		var row = new Dictionary<string, object> { ["n"] = times };
		string value = "";
		var sw = new System.Diagnostics.Stopwatch();
		win.Console.RunERBFromMemory = true;
		try
		{
			if (proc != null)
			{
				proc.saveCurrentState(false);
				saved = true;
			}
			value = EvalExpr(expr);
			sw.Start();
			for (var i = 0; i < times; i++)
				EvalExpr(expr);
			sw.Stop();
		}
		catch (Exception ex)
		{
			row["error"] = ex.GetType().Name + ": " + ex.Message;
		}
		finally
		{
			win.Console.RunERBFromMemory = false;
			if (saved)
			{
				try
				{
					proc.clearMethodStack();
					proc.loadPrevState();
				}
				catch { }
			}
		}
		row["value"] = value;
		row["totalMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 3);
		row["perUs"] = times > 0 ? Math.Round(sw.Elapsed.TotalMilliseconds * 1000.0 / times, 2) : 0;
		return row;
	}

	string EvalExpr(string expr)
	{
		if (GlobalStatic.EMediator == null)
			return "no-mediator";
		try
		{
			var st = new CharStream(expr);
			var wc = LexicalAnalyzer.Analyse(st, LexEndWith.EoL, LexAnalyzeFlag.None);
			var term = ExpressionParser.ReduceExpressionTerm(wc, TermEndWith.EoL);
			if (term == null)
				return "ERR: parse failed";
			return term.GetValue(GlobalStatic.EMediator).ToString();
		}
		catch (CodeEE e)
		{
			return "ERR: " + e.Message;
		}
		catch (Exception e)
		{
			return "ERR: " + e.GetType().Name + ": " + e.Message;
		}
	}

	/// <summary>
	/// 走调试窗口（DebugDialog）同一条通道执行：表达式回显 + DebugCommand。</summary>
	string DoDebug(string com)
	{
		var c = win.Console;
		if (c.IsInProcess)
			return "busy";
		if (string.IsNullOrWhiteSpace(com))
			return "empty";
		string before;
		try { before = c.DebugConsoleLog ?? ""; }
		catch (Exception ex) { return "ERR: " + ex.GetType().Name + ": " + ex.Message; }
		try
		{
			c.DebugPrint(com);
			c.DebugNewLine();
			c.DebugCommand(com, false, true);
		}
		catch (Exception ex)
		{
			return "ERR: " + ex.GetType().Name + ": " + ex.Message;
		}
		// DebugPrint/DebugCommand 的输出受 Program.DebugMode 门控，普通启动拿不到日志
		if (!Program.DebugMode)
			return "(executed; 想看结果请用 eval)";
		var after = c.DebugConsoleLog ?? "";
		if (after.Length >= before.Length && after.StartsWith(before, StringComparison.Ordinal))
			after = after[before.Length..];
		after = after.Trim();
		return after.Length == 0 ? "(no output)" : after;
	}

	string DoKey(string name)
	{
		var c = win.Console;
		if (c.IsInProcess)
			return "busy";
		var key = name.ToLowerInvariant() switch
		{
			"enter" or "return" => Keys.Enter,
			"esc" or "escape" => Keys.Escape,
			"up" => Keys.Up,
			"down" => Keys.Down,
			"left" => Keys.Left,
			"right" => Keys.Right,
			"pgup" or "pageup" => Keys.PageUp,
			"pgdn" or "pagedown" => Keys.PageDown,
			"tab" => Keys.Tab,
			"space" => Keys.Space,
			"num0" => Keys.NumPad0,
			"num1" => Keys.NumPad1,
			"num2" => Keys.NumPad2,
			"num3" => Keys.NumPad3,
			"num4" => Keys.NumPad4,
			"num5" => Keys.NumPad5,
			"num6" => Keys.NumPad6,
			"num7" => Keys.NumPad7,
			"num8" => Keys.NumPad8,
			"num9" => Keys.NumPad9,
			_ => Keys.None,
		};
		if (key == Keys.None)
			return "unknown-key: " + name;
		c.PressPrimitiveKey(key, key, Keys.None);
		return "sent-primitive: " + key;
	}

	string Shot(string path)
	{
		var box = win.MainPicBox;
		var w = box.Width;
		var h = box.Height;
		if (string.IsNullOrWhiteSpace(path))
			path = Path.Combine(shotDir, "shot_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".png");
		else if (!Path.IsPathRooted(path))
			path = Path.Combine(dir, path);
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			using var bmp = new Bitmap(Math.Max(1, w), Math.Max(1, h), PixelFormat.Format32bppArgb);
			string note = null;
			using (var g = Graphics.FromImage(bmp))
			{
				g.SetClip(new Rectangle(0, 0, Math.Max(1, w), Math.Max(1, h)));
				note = "clip=" + g.ClipBounds;
				try
				{
					win.Console.OnPaint(g);
				}
				catch (Exception ex)
				{
					var trace = ex.ToString();
					if (trace.Length > 900)
						trace = trace[..900];
					note += " | paint: " + trace;
				}
			}
			bmp.Save(path, ImageFormat.Png);
			return path + " | " + note;
		}
		catch (Exception ex)
		{
			return $"ERROR {ex.GetType().Name}: {ex.Message} (w={w},h={h},path={path})";
		}
	}
}
