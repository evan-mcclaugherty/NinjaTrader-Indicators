// ============================================================================
//  EvansSwingVolume  —  v2.0.0  (2026-11-06)
//  "Is there volume behind this push?" at a glance, drawn on the price chart.
//  An overlay: no panel of its own, nothing on the price scale. Discretionary
//  context only — no signals, no entries, no candle coloring.
//
//  Legs
//   A pivot high/low needs Strength bars on each side with strictly lower highs /
//   higher lows. A pivot is confirmed only from closed bars, so it is known
//   Strength+1 bars after it prints and never moves. Consecutive pivots of the
//   same kind keep the more extreme one, so pivots alternate and every leg runs
//   pivot -> pivot. The live leg runs from the last confirmed pivot to the bar
//   holding the current extreme. A leg that crosses the session close is read
//   from the session start only (the close says nothing about the next day).
//
//  Time of day
//   ES volume falls from the open into midday, so every bar's volume is divided
//   by the median of the same time slot over the last N sessions (Normalize By
//   Time Of Day, default on) before anything is compared. RelVol in the Data Box
//   is that number: 1.0 = normal for the time of day.
//
//  Leg lines
//   Pivot-to-pivot lines. Color = the leg's direction (Up / Down color). Shade =
//   whether volume built inside the leg (full), stayed flat (medium) or faded
//   (pale), from the median-of-pairwise-slopes fit of relative volume over the
//   leg. Width = the leg's weight (volume per bar, relative). The live leg is
//   dashed to its current extreme.
//
//  Labels (one box per pivot, above highs / below lows)
//   With the trend or no trend:  UP / DOWN  gaining | even | fading  = volume per
//     bar against the last leg in the same direction.
//   Against the trend:  BOUNCE (up leg in a bear) / DIP (down leg in a bull)
//     strong | plain | weak  = against the push just before it. A weak bounce in
//     a bear is the sellers still in charge; a strong dip in a bull is a warning.
//   Trend = higher pivot highs AND higher pivot lows (bull), both lower (bear),
//   otherwise none. Color = direction, shade = full / medium / pale by the same
//   rule, white text. Ratio and structure word are optional suffixes.
//   Second line, when the pivot bar was unusual (effort vs result):
//     CLIMAX  big volume AND big bar at the leg's end
//     ABSORB  a lot of volume for the distance (someone took the other side)
//     VACUUM  a lot of distance for the volume (nobody there; tends to retrace)
//   Live: the bar holding the live leg's extreme gets DRIVE (big volume, big
//   bar, direction color), ABSORB or VACUUM while that holds.
//
//  Delta (Order Flow+, optional)
//   Session cumulative delta from a 1-tick series, never drawn. When price pushes
//   past the last pivot of the opposite kind in the same session while delta sits
//   below (above) where it was at that pivot, an arrow marks the bar. One per leg.
//
//  v1.0.0 2026-11-06 first version (own panel: volume bars, push lines, leg tags).
//  v1.1.x 2026-11-06 effort-vs-result marks, ratio-based ABSORB / VACUUM, RelVol plot.
//  v1.2.x 2026-11-06 price-panel leg lines and pivot boxes, plain-language labels,
//                    direction colors with shades, boxed white text, one font.
//  v2.0.0 2026-11-06 overlay only: the volume panel, push lines and panel tags are
//                    gone; everything the panel said is on the chart. Settings
//                    regrouped (Legs, Labels, Leg Lines). Property names kept.
//  v2.0.1 2026-11-06 DRIVE boxes stay on the chart after the extreme moves on (a closed bar that
//                    was DRIVE keeps its box; the pivot box replaces it with CLIMAX if the leg
//                    ends there). ABSORB / VACUUM live marks are still transient.
//  v2.0.2 2026-11-06 one label style: white text, black fill, thick border in the label's color
//                    (shade = border opacity, Border Width setting). Keep Live Marks (default on)
//                    keeps DRIVE / ABSORB / VACUUM boxes after the extreme moves on; off = temporary.
//  v2.1.0 2026-11-06 labels drawn by the indicator itself (OnRender on the price panel, DPI-scaled,
//                    SemiBold, real border width) — NinjaTrader's text objects ignore the stroke
//                    width. Every leg line now ends in a label: plain UP / DOWN when there is nothing
//                    to compare against, and a live box at the tip of the dashed leg that reads the leg
//                    as it forms (effort word on the second line). Leg lines and arrows stay drawing objects.
//  v2.1.1 2026-11-06 Debug Logging: first-frame counts and first-box position to the Output window;
//                    render errors are always printed. Chart name hidden (DisplayName empty).
//  v2.1.2 2026-11-06 FIX: the renderer read bar prices from 'Bars', which on the render thread can be
//                    the 1-tick delta series (6.5M ticks), so every box landed at a tick price far
//                    off the panel. Prices now come from BarsArray[0], the chart's own series.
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
using NinjaTrader.NinjaScript.DrawingTools;
using NinjaTrader.NinjaScript.Indicators;
using SharpDX;
using SharpDX.Direct2D1;
#endregion

namespace NinjaTrader.NinjaScript.Indicators.Evan
{
	[CategoryOrder("Swings", 1)]
	[CategoryOrder("Volume", 2)]
	[CategoryOrder("Legs", 3)]
	[CategoryOrder("Labels", 4)]
	[CategoryOrder("Leg Lines", 5)]
	[CategoryOrder("Effort vs Result", 6)]
	[CategoryOrder("Delta", 7)]
	public class EvansSwingVolume : Indicator
	{
		public const string Version = "2.1.2";

		#region Types

		private sealed class Pivot
		{
			public int Bar;
			public double Price;
			public bool IsHigh;
		}

		private sealed class Leg
		{
			public int Start;			// pivot bar the leg leaves from (its bars are Start+1 .. End)
			public int End;				// pivot bar the leg ends on
			public int Dir;				// +1 up, -1 down
			public double AvgNorm;		// mean relative volume per bar (session-cut)
			public int Trend;			// +1 volume built inside the leg, -1 faded, 0 flat
			public string Verdict;		// null = no comparison available
			public int VerdictKind;		// 0 gaining, 1 fading, 2 even, 3 weak pb, 4 strong pb, 5 plain pb
			public double Ratio;
			public int Structure;		// +1 bull, -1 bear, 0 range, as read when the leg closed
		}

		#endregion

		#region Private fields

		// Per-bar data (grown as needed)
		private double[] rawVol = new double[0];
		private double[] normVol = new double[0];
		private double[] cumDelta = new double[0];
		private int processedThrough = -1;		// last CLOSED bar fully processed

