// ============================================================================
//  VwlrbLineRecorder  —  (Line Study)
//  Exports bars in VolWLinRegBandsV2 line coordinates and draws the channels
//  that the Python study finds back on the chart.
//
//  Workflow
//   1. Add to the ETH chart. When history finishes loading it writes
//      Documents\NinjaTrader 8\LineStudy\<Instrument>_<Period>_<Hours>_bars.csv:
//      one row per bar that has valid V2 lines (OHLCV + regression + SD as of
//      that bar — No Look-Ahead keeps these exactly what you saw at the time).
//   2. spike_channel.py (same folder) turns that into <...>_sc1/sc2/sc4_events.csv,
//      one per channel size.
//   3. Reload the chart (F5): the overlay draws the chosen channel size.
//  Detection lives in spike_channel.py only, so definitions can change without
//  recompiling; this file only exports and draws.
//  v0.6.0: the older value-range / swing-container views and their settings removed.
// ============================================================================

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;
using SharpDX;
using SharpDX.Direct2D1;
#endregion

namespace NinjaTrader.NinjaScript.Indicators.Evan
{
	[CategoryOrder("V2 Lines", 1)]
	[CategoryOrder("Export", 2)]
	[CategoryOrder("Channels", 3)]
	public class VwlrbLineRecorder : Indicator
	{
		public const string Version = "0.6.0";

		private const string TimeFormat = "yyyy-MM-dd HH:mm:ss";
		private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

		// Overlay colors, keyed by the "color" column spike_channel.py writes.
		private static readonly Dictionary<string, System.Windows.Media.Color> Palette = new Dictionary<string, System.Windows.Media.Color>
		{
			{ "break",    System.Windows.Media.Color.FromRgb(0xFF, 0xD7, 0x00) },	// spike that reached its goal
			{ "short",    System.Windows.Media.Color.FromRgb(0x9A, 0x9A, 0x9A) },	// spike that fell short
			{ "mid",      System.Windows.Media.Color.FromRgb(0xFF, 0x8C, 0xE6) },	// channel 50%
			{ "goal",     System.Windows.Media.Color.FromRgb(0xFF, 0xD7, 0x00) },
			{ "buyzone",  System.Windows.Media.Color.FromRgb(0x33, 0xCC, 0x66) },
			{ "sellzone", System.Windows.Media.Color.FromRgb(0xE0, 0x48, 0x48) },
			{ "week",     System.Windows.Media.Color.FromRgb(0xFF, 0xA5, 0x00) },	// channel edges
			{ "back",     System.Windows.Media.Color.FromRgb(0x18, 0x18, 0x18) },
			{ "text",     System.Windows.Media.Color.FromRgb(0xE6, 0xE6, 0xE6) }
		};

		private sealed class OverlayEvent
		{
			public char Kind;	// R = channel, M = 50% or goal line, S = spike tag
			public double Scale;
			public int Bar1;
			public int Bar2;
			public double Price;
			public double KLo;	// lines, in channels (1/8 sigma) from the regression line; a 50% can fall mid-channel
			public double KHi;
			public bool Above;
			public string ColorKey;
			public string Label;
		}

		private VolWLinRegBandsV2 v2;

		// Lines as of each bar (NaN where V2 has no valid value); the overlay draws from these.
		private double[] regs = new double[0];
		private double[] sds = new double[0];

		private StringBuilder exportRows;
		private int exportCount;
		private bool exported;
		private volatile string exportStatus = "export pending (waits for history to finish)";
		private volatile string eventsStatus = string.Empty;
		private volatile List<OverlayEvent> overlayEvents = new List<OverlayEvent>();

		private readonly Dictionary<string, SharpDX.Direct2D1.Brush> dxBrushes = new Dictionary<string, SharpDX.Direct2D1.Brush>();
		private readonly List<SharpDX.RectangleF> placedLabels = new List<SharpDX.RectangleF>();	// this frame's labels (render thread only)
		private SharpDX.DirectWrite.TextFormat textFormat;
		private float textFormatSize;
		private float dpiScale = 1f;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "v" + Version + " — Line study recorder: exports bars in VolWLinRegBandsV2 line coordinates and draws the study's events.";
				Name = "VwlrbLineRecorder";
				Calculate = Calculate.OnBarClose;
				IsOverlay = true;
				DisplayInDataBox = false;
				DrawOnPricePanel = true;
				PaintPriceMarkers = false;
				IsSuspendedWhileInactive = true;
				ScaleJustification = global::NinjaTrader.Gui.Chart.ScaleJustification.Right;

