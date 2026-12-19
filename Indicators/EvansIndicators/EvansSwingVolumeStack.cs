// ============================================================================
//  EvansSwingVolumeStack  —  v0.4.3  (2026-11-10)
//  EvansSwingVolume's swings on three timeframes at once, drawn on the chart's
//  own bars (built for a 5m ETH chart with 15m and 45m above it). Discretionary
//  context only — no signals, no entries, no candle coloring.
//
//  Swings (each timeframe on its own bars, with its own structure)
//   A pivot high / low needs Strength bars on each side with strictly lower
//   highs / higher lows, confirmed from closed bars only: it is known Strength+1
//   bars after it prints and never moves. Consecutive pivots of the same kind
//   keep the more extreme one, so pivots alternate and every leg runs pivot ->
//   pivot. Same rule as EvansSwingVolume, so each layer matches that indicator
//   on its own chart. The middle and top timeframes are real 15m / 45m bars;
//   each of their pivots is placed on the chart bar inside it that made the
//   high / low. A 45m pivot is also a 15m pivot and a 5m pivot (same price), so
//   the layers nest (45 = 3 x 15, so every 45m bar is three whole 15m bars).
//
//  Lines
//   Plain Up / Down color, no shades. The timeframe is the line style: chart =
//   dotted, middle = dashed, top = thick solid. Biggest first, smallest on top.
//   A leg that is the same leg on two timeframes (same two pivots) is drawn
//   once, in the bigger style: a dashed or solid line with nothing inside it was
//   one clean push. Each timeframe's live leg runs from its last pivot to the
//   current extreme in the same style. All lines stay (push count).
//
//  Labels (one stacked box per pivot)
//   Every leg that ends on a chart bar adds a row to that bar's box, biggest
//   timeframe on top: "45m UP fading" / "15m UP even" / "UP gaining" (the
//   chart's own rows have no prefix). Words as EvansSwingVolume, read by each
//   timeframe on its own legs, structure and time-of-day volume:
//     with the trend or no trend: UP / DOWN gaining | even | fading = volume
//       per bar against the last leg in the same direction;
//     against the trend: BOUNCE / DIP strong | plain | weak = against the push
//       just before it.
//   Show Ratio adds the volume ratio (this leg / the leg it is compared with,
//   e.g. "x1.3"); Show Structure adds the structure it was read against (bull /
//   bear / range). Both on by default, as in EvansSwingVolume's template.
//   Border color = direction, border shade = strength (full / medium / pale).
//   Live legs say "so far": at a turn, the bigger timeframes' live rows sit in
//   the same box until each one confirms and its "so far" drops off.
//   Fold: a chart-timeframe row disappears once it is before the middle
//   timeframe's last pivot (its middle leg is finished); middle rows fold the
//   same way under the top timeframe. Rows AT that pivot stay, so the latest
//   turn keeps the whole stack. Lines never fold. Scrolled back, the fold
//   follows the right edge of the screen.
//
//  Effort vs result (chart timeframe only), second line of the chart row
//   CLIMAX  big volume AND big bar at a confirmed leg end
//   ABSORB  a lot of volume for the distance (someone took the other side)
//   VACUUM  a lot of distance for the volume (nobody there; tends to retrace)
//   DRIVE   big volume AND big bar on the live extreme
//   Keep Live Marks: when the live extreme moves on, a closed bar that read
//   DRIVE / ABSORB / VACUUM keeps the word in its own box (folds like the
//   chart rows).
//
//  Delta (Order Flow+, optional): one 1-tick series for all three timeframes
//   Cumulative delta never resets (it is only used as differences). When price
//   goes past a timeframe's last pivot of the opposite kind while the net delta
//   since that pivot points the other way (higher price, net selling since the
//   high; lower price, net buying since the low), an arrow marks the bar. One
//   arrow per leg per timeframe; it moves to the newest bar that qualifies.
//   Arrows match the lines: chart = small, dotted tail; middle = medium, dashed
//   tail; top = large, solid tail. Several on one bar stack outward, chart
//   timeframe nearest the bar; boxes sit beyond the arrows.
//
//  Auto scale
//   With Auto Scale on, the price scale makes room for the boxes and arrows at
//   the screen's top and bottom edges (their pixel height is converted to price).
//
//  Readout (optional, off by default), in a corner of the chart
//   One row per timeframe, biggest on top, live legs only: a line sample in the
//   timeframe's style and the live leg's color, the live verdict, then the legs
//   one timeframe down since this timeframe's last pivot — pushes and
//   pullbacks, up / down triangles in the direction color, shade = their
//   verdict, hollow = still forming. Read down: tide -> wave -> ripple. Read
//   up: the small legs building (or tiring) the bigger one.
//
//  v0.1.0 2026-11-08 phase 1: three layers of leg lines.
//  v0.2.0 2026-11-08 phase 2: per-timeframe volume (time-of-day normalized) and verdicts, stacked
//                    pivot boxes, live rows with "so far", fold of old rows. Chart line width 2.
//  v0.3.0 2026-11-08 phase 3: 1-tick delta series, divergence arrows for all three timeframes (net
//                    delta since the pivot, works across sessions), effort marks on the chart rows,
//                    kept live marks. Auto scale includes boxes and arrows.
//  v0.4.0 2026-11-09 Show Ratio / Show Structure back in the boxes (on by default); phase 4:
//                    optional corner readout (off by default).
//  v0.4.1 2026-11-10 no UP / DOWN in the boxes ("45m fading", "gaining ×1.3 bull"); the border color
//                    is the direction. BOUNCE / DIP and every other word stay; the readout is unchanged.
//  v0.4.2 2026-11-10 structure words read "bullish" / "bearish" (were "bull" / "bear"); "range" unchanged.
//  v0.4.3 2026-11-10 Leg-to-trend fill: each row is a left-to-right gradient from the leg's direction color
//                    to the trend's color (BOUNCE in a bearish trend: green to red; DIP in a bullish trend: red
//                    to green; with the trend: solid). Fill % default 60; range rows and effort-only marks stay black.
// ============================================================================

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Xml.Serialization;
using System.Windows;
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
	// Corner of the chart panel that holds the optional readout.
	public enum EvansStackCorner
	{
		TopLeft,
		TopRight,
		BottomLeft,
		BottomRight
	}

	[CategoryOrder("Chart timeframe", 1)]
	[CategoryOrder("Middle timeframe", 2)]
	[CategoryOrder("Top timeframe", 3)]
	[CategoryOrder("Labels", 4)]
	[CategoryOrder("Readout", 5)]
	[CategoryOrder("Volume", 6)]
	[CategoryOrder("Effort vs Result", 7)]
	[CategoryOrder("Delta", 8)]
	[CategoryOrder("Colors", 9)]
	[CategoryOrder("Debug", 10)]
	public class EvansSwingVolumeStack : Indicator
	{
		public const string Version = "0.4.3";

		#region Types

		private sealed class Pivot
		{
			public int Bar;				// bar index on the layer's own series
			public double Price;
			public bool IsHigh;
			public int ChartBar;		// chart bar holding the high / low (-1 = could not be placed)
			public int ChartBarEnd;		// last chart bar inside the layer's pivot bar; the next leg starts after it
		}

		private sealed class Leg
		{
			public int Start;			// pivot bar the leg leaves from, layer series (its bars are Start+1 .. End)
			public int End;				// pivot bar it ends on (live: the layer's current bar)
			public int Dir;				// +1 up, -1 down
			public double AvgNorm;		// mean relative volume per bar (session-cut)
			public int Kind = -1;		// -1 nothing to compare, 0 gaining, 1 fading, 2 even, 3 weak pb, 4 strong pb, 5 plain pb
			public double Ratio = double.NaN;	// this leg / the leg it was compared with
			public int Structure;		// +1 bull, -1 bear, 0 range, as read when the verdict was made
			public int EndChartBar;
			public string Effort;		// chart timeframe only: CLIMAX / ABSORB / VACUUM on the pivot bar, or null
		}

		// One leg as drawn, in chart-bar coordinates. Never changed once created (the render thread holds them).
		private sealed class Seg
		{
			public int A, B;			// chart bars of the two ends
			public double PA, PB;		// prices of the two ends
			public int Dir;				// +1 up, -1 down
		}

		// One row of a box. Never changed once created.
		private sealed class BoxRow
		{
			public int Bar;				// chart bar
			public bool Above;			// above the high (up leg) / below the low (down leg)
			public int Dir;
			public int Kind;			// as Leg.Kind
			public double Ratio = double.NaN;	// as Leg.Ratio (live rows: rounded to 0.1)
			public int Structure;		// as Leg.Structure
			public bool Live;
			public int Tf;				// -1 = kept effort mark (its own row, bottom of a stack)
			public string Effort;		// second line (chart rows), or the whole text of a kept mark
			public bool EffortOnly;
		}

		// One delta divergence arrow. Never changed once created.
		private sealed class Arrow
		{
			public int Bar;				// chart bar
			public bool Down;			// down arrow above the high / up arrow below the low
			public int Tf;
			public int Key;				// layer bar of the pivot it was measured against (one arrow per leg)
		}

		// Auto scale: a box or arrow group needs price room of Off (price) + Px (pixels) beyond Base.
		private struct Need
		{
			public double Base;
			public bool Above;
			public double Off;
			public float Px;
		}

		private sealed class Layer
		{
			public int Tf;				// 0 chart, 1 middle, 2 top
			public int Series;			// BarsArray index
			public int Strength;
			public readonly List<Pivot> Pivots = new List<Pivot>();
			public readonly List<Leg> Legs = new List<Leg>();
			public int ProcessedThrough = -1;	// last closed bar of the layer's series already processed

			// Time-of-day volume, on the layer's own bars
			public double[] NormVol = new double[0];
			public readonly Dictionary<int, List<double>> SlotSamples = new Dictionary<int, List<double>>();
			public readonly List<double> SessionVols = new List<double>();
			public readonly List<int> SessionStarts = new List<int>();

			// Live leg
			public int LiveFrom = -1;			// first chart bar the live leg can reach
			public int LiveScanned = -1;		// last chart bar already compared for the live extreme
			public int LiveExtBar = -1;
			public double LiveExtPrice;
			public Seg Live;					// replaced (not edited) when it moves
			public BoxRow LiveTag;				// replaced (not edited) when it changes
			public readonly Leg LiveLeg = new Leg();	// scratch, data thread only

			// Delta arrows
			public readonly List<Arrow> Arrows = new List<Arrow>();
			public Arrow CurArrow;
		}

		#endregion

		#region Private fields

		// Data thread writes everything below under 'sync'; the render thread copies what it needs under the
		// same lock (RefreshSnapshot).
		private readonly object sync = new object();
		private Layer[] layers;
		private int segVersion;				// bumps whenever any layer's pivots or legs change
		private int markVersion;			// bumps whenever arrows or kept effort marks change

		// Delta (chart bars)
		private int tickSeries = -1;
		private OrderFlowCumulativeDelta cumulativeDelta;
		private double[] chartCumDelta = new double[0];		// cumulative delta through each closed chart bar, never reset
		private double runningDelta;
		private int deltaThrough = -1;

		// Live effort mark on the chart timeframe's live extreme
		private int liveMarkBar = -1;
		private bool liveMarkUp;
		private string liveMarkText;
		private readonly Dictionary<int, BoxRow> keptMarks = new Dictionary<int, BoxRow>();

		// Render thread only
		private int snapVersion = -1, snapMarkVersion = -1;
		private readonly Seg[][] snapSegs = new Seg[][] { new Seg[0], new Seg[0], new Seg[0] };
		private readonly BoxRow[][] snapTags = new BoxRow[][] { new BoxRow[0], new BoxRow[0], new BoxRow[0] };
		private readonly int[][] snapPivotBars = new int[][] { new int[0], new int[0], new int[0] };
		private readonly Arrow[][] snapArrows = new Arrow[][] { new Arrow[0], new Arrow[0], new Arrow[0] };
		private BoxRow[] snapKept = new BoxRow[0];
		private readonly Seg[] snapLive = new Seg[3];
		private readonly BoxRow[] snapLiveTags = new BoxRow[3];
		private readonly HashSet<long> drawnKeys = new HashSet<long>();
		private readonly List<BoxRow> rowBuf = new List<BoxRow>();
		private readonly List<Arrow> arrowBuf = new List<Arrow>();
		private readonly Dictionary<long, float> arrowExtent = new Dictionary<long, float>();
		private readonly List<Need> needs = new List<Need>();
		private readonly List<BoxRow> childBuf = new List<BoxRow>();
		private SharpDX.Direct2D1.Brush dxUp, dxDown, dxWhite, dxBlack, dxArrow, dxAbsorb, dxVacuum, dxClimax;
		private readonly SharpDX.Direct2D1.StrokeStyle[] strokeStyles = new SharpDX.Direct2D1.StrokeStyle[3];
		private readonly DashStyleHelper[] strokeKinds = new DashStyleHelper[3];
		private readonly SharpDX.Direct2D1.StrokeStyle[] tailStyles = new SharpDX.Direct2D1.StrokeStyle[3];
		private readonly DashStyleHelper[] tailKinds = new DashStyleHelper[3];
		private SharpDX.DirectWrite.TextFormat textFormat;
		private float textFormatSize = -1f;
		private float dpiScale = 1f;
		private float lastPanelPx;			// panel height in render pixels, from the last render (auto scale)
		private float lastLineH;			// one text line's height in render pixels, from the last render
		private string renderError, scaleError;
		private bool debugPrinted;

		// Rows of one box: same bar and side, biggest timeframe first, kept effort marks last.
		private static readonly Comparison<BoxRow> RowOrder = (a, b) =>
		{
			if (a.Bar != b.Bar) return a.Bar.CompareTo(b.Bar);
			if (a.Above != b.Above) return a.Above ? 1 : -1;
			return b.Tf.CompareTo(a.Tf);
		};

		// Arrows of one bar and side: chart timeframe first (nearest the bar).
		private static readonly Comparison<Arrow> ArrowOrder = (a, b) =>
		{
			if (a.Bar != b.Bar) return a.Bar.CompareTo(b.Bar);
			if (a.Down != b.Down) return a.Down ? 1 : -1;
			return a.Tf.CompareTo(b.Tf);
		};

		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "v" + Version + " — EvansSwingVolume on three timeframes at once, on the chart's bars: chart timeframe dotted, middle dashed, top solid; one stacked box per pivot; delta arrows per timeframe.";
				Name = "EvansSwingVolumeStack";
				Calculate = Calculate.OnPriceChange;
				IsOverlay = true;
				DrawOnPricePanel = true;
				DisplayInDataBox = false;
				PaintPriceMarkers = false;
				IsAutoScale = true;				// OnCalculateMinMax makes room for the boxes and arrows
				ScaleJustification = global::NinjaTrader.Gui.Chart.ScaleJustification.Right;
				IsSuspendedWhileInactive = true;
				MaximumBarsLookBack = MaximumBarsLookBack.TwoHundredFiftySix;

				// Chart timeframe (the 5m you trade)
				ChartStrength = 6;
				ChartShowLines = true;
				ChartShowLabels = true;
				ChartShowArrows = true;
				ChartLineStyle = DashStyleHelper.Dot;
				ChartLineWidth = 2.0;

				// Middle timeframe
				MidMinutes = 15;
				MidStrength = 6;
				MidShowLines = true;
				MidShowLabels = true;
				MidShowArrows = true;
				MidLineStyle = DashStyleHelper.Dash;
				MidLineWidth = 2.0;

				// Top timeframe
				TopMinutes = 45;
				TopStrength = 6;
				TopShowLines = true;
				TopShowLabels = true;
				TopShowArrows = true;
				TopLineStyle = DashStyleHelper.Solid;
				TopLineWidth = 3.0;

				// Labels
				FoldOldLabels = true;
				ShowRatio = true;
				ShowStructure = true;
				TagFontSize = 11;
				TagOffsetTicks = 16;
				MidShadePct = 65;
				PaleShadePct = 40;
				LabelBorderWidth = 3;
				StructureHalfFill = true;
				StructureFillPct = 60;

				// Readout
				ShowReadout = false;
				ReadoutCorner = EvansStackCorner.TopLeft;
				ReadoutMaxMarks = 12;

				// Volume
				NormalizeByTimeOfDay = true;
				LookbackSessions = 10;
				MinSamples = 3;
				ProjectFormingBar = true;
				VerdictBandPct = 15;

				// Effort vs result
				ShowEffortMarks = true;
				HighVolMult = 1.5;
				BigRangeMult = 1.5;
				AbsorbRatio = 2.0;
				VacuumRatio = 0.5;
				RangePeriod = 20;
				KeepLiveMarks = true;
				EffortOffsetTicks = 6;
				AbsorbColor = FrozenBrush(0xFF, 0xA5, 0x00);
				VacuumColor = FrozenBrush(0x4A, 0x6F, 0xA5);
				ClimaxColor = FrozenBrush(0xFF, 0x4D, 0xFF);

				// Delta
				UseDelta = true;
				DeltaFlagColor = FrozenBrush(0xFF, 0xD7, 0x00);
				DeltaFlagOffsetTicks = 4;

				// Colors
				UpColor = FrozenBrush(0x2E, 0xCC, 0x71);
				DownColor = FrozenBrush(0xFF, 0x4D, 0x4D);
				LineOpacityPct = 100;

				DebugLogging = false;
			}
			else if (State == State.Configure)
			{
				// The 1-tick series comes first (BarsArray[1]) as Order Flow+'s cumulative delta expects; the
				// middle and top timeframes follow.
				if (UseDelta)
					AddDataSeries(BarsPeriodType.Tick, 1);
				AddDataSeries(BarsPeriodType.Minute, MidMinutes);
				AddDataSeries(BarsPeriodType.Minute, TopMinutes);
			}
			else if (State == State.DataLoaded)
			{
				tickSeries = UseDelta ? 1 : -1;
				int midSeries = UseDelta ? 2 : 1;
				if (UseDelta)
					cumulativeDelta = OrderFlowCumulativeDelta(CumulativeDeltaType.BidAsk, CumulativeDeltaPeriod.Session, 0);
				lock (sync)
				{
					layers = new Layer[]
					{
						new Layer { Tf = 0, Series = 0, Strength = ChartStrength },
						new Layer { Tf = 1, Series = midSeries, Strength = MidStrength },
						new Layer { Tf = 2, Series = midSeries + 1, Strength = TopStrength },
					};
					for (int t = 0; t < layers.Length; t++)
						EnsureNorm(layers[t], Math.Max(256, BarsArray[layers[t].Series].Count + 64));
					Array.Resize(ref chartCumDelta, Math.Max(256, BarsArray[0].Count + 64));
					runningDelta = 0.0;
					deltaThrough = -1;
					liveMarkBar = -1;
					liveMarkText = null;
					keptMarks.Clear();
					segVersion++;
					markVersion++;
				}
			}
			else if (State == State.Terminated)
			{
				ChartControl chartControl = ChartControl;
				if (chartControl != null)
					chartControl.Dispatcher.InvokeAsync(() => DisposeDx());	// on the UI thread, serialized with OnRender
				else
					DisposeDx();
			}
		}

		// No name on the chart (as EvansSwingVolume): the lines and boxes identify it.
		public override string DisplayName => State == State.SetDefaults ? Name : string.Empty;

		public override void OnRenderTargetChanged()
		{
			DisposeDx();
		}

		#region Calculation

		protected override void OnBarUpdate()
		{
			int bip = BarsInProgress;
			if (bip == tickSeries)
			{
				// Drive the cumulative delta with every tick of the 1-tick series (no lock: touches none of ours).
				if (cumulativeDelta != null)
					cumulativeDelta.Update(cumulativeDelta.BarsArray[tickSeries].Count - 1, tickSeries);
				return;
			}
			lock (sync)
			{
				if (layers == null)
					return;
				if (bip == 0)
				{
					if (CurrentBars[0] < 0)
						return;
					ProcessLayer(layers[0]);
					double dNow = DeltaNow();
					// Every layer's live leg reaches the chart bar that just updated.
					for (int t = 0; t < layers.Length; t++)
					{
						Layer L = layers[t];
						ExtendLive(L);
						UpdateLiveTag(L);
						if (cumulativeDelta != null && ShowArrows(t))
							CheckDivergence(L, dNow);
					}
					return;
				}
				for (int t = 1; t < layers.Length; t++)
				{
					Layer L = layers[t];
					if (bip != L.Series)
						continue;
					if (CurrentBars[bip] < 0)
						return;
					ProcessLayer(L);
					UpdateLiveTag(L);
				}
			}
		}

		// Closed bars of the layer's own series: in history every bar arrives complete; live, a bar closes on
		// the first tick of the next one. Each closed bar gets its relative volume (and, on the chart, its
		// delta), then candidate pivot c = k - Strength is checked (it needs Strength closed bars each side).
		private void ProcessLayer(Layer L)
		{
			Bars b = BarsArray[L.Series];
			int cur = CurrentBars[L.Series];
			int lastClosed = State == State.Historical ? cur : cur - 1;
			int s = Math.Max(1, L.Strength);
			for (int k = L.ProcessedThrough + 1; k <= lastClosed; k++)
			{
				if (b.IsFirstBarOfSessionByIndex(k))
				{
					L.SessionVols.Clear();
					if (L.SessionStarts.Count == 0 || L.SessionStarts[L.SessionStarts.Count - 1] < k)
						L.SessionStarts.Add(k);
				}
				EnsureNorm(L, k + 1);
				L.NormVol[k] = NormalizeClosed(L, k, (double)b.GetVolume(k));
				L.ProcessedThrough = k;
				if (L.Tf == 0)
					AccumulateDelta(k);

				int c = k - s;
				if (c - s < 0)
					continue;
				double hi = b.GetHigh(c), lo = b.GetLow(c);
				bool isHigh = true, isLow = true;
				for (int j = c - s; j <= c + s; j++)
				{
					if (j == c) continue;
					if (b.GetHigh(j) >= hi) isHigh = false;
					if (b.GetLow(j) <= lo) isLow = false;
					if (!isHigh && !isLow) break;
				}
				if (isHigh) AddPivot(L, c, hi, true);
				if (isLow) AddPivot(L, c, lo, false);
			}
		}

		private void AddPivot(Layer L, int bar, double price, bool isHigh)
		{
			List<Pivot> ps = L.Pivots;
			if (ps.Count > 0)
			{
				Pivot last = ps[ps.Count - 1];
				if (last.Bar >= bar)
					return;
				if (last.IsHigh == isHigh)
				{
					// Same kind twice in a row: keep the more extreme one, no new leg; the leg ending on it is re-read.
					bool more = isHigh ? price > last.Price : price < last.Price;
					if (!more)
						return;
					last.Bar = bar;
					last.Price = price;
					Snap(L, last);
					if (L.Tf == 0)
						ClearMarksAt(bar);
					if (L.Legs.Count > 0 && ps.Count >= 2)
					{
						L.Legs.RemoveAt(L.Legs.Count - 1);
						CloseLeg(L, ps[ps.Count - 2], last);
					}
					segVersion++;
					ResetLive(L);
					return;
				}
			}
			var p = new Pivot { Bar = bar, Price = price, IsHigh = isHigh };
			Snap(L, p);
			ps.Add(p);
			if (L.Tf == 0)
				ClearMarksAt(bar);
			if (ps.Count >= 2)
				CloseLeg(L, ps[ps.Count - 2], p);
			segVersion++;
			ResetLive(L);
		}

		private void CloseLeg(Layer L, Pivot from, Pivot to)
		{
			var leg = new Leg { Start = from.Bar, End = to.Bar, Dir = to.IsHigh ? 1 : -1, EndChartBar = to.ChartBar };
			FitLeg(L, leg, false);
			Verdict(L, leg);
			if (L.Tf == 0 && ShowEffortMarks)
				leg.Effort = ClassifyEffort(to.Bar, true);
			L.Legs.Add(leg);
		}

		// Place a pivot on the chart's bars. Chart layer: its own bar. Middle / top: the chart bar inside the
		// pivot bar's time span (after the previous bar's close, up to its own close) with the highest high /
		// lowest low — the same price, since both series are built from the same data.
		private void Snap(Layer L, Pivot p)
		{
			if (L.Tf == 0)
			{
				p.ChartBar = p.Bar;
				p.ChartBarEnd = p.Bar;
				return;
			}
			Bars b = BarsArray[L.Series];
			Bars chart = BarsArray[0];
			DateTime tEnd = b.GetTime(p.Bar);
			DateTime tStart = p.Bar > 0 ? b.GetTime(p.Bar - 1) : DateTime.MinValue;
			int i1 = LastChartBarAtOrBefore(tEnd);
			if (i1 < 0)
			{
				p.ChartBar = -1;		// before the chart's first bar: not drawn
				p.ChartBarEnd = -1;
				return;
			}
			int i0 = FirstChartBarAfter(tStart);
			if (i0 < 0 || i0 > i1)
			{
				p.ChartBar = i1;
				p.ChartBarEnd = i1;
				return;
			}
			int best = i0;
			double bestPrice = p.IsHigh ? chart.GetHigh(i0) : chart.GetLow(i0);
			for (int i = i0 + 1; i <= i1; i++)
			{
				double v = p.IsHigh ? chart.GetHigh(i) : chart.GetLow(i);
				if (p.IsHigh ? v > bestPrice : v < bestPrice)
				{
					best = i;
					bestPrice = v;
				}
			}
			p.ChartBar = best;
			p.ChartBarEnd = i1;
		}

		// Largest chart bar index whose time stamp is at or before t, or -1.
		private int LastChartBarAtOrBefore(DateTime t)
		{
			Bars chart = BarsArray[0];
			int lo = 0, hi = chart.Count - 1, ans = -1;
			while (lo <= hi)
			{
				int mid = lo + (hi - lo) / 2;
				if (chart.GetTime(mid) <= t) { ans = mid; lo = mid + 1; }
				else hi = mid - 1;
			}
			return ans;
		}

		// Smallest chart bar index whose time stamp is after t, or -1.
		private int FirstChartBarAfter(DateTime t)
		{
			Bars chart = BarsArray[0];
			int lo = 0, hi = chart.Count - 1, ans = -1;
			while (lo <= hi)
			{
				int mid = lo + (hi - lo) / 2;
				if (chart.GetTime(mid) > t) { ans = mid; hi = mid - 1; }
				else lo = mid + 1;
			}
			return ans;
		}

		// The last pivot changed: the live leg starts over from it.
		private void ResetLive(Layer L)
		{
			L.LiveExtBar = -1;
			L.Live = null;
			L.LiveTag = null;
			Pivot last = L.Pivots.Count > 0 ? L.Pivots[L.Pivots.Count - 1] : null;
			if (last == null || last.ChartBarEnd < 0)
			{
				L.LiveFrom = -1;
				return;
			}
			L.LiveFrom = last.ChartBarEnd + 1;
			L.LiveScanned = L.LiveFrom;
			ExtendLive(L);
		}

		// Live leg: from the last pivot to the chart bar holding the extreme since (highest high after a pivot
		// low, lowest low after a pivot high). Re-reads the last scanned bar because it may still be forming.
		private void ExtendLive(Layer L)
		{
			if (L.LiveFrom < 0 || L.Pivots.Count == 0)
				return;
			int cur = CurrentBars[0];
			if (cur < L.LiveFrom)
				return;
			Pivot last = L.Pivots[L.Pivots.Count - 1];
			Bars chart = BarsArray[0];
			bool up = !last.IsHigh;
			bool changed = false;
			for (int i = Math.Max(L.LiveFrom, L.LiveScanned); i <= cur; i++)
			{
				double v = up ? chart.GetHigh(i) : chart.GetLow(i);
				if (L.LiveExtBar < 0 || (up ? v > L.LiveExtPrice : v < L.LiveExtPrice))
				{
					L.LiveExtBar = i;
					L.LiveExtPrice = v;
					changed = true;
				}
			}
			L.LiveScanned = cur;
			if (changed && last.ChartBar >= 0)
				L.Live = new Seg { A = last.ChartBar, PA = last.Price, B = L.LiveExtBar, PB = L.LiveExtPrice, Dir = up ? 1 : -1 };
		}

		// The live leg read as it forms (its own bars from the last pivot through the current one, forming bar
		// projected to full pace live), against the layer's closed legs. Its row sits at the live extreme; on
		// the chart timeframe it carries the live effort word.
		private void UpdateLiveTag(Layer L)
		{
			if (L.Live == null || L.LiveExtBar < 0 || L.Pivots.Count == 0)
			{
				L.LiveTag = null;
				return;
			}
			Pivot last = L.Pivots[L.Pivots.Count - 1];
			Leg leg = L.LiveLeg;
			leg.Start = last.Bar;
			leg.End = Math.Max(last.Bar, CurrentBars[L.Series]);
			leg.Dir = last.IsHigh ? -1 : 1;
			FitLeg(L, leg, State == State.Realtime);
			Verdict(L, leg);
			string effort = L.Tf == 0 ? UpdateLiveMark(L.LiveExtBar, leg.Dir > 0) : null;
			double ratio = double.IsNaN(leg.Ratio) ? double.NaN : Math.Round(leg.Ratio, 1);	// as shown: no new row for invisible changes
			BoxRow old = L.LiveTag;
			if (old != null && old.Bar == L.LiveExtBar && old.Kind == leg.Kind && old.Dir == leg.Dir && old.Effort == effort
				&& old.Structure == leg.Structure && (old.Ratio == ratio || (double.IsNaN(old.Ratio) && double.IsNaN(ratio))))
				return;
			L.LiveTag = new BoxRow
			{
				Bar = L.LiveExtBar, Above = leg.Dir > 0, Dir = leg.Dir, Kind = leg.Kind, Ratio = ratio, Structure = leg.Structure,
				Live = true, Tf = L.Tf, Effort = effort
			};
		}

		#endregion

		#region Volume

		// Relative volume of a closed bar: raw / median of the same time slot over prior sessions.
		// Fallback with too few samples: raw / median of this session so far. Off: raw volume.
		private double NormalizeClosed(Layer L, int k, double v)
		{
			if (!NormalizeByTimeOfDay)
			{
				L.SessionVols.Add(v);
				return v;
			}
			DateTime t = BarsArray[L.Series].GetTime(k);
			int slot = t.Hour * 60 + t.Minute;
			List<double> samples;
			if (!L.SlotSamples.TryGetValue(slot, out samples))
			{
				samples = new List<double>();
				L.SlotSamples[slot] = samples;
			}
			double med;
			if (samples.Count >= Math.Max(1, MinSamples))
				med = Median(samples);
			else
				med = L.SessionVols.Count > 0 ? Median(L.SessionVols) : v;

			samples.Add(v);
			while (samples.Count > Math.Max(1, LookbackSessions))
				samples.RemoveAt(0);
			L.SessionVols.Add(v);

			return med > 0.0 ? v / med : 1.0;
		}

		// Relative volume of a bar not yet closed / processed (no sample added); 'project' scales the forming
		// bar up to full-bar pace.
		private double NormalizeLive(Layer L, int k, double v, bool project)
		{
			if (project)
				v = ProjectToPace(L, k, v);
			if (!NormalizeByTimeOfDay)
				return v;
			DateTime t = BarsArray[L.Series].GetTime(k);
			int slot = t.Hour * 60 + t.Minute;
			List<double> samples;
			double med;
			if (L.SlotSamples.TryGetValue(slot, out samples) && samples.Count >= Math.Max(1, MinSamples))
				med = Median(samples);
			else
				med = L.SessionVols.Count > 0 ? Median(L.SessionVols) : v;
			return med > 0.0 ? v / med : 1.0;
		}

		// Live, minute bars: scale a forming bar's volume up to full-bar pace so a half-formed bar doesn't
		// read as thin.
		private double ProjectToPace(Layer L, int k, double v)
		{
			if (!ProjectFormingBar || State != State.Realtime)
				return v;
			Bars b = BarsArray[L.Series];
			if (b.BarsPeriod.BarsPeriodType != BarsPeriodType.Minute)
				return v;
			double period = b.BarsPeriod.Value * 60.0;
			double remaining = (b.GetTime(k) - NinjaTrader.Core.Globals.Now).TotalSeconds;
			double frac = 1.0 - remaining / period;
			if (frac > 0.2 && frac < 1.0)
				v = v / frac;
			return v;
		}

		// Volume per bar over the leg's bars, cut at the last session start inside the leg (a leg across the
		// close says nothing about volume).
		private void FitLeg(Layer L, Leg leg, bool live)
		{
			int s = leg.Start + 1, e = leg.End;
			int cut = LastSessionStartAtOrBefore(L, e);
			if (cut > s)
				s = cut;
			leg.AvgNorm = 0.0;
			int n = e - s + 1;
			if (n < 1)
				return;
			Bars b = BarsArray[L.Series];
			int cur = CurrentBars[L.Series];
			double sum = 0.0;
			for (int bar = s; bar <= e; bar++)
			{
				if (bar <= L.ProcessedThrough)
					sum += L.NormVol[bar];
				else
					sum += NormalizeLive(L, bar, (double)b.GetVolume(bar), live && bar == cur);
			}
			leg.AvgNorm = sum / n;
		}

		// gaining / even / fading against the previous same-direction leg; against the structure,
		// weak / plain / strong pullback against the impulse just before.
		private void Verdict(Layer L, Leg leg)
		{
			leg.Kind = -1;
			leg.Ratio = double.NaN;
			leg.Structure = 0;
			if (leg.AvgNorm <= 0.0)
				return;
			List<Leg> legs = L.Legs;
			Leg prevSame = null, prevOpp = null;
			for (int i = legs.Count - 1; i >= 0; i--)
			{
				if (prevOpp == null && legs[i].Dir == -leg.Dir) prevOpp = legs[i];
				if (prevSame == null && legs[i].Dir == leg.Dir) prevSame = legs[i];
				if (prevOpp != null && prevSame != null) break;
			}

			int structure = Structure(L);
			leg.Structure = structure;
			bool counter = (structure == 1 && leg.Dir == -1) || (structure == -1 && leg.Dir == 1);
			double band = VerdictBandPct / 100.0;

			if (counter && prevOpp != null && prevOpp.AvgNorm > 0.0)
			{
				double r = leg.AvgNorm / prevOpp.AvgNorm;
				leg.Ratio = r;
				leg.Kind = r <= 1.0 - band ? 3 : r >= 1.0 + band ? 4 : 5;
				return;
			}
			if (prevSame != null && prevSame.AvgNorm > 0.0)
			{
				double r = leg.AvgNorm / prevSame.AvgNorm;
				leg.Ratio = r;
				leg.Kind = r >= 1.0 + band ? 0 : r <= 1.0 - band ? 1 : 2;
			}
		}

		// +1 bull (higher pivot highs and higher pivot lows), -1 bear, 0 none — from the layer's last two of each.
		private static int Structure(Layer L)
		{
			List<Pivot> pivots = L.Pivots;
			double h0 = double.NaN, h1 = double.NaN, l0 = double.NaN, l1 = double.NaN;
			for (int i = pivots.Count - 1; i >= 0; i--)
			{
				Pivot p = pivots[i];
				if (p.IsHigh)
				{
					if (double.IsNaN(h1)) h1 = p.Price;
					else if (double.IsNaN(h0)) h0 = p.Price;
				}
				else
				{
					if (double.IsNaN(l1)) l1 = p.Price;
					else if (double.IsNaN(l0)) l0 = p.Price;
				}
				if (!double.IsNaN(h0) && !double.IsNaN(l0)) break;
			}
			if (double.IsNaN(h0) || double.IsNaN(l0))
				return 0;
			if (h1 > h0 && l1 > l0) return 1;
			if (h1 < h0 && l1 < l0) return -1;
			return 0;
		}

		// Latest recorded session start of the layer at or before 'bar' (-1 when none).
		private static int LastSessionStartAtOrBefore(Layer L, int bar)
		{
			List<int> starts = L.SessionStarts;
			int lo = 0, hi = starts.Count;
			while (lo < hi)
			{
				int mid = lo + (hi - lo) / 2;
				if (starts[mid] <= bar) lo = mid + 1; else hi = mid;
			}
			return lo > 0 ? starts[lo - 1] : -1;
		}

		private static double Median(List<double> xs)
		{
			var a = xs.ToArray();
			Array.Sort(a);
			int n = a.Length;
			return n % 2 == 1 ? a[n / 2] : 0.5 * (a[n / 2 - 1] + a[n / 2]);
		}

		private static void EnsureNorm(Layer L, int needed)
		{
			if (L.NormVol.Length >= needed)
				return;
			Array.Resize(ref L.NormVol, Math.Max(needed, L.NormVol.Length * 2));
		}

		#endregion

		#region Effort vs result (chart timeframe)

		// Effort = relative volume, result = relative range (against the average range of the RangePeriod chart
		// bars before); effort / result is the ratio the marks read. Null when the bar is ordinary.
		private string ClassifyEffort(int bar, bool confirmedPivot)
		{
			double avgRange = AvgRangeBefore(bar);
			if (avgRange <= 0.0)
				return null;
			Bars chart = BarsArray[0];
			double result = (chart.GetHigh(bar) - chart.GetLow(bar)) / avgRange;
			double effort = RelativeVolumeChart(bar);
			double ratio = effort / Math.Max(result, 0.1);
			if (effort >= HighVolMult && result >= BigRangeMult)
				return confirmedPivot ? "CLIMAX" : "DRIVE";
			if (effort >= 1.0 && ratio >= AbsorbRatio)
				return "ABSORB";
			if (result >= 1.0 && ratio <= VacuumRatio)
				return "VACUUM";
			return null;
		}

		private double AvgRangeBefore(int bar)
		{
			Bars chart = BarsArray[0];
			int n = Math.Max(1, RangePeriod), cnt = 0;
			double sum = 0.0;
			for (int i = bar - 1; i >= 0 && cnt < n; i--, cnt++)
				sum += chart.GetHigh(i) - chart.GetLow(i);
			return cnt >= 5 ? sum / cnt : 0.0;
		}

		// Chart bar's relative volume (time-of-day normalized), or raw against the RangePeriod bars before when
		// normalization is off (NormVol then holds raw volume).
		private double RelativeVolumeChart(int bar)
		{
			Layer L = layers[0];
			bool closed = bar <= L.ProcessedThrough;
			bool forming = State == State.Realtime && bar == CurrentBars[0];
			if (NormalizeByTimeOfDay)
				return closed ? L.NormVol[bar] : NormalizeLive(L, bar, (double)BarsArray[0].GetVolume(bar), forming);
			double raw = closed ? L.NormVol[bar] : (forming ? ProjectToPace(L, bar, (double)BarsArray[0].GetVolume(bar)) : (double)BarsArray[0].GetVolume(bar));
			int n = Math.Max(1, RangePeriod), cnt = 0;
			double sum = 0.0;
			for (int i = Math.Min(bar, L.ProcessedThrough + 1) - 1; i >= 0 && cnt < n; i--, cnt++)
				sum += L.NormVol[i];
			return cnt >= 5 && sum > 0.0 ? raw / (sum / cnt) : 1.0;
		}

		// Effort word on the bar holding the chart timeframe's live extreme. When the extreme moves on, a closed
		// bar that had a word keeps it as its own box (Keep Live Marks).
		private string UpdateLiveMark(int ext, bool up)
		{
			string effort = ShowEffortMarks ? ClassifyEffort(ext, false) : null;
			if (liveMarkBar >= 0 && liveMarkBar != ext)
				ReleaseLiveMark();
			if (effort != null)
			{
				liveMarkBar = ext;
				liveMarkText = effort;
				liveMarkUp = up;
			}
			else if (liveMarkBar == ext)
			{
				liveMarkBar = -1;		// the forming bar no longer qualifies
				liveMarkText = null;
			}
			return effort;
		}

		private void ReleaseLiveMark()
		{
			if (KeepLiveMarks && liveMarkText != null && liveMarkBar >= 0 && liveMarkBar <= layers[0].ProcessedThrough)
			{
				keptMarks[liveMarkBar] = new BoxRow
				{
					Bar = liveMarkBar, Above = liveMarkUp, Dir = liveMarkUp ? 1 : -1, Kind = -1,
					Live = false, Tf = -1, Effort = liveMarkText, EffortOnly = true
				};
				markVersion++;
			}
			liveMarkBar = -1;
			liveMarkText = null;
		}

		// A chart-timeframe pivot confirmed on this bar: its box (with CLIMAX / ABSORB / VACUUM) replaces any
		// live or kept mark there.
		private void ClearMarksAt(int bar)
		{
			if (liveMarkBar == bar)
			{
				liveMarkBar = -1;
				liveMarkText = null;
			}
			if (keptMarks.Remove(bar))
				markVersion++;
		}

		#endregion

		#region Delta

		// Bar delta of each closed chart bar added to a running total that never resets, so the net delta
		// between any two bars (also across the session break) is a difference of two entries.
		private void AccumulateDelta(int k)
		{
			if (chartCumDelta.Length < k + 1)
				Array.Resize(ref chartCumDelta, Math.Max(k + 1, chartCumDelta.Length * 2));
			if (cumulativeDelta != null)
			{
				int ago = CurrentBars[0] - k;
				if (ago >= 0 && cumulativeDelta.DeltaClose.IsValidDataPoint(ago) && cumulativeDelta.DeltaOpen.IsValidDataPoint(ago))
					runningDelta += cumulativeDelta.DeltaClose[ago] - cumulativeDelta.DeltaOpen[ago];
			}
			chartCumDelta[k] = runningDelta;
			deltaThrough = k;
		}

		// Running delta now: through the current bar when it is already processed (history), otherwise through
		// the last closed bar plus the forming bar so far.
		private double DeltaNow()
		{
			if (cumulativeDelta == null)
				return 0.0;
			int cur = CurrentBars[0];
			if (cur <= deltaThrough)
				return chartCumDelta[cur];
			double d = deltaThrough >= 0 ? chartCumDelta[deltaThrough] : 0.0;
			if (cumulativeDelta.DeltaClose.IsValidDataPoint(0) && cumulativeDelta.DeltaOpen.IsValidDataPoint(0))
				d += cumulativeDelta.DeltaClose[0] - cumulativeDelta.DeltaOpen[0];
			return d;
		}

		// Price past the layer's last pivot of the opposite kind (the one before its last pivot) while the net
		// delta since that pivot points the other way. One arrow per leg: it moves to the newest bar that qualifies.
		private void CheckDivergence(Layer L, double dNow)
		{
			if (L.Pivots.Count < 2)
				return;
			Pivot prev = L.Pivots[L.Pivots.Count - 2];
			if (prev.ChartBar < 0 || prev.ChartBar > deltaThrough)
				return;
			int cur = CurrentBars[0];
			Bars chart = BarsArray[0];
			double dThen = chartCumDelta[prev.ChartBar];
			bool hit = prev.IsHigh
				? chart.GetHigh(cur) > prev.Price && dNow < dThen
				: chart.GetLow(cur) < prev.Price && dNow > dThen;
			if (!hit)
				return;
			Arrow a = L.CurArrow;
			bool sameLeg = a != null && a.Key == prev.Bar;
			if (sameLeg && a.Bar == cur)
				return;
			var na = new Arrow { Bar = cur, Down = prev.IsHigh, Tf = L.Tf, Key = prev.Bar };
			if (sameLeg)
				L.Arrows[L.Arrows.Count - 1] = na;
			else
				L.Arrows.Add(na);
			L.CurArrow = na;
			markVersion++;
		}

		#endregion

		#region Snapshot and auto scale

		// Copy what the render thread draws (rebuilt only when it changed; live legs and rows every time).
		private void RefreshSnapshot()
		{
			lock (sync)
			{
				if (layers == null)
					return;
				if (snapVersion != segVersion)
				{
					for (int t = 0; t < 3; t++)
					{
						snapSegs[t] = BuildSegs(layers[t]);
						snapTags[t] = BuildTags(layers[t]);
						snapPivotBars[t] = BuildPivotBars(layers[t]);
					}
					snapVersion = segVersion;
				}
				if (snapMarkVersion != markVersion)
				{
					for (int t = 0; t < 3; t++)
						snapArrows[t] = layers[t].Arrows.ToArray();
					var kept = new BoxRow[keptMarks.Count];
					keptMarks.Values.CopyTo(kept, 0);
					Array.Sort(kept, (a, b) => a.Bar.CompareTo(b.Bar));
					snapKept = kept;
					snapMarkVersion = markVersion;
				}
				for (int t = 0; t < 3; t++)
				{
					snapLive[t] = layers[t].Live;
					snapLiveTags[t] = layers[t].LiveTag;
				}
				if (DebugLogging && !debugPrinted && ChartBars != null)
				{
					debugPrinted = true;
					PrintDebug();
				}
			}
		}

		// Auto scale: the visible bars' range, widened so every visible box and arrow group fits. Their height
		// is in pixels, so the price it needs depends on the range itself: a few rounds of range -> price per
		// pixel -> range settle it (the panel height comes from the last render).
		public override void OnCalculateMinMax()
		{
			try
			{
				if (ChartBars == null || layers == null || BarsArray == null || BarsArray.Length == 0)
					return;
				Bars primary = BarsArray[0];
				int from = ChartBars.FromIndex, to = Math.Min(ChartBars.ToIndex, primary.Count - 1);
				if (from < 0 || to < from)
					return;
				double lo = double.MaxValue, hi = double.MinValue;
				for (int i = from; i <= to; i++)
				{
					lo = Math.Min(lo, primary.GetLow(i));
					hi = Math.Max(hi, primary.GetHigh(i));
				}
				if (lo > hi)
					return;

				RefreshSnapshot();
				BuildNeeds(primary, from, to);
				double top = hi, bot = lo;
				for (int round = 0; round < 6; round++)
				{
					double ppp = lastPanelPx > 1f ? (top - bot) / lastPanelPx : 0.0;
					double nt = hi, nb = lo;
					for (int i = 0; i < needs.Count; i++)
					{
						Need n = needs[i];
						if (n.Above)
							nt = Math.Max(nt, n.Base + n.Off + n.Px * ppp);
						else
							nb = Math.Min(nb, n.Base - n.Off - n.Px * ppp);
					}
					if (nt - nb > 5.0 * Math.Max(hi - lo, TickSize))
					{
						top = Math.Max(top, nt);		// a stack taller than the panel can't fit; stop widening
						bot = Math.Min(bot, nb);
						break;
					}
					top = nt;
					bot = nb;
				}
				MinValue = bot;
				MaxValue = top;
			}
			catch (Exception ex)
			{
				if (scaleError != ex.Message)
				{
					scaleError = ex.Message;
					Print("EvansSwingVolumeStack v" + Version + " auto scale error: " + ex);
				}
			}
		}

		// Room each visible arrow group and box needs beyond its bar's high / low (same layout as the render).
		private void BuildNeeds(Bars primary, int from, int to)
		{
			needs.Clear();
			arrowExtent.Clear();
			CollectArrows(from, to);
			float gap = 2f * dpiScale;
			int i0 = 0;
			while (i0 < arrowBuf.Count)
			{
				Arrow first = arrowBuf[i0];
				int i1 = i0 + 1;
				float px = 0f;
				px += ArrowPx(first.Tf) + gap;
				while (i1 < arrowBuf.Count && arrowBuf[i1].Bar == first.Bar && arrowBuf[i1].Down == first.Down)
				{
					px += ArrowPx(arrowBuf[i1].Tf) + gap;
					i1++;
				}
				if (first.Bar >= 0 && first.Bar < primary.Count)
				{
					arrowExtent[GroupKey(first.Bar, first.Down)] = px;
					needs.Add(new Need
					{
						Base = first.Down ? primary.GetHigh(first.Bar) : primary.GetLow(first.Bar),
						Above = first.Down, Off = DeltaFlagOffsetTicks * TickSize, Px = px
					});
				}
				i0 = i1;
			}

			CollectRows(from, to);
			float pad = 4f * dpiScale;
			float lineH = lastLineH > 0f ? lastLineH : TagFontSize * 1.35f * dpiScale;
			i0 = 0;
			while (i0 < rowBuf.Count)
			{
				BoxRow first = rowBuf[i0];
				int i1 = i0;
				float px = 0f;
				bool allEffort = true;
				while (i1 < rowBuf.Count && rowBuf[i1].Bar == first.Bar && rowBuf[i1].Above == first.Above)
				{
					px += RowLines(rowBuf[i1]) * lineH + 2f * pad + (i1 > i0 ? gap : 0f);
					allEffort &= rowBuf[i1].EffortOnly;
					i1++;
				}
				if (first.Bar >= 0 && first.Bar < primary.Count)
				{
					double basePrice = first.Above ? primary.GetHigh(first.Bar) : primary.GetLow(first.Bar);
					needs.Add(new Need { Base = basePrice, Above = first.Above, Off = (allEffort ? EffortOffsetTicks : TagOffsetTicks) * TickSize, Px = px });
					float aPx;
					if (arrowExtent.TryGetValue(GroupKey(first.Bar, first.Above), out aPx))
						needs.Add(new Need { Base = basePrice, Above = first.Above, Off = DeltaFlagOffsetTicks * TickSize, Px = aPx + px });
				}
				i0 = i1;
			}
		}

		#endregion

		#region Rendering

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			try
			{
				base.OnRender(chartControl, chartScale);
				if (RenderTarget == null || ChartBars == null || layers == null)
					return;
				int from = ChartBars.FromIndex, to = ChartBars.ToIndex;
				if (from < 0 || to < 0)
					return;

				RefreshSnapshot();

				PresentationSource source = PresentationSource.FromVisual(chartControl);
				dpiScale = source != null && source.CompositionTarget != null
					? (float)source.CompositionTarget.TransformToDevice.M22
					: 1f;
				lastPanelPx = Math.Abs(chartScale.GetYByValue(chartScale.MinValue) - chartScale.GetYByValue(chartScale.MaxValue));

				if (dxUp == null) dxUp = UpColor.ToDxBrush(RenderTarget);
				if (dxDown == null) dxDown = DownColor.ToDxBrush(RenderTarget);
				if (dxWhite == null) dxWhite = System.Windows.Media.Brushes.White.ToDxBrush(RenderTarget);
				if (dxBlack == null) dxBlack = System.Windows.Media.Brushes.Black.ToDxBrush(RenderTarget);
				if (dxArrow == null) dxArrow = DeltaFlagColor.ToDxBrush(RenderTarget);
				if (dxAbsorb == null) dxAbsorb = AbsorbColor.ToDxBrush(RenderTarget);
				if (dxVacuum == null) dxVacuum = VacuumColor.ToDxBrush(RenderTarget);
				if (dxClimax == null) dxClimax = ClimaxColor.ToDxBrush(RenderTarget);

				DrawLines(chartControl, chartScale, from, to);
				DrawArrows(chartControl, chartScale, from, to);
				if (ChartShowLabels || MidShowLabels || TopShowLabels)
					DrawLabels(chartControl, chartScale, from, to);
				if (ShowReadout)
					DrawReadout();
			}
			catch (Exception ex)
			{
				DisposeDx();
				if (renderError != ex.Message)
				{
					renderError = ex.Message;		// once per distinct error, never silent
					Print("EvansSwingVolumeStack v" + Version + " render error: " + ex);
				}
			}
		}

		// Biggest timeframe first, smallest on top. A leg already drawn by a bigger timeframe (same two chart
		// bars, same direction) is skipped, so it shows once in the bigger style.
		private void DrawLines(ChartControl chartControl, ChartScale chartScale, int from, int to)
		{
			float opacity = Math.Max(0.05f, Math.Min(1f, LineOpacityPct / 100f));
			dxUp.Opacity = opacity;
			dxDown.Opacity = opacity;
			drawnKeys.Clear();
			for (int t = 2; t >= 0; t--)
			{
				if (!ShowLines(t))
					continue;
				float width = (float)Math.Max(0.5, LineWidth(t)) * dpiScale;
				SharpDX.Direct2D1.StrokeStyle style = GetStrokeStyle(t, false);
				Seg[] segs = snapSegs[t];
				for (int i = 0; i < segs.Length; i++)
				{
					Seg s = segs[i];
					if (s.A > to)
						break;			// ends are in chart-bar order
					DrawSeg(chartControl, chartScale, s, from, to, width, style);
				}
				if (snapLive[t] != null)
					DrawSeg(chartControl, chartScale, snapLive[t], from, to, width, style);
			}
		}

		private void DrawSeg(ChartControl chartControl, ChartScale chartScale, Seg s, int from, int to, float width, SharpDX.Direct2D1.StrokeStyle style)
		{
			if (s == null || s.A < 0 || s.B < 0)
				return;
			if (Math.Max(s.A, s.B) < from || Math.Min(s.A, s.B) > to)
				return;
			if (!drawnKeys.Add(SegKey(s)))
				return;				// same leg already drawn by a bigger timeframe
			float x0 = chartControl.GetXByBarIndex(ChartBars, s.A);
			float x1 = chartControl.GetXByBarIndex(ChartBars, s.B);
			float y0 = chartScale.GetYByValue(s.PA);
			float y1 = chartScale.GetYByValue(s.PB);
			RenderTarget.DrawLine(new Vector2(x0, y0), new Vector2(x1, y1), s.Dir > 0 ? dxUp : dxDown, width, style);
		}

		private static long SegKey(Seg s)
		{
			return ((long)s.A << 33) | ((long)(uint)s.B << 1) | (s.Dir > 0 ? 1L : 0L);
		}

		private static long GroupKey(int bar, bool above)
		{
			return ((long)bar << 1) | (above ? 1L : 0L);
		}

		// Arrow sizes in render pixels: chart small, middle medium, top large.
		private void ArrowSize(int tf, out float headW, out float headH, out float tail)
		{
			headW = (8f + 2f * tf) * dpiScale;
			headH = (7f + 1.5f * tf) * dpiScale;
			tail = (12f + 4f * tf) * dpiScale;
		}

		private float ArrowPx(int tf)
		{
			float headW, headH, tail;
			ArrowSize(tf, out headW, out headH, out tail);
			return headH + tail;
		}

		// Delta arrows, head toward the bar: down arrows above the high, up arrows below the low. The tail
		// wears the timeframe's line style. Several on one bar stack outward, chart timeframe nearest; the
		// extent of each group is kept so the box can sit beyond it.
		private void DrawArrows(ChartControl chartControl, ChartScale chartScale, int from, int to)
		{
			arrowExtent.Clear();
			CollectArrows(from, to);
			if (arrowBuf.Count == 0)
				return;
			Bars primary = BarsArray[0];
			float gap = 2f * dpiScale;
			float tailW = 2f * dpiScale;
			int i0 = 0;
			while (i0 < arrowBuf.Count)
			{
				Arrow first = arrowBuf[i0];
				int i1 = i0 + 1;
				while (i1 < arrowBuf.Count && arrowBuf[i1].Bar == first.Bar && arrowBuf[i1].Down == first.Down)
					i1++;
				if (first.Bar >= 0 && first.Bar < primary.Count)
				{
					float x = chartControl.GetXByBarIndex(ChartBars, first.Bar);
					double basePrice = first.Down
						? primary.GetHigh(first.Bar) + DeltaFlagOffsetTicks * TickSize
						: primary.GetLow(first.Bar) - DeltaFlagOffsetTicks * TickSize;
					float y0 = chartScale.GetYByValue(basePrice);
					float y = y0;
					float away = first.Down ? -1f : 1f;		// screen direction away from the bar
					for (int i = i0; i < i1; i++)
					{
						Arrow a = arrowBuf[i];
						float headW, headH, tail;
						ArrowSize(a.Tf, out headW, out headH, out tail);
						float baseY = y + away * headH;
						float tailEnd = baseY + away * tail;
						RenderTarget.DrawLine(new Vector2(x, baseY), new Vector2(x, tailEnd), dxArrow,
							a.Tf == 2 ? tailW * 1.25f : tailW, GetStrokeStyle(a.Tf, true));
						using (var geo = new SharpDX.Direct2D1.PathGeometry(NinjaTrader.Core.Globals.D2DFactory))
						{
							using (SharpDX.Direct2D1.GeometrySink sink = geo.Open())
							{
								sink.BeginFigure(new Vector2(x, y), SharpDX.Direct2D1.FigureBegin.Filled);
								sink.AddLine(new Vector2(x - headW / 2f, baseY));
								sink.AddLine(new Vector2(x + headW / 2f, baseY));
								sink.EndFigure(SharpDX.Direct2D1.FigureEnd.Closed);
								sink.Close();
							}
							RenderTarget.FillGeometry(geo, dxArrow);
						}
						y = tailEnd + away * gap;
					}
					arrowExtent[GroupKey(first.Bar, first.Down)] = Math.Abs(y - y0);
				}
				i0 = i1;
			}
		}

		private void CollectArrows(int from, int to)
		{
			arrowBuf.Clear();
			for (int t = 0; t < 3; t++)
			{
				if (!ShowArrows(t))
					continue;
				Arrow[] arr = snapArrows[t];
				for (int i = 0; i < arr.Length; i++)
				{
					Arrow a = arr[i];
					if (a.Bar > to)
						break;
					if (a.Bar >= from)
						arrowBuf.Add(a);
				}
			}
			arrowBuf.Sort(ArrowOrder);
		}

		// One box per chart bar and side: the rows of every timeframe whose leg (closed or live) ends there,
		// biggest timeframe on top, kept effort marks last.
		private void DrawLabels(ChartControl chartControl, ChartScale chartScale, int from, int to)
		{
			Bars primary = BarsArray != null && BarsArray.Length > 0 ? BarsArray[0] : null;
			if (primary == null)
				return;
			CollectRows(from, to);
			if (rowBuf.Count == 0)
				return;

			SharpDX.DirectWrite.TextFormat fmt = GetTextFormat();
			float pad = 4f * dpiScale;
			float bw = Math.Max(1, LabelBorderWidth) * dpiScale;
			float gap = 2f * dpiScale;
			int i0 = 0;
			while (i0 < rowBuf.Count)
			{
				int i1 = i0 + 1;
				while (i1 < rowBuf.Count && rowBuf[i1].Bar == rowBuf[i0].Bar && rowBuf[i1].Above == rowBuf[i0].Above)
					i1++;
				DrawStack(chartControl, chartScale, primary, i0, i1 - i0, fmt, pad, bw, gap);
				i0 = i1;
			}
		}

		// Rows to draw, sorted into stacks. Fold (see the header): a row before the next bigger timeframe's last
		// pivot at or left of the screen's right edge is hidden; live rows never are.
		private void CollectRows(int from, int to)
		{
			rowBuf.Clear();
			Bars primary = BarsArray[0];
			int right = Math.Min(to, primary.Count - 1);
			int pMid = FoldOldLabels && MidShowLabels ? LastPivotBarAtOrBefore(1, right) : -1;
			int pTop = FoldOldLabels && TopShowLabels ? LastPivotBarAtOrBefore(2, right) : -1;
			int foldChart = MidShowLabels ? pMid : pTop;
			int foldMid = pTop;

			for (int t = 0; t < 3; t++)
			{
				if (!ShowLabels(t))
					continue;
				int fold = t == 0 ? foldChart : t == 1 ? foldMid : -1;
				BoxRow[] tags = snapTags[t];
				for (int i = 0; i < tags.Length; i++)
				{
					BoxRow g = tags[i];
					if (g.Bar > to)
						break;
					if (g.Bar < from || g.Bar < fold)
						continue;
					rowBuf.Add(g);
				}
				BoxRow live = snapLiveTags[t];
				if (live != null && live.Bar >= from && live.Bar <= to)
					rowBuf.Add(live);
			}
			if (ChartShowLabels)
			{
				BoxRow[] kept = snapKept;
				for (int i = 0; i < kept.Length; i++)
				{
					BoxRow g = kept[i];
					if (g.Bar > to)
						break;
					if (g.Bar >= from && g.Bar >= foldChart)
						rowBuf.Add(g);
				}
			}
			rowBuf.Sort(RowOrder);
		}

		// Rows share one width so the stack reads as one box; each row keeps its own border. Above a high the
		// stack ends at the anchor; below a low it starts there; either way beyond any delta arrows on that bar.
		// Prices from BarsArray[0] ('Bars' on the render thread can be another series).
		private void DrawStack(ChartControl chartControl, ChartScale chartScale, Bars primary, int start, int count,
			SharpDX.DirectWrite.TextFormat fmt, float pad, float bw, float gap)
		{
			BoxRow first = rowBuf[start];
			if (first.Bar < 0 || first.Bar >= primary.Count)
				return;
			var layouts = new SharpDX.DirectWrite.TextLayout[count];
			try
			{
				float maxW = 0f, total = 0f;
				bool allEffort = true;
				for (int i = 0; i < count; i++)
				{
					BoxRow g = rowBuf[start + i];
					layouts[i] = new SharpDX.DirectWrite.TextLayout(NinjaTrader.Core.Globals.DirectWriteFactory, RowText(g), fmt, 2000f, 400f);
					maxW = Math.Max(maxW, layouts[i].Metrics.Width);
					total += layouts[i].Metrics.Height + 2f * pad;
					if (RowLines(g) == 1)
						lastLineH = layouts[i].Metrics.Height;
					allEffort &= g.EffortOnly;
				}
				total += gap * (count - 1);
				float w = maxW + 2f * pad;
				double barPrice = first.Above ? primary.GetHigh(first.Bar) : primary.GetLow(first.Bar);
				double off = (allEffort ? EffortOffsetTicks : TagOffsetTicks) * TickSize;
				float y = chartScale.GetYByValue(first.Above ? barPrice + off : barPrice - off);
				float ext;
				if (arrowExtent.TryGetValue(GroupKey(first.Bar, first.Above), out ext))
				{
					double aOff = DeltaFlagOffsetTicks * TickSize;
					float ya = chartScale.GetYByValue(first.Above ? barPrice + aOff : barPrice - aOff);
					y = first.Above ? Math.Min(y, ya - ext) : Math.Max(y, ya + ext);
				}
				float x = chartControl.GetXByBarIndex(ChartBars, first.Bar);
				float left = x - w / 2f;
				float top = first.Above ? y - total : y;
				for (int i = 0; i < count; i++)
				{
					BoxRow g = rowBuf[start + i];
					SharpDX.DirectWrite.TextLayout layout = layouts[i];
					float h = layout.Metrics.Height + 2f * pad;
					layout.MaxWidth = maxW + 1f;			// the format centers each row inside the stack's width
					var rect = new SharpDX.RectangleF(left, top, w, h);
					RenderTarget.FillRectangle(rect, dxBlack);
					// v0.4.3: a left-to-right gradient from the leg's own direction color to the trend's color: a BOUNCE in a
					// bearish trend fades green to red, a DIP in a bullish trend red to green, a leg with the trend is solid.
					// Range rows (no trend) stay black.
					if (StructureHalfFill && !g.EffortOnly && g.Kind >= 0 && g.Structure != 0)
					{
						var stops = new SharpDX.Direct2D1.GradientStop[]
						{
							new SharpDX.Direct2D1.GradientStop { Position = 0f, Color = ColorOf(g.Dir > 0 ? UpColor : DownColor) },
							new SharpDX.Direct2D1.GradientStop { Position = 1f, Color = ColorOf(g.Structure > 0 ? UpColor : DownColor) }
						};
						using (var coll = new SharpDX.Direct2D1.GradientStopCollection(RenderTarget, stops))
						using (var grad = new SharpDX.Direct2D1.LinearGradientBrush(RenderTarget,
							new SharpDX.Direct2D1.LinearGradientBrushProperties { StartPoint = new Vector2(left, top), EndPoint = new Vector2(left + w, top) }, coll))
						{
							grad.Opacity = StructureFillPct / 100f;
							RenderTarget.FillRectangle(rect, grad);
						}
					}
					SharpDX.Direct2D1.Brush border = RowBorder(g);
					border.Opacity = g.EffortOnly ? 1f : (float)ShadeOpacity(g.Kind);
					RenderTarget.DrawRectangle(rect, border, bw);
					RenderTarget.DrawTextLayout(new Vector2(left + pad, top + pad), layout, dxWhite);
					top += h + gap;
				}
			}
			finally
			{
				for (int i = 0; i < layouts.Length; i++)
					if (layouts[i] != null)
						layouts[i].Dispose();
			}
		}

		private static SharpDX.Color4 ColorOf(System.Windows.Media.Brush b)
		{
			var s = b as System.Windows.Media.SolidColorBrush;
			System.Windows.Media.Color c = s != null ? s.Color : System.Windows.Media.Colors.Gray;
			return new SharpDX.Color4(c.R / 255f, c.G / 255f, c.B / 255f, 1f);
		}

		// Optional readout in a chart corner: one row per timeframe, biggest on top, live legs only. A line sample
		// (the timeframe's style, the live leg's color), the live verdict, then the legs one timeframe down since
		// this timeframe's last pivot: up / down triangles in the direction color, shade = their verdict, hollow =
		// still forming.
		private void DrawReadout()
		{
			if (ChartPanel == null)
				return;
			SharpDX.DirectWrite.TextFormat fmt = GetTextFormat();
			float pad = 6f * dpiScale, gap = 6f * dpiScale, rowGap = 4f * dpiScale, margin = 8f * dpiScale;
			float sampleW = 26f * dpiScale;
			int maxMarks = Math.Max(1, ReadoutMaxMarks);
			var layouts = new SharpDX.DirectWrite.TextLayout[3];
			var kids = new BoxRow[3][];
			try
			{
				float textW = 0f, lineH = 0f;
				int maxKids = 0;
				for (int r = 0; r < 3; r++)
				{
					int t = 2 - r;
					BoxRow live = snapLiveTags[t];
					string text = ReadoutName(t) + "  " + (live != null ? RowVerdict(live) : "-");
					layouts[r] = new SharpDX.DirectWrite.TextLayout(NinjaTrader.Core.Globals.DirectWriteFactory, text, fmt, 2000f, 400f);
					textW = Math.Max(textW, layouts[r].Metrics.Width);
					lineH = Math.Max(lineH, layouts[r].Metrics.Height);
					kids[r] = t > 0 ? ChildLegs(t, maxMarks) : new BoxRow[0];
					maxKids = Math.Max(maxKids, kids[r].Length);
				}
				float mark = lineH * 0.55f, markGap = 4f * dpiScale;
				float marksW = maxKids > 0 ? gap + maxKids * (mark + markGap) : 0f;
				float w = pad + sampleW + gap + textW + marksW + pad;
				float h = pad + 3f * lineH + 2f * rowGap + pad;
				bool left = ReadoutCorner == EvansStackCorner.TopLeft || ReadoutCorner == EvansStackCorner.BottomLeft;
				bool top = ReadoutCorner == EvansStackCorner.TopLeft || ReadoutCorner == EvansStackCorner.TopRight;
				float x0 = left ? ChartPanel.X + margin : ChartPanel.X + ChartPanel.W - margin - w;
				float y0 = top ? ChartPanel.Y + margin : ChartPanel.Y + ChartPanel.H - margin - h;

				var panel = new SharpDX.RectangleF(x0, y0, w, h);
				dxBlack.Opacity = 0.85f;
				RenderTarget.FillRectangle(panel, dxBlack);
				dxBlack.Opacity = 1f;
				dxWhite.Opacity = 0.35f;
				RenderTarget.DrawRectangle(panel, dxWhite, 1f * dpiScale);
				dxWhite.Opacity = 1f;

				for (int r = 0; r < 3; r++)
				{
					int t = 2 - r;
					BoxRow live = snapLiveTags[t];
					float rowY = y0 + pad + r * (lineH + rowGap);
					float midY = rowY + lineH / 2f;
					float x = x0 + pad;
					SharpDX.Direct2D1.Brush dirBrush = live == null ? dxWhite : live.Dir > 0 ? dxUp : dxDown;
					dirBrush.Opacity = 1f;
					RenderTarget.DrawLine(new Vector2(x, midY), new Vector2(x + sampleW, midY), dirBrush,
						(float)Math.Max(0.5, LineWidth(t)) * dpiScale, GetStrokeStyle(t, false));
					x += sampleW + gap;
					SharpDX.DirectWrite.TextLayout layout = layouts[r];
					layout.MaxWidth = layout.Metrics.Width + 1f;		// left-aligned: the format centers inside this width
					RenderTarget.DrawTextLayout(new Vector2(x, rowY), layout, dxWhite);
					x += textW + gap;
					BoxRow[] k = kids[r];
					for (int i = 0; i < k.Length; i++)
					{
						DrawMark(x + mark / 2f, midY, mark, k[i]);
						x += mark + markGap;
					}
				}
			}
			finally
			{
				for (int i = 0; i < layouts.Length; i++)
					if (layouts[i] != null)
						layouts[i].Dispose();
			}
		}

		// Legs one timeframe down since timeframe t's last pivot (closed ones, then the live one), the newest 'max'.
		private BoxRow[] ChildLegs(int t, int max)
		{
			childBuf.Clear();
			int[] pb = snapPivotBars[t];
			if (pb.Length == 0 || pb[pb.Length - 1] < 0)
				return new BoxRow[0];
			int p = pb[pb.Length - 1];
			BoxRow[] closed = snapTags[t - 1];
			int i = closed.Length - 1;
			while (i >= 0 && closed[i].Bar > p)
				i--;
			for (int k = i + 1; k < closed.Length; k++)
				childBuf.Add(closed[k]);
			int[] cpb = snapPivotBars[t - 1];
			BoxRow live = snapLiveTags[t - 1];
			if (live != null && cpb.Length > 0 && cpb[cpb.Length - 1] >= p)
				childBuf.Add(live);
			int skip = Math.Max(0, childBuf.Count - max);
			var arr = new BoxRow[childBuf.Count - skip];
			for (int k = 0; k < arr.Length; k++)
				arr[k] = childBuf[skip + k];
			return arr;
		}

		// Up / down triangle in the leg's direction color at its verdict's shade; hollow while the leg is live.
		private void DrawMark(float cx, float cy, float size, BoxRow g)
		{
			float hs = size / 2f;
			bool up = g.Dir > 0;
			SharpDX.Direct2D1.Brush b = up ? dxUp : dxDown;
			b.Opacity = (float)ShadeOpacity(g.Kind);
			using (var geo = new SharpDX.Direct2D1.PathGeometry(NinjaTrader.Core.Globals.D2DFactory))
			{
				using (SharpDX.Direct2D1.GeometrySink sink = geo.Open())
				{
					sink.BeginFigure(new Vector2(cx, up ? cy - hs : cy + hs), SharpDX.Direct2D1.FigureBegin.Filled);
					sink.AddLine(new Vector2(cx - hs, up ? cy + hs : cy - hs));
					sink.AddLine(new Vector2(cx + hs, up ? cy + hs : cy - hs));
					sink.EndFigure(SharpDX.Direct2D1.FigureEnd.Closed);
					sink.Close();
				}
				if (g.Live)
					RenderTarget.DrawGeometry(geo, b, 1.5f * dpiScale);
				else
					RenderTarget.FillGeometry(geo, b);
			}
			b.Opacity = 1f;
		}

		private string ReadoutName(int t)
		{
			if (t == 1) return MidMinutes + "m";
			if (t == 2) return TopMinutes + "m";
			var bp = BarsArray[0].BarsPeriod;
			return bp.BarsPeriodType == BarsPeriodType.Minute ? bp.Value + "m" : "chart";
		}

		// Direction color; a kept mark wears its effort color (DRIVE the direction color).
		private SharpDX.Direct2D1.Brush RowBorder(BoxRow g)
		{
			if (g.EffortOnly)
			{
				if (g.Effort == "ABSORB") return dxAbsorb;
				if (g.Effort == "VACUUM") return dxVacuum;
				if (g.Effort == "CLIMAX") return dxClimax;
			}
			return g.Dir > 0 ? dxUp : dxDown;
		}

		// Largest pivot chart bar of layer t at or before 'bar' (-1 when none). Pivot bars are ascending.
		private int LastPivotBarAtOrBefore(int t, int bar)
		{
			int[] bars = snapPivotBars[t];
			int lo = 0, hi = bars.Length - 1, ans = -1;
			while (lo <= hi)
			{
				int mid = lo + (hi - lo) / 2;
				if (bars[mid] <= bar) { ans = bars[mid]; lo = mid + 1; }
				else hi = mid - 1;
			}
			return ans;
		}

		private static Seg[] BuildSegs(Layer L)
		{
			List<Pivot> ps = L.Pivots;
			if (ps.Count < 2)
				return new Seg[0];
			var arr = new Seg[ps.Count - 1];
			for (int i = 1; i < ps.Count; i++)
			{
				Pivot a = ps[i - 1], b = ps[i];
				arr[i - 1] = new Seg { A = a.ChartBar, PA = a.Price, B = b.ChartBar, PB = b.Price, Dir = b.IsHigh ? 1 : -1 };
			}
			return arr;
		}

		private static BoxRow[] BuildTags(Layer L)
		{
			List<Leg> legs = L.Legs;
			var list = new List<BoxRow>(legs.Count);
			for (int i = 0; i < legs.Count; i++)
			{
				Leg leg = legs[i];
				if (leg.EndChartBar < 0)
					continue;
				list.Add(new BoxRow
				{
					Bar = leg.EndChartBar, Above = leg.Dir > 0, Dir = leg.Dir, Kind = leg.Kind, Ratio = leg.Ratio, Structure = leg.Structure,
					Live = false, Tf = L.Tf, Effort = leg.Effort
				});
			}
			return list.ToArray();
		}

		private static int[] BuildPivotBars(Layer L)
		{
			List<Pivot> ps = L.Pivots;
			var arr = new int[ps.Count];
			for (int i = 0; i < ps.Count; i++)
				arr[i] = ps[i].ChartBar;
			return arr;
		}

		// "45m fading", "15m DIP weak so far", "gaining" + effort word on a second line (chart rows); a kept mark is
		// just its effort word. v0.4.1: no UP / DOWN in the boxes (the border color is the direction).
		private string RowText(BoxRow g)
		{
			if (g.EffortOnly)
				return g.Effort;
			string text = g.Tf == 1 ? MidMinutes + "m" : g.Tf == 2 ? TopMinutes + "m" : string.Empty;
			string verdict = RowVerdict(g, false);
			if (verdict.Length > 0)
				text += (text.Length > 0 ? " " : string.Empty) + verdict;
			if (g.Live)
				text += (text.Length > 0 ? " " : string.Empty) + "so far";
			if (!string.IsNullOrEmpty(g.Effort))
				text += "\n" + g.Effort;
			return text;
		}

		// The verdict with the optional ratio ("x1.3") and structure ("bull") — none when there was nothing to
		// compare against.
		private string RowVerdict(BoxRow g, bool directionWord = true)
		{
			string text = LabelText(g.Dir, g.Kind, directionWord);
			if (g.Kind < 0)
				return text;
			if (ShowRatio && !double.IsNaN(g.Ratio))
				text += " ×" + g.Ratio.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
			if (ShowStructure)
				text += g.Structure == 1 ? " bullish" : g.Structure == -1 ? " bearish" : " range";
			return text;
		}

		private static int RowLines(BoxRow g)
		{
			return !g.EffortOnly && !string.IsNullOrEmpty(g.Effort) ? 2 : 1;
		}

		// Plain-language verdict. With the trend or no trend: UP / DOWN gaining | even | fading. Against the
		// trend: BOUNCE (up leg in a bear) / DIP (down leg in a bull) strong | plain | weak. Without the direction
		// word (the boxes, v0.4.1): gaining | even | fading, and nothing when there is nothing to compare against.
		private static string LabelText(int dir, int kind, bool directionWord = true)
		{
			if (kind < 0)
				return directionWord ? (dir > 0 ? "UP" : "DOWN") : string.Empty;		// nothing to compare against yet
			if (kind >= 3)
			{
				string what = dir > 0 ? "BOUNCE" : "DIP";
				return kind == 4 ? what + " strong" : kind == 3 ? what + " weak" : what;
			}
			string q = kind == 0 ? "gaining" : kind == 1 ? "fading" : "even";
			return directionWord ? (dir > 0 ? "UP " : "DOWN ") + q : q;
		}

		// Full shade = gaining / strong, medium = even / plain / nothing to compare, pale = fading / weak.
		private double ShadeOpacity(int kind)
		{
			switch (kind)
			{
				case 0: case 4: return 1.0;
				case 1: case 3: return PaleShadePct / 100.0;
				default: return MidShadePct / 100.0;
			}
		}

		private SharpDX.DirectWrite.TextFormat GetTextFormat()
		{
			float size = Math.Max(6, TagFontSize) * dpiScale;
			if (textFormat == null || textFormatSize != size)
			{
				if (textFormat != null) textFormat.Dispose();
				textFormat = new SharpDX.DirectWrite.TextFormat(NinjaTrader.Core.Globals.DirectWriteFactory, "Segoe UI",
					SharpDX.DirectWrite.FontWeight.SemiBold, SharpDX.DirectWrite.FontStyle.Normal, size)
				{
					TextAlignment = SharpDX.DirectWrite.TextAlignment.Center
				};
				textFormatSize = size;
			}
			return textFormat;
		}

		// Dash patterns are in multiples of the line width. Dots are short flat dashes (Direct2D's own dot is a
		// zero-length dash that vanishes with flat caps). Arrow tails use a tighter pattern so a short tail still
		// shows it.
		private SharpDX.Direct2D1.StrokeStyle GetStrokeStyle(int t, bool tail)
		{
			SharpDX.Direct2D1.StrokeStyle[] cache = tail ? tailStyles : strokeStyles;
			DashStyleHelper[] kinds = tail ? tailKinds : strokeKinds;
			DashStyleHelper kind = LineStyle(t);
			if (cache[t] != null && kinds[t] == kind)
				return cache[t];
			if (cache[t] != null)
			{
				cache[t].Dispose();
				cache[t] = null;
			}
			var props = new SharpDX.Direct2D1.StrokeStyleProperties
			{
				StartCap = SharpDX.Direct2D1.CapStyle.Flat,
				EndCap = SharpDX.Direct2D1.CapStyle.Flat,
				DashCap = SharpDX.Direct2D1.CapStyle.Flat,
				LineJoin = SharpDX.Direct2D1.LineJoin.Round,
				MiterLimit = 10f,
				DashOffset = 0f,
				DashStyle = SharpDX.Direct2D1.DashStyle.Solid
			};
			float[] dashes = Dashes(kind, tail);
			if (dashes == null)
				cache[t] = new SharpDX.Direct2D1.StrokeStyle(NinjaTrader.Core.Globals.D2DFactory, props);
			else
			{
				props.DashStyle = SharpDX.Direct2D1.DashStyle.Custom;
				cache[t] = new SharpDX.Direct2D1.StrokeStyle(NinjaTrader.Core.Globals.D2DFactory, props, dashes);
			}
			kinds[t] = kind;
			return cache[t];
		}

		private static float[] Dashes(DashStyleHelper kind, bool tail)
		{
			switch (kind)
			{
				case DashStyleHelper.Dot: return tail ? new float[] { 1f, 1.5f } : new float[] { 1f, 2f };
				case DashStyleHelper.Dash: return tail ? new float[] { 2.5f, 1.5f } : new float[] { 4f, 3f };
				case DashStyleHelper.DashDot: return new float[] { 4f, 2f, 1f, 2f };
				case DashStyleHelper.DashDotDot: return new float[] { 4f, 2f, 1f, 2f, 1f, 2f };
				default: return null;
			}
		}

		private bool ShowLines(int t)
		{
			return t == 0 ? ChartShowLines : t == 1 ? MidShowLines : TopShowLines;
		}

		private bool ShowLabels(int t)
		{
			return t == 0 ? ChartShowLabels : t == 1 ? MidShowLabels : TopShowLabels;
		}

		private bool ShowArrows(int t)
		{
			return t == 0 ? ChartShowArrows : t == 1 ? MidShowArrows : TopShowArrows;
		}

		private double LineWidth(int t)
		{
			return t == 0 ? ChartLineWidth : t == 1 ? MidLineWidth : TopLineWidth;
		}

		private DashStyleHelper LineStyle(int t)
		{
			return t == 0 ? ChartLineStyle : t == 1 ? MidLineStyle : TopLineStyle;
		}

		private string TfName(int t)
		{
			return t == 0 ? "chart" : t == 1 ? MidMinutes + "m" : TopMinutes + "m";
		}

		// Debug Logging: per layer, bar count, pivot / leg / arrow counts, the last three pivots (own bar time ->
		// chart bar time) with the verdict of the leg ending there, and the live row. Called under 'sync'.
		private void PrintDebug()
		{
			Print(string.Format("EvansSwingVolumeStack v{0}: chart bars={1}, view {2}..{3}, delta={4} (through bar {5}, running {6:0}), kept marks={7}",
				Version, BarsArray[0].Count, ChartBars.FromIndex, ChartBars.ToIndex, cumulativeDelta != null, deltaThrough, runningDelta, keptMarks.Count));
			for (int t = 0; t < layers.Length; t++)
			{
				Layer L = layers[t];
				var sb = new System.Text.StringBuilder();
				sb.AppendFormat("  {0}: series={1} bars={2} strength={3} pivots={4} legs={5} arrows={6} sessions={7}", TfName(t), L.Series,
					BarsArray[L.Series].Count, L.Strength, L.Pivots.Count, L.Legs.Count, L.Arrows.Count, L.SessionStarts.Count);
				for (int i = Math.Max(0, L.Pivots.Count - 3); i < L.Pivots.Count; i++)
				{
					Pivot p = L.Pivots[i];
					string chartTime = p.ChartBar >= 0 ? BarsArray[0].GetTime(p.ChartBar).ToString("MM/dd HH:mm") : "none";
					Leg ending = null;
					for (int j = L.Legs.Count - 1; j >= 0; j--)
						if (L.Legs[j].End == p.Bar) { ending = L.Legs[j]; break; }
					sb.AppendFormat(" | {0} {1} @ {2} -> chart {3}{4}", p.IsHigh ? "H" : "L", p.Price,
						BarsArray[L.Series].GetTime(p.Bar).ToString("MM/dd HH:mm"), chartTime,
						ending != null ? " '" + LabelText(ending.Dir, ending.Kind) + "' vol " + ending.AvgNorm.ToString("0.00") : string.Empty);
				}
				if (L.LiveTag != null)
					sb.AppendFormat(" | live '{0}' at chart bar {1}", LabelText(L.LiveTag.Dir, L.LiveTag.Kind), L.LiveTag.Bar);
				Print(sb.ToString());
			}
		}

		private void DisposeDx()
		{
			if (dxUp != null) { dxUp.Dispose(); dxUp = null; }
			if (dxDown != null) { dxDown.Dispose(); dxDown = null; }
			if (dxWhite != null) { dxWhite.Dispose(); dxWhite = null; }
			if (dxBlack != null) { dxBlack.Dispose(); dxBlack = null; }
			if (dxArrow != null) { dxArrow.Dispose(); dxArrow = null; }
			if (dxAbsorb != null) { dxAbsorb.Dispose(); dxAbsorb = null; }
			if (dxVacuum != null) { dxVacuum.Dispose(); dxVacuum = null; }
			if (dxClimax != null) { dxClimax.Dispose(); dxClimax = null; }
			if (textFormat != null) { textFormat.Dispose(); textFormat = null; textFormatSize = -1f; }
			for (int t = 0; t < 3; t++)
			{
				if (strokeStyles[t] != null) { strokeStyles[t].Dispose(); strokeStyles[t] = null; }
				if (tailStyles[t] != null) { tailStyles[t].Dispose(); tailStyles[t] = null; }
			}
		}

		private static System.Windows.Media.SolidColorBrush FrozenBrush(byte r, byte g, byte b)
		{
			var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
			brush.Freeze();
			return brush;
		}

		#endregion

		#region Properties — Chart timeframe

		[Range(1, 100)]
		[Display(Name = "Strength", Description = "A pivot needs this many bars on each side with lower highs / higher lows. Confirmed from closed bars, so it is known Strength+1 bars later and never moves.", Order = 1, GroupName = "Chart timeframe")]
		public int ChartStrength { get; set; }

		[Display(Name = "Show lines", Order = 2, GroupName = "Chart timeframe")]
		public bool ChartShowLines { get; set; }

		[Display(Name = "Show labels", Description = "Rows without a prefix in the boxes (and the kept effort marks).", Order = 3, GroupName = "Chart timeframe")]
		public bool ChartShowLabels { get; set; }

		[Display(Name = "Show delta arrows", Description = "Small arrows with a dotted tail.", Order = 4, GroupName = "Chart timeframe")]
		public bool ChartShowArrows { get; set; }

		[Display(Name = "Line style", Description = "Dotted by default: the chart's own legs are the busiest layer, so they get the lightest line.", Order = 5, GroupName = "Chart timeframe")]
		public DashStyleHelper ChartLineStyle { get; set; }

		[Range(0.5, 10.0)]
		[Display(Name = "Line width", Order = 6, GroupName = "Chart timeframe")]
		public double ChartLineWidth { get; set; }

		#endregion

		#region Properties — Middle timeframe

		[Range(1, 1440)]
		[Display(Name = "Minutes", Description = "Bar size of the middle timeframe. Loaded as its own data series.", Order = 1, GroupName = "Middle timeframe")]
		public int MidMinutes { get; set; }

		[Range(1, 100)]
		[Display(Name = "Strength", Description = "Pivot strength counted in this timeframe's own bars.", Order = 2, GroupName = "Middle timeframe")]
		public int MidStrength { get; set; }

		[Display(Name = "Show lines", Order = 3, GroupName = "Middle timeframe")]
		public bool MidShowLines { get; set; }

		[Display(Name = "Show labels", Description = "Rows with this timeframe's prefix in the boxes.", Order = 4, GroupName = "Middle timeframe")]
		public bool MidShowLabels { get; set; }

		[Display(Name = "Show delta arrows", Description = "Medium arrows with a dashed tail.", Order = 5, GroupName = "Middle timeframe")]
		public bool MidShowArrows { get; set; }

		[Display(Name = "Line style", Order = 6, GroupName = "Middle timeframe")]
		public DashStyleHelper MidLineStyle { get; set; }

		[Range(0.5, 10.0)]
		[Display(Name = "Line width", Order = 7, GroupName = "Middle timeframe")]
		public double MidLineWidth { get; set; }

		#endregion

		#region Properties — Top timeframe

		[Range(1, 1440)]
		[Display(Name = "Minutes", Description = "Bar size of the top timeframe. Loaded as its own data series.", Order = 1, GroupName = "Top timeframe")]
		public int TopMinutes { get; set; }

		[Range(1, 100)]
		[Display(Name = "Strength", Description = "Pivot strength counted in this timeframe's own bars.", Order = 2, GroupName = "Top timeframe")]
		public int TopStrength { get; set; }

		[Display(Name = "Show lines", Order = 3, GroupName = "Top timeframe")]
		public bool TopShowLines { get; set; }

		[Display(Name = "Show labels", Description = "Rows with this timeframe's prefix in the boxes.", Order = 4, GroupName = "Top timeframe")]
		public bool TopShowLabels { get; set; }

		[Display(Name = "Show delta arrows", Description = "Large arrows with a solid tail.", Order = 5, GroupName = "Top timeframe")]
		public bool TopShowArrows { get; set; }

		[Display(Name = "Line style", Order = 6, GroupName = "Top timeframe")]
		public DashStyleHelper TopLineStyle { get; set; }

		[Range(0.5, 10.0)]
		[Display(Name = "Line width", Order = 7, GroupName = "Top timeframe")]
		public double TopLineWidth { get; set; }

		#endregion

		#region Properties — Labels

		[Display(Name = "Fold old rows", Description = "Hide a chart-timeframe row once it is before the middle timeframe's last pivot, and a middle row once it is before the top timeframe's last pivot. Rows at that pivot stay. Lines never fold. Scrolled back, this follows the right edge of the screen.", Order = 1, GroupName = "Labels")]
		public bool FoldOldLabels { get; set; }

		[Display(Name = "Show ratio", Description = "Append the volume ratio (this leg / the leg it is compared with), e.g. \"x1.3\".", Order = 2, GroupName = "Labels")]
		public bool ShowRatio { get; set; }

		[Display(Name = "Show structure", Description = "Append the structure the verdict was read against on that timeframe: bull, bear or range.", Order = 3, GroupName = "Labels")]
		public bool ShowStructure { get; set; }

		[Range(6, 30)]
		[Display(Name = "Font size", Description = "Boxes and the readout.", Order = 4, GroupName = "Labels")]
		public int TagFontSize { get; set; }

		[Range(0, 100)]
		[Display(Name = "Offset (ticks)", Description = "Distance of the box from the pivot high / low.", Order = 5, GroupName = "Labels")]
		public int TagOffsetTicks { get; set; }

		[Range(10, 100)]
		[Display(Name = "Medium shade %", Description = "Border opacity for even / plain / nothing to compare.", Order = 6, GroupName = "Labels")]
		public int MidShadePct { get; set; }

		[Range(10, 100)]
		[Display(Name = "Pale shade %", Description = "Border opacity for fading / weak.", Order = 7, GroupName = "Labels")]
		public int PaleShadePct { get; set; }

		[Range(1, 10)]
		[Display(Name = "Border width", Description = "Boxes are black with white text; the border carries the direction color and the shade.", Order = 8, GroupName = "Labels")]
		public int LabelBorderWidth { get; set; }

		[Display(Name = "Leg-to-trend fill", Description = "Each row fades left to right from the leg's direction color to the trend's color: a BOUNCE in a bearish trend green to red, a DIP in a bullish trend red to green, a leg with the trend solid. Range rows stay black.", Order = 9, GroupName = "Labels")]
		public bool StructureHalfFill { get; set; }

		[Range(10, 100)]
		[Display(Name = "Fill %", Description = "Opacity of the fill (lower keeps the white text easier to read).", Order = 10, GroupName = "Labels")]
		public int StructureFillPct { get; set; }

		#endregion

		#region Properties — Readout

		[Display(Name = "Show readout", Description = "A small box in a chart corner: one row per timeframe (biggest on top) with its live leg's verdict, and the legs one timeframe down since its last pivot as up / down triangles (shade = verdict, hollow = still forming).", Order = 1, GroupName = "Readout")]
		public bool ShowReadout { get; set; }

		[Display(Name = "Corner", Order = 2, GroupName = "Readout")]
		public EvansStackCorner ReadoutCorner { get; set; }

		[Range(1, 40)]
		[Display(Name = "Max triangles", Description = "Only the newest legs this many per row are shown.", Order = 3, GroupName = "Readout")]
		public int ReadoutMaxMarks { get; set; }

		#endregion

		#region Properties — Volume

		[Display(Name = "Normalize by time of day", Description = "Divide each bar's volume by the median of the same time slot over prior sessions (each timeframe on its own bars) before comparing legs, so midday legs don't always read as fading.", Order = 1, GroupName = "Volume")]
		public bool NormalizeByTimeOfDay { get; set; }

		[Range(1, 60)]
		[Display(Name = "Lookback sessions", Description = "How many prior sessions feed each time slot's median.", Order = 2, GroupName = "Volume")]
		public int LookbackSessions { get; set; }

		[Range(1, 60)]
		[Display(Name = "Min samples", Description = "Until a time slot has this many prior sessions, bars are normalized by the median of the current session so far. Load enough days for this to be met.", Order = 3, GroupName = "Volume")]
		public int MinSamples { get; set; }

		[Display(Name = "Project forming bar", Description = "Live: scale a forming bar's volume up to full-bar pace (minute bars), so a half-formed bar doesn't read as thin.", Order = 4, GroupName = "Volume")]
		public bool ProjectFormingBar { get; set; }

		[Range(0, 100)]
		[Display(Name = "Verdict band %", Description = "A leg must differ from the leg it is compared with by at least this much (volume per bar, relative) to read gaining / fading or weak / strong.", Order = 5, GroupName = "Volume")]
		public int VerdictBandPct { get; set; }

		#endregion

		#region Properties — Effort vs Result

		[Display(Name = "Show effort marks", Description = "Chart timeframe only. Second line of the chart row: CLIMAX (big volume, big bar, confirmed leg end), ABSORB (a lot of volume for the distance), VACUUM (a lot of distance for the volume), DRIVE (big volume, big bar, live extreme). Ordinary bars get nothing.", Order = 1, GroupName = "Effort vs Result")]
		public bool ShowEffortMarks { get; set; }

		[Range(1.0, 10.0)]
		[Display(Name = "High volume (× median)", Description = "Relative volume at or above this counts as big effort.", Order = 2, GroupName = "Effort vs Result")]
		public double HighVolMult { get; set; }

		[Range(1.0, 10.0)]
		[Display(Name = "Big range (× average)", Description = "Bar range at or above this multiple of the average range before it counts as big result.", Order = 3, GroupName = "Effort vs Result")]
		public double BigRangeMult { get; set; }

		[Range(1.0, 10.0)]
		[Display(Name = "Absorb ratio (effort ÷ result)", Description = "ABSORB when relative volume divided by relative range is at least this, and volume is at least the median.", Order = 4, GroupName = "Effort vs Result")]
		public double AbsorbRatio { get; set; }

		[Range(0.05, 1.0)]
		[Display(Name = "Vacuum ratio (effort ÷ result)", Description = "VACUUM when relative volume divided by relative range is at most this, and the range is at least average.", Order = 5, GroupName = "Effort vs Result")]
		public double VacuumRatio { get; set; }

		[Range(5, 200)]
		[Display(Name = "Range period (bars)", Description = "How many chart bars before the marked bar set the average range (and the average volume when normalization is off).", Order = 6, GroupName = "Effort vs Result")]
		public int RangePeriod { get; set; }

		[Display(Name = "Keep live marks", Description = "On: when the live extreme moves on, a closed bar that read DRIVE / ABSORB / VACUUM keeps the word in its own box (folds like the chart rows). Off: those words are temporary.", Order = 7, GroupName = "Effort vs Result")]
		public bool KeepLiveMarks { get; set; }

		[Range(0, 50)]
		[Display(Name = "Kept mark offset (ticks)", Description = "Distance of a kept DRIVE / ABSORB / VACUUM box from the bar.", Order = 8, GroupName = "Effort vs Result")]
		public int EffortOffsetTicks { get; set; }

		[XmlIgnore]
		[Display(Name = "ABSORB color", Order = 9, GroupName = "Effort vs Result")]
		public System.Windows.Media.Brush AbsorbColor { get; set; }

		[Browsable(false)]
		public string AbsorbColorSerialize
		{
			get { return Serialize.BrushToString(AbsorbColor); }
			set { AbsorbColor = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "VACUUM color", Order = 10, GroupName = "Effort vs Result")]
		public System.Windows.Media.Brush VacuumColor { get; set; }

		[Browsable(false)]
		public string VacuumColorSerialize
		{
			get { return Serialize.BrushToString(VacuumColor); }
			set { VacuumColor = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "CLIMAX color", Order = 11, GroupName = "Effort vs Result")]
		public System.Windows.Media.Brush ClimaxColor { get; set; }

		[Browsable(false)]
		public string ClimaxColorSerialize
		{
			get { return Serialize.BrushToString(ClimaxColor); }
			set { ClimaxColor = Serialize.StringToBrush(value); }
		}

		#endregion

		#region Properties — Delta

		[Display(Name = "Use delta (Order Flow+)", Description = "Load one 1-tick series and keep a running cumulative delta (never drawn) for the divergence arrows of all three timeframes. Off = no tick data, no arrows, faster load.", Order = 1, GroupName = "Delta")]
		public bool UseDelta { get; set; }

		[XmlIgnore]
		[Display(Name = "Arrow color", Order = 2, GroupName = "Delta")]
		public System.Windows.Media.Brush DeltaFlagColor { get; set; }

		[Browsable(false)]
		public string DeltaFlagColorSerialize
		{
			get { return Serialize.BrushToString(DeltaFlagColor); }
			set { DeltaFlagColor = Serialize.StringToBrush(value); }
		}

		[Range(0, 50)]
		[Display(Name = "Arrow offset (ticks)", Description = "Distance of the nearest arrow from the bar's high / low.", Order = 3, GroupName = "Delta")]
		public int DeltaFlagOffsetTicks { get; set; }

		#endregion

		#region Properties — Colors

		[XmlIgnore]
		[Display(Name = "Up color", Description = "Up legs and their boxes on every timeframe.", Order = 1, GroupName = "Colors")]
		public System.Windows.Media.Brush UpColor { get; set; }

		[Browsable(false)]
		public string UpColorSerialize
		{
			get { return Serialize.BrushToString(UpColor); }
			set { UpColor = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Down color", Description = "Down legs and their boxes on every timeframe.", Order = 2, GroupName = "Colors")]
		public System.Windows.Media.Brush DownColor { get; set; }

		[Browsable(false)]
		public string DownColorSerialize
		{
			get { return Serialize.BrushToString(DownColor); }
			set { DownColor = Serialize.StringToBrush(value); }
		}

		[Range(5, 100)]
		[Display(Name = "Line opacity %", Description = "One opacity for every line (no shades: the timeframe is the line style).", Order = 3, GroupName = "Colors")]
		public int LineOpacityPct { get; set; }

		#endregion

		#region Properties — Debug

		[Display(Name = "Debug logging", Description = "On the first render, print each timeframe's counts, last three pivots with their verdicts and the live row to the NinjaScript Output window. Render and auto-scale errors are always printed there.", Order = 1, GroupName = "Debug")]
		public bool DebugLogging { get; set; }

		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.EvansSwingVolumeStack[] cacheEvansSwingVolumeStack;
		public Evan.EvansSwingVolumeStack EvansSwingVolumeStack()
		{
			return EvansSwingVolumeStack(Input);
		}

		public Evan.EvansSwingVolumeStack EvansSwingVolumeStack(ISeries<double> input)
		{
			if (cacheEvansSwingVolumeStack != null)
				for (int idx = 0; idx < cacheEvansSwingVolumeStack.Length; idx++)
					if (cacheEvansSwingVolumeStack[idx] != null &&  cacheEvansSwingVolumeStack[idx].EqualsInput(input))
						return cacheEvansSwingVolumeStack[idx];
			return CacheIndicator<Evan.EvansSwingVolumeStack>(new Evan.EvansSwingVolumeStack(), input, ref cacheEvansSwingVolumeStack);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.EvansSwingVolumeStack EvansSwingVolumeStack()
		{
			return indicator.EvansSwingVolumeStack(Input);
		}

		public Indicators.Evan.EvansSwingVolumeStack EvansSwingVolumeStack(ISeries<double> input )
		{
			return indicator.EvansSwingVolumeStack(input);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.EvansSwingVolumeStack EvansSwingVolumeStack()
		{
			return indicator.EvansSwingVolumeStack(Input);
		}

		public Indicators.Evan.EvansSwingVolumeStack EvansSwingVolumeStack(ISeries<double> input )
		{
			return indicator.EvansSwingVolumeStack(input);
		}
	}
}

#endregion