		// Time-of-day normalization: slot (minutes of day of the bar's close time) -> prior sessions' volumes
		private readonly Dictionary<int, List<double>> slotSamples = new Dictionary<int, List<double>>();
		private readonly List<double> sessionVols = new List<double>();	// this session so far (fallback median)
		private readonly List<int> sessionStartBars = new List<int>();	// ascending; legs are cut here

		// Structure
		private readonly List<Pivot> pivots = new List<Pivot>();
		private readonly List<Leg> legs = new List<Leg>();

		// Live mark on the bar holding the live leg's extreme
		private int liveMarkBar = -1;
		private bool liveMarkUp;
		private string liveMarkText;
		// Labels are drawn by OnRender on the price panel (the indicator is an overlay). The data thread
		// writes the dictionary and publishes a snapshot array; OnRender reads only the snapshot.
		private sealed class LabelRec
		{
			public int Bar;
			public bool Above;
			public string Text;
			public System.Windows.Media.Brush Border;
			public float Opacity;
			public int OffsetTicks;
		}
		private readonly Dictionary<string, LabelRec> labels = new Dictionary<string, LabelRec>();
		private volatile LabelRec[] labelSnapshot = new LabelRec[0];

		// DX resources (UI thread)
		private readonly Dictionary<System.Windows.Media.Brush, SharpDX.Direct2D1.Brush> dxBrushes = new Dictionary<System.Windows.Media.Brush, SharpDX.Direct2D1.Brush>();
		private SharpDX.Direct2D1.Brush dxWhite, dxBlack;
		private SharpDX.DirectWrite.TextFormat textFormat;
		private float textFormatSize = -1f;
		private float dpiScale = 1f;
		private string renderError;
		private bool debugPrinted, debugBoxPrinted;

		// Label brushes for drawing objects: [0..2] up pale/mid/full, [3..5] down pale/mid/full
		private readonly System.Windows.Media.Brush[] labelBrushes = new System.Windows.Media.Brush[6];

		// Delta
		private OrderFlowCumulativeDelta cumulativeDelta;
		private double sessionDelta;			// running session cumulative delta through the last closed bar
		private int deltaSessionStart = -1;

		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "v" + Version + " — Volume read leg by leg between swing pivots, drawn on the price chart: leg lines, plain-language labels, effort marks, optional delta divergence arrows.";
				Name = "EvansSwingVolume";
				Calculate = Calculate.OnPriceChange;
				IsOverlay = true;
				DrawOnPricePanel = true;
				DisplayInDataBox = true;
				PaintPriceMarkers = false;
				IsAutoScale = false;			// the RelVol plot must never touch the price scale
				ScaleJustification = global::NinjaTrader.Gui.Chart.ScaleJustification.Right;
				IsSuspendedWhileInactive = true;
				MaximumBarsLookBack = MaximumBarsLookBack.TwoHundredFiftySix;

				// Swings
				Strength = 8;

				// Volume
				NormalizeByTimeOfDay = true;
				LookbackSessions = 10;
				MinSamples = 3;
				ProjectFormingBar = true;

				// Legs
				FlatBandPct = 15;
				MinLegBars = 3;
				VerdictBandPct = 15;

				// Labels
				ShowPivotTags = true;
				ShowRatio = false;
				ShowStructure = false;
				TagFontSize = 11;
				PivotTagOffsetTicks = 16;
				UpColor = FrozenBrush(0x2E, 0xCC, 0x71);
				DownColor = FrozenBrush(0xFF, 0x4D, 0x4D);
				MidShadePct = 65;
				PaleShadePct = 40;
				LabelBorderWidth = 3;

				// Leg lines
				ShowLegLines = true;
				LegLightVol = 0.6;
				LegHeavyVol = 2.0;
				LegMinWidth = 1;
				LegMaxWidth = 5;
				MaxLegsDrawn = 80;

				// Effort vs result
				ShowEffortMarks = true;
				HighVolMult = 1.5;
				AbsorbRatio = 2.0;
				BigRangeMult = 1.5;
				VacuumRatio = 0.5;
				RangePeriod = 20;
				EffortOffsetTicks = 6;
				KeepLiveMarks = true;
				AbsorbColor = FrozenBrush(0xFF, 0xA5, 0x00);
				VacuumColor = FrozenBrush(0x4A, 0x6F, 0xA5);
				ClimaxColor = FrozenBrush(0xFF, 0x4D, 0xFF);

				// Delta
				UseDelta = true;
				DeltaFlagColor = FrozenBrush(0xFF, 0xD7, 0x00);
				DeltaFlagOffsetTicks = 4;

				DebugLogging = false;