				// Must match the V2 on the chart, or the study measures different lines.
				LengthMode = VwlrbV2LengthUnit.CalendarDays;
				Length = 364;
				StdDevBands = VwlrbV2BandCount.Two;
				VolumeWeighted = true;
				NoLookAhead = true;

				ExportBars = true;
				ExtraTag = string.Empty;

				ShowOverlay = true;
				ChannelSize = VwlrbRecorderChannelSize.Small;
				ZoneOpacity = 18;
				ShowStatus = true;
				LabelFontSize = 14;
			}
			else if (State == State.DataLoaded)
			{
				v2 = VolWLinRegBandsV2(LengthMode, Length, StdDevBands, VolumeWeighted, NoLookAhead);
				regs = new double[0];
				sds = new double[0];
				EnsureSize(Bars.Count + 256);
				exportRows = ExportBars ? new StringBuilder(Bars.Count * 96) : null;
				exportCount = 0;
				exported = false;
				if (!ExportBars)
					exportStatus = "export off";
				LoadEvents();
			}
			else if (State == State.Realtime)
			{
				// History is complete: write it once. Realtime bars are not appended — reload (F5) to re-export.
				if (ExportBars && !exported)
					WriteExport();
			}
			else if (State == State.Terminated)
			{
				ChartControl chartControl = ChartControl;
				if (chartControl != null)
					chartControl.Dispatcher.InvokeAsync(() => { DisposeDx(); });	// on the UI thread, serialized with OnRender
				else
					DisposeDx();
			}
		}

		public override string DisplayName => State == State.SetDefaults ? Name : string.Empty;

		public override string ToString() => Name;

		public override void OnRenderTargetChanged()
		{
			DisposeDx();
		}

		#region Recording

		protected override void OnBarUpdate()
		{
			if (BarsInProgress != 0)
				return;

			EnsureSize(CurrentBar + 1);

			double reg = double.NaN;
			double sd = double.NaN;
			Series<double> regSeries = v2.LRValue;
			Series<double> sdSeries = v2.LRStdDev;
			if (regSeries.IsValidDataPoint(0) && sdSeries.IsValidDataPoint(0))
			{
				reg = regSeries[0];
				sd = sdSeries[0];
			}
			bool valid = !double.IsNaN(reg) && !double.IsNaN(sd) && !double.IsInfinity(reg) && sd > 0;
			regs[CurrentBar] = valid ? reg : double.NaN;
			sds[CurrentBar] = valid ? sd : double.NaN;

			if (valid && exportRows != null && State == State.Historical)
			{
				exportRows.Append(Time[0].ToString(TimeFormat, Inv)).Append(',')
					.Append(Open[0].ToString("R", Inv)).Append(',')
					.Append(High[0].ToString("R", Inv)).Append(',')
					.Append(Low[0].ToString("R", Inv)).Append(',')
					.Append(Close[0].ToString("R", Inv)).Append(',')
					.Append(Volume[0].ToString("R", Inv)).Append(',')
					.Append(reg.ToString("R", Inv)).Append(',')
					.Append(sd.ToString("R", Inv)).Append(',')
					.Append(Bars.IsFirstBarOfSession ? '1' : '0').Append('\n');
				exportCount++;
			}
		}

		private void EnsureSize(int size)
		{
			if (regs.Length >= size)
				return;
			int n = Math.Max(size, regs.Length * 2);
			var r = new double[n];
			var s = new double[n];
			for (int i = 0; i < n; i++)
			{
				r[i] = i < regs.Length ? regs[i] : double.NaN;
				s[i] = i < sds.Length ? sds[i] : double.NaN;
			}
			sds = s;
			regs = r;
		}

		private void WriteExport()
		{
			exported = true;
			try
			{
				Directory.CreateDirectory(StudyFolder);
				string barsPath = Path.Combine(StudyFolder, BaseName + "_bars.csv");
				File.WriteAllText(barsPath, "time,open,high,low,close,volume,reg,sd,session_start\n" + exportRows, new UTF8Encoding(false));

				var meta = new StringBuilder();
				meta.Append("recorder_version=").Append(Version).Append('\n');
				meta.Append("exported=").Append(DateTime.Now.ToString(TimeFormat, Inv)).Append('\n');
				meta.Append("instrument=").Append(Instrument.FullName).Append('\n');
				meta.Append("tick_size=").Append(Instrument.MasterInstrument.TickSize.ToString("R", Inv)).Append('\n');
				meta.Append("period=").Append(BarsPeriod.Value).Append(' ').Append(BarsPeriod.BarsPeriodType).Append('\n');
				meta.Append("trading_hours=").Append(Bars.TradingHours != null ? Bars.TradingHours.Name : string.Empty).Append('\n');
				meta.Append("v2=").Append(LengthMode).Append(' ').Append(Length).Append(", bands ").Append(StdDevBands)
					.Append(", volume weighted ").Append(VolumeWeighted).Append(", no look-ahead ").Append(NoLookAhead).Append('\n');
				meta.Append("bars=").Append(exportCount).Append('\n');
				File.WriteAllText(Path.Combine(StudyFolder, BaseName + "_meta.txt"), meta.ToString(), new UTF8Encoding(false));

				exportStatus = string.Format(Inv, "exported {0:N0} bars", exportCount);
			}
			catch (Exception ex)
			{
				exportStatus = "export failed: " + ex.Message;
				Print("VwlrbLineRecorder export failed: " + ex);
			}
			exportRows = null;
		}

		private string StudyFolder
		{
			get { return Path.Combine(NinjaTrader.Core.Globals.UserDataDir, "LineStudy"); }
		}

		private string HoursTag
		{
			get
			{
				string hours = Bars.TradingHours != null ? Bars.TradingHours.Name : string.Empty;
				if (hours.IndexOf("ETH", StringComparison.OrdinalIgnoreCase) >= 0)
					return "ETH";
				if (hours.IndexOf("RTH", StringComparison.OrdinalIgnoreCase) >= 0)
					return "RTH";
				return string.IsNullOrWhiteSpace(hours) ? "NoHours" : hours.Replace(' ', '-');
			}
		}

		private string BaseName
		{
			get
			{
				// The session template goes in the name automatically, so RTH and ETH exports can never be confused.
				string name = Instrument.MasterInstrument.Name + "_" + BarsPeriod.Value + BarsPeriod.BarsPeriodType + "_" + HoursTag;
				if (!string.IsNullOrWhiteSpace(ExtraTag))
					name += "_" + ExtraTag.Trim();
				foreach (char c in Path.GetInvalidFileNameChars())
					name = name.Replace(c, '_');
				return name;
			}
		}

		#endregion

		#region Events file

		// Columns: kind,scale,t1,t2,price,klo,khi,pos,color,label  (label is last and may hold commas)
		private void LoadEvents()
		{
			var list = new List<OverlayEvent>();
			string tag = ChannelSize == VwlrbRecorderChannelSize.Small ? "sc1" : ChannelSize == VwlrbRecorderChannelSize.Medium ? "sc2" : "sc4";
			string path = Path.Combine(StudyFolder, BaseName + "_" + tag + "_events.csv");
			if (!File.Exists(path))
			{
				overlayEvents = list;
				eventsStatus = "no channels file yet (run spike_channel.py, then F5)";
				return;
			}

			int skipped = 0;
			try
			{
				string[] lines = File.ReadAllLines(path, Encoding.UTF8);
				for (int n = 1; n < lines.Length; n++)
				{
					string[] f = lines[n].Split(new[] { ',' }, 10);
					if (f.Length < 10)
						continue;

					var ev = new OverlayEvent
					{
						Kind = f[0].Length > 0 ? f[0][0] : 'P',
						Scale = double.Parse(f[1], Inv),
						Bar1 = FindBar(f[2]),
						Price = f[4].Length > 0 ? double.Parse(f[4], Inv) : double.NaN,
						KLo = f[5].Length > 0 ? double.Parse(f[5], Inv) : 0,
						KHi = f[6].Length > 0 ? double.Parse(f[6], Inv) : 0,
						Above = f[7] == "A",
						ColorKey = f[8],
						Label = f[9]
					};
					// Only spans (channels, 50% and goal lines) have an end time; tags sit on one bar.
					ev.Bar2 = ev.Kind == 'M' || ev.Kind == 'R' ? FindBar(f[3]) : ev.Bar1;
					if (ev.Bar1 < 0 || ev.Bar2 < 0)
					{
						skipped++;
						continue;
					}
					list.Add(ev);
				}
				eventsStatus = string.Format(Inv, "{0:N0} events loaded", list.Count)
					+ (skipped > 0 ? string.Format(Inv, ", {0:N0} not on this chart", skipped) : string.Empty);
			}
			catch (Exception ex)
			{
				eventsStatus = "events file unreadable: " + ex.Message;
				Print("VwlrbLineRecorder events load failed: " + ex);
			}
			overlayEvents = list;
		}

		// Exact time match only; anything else means the events came from different bars.
		private int FindBar(string text)
		{
			DateTime t;
			if (!DateTime.TryParseExact(text, TimeFormat, Inv, DateTimeStyles.None, out t))
				return -1;
			int idx = Bars.GetBar(t);
			return idx >= 0 && idx < Bars.Count && Bars.GetTime(idx) == t ? idx : -1;
		}

		#endregion

		#region Rendering

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			if (RenderTarget == null || ChartBars == null || Bars == null)
				return;

			PresentationSource source = PresentationSource.FromVisual(chartControl);
			dpiScale = source != null && source.CompositionTarget != null
				? (float)source.CompositionTarget.TransformToDevice.M22
				: 1f;

			SharpDX.Direct2D1.AntialiasMode oldMode = RenderTarget.AntialiasMode;
			RenderTarget.AntialiasMode = SharpDX.Direct2D1.AntialiasMode.PerPrimitive;
			try
			{
				if (ShowStatus)
					DrawStatus();

				int from = ChartBars.FromIndex;
				int to = ChartBars.ToIndex;
				if (!ShowOverlay || from < 0 || to < from)
					return;

				List<OverlayEvent> evs = overlayEvents;
				placedLabels.Clear();
				double[] r = regs;
				double[] s = sds;

				// Channel edges with the lower third (buy) and upper third (sell) shaded, the 50% and
				// goal lines, and one tag per spike.
				foreach (OverlayEvent ev in evs)
					if (ev.Kind == 'R' && ev.Bar2 >= from && ev.Bar1 <= to && ev.KHi > ev.KLo)
					{
						double third = (ev.KHi - ev.KLo) / 3.0;
						FillBand(chartControl, chartScale, r, s, from, to, ev.Bar1, ev.Bar2, ev.KLo, ev.KLo + third, GetBrush("buyzone", ZoneOpacity / 100f));
						FillBand(chartControl, chartScale, r, s, from, to, ev.Bar1, ev.Bar2, ev.KHi - third, ev.KHi, GetBrush("sellzone", ZoneOpacity / 100f));
						DrawChannelEdges(chartControl, chartScale, ev, r, s, from, to);
					}
				foreach (OverlayEvent ev in evs)
					if (ev.Kind == 'M' && ev.Bar2 >= from && ev.Bar1 <= to)
						DrawMidpoint(chartControl, chartScale, ev, r, s, from, to);
				foreach (OverlayEvent ev in evs)
					if (ev.Kind == 'S' && ev.Bar1 >= from && ev.Bar1 <= to)
						DrawLabel(chartControl, chartScale, ev, 0);
			}
			finally
			{
				RenderTarget.AntialiasMode = oldMode;
			}
		}

		// A channel's two edge lines, following the sloped lines bar by bar.
		private void DrawChannelEdges(ChartControl chartControl, ChartScale chartScale, OverlayEvent ev, double[] r, double[] s, int from, int to)
		{
			int a = Math.Max(ev.Bar1, Math.Max(0, from - 1));
			int b = Math.Min(Math.Min(ev.Bar2, to), Math.Min(r.Length, s.Length) - 1);
			float width = 2.5f * dpiScale;
			SharpDX.Direct2D1.Brush brush = GetBrush(ev.ColorKey, 0.85f);
			Vector2? prevLo = null;
			Vector2? prevHi = null;
			for (int i = a; i <= b; i++)
			{
				if (double.IsNaN(r[i]) || double.IsNaN(s[i]))
				{
					prevLo = prevHi = null;
					continue;
				}
				float x = chartControl.GetXByBarIndex(ChartBars, i);
				double ch = s[i] / 8.0;
				var lo = new Vector2(x, chartScale.GetYByValue(r[i] + ev.KLo * ch));
				var hi = new Vector2(x, chartScale.GetYByValue(r[i] + ev.KHi * ch));
				if (prevLo.HasValue)
				{
					RenderTarget.DrawLine(prevLo.Value, lo, brush, width);
					RenderTarget.DrawLine(prevHi.Value, hi, brush, width);
				}
				prevLo = lo;
				prevHi = hi;
			}
		}

		// Fills between two (possibly fractional) line positions, following the sloped lines bar by bar.
		private void FillBand(ChartControl chartControl, ChartScale chartScale, double[] r, double[] s, int from, int to,
			int bar1, int bar2, double kLo, double kHi, SharpDX.Direct2D1.Brush brush)
		{
			int a = Math.Max(bar1, Math.Max(0, from - 1));
			int b = Math.Min(Math.Min(bar2, to), Math.Min(r.Length, s.Length) - 1);
			var top = new List<Vector2>();
			var bottom = new List<Vector2>();
			for (int i = a; i <= b; i++)
			{
				if (double.IsNaN(r[i]) || double.IsNaN(s[i]))
					continue;
				float x = chartControl.GetXByBarIndex(ChartBars, i);
				double ch = s[i] / 8.0;
				top.Add(new Vector2(x, chartScale.GetYByValue(r[i] + kHi * ch)));
				bottom.Add(new Vector2(x, chartScale.GetYByValue(r[i] + kLo * ch)));
			}
			if (top.Count < 2)
				return;
			using (var geo = new SharpDX.Direct2D1.PathGeometry(NinjaTrader.Core.Globals.D2DFactory))
			{
				using (SharpDX.Direct2D1.GeometrySink sink = geo.Open())
				{
					sink.BeginFigure(top[0], FigureBegin.Filled);
					for (int i = 1; i < top.Count; i++)
						sink.AddLine(top[i]);
					for (int i = bottom.Count - 1; i >= 0; i--)
						sink.AddLine(bottom[i]);
					sink.EndFigure(FigureEnd.Closed);
					sink.Close();
				}
				RenderTarget.FillGeometry(geo, brush);
			}
		}

		// A 50% or goal line (dashed), following the sloped lines, labelled at its start.
		private void DrawMidpoint(ChartControl chartControl, ChartScale chartScale, OverlayEvent ev, double[] r, double[] s, int from, int to)
		{
			int a = Math.Max(ev.Bar1, Math.Max(0, from - 1));
			int b = Math.Min(Math.Min(ev.Bar2, to), Math.Min(r.Length, s.Length) - 1);
			SharpDX.Direct2D1.Brush brush = GetBrush(ev.ColorKey, 0.9f);
			float width = 2f * dpiScale;
			Vector2? prev = null;
			for (int i = a; i <= b; i++)
			{
				if (double.IsNaN(r[i]) || double.IsNaN(s[i]))
				{
					prev = null;
					continue;
				}
				var pt = new Vector2(chartControl.GetXByBarIndex(ChartBars, i), chartScale.GetYByValue(r[i] + ev.KLo * s[i] / 8.0));
				if (prev.HasValue && (i % 2 == 0))	// every other segment: a dashed look without a stroke style
					RenderTarget.DrawLine(prev.Value, pt, brush, width);
				prev = pt;
			}

			if (ev.Bar1 < from || ev.Bar1 >= r.Length || double.IsNaN(r[ev.Bar1]) || string.IsNullOrEmpty(ev.Label))
				return;
			float x = chartControl.GetXByBarIndex(ChartBars, ev.Bar1);
			float y = chartScale.GetYByValue(r[ev.Bar1] + ev.KLo * s[ev.Bar1] / 8.0);
			using (var layout = new SharpDX.DirectWrite.TextLayout(NinjaTrader.Core.Globals.DirectWriteFactory, ev.Label, GetTextFormat(), 600f, 100f))
			{
				float h = layout.Metrics.Height;
				var rect = new SharpDX.RectangleF(x + 2f, y - h - 2f, layout.Metrics.Width + 4f, h + 2f);
				placedLabels.Add(rect);
				RenderTarget.FillRectangle(rect, GetBrush("back", 0.75f));
				RenderTarget.DrawTextLayout(new Vector2(x + 4f, y - h - 1f), layout, brush);
			}
		}

		private bool OverlapsPlaced(SharpDX.RectangleF rect)
		{
			foreach (SharpDX.RectangleF p in placedLabels)
				if (rect.Left < p.Right && p.Left < rect.Right && rect.Top < p.Bottom && p.Top < rect.Bottom)
					return true;
			return false;
		}

		private void DrawLabel(ChartControl chartControl, ChartScale chartScale, OverlayEvent ev, int row)
		{
			if (double.IsNaN(ev.Price))
				return;
			float x = chartControl.GetXByBarIndex(ChartBars, ev.Bar1);
			float y = chartScale.GetYByValue(ev.Price);
			SharpDX.Direct2D1.Brush brush = GetBrush(ev.ColorKey, 1f);

			float dot = 2.5f * dpiScale;
			RenderTarget.FillEllipse(new SharpDX.Direct2D1.Ellipse(new Vector2(x, y), dot, dot), brush);

			if (string.IsNullOrEmpty(ev.Label))
				return;
			using (var layout = new SharpDX.DirectWrite.TextLayout(NinjaTrader.Core.Globals.DirectWriteFactory, ev.Label, GetTextFormat(), 600f, 100f))
			{
				float w = layout.Metrics.Width;
				float h = layout.Metrics.Height;
				// Keep the label inside the panel near the left and right edges.
				float minX = ChartPanel.X + w / 2f + 4f;
				float maxX = ChartPanel.X + ChartPanel.W - w / 2f - 4f;
				if (maxX > minX)
					x = Math.Max(minX, Math.Min(maxX, x));
				SharpDX.RectangleF rect;
				float top;
				// Step outward (away from the bar) until the label clears every label already drawn this frame.
				for (int tries = 0; ; tries++, row++)
				{
					float pad = 4f * dpiScale + row * (h + 3f * dpiScale);
					top = ev.Above ? y - h - pad : y + pad;
					rect = new SharpDX.RectangleF(x - w / 2f - 2f, top - 1f, w + 4f, h + 2f);
					if (tries >= 8 || !OverlapsPlaced(rect))
						break;
				}
				placedLabels.Add(rect);
				RenderTarget.FillRectangle(rect, GetBrush("back", 0.75f));
				RenderTarget.DrawTextLayout(new Vector2(x - w / 2f, top), layout, brush);
			}
		}

		private void DrawStatus()
		{
			string text = "Line Recorder v" + Version + "  ·  " + ChannelSize + " channels"
				+ "  ·  " + exportStatus + "  ·  " + eventsStatus;
			using (var layout = new SharpDX.DirectWrite.TextLayout(NinjaTrader.Core.Globals.DirectWriteFactory, text, GetTextFormat(), Math.Max(100f, ChartPanel.W - 40f), 200f))
			{
				// Bottom-left, clear of NinjaTrader's chart label in the top-left corner.
				float h = layout.Metrics.Height + 8f;
				var rect = new SharpDX.RectangleF(ChartPanel.X + 8f, ChartPanel.Y + ChartPanel.H - h - 30f * dpiScale, layout.Metrics.Width + 12f, h);
				RenderTarget.FillRectangle(rect, GetBrush("back", 0.85f));
				RenderTarget.DrawTextLayout(new Vector2(rect.X + 6f, rect.Y + 4f), layout, GetBrush("text", 1f));
			}
		}

		// One cached DX brush per color key; opacity is set on each use.
		private SharpDX.Direct2D1.Brush GetBrush(string key, float opacity)
		{
			SharpDX.Direct2D1.Brush brush;
			if (!dxBrushes.TryGetValue(key ?? string.Empty, out brush))
			{
				System.Windows.Media.Color color;
				if (key == null || !Palette.TryGetValue(key, out color))
					color = Palette["short"];
				var wpf = new System.Windows.Media.SolidColorBrush(color);
				wpf.Freeze();
				brush = wpf.ToDxBrush(RenderTarget);
				dxBrushes[key ?? string.Empty] = brush;
			}
			brush.Opacity = Math.Max(0f, Math.Min(1f, opacity));
			return brush;
		}

		private SharpDX.DirectWrite.TextFormat GetTextFormat()
		{
			float size = LabelFontSize * dpiScale;
			if (textFormat == null || textFormatSize != size)
			{
				if (textFormat != null)
					textFormat.Dispose();
				textFormat = new SharpDX.DirectWrite.TextFormat(NinjaTrader.Core.Globals.DirectWriteFactory, "Segoe UI",
					SharpDX.DirectWrite.FontWeight.SemiBold, SharpDX.DirectWrite.FontStyle.Normal, size);
				textFormatSize = size;
			}
			return textFormat;
		}

		private void DisposeDx()
		{
			foreach (SharpDX.Direct2D1.Brush brush in dxBrushes.Values)
				if (brush != null)
					brush.Dispose();
			dxBrushes.Clear();
			if (textFormat != null)
			{
				textFormat.Dispose();
				textFormat = null;
			}
		}

		#endregion

		#region Properties

		[Display(Name = "Length Mode", Description = "Must match the VolWLinRegBandsV2 on the chart.", Order = 1, GroupName = "V2 Lines")]
		public VwlrbV2LengthUnit LengthMode { get; set; }

		[Range(1, 99999)]
		[Display(Name = "Length", Description = "Must match the VolWLinRegBandsV2 on the chart.", Order = 2, GroupName = "V2 Lines")]
		public int Length { get; set; }

		[Display(Name = "SD Bands", Order = 3, GroupName = "V2 Lines")]
		public VwlrbV2BandCount StdDevBands { get; set; }

		[Display(Name = "Volume Weighted", Order = 4, GroupName = "V2 Lines")]
		public bool VolumeWeighted { get; set; }

		[Display(Name = "No Look-Ahead", Description = "Keep ON: each bar's lines are what you saw at that bar.", Order = 5, GroupName = "V2 Lines")]
		public bool NoLookAhead { get; set; }

		[Display(Name = "Export Bars", Description = "Write the bars file to Documents\\NinjaTrader 8\\LineStudy once history has loaded.", Order = 1, GroupName = "Export")]
		public bool ExportBars { get; set; }

		[Display(Name = "Extra File Tag", Description = "Optional. The trading hours (ETH/RTH) are already added to the file names automatically.", Order = 2, GroupName = "Export")]
		public string ExtraTag { get; set; }

		[Display(Name = "Show Channels", Order = 1, GroupName = "Channels")]
		public bool ShowOverlay { get; set; }

		[Display(Name = "Channel Size", Description = "Which size of channel to draw. Small = pushes of 1+ line, Medium = 2+, Large = 4+.", Order = 2, GroupName = "Channels")]
		public VwlrbRecorderChannelSize ChannelSize { get; set; }

		[Range(0, 100)]
		[Display(Name = "Buy/Sell Third Opacity %", Description = "Shading of the channel's lower third (buy, green) and upper third (sell, red).", Order = 3, GroupName = "Channels")]
		public int ZoneOpacity { get; set; }

		[Range(6, 30)]
		[Display(Name = "Label Font Size", Order = 4, GroupName = "Channels")]
		public int LabelFontSize { get; set; }

		[Display(Name = "Show Status", Order = 5, GroupName = "Channels")]
		public bool ShowStatus { get; set; }

		#endregion
	}
}

