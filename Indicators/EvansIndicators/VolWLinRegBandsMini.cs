// ============================================================================
//  VolWLinRegBandsMini  —  v1.0.0  (2026-11-06)
//  The VolWLinRegBandsV2 engine cut down for fast charts (tick / second / small
//  minute bars). Same sliding weighted least-squares window, same no-look-ahead
//  rule (each bar's lines are sized only from the bars up to it, so a closed
//  bar's lines never move), same price-scale markers. Everything else is gone.
//
//  What it is
//   - Length is always in bars (default 20). Volume weighting is always on, for
//     both the fitted line and the band width (volume-weighted residuals).
//   - Lines: the regression and whole σ only: +1σ, +2σ, +3σ, −1σ, −2σ, −3σ.
//     Each of the seven lines has its own on/off, color, width, dash, opacity.
//   - ATR bands (on/off): a center line ± multiples of ATR, drawn on the same
//     panel beneath the σ lines. Center = the regression line (default) or a
//     volume-weighted moving average over Length bars; with the regression as
//     center the "middle" line is the regression itself and is not drawn twice.
//     ATR = average true range over AtrPeriod bars, volume-weighted by default
//     (Σ TR·V / Σ V); unweighted = plain average of TR. Three bands with their
//     own multipliers (1, 2, 3 ATR), each with its own on/off and style, the
//     same style above and below.
//   - Price-scale markers for every visible line (one hidden plot per line).
//   - Public series for strategies: LRValue, LRStdDev, LRZScore, AtrValue,
//     AtrCenter, GetBand(mult, barsAgo), GetAtrBand(mult, barsAgo).
//
//  Not here (see V2): calendar-day / session lengths, fraction lines, candle
//  coloring, click alerts, highlighting, the length box, projection, fills.
//
//  v1.0.0 2026-11-06 first version.
// ============================================================================

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;
using SharpDX;
using SharpDX.Direct2D1;
#endregion

namespace NinjaTrader.NinjaScript.Indicators.Evan
{
	[CategoryOrder("Regression", 1)]
	[CategoryOrder("ATR Bands", 2)]
	[CategoryOrder("Show Lines", 3)]
	[CategoryOrder("Line Styles", 4)]
	public class VolWLinRegBandsMini : Indicator
	{
		public const string Version = "1.0.1";

		// Marker plots keep this many recent bars (matches MaximumBarsLookBack.TwoHundredFiftySix).
		private const int MarkerPlotBars = 256;

		#region Line table

		// Style ids — index into the DX brush / stroke-style caches and the style switch.
		private const int LineReg = 0;
		private const int LineUp1 = 1;
		private const int LineUp2 = 2;
		private const int LineUp3 = 3;
		private const int LineDn1 = 4;
		private const int LineDn2 = 5;
		private const int LineDn3 = 6;
		private const int LineAtrMid = 7;
		private const int LineAtr1 = 8;
		private const int LineAtr2 = 9;
		private const int LineAtr3 = 10;
		private const int LineStyleCount = 11;

		private enum LineKind { Sigma, AtrCenter, Atr }

		private sealed class LineRef
		{
			public LineKind Kind;
			public double Mult;		// σ or ATR multiple (sign included); 0 for the regression / ATR center
			public int StyleId;
			public string Name;		// plot name (Data Box / marker)
		}

		// One line's drawing style, assembled from the flat color / width / dash / opacity settings.
		private struct LineStyle
		{
			public System.Windows.Media.Brush Brush;
			public int Width;
			public DashStyleHelper Dash;
			public int Opacity;
		}

		#endregion

		#region Regression engine (from VolWLinRegBandsV2)

		// Sliding weighted least-squares over a [Start, End] bar window. x is the absolute bar
		// index minus an anchor, y is price minus an anchor — centering keeps the sums small so
		// the SSE doesn't lose precision. Bars are added/removed at either end in O(1). With a
		// 20-bar window a rebuild is trivial, so the window re-anchors often (every ~2000 bars)
		// to keep y - anchorY small as price drifts.
		private sealed class RegressionWindow
		{
			private const int MaxIncrementalStep = 256;
			private const int MaxOpsBeforeReanchor = 4096;

			private readonly Func<int, double> yAt;
			private readonly Func<int, double> wAt;

			public bool Ready;
			public int Start = -1;
			public int End = -1;

			private double anchorX;
			private double anchorY;
			private double formY;
			private double formW;
			private int ops;

			private double n, sx, sxx, sy, syy, sxy;
			private double sw, swx, swxx, swy, swyy, swxy;

			public RegressionWindow(Func<int, double> yAt, Func<int, double> wAt)
			{
				this.yAt = yAt;
				this.wAt = wAt;
			}

			public void Invalidate()
			{
				Ready = false;
			}

			public void Advance(int cur, int length, double y, double w)
			{
				int newStart = cur - length + 1;
				if (!Ready || cur < End || cur - End > MaxIncrementalStep
					|| Math.Abs(newStart - Start) > MaxIncrementalStep || ops > MaxOpsBeforeReanchor)
				{
					Rebuild(newStart, cur, y, w);
					return;
				}

				if (cur > End)
				{
					// The previously forming bar is now closed: swap its last-seen contribution
					// for its final value/volume (volume-only ticks never fire OnBarUpdate).
					double fy = yAt(End);
					double fw = wAt(End);
					if (fy != formY || fw != formW)
					{
						Apply(End, formY, formW, -1.0);
						Apply(End, fy, fw, 1.0);
					}
					for (int i = End + 1; i < cur; i++)
						Apply(i, yAt(i), wAt(i), 1.0);
					Apply(cur, y, w, 1.0);
					End = cur;
					formY = y;
					formW = w;
				}
				else if (y != formY || w != formW)
				{
					// Same bar, new tick
					Apply(cur, formY, formW, -1.0);
					Apply(cur, y, w, 1.0);
					formY = y;
					formW = w;
				}

				while (Start < newStart)
				{
					Apply(Start, yAt(Start), wAt(Start), -1.0);
					Start++;
				}
				while (Start > newStart)
				{
					Start--;
					Apply(Start, yAt(Start), wAt(Start), 1.0);
				}
			}

			private void Rebuild(int start, int end, double y, double w)
			{
				n = sx = sxx = sy = syy = sxy = 0.0;
				sw = swx = swxx = swy = swyy = swxy = 0.0;
				anchorX = Math.Floor((start + end) / 2.0);
				anchorY = y;
				for (int i = start; i < end; i++)
					Apply(i, yAt(i), wAt(i), 1.0);
				Apply(end, y, w, 1.0);
				Start = start;
				End = end;
				formY = y;
				formW = w;
				ops = 0;
				Ready = true;
			}