				// Invisible: carries each bar's relative volume (x the time slot's median) to the Data Box.
				AddPlot(new Stroke(System.Windows.Media.Brushes.Transparent, 1), PlotStyle.Line, "RelVol");
			}
			else if (State == State.Configure)
			{
				if (UseDelta)
					AddDataSeries(BarsPeriodType.Tick, 1);
			}
			else if (State == State.DataLoaded)
			{
				if (UseDelta)
					cumulativeDelta = OrderFlowCumulativeDelta(CumulativeDeltaType.BidAsk, CumulativeDeltaPeriod.Session, 0);
				processedThrough = -1;
				pivots.Clear();
				legs.Clear();
				slotSamples.Clear();
				sessionVols.Clear();
				sessionStartBars.Clear();
				sessionDelta = 0.0;
				deltaSessionStart = -1;
				liveMarkBar = -1;
				liveMarkText = null;
				labels.Clear();
				labelSnapshot = new LabelRec[0];
				Array.Clear(labelBrushes, 0, labelBrushes.Length);
				EnsureArrays(Math.Max(4096, Bars.Count + 256));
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

		// No name on the chart (as V2 did): the indicator's own boxes identify it.
		public override string DisplayName => State == State.SetDefaults ? Name : string.Empty;

		public override void OnRenderTargetChanged()
		{
			DisposeDx();
		}

		#region Calculation

		protected override void OnBarUpdate()
		{
			if (BarsInProgress == 1)
			{
				// Drive the cumulative delta with every tick of the 1-tick series.
				if (cumulativeDelta != null)
					cumulativeDelta.Update(cumulativeDelta.BarsArray[1].Count - 1, 1);
				return;
			}
			if (BarsInProgress != 0)
				return;

			EnsureArrays(CurrentBar + 1);

			if (State == State.Realtime)
				Values[0][0] = NormalizeLive(CurrentBar, Volume[0]);	// closed bars are set in ProcessClosedBar

			// Closed bars: in history every bar arrives complete; live, the previous bar closes on the first tick of this one.
			int lastClosed = State == State.Historical ? CurrentBar : CurrentBar - 1;
			for (int k = processedThrough + 1; k <= lastClosed; k++)
				ProcessClosedBar(k);

			// Live leg from the last pivot to the current extreme (every tick), live mark, delta divergence.
			UpdateLiveLeg();
		}

		private void ProcessClosedBar(int k)
		{
			if (Bars.IsFirstBarOfSessionByIndex(k))
			{
				sessionVols.Clear();
				sessionDelta = 0.0;
				deltaSessionStart = k;
				if (sessionStartBars.Count == 0 || sessionStartBars[sessionStartBars.Count - 1] < k)
					sessionStartBars.Add(k);
			}

			double v = (double)Bars.GetVolume(k);
			rawVol[k] = v;
			normVol[k] = NormalizeClosed(k, v);
			int relAgo = CurrentBar - k;
			if (relAgo >= 0 && relAgo < 256)
				Values[0][relAgo] = normVol[k];

			if (cumulativeDelta != null)
			{
				int ago = CurrentBar - k;
				double d = 0.0;
				if (ago >= 0 && cumulativeDelta.DeltaClose.IsValidDataPoint(ago) && cumulativeDelta.DeltaOpen.IsValidDataPoint(ago))
					d = cumulativeDelta.DeltaClose[ago] - cumulativeDelta.DeltaOpen[ago];
				sessionDelta += d;
			}
			cumDelta[k] = sessionDelta;

			processedThrough = k;

			// A candidate pivot needs Strength closed bars on each side: candidate c = k - Strength.
			int c = k - Strength;
			if (c - Strength < 0)
				return;
			double hi = Bars.GetHigh(c), lo = Bars.GetLow(c);
			bool isHigh = true, isLow = true;
			for (int j = c - Strength; j <= c + Strength; j++)
			{
				if (j == c) continue;
				if (Bars.GetHigh(j) >= hi) isHigh = false;
				if (Bars.GetLow(j) <= lo) isLow = false;
				if (!isHigh && !isLow) break;
			}
			if (isHigh) AddPivot(c, hi, true);
			if (isLow) AddPivot(c, lo, false);
		}

		// Relative volume of a closed bar: raw / median of the same time slot over prior sessions.
		// Fallback with too few samples: raw / median of this session so far. Off: raw volume.
		private double NormalizeClosed(int k, double v)
		{
			if (!NormalizeByTimeOfDay)
			{
				sessionVols.Add(v);
				return v;
			}
			DateTime t = Bars.GetTime(k);
			int slot = t.Hour * 60 + t.Minute;
			List<double> samples;
			if (!slotSamples.TryGetValue(slot, out samples))
			{
				samples = new List<double>();
				slotSamples[slot] = samples;
			}
			double med;
			if (samples.Count >= Math.Max(1, MinSamples))
				med = Median(samples);
			else
				med = sessionVols.Count > 0 ? Median(sessionVols) : v;

			samples.Add(v);
			while (samples.Count > Math.Max(1, LookbackSessions))
				samples.RemoveAt(0);
			sessionVols.Add(v);

			return med > 0.0 ? v / med : 1.0;
		}

		// Relative volume for the forming bar (no sample added), projected to full-bar pace.
		private double NormalizeLive(int k, double v)
		{
			v = ProjectToPace(k, v);
			if (!NormalizeByTimeOfDay)
				return v;
			DateTime t = Bars.GetTime(k);
			int slot = t.Hour * 60 + t.Minute;
			List<double> samples;
			double med;
			if (slotSamples.TryGetValue(slot, out samples) && samples.Count >= Math.Max(1, MinSamples))
				med = Median(samples);
			else
				med = sessionVols.Count > 0 ? Median(sessionVols) : v;
			return med > 0.0 ? v / med : 1.0;
		}

		// Live, minute bars: scale a forming bar's volume up to full-bar pace so a half-formed bar
		// doesn't read as thin. Closed bars pass through unchanged.
		private double ProjectToPace(int k, double v)
		{
			if (ProjectFormingBar && State == State.Realtime && BarsPeriod.BarsPeriodType == BarsPeriodType.Minute)
			{
				double period = BarsPeriod.Value * 60.0;
				double remaining = (Bars.GetTime(k) - NinjaTrader.Core.Globals.Now).TotalSeconds;
				double frac = 1.0 - remaining / period;
				if (frac > 0.2 && frac < 1.0)
					v = v / frac;
			}
			return v;
		}

		private double LiveRaw(int i)
		{
			return ProjectToPace(i, (double)Bars.GetVolume(i));
		}

		private static double Median(List<double> xs)
		{
			var a = xs.ToArray();
			Array.Sort(a);
			int n = a.Length;
			return n % 2 == 1 ? a[n / 2] : 0.5 * (a[n / 2 - 1] + a[n / 2]);
		}

		private void AddPivot(int bar, double price, bool isHigh)
		{
			if (pivots.Count > 0)
			{
				Pivot last = pivots[pivots.Count - 1];
				if (last.Bar >= bar)
					return;
				if (last.IsHigh == isHigh)
				{
					// Same kind twice in a row: keep the more extreme one, no new leg.
					bool more = isHigh ? price > last.Price : price < last.Price;
					if (more)
					{
						int oldBar = last.Bar;
						last.Bar = bar;
						last.Price = price;
						RecomputeLastLeg();
						RemoveLabel("ESVefr" + oldBar);
						RemoveLabel("ESVvt" + oldBar);
						RemoveDrawObject("ESVleg" + oldBar);
						MarkPivot(bar, isHigh);
					}
					return;
				}
			}
			pivots.Add(new Pivot { Bar = bar, Price = price, IsHigh = isHigh });
			if (pivots.Count >= 2)
				CloseLeg(pivots[pivots.Count - 2], pivots[pivots.Count - 1]);
			MarkPivot(bar, isHigh);
		}

		// The last pivot moved (replaced by a more extreme one): rebuild the leg that ends on it.
		private void RecomputeLastLeg()
		{
			if (legs.Count > 0 && pivots.Count >= 2)
			{
				legs.RemoveAt(legs.Count - 1);
				CloseLeg(pivots[pivots.Count - 2], pivots[pivots.Count - 1]);
			}
		}

		private void CloseLeg(Pivot from, Pivot to)
		{
			var leg = new Leg { Start = from.Bar, End = to.Bar, Dir = to.IsHigh ? 1 : -1 };
			FitLeg(leg, leg.End, false);
			Verdict(leg);
			legs.Add(leg);

			if (ShowLegLines)
			{
				DrawLegLine("ESVleg" + leg.End, from.Bar, from.Price, to.Bar, to.Price, leg, false);
				// Keep only the newest MaxLegsDrawn lines on the chart.
				int old = legs.Count - 1 - Math.Max(1, MaxLegsDrawn);
				if (old >= 0)
					RemoveDrawObject("ESVleg" + legs[old].End);
			}
		}

		// Relative volume over the leg's bars, cut at the last session start inside the leg (a leg across
		// the close says nothing about volume). AvgNorm = volume per bar for the verdicts and the line
		// width; Trend = whether volume built or faded inside the leg, from the median of all pairwise
		// slopes (Theil-Sen) so one auction bar can't tilt it.
		private void FitLeg(Leg leg, int endBar, bool live)
		{
			int s = leg.Start + 1, e = endBar;
			int cut = LastSessionStartAtOrBefore(e);
			if (cut > s)
				s = cut;
			int n = e - s + 1;
			leg.AvgNorm = 0.0;
			leg.Trend = 0;
			if (n < 1)
				return;

			double[] yn = new double[n];
			double sumN = 0.0;
			for (int i = 0; i < n; i++)
			{
				int bar = s + i;
				bool forming = live && bar == e;
				yn[i] = forming ? NormalizeLive(bar, (double)Bars.GetVolume(bar)) : normVol[bar];
				sumN += yn[i];
			}
			leg.AvgNorm = sumN / n;
			if (n < Math.Max(2, MinLegBars))
				return;

			double bN = TheilSenSlope(yn);
			double avgN = sumN / n;
			double pct = avgN > 0.0 ? bN * (n - 1) / avgN * 100.0 : 0.0;
			leg.Trend = pct > FlatBandPct ? 1 : (pct < -FlatBandPct ? -1 : 0);
		}

		private static double TheilSenSlope(double[] y)
		{
			int n = y.Length;
			var slopes = new List<double>(Math.Max(1, n * (n - 1) / 2));
			for (int i = 0; i < n; i++)
				for (int j = i + 1; j < n; j++)
					slopes.Add((y[j] - y[i]) / (j - i));
			return slopes.Count > 0 ? Median(slopes) : 0.0;
		}

		// Latest recorded session start at or before 'bar' (-1 when none).
		private int LastSessionStartAtOrBefore(int bar)
		{
			int lo = 0, hi = sessionStartBars.Count;
			while (lo < hi)
			{
				int mid = lo + (hi - lo) / 2;
				if (sessionStartBars[mid] <= bar) lo = mid + 1; else hi = mid;
			}
			return lo > 0 ? sessionStartBars[lo - 1] : -1;
		}

		// gaining / even / fading against the previous same-direction leg; against the structure,
		// weak / plain / strong pullback against the impulse just before.
		private void Verdict(Leg leg)
		{
			leg.Verdict = null;
			leg.Ratio = double.NaN;
			if (leg.AvgNorm <= 0.0)
				return;

			Leg prevSame = null, prevOpp = null;
			for (int i = legs.Count - 1; i >= 0; i--)
			{
				if (prevOpp == null && legs[i].Dir == -leg.Dir) prevOpp = legs[i];
				if (prevSame == null && legs[i].Dir == leg.Dir) prevSame = legs[i];
				if (prevOpp != null && prevSame != null) break;
			}

			int structure = Structure();
			leg.Structure = structure;
			bool counter = (structure == 1 && leg.Dir == -1) || (structure == -1 && leg.Dir == 1);
			double band = VerdictBandPct / 100.0;

			if (counter && prevOpp != null && prevOpp.AvgNorm > 0.0)
			{
				double r = leg.AvgNorm / prevOpp.AvgNorm;
				leg.Ratio = r;
				if (r <= 1.0 - band) { leg.Verdict = "weak pb"; leg.VerdictKind = 3; }
				else if (r >= 1.0 + band) { leg.Verdict = "strong pb"; leg.VerdictKind = 4; }
				else { leg.Verdict = "pb"; leg.VerdictKind = 5; }
				return;
			}
			if (prevSame != null && prevSame.AvgNorm > 0.0)
			{
				double r = leg.AvgNorm / prevSame.AvgNorm;
				leg.Ratio = r;
				if (r >= 1.0 + band) { leg.Verdict = "gaining"; leg.VerdictKind = 0; }
				else if (r <= 1.0 - band) { leg.Verdict = "fading"; leg.VerdictKind = 1; }
				else { leg.Verdict = "even"; leg.VerdictKind = 2; }
			}
		}

		// +1 bull (higher pivot highs and higher pivot lows), -1 bear, 0 none — from the last two of each.
		private int Structure()
		{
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

		private void UpdateLiveLeg()
		{
			if (pivots.Count == 0)
				return;
			Pivot last = pivots[pivots.Count - 1];
			var leg = new Leg { Start = last.Bar, End = CurrentBar, Dir = last.IsHigh ? -1 : 1 };
			FitLeg(leg, CurrentBar, State == State.Realtime);

			// The bar holding the live leg's extreme (highest high after a pivot low, lowest low after a pivot high).
			bool up = !last.IsHigh;
			int ext = -1;
			double best = 0.0;
			for (int i = last.Bar + 1; i <= CurrentBar; i++)
			{
				double v = up ? Bars.GetHigh(i) : Bars.GetLow(i);
				if (ext < 0 || (up ? v > best : v < best))
				{
					ext = i;
					best = v;
				}
			}

			if (ShowLegLines && ext >= 0)
				DrawLegLine("ESVlegLive", last.Bar, last.Price, ext, best, leg, true);
			Verdict(leg);			// the live leg read against the closed legs, as it forms
			UpdateLive(leg, up, ext);
			if (cumulativeDelta != null)
				CheckDivergence();
		}

		private void EnsureArrays(int needed)
		{
			if (rawVol.Length >= needed)
				return;
			int n = Math.Max(needed, rawVol.Length * 2);
			Array.Resize(ref rawVol, n);
			Array.Resize(ref normVol, n);
			Array.Resize(ref cumDelta, n);
		}

		#endregion

		#region Effort vs result

		// Effort = relative volume, result = relative range (against the average range of the RangePeriod
		// bars before); effort / result is the ratio the marks read. Null when the bar is ordinary.
		//   DRIVE / CLIMAX : effort >= High Volume AND result >= Big Range (both big)
		//   ABSORB         : effort at least the median AND effort / result >= Absorb Ratio
		//   VACUUM         : result at least average AND effort / result <= Vacuum Ratio
		private string ClassifyEffort(int bar, int dir, bool confirmedPivot, out System.Windows.Media.Brush brush)
		{
			brush = null;
			double avgRange = AvgRangeBefore(bar);
			if (avgRange <= 0.0)
				return null;
			double result = (Bars.GetHigh(bar) - Bars.GetLow(bar)) / avgRange;
			double effort = RelativeVolume(bar);
			double ratio = effort / Math.Max(result, 0.1);
			if (effort >= HighVolMult && result >= BigRangeMult)
			{
				brush = confirmedPivot ? ClimaxColor : LabelBrush(dir, 2);	// DRIVE wears the direction color
				return confirmedPivot ? "CLIMAX" : "DRIVE";
			}
			if (effort >= 1.0 && ratio >= AbsorbRatio) { brush = AbsorbColor; return "ABSORB"; }
			if (result >= 1.0 && ratio <= VacuumRatio) { brush = VacuumColor; return "VACUUM"; }
			return null;
		}

		private double AvgRangeBefore(int bar)
		{
			int n = Math.Max(1, RangePeriod), cnt = 0;
			double sum = 0.0;
			for (int i = bar - 1; i >= 0 && cnt < n; i--, cnt++)
				sum += Bars.GetHigh(i) - Bars.GetLow(i);
			return cnt >= 5 ? sum / cnt : 0.0;
		}

		private double RelativeVolume(int bar)
		{
			bool closed = bar <= processedThrough;
			if (NormalizeByTimeOfDay)
				return closed ? normVol[bar] : NormalizeLive(bar, (double)Bars.GetVolume(bar));
			double raw = closed ? rawVol[bar] : LiveRaw(bar);
			int n = Math.Max(1, RangePeriod), cnt = 0;
			double sum = 0.0;
			for (int i = Math.Min(bar, processedThrough + 1) - 1; i >= 0 && cnt < n; i--, cnt++)
				sum += rawVol[i];
			return cnt >= 5 && sum > 0.0 ? raw / (sum / cnt) : 1.0;
		}

		// Confirmed pivot: one box with the leg's verdict and the effort word (replaces the live mark on that bar).
		private void MarkPivot(int bar, bool isHigh)
		{
			if (liveMarkBar == bar)
			{
				liveMarkBar = -1;
				liveMarkText = null;
			}
			RemoveLabel("ESVlive");
			RemoveLabel("ESVkeep" + bar);		// a kept live mark on this bar is replaced by the pivot box
			System.Windows.Media.Brush effortBrush = null;
			string effort = ShowEffortMarks ? ClassifyEffort(bar, isHigh ? 1 : -1, true, out effortBrush) : null;
			Leg endLeg = legs.Count > 0 && legs[legs.Count - 1].End == bar ? legs[legs.Count - 1] : null;
			if (ShowPivotTags && endLeg != null)
				DrawPivotBox("ESVvt" + bar, bar, isHigh, endLeg, effort);	// every leg gets a label, even with nothing to compare against
			else if (effort != null)
				DrawEffortMark("ESVefr" + bar, bar, isHigh, effort, effortBrush);
		}

		// Live box at the bar holding the live leg's extreme: the leg read as it forms, with the effort word
		// (DRIVE / ABSORB / VACUUM) on a second line while that bar is unusual. When the extreme moves on, a
		// closed bar that had an effort word keeps it (Keep Live Marks).
		private void UpdateLive(Leg leg, bool up, int ext)
		{
			if (ext < 0)
			{
				RemoveLabel("ESVlive");
				return;
			}
			System.Windows.Media.Brush effortBrush = null;
			string effort = ShowEffortMarks ? ClassifyEffort(ext, up ? 1 : -1, false, out effortBrush) : null;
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
			if (ShowPivotTags)
				DrawPivotBox("ESVlive", ext, up, leg, effort);
			else if (effort != null)
				DrawEffortMark("ESVlive", ext, up, effort, effortBrush);
			else
				RemoveLabel("ESVlive");
		}

		// The live mark leaves its bar: with Keep Live Marks on, a closed bar keeps its effort word (DRIVE,
		// ABSORB or VACUUM) as a permanent box; otherwise nothing is left behind.
		private void ReleaseLiveMark()
		{
			if (KeepLiveMarks && liveMarkText != null && liveMarkBar <= processedThrough)
			{
				int dir = liveMarkUp ? 1 : -1;
				System.Windows.Media.Brush b = liveMarkText == "DRIVE" ? LabelBrush(dir, 2)
					: liveMarkText == "ABSORB" ? AbsorbColor : VacuumColor;
				DrawEffortMark("ESVkeep" + liveMarkBar, liveMarkBar, liveMarkUp, liveMarkText, b);
			}
			liveMarkBar = -1;
			liveMarkText = null;
		}

		#endregion

		#region Drawing

		// Pivot-to-pivot line: direction color, full shade when volume built inside the leg and pale when it
		// faded, width by the leg's weight. The live leg is dashed.
		private void DrawLegLine(string tag, int fromBar, double fromPrice, int toBar, double toPrice, Leg leg, bool live)
		{
			int a0 = CurrentBar - fromBar, a1 = CurrentBar - toBar;
			if (a0 < 0 || a1 < 0)
				return;
			System.Windows.Media.Brush brush = LabelBrush(leg.Dir, TrendLevel(leg.Trend));
			if (brush == null)
				return;
			Draw.Line(this, tag, false, a0, fromPrice, a1, toPrice, brush, live ? DashStyleHelper.Dash : DashStyleHelper.Solid, LegWidth(leg.AvgNorm));
		}

		private int LegWidth(double avgNorm)
		{
			int lo = Math.Max(1, LegMinWidth), hi = Math.Max(lo, LegMaxWidth);
			double span = LegHeavyVol - LegLightVol;
			double t = span > 0.0 ? (avgNorm - LegLightVol) / span : 0.5;
			t = Math.Max(0.0, Math.Min(1.0, t));
			return lo + (int)Math.Round(t * (hi - lo));
		}

		// One box per leg end (and one live box), above highs / below lows: the verdict, with the effort word
		// on a second line. Border in the direction color (the shade is the border's opacity), black fill, white text.
		private void DrawPivotBox(string tag, int bar, bool isHigh, Leg leg, string effortText)
		{
			string text = LabelText(leg);
			if (!string.IsNullOrEmpty(effortText))
				text += "\n" + effortText;
			int borderOpacity = leg.Verdict == null ? MidShadePct : (int)Math.Round(100.0 * ShadeOpacity(LabelLevel(leg.VerdictKind)));
			PutLabel(tag, bar, isHigh, text, LabelBrush(leg.Dir, 2), borderOpacity, PivotTagOffsetTicks);
		}

		// Effort word on its own (kept mark, or a pivot without a leg): border in the effort color.
		private void DrawEffortMark(string tag, int bar, bool aboveBar, string text, System.Windows.Media.Brush brush)
		{
			PutLabel(tag, bar, aboveBar, text, brush, 100, EffortOffsetTicks);
		}

		private void PutLabel(string tag, int bar, bool above, string text, System.Windows.Media.Brush border, int opacityPct, int offsetTicks)
		{
			if (border == null || string.IsNullOrEmpty(text))
			{
				RemoveLabel(tag);
				return;
			}
			labels[tag] = new LabelRec
			{
				Bar = bar, Above = above, Text = text, Border = border,
				Opacity = Math.Max(0.1f, Math.Min(1f, opacityPct / 100f)), OffsetTicks = offsetTicks
			};
			PublishLabels();
		}

		private void RemoveLabel(string tag)
		{
			if (labels.Remove(tag))
				PublishLabels();
		}

		private void PublishLabels()
		{
			var arr = new LabelRec[labels.Count];
			labels.Values.CopyTo(arr, 0);
			labelSnapshot = arr;
		}

		// Price beyond the last pivot of the opposite kind, in the same session, with session cumulative
		// delta below (above) what it was at that pivot: one arrow per leg.
		private void CheckDivergence()
		{
			if (pivots.Count < 2)
				return;
			Pivot last = pivots[pivots.Count - 1];
			Pivot prev = pivots[pivots.Count - 2];	// opposite kind of 'last'
			if (prev.Bar < deltaSessionStart)
				return;
			double dNow = sessionDelta;
			if (cumulativeDelta.DeltaClose.IsValidDataPoint(0) && cumulativeDelta.DeltaOpen.IsValidDataPoint(0))
				dNow += cumulativeDelta.DeltaClose[0] - cumulativeDelta.DeltaOpen[0];	// forming bar
			double dThen = cumDelta[prev.Bar];
			string tag = "ESVdiv" + prev.Bar;
			double offset = DeltaFlagOffsetTicks * TickSize;

			if (prev.IsHigh)
			{
				if (High[0] > prev.Price && dNow < dThen)
					Draw.ArrowDown(this, tag, false, 0, High[0] + offset, DeltaFlagColor);
			}
			else
			{
				if (Low[0] < prev.Price && dNow > dThen)
					Draw.ArrowUp(this, tag, false, 0, Low[0] - offset, DeltaFlagColor);
			}
		}

		#endregion

		#region Rendering (labels)

		// The one label style: white text, black fill, thick border in the label's color (opacity = shade).
		// Drawn on the price panel, DPI-scaled, same font as the old panel tags.
		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			LabelRec[] snap = labelSnapshot;
			if (DebugLogging && !debugPrinted)
			{
				debugPrinted = true;
				Print(string.Format("EvansSwingVolume v{0} render: labels={1} pivots={2} legs={3} RenderTarget={4} ChartBars={5} bars={6} view={7}..{8}",
					Version, snap.Length, pivots.Count, legs.Count, RenderTarget != null, ChartBars != null,
					BarsArray != null && BarsArray.Length > 0 && BarsArray[0] != null ? BarsArray[0].Count : -1, ChartBars != null ? ChartBars.FromIndex : -1, ChartBars != null ? ChartBars.ToIndex : -1));
			}
			try
			{
				base.OnRender(chartControl, chartScale);
				// On the render thread 'Bars' can point at the 1-tick delta series; the labels index the
				// primary (chart) series, so read prices from it explicitly.
				Bars primary = BarsArray != null && BarsArray.Length > 0 ? BarsArray[0] : null;
				if (RenderTarget == null || ChartBars == null || primary == null || snap.Length == 0)
					return;
				if (ChartBars.FromIndex < 0 || ChartBars.ToIndex < 0)
					return;

				PresentationSource source = PresentationSource.FromVisual(chartControl);
				dpiScale = source != null && source.CompositionTarget != null
					? (float)source.CompositionTarget.TransformToDevice.M22
					: 1f;

				if (dxWhite == null)
					dxWhite = System.Windows.Media.Brushes.White.ToDxBrush(RenderTarget);
				if (dxBlack == null)
					dxBlack = System.Windows.Media.Brushes.Black.ToDxBrush(RenderTarget);
				SharpDX.DirectWrite.TextFormat fmt = GetTextFormat();
				float pad = 4f * dpiScale;
				float bw = Math.Max(1, LabelBorderWidth) * dpiScale;
				int from = ChartBars.FromIndex, to = ChartBars.ToIndex;

				foreach (LabelRec l in snap)
				{
					if (l.Bar < from || l.Bar > to || l.Bar >= primary.Count)
						continue;
					SharpDX.Direct2D1.Brush border = GetDxBrush(l.Border);
					if (border == null)
						continue;
					double price = l.Above
						? primary.GetHigh(l.Bar) + l.OffsetTicks * TickSize
						: primary.GetLow(l.Bar) - l.OffsetTicks * TickSize;
					float x = chartControl.GetXByBarIndex(ChartBars, l.Bar);
					float y = chartScale.GetYByValue(price);

					using (var layout = new SharpDX.DirectWrite.TextLayout(NinjaTrader.Core.Globals.DirectWriteFactory, l.Text, fmt, 2000f, 400f))
					{
						float tw = layout.Metrics.Width, th = layout.Metrics.Height;
						layout.MaxWidth = tw + 1f;				// the format centers each line inside this width
						float w = tw + 2f * pad, h = th + 2f * pad;
						float left = x - w / 2f;
						float top = l.Above ? y - h : y;		// box sits on the anchor, away from the bar
						var rect = new SharpDX.RectangleF(left, top, w, h);
						if (DebugLogging && !debugBoxPrinted)
						{
							debugBoxPrinted = true;
							Print(string.Format("EvansSwingVolume first box: bar={0} text='{1}' x={2:0} y={3:0} w={4:0} h={5:0} panel X={6} Y={7} W={8} H={9} dpi={10:0.00}",
								l.Bar, l.Text.Replace("\n", "/"), x, y, w, h, ChartPanel.X, ChartPanel.Y, ChartPanel.W, ChartPanel.H, dpiScale));
						}
						RenderTarget.FillRectangle(rect, dxBlack);
						border.Opacity = l.Opacity;
						RenderTarget.DrawRectangle(rect, border, bw);
						border.Opacity = 1f;
						RenderTarget.DrawTextLayout(new Vector2(left + pad, top + pad), layout, dxWhite);
					}
				}
			}
			catch (Exception ex)
			{
				DisposeDx();
				if (renderError != ex.Message)
				{
					renderError = ex.Message;		// once per distinct error, never silent
					Print("EvansSwingVolume v" + Version + " render error: " + ex);
				}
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

		private SharpDX.Direct2D1.Brush GetDxBrush(System.Windows.Media.Brush src)
		{
			if (src == null)
				return null;
			SharpDX.Direct2D1.Brush b;
			if (dxBrushes.TryGetValue(src, out b))
				return b;
			b = src.ToDxBrush(RenderTarget);
			dxBrushes[src] = b;
			return b;
		}

		private void DisposeDx()
		{
			foreach (SharpDX.Direct2D1.Brush b in dxBrushes.Values)
				if (b != null) b.Dispose();
			dxBrushes.Clear();
			if (dxWhite != null) { dxWhite.Dispose(); dxWhite = null; }
			if (dxBlack != null) { dxBlack.Dispose(); dxBlack = null; }
			if (textFormat != null) { textFormat.Dispose(); textFormat = null; textFormatSize = -1f; }
		}

		#endregion

		#region Labels and colors

		// Plain-language label. With the trend or no trend: UP / DOWN gaining | even | fading (against the last
		// leg in the same direction). Against the trend: BOUNCE (up leg in a bear) / DIP (down leg in a bull)
		// strong | plain | weak (against the push just before it).
		private string LabelText(Leg leg)
		{
			if (leg.Verdict == null)
				return leg.Dir == 1 ? "UP" : "DOWN";		// nothing to compare against yet
			string text;
			int k = leg.VerdictKind;
			if (k >= 3)
			{
				string what = leg.Dir == 1 ? "BOUNCE" : "DIP";
				text = k == 4 ? what + " strong" : k == 3 ? what + " weak" : what;
			}
			else
			{
				string what = leg.Dir == 1 ? "UP" : "DOWN";
				text = k == 0 ? what + " gaining" : k == 1 ? what + " fading" : what + " even";
			}
			if (ShowRatio && !double.IsNaN(leg.Ratio))
				text += " ×" + leg.Ratio.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
			if (ShowStructure)
				text += leg.Structure == 1 ? " bull" : leg.Structure == -1 ? " bear" : " range";
			return text;
		}

		// How much volume stood behind the leg: 2 = full shade (gaining / strong), 1 = medium (even / plain),
		// 0 = pale (fading / weak).
		private static int LabelLevel(int kind)
		{
			switch (kind)
			{
				case 0: case 4: return 2;
				case 2: case 5: return 1;
				default: return 0;
			}
		}

		private static int TrendLevel(int trend)
		{
			return trend > 0 ? 2 : trend < 0 ? 0 : 1;
		}

		private double ShadeOpacity(int level)
		{
			return level >= 2 ? 1.0 : level == 1 ? MidShadePct / 100.0 : PaleShadePct / 100.0;
		}

		// Direction color at the level's shade, for drawing objects (cached, frozen).
		private System.Windows.Media.Brush LabelBrush(int dir, int level)
		{
			int idx = (dir == 1 ? 0 : 3) + Math.Max(0, Math.Min(2, level));
			if (labelBrushes[idx] != null)
				return labelBrushes[idx];
			var src = (dir == 1 ? UpColor : DownColor) as System.Windows.Media.SolidColorBrush;
			if (src == null)
				return dir == 1 ? UpColor : DownColor;
			var b = new System.Windows.Media.SolidColorBrush(src.Color) { Opacity = ShadeOpacity(level) };
			b.Freeze();
			labelBrushes[idx] = b;
			return b;
		}

		private static System.Windows.Media.SolidColorBrush FrozenBrush(byte r, byte g, byte b)
		{
			var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
			brush.Freeze();
			return brush;
		}

		#endregion

		#region Properties — Swings

		[NinjaScriptProperty]
		[Range(1, 100)]
		[Display(Name = "Strength", Description = "A pivot needs this many bars on each side with lower highs / higher lows. Confirmed from closed bars, so it is known Strength+1 bars later and never moves.", Order = 1, GroupName = "Swings")]
		public int Strength { get; set; }

		#endregion

		#region Properties — Volume

		[Display(Name = "Normalize by time of day", Description = "Divide each bar's volume by the median of the same time slot over prior sessions before comparing anything (removes the open-to-midday decline). RelVol in the Data Box is that number.", Order = 1, GroupName = "Volume")]
		public bool NormalizeByTimeOfDay { get; set; }

		[Range(1, 60)]
		[Display(Name = "Lookback sessions", Description = "How many prior sessions feed each time slot's median.", Order = 2, GroupName = "Volume")]
		public int LookbackSessions { get; set; }

		[Range(1, 60)]
		[Display(Name = "Min samples", Description = "Until a time slot has this many prior sessions, bars are normalized by the median of the current session so far. Load enough days for this to be met.", Order = 3, GroupName = "Volume")]
		public int MinSamples { get; set; }

		[Display(Name = "Project forming bar", Description = "Live: scale the forming bar's volume up to full-bar pace (minute bars only), so a half-formed bar doesn't read as thin.", Order = 4, GroupName = "Volume")]
		public bool ProjectFormingBar { get; set; }

		#endregion

		#region Properties — Legs

		[Range(0, 100)]
		[Display(Name = "Verdict band %", Description = "A leg must differ from the leg it is compared with by at least this much (volume per bar, relative) to read gaining / fading or weak / strong.", Order = 1, GroupName = "Legs")]
		public int VerdictBandPct { get; set; }

		[Range(0, 100)]
		[Display(Name = "Flat band %", Description = "Change of relative volume across the leg, as a percent of its average, needed before the leg line reads as building (full shade) or fading (pale) instead of flat (medium).", Order = 2, GroupName = "Legs")]
		public int FlatBandPct { get; set; }

		[Range(2, 50)]
		[Display(Name = "Min leg bars", Description = "Legs shorter than this always read as flat.", Order = 3, GroupName = "Legs")]
		public int MinLegBars { get; set; }

		#endregion

		#region Properties — Labels

		[Display(Name = "Show labels", Description = "One box per pivot: the leg's verdict, with the effort word (CLIMAX / ABSORB / VACUUM) on a second line when the pivot bar was unusual.", Order = 1, GroupName = "Labels")]
		public bool ShowPivotTags { get; set; }

		[Display(Name = "Show ratio", Description = "Append the ratio (this leg / compared leg) to the verdict.", Order = 2, GroupName = "Labels")]
		public bool ShowRatio { get; set; }

		[Display(Name = "Show structure", Description = "Append the structure the verdict was read against: bull, bear or range.", Order = 3, GroupName = "Labels")]
		public bool ShowStructure { get; set; }

		[Range(6, 30)]
		[Display(Name = "Font size", Order = 4, GroupName = "Labels")]
		public int TagFontSize { get; set; }

		[Range(0, 100)]
		[Display(Name = "Offset (ticks)", Description = "Distance of the box from the pivot high / low.", Order = 5, GroupName = "Labels")]
		public int PivotTagOffsetTicks { get; set; }

		[XmlIgnore]
		[Display(Name = "Up color", Description = "Up legs, labels and lines. Full shade = gaining / strong / volume building, medium = even / plain / flat, pale = fading / weak.", Order = 6, GroupName = "Labels")]
		public System.Windows.Media.Brush UpColor { get; set; }

		[Browsable(false)]
		public string UpColorSerialize
		{
			get { return Serialize.BrushToString(UpColor); }
			set { UpColor = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Down color", Description = "Down legs, same shading rule.", Order = 7, GroupName = "Labels")]
		public System.Windows.Media.Brush DownColor { get; set; }

		[Browsable(false)]
		public string DownColorSerialize
		{
			get { return Serialize.BrushToString(DownColor); }
			set { DownColor = Serialize.StringToBrush(value); }
		}

		[Range(10, 100)]
		[Display(Name = "Medium shade %", Description = "Opacity of the medium shade (even / plain / flat).", Order = 8, GroupName = "Labels")]
		public int MidShadePct { get; set; }

		[Range(10, 100)]
		[Display(Name = "Pale shade %", Description = "Opacity of the pale shade (fading / weak).", Order = 9, GroupName = "Labels")]
		public int PaleShadePct { get; set; }

		[Range(1, 10)]
		[Display(Name = "Border width", Description = "Thickness of the box border. Boxes are black with white text; the border carries the color and the shade.", Order = 10, GroupName = "Labels")]
		public int LabelBorderWidth { get; set; }

		#endregion

		#region Properties — Leg Lines

		[Display(Name = "Show leg lines", Description = "Pivot-to-pivot lines: direction color, full shade when volume built inside the leg and pale when it faded, thicker = heavier leg. The live leg is dashed to its current extreme.", Order = 1, GroupName = "Leg Lines")]
		public bool ShowLegLines { get; set; }

		[Range(0.1, 5.0)]
		[Display(Name = "Light leg (× median)", Description = "Legs at or below this volume per bar draw at the minimum width.", Order = 2, GroupName = "Leg Lines")]
		public double LegLightVol { get; set; }

		[Range(0.2, 20.0)]
		[Display(Name = "Heavy leg (× median)", Description = "Legs at or above this volume per bar draw at the maximum width.", Order = 3, GroupName = "Leg Lines")]
		public double LegHeavyVol { get; set; }

		[Range(1, 10)]
		[Display(Name = "Min width", Order = 4, GroupName = "Leg Lines")]
		public int LegMinWidth { get; set; }

		[Range(1, 15)]
		[Display(Name = "Max width", Order = 5, GroupName = "Leg Lines")]
		public int LegMaxWidth { get; set; }

		[Range(1, 1000)]
		[Display(Name = "Legs drawn", Description = "Only the newest N leg lines stay on the chart.", Order = 6, GroupName = "Leg Lines")]
		public int MaxLegsDrawn { get; set; }

		#endregion

		#region Properties — Effort vs Result

		[Display(Name = "Show effort marks", Description = "At the bar holding each leg's extreme: CLIMAX (big volume, big bar, confirmed leg end), ABSORB (a lot of volume for the distance), VACUUM (a lot of distance for the volume), DRIVE (big volume, big bar, leg still live). Ordinary bars get nothing.", Order = 1, GroupName = "Effort vs Result")]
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
		[Display(Name = "Range period (bars)", Description = "How many bars before the marked bar set the average range (and the average volume when normalization is off).", Order = 6, GroupName = "Effort vs Result")]
		public int RangePeriod { get; set; }

		[Range(0, 50)]
		[Display(Name = "Live mark offset (ticks)", Description = "Distance of the live DRIVE / ABSORB / VACUUM box from the bar.", Order = 7, GroupName = "Effort vs Result")]
		public int EffortOffsetTicks { get; set; }

		[Display(Name = "Keep live marks", Description = "On: when the live extreme moves on, a closed bar that read DRIVE / ABSORB / VACUUM keeps its box. Off: those marks are temporary and vanish; only pivot boxes stay.", Order = 8, GroupName = "Effort vs Result")]
		public bool KeepLiveMarks { get; set; }

		[XmlIgnore]
		[Display(Name = "ABSORB color", Order = 8, GroupName = "Effort vs Result")]
		public System.Windows.Media.Brush AbsorbColor { get; set; }

		[Browsable(false)]
		public string AbsorbColorSerialize
		{
			get { return Serialize.BrushToString(AbsorbColor); }
			set { AbsorbColor = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "VACUUM color", Order = 9, GroupName = "Effort vs Result")]
		public System.Windows.Media.Brush VacuumColor { get; set; }

		[Browsable(false)]
		public string VacuumColorSerialize
		{
			get { return Serialize.BrushToString(VacuumColor); }
			set { VacuumColor = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "CLIMAX color", Order = 10, GroupName = "Effort vs Result")]
		public System.Windows.Media.Brush ClimaxColor { get; set; }

		[Browsable(false)]
		public string ClimaxColorSerialize
		{
			get { return Serialize.BrushToString(ClimaxColor); }
			set { ClimaxColor = Serialize.StringToBrush(value); }
		}

		#endregion

		#region Properties — Delta

		[Display(Name = "Use delta (Order Flow+)", Description = "Load a 1-tick series and compute session cumulative delta (never drawn) for the divergence arrows. Off = no tick data, no arrows, faster load.", Order = 1, GroupName = "Delta")]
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
		[Display(Name = "Arrow offset (ticks)", Order = 3, GroupName = "Delta")]
		public int DeltaFlagOffsetTicks { get; set; }

		#endregion

		#region Properties — Debug

		[Display(Name = "Debug logging", Description = "Print label / pivot counts on the first render to the NinjaScript Output window. Render errors are always printed there.", Order = 1, GroupName = "Debug")]
		public bool DebugLogging { get; set; }

		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.EvansSwingVolume[] cacheEvansSwingVolume;
		public Evan.EvansSwingVolume EvansSwingVolume(int strength)
		{
			return EvansSwingVolume(Input, strength);
		}

		public Evan.EvansSwingVolume EvansSwingVolume(ISeries<double> input, int strength)
		{
			if (cacheEvansSwingVolume != null)
				for (int idx = 0; idx < cacheEvansSwingVolume.Length; idx++)
					if (cacheEvansSwingVolume[idx] != null && cacheEvansSwingVolume[idx].Strength == strength && cacheEvansSwingVolume[idx].EqualsInput(input))
						return cacheEvansSwingVolume[idx];
			return CacheIndicator<Evan.EvansSwingVolume>(new Evan.EvansSwingVolume(){ Strength = strength }, input, ref cacheEvansSwingVolume);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.EvansSwingVolume EvansSwingVolume(int strength)
		{
			return indicator.EvansSwingVolume(Input, strength);
		}

		public Indicators.Evan.EvansSwingVolume EvansSwingVolume(ISeries<double> input , int strength)
		{
			return indicator.EvansSwingVolume(input, strength);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.EvansSwingVolume EvansSwingVolume(int strength)
		{
			return indicator.EvansSwingVolume(Input, strength);
		}

		public Indicators.Evan.EvansSwingVolume EvansSwingVolume(ISeries<double> input , int strength)
		{
			return indicator.EvansSwingVolume(input, strength);
		}
	}
}

#endregion
