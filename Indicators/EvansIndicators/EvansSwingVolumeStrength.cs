// ============================================================================
//  EvansSwingVolumeStrength  —  v0.8.0  (2026-11-17)
//  EvansSwingVolumeStack on the chart's own bars only: four swing layers, each
//  a different pivot strength on the same bars (built for the 5m ETH chart),
//  instead of 15m / 45m data series. Discretionary context only — no signals,
//  no entries, no candle coloring.
//
//  Swings
//   A pivot high needs Strength bars on each side: every bar before it with a
//   lower high, every bar after it with a high no higher (lows mirrored). So of
//   two equal highs inside the window the FIRST one counts. Confirmed from
//   closed bars only: known Strength+1 bars after it prints, never moves.
//   Consecutive pivots of the same kind keep the more extreme one, so pivots
//   alternate and every leg runs pivot -> pivot. A pivot of a bigger strength
//   always passes the test of every smaller strength too, so the layers nest.
//
//  Lines
//   Plain Up / Down color. The layer is the line style: dotted, dashed, solid,
//   thick solid. Biggest layer first, smallest on top; a leg that is the same
//   leg on two layers is drawn once, in the bigger style. Each layer's live leg
//   runs from its last pivot to the current extreme. All lines stay.
//
//  Delta arrows (Order Flow+, on/off per layer)
//   Price trades past the layer's last swing high while more contracts sold at
//   the bid than bought at the ask since that high: a down arrow above the bar
//   (higher price, no buyers behind it). Lows mirrored: an up arrow below the
//   bar. One arrow per leg per layer; it moves to the newest bar that
//   qualifies. No arrow when any bar since the swing lacks delta. The tail
//   wears the layer's line style, bigger layers get bigger arrows; several on
//   one bar stack outward, smallest layer nearest the bar.
//
//  Labels (only with "Show % buying / selling", off by default)
//   At each pivot, per layer: the % of the leg's contracts bought at the ask (up
//   leg) / sold at the bid (down leg), from Order Flow+. White bold text (16 by
//   default) on a solid black background; smallest layer on top, biggest at the
//   bottom; each row starts with a short sample of its layer's line in the leg's
//   direction color. "so far" = the live leg.
//   Fold: a row disappears once it is before the next bigger layer's last
//   pivot (rows AT that pivot stay); lines never fold.
//
//  Strength boxes (on the chart)
//   Four boxes in a corner, each after a sample of its line. Click a box, type a number, press Enter (or click away): that layer
//   is recalculated on the spot. Esc puts the old number back, Tab moves to the
//   next box. Mouse wheel or Up / Down arrow: +-1, with Shift +-10. 0 turns a
//   layer off. While a box has the keyboard its keys are caught before the
//   chart sees them, so NinjaTrader's instrument box doesn't open (Ctrl / Alt
//   shortcuts still go through). The numbers save with the workspace.
//
//  Auto scale: with Auto Scale on, the price scale makes room for the boxes.
//
//  v0.1.0 2026-11-13 phase 1: four layers of lines on the chart's bars, strength boxes on the chart.
//  v0.2.0 2026-11-13 phase 2: leg volume with an adjusted / true switch, stacked boxes, fold, effort marks,
//                    auto scale room; typing in the strength boxes no longer opens the instrument box.
//  v0.3.0 2026-11-13 boxes rewritten in percentages (user: "i just don't understand what i'm seeing"):
//                    push / pullback / swing +-% per bar, second line % buying / selling from Order Flow+
//                    delta; a line sample replaces the strength prefix. Removed: the ×ratio, the trend
//                    word, gaining / fading, the effort words (CLIMAX / ABSORB / VACUUM / DRIVE) and the
//                    leg-to-trend fill. "true" volume is now per bar (totals made long swings read ×15).
//  v0.4.0 2026-11-13 user: "too much", "the last confirmed up is what the current down should compare to":
//                    every leg against the leg just before it (no push / pullback / swing words, no trend
//                    read); text only, no boxes; biggest layer at the bottom of a stack; % buying / selling
//                    off by default (new property name, so it starts off).
//  v0.4.1 2026-11-13 readability: white bold text, 16 by default
//                    (property renamed "Label font size" so the new size applies), solid black background per
//                    stack, pixel-snapped, no colored / faded / outlined text; direction stays in the colored
//                    line sample. Shade band and text shades removed.
//  v0.5.0 2026-11-13 "Compare: per bar / whole move" button (user: "just once confirmed what percentage of this
//                    leg is compared to the [last] leg ... no negatives ... last legs total is 100%"). Numbers
//                    are now a share of the last leg in both modes (100% = equal), never +/-.
//  v0.6.0 2026-11-13 user: "not really getting anything or learning anything from the text boxes ... it
//                    doesn't really make any meaningful comparisons". The % numbers are replaced by effort vs
//                    result: "easy" / "hard" only on unusual legs, against the layer's usual legs. The Volume and
//                    Compare buttons are gone (the measure is always time-of-day adjusted, and per bar vs whole
//                    move gives the same ratio here).
//  v0.7.0 2026-11-17 user: "the easy and hard are not helpful at all just get rid of them". Removed with all of their
//                    machinery (effort vs result, time-of-day volume and range, the Easy / hard settings). Lines only,
//                    plus the optional % buying / selling labels.
//  v0.8.0 2026-11-17 delta divergence arrows, as EvansSwingVolumeStack has, one switch per layer (on by default).
//                    The 1-tick series now loads when any layer's arrows or the % buying / selling labels are on.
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
	// Corner of the chart that holds the strength boxes.
	public enum EvansStrengthBoxCorner
	{
		TopLeft,
		TopRight,
		BottomLeft,
		BottomRight
	}

	[CategoryOrder("Layer 1", 1)]
	[CategoryOrder("Layer 2", 2)]
	[CategoryOrder("Layer 3", 3)]
	[CategoryOrder("Layer 4", 4)]
	[CategoryOrder("Strength boxes", 5)]
	[CategoryOrder("Labels", 6)]
	[CategoryOrder("Delta arrows", 7)]
	[CategoryOrder("Buying / selling", 8)]
	[CategoryOrder("Colors", 9)]
	[CategoryOrder("Debug", 10)]
	public class EvansSwingVolumeStrength : Indicator
	{
		public const string Version = "0.8.0";
		private const int LayerCount = 4;
		private const int MaxStrength = 1000;
		private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_CHAR = 0x0102;

		#region Types

		// Replaced (never edited) when it changes, so segments built from it stay valid.
		private sealed class Pivot
		{
			public int Bar;				// chart bar
			public double Price;
			public bool IsHigh;
		}

		private sealed class Leg
		{
			public int Start;			// chart bar of the pivot it leaves from (its bars are Start+1 .. End)
			public int End;				// chart bar of the pivot it ends on (live: the bar of the live extreme)
			public int Dir;				// +1 up, -1 down
			public double Share = double.NaN;	// % of its contracts traded by its own side (up: bought, down: sold)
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
			public double Share = double.NaN;	// rounded to a whole percent
			public bool Live;
			public int Layer;			// 0..3
		}

		// One delta divergence arrow. Never changed once created (replaced when it moves).
		private sealed class Arrow
		{
			public int Bar;				// chart bar
			public bool Down;			// down arrow above the high / up arrow below the low
			public int Layer;			// 0..3
			public int Key;				// chart bar of the swing it was measured against (one arrow per leg)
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
			public int Index;			// 0 = layer 1 (smallest) .. 3 = layer 4
			public int Strength;		// 0 = off
			public readonly List<Pivot> Pivots = new List<Pivot>();
			public readonly List<Leg> Legs = new List<Leg>();
			public int ProcessedThrough = -1;	// last closed chart bar already checked

			// Live leg
			public int LiveFrom = -1;			// first chart bar the live leg can reach
			public int LiveScanned = -1;		// last chart bar already compared for the live extreme
			public int LiveExtBar = -1;
			public double LiveExtPrice;
			public Seg Live;					// replaced (not edited) when it moves
			public BoxRow LiveTag;				// replaced (not edited) when it changes
			public readonly Leg LiveLeg = new Leg();	// scratch, under 'sync' only

			// Delta arrows, in chart-bar order; CurArrow is the last one (it may still move within its leg)
			public readonly List<Arrow> Arrows = new List<Arrow>();
			public Arrow CurArrow;
		}

		#endregion

		#region Private fields

		// The data thread (OnBarUpdate) and the UI thread (strength boxes) change everything below under 'sync';
		// the render thread copies what it needs under the same lock (RefreshSnapshot).
		private readonly object sync = new object();
		private Layer[] layers;
		private int segVersion;				// bumps whenever any layer's pivots or legs change
		private int arrowVersion;			// bumps whenever any layer's arrows change

		// Volume and delta of the chart's closed bars, as running sums through each bar
		private double[] cumRaw = new double[0];
		private double[] cumDelta = new double[0];		// bought at the ask minus sold at the bid
		private double[] cumDeltaOk = new double[0];	// count of bars with a valid delta
		private int volThrough = -1;

		// Delta (Order Flow+): 1-tick series as BarsArray[1], as Order Flow+'s cumulative delta expects
		private int tickSeries = -1;
		private OrderFlowCumulativeDelta cumulativeDelta;
		private int formingBar = -1;			// live: the forming chart bar and its delta so far
		private double formingDelta;
		private bool formingDeltaOk;

		// Render thread only
		private int snapVersion = -1;
		private readonly Seg[][] snapSegs = new Seg[][] { new Seg[0], new Seg[0], new Seg[0], new Seg[0] };
		private readonly BoxRow[][] snapTags = new BoxRow[][] { new BoxRow[0], new BoxRow[0], new BoxRow[0], new BoxRow[0] };
		private readonly int[][] snapPivotBars = new int[][] { new int[0], new int[0], new int[0], new int[0] };
		private readonly Seg[] snapLive = new Seg[LayerCount];
		private readonly BoxRow[] snapLiveTags = new BoxRow[LayerCount];
		private readonly int[] foldAt = new int[LayerCount];
		private readonly HashSet<long> drawnKeys = new HashSet<long>();
		private readonly List<BoxRow> rowBuf = new List<BoxRow>();
		private readonly List<Need> needs = new List<Need>();
		private int snapArrowVersion = -1;
		private readonly Arrow[][] snapArrows = new Arrow[][] { new Arrow[0], new Arrow[0], new Arrow[0], new Arrow[0] };
		private readonly List<Arrow> arrowBuf = new List<Arrow>();
		private readonly Dictionary<long, float> arrowExtent = new Dictionary<long, float>();	// pixels each arrow group takes
		private SharpDX.Direct2D1.Brush dxUp, dxDown, dxWhite, dxBlack, dxArrow;
		private readonly SharpDX.Direct2D1.StrokeStyle[] strokeStyles = new SharpDX.Direct2D1.StrokeStyle[LayerCount];
		private readonly DashStyleHelper[] strokeKinds = new DashStyleHelper[LayerCount];
		private readonly SharpDX.Direct2D1.StrokeStyle[] tailStyles = new SharpDX.Direct2D1.StrokeStyle[LayerCount];
		private readonly DashStyleHelper[] tailKinds = new DashStyleHelper[LayerCount];
		private SharpDX.DirectWrite.TextFormat textFormat;
		private float textFormatSize = -1f;
		private float dpiScale = 1f;
		private float lastPanelPx;			// panel height in render pixels, from the last render (auto scale)
		private float lastLineH;			// one text line's height in render pixels, from the last render
		private string renderError, scaleError, keyError;
		private bool debugPrinted;

		// Strength boxes (UI thread only)
		private System.Windows.Controls.Border boxPanel;
		private readonly System.Windows.Controls.TextBox[] boxes = new System.Windows.Controls.TextBox[LayerCount];
		private int focusedBox = -1;		// box holding the keyboard, or -1
		private bool keyFilterOn;

		// Rows of one stack: same bar and side, smallest layer on top, biggest at the bottom.
		private static readonly Comparison<BoxRow> RowOrder = (a, b) =>
		{
			if (a.Bar != b.Bar) return a.Bar.CompareTo(b.Bar);
			if (a.Above != b.Above) return a.Above ? 1 : -1;
			return a.Layer.CompareTo(b.Layer);
		};

		// Arrows of one bar and side: smallest layer first (nearest the bar).
		private static readonly Comparison<Arrow> ArrowOrder = (a, b) =>
		{
			if (a.Bar != b.Bar) return a.Bar.CompareTo(b.Bar);
			if (a.Down != b.Down) return a.Down ? 1 : -1;
			return a.Layer.CompareTo(b.Layer);
		};

		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "v" + Version + " — swing legs at four strengths on the chart's own bars (dotted / dashed / solid / thick); delta divergence arrows per layer and optional % buying / selling per leg (Order Flow+); on-chart boxes to change each strength live.";
				Name = "EvansSwingVolumeStrength";
				Calculate = Calculate.OnPriceChange;
				IsOverlay = true;
				DrawOnPricePanel = true;
				DisplayInDataBox = false;
				PaintPriceMarkers = false;
				IsAutoScale = true;				// OnCalculateMinMax makes room for the boxes
				ScaleJustification = global::NinjaTrader.Gui.Chart.ScaleJustification.Right;
				IsSuspendedWhileInactive = true;
				MaximumBarsLookBack = MaximumBarsLookBack.TwoHundredFiftySix;

				Strength1 = 6;
				ShowLines1 = true;
				ShowLabels1 = true;
				LineStyle1 = DashStyleHelper.Dot;
				LineWidth1 = 2.0;

				Strength2 = 18;
				ShowLines2 = true;
				ShowLabels2 = true;
				LineStyle2 = DashStyleHelper.Dash;
				LineWidth2 = 2.0;

				Strength3 = 54;
				ShowLines3 = true;
				ShowLabels3 = true;
				LineStyle3 = DashStyleHelper.Solid;
				LineWidth3 = 3.0;

				Strength4 = 200;
				ShowLines4 = true;
				ShowLabels4 = true;
				LineStyle4 = DashStyleHelper.Solid;
				LineWidth4 = 5.0;

				ShowArrows1 = true;
				ShowArrows2 = true;
				ShowArrows3 = true;
				ShowArrows4 = true;
				ArrowColor = FrozenBrush(0xFF, 0xD7, 0x00);		// gold, as on the Stack
				ArrowOffsetTicks = 4;

				ShowStrengthBoxes = true;
				BoxCorner = EvansStrengthBoxCorner.TopLeft;
				BoxOffsetX = 8;
				BoxOffsetY = 24;
				BoxFontSize = 12;

				FoldOldLabels = true;
				LabelFontSize = 16;
				TagOffsetTicks = 16;


				ShowBuySell = false;

				UpColor = FrozenBrush(0x2E, 0xCC, 0x71);
				DownColor = FrozenBrush(0xFF, 0x4D, 0x4D);
				LineOpacityPct = 100;

				DebugLogging = false;
			}
			else if (State == State.Configure)
			{
				// The 1-tick series must be BarsArray[1] for Order Flow+'s cumulative delta.
				if (NeedDelta())
					AddDataSeries(BarsPeriodType.Tick, 1);
			}
			else if (State == State.DataLoaded)
			{
				tickSeries = NeedDelta() ? 1 : -1;
				if (NeedDelta())
					cumulativeDelta = OrderFlowCumulativeDelta(CumulativeDeltaType.BidAsk, CumulativeDeltaPeriod.Session, 0);
				lock (sync)
				{
					layers = new Layer[LayerCount];
					for (int t = 0; t < LayerCount; t++)
						layers[t] = new Layer { Index = t, Strength = ClampStrength(GetStrength(t)) };
					EnsureVol(Math.Max(256, BarsArray[0].Count + 64));
					volThrough = -1;
					formingBar = -1;
					segVersion++;
				}
			}
			else if (State == State.Historical)
			{
				if (ChartControl != null && ShowStrengthBoxes)
					ChartControl.Dispatcher.InvokeAsync(new Action(CreateStrengthBoxes));
			}
			else if (State == State.Terminated)
			{
				ChartControl chartControl = ChartControl;
				if (chartControl != null)
					chartControl.Dispatcher.InvokeAsync(() =>		// on the UI thread, serialized with OnRender
					{
						RemoveStrengthBoxes();
						DisposeDx();
					});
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
			if (bip != 0)
				return;
			lock (sync)
			{
				if (layers == null || CurrentBars[0] < 0)
					return;
				int cur = CurrentBars[0];
				int lastClosed = State == State.Historical ? cur : cur - 1;
				ProcessVolume(lastClosed);
				if (State == State.Realtime && cumulativeDelta != null && cur > volThrough)
				{
					formingBar = cur;
					formingDeltaOk = cumulativeDelta.DeltaClose.IsValidDataPoint(0) && cumulativeDelta.DeltaOpen.IsValidDataPoint(0);
					formingDelta = formingDeltaOk ? cumulativeDelta.DeltaClose[0] - cumulativeDelta.DeltaOpen[0] : 0.0;
				}
				for (int t = 0; t < layers.Length; t++)
				{
					Advance(layers[t], lastClosed, cur);
					UpdateLiveTag(layers[t], cur);
					if (cumulativeDelta != null && ShowArrows(t))
						CheckDivergence(layers[t], cur);
				}
			}
		}

		// Closed bars of the chart through 'closedThrough': candidate pivot c = k - Strength is checked once
		// bar k has closed (it needs Strength closed bars each side). Then the live leg reaches 'cur'.
		private void Advance(Layer L, int closedThrough, int cur)
		{
			int s = L.Strength;
			if (s <= 0)
				return;
			Bars b = BarsArray[0];
			for (int k = L.ProcessedThrough + 1; k <= closedThrough; k++)
			{
				L.ProcessedThrough = k;
				int c = k - s;
				if (c - s < 0)
					continue;
				double hi = b.GetHigh(c), lo = b.GetLow(c);
				bool isHigh = true, isLow = true;
				for (int j = c - s; j <= c + s; j++)
				{
					if (j == c)
						continue;
					double h = b.GetHigh(j), l = b.GetLow(j);
					if (j < c)
					{
						// before the pivot: strictly lower highs / higher lows
						if (h >= hi) isHigh = false;
						if (l <= lo) isLow = false;
					}
					else
					{
						// after it: an equal high / low is allowed, so the first of two equal ones counts
						if (h > hi) isHigh = false;
						if (l < lo) isLow = false;
					}
					if (!isHigh && !isLow)
						break;
				}
				if (isHigh) AddPivot(L, c, hi, true);
				if (isLow) AddPivot(L, c, lo, false);
			}
			ExtendLive(L, cur);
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
					// Same kind twice in a row: keep the more extreme one (an equal one keeps the first); the leg
					// ending on it is re-read.
					bool more = isHigh ? price > last.Price : price < last.Price;
					if (!more)
						return;
					var moved = new Pivot { Bar = bar, Price = price, IsHigh = isHigh };
					ps[ps.Count - 1] = moved;
					if (L.Legs.Count > 0 && ps.Count >= 2)
					{
						L.Legs.RemoveAt(L.Legs.Count - 1);
						CloseLeg(L, ps[ps.Count - 2], moved);
					}
					segVersion++;
					ResetLive(L);
					return;
				}
			}
			var p = new Pivot { Bar = bar, Price = price, IsHigh = isHigh };
			ps.Add(p);
			if (ps.Count >= 2)
				CloseLeg(L, ps[ps.Count - 2], p);
			segVersion++;
			ResetLive(L);
		}

		private void CloseLeg(Layer L, Pivot from, Pivot to)
		{
			var leg = new Leg { Start = from.Bar, End = to.Bar, Dir = to.IsHigh ? 1 : -1 };
			FitLeg(leg);
			L.Legs.Add(leg);
		}

		// The last pivot changed: the live leg starts over from it (ExtendLive follows in Advance).
		private static void ResetLive(Layer L)
		{
			Pivot last = L.Pivots[L.Pivots.Count - 1];
			L.LiveExtBar = -1;
			L.Live = null;
			L.LiveTag = null;
			L.LiveFrom = last.Bar + 1;
			L.LiveScanned = L.LiveFrom;
		}

		// Live leg: from the last pivot to the bar holding the extreme since (highest high after a pivot low,
		// lowest low after a pivot high). Re-reads the last scanned bar because it may still be forming.
		private void ExtendLive(Layer L, int cur)
		{
			if (L.LiveFrom < 0 || L.Pivots.Count == 0 || cur < L.LiveFrom)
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
			if (changed)
				L.Live = new Seg { A = last.Bar, PA = last.Price, B = L.LiveExtBar, PB = L.LiveExtPrice, Dir = up ? 1 : -1 };
		}

		// The live leg read as it forms: from the last pivot to the live extreme (the effort it took to get this far),
		// against the layer's closed legs. Its row sits at the live extreme.
		private void UpdateLiveTag(Layer L, int cur)
		{
			if (L.Strength <= 0 || L.Live == null || L.LiveExtBar < 0 || L.Pivots.Count == 0)
			{
				L.LiveTag = null;
				return;
			}
			Pivot last = L.Pivots[L.Pivots.Count - 1];
			Leg leg = L.LiveLeg;
			leg.Start = last.Bar;
			leg.End = Math.Max(last.Bar, L.LiveExtBar);
			leg.Dir = last.IsHigh ? -1 : 1;
			FitLeg(leg);
			double share = RoundPct(leg.Share);	// as shown: no new row for invisible changes
			BoxRow old = L.LiveTag;
			if (old != null && old.Bar == L.LiveExtBar && old.Dir == leg.Dir && SameNumber(old.Share, share))
				return;
			L.LiveTag = new BoxRow
			{
				Bar = L.LiveExtBar, Above = leg.Dir > 0, Dir = leg.Dir,
				Share = share, Live = true, Layer = L.Index
			};
		}

		// A strength changed from a box: rebuild that layer from the first bar. Pivots are added in the same order
		// as bar by bar, so every leg reads the same. With arrows on it replays bar by bar, so each arrow is checked
		// against the swings known on that bar, as the first time. Called under 'sync'.
		private void RebuildLayer(Layer L)
		{
			L.Pivots.Clear();
			L.Legs.Clear();
			L.ProcessedThrough = -1;
			L.LiveFrom = -1;
			L.LiveScanned = -1;
			L.LiveExtBar = -1;
			L.Live = null;
			L.LiveTag = null;
			L.Arrows.Clear();
			L.CurArrow = null;
			segVersion++;
			arrowVersion++;
			if (L.Strength <= 0 || BarsArray == null || BarsArray.Length == 0 || CurrentBars == null)
				return;
			int cur = Math.Min(CurrentBars[0], BarsArray[0].Count - 1);
			if (cur < 0)
				return;
			int lastClosed = Math.Min(State == State.Historical ? cur : cur - 1, volThrough);
			bool arrows = cumulativeDelta != null && ShowArrows(L.Index);
			if (arrows)
			{
				for (int k = 0; k <= lastClosed; k++)
				{
					Advance(L, k, k);
					CheckDivergence(L, k);
				}
			}
			Advance(L, lastClosed, cur);
			UpdateLiveTag(L, cur);
			if (arrows && cur > lastClosed)
				CheckDivergence(L, cur);
		}

		#endregion

		#region Delta

		// Each closed chart bar once, in order: its volume and its delta (bought at the ask minus sold at the bid), as running
		// sums through each bar, for the delta arrows and the optional buying / selling line.
		private void ProcessVolume(int closedThrough)
		{
			Bars b = BarsArray[0];
			for (int k = volThrough + 1; k <= closedThrough; k++)
			{
				EnsureVol(k + 1);
				double v = (double)b.GetVolume(k);
				double d = 0.0;
				bool ok = false;
				if (cumulativeDelta != null)
				{
					int ago = CurrentBars[0] - k;
					if (ago >= 0 && cumulativeDelta.DeltaClose.IsValidDataPoint(ago) && cumulativeDelta.DeltaOpen.IsValidDataPoint(ago))
					{
						d = cumulativeDelta.DeltaClose[ago] - cumulativeDelta.DeltaOpen[ago];
						ok = true;
					}
				}
				cumRaw[k] = (k > 0 ? cumRaw[k - 1] : 0.0) + v;
				cumDelta[k] = (k > 0 ? cumDelta[k - 1] : 0.0) + d;
				cumDeltaOk[k] = (k > 0 ? cumDeltaOk[k - 1] : 0.0) + (ok ? 1.0 : 0.0);
				volThrough = k;
			}
		}

		// The share of the leg's contracts (bars Start+1 .. End) its own side traded: an up leg's bought at the ask =
		// (volume + delta) / 2, a down leg's sold at the bid = (volume - delta) / 2. No share when any of its bars has no delta.
		private void FitLeg(Leg leg)
		{
			leg.Share = double.NaN;
			if (cumulativeDelta == null || !ShowBuySell)		// delta may be loaded for the arrows only
				return;
			int s = leg.Start + 1, e = leg.End;
			if (e < s)
				return;
			double sumRaw = 0.0, sumDelta = 0.0;
			bool deltaOk = true;
			int closedEnd = Math.Min(e, volThrough);
			if (closedEnd >= s)
			{
				sumRaw = SumOf(cumRaw, s, closedEnd);
				sumDelta = SumOf(cumDelta, s, closedEnd);
				deltaOk = SumOf(cumDeltaOk, s, closedEnd) >= closedEnd - s + 1 - 0.5;
			}
			Bars b = BarsArray[0];
			for (int bar = Math.Max(s, volThrough + 1); bar <= e && deltaOk; bar++)
			{
				sumRaw += (double)b.GetVolume(bar);
				if (bar == formingBar && formingDeltaOk)
					sumDelta += formingDelta;
				else
					deltaOk = false;
			}
			if (deltaOk && sumRaw > 0.0)
			{
				double bought = 0.5 * (sumRaw + sumDelta) / sumRaw;
				double own = leg.Dir > 0 ? bought : 1.0 - bought;
				leg.Share = 100.0 * Math.Max(0.0, Math.Min(1.0, own));
			}
		}

		// Price on bar 'cur' past the layer's swing before its last pivot (the last high for a live up leg, the last
		// low for a live down leg) while the net delta since that swing points the other way: a down arrow above the
		// bar for a higher high on net selling, an up arrow below it for a lower low on net buying. One arrow per leg:
		// it moves to the newest bar that qualifies. Called under 'sync'.
		private void CheckDivergence(Layer L, int cur)
		{
			if (L.Strength <= 0 || L.Pivots.Count < 2)
				return;
			Pivot prev = L.Pivots[L.Pivots.Count - 2];
			if (prev.Bar >= cur || prev.Bar > volThrough)
				return;
			Bars chart = BarsArray[0];
			bool down = prev.IsHigh;
			bool past = down ? chart.GetHigh(cur) > prev.Price : chart.GetLow(cur) < prev.Price;
			if (!past)
				return;
			double net;
			if (!NetDeltaAfter(prev.Bar, cur, out net))
				return;
			if (down ? net >= 0.0 : net <= 0.0)
				return;
			Arrow a = L.CurArrow;
			bool sameLeg = a != null && a.Key == prev.Bar;
			if (sameLeg && a.Bar == cur)
				return;
			var na = new Arrow { Bar = cur, Down = down, Layer = L.Index, Key = prev.Bar };
			if (sameLeg)
				L.Arrows[L.Arrows.Count - 1] = na;
			else
				L.Arrows.Add(na);
			L.CurArrow = na;
			arrowVersion++;
		}

		// Net delta of bars from+1 .. cur; cur may be the forming bar (its delta so far). False when any of them has none.
		private bool NetDeltaAfter(int from, int cur, out double net)
		{
			net = 0.0;
			int s = from + 1;
			int closedEnd = Math.Min(cur, volThrough);
			if (closedEnd >= s)
			{
				if (SumOf(cumDeltaOk, s, closedEnd) < closedEnd - s + 1 - 0.5)
					return false;
				net = SumOf(cumDelta, s, closedEnd);
			}
			if (cur > volThrough)
			{
				if (cur != volThrough + 1 || cur != formingBar || !formingDeltaOk)
					return false;
				net += formingDelta;
			}
			return true;
		}

		private static double SumOf(double[] cum, int s, int e)
		{
			return cum[e] - (s > 0 ? cum[s - 1] : 0.0);
		}

		private static double RoundPct(double v)
		{
			return double.IsNaN(v) ? double.NaN : Math.Round(v);
		}

		private static bool SameNumber(double a, double b)
		{
			return a == b || (double.IsNaN(a) && double.IsNaN(b));
		}

		private void EnsureVol(int needed)
		{
			if (cumRaw.Length >= needed)
				return;
			int size = Math.Max(needed, cumRaw.Length * 2);
			Array.Resize(ref cumRaw, size);
			Array.Resize(ref cumDelta, size);
			Array.Resize(ref cumDeltaOk, size);
		}

		#endregion

		#region Strength boxes (UI thread)

		private void CreateStrengthBoxes()
		{
			try
			{
				if (boxPanel != null || State == State.Terminated || ChartControl == null)
					return;

				var row = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
				row.Children.Add(new System.Windows.Controls.TextBlock
				{
					Text = "Strength",
					FontSize = BoxFontSize,
					Foreground = System.Windows.Media.Brushes.Gainsboro,
					VerticalAlignment = System.Windows.VerticalAlignment.Center,
					Margin = new Thickness(2, 0, 2, 0)
				});

				for (int t = 0; t < LayerCount; t++)
				{
					row.Children.Add(MakeLineSample(t));
					var tb = new System.Windows.Controls.TextBox
					{
						Text = GetStrength(t).ToString(),
						FontSize = BoxFontSize,
						FontWeight = System.Windows.FontWeights.SemiBold,
						MinWidth = BoxFontSize * 3.2,
						MaxLength = 4,
						TextAlignment = System.Windows.TextAlignment.Center,
						VerticalContentAlignment = System.Windows.VerticalAlignment.Center,
						Padding = new Thickness(2, 1, 2, 1),
						Background = FrozenBrush(0x20, 0x20, 0x20),
						Foreground = System.Windows.Media.Brushes.White,
						CaretBrush = System.Windows.Media.Brushes.White,
						BorderBrush = FrozenBrush(0x70, 0x70, 0x70),
						BorderThickness = new Thickness(1),
						ToolTip = "Layer " + (t + 1) + " swing strength: a swing high / low must beat this many bars on each side. "
							+ "Type a number + Enter (Esc puts the old one back, Tab = next box). Mouse wheel or Up / Down: +-1, with Shift +-10. 0 = off."
					};
					int idx = t;
					tb.PreviewTextInput += (s, e) =>
					{
						foreach (char ch in e.Text)
							if (!char.IsDigit(ch)) { e.Handled = true; break; }
					};
					tb.PreviewKeyDown += (s, e) => OnBoxKey(idx, e);		// fallback if the key filter is not reached
					tb.AddHandler(UIElement.PreviewMouseWheelEvent,
						new System.Windows.Input.MouseWheelEventHandler((s, e) => OnBoxWheel(idx, e)), true);
					tb.GotKeyboardFocus += (s, e) =>
					{
						focusedBox = idx;
						tb.SelectAll();
					};
					tb.LostKeyboardFocus += (s, e) =>
					{
						if (focusedBox == idx)
							focusedBox = -1;
						CommitBox(idx);
					};
					tb.PreviewMouseLeftButtonDown += (s, e) =>
					{
						// first click selects the whole number so typing replaces it
						if (!tb.IsKeyboardFocusWithin)
						{
							tb.Focus();
							e.Handled = true;
						}
					};
					boxes[t] = tb;
					row.Children.Add(tb);
				}

				bool left = BoxCorner == EvansStrengthBoxCorner.TopLeft || BoxCorner == EvansStrengthBoxCorner.BottomLeft;
				bool top = BoxCorner == EvansStrengthBoxCorner.TopLeft || BoxCorner == EvansStrengthBoxCorner.TopRight;
				var bg = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0xC0, 0x10, 0x10, 0x10));
				bg.Freeze();
				boxPanel = new System.Windows.Controls.Border
				{
					Child = row,
					Background = bg,
					CornerRadius = new CornerRadius(3),
					Padding = new Thickness(4, 3, 4, 3),
					Margin = new Thickness(BoxOffsetX, BoxOffsetY, BoxOffsetX, BoxOffsetY),
					HorizontalAlignment = left ? System.Windows.HorizontalAlignment.Left : System.Windows.HorizontalAlignment.Right,
					VerticalAlignment = top ? System.Windows.VerticalAlignment.Top : System.Windows.VerticalAlignment.Bottom
				};
				UserControlCollection.Add(boxPanel);

				// Keys typed into a box are taken here, before WPF routes them and before the chart opens its
				// instrument box (it grabs digits and letters typed anywhere on the chart).
				System.Windows.Interop.ComponentDispatcher.ThreadFilterMessage += OnThreadFilterMessage;
				keyFilterOn = true;
			}
			catch (Exception ex)
			{
				Print("EvansSwingVolumeStrength v" + Version + " strength boxes error: " + ex);
			}
		}

		private void RemoveStrengthBoxes()
		{
			if (keyFilterOn)
			{
				System.Windows.Interop.ComponentDispatcher.ThreadFilterMessage -= OnThreadFilterMessage;
				keyFilterOn = false;
			}
			focusedBox = -1;
			System.Windows.Controls.Border panel = boxPanel;
			boxPanel = null;
			for (int t = 0; t < LayerCount; t++)
				boxes[t] = null;
			if (panel == null)
				return;
			try
			{
				UserControlCollection.Remove(panel);
			}
			catch (Exception ex)
			{
				Print("EvansSwingVolumeStrength v" + Version + " remove boxes failed: " + ex.Message);
			}
		}

		// A short sample of the layer's line (neutral color: the chart's lines are colored by direction).
		private System.Windows.FrameworkElement MakeLineSample(int t)
		{
			double w = Math.Max(0.5, LineWidth(t));
			double h = Math.Ceiling(w) + 2.0;
			var line = new System.Windows.Shapes.Line
			{
				X1 = 0.0,
				X2 = 26.0,
				Y1 = h / 2.0,
				Y2 = h / 2.0,
				Width = 26.0,
				Height = h,
				Stroke = System.Windows.Media.Brushes.Gainsboro,
				StrokeThickness = w,
				StrokeStartLineCap = System.Windows.Media.PenLineCap.Flat,
				StrokeEndLineCap = System.Windows.Media.PenLineCap.Flat,
				StrokeDashCap = System.Windows.Media.PenLineCap.Flat,
				VerticalAlignment = System.Windows.VerticalAlignment.Center,
				Margin = new Thickness(8, 0, 3, 0),
				Opacity = ShowLines(t) ? 1.0 : 0.35
			};
			float[] dashes = Dashes(LineStyle(t));
			if (dashes != null)
			{
				var dc = new System.Windows.Media.DoubleCollection();
				foreach (float d in dashes)
					dc.Add(d);
				line.StrokeDashArray = dc;
			}
			return line;
		}

		// Raw key messages of this UI thread, before WPF and the chart see them. Only acts while one of the
		// boxes holds the keyboard and no Ctrl / Alt is down (the chart's own shortcuts pass through).
		private void OnThreadFilterMessage(ref System.Windows.Interop.MSG msg, ref bool handled)
		{
			if (handled || focusedBox < 0)
				return;
			int m = msg.message;
			if (m != WM_KEYDOWN && m != WM_KEYUP && m != WM_CHAR)
				return;
			try
			{
				int t = focusedBox;
				System.Windows.Controls.TextBox tb = t < LayerCount ? boxes[t] : null;
				if (tb == null || !tb.IsKeyboardFocusWithin)
					return;
				System.Windows.Input.ModifierKeys mods = System.Windows.Input.Keyboard.Modifiers;
				if ((mods & (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Alt)) != 0)
					return;
				if (m == WM_CHAR)
				{
					handled = true;			// the text comes from WM_KEYDOWN below
					return;
				}
				int vk = (int)msg.wParam.ToInt64();
				if (m == WM_KEYUP)
				{
					handled = IsEatenKey(vk);
					return;
				}
				handled = HandleBoxKey(t, tb, vk, (mods & System.Windows.Input.ModifierKeys.Shift) != 0);
			}
			catch (Exception ex)
			{
				if (keyError != ex.Message)
				{
					keyError = ex.Message;
					Print("EvansSwingVolumeStrength v" + Version + " key error: " + ex);
				}
			}
		}

		// One key pressed in box t. True = taken (the chart never sees it).
		private bool HandleBoxKey(int t, System.Windows.Controls.TextBox tb, int vk, bool shift)
		{
			switch (vk)
			{
				case 0x0D:		// Enter
					CommitBox(t);
					LeaveBox();
					return true;
				case 0x1B:		// Esc
					tb.Text = GetStrength(t).ToString();
					LeaveBox();
					return true;
				case 0x09:		// Tab / Shift+Tab
					CommitBox(t);
					FocusBox((t + (shift ? LayerCount - 1 : 1)) % LayerCount);
					return true;
				case 0x26:		// Up
					StepBox(t, shift ? 10 : 1);
					return true;
				case 0x28:		// Down
					StepBox(t, shift ? -10 : -1);
					return true;
				case 0x25:		// Left
					MoveCaret(tb, -1);
					return true;
				case 0x27:		// Right
					MoveCaret(tb, 1);
					return true;
				case 0x24:		// Home
					tb.Select(0, 0);
					return true;
				case 0x23:		// End
					tb.Select((tb.Text ?? string.Empty).Length, 0);
					return true;
				case 0x08:		// Backspace
					DeleteChars(tb, true);
					return true;
				case 0x2E:		// Delete
					DeleteChars(tb, false);
					return true;
			}
			if (vk >= 0x30 && vk <= 0x39 && !shift)
			{
				InsertDigit(tb, vk - 0x30);
				return true;
			}
			if (vk >= 0x60 && vk <= 0x69)		// number pad
			{
				InsertDigit(tb, vk - 0x60);
				return true;
			}
			return IsEatenKey(vk);				// other typing keys: eaten so the instrument box doesn't open
		}

		private static bool IsEatenKey(int vk)
		{
			return vk == 0x08 || vk == 0x09 || vk == 0x0D || vk == 0x1B
				|| (vk >= 0x20 && vk <= 0x2F)		// space, page / arrow / home / end, insert, delete
				|| (vk >= 0x30 && vk <= 0x39)		// digits
				|| (vk >= 0x41 && vk <= 0x5A)		// letters
				|| (vk >= 0x60 && vk <= 0x6F)		// number pad
				|| (vk >= 0xBA && vk <= 0xE2);		// punctuation
		}

		private static void InsertDigit(System.Windows.Controls.TextBox tb, int digit)
		{
			string text = tb.Text ?? string.Empty;
			int start = Math.Max(0, Math.Min(tb.SelectionStart, text.Length));
			int len = Math.Max(0, Math.Min(tb.SelectionLength, text.Length - start));
			string next = text.Remove(start, len).Insert(start, digit.ToString());
			if (next.Length > 4)
				return;
			tb.Text = next;
			tb.Select(start + 1, 0);
		}

		private static void DeleteChars(System.Windows.Controls.TextBox tb, bool back)
		{
			string text = tb.Text ?? string.Empty;
			int start = Math.Max(0, Math.Min(tb.SelectionStart, text.Length));
			int len = Math.Max(0, Math.Min(tb.SelectionLength, text.Length - start));
			if (len > 0)
			{
				tb.Text = text.Remove(start, len);
				tb.Select(start, 0);
			}
			else if (back && start > 0)
			{
				tb.Text = text.Remove(start - 1, 1);
				tb.Select(start - 1, 0);
			}
			else if (!back && start < text.Length)
			{
				tb.Text = text.Remove(start, 1);
				tb.Select(start, 0);
			}
		}

		private static void MoveCaret(System.Windows.Controls.TextBox tb, int delta)
		{
			int length = (tb.Text ?? string.Empty).Length;
			int pos = tb.SelectionLength > 0
				? (delta < 0 ? tb.SelectionStart : tb.SelectionStart + tb.SelectionLength)
				: tb.SelectionStart + delta;
			tb.Select(Math.Max(0, Math.Min(length, pos)), 0);
		}

		private void FocusBox(int t)
		{
			System.Windows.Controls.TextBox tb = boxes[t];
			if (tb != null)
				tb.Focus();
		}

		// +-step from the number in the box (typed or not), applied at once.
		private void StepBox(int t, int delta)
		{
			System.Windows.Controls.TextBox tb = boxes[t];
			int v;
			if (tb == null || !int.TryParse((tb.Text ?? string.Empty).Trim(), out v))
				v = GetStrength(t);
			ApplyStrength(t, v + delta);
			if (tb != null)
				tb.SelectAll();
		}

		// Fallback (WPF key events) for when the thread filter did not take the key.
		private void OnBoxKey(int t, System.Windows.Input.KeyEventArgs e)
		{
			if (boxes[t] == null)
				return;
			bool shift = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) != 0;
			switch (e.Key)
			{
				case System.Windows.Input.Key.Enter:
					CommitBox(t);
					LeaveBox();
					e.Handled = true;
					break;
				case System.Windows.Input.Key.Escape:
					boxes[t].Text = GetStrength(t).ToString();
					LeaveBox();
					e.Handled = true;
					break;
				case System.Windows.Input.Key.Up:
					StepBox(t, shift ? 10 : 1);
					e.Handled = true;
					break;
				case System.Windows.Input.Key.Down:
					StepBox(t, shift ? -10 : -1);
					e.Handled = true;
					break;
			}
		}

		private void OnBoxWheel(int t, System.Windows.Input.MouseWheelEventArgs e)
		{
			bool shift = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) != 0;
			int step = shift ? 10 : 1;
			StepBox(t, e.Delta > 0 ? step : -step);
			e.Handled = true;		// don't scroll the chart
		}

		// Give the keyboard back to the chart so its own keys work again.
		private void LeaveBox()
		{
			System.Windows.Input.Keyboard.ClearFocus();
			ChartControl chartControl = ChartControl;
			if (chartControl != null)
				chartControl.Focus();
		}

		private void CommitBox(int t)
		{
			System.Windows.Controls.TextBox tb = boxes[t];
			if (tb == null)
				return;
			int v;
			if (int.TryParse((tb.Text ?? string.Empty).Trim(), out v))
				ApplyStrength(t, v);
			else
				tb.Text = GetStrength(t).ToString();
		}

		// Sets the property (so it saves with the workspace) and rebuilds only that layer.
		private void ApplyStrength(int t, int value)
		{
			if (State == State.Terminated)
				return;
			value = ClampStrength(value);
			System.Windows.Controls.TextBox tb = boxes[t];
			if (tb != null && tb.Text != value.ToString())
				tb.Text = value.ToString();
			if (value == GetStrength(t) && layers != null && layers[t].Strength == value)
				return;
			SetStrength(t, value);
			lock (sync)
			{
				if (layers == null)
					return;
				Layer L = layers[t];
				L.Strength = value;
				RebuildLayer(L);
				if (DebugLogging)
					Print(string.Format("EvansSwingVolumeStrength v{0}: layer {1} strength -> {2}, {3} pivots", Version, t + 1, value, L.Pivots.Count));
			}
			ForceRefresh();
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
					for (int t = 0; t < LayerCount; t++)
					{
						snapSegs[t] = BuildSegs(layers[t]);
						snapTags[t] = BuildTags(layers[t]);
						snapPivotBars[t] = BuildPivotBars(layers[t]);
					}
					snapVersion = segVersion;
				}
				if (snapArrowVersion != arrowVersion)
				{
					for (int t = 0; t < LayerCount; t++)
						snapArrows[t] = layers[t].Strength > 0 ? layers[t].Arrows.ToArray() : new Arrow[0];
					snapArrowVersion = arrowVersion;
				}
				for (int t = 0; t < LayerCount; t++)
				{
					bool on = layers[t].Strength > 0;
					snapLive[t] = on ? layers[t].Live : null;
					snapLiveTags[t] = on ? layers[t].LiveTag : null;
				}
				if (DebugLogging && !debugPrinted && ChartBars != null)
				{
					debugPrinted = true;
					PrintDebug();
				}
			}
		}

		private static Seg[] BuildSegs(Layer L)
		{
			List<Pivot> ps = L.Pivots;
			if (L.Strength <= 0 || ps.Count < 2)
				return new Seg[0];
			var arr = new Seg[ps.Count - 1];
			for (int i = 1; i < ps.Count; i++)
			{
				Pivot a = ps[i - 1], b = ps[i];
				arr[i - 1] = new Seg { A = a.Bar, PA = a.Price, B = b.Bar, PB = b.Price, Dir = b.IsHigh ? 1 : -1 };
			}
			return arr;
		}

		private static BoxRow[] BuildTags(Layer L)
		{
			if (L.Strength <= 0)
				return new BoxRow[0];
			List<Leg> legs = L.Legs;
			var arr = new BoxRow[legs.Count];
			for (int i = 0; i < legs.Count; i++)
			{
				Leg leg = legs[i];
				arr[i] = new BoxRow
				{
					Bar = leg.End, Above = leg.Dir > 0, Dir = leg.Dir,
					Share = RoundPct(leg.Share), Live = false, Layer = L.Index
				};
			}
			return arr;
		}

		private static int[] BuildPivotBars(Layer L)
		{
			if (L.Strength <= 0)
				return new int[0];
			List<Pivot> ps = L.Pivots;
			var arr = new int[ps.Count];
			for (int i = 0; i < ps.Count; i++)
				arr[i] = ps[i].Bar;
			return arr;
		}

		// Auto scale: the visible bars' range, widened so every visible box fits. Box height is in pixels, so the
		// price it needs depends on the range itself: a few rounds of range -> price per pixel -> range settle it
		// (the panel height comes from the last render).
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
					Print("EvansSwingVolumeStrength v" + Version + " auto scale error: " + ex);
				}
			}
		}

		// Room each visible arrow group and stack needs beyond its bar's high / low (same layout as the render).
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
				int i1 = i0;
				float apx = 0f;
				while (i1 < arrowBuf.Count && arrowBuf[i1].Bar == first.Bar && arrowBuf[i1].Down == first.Down)
				{
					apx += ArrowPx(arrowBuf[i1].Layer) + gap;
					i1++;
				}
				if (first.Bar >= 0 && first.Bar < primary.Count)
				{
					arrowExtent[GroupKey(first.Bar, first.Down)] = apx;
					needs.Add(new Need
					{
						Base = first.Down ? primary.GetHigh(first.Bar) : primary.GetLow(first.Bar),
						Above = first.Down, Off = ArrowOffsetTicks * TickSize, Px = apx
					});
				}
				i0 = i1;
			}

			CollectRows(from, to);
			float pad = 4f * dpiScale;
			float lineH = lastLineH > 0f ? lastLineH : LabelFontSize * 1.35f * dpiScale;
			i0 = 0;
			while (i0 < rowBuf.Count)
			{
				BoxRow first = rowBuf[i0];
				int i1 = i0;
				float px = 2f * pad;
				while (i1 < rowBuf.Count && rowBuf[i1].Bar == first.Bar && rowBuf[i1].Above == first.Above)
				{
					px += RowLines(rowBuf[i1]) * lineH + (i1 > i0 ? gap : 0f);
					i1++;
				}
				if (first.Bar >= 0 && first.Bar < primary.Count)
				{
					double basePrice = first.Above ? primary.GetHigh(first.Bar) : primary.GetLow(first.Bar);
					needs.Add(new Need { Base = basePrice, Above = first.Above, Off = TagOffsetTicks * TickSize, Px = px });
					float aPx;
					if (arrowExtent.TryGetValue(GroupKey(first.Bar, first.Above), out aPx))		// the stack sits beyond the arrows
						needs.Add(new Need { Base = basePrice, Above = first.Above, Off = ArrowOffsetTicks * TickSize, Px = aPx + px });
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
				if (dxArrow == null) dxArrow = ArrowColor.ToDxBrush(RenderTarget);

				DrawLines(chartControl, chartScale, from, to);
				DrawArrows(chartControl, chartScale, from, to);		// before the labels: they sit beyond the arrows
				if (ShowLabels1 || ShowLabels2 || ShowLabels3 || ShowLabels4)
					DrawLabels(chartControl, chartScale, from, to);
			}
			catch (Exception ex)
			{
				DisposeDx();
				if (renderError != ex.Message)
				{
					renderError = ex.Message;		// once per distinct error, never silent
					Print("EvansSwingVolumeStrength v" + Version + " render error: " + ex);
				}
			}
		}

		// Biggest layer first, smallest on top. A leg already drawn by a bigger layer (same two bars, same
		// direction) is skipped, so it shows once in the bigger style.
		private void DrawLines(ChartControl chartControl, ChartScale chartScale, int from, int to)
		{
			float opacity = Math.Max(0.05f, Math.Min(1f, LineOpacityPct / 100f));
			dxUp.Opacity = opacity;
			dxDown.Opacity = opacity;
			drawnKeys.Clear();
			for (int t = LayerCount - 1; t >= 0; t--)
			{
				if (!ShowLines(t))
					continue;
				float width = (float)Math.Max(0.5, LineWidth(t)) * dpiScale;
				SharpDX.Direct2D1.StrokeStyle style = GetStrokeStyle(t);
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
				return;				// same leg already drawn by a bigger layer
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

		// Arrow sizes in render pixels, growing with the layer.
		private void ArrowSize(int t, out float headW, out float headH, out float tail)
		{
			headW = (8f + 2f * t) * dpiScale;
			headH = (7f + 1.5f * t) * dpiScale;
			tail = (12f + 4f * t) * dpiScale;
		}

		private float ArrowPx(int t)
		{
			float headW, headH, tail;
			ArrowSize(t, out headW, out headH, out tail);
			return headH + tail;
		}

		// Delta arrows, head toward the bar: down arrows above the high, up arrows below the low. The tail wears the
		// layer's line style. Several on one bar stack outward, smallest layer nearest; the extent of each group is
		// kept so a label stack can sit beyond it.
		private void DrawArrows(ChartControl chartControl, ChartScale chartScale, int from, int to)
		{
			arrowExtent.Clear();
			CollectArrows(from, to);
			if (arrowBuf.Count == 0)
				return;
			Bars primary = BarsArray[0];
			float gap = 2f * dpiScale;
			dxArrow.Opacity = 1f;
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
						? primary.GetHigh(first.Bar) + ArrowOffsetTicks * TickSize
						: primary.GetLow(first.Bar) - ArrowOffsetTicks * TickSize;
					float y0 = chartScale.GetYByValue(basePrice);
					float y = y0;
					float away = first.Down ? -1f : 1f;		// screen direction away from the bar
					for (int i = i0; i < i1; i++)
					{
						Arrow a = arrowBuf[i];
						float headW, headH, tail;
						ArrowSize(a.Layer, out headW, out headH, out tail);
						float baseY = y + away * headH;
						float tailEnd = baseY + away * tail;
						float tailW = (float)Math.Min(4.0, Math.Max(1.5, LineWidth(a.Layer))) * dpiScale;
						RenderTarget.DrawLine(new Vector2(x, baseY), new Vector2(x, tailEnd), dxArrow, tailW, GetTailStyle(a.Layer));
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

		// Visible arrows of the layers with arrows on, sorted into groups (bar, side).
		private void CollectArrows(int from, int to)
		{
			arrowBuf.Clear();
			for (int t = 0; t < LayerCount; t++)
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

		// One box per chart bar and side: the rows of every layer whose leg (closed or live) ends there, biggest
		// layer on top.
		private void DrawLabels(ChartControl chartControl, ChartScale chartScale, int from, int to)
		{
			Bars primary = BarsArray != null && BarsArray.Length > 0 ? BarsArray[0] : null;
			if (primary == null)
				return;
			CollectRows(from, to);
			if (rowBuf.Count == 0)
				return;

			SharpDX.DirectWrite.TextFormat fmt = GetTextFormat();
			float gap = 2f * dpiScale;
			int i0 = 0;
			while (i0 < rowBuf.Count)
			{
				int i1 = i0 + 1;
				while (i1 < rowBuf.Count && rowBuf[i1].Bar == rowBuf[i0].Bar && rowBuf[i1].Above == rowBuf[i0].Above)
					i1++;
				DrawStack(chartControl, chartScale, primary, i0, i1 - i0, fmt, gap);
				i0 = i1;
			}
		}

		// Rows to draw, sorted into stacks. Fold (see the header): a row before the next bigger layer's last pivot
		// at or left of the screen's right edge is hidden (layers with labels off or no pivots are skipped); live
		// rows never are.
		private void CollectRows(int from, int to)
		{
			rowBuf.Clear();
			Bars primary = BarsArray[0];
			int right = Math.Min(to, primary.Count - 1);
			int next = -1;
			for (int t = LayerCount - 1; t >= 0; t--)
			{
				foldAt[t] = FoldOldLabels ? next : -1;
				if (ShowLabels(t))
				{
					int p = LastPivotBarAtOrBefore(t, right);
					if (p >= 0)
						next = p;
				}
			}

			for (int t = 0; t < LayerCount; t++)
			{
				if (!ShowLabels(t))
					continue;
				int fold = foldAt[t];
				BoxRow[] tags = snapTags[t];
				for (int i = 0; i < tags.Length; i++)
				{
					BoxRow g = tags[i];
					if (g.Bar > to)
						break;
					if (g.Bar < from || g.Bar < fold || IsEmpty(g))
						continue;
					rowBuf.Add(g);
				}
				BoxRow live = snapLiveTags[t];
				if (live != null && live.Bar >= from && live.Bar <= to && !IsEmpty(live))
					rowBuf.Add(live);
			}
			rowBuf.Sort(RowOrder);
		}

		// One solid black background per stack; each row is a short sample of its layer's line in the leg's
		// direction color, then the number in white bold. Positions are rounded to whole pixels so the text stays
		// crisp. Above a high the stack ends at the anchor; below a low it starts there. Prices from BarsArray[0].
		private void DrawStack(ChartControl chartControl, ChartScale chartScale, Bars primary, int start, int count,
			SharpDX.DirectWrite.TextFormat fmt, float gap)
		{
			BoxRow first = rowBuf[start];
			if (first.Bar < 0 || first.Bar >= primary.Count)
				return;
			var layouts = new SharpDX.DirectWrite.TextLayout[count];
			try
			{
				float maxW = 0f, total = 0f;
				for (int i = 0; i < count; i++)
				{
					BoxRow g = rowBuf[start + i];
					layouts[i] = new SharpDX.DirectWrite.TextLayout(NinjaTrader.Core.Globals.DirectWriteFactory, RowText(g), fmt, 2000f, 400f);
					maxW = Math.Max(maxW, layouts[i].Metrics.Width);
					total += layouts[i].Metrics.Height;
					if (RowLines(g) == 1)
						lastLineH = layouts[i].Metrics.Height;
				}
				total += gap * (count - 1);
				float pad = 4f * dpiScale;
				float sampleW = 18f * dpiScale, sampleGap = 6f * dpiScale;
				float w = pad + sampleW + sampleGap + maxW + pad;
				float boxH = pad + total + pad;
				double barPrice = first.Above ? primary.GetHigh(first.Bar) : primary.GetLow(first.Bar);
				double off = TagOffsetTicks * TickSize;
				float y = chartScale.GetYByValue(first.Above ? barPrice + off : barPrice - off);
				float ext;
				if (arrowExtent.TryGetValue(GroupKey(first.Bar, first.Above), out ext))		// beyond the arrows on this bar
				{
					double aOff = ArrowOffsetTicks * TickSize;
					float ya = chartScale.GetYByValue(first.Above ? barPrice + aOff : barPrice - aOff);
					y = first.Above ? Math.Min(y, ya - ext) : Math.Max(y, ya + ext);
				}
				float x = chartControl.GetXByBarIndex(ChartBars, first.Bar);
				float left = (float)Math.Round(x - w / 2f);
				float boxTop = (float)Math.Round(first.Above ? y - boxH : y);
				w = (float)Math.Ceiling(w);
				boxH = (float)Math.Ceiling(boxH);

				dxBlack.Opacity = 1f;
				RenderTarget.FillRectangle(new SharpDX.RectangleF(left, boxTop, w, boxH), dxBlack);

				float top = boxTop + (float)Math.Round(pad);
				for (int i = 0; i < count; i++)
				{
					BoxRow g = rowBuf[start + i];
					SharpDX.DirectWrite.TextLayout layout = layouts[i];
					float h = layout.Metrics.Height;
					SharpDX.Direct2D1.Brush b = g.Dir > 0 ? dxUp : dxDown;
					b.Opacity = 1f;

					// the layer's line sample in the direction color, centered on the row's first line
					float sy = (float)Math.Round(top + h / RowLines(g) / 2f);
					float sx = left + (float)Math.Round(pad);
					float sw = (float)Math.Min(6.0, Math.Max(1.0, LineWidth(g.Layer))) * dpiScale;
					RenderTarget.DrawLine(new Vector2(sx, sy), new Vector2(sx + sampleW, sy), b, sw, GetStrokeStyle(g.Layer));

					// the number: white, full opacity, on whole pixels
					dxWhite.Opacity = 1f;
					float tx = (float)Math.Round(sx + sampleW + sampleGap);
					RenderTarget.DrawTextLayout(new Vector2(tx, top), layout, dxWhite);
					top = (float)Math.Round(top + h + gap);
				}
			}
			finally
			{
				for (int i = 0; i < layouts.Length; i++)
					if (layouts[i] != null)
						layouts[i].Dispose();
			}
		}

		// Largest pivot bar of layer t at or before 'bar' (-1 when none). Pivot bars are ascending.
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

		// "62% buying" (up leg) or "58% selling" (down leg), + " so far" on the live leg, when there is delta for all its bars.
		private static string RowText(BoxRow g)
		{
			if (double.IsNaN(g.Share))
				return string.Empty;
			return g.Share.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "% " + (g.Dir > 0 ? "buying" : "selling") + (g.Live ? " so far" : string.Empty);
		}

		// No buying / selling figure: no row.
		private static bool IsEmpty(BoxRow g)
		{
			return double.IsNaN(g.Share);
		}

		private static int RowLines(BoxRow g)
		{
			return 1;
		}

		private SharpDX.DirectWrite.TextFormat GetTextFormat()
		{
			float size = Math.Max(8, LabelFontSize) * dpiScale;
			if (textFormat == null || textFormatSize != size)
			{
				if (textFormat != null) textFormat.Dispose();
				textFormat = new SharpDX.DirectWrite.TextFormat(NinjaTrader.Core.Globals.DirectWriteFactory, "Segoe UI",
					SharpDX.DirectWrite.FontWeight.Bold, SharpDX.DirectWrite.FontStyle.Normal, size)
				{
					TextAlignment = SharpDX.DirectWrite.TextAlignment.Leading
				};
				textFormatSize = size;
			}
			return textFormat;
		}

		// Dash patterns are in multiples of the line width. Dots are short flat dashes (Direct2D's own dot is a
		// zero-length dash that vanishes with flat caps).
		private SharpDX.Direct2D1.StrokeStyle GetStrokeStyle(int t)
		{
			DashStyleHelper kind = LineStyle(t);
			if (strokeStyles[t] != null && strokeKinds[t] == kind)
				return strokeStyles[t];
			if (strokeStyles[t] != null)
			{
				strokeStyles[t].Dispose();
				strokeStyles[t] = null;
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
			float[] dashes = Dashes(kind);
			if (dashes == null)
				strokeStyles[t] = new SharpDX.Direct2D1.StrokeStyle(NinjaTrader.Core.Globals.D2DFactory, props);
			else
			{
				props.DashStyle = SharpDX.Direct2D1.DashStyle.Custom;
				strokeStyles[t] = new SharpDX.Direct2D1.StrokeStyle(NinjaTrader.Core.Globals.D2DFactory, props, dashes);
			}
			strokeKinds[t] = kind;
			return strokeStyles[t];
		}

		private static float[] Dashes(DashStyleHelper kind)
		{
			switch (kind)
			{
				case DashStyleHelper.Dot: return new float[] { 1f, 2f };
				case DashStyleHelper.Dash: return new float[] { 4f, 3f };
				case DashStyleHelper.DashDot: return new float[] { 4f, 2f, 1f, 2f };
				case DashStyleHelper.DashDotDot: return new float[] { 4f, 2f, 1f, 2f, 1f, 2f };
				default: return null;
			}
		}

		// Arrow tails: the layer's line style in a tighter pattern, so a short tail still shows it.
		private SharpDX.Direct2D1.StrokeStyle GetTailStyle(int t)
		{
			DashStyleHelper kind = LineStyle(t);
			if (tailStyles[t] != null && tailKinds[t] == kind)
				return tailStyles[t];
			if (tailStyles[t] != null)
			{
				tailStyles[t].Dispose();
				tailStyles[t] = null;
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
			float[] dashes = TailDashes(kind);
			if (dashes == null)
				tailStyles[t] = new SharpDX.Direct2D1.StrokeStyle(NinjaTrader.Core.Globals.D2DFactory, props);
			else
			{
				props.DashStyle = SharpDX.Direct2D1.DashStyle.Custom;
				tailStyles[t] = new SharpDX.Direct2D1.StrokeStyle(NinjaTrader.Core.Globals.D2DFactory, props, dashes);
			}
			tailKinds[t] = kind;
			return tailStyles[t];
		}

		private static float[] TailDashes(DashStyleHelper kind)
		{
			switch (kind)
			{
				case DashStyleHelper.Dot: return new float[] { 1f, 1.5f };
				case DashStyleHelper.Dash: return new float[] { 2.5f, 1.5f };
				default: return Dashes(kind);
			}
		}

		private int GetStrength(int t)
		{
			return t == 0 ? Strength1 : t == 1 ? Strength2 : t == 2 ? Strength3 : Strength4;
		}

		private void SetStrength(int t, int v)
		{
			if (t == 0) Strength1 = v;
			else if (t == 1) Strength2 = v;
			else if (t == 2) Strength3 = v;
			else Strength4 = v;
		}

		private static int ClampStrength(int v)
		{
			return Math.Max(0, Math.Min(MaxStrength, v));
		}

		private bool ShowLines(int t)
		{
			return t == 0 ? ShowLines1 : t == 1 ? ShowLines2 : t == 2 ? ShowLines3 : ShowLines4;
		}

		private bool ShowLabels(int t)
		{
			return t == 0 ? ShowLabels1 : t == 1 ? ShowLabels2 : t == 2 ? ShowLabels3 : ShowLabels4;
		}

		private bool ShowArrows(int t)
		{
			return t == 0 ? ShowArrows1 : t == 1 ? ShowArrows2 : t == 2 ? ShowArrows3 : ShowArrows4;
		}

		// The 1-tick series and Order Flow+ delta load only when something uses them.
		private bool NeedDelta()
		{
			return ShowBuySell || ShowArrows1 || ShowArrows2 || ShowArrows3 || ShowArrows4;
		}

		private double LineWidth(int t)
		{
			return t == 0 ? LineWidth1 : t == 1 ? LineWidth2 : t == 2 ? LineWidth3 : LineWidth4;
		}

		private DashStyleHelper LineStyle(int t)
		{
			return t == 0 ? LineStyle1 : t == 1 ? LineStyle2 : t == 2 ? LineStyle3 : LineStyle4;
		}

		// Debug Logging: per layer, strength, pivot / leg counts, the last three pivots with the row of the leg
		// ending there, and the live row. Called under 'sync'.
		private void PrintDebug()
		{
			Print(string.Format("EvansSwingVolumeStrength v{0}: chart bars={1}, view {2}..{3}, state {4}, volume through bar {5}, delta {6} ({7} of {8} bars valid)",
				Version, BarsArray[0].Count, ChartBars.FromIndex, ChartBars.ToIndex, State, volThrough,
				cumulativeDelta != null ? "on" : "off", volThrough >= 0 ? cumDeltaOk[volThrough] : 0.0, volThrough + 1));
			for (int t = 0; t < layers.Length; t++)
			{
				Layer L = layers[t];
				var sb = new System.Text.StringBuilder();
				sb.AppendFormat("  layer {0}: strength={1} pivots={2} legs={3} arrows={4} processed={5}", t + 1, L.Strength, L.Pivots.Count, L.Legs.Count, L.Arrows.Count, L.ProcessedThrough);
				for (int i = Math.Max(0, L.Pivots.Count - 3); i < L.Pivots.Count; i++)
				{
					Pivot p = L.Pivots[i];
					Leg ending = null;
					for (int j = L.Legs.Count - 1; j >= 0; j--)
						if (L.Legs[j].End == p.Bar) { ending = L.Legs[j]; break; }
					string row = string.Empty;
					if (ending != null)
					{
						var g = new BoxRow { Dir = ending.Dir, Share = RoundPct(ending.Share) };
						row = " '" + RowText(g) + "'";
					}
					sb.AppendFormat(" | {0} {1} @ {2}{3}", p.IsHigh ? "H" : "L", p.Price, BarsArray[0].GetTime(p.Bar).ToString("MM/dd HH:mm"), row);
				}
				if (L.LiveTag != null)
					sb.AppendFormat(" | live '{0}' at {1}", RowText(L.LiveTag).Replace("\n", " / "), BarsArray[0].GetTime(L.LiveTag.Bar).ToString("MM/dd HH:mm"));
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
			if (textFormat != null) { textFormat.Dispose(); textFormat = null; textFormatSize = -1f; }
			for (int t = 0; t < LayerCount; t++)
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

		#region Properties — Layers

		[Range(0, 1000)]
		[Display(Name = "Strength", Description = "A swing high / low must beat this many chart bars on each side (0 = off). Confirmed from closed bars, so it is known Strength+1 bars later and never moves. Also set live from the box on the chart.", Order = 1, GroupName = "Layer 1")]
		public int Strength1 { get; set; }

		[Display(Name = "Show lines", Order = 2, GroupName = "Layer 1")]
		public bool ShowLines1 { get; set; }

		[Display(Name = "Show labels", Description = "This layer's rows in the boxes (dotted line sample).", Order = 3, GroupName = "Layer 1")]
		public bool ShowLabels1 { get; set; }

		[Display(Name = "Line style", Description = "Dotted by default: the smallest layer is the busiest, so it gets the lightest line.", Order = 4, GroupName = "Layer 1")]
		public DashStyleHelper LineStyle1 { get; set; }

		[Range(0.5, 10.0)]
		[Display(Name = "Line width", Order = 5, GroupName = "Layer 1")]
		public double LineWidth1 { get; set; }

		[Display(Name = "Show delta arrows", Description = "Price past this layer's last swing high with net selling since it (down arrow), or past its last swing low with net buying (up arrow). Smallest arrows, dotted tail. Needs Order Flow+.", Order = 6, GroupName = "Layer 1")]
		public bool ShowArrows1 { get; set; }

		[Range(0, 1000)]
		[Display(Name = "Strength", Description = "Bars on each side, on the chart's own bars (0 = off). Also set live from the box on the chart.", Order = 1, GroupName = "Layer 2")]
		public int Strength2 { get; set; }

		[Display(Name = "Show lines", Order = 2, GroupName = "Layer 2")]
		public bool ShowLines2 { get; set; }

		[Display(Name = "Show labels", Description = "This layer's rows in the boxes.", Order = 3, GroupName = "Layer 2")]
		public bool ShowLabels2 { get; set; }

		[Display(Name = "Line style", Order = 4, GroupName = "Layer 2")]
		public DashStyleHelper LineStyle2 { get; set; }

		[Range(0.5, 10.0)]
		[Display(Name = "Line width", Order = 5, GroupName = "Layer 2")]
		public double LineWidth2 { get; set; }

		[Display(Name = "Show delta arrows", Description = "Price past this layer's last swing high / low with net delta the other way since it. Tail in this layer's line style.", Order = 6, GroupName = "Layer 2")]
		public bool ShowArrows2 { get; set; }

		[Range(0, 1000)]
		[Display(Name = "Strength", Description = "Bars on each side, on the chart's own bars (0 = off). Also set live from the box on the chart.", Order = 1, GroupName = "Layer 3")]
		public int Strength3 { get; set; }

		[Display(Name = "Show lines", Order = 2, GroupName = "Layer 3")]
		public bool ShowLines3 { get; set; }

		[Display(Name = "Show labels", Description = "This layer's rows in the boxes.", Order = 3, GroupName = "Layer 3")]
		public bool ShowLabels3 { get; set; }

		[Display(Name = "Line style", Order = 4, GroupName = "Layer 3")]
		public DashStyleHelper LineStyle3 { get; set; }

		[Range(0.5, 10.0)]
		[Display(Name = "Line width", Order = 5, GroupName = "Layer 3")]
		public double LineWidth3 { get; set; }

		[Display(Name = "Show delta arrows", Description = "Price past this layer's last swing high / low with net delta the other way since it. Tail in this layer's line style.", Order = 6, GroupName = "Layer 3")]
		public bool ShowArrows3 { get; set; }

		[Range(0, 1000)]
		[Display(Name = "Strength", Description = "Bars on each side, on the chart's own bars (0 = off). 200 on 5m = 16h40 each side: daily-size swings, confirmed about 16h45 later. Also set live from the box on the chart.", Order = 1, GroupName = "Layer 4")]
		public int Strength4 { get; set; }

		[Display(Name = "Show lines", Order = 2, GroupName = "Layer 4")]
		public bool ShowLines4 { get; set; }

		[Display(Name = "Show labels", Description = "This layer's rows in the boxes (top row of a stack).", Order = 3, GroupName = "Layer 4")]
		public bool ShowLabels4 { get; set; }

		[Display(Name = "Line style", Order = 4, GroupName = "Layer 4")]
		public DashStyleHelper LineStyle4 { get; set; }

		[Range(0.5, 10.0)]
		[Display(Name = "Line width", Order = 5, GroupName = "Layer 4")]
		public double LineWidth4 { get; set; }

		[Display(Name = "Show delta arrows", Description = "Price past this layer's last swing high / low with net delta the other way since it. Biggest arrows, tail in this layer's line style.", Order = 6, GroupName = "Layer 4")]
		public bool ShowArrows4 { get; set; }

		#endregion

		#region Properties — Strength boxes

		[Display(Name = "Show strength boxes", Description = "Four boxes on the chart, one per layer after a sample of its line, to change the strengths without opening the properties.", Order = 1, GroupName = "Strength boxes")]
		public bool ShowStrengthBoxes { get; set; }

		[Display(Name = "Corner", Order = 2, GroupName = "Strength boxes")]
		public EvansStrengthBoxCorner BoxCorner { get; set; }

		[Range(0, 2000)]
		[Display(Name = "Offset X (px)", Description = "Distance from the left / right edge of the chart.", Order = 3, GroupName = "Strength boxes")]
		public int BoxOffsetX { get; set; }

		[Range(0, 2000)]
		[Display(Name = "Offset Y (px)", Description = "Distance from the top / bottom edge of the chart (the default clears the instrument label at the top left).", Order = 4, GroupName = "Strength boxes")]
		public int BoxOffsetY { get; set; }

		[Range(8, 30)]
		[Display(Name = "Font size", Order = 5, GroupName = "Strength boxes")]
		public int BoxFontSize { get; set; }

		#endregion

		#region Properties — Labels

		[Display(Name = "Fold old rows", Description = "Hide a row once it is before the next bigger layer's last pivot (layers with labels off are skipped). Rows at that pivot stay. Lines never fold. Scrolled back, this follows the right edge of the screen.", Order = 1, GroupName = "Labels")]
		public bool FoldOldLabels { get; set; }

		[Range(8, 40)]
		[Display(Name = "Label font size", Description = "White bold numbers on a solid black background.", Order = 2, GroupName = "Labels")]
		public int LabelFontSize { get; set; }

		[Range(0, 100)]
		[Display(Name = "Offset (ticks)", Description = "Distance of the box from the pivot high / low.", Order = 3, GroupName = "Labels")]
		public int TagOffsetTicks { get; set; }

		#endregion

		#region Properties — Delta arrows

		[XmlIgnore]
		[Display(Name = "Arrow color", Order = 1, GroupName = "Delta arrows")]
		public System.Windows.Media.Brush ArrowColor { get; set; }

		[Browsable(false)]
		public string ArrowColorSerialize
		{
			get { return Serialize.BrushToString(ArrowColor); }
			set { ArrowColor = Serialize.StringToBrush(value); }
		}

		[Range(0, 50)]
		[Display(Name = "Arrow offset (ticks)", Description = "Distance of the nearest arrow from the bar's high / low.", Order = 2, GroupName = "Delta arrows")]
		public int ArrowOffsetTicks { get; set; }

		#endregion

		#region Properties — Buying / selling

		[Display(Name = "Show % buying / selling (Order Flow+)", Description = "Off by default. One row per leg: the share of the leg's contracts bought at the ask (up leg) or sold at the bid (down leg). On ES it sits near 50% on almost every swing. Uses the same 1-tick series as the delta arrows; with this and every layer's arrows off, no tick data loads (faster).", Order = 1, GroupName = "Buying / selling")]
		public bool ShowBuySell { get; set; }

		#endregion

		#region Properties — Colors

		[XmlIgnore]
		[Display(Name = "Up color", Description = "Up legs and their boxes on every layer.", Order = 1, GroupName = "Colors")]
		public System.Windows.Media.Brush UpColor { get; set; }

		[Browsable(false)]
		public string UpColorSerialize
		{
			get { return Serialize.BrushToString(UpColor); }
			set { UpColor = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Down color", Description = "Down legs and their boxes on every layer.", Order = 2, GroupName = "Colors")]
		public System.Windows.Media.Brush DownColor { get; set; }

		[Browsable(false)]
		public string DownColorSerialize
		{
			get { return Serialize.BrushToString(DownColor); }
			set { DownColor = Serialize.StringToBrush(value); }
		}

		[Range(5, 100)]
		[Display(Name = "Line opacity %", Description = "One opacity for every line (no shades: the layer is the line style).", Order = 3, GroupName = "Colors")]
		public int LineOpacityPct { get; set; }

		#endregion

		#region Properties — Debug

		[Display(Name = "Debug logging", Description = "On the first render, print each layer's strength, counts, last three pivots with their rows and the live row to the NinjaScript Output window; also one line per strength change or volume switch. Render, auto-scale and key errors are always printed there.", Order = 1, GroupName = "Debug")]
		public bool DebugLogging { get; set; }

		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.EvansSwingVolumeStrength[] cacheEvansSwingVolumeStrength;
		public Evan.EvansSwingVolumeStrength EvansSwingVolumeStrength()
		{
			return EvansSwingVolumeStrength(Input);
		}

		public Evan.EvansSwingVolumeStrength EvansSwingVolumeStrength(ISeries<double> input)
		{
			if (cacheEvansSwingVolumeStrength != null)
				for (int idx = 0; idx < cacheEvansSwingVolumeStrength.Length; idx++)
					if (cacheEvansSwingVolumeStrength[idx] != null &&  cacheEvansSwingVolumeStrength[idx].EqualsInput(input))
						return cacheEvansSwingVolumeStrength[idx];
			return CacheIndicator<Evan.EvansSwingVolumeStrength>(new Evan.EvansSwingVolumeStrength(), input, ref cacheEvansSwingVolumeStrength);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.EvansSwingVolumeStrength EvansSwingVolumeStrength()
		{
			return indicator.EvansSwingVolumeStrength(Input);
		}

		public Indicators.Evan.EvansSwingVolumeStrength EvansSwingVolumeStrength(ISeries<double> input )
		{
			return indicator.EvansSwingVolumeStrength(input);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.EvansSwingVolumeStrength EvansSwingVolumeStrength()
		{
			return indicator.EvansSwingVolumeStrength(Input);
		}

		public Indicators.Evan.EvansSwingVolumeStrength EvansSwingVolumeStrength(ISeries<double> input )
		{
			return indicator.EvansSwingVolumeStrength(input);
		}
	}
}

#endregion