			private void Apply(int idx, double y, double w, double sign)
			{
				double x = idx - anchorX;
				double dy = y - anchorY;
				n += sign;
				sx += sign * x;
				sxx += sign * x * x;
				sy += sign * dy;
				syy += sign * dy * dy;
				sxy += sign * x * dy;
				double ws = sign * w;
				sw += ws;
				swx += ws * x;
				swxx += ws * x * x;
				swy += ws * dy;
				swyy += ws * dy * dy;
				swxy += ws * x * dy;
				ops++;
			}

			// Volume-weighted fit and volume-weighted residual SD. Falls back to the unweighted
			// fit when the weights collapse (e.g. a window of zero-volume bars).
			public bool Compute(int cur, out double reg, out double sd, out double slope)
			{
				reg = sd = slope = double.NaN;
				if (!Ready || n < 2.0)
					return false;

				double a, b;
				double denW = sw * swxx - swx * swx;
				bool useW = sw > 0.0 && denW > 1e-9 * sw * swxx;
				if (useW)
				{
					b = (sw * swxy - swx * swy) / denW;
					a = (swy - b * swx) / sw;
				}
				else
				{
					double den = n * sxx - sx * sx;
					b = den > 1e-9 * n * sxx ? (n * sxy - sx * sy) / den : 0.0;
					a = (sy - b * sx) / n;
				}

				reg = a + b * (cur - anchorX) + anchorY;
				slope = b;

				double sse, wsum;
				if (useW)
				{
					sse = swyy - 2.0 * a * swy - 2.0 * b * swxy + a * a * sw + 2.0 * a * b * swx + b * b * swxx;
					wsum = sw;
				}
				else
				{
					sse = syy - 2.0 * a * sy - 2.0 * b * sxy + a * a * n + 2.0 * a * b * sx + b * b * sxx;
					wsum = n;
				}
				sd = sse > 0.0 ? Math.Sqrt(sse / wsum) : 0.0;
				return true;
			}
		}

		#endregion

		#region Private fields

		// Render buffers. Only the data thread writes; growth swaps in a new object so
		// OnRender (UI thread) always works on a consistent snapshot.
		private sealed class SeriesBuffer
		{
			public double[] Reg;
			public double[] Std;
			public double[] Atr;
			public double[] Center;	// ATR band center (= Reg when the center is the regression)
			public int Size;
		}
		private volatile SeriesBuffer buffer;

		private RegressionWindow window;
		private int lastWrittenBar = -1;

		// Render resources (render-target bound brushes; factory-bound stroke styles)
		private readonly SharpDX.Direct2D1.Brush[] dxLineBrushes = new SharpDX.Direct2D1.Brush[LineStyleCount];
		private readonly StrokeStyle[] strokeStyles = new StrokeStyle[LineStyleCount];
		private readonly DashStyleHelper[] strokeStyleKeys = new DashStyleHelper[LineStyleCount];
		private readonly bool[] strokeStyleBuilt = new bool[LineStyleCount];

		// Per-frame x of each visible bar
		private float[] xsCache = new float[0];

		// Full-history outputs for strategies (plots only keep recent bars)
		private Series<double> regSeries;
		private Series<double> stdDevSeries;
		private Series<double> zScoreSeries;
		private Series<double> atrSeries;
		private Series<double> atrCenterSeries;

		// One plot per visible line, created in State.Configure. Plots exist only so
		// NinjaTrader paints native price markers for each line; they're never drawn as
		// lines. plotLines[p] -> Values[Values.Length - plotLines.Count + p].
		private readonly List<LineRef> plotLines = new List<LineRef>();
		private int firstLinePlot;

		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "v" + Version + " — Volume-weighted linear regression over N bars with whole-σ bands and optional ATR bands, for fast charts.";
				Name = "VolWLinRegBandsMini";
				Calculate = Calculate.OnPriceChange;
				IsOverlay = true;
				DisplayInDataBox = false;
				DrawOnPricePanel = true;
				PaintPriceMarkers = true;	// native price-scale marker for every visible line
				ScaleJustification = global::NinjaTrader.Gui.Chart.ScaleJustification.Right;
				IsAutoScale = false;
				// Applies to the marker plots only (they need just the latest bars). The
				// strategy-facing series are created explicitly with infinite lookback.
				MaximumBarsLookBack = MaximumBarsLookBack.TwoHundredFiftySix;
				// No plots here — one per visible line is added in State.Configure.

				// Regression
				Length = 20;

				// ATR bands
				ShowAtrBands = true;
				AtrPeriod = 20;
				AtrVolumeWeighted = true;
				AtrCenterMode = VwlrbMiniAtrCenter.Regression;
				AtrMult1 = 1.0;
				AtrMult2 = 2.0;
				AtrMult3 = 3.0;

				// Show lines
				RegressionLineVisible = true;
				Up1Visible = true;
				Up2Visible = true;
				Up3Visible = true;
				Dn1Visible = true;
				Dn2Visible = true;
				Dn3Visible = true;
				AtrMidVisible = true;
				Atr1Visible = true;
				Atr2Visible = true;
				Atr3Visible = false;

				// Line styles. σ lines: magenta regression, cyan bands fading outward
				// (dashed and dotted lines draw at least 2 px wide, so opacity does the fading).
				// ATR lines: orange, fading outward, beneath the σ lines.
				RegressionColor = System.Windows.Media.Brushes.Magenta;
				RegressionWidth = 2;
				RegressionDash = DashStyleHelper.Solid;
				RegressionOpacity = 100;

				Up1Color = FrozenBrush(0x00, 0xE5, 0xFF); Up1Width = 1; Up1Dash = DashStyleHelper.Solid; Up1Opacity = 80;
				Up2Color = FrozenBrush(0x00, 0xE5, 0xFF); Up2Width = 1; Up2Dash = DashStyleHelper.Dash;  Up2Opacity = 55;
				Up3Color = FrozenBrush(0x00, 0xE5, 0xFF); Up3Width = 1; Up3Dash = DashStyleHelper.Dot;   Up3Opacity = 40;
				Dn1Color = FrozenBrush(0x00, 0xE5, 0xFF); Dn1Width = 1; Dn1Dash = DashStyleHelper.Solid; Dn1Opacity = 80;
				Dn2Color = FrozenBrush(0x00, 0xE5, 0xFF); Dn2Width = 1; Dn2Dash = DashStyleHelper.Dash;  Dn2Opacity = 55;
				Dn3Color = FrozenBrush(0x00, 0xE5, 0xFF); Dn3Width = 1; Dn3Dash = DashStyleHelper.Dot;   Dn3Opacity = 40;