// Prefixed and in the parent namespace, as NinjaTrader requires for property enums.
namespace NinjaTrader.NinjaScript.Indicators
{
	public enum VwlrbRecorderChannelSize
	{
		Small = 0,
		Medium = 1,
		Large = 2
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.VwlrbLineRecorder[] cacheVwlrbLineRecorder;
		public Evan.VwlrbLineRecorder VwlrbLineRecorder()
		{
			return VwlrbLineRecorder(Input);
		}

		public Evan.VwlrbLineRecorder VwlrbLineRecorder(ISeries<double> input)
		{
			if (cacheVwlrbLineRecorder != null)
				for (int idx = 0; idx < cacheVwlrbLineRecorder.Length; idx++)
					if (cacheVwlrbLineRecorder[idx] != null &&  cacheVwlrbLineRecorder[idx].EqualsInput(input))
						return cacheVwlrbLineRecorder[idx];
			return CacheIndicator<Evan.VwlrbLineRecorder>(new Evan.VwlrbLineRecorder(), input, ref cacheVwlrbLineRecorder);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.VwlrbLineRecorder VwlrbLineRecorder()
		{
			return indicator.VwlrbLineRecorder(Input);
		}

		public Indicators.Evan.VwlrbLineRecorder VwlrbLineRecorder(ISeries<double> input )
		{
			return indicator.VwlrbLineRecorder(input);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.VwlrbLineRecorder VwlrbLineRecorder()
		{
			return indicator.VwlrbLineRecorder(Input);
		}

		public Indicators.Evan.VwlrbLineRecorder VwlrbLineRecorder(ISeries<double> input )
		{
			return indicator.VwlrbLineRecorder(input);
		}
	}
}

#endregion