				AtrMidColor = FrozenBrush(0xFF, 0xA5, 0x00); AtrMidWidth = 1; AtrMidDash = DashStyleHelper.DashDot; AtrMidOpacity = 70;
				Atr1Color = FrozenBrush(0xFF, 0xA5, 0x00);   Atr1Width = 1;   Atr1Dash = DashStyleHelper.Solid;     Atr1Opacity = 60;
				Atr2Color = FrozenBrush(0xFF, 0xA5, 0x00);   Atr2Width = 1;   Atr2Dash = DashStyleHelper.Dash;      Atr2Opacity = 45;
				Atr3Color = FrozenBrush(0xFF, 0xA5, 0x00);   Atr3Width = 1;   Atr3Dash = DashStyleHelper.Dot;       Atr3Opacity = 35;
			}
			else if (State == State.Configure)
			{
				// Saved workspaces may carry another setting; markers only need recent bars.
				MaximumBarsLookBack = MaximumBarsLookBack.TwoHundredFiftySix;

				// One plot per visible line, colored like the line, so each gets a native
				// price marker. Plots restored from an older saved layout (if any) are left
				// unused rather than mis-mapped.
				firstLinePlot = Plots.Length;
				plotLines.Clear();
				plotLines.AddRange(BuildVisibleLines());
				for (int p = 0; p < plotLines.Count; p++)
				{
					LineRef line = plotLines[p];
					System.Windows.Media.Brush lineBrush = GetStyle(line.StyleId).Brush;
					System.Windows.Media.Brush brush = MarkerBrush(lineBrush ?? System.Windows.Media.Brushes.Gray);
					AddPlot(new Stroke(brush, 1), PlotStyle.Line, line.Name);

					// A workspace restore brings back the previous session's plots ahead of
					// these, and NinjaTrader may pair our values with those slots instead.
					// Style them identically so markers are correct either way.
					if (p < firstLinePlot)
					{
						Plots[p].Brush = brush;
						Plots[p].Name = line.Name;
					}
				}
			}
			else if (State == State.DataLoaded)
			{
				buffer = null;
				EnsureArraySize(Math.Max(4096, Bars.Count + 256));

				regSeries = new Series<double>(this, MaximumBarsLookBack.Infinite);
				stdDevSeries = new Series<double>(this, MaximumBarsLookBack.Infinite);
				zScoreSeries = new Series<double>(this, MaximumBarsLookBack.Infinite);
				atrSeries = new Series<double>(this, MaximumBarsLookBack.Infinite);
				atrCenterSeries = new Series<double>(this, MaximumBarsLookBack.Infinite);

				// Always volume weighted.
				window = new RegressionWindow(
					i => Input.GetValueAt(i),
					i => (double)Bars.GetVolume(i));

				lastWrittenBar = -1;
			}
			else if (State == State.Historical)
			{
				ChartControl chartControl = ChartControl;
				if (chartControl != null)
					chartControl.Dispatcher.InvokeAsync(() =>
					{
						// Bars sit at ZOrder 1; this keeps the lines in front of them, one step below
						// the top so BreakevenArrows (int.MaxValue) keeps its markers in front.
						if (State < State.Terminated)
							SetZOrder(int.MaxValue - 1);
					});
			}
			else if (State == State.Terminated)
			{
				ChartControl chartControl = ChartControl;
				if (chartControl != null)
					chartControl.Dispatcher.InvokeAsync(() => DisposeAllDx());	// on the UI thread, serialized with OnRender
				else
					DisposeAllDx();
			}
		}

		// No name on the chart (as V2 did).
		public override string DisplayName => State == State.SetDefaults ? Name : string.Empty;

		public override string ToString() => Name;

		public override void OnRenderTargetChanged()
		{
			DisposeRenderTargetBrushes();
		}

		#region Calculation

		protected override void OnBarUpdate()
		{
			if (BarsInProgress != 0)
				return;

			EnsureArraySize(CurrentBar + 1);

			// Fill any bars skipped since the last update, then the current bar.
			for (int idx = lastWrittenBar + 1; idx < CurrentBar; idx++)
				Step(idx);
			Step(CurrentBar);
			lastWrittenBar = CurrentBar;
		}

		// Computes one bar through the engine and stores it everywhere.
		private void Step(int idx)
		{
			SeriesBuffer buf = buffer;
			double reg = double.NaN, sd = double.NaN, slope = double.NaN, z = double.NaN;

			int len = Math.Max(2, Length);
			if (idx + 1 >= len)
			{
				double y = Input.GetValueAt(idx);
				double w = (double)Bars.GetVolume(idx);
				window.Advance(idx, len, y, w);
				if (window.Compute(idx, out reg, out sd, out slope))
					z = sd > 0.0 ? (y - reg) / sd : double.NaN;
			}
			else
			{
				window.Invalidate();
			}

			double atr = AtrAt(idx);
			double center = AtrCenterMode == VwlrbMiniAtrCenter.Regression ? reg : VwmaAt(idx, len);

			buf.Reg[idx] = reg;
			buf.Std[idx] = sd;
			buf.Atr[idx] = atr;
			buf.Center[idx] = center;

			int ago = CurrentBar - idx;
			if (ago < 0)
				return;

			SetOrReset(regSeries, ago, reg);
			SetOrReset(stdDevSeries, ago, sd);
			SetOrReset(zScoreSeries, ago, z);
			SetOrReset(atrSeries, ago, atr);
			SetOrReset(atrCenterSeries, ago, center);

			// Marker plots: one per visible line. Only recent bars are kept (markers use the
			// latest value). Rounded to the tick size so markers show tradable prices; the
			// lines and the strategy series keep full precision.
			// Our plots are always the LAST entries in Values. After a workspace restore,
			// Values can be shorter than Plots (restored plots have no value series), so
			// index from the end.
			if (ago < MarkerPlotBars)
			{
				int baseIdx = Values.Length - plotLines.Count;
				if (baseIdx >= 0)
				{
					MasterInstrument mi = Instrument != null ? Instrument.MasterInstrument : null;
					for (int p = 0; p < plotLines.Count; p++)
					{
						double v = LineValue(plotLines[p], reg, sd, atr, center);
						if (mi != null && !double.IsNaN(v))
							v = mi.RoundToTickSize(v);
						SetOrReset(Values[baseIdx + p], ago, v);
					}
				}
			}
		}

		// Average true range over AtrPeriod bars ending at idx (forming bar included).
		// Volume weighted: Σ TR·V / Σ V. Unweighted (or no volume in the window): mean TR.
		private double AtrAt(int idx)
		{
			int n = Math.Max(1, AtrPeriod);
			if (idx + 1 < n)
				return double.NaN;

			double sumTrW = 0.0, sumW = 0.0, sumTr = 0.0;
			for (int i = idx - n + 1; i <= idx; i++)
			{
				double h = Bars.GetHigh(i);
				double l = Bars.GetLow(i);
				double tr = h - l;
				if (i > 0)
				{
					double pc = Bars.GetClose(i - 1);
					tr = Math.Max(tr, Math.Max(Math.Abs(h - pc), Math.Abs(l - pc)));
				}
				double w = (double)Bars.GetVolume(i);
				sumTr += tr;
				sumTrW += tr * w;
				sumW += w;
			}
			if (AtrVolumeWeighted && sumW > 0.0)
				return sumTrW / sumW;
			return sumTr / n;
		}

		// Volume-weighted average of the input over len bars ending at idx (mean when no volume).
		private double VwmaAt(int idx, int len)
		{
			if (idx + 1 < len)
				return double.NaN;
			double sumPv = 0.0, sumV = 0.0, sumP = 0.0;
			for (int i = idx - len + 1; i <= idx; i++)
			{
				double p = Input.GetValueAt(i);
				double v = (double)Bars.GetVolume(i);
				sumP += p;
				sumPv += p * v;
				sumV += v;
			}
			return sumV > 0.0 ? sumPv / sumV : sumP / len;
		}

		// Price of a line from the bar's values. NaN when any input it needs is missing.
		private static double LineValue(LineRef line, double reg, double sd, double atr, double center)
		{
			switch (line.Kind)
			{
				case LineKind.Sigma:
					return double.IsNaN(reg) || double.IsNaN(sd) ? double.NaN : reg + line.Mult * sd;
				case LineKind.AtrCenter:
					return center;
				default:
					return double.IsNaN(center) || double.IsNaN(atr) ? double.NaN : center + line.Mult * atr;
			}
		}

		private static void SetOrReset(Series<double> series, int barsAgo, double value)
		{
			if (double.IsNaN(value))
				series.Reset(barsAgo);
			else
				series[barsAgo] = value;
		}

		private void EnsureArraySize(int needed)
		{
			SeriesBuffer cur = buffer;
			if (cur != null && cur.Size >= needed)
				return;

			int newSize = Math.Max(needed, cur != null ? cur.Size * 2 : 0);
			if (newSize < 4096)
				newSize = 4096;

			var next = new SeriesBuffer
			{
				Reg = new double[newSize],
				Std = new double[newSize],
				Atr = new double[newSize],
				Center = new double[newSize],
				Size = newSize
			};
			int copied = 0;
			if (cur != null)
			{
				Array.Copy(cur.Reg, next.Reg, cur.Size);
				Array.Copy(cur.Std, next.Std, cur.Size);
				Array.Copy(cur.Atr, next.Atr, cur.Size);
				Array.Copy(cur.Center, next.Center, cur.Size);
				copied = cur.Size;
			}
			for (int i = copied; i < newSize; i++)
			{
				next.Reg[i] = double.NaN;
				next.Std[i] = double.NaN;
				next.Atr[i] = double.NaN;
				next.Center[i] = double.NaN;
			}
			buffer = next;
		}

		#endregion

		#region Public outputs

		[Browsable(false)]
		[XmlIgnore]
		public Series<double> LRValue
		{
			get { Update(); return regSeries; }
		}

		[Browsable(false)]
		[XmlIgnore]
		public Series<double> LRStdDev
		{
			get { Update(); return stdDevSeries; }
		}

		[Browsable(false)]
		[XmlIgnore]
		public Series<double> LRZScore
		{
			get { Update(); return zScoreSeries; }
		}

		[Browsable(false)]
		[XmlIgnore]
		public Series<double> AtrValue
		{
			get { Update(); return atrSeries; }
		}

		[Browsable(false)]
		[XmlIgnore]
		public Series<double> AtrCenter
		{
			get { Update(); return atrCenterSeries; }
		}

		/// <summary>Band value at regression + multiplier x σ (e.g. 2.0, -1.0). NaN when that bar has no valid value.</summary>
		public double GetBand(double multiplier, int barsAgo)
		{
			Update();
			if (!regSeries.IsValidDataPoint(barsAgo) || !stdDevSeries.IsValidDataPoint(barsAgo))
				return double.NaN;
			return regSeries[barsAgo] + multiplier * stdDevSeries[barsAgo];
		}

		/// <summary>ATR band value at center + multiplier x ATR (e.g. 1.5, -2.0). NaN when that bar has no valid value.</summary>
		public double GetAtrBand(double multiplier, int barsAgo)
		{
			Update();
			if (!atrCenterSeries.IsValidDataPoint(barsAgo) || !atrSeries.IsValidDataPoint(barsAgo))
				return double.NaN;
			return atrCenterSeries[barsAgo] + multiplier * atrSeries[barsAgo];
		}

		#endregion

		#region Line definitions

		private LineStyle GetStyle(int styleId)
		{
			var s = new LineStyle();
			switch (styleId)
			{
				case LineReg:    s.Brush = RegressionColor; s.Width = RegressionWidth; s.Dash = RegressionDash; s.Opacity = RegressionOpacity; break;
				case LineUp1:    s.Brush = Up1Color;        s.Width = Up1Width;        s.Dash = Up1Dash;        s.Opacity = Up1Opacity;        break;
				case LineUp2:    s.Brush = Up2Color;        s.Width = Up2Width;        s.Dash = Up2Dash;        s.Opacity = Up2Opacity;        break;
				case LineUp3:    s.Brush = Up3Color;        s.Width = Up3Width;        s.Dash = Up3Dash;        s.Opacity = Up3Opacity;        break;
				case LineDn1:    s.Brush = Dn1Color;        s.Width = Dn1Width;        s.Dash = Dn1Dash;        s.Opacity = Dn1Opacity;        break;
				case LineDn2:    s.Brush = Dn2Color;        s.Width = Dn2Width;        s.Dash = Dn2Dash;        s.Opacity = Dn2Opacity;        break;
				case LineDn3:    s.Brush = Dn3Color;        s.Width = Dn3Width;        s.Dash = Dn3Dash;        s.Opacity = Dn3Opacity;        break;
				case LineAtrMid: s.Brush = AtrMidColor;     s.Width = AtrMidWidth;     s.Dash = AtrMidDash;     s.Opacity = AtrMidOpacity;     break;
				case LineAtr1:   s.Brush = Atr1Color;       s.Width = Atr1Width;       s.Dash = Atr1Dash;       s.Opacity = Atr1Opacity;       break;
				case LineAtr2:   s.Brush = Atr2Color;       s.Width = Atr2Width;       s.Dash = Atr2Dash;       s.Opacity = Atr2Opacity;       break;
				case LineAtr3:   s.Brush = Atr3Color;       s.Width = Atr3Width;       s.Dash = Atr3Dash;       s.Opacity = Atr3Opacity;       break;
			}
			return s;
		}

		// Every currently visible line, in draw order (bottom -> top): ATR bands outer to inner,
		// ATR center, σ lines outer to inner, regression on top.
		// Called once, in State.Configure (the result is plotLines).
		private List<LineRef> BuildVisibleLines()
		{
			var list = new List<LineRef>();

			if (ShowAtrBands)
			{
				if (Atr3Visible) AddAtrPair(list, AtrMult3, LineAtr3);
				if (Atr2Visible) AddAtrPair(list, AtrMult2, LineAtr2);
				if (Atr1Visible) AddAtrPair(list, AtrMult1, LineAtr1);
				// With the regression as center the middle line IS the regression line.
				if (AtrMidVisible && AtrCenterMode != VwlrbMiniAtrCenter.Regression)
					list.Add(new LineRef { Kind = LineKind.AtrCenter, Mult = 0.0, StyleId = LineAtrMid, Name = "ATR mid" });
			}

			if (Up3Visible) list.Add(Sigma(3.0, LineUp3));
			if (Dn3Visible) list.Add(Sigma(-3.0, LineDn3));
			if (Up2Visible) list.Add(Sigma(2.0, LineUp2));
			if (Dn2Visible) list.Add(Sigma(-2.0, LineDn2));
			if (Up1Visible) list.Add(Sigma(1.0, LineUp1));
			if (Dn1Visible) list.Add(Sigma(-1.0, LineDn1));

			if (RegressionLineVisible)
				list.Add(new LineRef { Kind = LineKind.Sigma, Mult = 0.0, StyleId = LineReg, Name = "LR" });

			return list;
		}

		private static LineRef Sigma(double mult, int styleId)
		{
			return new LineRef { Kind = LineKind.Sigma, Mult = mult, StyleId = styleId, Name = MultName(mult) + "σ" };
		}

		private static void AddAtrPair(List<LineRef> list, double mult, int styleId)
		{
			mult = Math.Abs(mult);
			list.Add(new LineRef { Kind = LineKind.Atr, Mult = mult, StyleId = styleId, Name = MultName(mult) + " ATR" });
			list.Add(new LineRef { Kind = LineKind.Atr, Mult = -mult, StyleId = styleId, Name = MultName(-mult) + " ATR" });
		}

		// e.g. "+1", "-2.5"
		private static string MultName(double mult)
		{
			return mult.ToString("+0.###;-0.###", System.Globalization.CultureInfo.InvariantCulture);
		}

		#endregion

		#region Rendering

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			// Plots are data carriers only — base.OnRender is intentionally not called.
			SeriesBuffer buf = buffer;
			if (RenderTarget == null || ChartBars == null || Bars == null || buf == null)
				return;
			if (ChartBars.FromIndex < 0 || ChartBars.ToIndex < 0)
				return;

			// Start one bar left of the view so lines reach the left edge.
			int first = Math.Max(0, ChartBars.FromIndex - 1);
			int last = Math.Min(ChartBars.ToIndex, Math.Min(Bars.Count - 1, buf.Size - 1));
			if (last < first)
				return;

			try
			{
				int count = last - first + 1;
				if (xsCache.Length < count)
					xsCache = new float[Math.Max(count, xsCache.Length * 2)];
				for (int i = 0; i < count; i++)
					xsCache[i] = chartControl.GetXByBarIndex(ChartBars, first + i);

				foreach (LineRef line in plotLines)
					DrawLineRef(buf, chartScale, first, last, line);
			}
			catch (Exception)
			{
				DisposeRenderTargetBrushes();
			}
		}

		private void DrawLineRef(SeriesBuffer buf, ChartScale chartScale, int first, int last, LineRef line)
		{
			LineStyle style = GetStyle(line.StyleId);
			SharpDX.Direct2D1.Brush brush = GetDxBrush(line.StyleId);
			if (style.Brush == null || brush == null || style.Opacity <= 0)
				return;

			brush.Opacity = Math.Max(0f, Math.Min(1f, style.Opacity / 100f));
			StrokeStyle ss = GetStrokeStyle(line.StyleId, style.Dash);
			// Dash/dot patterns need a minimum width of 2 to be visible
			float width = (ss != null && style.Width < 2) ? 2f : style.Width;

			using (SharpDX.Direct2D1.PathGeometry geo = BuildLineGeometry(buf, chartScale, first, last, line))
				if (geo != null)
					RenderTarget.DrawGeometry(geo, brush, width, ss);
		}

		// One geometry per line (split at NaN gaps) so dash patterns run continuously
		// instead of restarting every bar. Returns null when nothing is drawable.
		private SharpDX.Direct2D1.PathGeometry BuildLineGeometry(SeriesBuffer buf, ChartScale chartScale, int first, int last, LineRef line)
		{
			SharpDX.Direct2D1.PathGeometry geo = null;
			SharpDX.Direct2D1.GeometrySink sink = null;
			bool inFigure = false;
			bool anySegment = false;

			for (int i = first; i <= last; i++)
			{
				double v = LineValue(line, buf.Reg[i], buf.Std[i], buf.Atr[i], buf.Center[i]);
				if (double.IsNaN(v) || double.IsInfinity(v))
				{
					if (inFigure)
					{
						sink.EndFigure(FigureEnd.Open);
						inFigure = false;
					}
					continue;
				}

				var p = new Vector2(xsCache[i - first], chartScale.GetYByValue(v));
				if (!inFigure)
				{
					if (geo == null)
					{
						geo = new SharpDX.Direct2D1.PathGeometry(NinjaTrader.Core.Globals.D2DFactory);
						sink = geo.Open();
					}
					sink.BeginFigure(p, FigureBegin.Hollow);
					inFigure = true;
				}
				else
				{
					sink.AddLine(p);
					anySegment = true;
				}
			}

			if (sink != null)
			{
				if (inFigure)
					sink.EndFigure(FigureEnd.Open);
				sink.Close();
				sink.Dispose();
			}

			if (!anySegment)
			{
				if (geo != null)
					geo.Dispose();
				return null;
			}
			return geo;
		}

		#endregion

		#region DX resources

		private SharpDX.Direct2D1.Brush GetDxBrush(int styleId)
		{
			SharpDX.Direct2D1.Brush b = dxLineBrushes[styleId];
			if (b != null)
				return b;
			System.Windows.Media.Brush src = GetStyle(styleId).Brush;
			if (src == null)
				return null;
			b = src.ToDxBrush(RenderTarget);
			dxLineBrushes[styleId] = b;
			return b;
		}

		// Stroke styles are factory resources — cached and only rebuilt when the dash style changes.
		private StrokeStyle GetStrokeStyle(int styleId, DashStyleHelper dash)
		{
			if (strokeStyleBuilt[styleId] && strokeStyleKeys[styleId] == dash)
				return strokeStyles[styleId];

			if (strokeStyles[styleId] != null)
				strokeStyles[styleId].Dispose();
			strokeStyles[styleId] = CreateStrokeStyle(dash);
			strokeStyleKeys[styleId] = dash;
			strokeStyleBuilt[styleId] = true;
			return strokeStyles[styleId];
		}

		private static StrokeStyle CreateStrokeStyle(DashStyleHelper dashStyle)
		{
			SharpDX.Direct2D1.Factory factory = NinjaTrader.Core.Globals.D2DFactory;
			float[] pattern;
			switch (dashStyle)
			{
				case DashStyleHelper.Solid:
					return null;
				case DashStyleHelper.Dot:
					pattern = new float[] { 0f, 3f };
					break;
				case DashStyleHelper.DashDot:
					pattern = new float[] { 4f, 3f, 0f, 3f };
					break;
				case DashStyleHelper.DashDotDot:
					pattern = new float[] { 4f, 3f, 0f, 3f, 0f, 3f };
					break;
				default:
					return new StrokeStyle(factory, new StrokeStyleProperties { DashStyle = SharpDX.Direct2D1.DashStyle.Dash });
			}

			// Round-capped custom patterns so dots are visible at any width
			return new StrokeStyle(factory, new StrokeStyleProperties
			{
				DashStyle = SharpDX.Direct2D1.DashStyle.Custom,
				DashCap = CapStyle.Round,
				StartCap = CapStyle.Round,
				EndCap = CapStyle.Round
			}, pattern);
		}

		private void DisposeRenderTargetBrushes()
		{
			for (int i = 0; i < dxLineBrushes.Length; i++)
			{
				if (dxLineBrushes[i] != null)
					dxLineBrushes[i].Dispose();
				dxLineBrushes[i] = null;
			}
		}

		private void DisposeAllDx()
		{
			DisposeRenderTargetBrushes();
			for (int i = 0; i < strokeStyles.Length; i++)
			{
				if (strokeStyles[i] != null)
					strokeStyles[i].Dispose();
				strokeStyles[i] = null;
				strokeStyleBuilt[i] = false;
			}
		}

		private static System.Windows.Media.SolidColorBrush FrozenBrush(byte r, byte g, byte b)
		{
			var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
			brush.Freeze();
			return brush;
		}

		// Plots only feed the price-scale markers, and NinjaTrader picks black marker text on a bright
		// box and white on a dark one. Darken the line color to a perceived brightness of at most 90
		// (YIQ, 0-255) so the text comes out white; the line itself keeps its own color.
		private static System.Windows.Media.Brush MarkerBrush(System.Windows.Media.Brush lineBrush)
		{
			var solid = lineBrush as System.Windows.Media.SolidColorBrush;
			if (solid == null)
				return lineBrush;
			System.Windows.Media.Color c = solid.Color;
			double brightness = (c.R * 299 + c.G * 587 + c.B * 114) / 1000.0;
			if (brightness <= 90.0)
				return lineBrush;
			double k = 90.0 / brightness;
			return FrozenBrush((byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k));
		}

		#endregion

		#region Properties — Regression

		// Only Length and AtrPeriod are [NinjaScriptProperty] — keeps the generated
		// strategy / Market Analyzer signature short.

		[NinjaScriptProperty]
		[Range(2, 9999)]
		[Display(Name = "Length (bars)", Description = "The regression and its σ bands are fitted to the last N bars, volume weighted. Each bar's window ends at that bar, so a closed bar's lines never move.", Order = 1, GroupName = "Regression")]
		public int Length { get; set; }

		#endregion

		#region Properties — ATR Bands

		[NinjaScriptProperty]
		[Range(1, 9999)]
		[Display(Name = "ATR period (bars)", Description = "True range is averaged over the last N bars (forming bar included).", Order = 1, GroupName = "ATR Bands")]
		public int AtrPeriod { get; set; }

		[Display(Name = "Show ATR bands", Description = "Draw the ATR center and bands. The ATR series are always computed for strategies.", Order = 2, GroupName = "ATR Bands")]
		public bool ShowAtrBands { get; set; }

		[Display(Name = "Volume-weighted ATR", Description = "On: ATR = Σ (true range × volume) / Σ volume over the period. Off: plain average of the true ranges.", Order = 3, GroupName = "ATR Bands")]
		public bool AtrVolumeWeighted { get; set; }

		[Display(Name = "Center", Description = "What the ATR bands are measured from: the regression line, or a volume-weighted moving average of the input over Length bars (Keltner style). With the regression as center the middle line is the regression itself.", Order = 4, GroupName = "ATR Bands")]
		public VwlrbMiniAtrCenter AtrCenterMode { get; set; }

		[Range(0.1, 20.0)]
		[Display(Name = "Band 1 (× ATR)", Order = 5, GroupName = "ATR Bands")]
		public double AtrMult1 { get; set; }

		[Range(0.1, 20.0)]
		[Display(Name = "Band 2 (× ATR)", Order = 6, GroupName = "ATR Bands")]
		public double AtrMult2 { get; set; }

		[Range(0.1, 20.0)]
		[Display(Name = "Band 3 (× ATR)", Order = 7, GroupName = "ATR Bands")]
		public double AtrMult3 { get; set; }

		#endregion

		#region Properties — Show Lines

		[Display(Name = "Regression", Order = 1, GroupName = "Show Lines")]
		public bool RegressionLineVisible { get; set; }

		[Display(Name = "+1σ", Order = 2, GroupName = "Show Lines")]
		public bool Up1Visible { get; set; }

		[Display(Name = "+2σ", Order = 3, GroupName = "Show Lines")]
		public bool Up2Visible { get; set; }

		[Display(Name = "+3σ", Order = 4, GroupName = "Show Lines")]
		public bool Up3Visible { get; set; }

		[Display(Name = "−1σ", Order = 5, GroupName = "Show Lines")]
		public bool Dn1Visible { get; set; }

		[Display(Name = "−2σ", Order = 6, GroupName = "Show Lines")]
		public bool Dn2Visible { get; set; }

		[Display(Name = "−3σ", Order = 7, GroupName = "Show Lines")]
		public bool Dn3Visible { get; set; }

		[Display(Name = "ATR middle", Description = "Only drawn when Center is the moving average; with the regression as center it is the regression line.", Order = 8, GroupName = "Show Lines")]
		public bool AtrMidVisible { get; set; }

		[Display(Name = "ATR band 1 (± above and below)", Order = 9, GroupName = "Show Lines")]
		public bool Atr1Visible { get; set; }

		[Display(Name = "ATR band 2 (± above and below)", Order = 10, GroupName = "Show Lines")]
		public bool Atr2Visible { get; set; }

		[Display(Name = "ATR band 3 (± above and below)", Order = 11, GroupName = "Show Lines")]
		public bool Atr3Visible { get; set; }

		#endregion

		#region Properties — Line Styles

		// One block per line: a labeled divider row, then color, width, dash and opacity.

		// ---- Regression
		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  Regression  ━━━━━━━━", Order = 1, GroupName = "Line Styles")]
		public string RegressionDivider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "Regression color", Order = 2, GroupName = "Line Styles")]
		public System.Windows.Media.Brush RegressionColor { get; set; }

		[Browsable(false)]
		public string RegressionColorSerialize
		{
			get { return Serialize.BrushToString(RegressionColor); }
			set { RegressionColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "Regression width", Order = 3, GroupName = "Line Styles")]
		public int RegressionWidth { get; set; }

		[Display(Name = "Regression dash", Order = 4, GroupName = "Line Styles")]
		public DashStyleHelper RegressionDash { get; set; }

		[Range(0, 100)]
		[Display(Name = "Regression opacity %", Order = 5, GroupName = "Line Styles")]
		public int RegressionOpacity { get; set; }

		// ---- +1σ
		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  +1σ  ━━━━━━━━", Order = 6, GroupName = "Line Styles")]
		public string Up1Divider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "+1σ color", Order = 7, GroupName = "Line Styles")]
		public System.Windows.Media.Brush Up1Color { get; set; }

		[Browsable(false)]
		public string Up1ColorSerialize
		{
			get { return Serialize.BrushToString(Up1Color); }
			set { Up1Color = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "+1σ width", Order = 8, GroupName = "Line Styles")]
		public int Up1Width { get; set; }

		[Display(Name = "+1σ dash", Order = 9, GroupName = "Line Styles")]
		public DashStyleHelper Up1Dash { get; set; }

		[Range(0, 100)]
		[Display(Name = "+1σ opacity %", Order = 10, GroupName = "Line Styles")]
		public int Up1Opacity { get; set; }

		// ---- +2σ
		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  +2σ  ━━━━━━━━", Order = 11, GroupName = "Line Styles")]
		public string Up2Divider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "+2σ color", Order = 12, GroupName = "Line Styles")]
		public System.Windows.Media.Brush Up2Color { get; set; }

		[Browsable(false)]
		public string Up2ColorSerialize
		{
			get { return Serialize.BrushToString(Up2Color); }
			set { Up2Color = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "+2σ width", Order = 13, GroupName = "Line Styles")]
		public int Up2Width { get; set; }

		[Display(Name = "+2σ dash", Order = 14, GroupName = "Line Styles")]
		public DashStyleHelper Up2Dash { get; set; }

		[Range(0, 100)]
		[Display(Name = "+2σ opacity %", Order = 15, GroupName = "Line Styles")]
		public int Up2Opacity { get; set; }

		// ---- +3σ
		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  +3σ  ━━━━━━━━", Order = 16, GroupName = "Line Styles")]
		public string Up3Divider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "+3σ color", Order = 17, GroupName = "Line Styles")]
		public System.Windows.Media.Brush Up3Color { get; set; }

		[Browsable(false)]
		public string Up3ColorSerialize
		{
			get { return Serialize.BrushToString(Up3Color); }
			set { Up3Color = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "+3σ width", Order = 18, GroupName = "Line Styles")]
		public int Up3Width { get; set; }

		[Display(Name = "+3σ dash", Order = 19, GroupName = "Line Styles")]
		public DashStyleHelper Up3Dash { get; set; }

		[Range(0, 100)]
		[Display(Name = "+3σ opacity %", Order = 20, GroupName = "Line Styles")]
		public int Up3Opacity { get; set; }

		// ---- −1σ
		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  −1σ  ━━━━━━━━", Order = 21, GroupName = "Line Styles")]
		public string Dn1Divider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "−1σ color", Order = 22, GroupName = "Line Styles")]
		public System.Windows.Media.Brush Dn1Color { get; set; }

		[Browsable(false)]
		public string Dn1ColorSerialize
		{
			get { return Serialize.BrushToString(Dn1Color); }
			set { Dn1Color = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "−1σ width", Order = 23, GroupName = "Line Styles")]
		public int Dn1Width { get; set; }

		[Display(Name = "−1σ dash", Order = 24, GroupName = "Line Styles")]
		public DashStyleHelper Dn1Dash { get; set; }

		[Range(0, 100)]
		[Display(Name = "−1σ opacity %", Order = 25, GroupName = "Line Styles")]
		public int Dn1Opacity { get; set; }

		// ---- −2σ
		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  −2σ  ━━━━━━━━", Order = 26, GroupName = "Line Styles")]
		public string Dn2Divider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "−2σ color", Order = 27, GroupName = "Line Styles")]
		public System.Windows.Media.Brush Dn2Color { get; set; }

		[Browsable(false)]
		public string Dn2ColorSerialize
		{
			get { return Serialize.BrushToString(Dn2Color); }
			set { Dn2Color = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "−2σ width", Order = 28, GroupName = "Line Styles")]
		public int Dn2Width { get; set; }

		[Display(Name = "−2σ dash", Order = 29, GroupName = "Line Styles")]
		public DashStyleHelper Dn2Dash { get; set; }

		[Range(0, 100)]
		[Display(Name = "−2σ opacity %", Order = 30, GroupName = "Line Styles")]
		public int Dn2Opacity { get; set; }

		// ---- −3σ
		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  −3σ  ━━━━━━━━", Order = 31, GroupName = "Line Styles")]
		public string Dn3Divider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "−3σ color", Order = 32, GroupName = "Line Styles")]
		public System.Windows.Media.Brush Dn3Color { get; set; }

		[Browsable(false)]
		public string Dn3ColorSerialize
		{
			get { return Serialize.BrushToString(Dn3Color); }
			set { Dn3Color = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "−3σ width", Order = 33, GroupName = "Line Styles")]
		public int Dn3Width { get; set; }

		[Display(Name = "−3σ dash", Order = 34, GroupName = "Line Styles")]
		public DashStyleHelper Dn3Dash { get; set; }

		[Range(0, 100)]
		[Display(Name = "−3σ opacity %", Order = 35, GroupName = "Line Styles")]
		public int Dn3Opacity { get; set; }

		// ---- ATR middle
		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  ATR middle  ━━━━━━━━", Order = 36, GroupName = "Line Styles")]
		public string AtrMidDivider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "ATR middle color", Order = 37, GroupName = "Line Styles")]
		public System.Windows.Media.Brush AtrMidColor { get; set; }

		[Browsable(false)]
		public string AtrMidColorSerialize
		{
			get { return Serialize.BrushToString(AtrMidColor); }
			set { AtrMidColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "ATR middle width", Order = 38, GroupName = "Line Styles")]
		public int AtrMidWidth { get; set; }

		[Display(Name = "ATR middle dash", Order = 39, GroupName = "Line Styles")]
		public DashStyleHelper AtrMidDash { get; set; }

		[Range(0, 100)]
		[Display(Name = "ATR middle opacity %", Order = 40, GroupName = "Line Styles")]
		public int AtrMidOpacity { get; set; }

		// ---- ATR band 1
		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  ATR band 1  ━━━━━━━━", Order = 41, GroupName = "Line Styles")]
		public string Atr1Divider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "ATR band 1 color", Order = 42, GroupName = "Line Styles")]
		public System.Windows.Media.Brush Atr1Color { get; set; }

		[Browsable(false)]
		public string Atr1ColorSerialize
		{
			get { return Serialize.BrushToString(Atr1Color); }
			set { Atr1Color = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "ATR band 1 width", Order = 43, GroupName = "Line Styles")]
		public int Atr1Width { get; set; }

		[Display(Name = "ATR band 1 dash", Order = 44, GroupName = "Line Styles")]
		public DashStyleHelper Atr1Dash { get; set; }

		[Range(0, 100)]
		[Display(Name = "ATR band 1 opacity %", Order = 45, GroupName = "Line Styles")]
		public int Atr1Opacity { get; set; }

		// ---- ATR band 2
		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  ATR band 2  ━━━━━━━━", Order = 46, GroupName = "Line Styles")]
		public string Atr2Divider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "ATR band 2 color", Order = 47, GroupName = "Line Styles")]
		public System.Windows.Media.Brush Atr2Color { get; set; }

		[Browsable(false)]
		public string Atr2ColorSerialize
		{
			get { return Serialize.BrushToString(Atr2Color); }
			set { Atr2Color = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "ATR band 2 width", Order = 48, GroupName = "Line Styles")]
		public int Atr2Width { get; set; }

		[Display(Name = "ATR band 2 dash", Order = 49, GroupName = "Line Styles")]
		public DashStyleHelper Atr2Dash { get; set; }

		[Range(0, 100)]
		[Display(Name = "ATR band 2 opacity %", Order = 50, GroupName = "Line Styles")]
		public int Atr2Opacity { get; set; }

		// ---- ATR band 3
		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  ATR band 3  ━━━━━━━━", Order = 51, GroupName = "Line Styles")]
		public string Atr3Divider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "ATR band 3 color", Order = 52, GroupName = "Line Styles")]
		public System.Windows.Media.Brush Atr3Color { get; set; }

		[Browsable(false)]
		public string Atr3ColorSerialize
		{
			get { return Serialize.BrushToString(Atr3Color); }
			set { Atr3Color = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "ATR band 3 width", Order = 53, GroupName = "Line Styles")]
		public int Atr3Width { get; set; }

		[Display(Name = "ATR band 3 dash", Order = 54, GroupName = "Line Styles")]
		public DashStyleHelper Atr3Dash { get; set; }

		[Range(0, 100)]
		[Display(Name = "ATR band 3 opacity %", Order = 55, GroupName = "Line Styles")]
		public int Atr3Opacity { get; set; }

		#endregion
	}
}

// Prefixed so it can't collide with the V2 enums or any third-party script. Lives in the
// parent namespace as NinjaTrader requires.
namespace NinjaTrader.NinjaScript.Indicators
{
	public enum VwlrbMiniAtrCenter
	{
		Regression = 0,
		VolumeWeightedAverage = 1
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.VolWLinRegBandsMini[] cacheVolWLinRegBandsMini;
		public Evan.VolWLinRegBandsMini VolWLinRegBandsMini(int length, int atrPeriod)
		{
			return VolWLinRegBandsMini(Input, length, atrPeriod);
		}

		public Evan.VolWLinRegBandsMini VolWLinRegBandsMini(ISeries<double> input, int length, int atrPeriod)
		{
			if (cacheVolWLinRegBandsMini != null)
				for (int idx = 0; idx < cacheVolWLinRegBandsMini.Length; idx++)
					if (cacheVolWLinRegBandsMini[idx] != null && cacheVolWLinRegBandsMini[idx].Length == length && cacheVolWLinRegBandsMini[idx].AtrPeriod == atrPeriod && cacheVolWLinRegBandsMini[idx].EqualsInput(input))
						return cacheVolWLinRegBandsMini[idx];
			return CacheIndicator<Evan.VolWLinRegBandsMini>(new Evan.VolWLinRegBandsMini(){ Length = length, AtrPeriod = atrPeriod }, input, ref cacheVolWLinRegBandsMini);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.VolWLinRegBandsMini VolWLinRegBandsMini(int length, int atrPeriod)
		{
			return indicator.VolWLinRegBandsMini(Input, length, atrPeriod);
		}

		public Indicators.Evan.VolWLinRegBandsMini VolWLinRegBandsMini(ISeries<double> input , int length, int atrPeriod)
		{
			return indicator.VolWLinRegBandsMini(input, length, atrPeriod);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.VolWLinRegBandsMini VolWLinRegBandsMini(int length, int atrPeriod)
		{
			return indicator.VolWLinRegBandsMini(Input, length, atrPeriod);
		}

		public Indicators.Evan.VolWLinRegBandsMini VolWLinRegBandsMini(ISeries<double> input , int length, int atrPeriod)
		{
			return indicator.VolWLinRegBandsMini(input, length, atrPeriod);
		}
	}
}

#endregion
