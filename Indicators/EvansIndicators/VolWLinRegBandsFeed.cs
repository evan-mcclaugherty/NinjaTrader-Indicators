#region Using declarations
using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Collections.Generic;
using System.Windows.Media;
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
	[CategoryOrder("Parameters", 1)]
	[CategoryOrder("Regression", 2)]
	[CategoryOrder("Whole (1, 2, 3...)", 3)]
	[CategoryOrder("1/2", 4)]
	[CategoryOrder("1/3", 5)]
	[CategoryOrder("2/3", 6)]
	[CategoryOrder("1/4", 7)]
	[CategoryOrder("3/4", 8)]
	[CategoryOrder("1/6", 9)]
	[CategoryOrder("5/6", 10)]
	[CategoryOrder("1/8", 11)]
	[CategoryOrder("3/8", 12)]
	[CategoryOrder("5/8", 13)]
	[CategoryOrder("7/8", 14)]
	[CategoryOrder("Middle Lines", 15)]
	[CategoryOrder("Highlight", 16)]
	public class VolWLinRegBandsFeed : Indicator
	{
		#region Private fields

		// Session-boundary bar indices, built incrementally in OnBarUpdate (SessionIterator only
		// supports sequential forward calls, so this is recorded as bars are seen rather than
		// computed on demand) — lets SessionsToBarsAtBar answer "N sessions back from bar X" via
		// a simple backward scan instead of needing a fresh full-history pass each time.
		private SessionIterator sessionIterator;
		private readonly List<int> sessionStartBars = new List<int>();

		// Rolling sums for O(1) incremental regression
		private int rollingLength = -1;
		private int lastRollingBar = -1;
		private bool rollingReady;
		private double rollingSumY;
		private double rollingSumXY;
		private double rollingSumY2;
		private double rollingSumW;
		private double rollingSumWX;
		private double rollingSumWXX;
		private double rollingSumWY;
		private double rollingSumWXY;
		private double lastCurrentValue;
		private double lastCurrentWeight;

		// Precomputed constants for the length
		private int cachedLength = -1;
		private double cachedSumX;
		private double cachedSumXX;

		// Window length the full series was last computed with — drives the live
		// drift-rebuild in OnBarUpdate so reloads never shift the trail noticeably.
		private int lastSeriesRebuildLen = -1;

		// Cached regression results per bar
		private int lastCalcBar = -1;
		private double lastRegValue = double.NaN;
		private double lastStdDev = double.NaN;

		// Per-bar arrays for OnRender (regression value, stddev)
		private double[] regValues;
		private double[] stdValues;
		private int regArraySize;

		// DX brushes — recreated each OnRender frame to avoid wrong-resource-domain errors
		private SharpDX.Direct2D1.Brush dxRegression;
		private SharpDX.Direct2D1.Brush dxWhole;
		private SharpDX.Direct2D1.Brush dxHalf;
		private SharpDX.Direct2D1.Brush dxThird;
		private SharpDX.Direct2D1.Brush dxTwoThird;
		private SharpDX.Direct2D1.Brush dxQuarter;
		private SharpDX.Direct2D1.Brush dxThreeQuarter;
		private SharpDX.Direct2D1.Brush dxSixth;
		private SharpDX.Direct2D1.Brush dxFiveSixth;
		private SharpDX.Direct2D1.Brush dxEighth;
		private SharpDX.Direct2D1.Brush dxThreeEighth;
		private SharpDX.Direct2D1.Brush dxFiveEighth;
		private SharpDX.Direct2D1.Brush dxSevenEighth;
		private SharpDX.Direct2D1.Brush dxMiddle;

		// Stroke styles
		private StrokeStyle ssRegression;
		private StrokeStyle ssWhole;
		private StrokeStyle ssHalf;
		private StrokeStyle ssThird;
		private StrokeStyle ssTwoThird;
		private StrokeStyle ssQuarter;
		private StrokeStyle ssThreeQuarter;
		private StrokeStyle ssSixth;
		private StrokeStyle ssFiveSixth;
		private StrokeStyle ssEighth;
		private StrokeStyle ssThreeEighth;
		private StrokeStyle ssFiveEighth;
		private StrokeStyle ssSevenEighth;
		private StrokeStyle ssMiddle;

		// Highlight tracking — set of line keys currently highlighted (triple-click toggles membership)
		private HashSet<string> highlightedLines = new HashSet<string>();
		private ChartScale cachedChartScale;
		private ChartControl cachedChartControl;
		private SharpDX.Direct2D1.Brush dxHighlight;
		private StrokeStyle ssHighlight;

		// On-chart UI
		private Grid lengthUiRoot;
		private Border lengthUiBorder;
		private Button lengthMinusButton;
		private Button lengthPlusButton;
		private Button lengthApplyButton;
		private TextBox lengthTextBox;
		private TextBlock lengthDaysLabel;
		private bool lengthUiAdded;
		private bool suppressLengthTextChange;

		// Cached dash styles for invalidation
		private DashStyleHelper lastDsRegression;
		private DashStyleHelper lastDsWhole;
		private DashStyleHelper lastDsHalf;
		private DashStyleHelper lastDsThird;
		private DashStyleHelper lastDsTwoThird;
		private DashStyleHelper lastDsQuarter;
		private DashStyleHelper lastDsThreeQuarter;
		private DashStyleHelper lastDsSixth;
		private DashStyleHelper lastDsFiveSixth;
		private DashStyleHelper lastDsEighth;
		private DashStyleHelper lastDsThreeEighth;
		private DashStyleHelper lastDsFiveEighth;
		private DashStyleHelper lastDsSevenEighth;

		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "Data-feed copy of VolWLinRegBands: identical regression/band math, plus public accessors (GetRegressionValue/GetStdDevValue/GetBandValue) so a Strategy can read the same lines. Not the original indicator — edit only this file.";
				Name = "VolWLinRegBandsFeed";
				Calculate = Calculate.OnPriceChange;
				IsOverlay = true;
				DisplayInDataBox = false;
				DrawOnPricePanel = true;
				PaintPriceMarkers = false;
				ScaleJustification = global::NinjaTrader.Gui.Chart.ScaleJustification.Right;
				// Unlike the original (chart-only) indicator, this copy is meant to run headless as a
				// Strategy's data source with no visible chart panel of its own — must never suspend.
				IsSuspendedWhileInactive = false;
				IsAutoScale = false;
				MaximumBarsLookBack = MaximumBarsLookBack.Infinite;

				// The original has zero AddPlot calls (all output is custom OnRender drawing), which
				// is fine on a chart but appears to leave NinjaTrader with nothing it considers worth
				// updating when this runs headless as a Strategy's private sub-indicator (no chart
				// panel, no plot series) — OnBarUpdate never fires in that case. A transparent plot,
				// mirrored from regValues each bar below, forces the engine to treat this as live.
				AddPlot(System.Windows.Media.Brushes.Transparent, "RegressionOutput");

				// Defaults synced to the user's saved Default.xml template (2026-07-17) so the
				// exported indicator ships pre-configured.
				LengthMode = LengthUnit.CalendarDays;
				Length = 180;
				IncrementValue = 1;
				ShowUiBox = true;
				StdDevBands = SdBandCount.Three;
				Visibility = BandVisibility.Both;
				VolumeWeighted = false;
				Subdivisions = SubdivisionCount.None;
				ShowFill = false;

				// Regression line defaults
				RegressionBrush = System.Windows.Media.Brushes.Cyan;
				RegressionDashStyle = DashStyleHelper.Dash;
				RegressionWidth = 3;
				RegressionOpacity = 1.0;
				RegressionVisible = true;

				// Band line defaults
				WholeBrush = System.Windows.Media.Brushes.Cyan;
				WholeDashStyle = DashStyleHelper.Solid;
				WholeWidth = 2;
				WholeOpacity = 1.0;
				WholeVisible = true;

				HalfBrush = System.Windows.Media.Brushes.Magenta;
				HalfDashStyle = DashStyleHelper.Solid;
				HalfWidth = 1;
				HalfOpacity = 1.0;
				HalfVisible = true;

				ThirdBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEA, 0xE8, 0x57));
				ThirdDashStyle = DashStyleHelper.Solid;
				ThirdWidth = 1;
				ThirdOpacity = 1.0;
				ThirdVisible = false;

				TwoThirdBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEA, 0xE8, 0x57));
				TwoThirdDashStyle = DashStyleHelper.Solid;
				TwoThirdWidth = 1;
				TwoThirdOpacity = 1.0;
				TwoThirdVisible = false;

				QuarterBrush = System.Windows.Media.Brushes.Yellow;
				QuarterDashStyle = DashStyleHelper.Solid;
				QuarterWidth = 1;
				QuarterOpacity = 1.0;
				QuarterVisible = true;

				ThreeQuarterBrush = System.Windows.Media.Brushes.Yellow;
				ThreeQuarterDashStyle = DashStyleHelper.Solid;
				ThreeQuarterWidth = 1;
				ThreeQuarterOpacity = 1.0;
				ThreeQuarterVisible = true;

				SixthBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xC6, 0xC6, 0xC6));
				SixthDashStyle = DashStyleHelper.Solid;
				SixthWidth = 1;
				SixthOpacity = 1.0;
				SixthVisible = false;

				FiveSixthBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xC6, 0xC6, 0xC6));
				FiveSixthDashStyle = DashStyleHelper.Solid;
				FiveSixthWidth = 1;
				FiveSixthOpacity = 1.0;
				FiveSixthVisible = false;

				EighthBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xC6, 0xC6, 0xC6));
				EighthDashStyle = DashStyleHelper.Dot;
				EighthWidth = 1;
				EighthOpacity = 1.0;
				EighthVisible = true;

				ThreeEighthBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xC6, 0xC6, 0xC6));
				ThreeEighthDashStyle = DashStyleHelper.Dot;
				ThreeEighthWidth = 1;
				ThreeEighthOpacity = 1.0;
				ThreeEighthVisible = true;

				FiveEighthBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xC6, 0xC6, 0xC6));
				FiveEighthDashStyle = DashStyleHelper.Dot;
				FiveEighthWidth = 1;
				FiveEighthOpacity = 1.0;
				FiveEighthVisible = true;

				SevenEighthBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xC6, 0xC6, 0xC6));
				SevenEighthDashStyle = DashStyleHelper.Dot;
				SevenEighthWidth = 1;
				SevenEighthOpacity = 1.0;
				SevenEighthVisible = true;

				// Single shared style for all six midpoint (1/12, 3/12, 5/12, 7/12, 9/12, 11/12) lines
				MiddleBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xB3, 0xFF, 0xB3));
				MiddleDashStyle = DashStyleHelper.Solid;
				MiddleWidth = 1;
				MiddleOpacity = 1.0;
				MiddleVisible = false;

				// Highlight defaults
				EnableHighlighting = true;
				HighlightBrush = System.Windows.Media.Brushes.White;
				HighlightDashStyle = DashStyleHelper.Dash;
				HighlightWidth = 6;
				HighlightOpacity = 1.0;
			}
			else if (State == State.Historical)
			{
				if (IsVisible && ChartControl != null)
					ChartControl.Dispatcher.InvokeAsync(() =>
					{
						if (State < State.Terminated)
						{
							ChartControl.PreviewMouseLeftButtonDown += OnChartMouseDown;
							if (ShowUiBox)
								AddLengthUi();
							// Chart bars sit at ZOrder 1, VolHeatmapBands explicitly sets itself to
							// -1 (behind bars). int.MaxValue keeps this in front of both regardless
							// of what other indicators are added later.
							SetZOrder(int.MaxValue);
						}
					});
			}
			else if (State == State.DataLoaded)
			{
				regArraySize = 0;
				regValues = null;
				stdValues = null;

				sessionIterator = new SessionIterator(Bars);
				sessionStartBars.Clear();
			}
			else if (State == State.Terminated)
			{
				if (ChartControl != null)
					ChartControl.Dispatcher.InvokeAsync(() =>
					{
						ChartControl.PreviewMouseLeftButtonDown -= OnChartMouseDown;
						RemoveLengthUi();
					});
				highlightedLines.Clear();
				DisposeAllDxResources();
			}
		}

		public override string DisplayName => State == State.SetDefaults ? Name : string.Empty;

		public override string ToString() => Name;

		public override void OnRenderTargetChanged()
		{
			DisposeAllDxResources();
		}

		private int diagObUpdateCallCount = 0;

		protected override void OnBarUpdate()
		{
			diagObUpdateCallCount++;
			if (diagObUpdateCallCount <= 3 || diagObUpdateCallCount % 5000 == 0)
				Print(string.Format("VolWLinRegBandsFeed.OnBarUpdate ENTERED. call#={0} CurrentBar={1} State={2} BarsInProgress={3}",
					diagObUpdateCallCount, CurrentBar, State, BarsInProgress));

			EnsureArraySize(CurrentBar + 1);

			// SessionIterator only supports sequential forward calls, so session-start bar
			// indices are recorded here as bars are actually seen, rather than computed on
			// demand — SessionsToBarsAtBar then just scans this list backward. Runs even on
			// bar 0 (ahead of the CurrentBar < 1 guard below) so the first session isn't missed.
			if (sessionIterator != null)
			{
				bool isNewSession = sessionIterator.IsNewSession(Time[0], IsFirstTickOfBar);
				if (isNewSession || sessionStartBars.Count == 0)
				{
					sessionIterator.GetNextSession(Time[0], true);
					sessionStartBars.Add(CurrentBar);
				}
			}

			if (CurrentBar < 1)
				return;

			// One stable window size for the whole series (converted at the newest bar).
			// A per-bar conversion was tried instead and produced staircase jumps at every
			// session break — the days-back cutoff leaps across a weekend gap in one bar,
			// changing the window by hundreds of bars in a single step. The stable window
			// keeps the lines smooth; the reload-shift problem it used to cause is handled
			// below by rebuilding the full trail whenever the conversion drifts materially.
			int length = LengthToBars(Length);

			// Live self-heal: as new bars accumulate, the days/sessions→bars conversion
			// slowly drifts away from the length the existing trail was computed with.
			// Once it moves by more than ~0.5% (or after a session-break jump), recompute
			// the entire visible series with the current length — the same thing a
			// NinjaScript reload would do — so a manual reload never shifts the lines
			// more than a hair.
			if (State == State.Realtime)
			{
				if (lastSeriesRebuildLen <= 0)
					lastSeriesRebuildLen = length;
				else if (Math.Abs(length - lastSeriesRebuildLen) >= Math.Max(2, lastSeriesRebuildLen / 200))
				{
					lastSeriesRebuildLen = length;
					ResetRollingState();
					RecalculateSeriesForLength(Length);
				}
			}
			if (length < 2)
			{
				regValues[CurrentBar] = double.NaN;
				stdValues[CurrentBar] = double.NaN;
				Values[0][0] = double.NaN;
				return;
			}

			if (CurrentBar < length - 1)
			{
				regValues[CurrentBar] = double.NaN;
				stdValues[CurrentBar] = double.NaN;
				Values[0][0] = double.NaN;
				return;
			}

			// Backfill any bars skipped since the last update (indicator suspended while
			// its tab was inactive, or no price change during a bar) so they don't stay
			// NaN and leave gaps in the drawn lines.
			if (lastCalcBar >= 0 && CurrentBar > lastCalcBar + 1)
			{
				for (int missed = lastCalcBar + 1; missed < CurrentBar; missed++)
				{
					if (missed >= regArraySize) continue;
					if (missed < length - 1) continue;
					ComputeRegressionAtBar(missed, length, out double mReg, out double mStd);
					regValues[missed] = mReg;
					stdValues[missed] = mStd;
				}
			}

			// Recompute every tick so the in-progress bar's value tracks its
			// current price and naturally settles on the close — matching
			// how a fully historical bar is calculated. (Previously this
			// froze on the bar's first tick, which made the live value and
			// the post-restart historical value disagree for the same bar.)
			ComputeRegression(length);
			regValues[CurrentBar] = lastRegValue;
			stdValues[CurrentBar] = lastStdDev;
			Values[0][0] = lastRegValue;
		}

		private void ComputeRegression(int length)
		{
			double lengthD = length;

			if (length != cachedLength)
			{
				cachedLength = length;
				cachedSumX = lengthD * (lengthD - 1.0) / 2.0;
				cachedSumXX = (lengthD - 1.0) * lengthD * (2.0 * lengthD - 1.0) / 6.0;
				rollingReady = false;
			}

			UpdateRollingSums(length);

			double sumW = rollingSumW;
			double sumWX = rollingSumWX;
			double sumWXX = rollingSumWXX;
			double sumWY = rollingSumWY;
			double sumWXY = rollingSumWXY;

			double slope;
			double intercept;

			double denomW = (sumW * sumWXX) - (sumWX * sumWX);
			if (sumW <= 0.0 || Math.Abs(denomW) < 1e-12)
			{
				// Fallback to unweighted
				double sumX = cachedSumX;
				double sumXX = cachedSumXX;
				double sumY = rollingSumY;
				double sumXY = rollingSumXY;
				double denom = (lengthD * sumXX) - (sumX * sumX);
				slope = Math.Abs(denom) < 1e-12 ? 0.0 : ((lengthD * sumXY) - (sumX * sumY)) / denom;
				intercept = (sumY - slope * sumX) / lengthD;
			}
			else
			{
				slope = ((sumW * sumWXY) - (sumWX * sumWY)) / denomW;
				intercept = (sumWY - slope * sumWX) / sumW;
			}

			double regValue = intercept + slope * (length - 1);

			// Standard error of estimate from residuals
			double sseY = rollingSumY;
			double sseXY = rollingSumXY;
			double sseY2 = rollingSumY2;
			double sseX = cachedSumX;
			double sseXX = cachedSumXX;

			double sse = sseY2
				- 2.0 * intercept * sseY
				- 2.0 * slope * sseXY
				+ lengthD * intercept * intercept
				+ 2.0 * intercept * slope * sseX
				+ slope * slope * sseXX;
			if (sse < 0.0) sse = 0.0;
			double stdDev = Math.Sqrt(sse / lengthD);

			lastRegValue = regValue;
			lastStdDev = stdDev;
			lastCalcBar = CurrentBar;
		}

		private void UpdateRollingSums(int length)
		{
			if (CurrentBar < length - 1)
			{
				rollingReady = false;
				return;
			}

			if (rollingLength != length)
			{
				rollingReady = false;
				rollingLength = length;
				lastRollingBar = -1;
			}

			// The slide-by-one algebra below assumes the chart advanced exactly one bar
			// since the last update. That breaks when bars are skipped — the indicator is
			// suspended while its tab is inactive (IsSuspendedWhileInactive), or a bar has
			// no price change under Calculate.OnPriceChange — and every rolling sum is then
			// silently wrong until the next full rebuild, making the lines drift over a long
			// session (and "shift" back on reload). Any non-contiguous advance, or a backward
			// jump after a data reset, forces a full rebuild instead.
			if (rollingReady && CurrentBar != lastRollingBar && CurrentBar != lastRollingBar + 1)
				rollingReady = false;

			int lastIndex = length - 1;
			double yNew = Input[0];
			double wNew = VolumeWeighted ? Volume[0] : 1.0;

			if (!rollingReady || CurrentBar == length - 1)
			{
				// Full rebuild
				rollingSumY = 0.0;
				rollingSumXY = 0.0;
				rollingSumY2 = 0.0;
				rollingSumW = 0.0;
				rollingSumWX = 0.0;
				rollingSumWXX = 0.0;
				rollingSumWY = 0.0;
				rollingSumWXY = 0.0;

				for (int i = 0; i < length; i++)
				{
					double y = Input[lastIndex - i];
					double w = VolumeWeighted ? Volume[lastIndex - i] : 1.0;
					double iD = i;

					rollingSumY += y;
					rollingSumY2 += y * y;
					rollingSumXY += iD * y;
					rollingSumW += w;
					rollingSumWX += iD * w;
					rollingSumWXX += iD * iD * w;
					rollingSumWY += w * y;
					rollingSumWXY += iD * w * y;
				}

				rollingReady = true;
				lastRollingBar = CurrentBar;
				lastCurrentValue = yNew;
				lastCurrentWeight = wNew;
				return;
			}

			if (CurrentBar > lastRollingBar)
			{
				// New bar: slide window
				double yOld = Input[length];
				double wOld = VolumeWeighted ? Volume[length] : 1.0;
				double zOld = wOld * yOld;
				double zNew = wNew * yNew;

				double prevSumY = rollingSumY;
				double prevSumW = rollingSumW;
				double prevSumWX = rollingSumWX;
				double prevSumWXX = rollingSumWXX;
				double prevSumWY = rollingSumWY;

				rollingSumY = prevSumY - yOld + yNew;
				rollingSumY2 = rollingSumY2 - yOld * yOld + yNew * yNew;
				rollingSumXY = rollingSumXY - prevSumY + yOld + (length - 1) * yNew;

				rollingSumW = prevSumW - wOld + wNew;
				rollingSumWX = prevSumWX - prevSumW + wOld + (length - 1) * wNew;
				rollingSumWXX = prevSumWXX - 2.0 * prevSumWX + (prevSumW - wOld) + (double)(length - 1) * (length - 1) * wNew;
				rollingSumWY = prevSumWY - zOld + zNew;
				rollingSumWXY = rollingSumWXY - prevSumWY + zOld + (length - 1) * zNew;

				lastRollingBar = CurrentBar;
				lastCurrentValue = yNew;
				lastCurrentWeight = wNew;
				return;
			}

			// Same bar, tick update
			double deltaY = yNew - lastCurrentValue;
			double deltaW = wNew - lastCurrentWeight;
			if (deltaY == 0.0 && deltaW == 0.0)
				return;

			double zPrev = lastCurrentWeight * lastCurrentValue;
			double zCurr = wNew * yNew;
			double deltaZ = zCurr - zPrev;

			rollingSumY += deltaY;
			rollingSumY2 += yNew * yNew - lastCurrentValue * lastCurrentValue;
			rollingSumXY += (length - 1) * deltaY;
			rollingSumW += deltaW;
			rollingSumWX += (length - 1) * deltaW;
			rollingSumWXX += (double)(length - 1) * (length - 1) * deltaW;
			rollingSumWY += deltaZ;
			rollingSumWXY += (length - 1) * deltaZ;

			lastCurrentValue = yNew;
			lastCurrentWeight = wNew;
		}

		private void EnsureArraySize(int needed)
		{
			if (regValues != null && regArraySize >= needed) return;
			int newSize = Math.Max(needed, regArraySize * 2);
			if (newSize < 4096) newSize = 4096;

			var rNew = new double[newSize];
			var sNew = new double[newSize];
			if (regValues != null)
			{
				Array.Copy(regValues, rNew, regArraySize);
				Array.Copy(stdValues, sNew, regArraySize);
			}
			for (int i = regArraySize; i < newSize; i++)
			{
				rNew[i] = double.NaN;
				sNew[i] = double.NaN;
			}
			regValues = rNew;
			stdValues = sNew;
			regArraySize = newSize;
		}

		/// <summary>
		/// Convert calendar days to one stable bar count using the most recent loaded bar.
		/// This keeps the regression window continuous across the full series instead of
		/// changing the lookback length from bar to bar.
		/// </summary>
		private int CalendarDaysToBars(int calendarDays)
		{
			if (Bars == null || Bars.Count < 2)
				return Math.Min(2, CurrentBar + 1);

			return CalendarDaysToBarsAtBar(calendarDays, Bars.Count - 1);
		}

		/// <summary>
		/// Convert calendar days to a bar count at a specific bar index.
		/// </summary>
		private int CalendarDaysToBarsAtBar(int calendarDays, int barIndex)
		{
			if (Bars == null || barIndex < 1)
				return 2;

			int maxBar = Math.Min(barIndex, Bars.Count - 1);
			DateTime barTime = Bars.GetTime(maxBar);
			DateTime cutoff = barTime.AddDays(-calendarDays);

			// Binary search for the first bar at or after the cutoff
			int lo = 0;
			int hi = maxBar;
			while (lo < hi)
			{
				int mid = lo + (hi - lo) / 2;
				if (Bars.GetTime(mid) < cutoff)
					lo = mid + 1;
				else
					hi = mid;
			}

			int barCount = maxBar - lo + 1;
			return Math.Max(2, barCount);
		}

		/// <summary>
		/// Convert a Length value to a bar count according to LengthMode — calendar days,
		/// sessions, or a direct bar count.
		/// </summary>
		private int LengthToBars(int length)
		{
			switch (LengthMode)
			{
				case LengthUnit.Bars:     return BarsLengthAtBar(length, Bars != null ? Bars.Count - 1 : 0);
				case LengthUnit.Sessions: return SessionsToBars(length);
				default:                  return CalendarDaysToBars(length);
			}
		}

		/// <summary>
		/// Convert a Length value to a bar count at a specific bar index, according to LengthMode.
		/// </summary>
		private int LengthToBarsAtBar(int length, int barIndex)
		{
			switch (LengthMode)
			{
				case LengthUnit.Bars:     return BarsLengthAtBar(length, barIndex);
				case LengthUnit.Sessions: return SessionsToBarsAtBar(length, barIndex);
				default:                  return CalendarDaysToBarsAtBar(length, barIndex);
			}
		}

		/// <summary>
		/// Bars mode: Length IS the bar count — just clamp to what's actually loaded at
		/// this bar index so early bars and short histories don't index past the data.
		/// </summary>
		private int BarsLengthAtBar(int length, int barIndex)
		{
			if (Bars == null || barIndex < 1)
				return 2;

			int maxBar = Math.Min(barIndex, Bars.Count - 1);
			return Math.Max(2, Math.Min(length, maxBar + 1));
		}

		/// <summary>
		/// Convert a session count to one stable bar count using the most recent loaded bar —
		/// the session-based counterpart to CalendarDaysToBars.
		/// </summary>
		private int SessionsToBars(int sessions)
		{
			if (Bars == null || Bars.Count < 2)
				return Math.Min(2, CurrentBar + 1);

			return SessionsToBarsAtBar(sessions, Bars.Count - 1);
		}

		/// <summary>
		/// Convert a session count to a bar count at a specific bar index. Pinning the window's
		/// start directly to a session-start bar index made the window grow all the way through
		/// each session (right edge advances bar-by-bar, left edge frozen at the last session
		/// boundary) and then snap back sharply the instant the next session began — a sawtooth
		/// in the regression line, and a window that briefly overshot 20 sessions before
		/// snapping back under it. Calendar days don't have this problem because calendar time
		/// advances continuously, so its cutoff shifts smoothly bar-by-bar. Sessions are discrete,
		/// so instead this estimates the average bars/session from recent tracked sessions and
		/// applies that as one stable bar-count length — an ordinary fixed-length sliding window,
		/// same mechanism the calendar-days path already uses.
		/// </summary>
		private int SessionsToBarsAtBar(int sessions, int barIndex)
		{
			if (Bars == null || barIndex < 1)
				return 2;

			int maxBar = Math.Min(barIndex, Bars.Count - 1);

			// Not enough session history yet to estimate an average — use everything available.
			if (sessionStartBars.Count < 2)
				return Math.Max(2, maxBar + 1);

			// Average bars/session over recent tracked sessions (capped so a long-loaded history
			// doesn't dilute the estimate with old, possibly differently-scheduled sessions).
			int sampleCount = Math.Min(sessionStartBars.Count - 1, 60);
			int sampleStartIdx = sessionStartBars.Count - 1 - sampleCount;
			double avgBarsPerSession = (double)(sessionStartBars[sessionStartBars.Count - 1] - sessionStartBars[sampleStartIdx]) / sampleCount;

			int estimatedLength = (int)Math.Round(avgBarsPerSession * Math.Max(1, sessions));
			return Math.Max(2, Math.Min(estimatedLength, maxBar + 1));
		}

		#region OnRender

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			// This copy exists purely as a headless data source for a Strategy (via AddChartIndicator,
			// which registers it for engine updates but also attempts to render it) — drawing is not
			// needed and the inherited DirectX drawing code isn't safe to run off the owning chart's
			// thread, so rendering is disabled entirely here. The original VolWLinRegBands is unaffected.
			return;
			base.OnRender(chartControl, chartScale);
			if (RenderTarget == null || ChartPanel == null || Bars == null || regValues == null)
				return;

			int firstBar = ChartBars.FromIndex;
			int lastBar = ChartBars.ToIndex;

			// Cache for hit-testing in mouse handler
			cachedChartScale = chartScale;
			cachedChartControl = chartControl;
			if (firstBar < 0 || lastBar < 0 || firstBar > lastBar)
				return;

			// Clamp to data we have
			if (lastBar >= Bars.Count) lastBar = Bars.Count - 1;
			if (lastBar >= regArraySize) lastBar = regArraySize - 1;

			// Dispose & recreate ALL DX resources every frame to guarantee correct render target
			DisposeAllDxResources();
			CreateDxBrushes();
			CreateStrokeStyles();

			try
			{
				int sdCount = (int)StdDevBands;
				bool showUpper = Visibility == BandVisibility.Both || Visibility == BandVisibility.UpperOnly;
				bool showLower = Visibility == BandVisibility.Both || Visibility == BandVisibility.LowerOnly;

				// Draw regression line
				DrawRegressionLine(chartControl, chartScale, firstBar, lastBar);

				if (sdCount > 0)
				{
					// Draw band lines
					DrawBands(chartControl, chartScale, firstBar, lastBar, sdCount, showUpper, showLower);
				}
			}
			catch (Exception)
			{
				// Silently handle DX errors during render target transitions
			}
			finally
			{
				// Always dispose frame-local resources, even if rendering throws
				DisposeAllDxResources();
			}

		}

		private void DrawRegressionLine(ChartControl chartControl, ChartScale chartScale, int firstBar, int lastBar)
		{
			if (!RegressionVisible || lastBar < firstBar || dxRegression == null) return;

			bool isHighlighted = highlightedLines.Contains("reg") && dxHighlight != null;
			var drawBrush = isHighlighted ? dxHighlight : dxRegression;
			float drawWidth = isHighlighted ? HighlightWidth : RegressionWidth;
			var drawSs = isHighlighted ? ssHighlight : ssRegression;
			double drawOpacity = isHighlighted ? HighlightOpacity : RegressionOpacity;

			drawBrush.Opacity = (float)Math.Max(0.0, Math.Min(1.0, drawOpacity));

			float prevX = float.NaN;
			float prevY = float.NaN;

			float regDrawWidth = (drawSs != null && drawWidth < 2) ? 2f : drawWidth;

			for (int barIdx = firstBar; barIdx <= lastBar; barIdx++)
			{
				if (barIdx < 0 || barIdx >= regArraySize) continue;
				double rv = regValues[barIdx];
				if (double.IsNaN(rv))
				{
					prevX = float.NaN;
					continue;
				}

				float x = chartControl.GetXByBarIndex(ChartBars, barIdx);
				float y = chartScale.GetYByValue(rv);

				if (!float.IsNaN(prevX))
					RenderTarget.DrawLine(new Vector2(prevX, prevY), new Vector2(x, y), drawBrush, regDrawWidth, drawSs);

				prevX = x;
				prevY = y;
			}
		}

		private void DrawBands(ChartControl chartControl, ChartScale chartScale, int firstBar, int lastBar, int sdCount, bool showUpper, bool showLower)
		{
			// Draw whole SD lines
			if (WholeVisible && dxWhole != null)
			{
				dxWhole.Opacity = (float)Math.Max(0.0, Math.Min(1.0, WholeOpacity));
				for (int sd = 1; sd <= sdCount; sd++)
				{
					if (showUpper) DrawBandLine(chartControl, chartScale, firstBar, lastBar, sd, dxWhole, WholeWidth, ssWhole);
					if (showLower) DrawBandLine(chartControl, chartScale, firstBar, lastBar, -sd, dxWhole, WholeWidth, ssWhole);
				}
			}

			// Subdivision lines — each type independently controlled by Visible flag
			DrawSubdivisionLines(chartControl, chartScale, firstBar, lastBar, sdCount, showUpper, showLower, QuarterVisible, dxQuarter, QuarterWidth, ssQuarter, QuarterOpacity, 0.25);
			DrawSubdivisionLines(chartControl, chartScale, firstBar, lastBar, sdCount, showUpper, showLower, ThirdVisible, dxThird, ThirdWidth, ssThird, ThirdOpacity, 1.0 / 3.0);
			DrawSubdivisionLines(chartControl, chartScale, firstBar, lastBar, sdCount, showUpper, showLower, HalfVisible, dxHalf, HalfWidth, ssHalf, HalfOpacity, 0.5);
			DrawSubdivisionLines(chartControl, chartScale, firstBar, lastBar, sdCount, showUpper, showLower, TwoThirdVisible, dxTwoThird, TwoThirdWidth, ssTwoThird, TwoThirdOpacity, 2.0 / 3.0);
			DrawSubdivisionLines(chartControl, chartScale, firstBar, lastBar, sdCount, showUpper, showLower, ThreeQuarterVisible, dxThreeQuarter, ThreeQuarterWidth, ssThreeQuarter, ThreeQuarterOpacity, 0.75);
			DrawSubdivisionLines(chartControl, chartScale, firstBar, lastBar, sdCount, showUpper, showLower, SixthVisible, dxSixth, SixthWidth, ssSixth, SixthOpacity, 1.0 / 6.0);
			DrawSubdivisionLines(chartControl, chartScale, firstBar, lastBar, sdCount, showUpper, showLower, FiveSixthVisible, dxFiveSixth, FiveSixthWidth, ssFiveSixth, FiveSixthOpacity, 5.0 / 6.0);
			DrawSubdivisionLines(chartControl, chartScale, firstBar, lastBar, sdCount, showUpper, showLower, EighthVisible, dxEighth, EighthWidth, ssEighth, EighthOpacity, 0.125);
			DrawSubdivisionLines(chartControl, chartScale, firstBar, lastBar, sdCount, showUpper, showLower, ThreeEighthVisible, dxThreeEighth, ThreeEighthWidth, ssThreeEighth, ThreeEighthOpacity, 0.375);
			DrawSubdivisionLines(chartControl, chartScale, firstBar, lastBar, sdCount, showUpper, showLower, FiveEighthVisible, dxFiveEighth, FiveEighthWidth, ssFiveEighth, FiveEighthOpacity, 0.625);
			DrawSubdivisionLines(chartControl, chartScale, firstBar, lastBar, sdCount, showUpper, showLower, SevenEighthVisible, dxSevenEighth, SevenEighthWidth, ssSevenEighth, SevenEighthOpacity, 0.875);

			DrawMiddleLines(chartControl, chartScale, firstBar, lastBar, sdCount, showUpper, showLower);
		}

		// Finds the midpoint between every pair of adjacent CURRENTLY VISIBLE lines
		// (Regression/Whole boundaries plus any enabled fraction) within each SD band.
		// Which fractions exist depends entirely on what the user has checked — e.g.
		// with only Regression + Whole on, the only gap is 0..1, giving a single 1/2
		// line; with 1/6, 1/3, 1/2, 2/3, 5/6 also on, six narrower gaps appear instead.
		private List<double> BuildMiddleMultipliers(int sdCount)
		{
			var result = new List<double>();
			if (sdCount <= 0) return result;

			double[] fractions = { 1.0 / 8.0, 1.0 / 6.0, 1.0 / 4.0, 1.0 / 3.0, 3.0 / 8.0, 0.5, 5.0 / 8.0, 2.0 / 3.0, 3.0 / 4.0, 5.0 / 6.0, 7.0 / 8.0 };
			bool[] fractionVisible =
			{
				EighthVisible, SixthVisible, QuarterVisible, ThirdVisible, ThreeEighthVisible,
				HalfVisible, FiveEighthVisible, TwoThirdVisible, ThreeQuarterVisible, FiveSixthVisible, SevenEighthVisible
			};

			for (int band = 0; band < sdCount; band++)
			{
				var anchors = new List<double>();

				// The lower edge of band 0 is the regression line itself; every other
				// integer boundary (including the top of the last band) is a Whole line.
				if (band == 0 ? RegressionVisible : WholeVisible)
					anchors.Add(0.0);

				for (int i = 0; i < fractions.Length; i++)
					if (fractionVisible[i]) anchors.Add(fractions[i]);

				if (WholeVisible)
					anchors.Add(1.0);

				if (anchors.Count < 2) continue;

				anchors.Sort();
				for (int i = 1; i < anchors.Count; i++)
					result.Add(band + (anchors[i - 1] + anchors[i]) / 2.0);
			}

			return result;
		}

		private void DrawMiddleLines(ChartControl chartControl, ChartScale chartScale, int firstBar, int lastBar, int sdCount, bool showUpper, bool showLower)
		{
			if (!MiddleVisible || dxMiddle == null) return;
			dxMiddle.Opacity = (float)Math.Max(0.0, Math.Min(1.0, MiddleOpacity));

			foreach (double mult in BuildMiddleMultipliers(sdCount))
			{
				if (showUpper) DrawBandLine(chartControl, chartScale, firstBar, lastBar, mult, dxMiddle, MiddleWidth, ssMiddle);
				if (showLower) DrawBandLine(chartControl, chartScale, firstBar, lastBar, -mult, dxMiddle, MiddleWidth, ssMiddle);
			}
		}

		private void TestMiddleHit(int sdCount, bool showUpper, bool showLower, double rv, double sd, float mouseY, ref string closestKey, ref float closestDist)
		{
			if (!MiddleVisible) return;
			foreach (double mult in BuildMiddleMultipliers(sdCount))
			{
				if (showUpper) TestLineHit(rv, sd, mult, mouseY, ref closestKey, ref closestDist);
				if (showLower) TestLineHit(rv, sd, -mult, mouseY, ref closestKey, ref closestDist);
			}
		}

		private void DrawSubdivisionLines(ChartControl chartControl, ChartScale chartScale, int firstBar, int lastBar, int sdCount, bool showUpper, bool showLower,
			bool visible, SharpDX.Direct2D1.Brush brush, float width, StrokeStyle ss, double opacity, double fraction)
		{
			if (!visible || brush == null) return;
			brush.Opacity = (float)Math.Max(0.0, Math.Min(1.0, opacity));

			for (int band = 0; band < sdCount; band++)
			{
				double mult = band + fraction;
				if (showUpper) DrawBandLine(chartControl, chartScale, firstBar, lastBar, mult, brush, width, ss);
				if (showLower) DrawBandLine(chartControl, chartScale, firstBar, lastBar, -mult, brush, width, ss);
			}
		}

		private void DrawBandLine(ChartControl chartControl, ChartScale chartScale, int firstBar, int lastBar, double multiplier, SharpDX.Direct2D1.Brush brush, float width, StrokeStyle ss)
		{
			// Check if this line is highlighted
			string lineKey = MultiplierToKey(multiplier);
			if (highlightedLines.Contains(lineKey) && dxHighlight != null)
			{
				brush = dxHighlight;
				brush.Opacity = (float)Math.Max(0.0, Math.Min(1.0, HighlightOpacity));
				width = HighlightWidth;
				ss = ssHighlight;
			}

			// Dot-based stroke styles need a minimum width of 2 to be visible
			float drawWidth = (ss != null && width < 2f) ? 2f : width;

			float prevX = float.NaN;
			float prevY = float.NaN;

			for (int barIdx = firstBar; barIdx <= lastBar; barIdx++)
			{
				if (barIdx < 0 || barIdx >= regArraySize) continue;
				double rv = regValues[barIdx];
				double sd = stdValues[barIdx];
				if (double.IsNaN(rv) || double.IsNaN(sd))
				{
					prevX = float.NaN;
					continue;
				}

				double val = rv + multiplier * sd;
				float x = chartControl.GetXByBarIndex(ChartBars, barIdx);
				float y = chartScale.GetYByValue(val);

				if (!float.IsNaN(prevX))
					RenderTarget.DrawLine(new Vector2(prevX, prevY), new Vector2(x, y), brush, drawWidth, ss);

				prevX = x;
				prevY = y;
			}
		}

		#endregion

		#region DX Resource Management

		private void CreateDxBrushes()
		{
			if (RenderTarget == null) return;

			dxRegression = RegressionBrush?.ToDxBrush(RenderTarget);
			dxWhole = WholeBrush?.ToDxBrush(RenderTarget);
			dxHalf = HalfBrush?.ToDxBrush(RenderTarget);
			dxThird = ThirdBrush?.ToDxBrush(RenderTarget);
			dxTwoThird = TwoThirdBrush?.ToDxBrush(RenderTarget);
			dxQuarter = QuarterBrush?.ToDxBrush(RenderTarget);
			dxThreeQuarter = ThreeQuarterBrush?.ToDxBrush(RenderTarget);
			dxSixth = SixthBrush?.ToDxBrush(RenderTarget);
			dxFiveSixth = FiveSixthBrush?.ToDxBrush(RenderTarget);
			dxEighth = EighthBrush?.ToDxBrush(RenderTarget);
			dxThreeEighth = ThreeEighthBrush?.ToDxBrush(RenderTarget);
			dxFiveEighth = FiveEighthBrush?.ToDxBrush(RenderTarget);
			dxSevenEighth = SevenEighthBrush?.ToDxBrush(RenderTarget);
			dxMiddle = MiddleBrush?.ToDxBrush(RenderTarget);
			dxHighlight = HighlightBrush?.ToDxBrush(RenderTarget);
		}

		private void DisposeDxBrushes()
		{
			dxRegression?.Dispose(); dxRegression = null;
			dxWhole?.Dispose(); dxWhole = null;
			dxHalf?.Dispose(); dxHalf = null;
			dxThird?.Dispose(); dxThird = null;
			dxTwoThird?.Dispose(); dxTwoThird = null;
			dxQuarter?.Dispose(); dxQuarter = null;
			dxThreeQuarter?.Dispose(); dxThreeQuarter = null;
			dxSixth?.Dispose(); dxSixth = null;
			dxFiveSixth?.Dispose(); dxFiveSixth = null;
			dxEighth?.Dispose(); dxEighth = null;
			dxThreeEighth?.Dispose(); dxThreeEighth = null;
			dxFiveEighth?.Dispose(); dxFiveEighth = null;
			dxSevenEighth?.Dispose(); dxSevenEighth = null;
			dxMiddle?.Dispose(); dxMiddle = null;
			dxHighlight?.Dispose(); dxHighlight = null;
		}

		private void EnsureStrokeStyles()
		{
			CreateStrokeStyles();
		}

		private void CreateStrokeStyles()
		{
			if (RenderTarget == null) return;
			var factory = (SharpDX.Direct2D1.Factory)RenderTarget.Factory;

			ssRegression = CreateSingleStrokeStyle(RegressionDashStyle, factory);
			ssWhole = CreateSingleStrokeStyle(WholeDashStyle, factory);
			ssHalf = CreateSingleStrokeStyle(HalfDashStyle, factory);
			ssThird = CreateSingleStrokeStyle(ThirdDashStyle, factory);
			ssTwoThird = CreateSingleStrokeStyle(TwoThirdDashStyle, factory);
			ssQuarter = CreateSingleStrokeStyle(QuarterDashStyle, factory);
			ssThreeQuarter = CreateSingleStrokeStyle(ThreeQuarterDashStyle, factory);
			ssSixth = CreateSingleStrokeStyle(SixthDashStyle, factory);
			ssFiveSixth = CreateSingleStrokeStyle(FiveSixthDashStyle, factory);
			ssEighth = CreateSingleStrokeStyle(EighthDashStyle, factory);
			ssThreeEighth = CreateSingleStrokeStyle(ThreeEighthDashStyle, factory);
			ssFiveEighth = CreateSingleStrokeStyle(FiveEighthDashStyle, factory);
			ssSevenEighth = CreateSingleStrokeStyle(SevenEighthDashStyle, factory);
			ssMiddle = CreateSingleStrokeStyle(MiddleDashStyle, factory);
			ssHighlight = CreateSingleStrokeStyle(HighlightDashStyle, factory);
		}

		private static StrokeStyle CreateSingleStrokeStyle(DashStyleHelper dashStyle, SharpDX.Direct2D1.Factory factory)
		{
			if (dashStyle == DashStyleHelper.Solid)
				return null;

			// Use round-capped custom patterns for dot-based styles so dots are visible at any width
			if (dashStyle == DashStyleHelper.Dot)
			{
				return new StrokeStyle(factory, new StrokeStyleProperties
				{
					DashStyle	= SharpDX.Direct2D1.DashStyle.Custom,
					DashCap		= CapStyle.Round,
					StartCap	= CapStyle.Round,
					EndCap		= CapStyle.Round,
				}, new float[] { 0f, 3f });
			}
			if (dashStyle == DashStyleHelper.DashDot)
			{
				return new StrokeStyle(factory, new StrokeStyleProperties
				{
					DashStyle	= SharpDX.Direct2D1.DashStyle.Custom,
					DashCap		= CapStyle.Round,
					StartCap	= CapStyle.Round,
					EndCap		= CapStyle.Round,
				}, new float[] { 4f, 3f, 0f, 3f });
			}
			if (dashStyle == DashStyleHelper.DashDotDot)
			{
				return new StrokeStyle(factory, new StrokeStyleProperties
				{
					DashStyle	= SharpDX.Direct2D1.DashStyle.Custom,
					DashCap		= CapStyle.Round,
					StartCap	= CapStyle.Round,
					EndCap		= CapStyle.Round,
				}, new float[] { 4f, 3f, 0f, 3f, 0f, 3f });
			}

			return new StrokeStyle(factory, new StrokeStyleProperties { DashStyle = ToDxDashStyle(dashStyle) });
		}

		private void UpdateStrokeStyle(ref StrokeStyle ss, ref DashStyleHelper lastDs, DashStyleHelper current, SharpDX.Direct2D1.Factory factory)
		{
			if (ss != null && lastDs == current) return;
			ss?.Dispose();
			ss = CreateSingleStrokeStyle(current, factory);
			lastDs = current;
		}

		private static SharpDX.Direct2D1.DashStyle ToDxDashStyle(DashStyleHelper h)
		{
			switch (h)
			{
				case DashStyleHelper.Dash: return SharpDX.Direct2D1.DashStyle.Dash;
				case DashStyleHelper.DashDot: return SharpDX.Direct2D1.DashStyle.DashDot;
				case DashStyleHelper.DashDotDot: return SharpDX.Direct2D1.DashStyle.DashDotDot;
				case DashStyleHelper.Dot: return SharpDX.Direct2D1.DashStyle.Dot;
				default: return SharpDX.Direct2D1.DashStyle.Solid;
			}
		}

		private void DisposeAllDxResources()
		{
			DisposeDxBrushes();

			ssRegression?.Dispose(); ssRegression = null;
			ssWhole?.Dispose(); ssWhole = null;
			ssHalf?.Dispose(); ssHalf = null;
			ssThird?.Dispose(); ssThird = null;
			ssTwoThird?.Dispose(); ssTwoThird = null;
			ssQuarter?.Dispose(); ssQuarter = null;
			ssThreeQuarter?.Dispose(); ssThreeQuarter = null;
			ssSixth?.Dispose(); ssSixth = null;
			ssFiveSixth?.Dispose(); ssFiveSixth = null;
			ssEighth?.Dispose(); ssEighth = null;
			ssThreeEighth?.Dispose(); ssThreeEighth = null;
			ssFiveEighth?.Dispose(); ssFiveEighth = null;
			ssSevenEighth?.Dispose(); ssSevenEighth = null;
			ssMiddle?.Dispose(); ssMiddle = null;
			ssHighlight?.Dispose(); ssHighlight = null;
		}

		private static int Gcd(int a, int b)
		{
			while (b != 0) { int t = b; b = a % b; a = t; }
			return a;
		}

		#endregion

		#region On-chart UI

		private void AddLengthUi()
		{
			if (lengthUiAdded || ChartControl == null)
				return;

			UserControlCollection.Add(CreateLengthUi());
			lengthUiAdded = true;
		}

		private void RemoveLengthUi()
		{
			if (!lengthUiAdded)
				return;

			if (lengthTextBox != null)
			{
				lengthTextBox.PreviewTextInput -= LengthTextBoxOnPreviewTextInput;
				lengthTextBox.PreviewKeyDown -= LengthTextBoxOnPreviewKeyDown;
				DataObject.RemovePastingHandler(lengthTextBox, LengthTextBoxOnPaste);
			}

			if (lengthMinusButton != null)
				lengthMinusButton.Click -= LengthMinusButtonOnClick;
			if (lengthPlusButton != null)
				lengthPlusButton.Click -= LengthPlusButtonOnClick;
			if (lengthApplyButton != null)
				lengthApplyButton.Click -= LengthApplyButtonOnClick;

			UserControlCollection.Remove(lengthUiRoot);
			lengthUiRoot = null;
			lengthUiBorder = null;
			lengthMinusButton = null;
			lengthPlusButton = null;
			lengthApplyButton = null;
			lengthTextBox = null;
			lengthDaysLabel = null;
			lengthUiAdded = false;
		}

		private FrameworkElement CreateLengthUi()
		{
			if (lengthUiRoot != null)
				return lengthUiRoot;

			var background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(255, 20, 20, 20));
			var borderBrush = Application.Current.TryFindResource("BorderThinBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.DimGray;

			lengthMinusButton = new Button
			{
				Content = "-",
				FontSize = 16,
				MinWidth = 24,
				MinHeight = 24,
				Padding = new Thickness(3, 0, 3, 0),
				Margin = new Thickness(0, 0, 4, 0),
				VerticalContentAlignment = VerticalAlignment.Center,
				HorizontalContentAlignment = HorizontalAlignment.Center
			};
			lengthMinusButton.Click += LengthMinusButtonOnClick;

			lengthTextBox = new TextBox
			{
				FontSize = 16,
				Text = ClampLength(Length).ToString(),
				Width = 72,
				Height = 24,
				MaxLength = 5,
				Margin = new Thickness(0, 0, 4, 0),
				VerticalContentAlignment = VerticalAlignment.Center,
				HorizontalContentAlignment = HorizontalAlignment.Center,
				TextAlignment = TextAlignment.Center
			};
			lengthTextBox.PreviewTextInput += LengthTextBoxOnPreviewTextInput;
			lengthTextBox.PreviewKeyDown += LengthTextBoxOnPreviewKeyDown;
			DataObject.AddPastingHandler(lengthTextBox, LengthTextBoxOnPaste);

			lengthPlusButton = new Button
			{
				Content = "+",
				FontSize = 16,
				MinWidth = 24,
				MinHeight = 24,
				Padding = new Thickness(3, 0, 3, 0),
				Margin = new Thickness(0, 0, 4, 0),
				VerticalContentAlignment = VerticalAlignment.Center,
				HorizontalContentAlignment = HorizontalAlignment.Center
			};
			lengthPlusButton.Click += LengthPlusButtonOnClick;

			lengthApplyButton = new Button
			{
				Content = "\u2714",
				FontSize = 16,
				MinWidth = 24,
				MinHeight = 24,
				Padding = new Thickness(3, 0, 3, 0),
				Margin = new Thickness(0, 0, 4, 0),
				VerticalContentAlignment = VerticalAlignment.Center,
				HorizontalContentAlignment = HorizontalAlignment.Center
			};
			lengthApplyButton.Click += LengthApplyButtonOnClick;

			lengthDaysLabel = new TextBlock
			{
				FontSize = 12,
				Foreground = System.Windows.Media.Brushes.DarkGray,
				VerticalAlignment = VerticalAlignment.Center,
				Text = EstimateBarsText(Length)
			};

			var content = new StackPanel
			{
				Orientation = Orientation.Horizontal,
				VerticalAlignment = VerticalAlignment.Center,
				HorizontalAlignment = HorizontalAlignment.Center
			};
			content.Children.Add(lengthMinusButton);
			content.Children.Add(lengthTextBox);
			content.Children.Add(lengthPlusButton);
			content.Children.Add(lengthApplyButton);
			content.Children.Add(lengthDaysLabel);

			lengthUiBorder = new Border
			{
				Background = background,
				BorderBrush = borderBrush,
				BorderThickness = new Thickness(1),
				Padding = new Thickness(4, 3, 4, 3),
				Child = content
			};

			lengthUiRoot = new Grid
			{
				HorizontalAlignment = HorizontalAlignment.Left,
				VerticalAlignment = VerticalAlignment.Bottom,
				Margin = new Thickness(10, 0, 0, 10)
			};
			lengthUiRoot.Children.Add(lengthUiBorder);

			return lengthUiRoot;
		}

		private void LengthMinusButtonOnClick(object sender, RoutedEventArgs e)
		{
			int current = GetTextBoxValue();
			SetLengthText(ClampLength(current - IncrementValue));
		}

		private void LengthPlusButtonOnClick(object sender, RoutedEventArgs e)
		{
			int current = GetTextBoxValue();
			SetLengthText(ClampLength(current + IncrementValue));
		}

		private void LengthApplyButtonOnClick(object sender, RoutedEventArgs e)
		{
			int value = GetTextBoxValue();
			ApplyLengthFromUi(value, updateText: true);
		}

		private int GetTextBoxValue()
		{
			if (lengthTextBox != null && int.TryParse(lengthTextBox.Text, out int v))
				return v;
			return Length;
		}

		private void LengthTextBoxOnPreviewTextInput(object sender, TextCompositionEventArgs e)
		{
			// Block ALL PreviewTextInput — we handle character insertion manually in PreviewKeyDown
			e.Handled = true;
		}

		private void LengthTextBoxOnPreviewKeyDown(object sender, KeyEventArgs e)
		{
			// Mark ALL keys as handled so the chart/NinjaTrader never sees them.
			// We manually process the keys we care about below.
			e.Handled = true;

			if (e.Key == Key.Escape)
			{
				SetLengthText(Length);
				System.Windows.Input.Keyboard.ClearFocus();
				return;
			}

			if (e.Key == Key.Enter)
			{
				int value = GetTextBoxValue();
				ApplyLengthFromUi(value, updateText: true);
				System.Windows.Input.Keyboard.ClearFocus();
				return;
			}

			// Digit keys — manually insert character
			char? digit = KeyToDigit(e.Key);
			if (digit.HasValue)
			{
				int selStart = lengthTextBox.SelectionStart;
				int selLen = lengthTextBox.SelectionLength;
				string text = lengthTextBox.Text ?? string.Empty;
				if (text.Length - selLen < 5)
				{
					string before = text.Substring(0, selStart);
					string after = text.Substring(selStart + selLen);
					suppressLengthTextChange = true;
					lengthTextBox.Text = before + digit.Value + after;
					lengthTextBox.CaretIndex = before.Length + 1;
					suppressLengthTextChange = false;
				}
				return;
			}

			// Backspace
			if (e.Key == Key.Back)
			{
				int selStart = lengthTextBox.SelectionStart;
				int selLen = lengthTextBox.SelectionLength;
				string text = lengthTextBox.Text ?? string.Empty;
				suppressLengthTextChange = true;
				if (selLen > 0)
				{
					lengthTextBox.Text = text.Remove(selStart, selLen);
					lengthTextBox.CaretIndex = selStart;
				}
				else if (selStart > 0)
				{
					lengthTextBox.Text = text.Remove(selStart - 1, 1);
					lengthTextBox.CaretIndex = selStart - 1;
				}
				suppressLengthTextChange = false;
				return;
			}

			// Delete
			if (e.Key == Key.Delete)
			{
				int selStart = lengthTextBox.SelectionStart;
				int selLen = lengthTextBox.SelectionLength;
				string text = lengthTextBox.Text ?? string.Empty;
				suppressLengthTextChange = true;
				if (selLen > 0)
				{
					lengthTextBox.Text = text.Remove(selStart, selLen);
					lengthTextBox.CaretIndex = selStart;
				}
				else if (selStart < text.Length)
				{
					lengthTextBox.Text = text.Remove(selStart, 1);
					lengthTextBox.CaretIndex = selStart;
				}
				suppressLengthTextChange = false;
				return;
			}

			// Navigation
			if (e.Key == Key.Left) { if (lengthTextBox.CaretIndex > 0) lengthTextBox.CaretIndex--; return; }
			if (e.Key == Key.Right) { if (lengthTextBox.CaretIndex < (lengthTextBox.Text?.Length ?? 0)) lengthTextBox.CaretIndex++; return; }
			if (e.Key == Key.Home) { lengthTextBox.CaretIndex = 0; return; }
			if (e.Key == Key.End) { lengthTextBox.CaretIndex = lengthTextBox.Text?.Length ?? 0; return; }

			// Ctrl+A select all
			if (e.Key == Key.A && (System.Windows.Input.Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
			{
				lengthTextBox.SelectAll();
				return;
			}
		}

		private static char? KeyToDigit(Key key)
		{
			if (key >= Key.D0 && key <= Key.D9) return (char)('0' + (key - Key.D0));
			if (key >= Key.NumPad0 && key <= Key.NumPad9) return (char)('0' + (key - Key.NumPad0));
			return null;
		}

		private void LengthTextBoxOnPaste(object sender, DataObjectPastingEventArgs e)
		{
			if (!e.SourceDataObject.GetDataPresent(DataFormats.Text, true))
			{
				e.CancelCommand();
				return;
			}

			string text = e.SourceDataObject.GetData(DataFormats.Text) as string ?? string.Empty;
			if (!IsDigitsOnly(text) || WouldExceedMaxDigits(text))
				e.CancelCommand();
		}

		private void ApplyLengthFromUi(int newValue, bool updateText)
		{
			int clamped = ClampLength(newValue);
			if (Length != clamped)
			{
				Length = clamped;
				ResetRollingState();
				RecalculateSeriesForLength(clamped);
			}

			if (updateText)
				SetLengthText(clamped);

			UpdateBarsLabel(clamped);
			ForceRefresh();
		}

		private void UpdateBarsLabel(int calendarDays)
		{
			if (lengthDaysLabel == null)
				return;
			lengthDaysLabel.Text = EstimateBarsText(calendarDays);
		}

		private string EstimateBarsText(int lengthValue)
		{
			if (Bars == null || Bars.Count < 2)
				return string.Empty;

			try
			{
				int lastBar = Bars.Count - 1;
				int barCount = LengthToBarsAtBar(lengthValue, lastBar);

				// In Bars mode the typed value IS the bar count, so repeating it is useless —
				// show what that window spans in sessions and calendar days instead.
				if (LengthMode == LengthUnit.Bars)
				{
					int startBar = Math.Max(0, lastBar - barCount + 1);

					double calDays = (Bars.GetTime(lastBar) - Bars.GetTime(startBar)).TotalDays;
					int days = Math.Max(1, (int)Math.Ceiling(calDays));

					// Session boundaries crossed inside the window, plus the session the window starts in.
					int crossed = 0;
					for (int i = sessionStartBars.Count - 1; i >= 0 && sessionStartBars[i] > startBar; i--)
						crossed++;
					int sessions = crossed + 1;

					// A continuous trading-hours template (no daily breaks) reports the whole
					// window as one session. If that happens across a multi-day window, count
					// distinct bar dates instead so the readout stays meaningful.
					if (sessions <= 1 && days > 1)
					{
						sessions = 0;
						DateTime lastDate = DateTime.MinValue;
						for (int i = startBar; i <= lastBar; i++)
						{
							DateTime dt = Bars.GetTime(i).Date;
							if (dt != lastDate) { sessions++; lastDate = dt; }
						}
						if (sessions < 1) sessions = 1;
					}

					return "≈ " + sessions + (sessions == 1 ? " session, " : " sessions, ")
						+ days + (days == 1 ? " day" : " days");
				}

				return barCount + (barCount == 1 ? " bar" : " bars");
			}
			catch
			{
				return string.Empty;
			}
		}

		private int ClampLength(int value)
		{
			if (value < 1) return 1;
			if (value > 99999) return 99999;
			return value;
		}

		private void SetLengthText(int value)
		{
			if (lengthTextBox == null)
				return;
			suppressLengthTextChange = true;
			lengthTextBox.Text = value.ToString();
			suppressLengthTextChange = false;
		}

		private bool IsDigitsOnly(string text)
		{
			if (string.IsNullOrEmpty(text))
				return false;
			for (int i = 0; i < text.Length; i++)
				if (text[i] < '0' || text[i] > '9')
					return false;
			return true;
		}

		private bool WouldExceedMaxDigits(string newText)
		{
			if (lengthTextBox == null)
				return true;
			int selectionLength = lengthTextBox.SelectionLength;
			int currentLength = lengthTextBox.Text?.Length ?? 0;
			int projected = currentLength - selectionLength + newText.Length;
			return projected > 5;
		}

		private void ResetRollingState()
		{
			cachedLength = -1;
			rollingReady = false;
			rollingLength = -1;
			lastRollingBar = -1;
			lastCalcBar = -1;
			lastRegValue = double.NaN;
			lastStdDev = double.NaN;
		}

		private void RecalculateSeriesForLength(int length)
		{
			if (Bars == null || CurrentBar < 0)
				return;

			int maxBar = Math.Min(CurrentBar, Bars.Count - 1);
			// One stable length for the whole trail — keeps the lines smooth across session
			// breaks (see OnBarUpdate). The drift-rebuild there keeps this in sync live.
			int usableLen = LengthToBars(length);
			EnsureArraySize(maxBar + 1);
			for (int barIdx = 0; barIdx <= maxBar; barIdx++)
			{
				if (usableLen < 2 || barIdx < usableLen - 1)
				{
					regValues[barIdx] = double.NaN;
					stdValues[barIdx] = double.NaN;
					continue;
				}

				ComputeRegressionAtBar(barIdx, usableLen, out double reg, out double std);
				regValues[barIdx] = reg;
				stdValues[barIdx] = std;
			}

			if (maxBar >= 0 && maxBar < regArraySize)
			{
				lastCalcBar = maxBar;
				lastRegValue = regValues[maxBar];
				lastStdDev = stdValues[maxBar];
			}
		}

		private void ComputeRegressionAtBar(int barIndex, int length, out double regValue, out double stdDev)
		{
			double sumY = 0.0;
			double sumXY = 0.0;
			double sumY2 = 0.0;
			double sumW = 0.0;
			double sumWX = 0.0;
			double sumWXX = 0.0;
			double sumWY = 0.0;
			double sumWXY = 0.0;

			int barsCount = Bars.Count;
			for (int i = 0; i < length; i++)
			{
				int absIdx = barIndex - (length - 1 - i);
				if (absIdx < 0 || absIdx >= barsCount)
					continue;
				double y = Bars.GetClose(absIdx);
				double w = VolumeWeighted ? Bars.GetVolume(absIdx) : 1.0;
				double iD = i;

				sumY += y;
				sumY2 += y * y;
				sumXY += iD * y;
				sumW += w;
				sumWX += iD * w;
				sumWXX += iD * iD * w;
				sumWY += w * y;
				sumWXY += iD * w * y;
			}

			double lengthD = length;
			double sumX = lengthD * (lengthD - 1.0) / 2.0;
			double sumXX = (lengthD - 1.0) * lengthD * (2.0 * lengthD - 1.0) / 6.0;

			double slope;
			double intercept;
			double denomW = (sumW * sumWXX) - (sumWX * sumWX);

			if (sumW <= 0.0 || Math.Abs(denomW) < 1e-12)
			{
				double denom = (lengthD * sumXX) - (sumX * sumX);
				slope = Math.Abs(denom) < 1e-12 ? 0.0 : ((lengthD * sumXY) - (sumX * sumY)) / denom;
				intercept = (sumY - slope * sumX) / lengthD;
			}
			else
			{
				slope = ((sumW * sumWXY) - (sumWX * sumWY)) / denomW;
				intercept = (sumWY - slope * sumWX) / sumW;
			}

			regValue = intercept + slope * (length - 1);

			double sse = sumY2
				- 2.0 * intercept * sumY
				- 2.0 * slope * sumXY
				+ lengthD * intercept * intercept
				+ 2.0 * intercept * slope * sumX
				+ slope * slope * sumXX;
			if (sse < 0.0) sse = 0.0;
			stdDev = Math.Sqrt(sse / lengthD);
		}

		#endregion

		#region Click-to-Highlight

		private void OnChartMouseDown(object sender, MouseButtonEventArgs e)
		{
			try
			{
				if (cachedChartScale == null || cachedChartControl == null || regValues == null || Bars == null || ChartPanel == null)
					return;

				// Require a triple-click to avoid interfering with normal chart interaction
				// (double-click is used elsewhere on the chart, e.g. to open Properties)
				if (!EnableHighlighting || e.ClickCount != 3)
					return;

				var devPt = GetDevicePointForHighlight(e);
				float mouseX = (float)devPt.X;
				float mouseY = (float)devPt.Y;

				// Find nearest bar index to click X
				int first = ChartBars.FromIndex;
				int last = ChartBars.ToIndex;
				if (first < 0 || last < 0) return;

				int barIdx = -1;
				float bestXDist = float.MaxValue;
				for (int b = first; b <= last; b++)
				{
					float bx = cachedChartControl.GetXByBarIndex(ChartBars, b);
					float dx = Math.Abs(bx - mouseX);
					if (dx < bestXDist) { bestXDist = dx; barIdx = b; }
				}

				if (barIdx < 0 || barIdx >= regArraySize)
					return;

				double rv = regValues[barIdx];
				double sd = stdValues[barIdx];
				if (double.IsNaN(rv) || double.IsNaN(sd))
					return;

				string closestKey = null;
				float closestDist = float.MaxValue;
				const float threshold = 8f;

				int sdCount = (int)StdDevBands;
				bool showUpper = Visibility == BandVisibility.Both || Visibility == BandVisibility.UpperOnly;
				bool showLower = Visibility == BandVisibility.Both || Visibility == BandVisibility.LowerOnly;

				// Test regression line
				if (RegressionVisible)
				{
					float y = cachedChartScale.GetYByValue(rv);
					float dist = Math.Abs(mouseY - y);
					if (dist < closestDist) { closestDist = dist; closestKey = "reg"; }
				}

				if (sdCount > 0)
				{
					// Whole bands
					if (WholeVisible)
					{
						for (int s = 1; s <= sdCount; s++)
						{
							if (showUpper) TestLineHit(rv, sd, s, mouseY, ref closestKey, ref closestDist);
							if (showLower) TestLineHit(rv, sd, -s, mouseY, ref closestKey, ref closestDist);
						}
					}

					// Subdivision lines
					TestSubdivisionHit(sdCount, showUpper, showLower, QuarterVisible, 0.25, rv, sd, mouseY, ref closestKey, ref closestDist);
					TestSubdivisionHit(sdCount, showUpper, showLower, ThirdVisible, 1.0 / 3.0, rv, sd, mouseY, ref closestKey, ref closestDist);
					TestSubdivisionHit(sdCount, showUpper, showLower, HalfVisible, 0.5, rv, sd, mouseY, ref closestKey, ref closestDist);
					TestSubdivisionHit(sdCount, showUpper, showLower, TwoThirdVisible, 2.0 / 3.0, rv, sd, mouseY, ref closestKey, ref closestDist);
					TestSubdivisionHit(sdCount, showUpper, showLower, ThreeQuarterVisible, 0.75, rv, sd, mouseY, ref closestKey, ref closestDist);
					TestSubdivisionHit(sdCount, showUpper, showLower, SixthVisible, 1.0 / 6.0, rv, sd, mouseY, ref closestKey, ref closestDist);
					TestSubdivisionHit(sdCount, showUpper, showLower, FiveSixthVisible, 5.0 / 6.0, rv, sd, mouseY, ref closestKey, ref closestDist);
					TestSubdivisionHit(sdCount, showUpper, showLower, EighthVisible, 0.125, rv, sd, mouseY, ref closestKey, ref closestDist);
					TestSubdivisionHit(sdCount, showUpper, showLower, ThreeEighthVisible, 0.375, rv, sd, mouseY, ref closestKey, ref closestDist);
					TestSubdivisionHit(sdCount, showUpper, showLower, FiveEighthVisible, 0.625, rv, sd, mouseY, ref closestKey, ref closestDist);
					TestSubdivisionHit(sdCount, showUpper, showLower, SevenEighthVisible, 0.875, rv, sd, mouseY, ref closestKey, ref closestDist);
					TestMiddleHit(sdCount, showUpper, showLower, rv, sd, mouseY, ref closestKey, ref closestDist);
				}

				if (closestKey != null && closestDist <= threshold)
				{
					if (!highlightedLines.Remove(closestKey))
						highlightedLines.Add(closestKey);
					ForceRefresh();
					e.Handled = true;
				}
			}
			catch { }
		}

		private System.Windows.Point GetDevicePointForHighlight(MouseEventArgs e)
		{
			System.Windows.Point pt = e.GetPosition(ChartControl);
			double dpiScaleX = 1.0, dpiScaleY = 1.0;
			var source = System.Windows.PresentationSource.FromVisual(ChartControl);
			if (source != null)
			{
				dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
				dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
			}
			return new System.Windows.Point(
				pt.X * dpiScaleX - ChartPanel.X,
				pt.Y * dpiScaleY - ChartPanel.Y);
		}

		private void TestLineHit(double rv, double sd, double multiplier, float mouseY, ref string closestKey, ref float closestDist)
		{
			float y = cachedChartScale.GetYByValue(rv + multiplier * sd);
			float dist = Math.Abs(mouseY - y);
			if (dist < closestDist)
			{
				closestDist = dist;
				closestKey = MultiplierToKey(multiplier);
			}
		}

		private void TestSubdivisionHit(int sdCount, bool showUpper, bool showLower, bool visible, double fraction,
			double rv, double sd, float mouseY, ref string closestKey, ref float closestDist)
		{
			if (!visible) return;
			for (int band = 0; band < sdCount; band++)
			{
				double mult = band + fraction;
				if (showUpper) TestLineHit(rv, sd, mult, mouseY, ref closestKey, ref closestDist);
				if (showLower) TestLineHit(rv, sd, -mult, mouseY, ref closestKey, ref closestDist);
			}
		}

		private static string MultiplierToKey(double mult)
		{
			return mult.ToString("F6");
		}

		#endregion

		#region Serialization helpers

		private string SerializeBrush(System.Windows.Media.Brush b)
		{
			return b != null ? Serialize.BrushToString(b) : string.Empty;
		}

		private System.Windows.Media.Brush DeserializeBrush(string s, System.Windows.Media.Brush fallback)
		{
			if (string.IsNullOrWhiteSpace(s)) return fallback;
			return Serialize.StringToBrush(s) ?? fallback;
		}

		private System.Windows.Media.Brush DeserializeBrushSlateGray(string s)
		{
			return DeserializeBrush(s, System.Windows.Media.Brushes.SlateGray);
		}

		#endregion

		#region Properties — Parameters

		[NinjaScriptProperty]
		[Display(Name = "Length Mode", Description = "Whether Length below is interpreted as calendar days, sessions, or a direct number of bars.", Order = 1, GroupName = "Parameters")]
		public LengthUnit LengthMode { get; set; }

		[NinjaScriptProperty]
		[Range(2, int.MaxValue)]
		[Display(Name = "Length", Description = "Lookback window size, in calendar days, sessions, or bars depending on Length Mode above.", Order = 2, GroupName = "Parameters")]
		public int Length { get; set; }

		[NinjaScriptProperty]
		[Range(1, 9999)]
		[Display(Name = "Length Increment", Order = 3, GroupName = "Parameters")]
		public int IncrementValue { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "SD Bands", Order = 4, GroupName = "Parameters")]
		public SdBandCount StdDevBands { get; set; }

		[Browsable(false)]
		public SubdivisionCount Subdivisions { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Volume Weighted", Order = 5, GroupName = "Parameters")]
		public bool VolumeWeighted { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Band Visibility", Order = 6, GroupName = "Parameters")]
		public BandVisibility Visibility { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Show UI Box", Order = 7, GroupName = "Parameters")]
		public bool ShowUiBox { get; set; }

		[Browsable(false)]
		public bool ShowFill { get; set; }

		#endregion

		#region Properties — Regression

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "Regression")]
		public System.Windows.Media.Brush RegressionBrush { get; set; }

		[Browsable(false)]
		public string RegressionBrushSerialize
		{
			get { return SerializeBrush(RegressionBrush); }
			set { RegressionBrush = DeserializeBrush(value, System.Windows.Media.Brushes.DodgerBlue); }
		}

		[NinjaScriptProperty]
		[Display(Name = "Dash Style", Order = 2, GroupName = "Regression")]
		public DashStyleHelper RegressionDashStyle { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "Regression")]
		public int RegressionWidth { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "Regression")]
		public double RegressionOpacity { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Visible", Order = 5, GroupName = "Regression")]
		public bool RegressionVisible { get; set; }

		#endregion

		#region Properties — Whole

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "Whole (1, 2, 3...)")]
		public System.Windows.Media.Brush WholeBrush { get; set; }

		[Browsable(false)]
		public string WholeBrushSerialize
		{
			get { return SerializeBrush(WholeBrush); }
			set { WholeBrush = DeserializeBrush(value, System.Windows.Media.Brushes.DodgerBlue); }
		}

		[NinjaScriptProperty]
		[Display(Name = "Dash Style", Order = 2, GroupName = "Whole (1, 2, 3...)")]
		public DashStyleHelper WholeDashStyle { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "Whole (1, 2, 3...)")]
		public int WholeWidth { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "Whole (1, 2, 3...)")]
		public double WholeOpacity { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Visible", Order = 5, GroupName = "Whole (1, 2, 3...)")]
		public bool WholeVisible { get; set; }

		#endregion

		#region Properties — 1/2

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "1/2")]
		public System.Windows.Media.Brush HalfBrush { get; set; }

		[Browsable(false)]
		public string HalfBrushSerialize
		{
			get { return SerializeBrush(HalfBrush); }
			set { HalfBrush = DeserializeBrush(value, System.Windows.Media.Brushes.DarkOrange); }
		}

		[NinjaScriptProperty]
		[Display(Name = "Dash Style", Order = 2, GroupName = "1/2")]
		public DashStyleHelper HalfDashStyle { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "1/2")]
		public int HalfWidth { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "1/2")]
		public double HalfOpacity { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Visible", Order = 5, GroupName = "1/2")]
		public bool HalfVisible { get; set; }

		#endregion

		#region Properties — 1/3

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "1/3")]
		public System.Windows.Media.Brush ThirdBrush { get; set; }

		[Browsable(false)]
		public string ThirdBrushSerialize
		{
			get { return SerializeBrush(ThirdBrush); }
			set { ThirdBrush = DeserializeBrush(value, System.Windows.Media.Brushes.MediumPurple); }
		}

		[NinjaScriptProperty]
		[Display(Name = "Dash Style", Order = 2, GroupName = "1/3")]
		public DashStyleHelper ThirdDashStyle { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "1/3")]
		public int ThirdWidth { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "1/3")]
		public double ThirdOpacity { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Visible", Order = 5, GroupName = "1/3")]
		public bool ThirdVisible { get; set; }

		#endregion

		#region Properties — 2/3

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "2/3")]
		public System.Windows.Media.Brush TwoThirdBrush { get; set; }

		[Browsable(false)]
		public string TwoThirdBrushSerialize
		{
			get { return SerializeBrush(TwoThirdBrush); }
			set { TwoThirdBrush = DeserializeBrush(value, System.Windows.Media.Brushes.MediumPurple); }
		}

		[NinjaScriptProperty]
		[Display(Name = "Dash Style", Order = 2, GroupName = "2/3")]
		public DashStyleHelper TwoThirdDashStyle { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "2/3")]
		public int TwoThirdWidth { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "2/3")]
		public double TwoThirdOpacity { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Visible", Order = 5, GroupName = "2/3")]
		public bool TwoThirdVisible { get; set; }

		#endregion

		#region Properties — 1/4

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "1/4")]
		public System.Windows.Media.Brush QuarterBrush { get; set; }

		[Browsable(false)]
		public string QuarterBrushSerialize
		{
			get { return SerializeBrush(QuarterBrush); }
			set { QuarterBrush = DeserializeBrush(value, System.Windows.Media.Brushes.CornflowerBlue); }
		}

		[NinjaScriptProperty]
		[Display(Name = "Dash Style", Order = 2, GroupName = "1/4")]
		public DashStyleHelper QuarterDashStyle { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "1/4")]
		public int QuarterWidth { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "1/4")]
		public double QuarterOpacity { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Visible", Order = 5, GroupName = "1/4")]
		public bool QuarterVisible { get; set; }

		#endregion

		#region Properties — 3/4

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "3/4")]
		public System.Windows.Media.Brush ThreeQuarterBrush { get; set; }

		[Browsable(false)]
		public string ThreeQuarterBrushSerialize
		{
			get { return SerializeBrush(ThreeQuarterBrush); }
			set { ThreeQuarterBrush = DeserializeBrush(value, System.Windows.Media.Brushes.CornflowerBlue); }
		}

		[NinjaScriptProperty]
		[Display(Name = "Dash Style", Order = 2, GroupName = "3/4")]
		public DashStyleHelper ThreeQuarterDashStyle { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "3/4")]
		public int ThreeQuarterWidth { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "3/4")]
		public double ThreeQuarterOpacity { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Visible", Order = 5, GroupName = "3/4")]
		public bool ThreeQuarterVisible { get; set; }

		#endregion

		#region Properties — 1/6

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "1/6")]
		public System.Windows.Media.Brush SixthBrush { get; set; }

		[Browsable(false)]
		public string SixthBrushSerialize
		{
			get { return SerializeBrush(SixthBrush); }
			set { SixthBrush = DeserializeBrush(value, System.Windows.Media.Brushes.LightGray); }
		}

		[NinjaScriptProperty]
		[Display(Name = "Dash Style", Order = 2, GroupName = "1/6")]
		public DashStyleHelper SixthDashStyle { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "1/6")]
		public int SixthWidth { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "1/6")]
		public double SixthOpacity { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Visible", Order = 5, GroupName = "1/6")]
		public bool SixthVisible { get; set; }

		#endregion

		#region Properties — 5/6

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "5/6")]
		public System.Windows.Media.Brush FiveSixthBrush { get; set; }

		[Browsable(false)]
		public string FiveSixthBrushSerialize
		{
			get { return SerializeBrush(FiveSixthBrush); }
			set { FiveSixthBrush = DeserializeBrush(value, System.Windows.Media.Brushes.LightGray); }
		}

		[NinjaScriptProperty]
		[Display(Name = "Dash Style", Order = 2, GroupName = "5/6")]
		public DashStyleHelper FiveSixthDashStyle { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "5/6")]
		public int FiveSixthWidth { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "5/6")]
		public double FiveSixthOpacity { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Visible", Order = 5, GroupName = "5/6")]
		public bool FiveSixthVisible { get; set; }

		#endregion

		#region Properties — 1/8

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "1/8")]
		public System.Windows.Media.Brush EighthBrush { get; set; }

		[Browsable(false)]
		public string EighthBrushSerialize
		{
			get { return SerializeBrush(EighthBrush); }
			set { EighthBrush = DeserializeBrush(value, System.Windows.Media.Brushes.LightGray); }
		}

		[Display(Name = "Dash Style", Order = 2, GroupName = "1/8")]
		public DashStyleHelper EighthDashStyle { get; set; }

		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "1/8")]
		public int EighthWidth { get; set; }

		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "1/8")]
		public double EighthOpacity { get; set; }

		[Display(Name = "Visible", Order = 5, GroupName = "1/8")]
		public bool EighthVisible { get; set; }

		#endregion

		#region Properties — 3/8

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "3/8")]
		public System.Windows.Media.Brush ThreeEighthBrush { get; set; }

		[Browsable(false)]
		public string ThreeEighthBrushSerialize
		{
			get { return SerializeBrush(ThreeEighthBrush); }
			set { ThreeEighthBrush = DeserializeBrush(value, System.Windows.Media.Brushes.LightGray); }
		}

		[Display(Name = "Dash Style", Order = 2, GroupName = "3/8")]
		public DashStyleHelper ThreeEighthDashStyle { get; set; }

		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "3/8")]
		public int ThreeEighthWidth { get; set; }

		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "3/8")]
		public double ThreeEighthOpacity { get; set; }

		[Display(Name = "Visible", Order = 5, GroupName = "3/8")]
		public bool ThreeEighthVisible { get; set; }

		#endregion

		#region Properties — 5/8

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "5/8")]
		public System.Windows.Media.Brush FiveEighthBrush { get; set; }

		[Browsable(false)]
		public string FiveEighthBrushSerialize
		{
			get { return SerializeBrush(FiveEighthBrush); }
			set { FiveEighthBrush = DeserializeBrush(value, System.Windows.Media.Brushes.LightGray); }
		}

		[Display(Name = "Dash Style", Order = 2, GroupName = "5/8")]
		public DashStyleHelper FiveEighthDashStyle { get; set; }

		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "5/8")]
		public int FiveEighthWidth { get; set; }

		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "5/8")]
		public double FiveEighthOpacity { get; set; }

		[Display(Name = "Visible", Order = 5, GroupName = "5/8")]
		public bool FiveEighthVisible { get; set; }

		#endregion

		#region Properties — 7/8

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "7/8")]
		public System.Windows.Media.Brush SevenEighthBrush { get; set; }

		[Browsable(false)]
		public string SevenEighthBrushSerialize
		{
			get { return SerializeBrush(SevenEighthBrush); }
			set { SevenEighthBrush = DeserializeBrush(value, System.Windows.Media.Brushes.LightGray); }
		}

		[Display(Name = "Dash Style", Order = 2, GroupName = "7/8")]
		public DashStyleHelper SevenEighthDashStyle { get; set; }

		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "7/8")]
		public int SevenEighthWidth { get; set; }

		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "7/8")]
		public double SevenEighthOpacity { get; set; }

		[Display(Name = "Visible", Order = 5, GroupName = "7/8")]
		public bool SevenEighthVisible { get; set; }

		#endregion

		#region Properties — Middle Lines

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "Middle Lines", Description = "Single shared color for every midpoint line. Which positions get drawn depends on which other lines (Regression, Whole, and any fraction) are currently visible.")]
		public System.Windows.Media.Brush MiddleBrush { get; set; }

		[Browsable(false)]
		public string MiddleBrushSerialize
		{
			get { return SerializeBrush(MiddleBrush); }
			set { MiddleBrush = DeserializeBrush(value, System.Windows.Media.Brushes.LightGray); }
		}

		[NinjaScriptProperty]
		[Display(Name = "Dash Style", Order = 2, GroupName = "Middle Lines")]
		public DashStyleHelper MiddleDashStyle { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "Middle Lines")]
		public int MiddleWidth { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "Middle Lines")]
		public double MiddleOpacity { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Visible", Order = 5, GroupName = "Middle Lines", Description = "Draws a line halfway between every pair of currently-visible adjacent lines (Regression/Whole boundaries and any checked fraction). Adjusts automatically as you toggle other lines on/off — e.g. with only Regression + Whole on you get one 1/2 line per band; checking 1/6, 1/3, 2/3, 5/6 too splits each band into six gaps instead.")]
		public bool MiddleVisible { get; set; }

		#endregion


		#region Properties — Highlight

		[Display(Name = "Enable Highlighting", Description = "Allow triple-click on a line to toggle its highlight on/off", Order = 0, GroupName = "Highlight")]
		public bool EnableHighlighting { get; set; }

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "Highlight")]
		public System.Windows.Media.Brush HighlightBrush { get; set; }

		[Browsable(false)]
		public string HighlightBrushSerialize
		{
			get { return SerializeBrush(HighlightBrush); }
			set { HighlightBrush = DeserializeBrush(value, System.Windows.Media.Brushes.Magenta); }
		}

		[Display(Name = "Dash Style", Order = 2, GroupName = "Highlight")]
		public DashStyleHelper HighlightDashStyle { get; set; }

		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "Highlight")]
		public int HighlightWidth { get; set; }

		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "Highlight")]
		public double HighlightOpacity { get; set; }

		#endregion


		#region Public Data Access (for Strategy consumption)

		// barIdx is the absolute bar index used internally by regValues/stdValues (0-based from
		// the first bar), so barsAgo must be converted via CurrentBar - barsAgo before indexing.

		public bool IsRegressionValueReady(int barsAgo)
		{
			int barIdx = CurrentBar - barsAgo;
			return barIdx >= 0 && barIdx < regArraySize && !double.IsNaN(regValues[barIdx]) && !double.IsNaN(stdValues[barIdx]);
		}

		// Temporary Stage-2 diagnostic — reports the internal state driving the NaN/ready decision.
		public string GetDiagnosticInfo()
		{
			int barIdx = CurrentBar;
			int len = LengthToBars(Length);
			double rvRaw = (barIdx >= 0 && barIdx < regArraySize) ? regValues[barIdx] : double.NaN;
			return string.Format("LengthMode={0} Length={1} EffectiveLength={2} CurrentBar={3} BarsCount={4} regArraySize={5} regValues[CurrentBar]={6}",
				LengthMode, Length, len, CurrentBar, Bars != null ? Bars.Count : -1, regArraySize, rvRaw);
		}

		public double GetRegressionValue(int barsAgo)
		{
			int barIdx = CurrentBar - barsAgo;
			if (barIdx < 0 || barIdx >= regArraySize) return double.NaN;
			return regValues[barIdx];
		}

		public double GetStdDevValue(int barsAgo)
		{
			int barIdx = CurrentBar - barsAgo;
			if (barIdx < 0 || barIdx >= regArraySize) return double.NaN;
			return stdValues[barIdx];
		}

		// sdMultiple matches the multiplier used when drawing lines in DrawBandLine: price = regression + sdMultiple * stdDev.
		// Pass whole numbers for the "Whole" lines (1, 2, 3...) or fractions for subdivisions (0.125, 1/6, 0.25, 1/3, 0.375, 0.5, 5/8, 2/3, 0.75, 5/6, 0.875).
		// Negative values give the lower band; 0 returns the regression value itself.
		public double GetBandValue(int barsAgo, double sdMultiple)
		{
			int barIdx = CurrentBar - barsAgo;
			if (barIdx < 0 || barIdx >= regArraySize) return double.NaN;
			double rv = regValues[barIdx];
			double sd = stdValues[barIdx];
			if (double.IsNaN(rv) || double.IsNaN(sd)) return double.NaN;
			return rv + sdMultiple * sd;
		}

		#endregion

	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.VolWLinRegBandsFeed[] cacheVolWLinRegBandsFeed;
		public Evan.VolWLinRegBandsFeed VolWLinRegBandsFeed(LengthUnit lengthMode, int length, int incrementValue, SdBandCount stdDevBands, bool volumeWeighted, BandVisibility visibility, bool showUiBox, DashStyleHelper regressionDashStyle, int regressionWidth, double regressionOpacity, bool regressionVisible, DashStyleHelper wholeDashStyle, int wholeWidth, double wholeOpacity, bool wholeVisible, DashStyleHelper halfDashStyle, int halfWidth, double halfOpacity, bool halfVisible, DashStyleHelper thirdDashStyle, int thirdWidth, double thirdOpacity, bool thirdVisible, DashStyleHelper twoThirdDashStyle, int twoThirdWidth, double twoThirdOpacity, bool twoThirdVisible, DashStyleHelper quarterDashStyle, int quarterWidth, double quarterOpacity, bool quarterVisible, DashStyleHelper threeQuarterDashStyle, int threeQuarterWidth, double threeQuarterOpacity, bool threeQuarterVisible, DashStyleHelper sixthDashStyle, int sixthWidth, double sixthOpacity, bool sixthVisible, DashStyleHelper fiveSixthDashStyle, int fiveSixthWidth, double fiveSixthOpacity, bool fiveSixthVisible, DashStyleHelper middleDashStyle, int middleWidth, double middleOpacity, bool middleVisible)
		{
			return VolWLinRegBandsFeed(Input, lengthMode, length, incrementValue, stdDevBands, volumeWeighted, visibility, showUiBox, regressionDashStyle, regressionWidth, regressionOpacity, regressionVisible, wholeDashStyle, wholeWidth, wholeOpacity, wholeVisible, halfDashStyle, halfWidth, halfOpacity, halfVisible, thirdDashStyle, thirdWidth, thirdOpacity, thirdVisible, twoThirdDashStyle, twoThirdWidth, twoThirdOpacity, twoThirdVisible, quarterDashStyle, quarterWidth, quarterOpacity, quarterVisible, threeQuarterDashStyle, threeQuarterWidth, threeQuarterOpacity, threeQuarterVisible, sixthDashStyle, sixthWidth, sixthOpacity, sixthVisible, fiveSixthDashStyle, fiveSixthWidth, fiveSixthOpacity, fiveSixthVisible, middleDashStyle, middleWidth, middleOpacity, middleVisible);
		}

		public Evan.VolWLinRegBandsFeed VolWLinRegBandsFeed(ISeries<double> input, LengthUnit lengthMode, int length, int incrementValue, SdBandCount stdDevBands, bool volumeWeighted, BandVisibility visibility, bool showUiBox, DashStyleHelper regressionDashStyle, int regressionWidth, double regressionOpacity, bool regressionVisible, DashStyleHelper wholeDashStyle, int wholeWidth, double wholeOpacity, bool wholeVisible, DashStyleHelper halfDashStyle, int halfWidth, double halfOpacity, bool halfVisible, DashStyleHelper thirdDashStyle, int thirdWidth, double thirdOpacity, bool thirdVisible, DashStyleHelper twoThirdDashStyle, int twoThirdWidth, double twoThirdOpacity, bool twoThirdVisible, DashStyleHelper quarterDashStyle, int quarterWidth, double quarterOpacity, bool quarterVisible, DashStyleHelper threeQuarterDashStyle, int threeQuarterWidth, double threeQuarterOpacity, bool threeQuarterVisible, DashStyleHelper sixthDashStyle, int sixthWidth, double sixthOpacity, bool sixthVisible, DashStyleHelper fiveSixthDashStyle, int fiveSixthWidth, double fiveSixthOpacity, bool fiveSixthVisible, DashStyleHelper middleDashStyle, int middleWidth, double middleOpacity, bool middleVisible)
		{
			if (cacheVolWLinRegBandsFeed != null)
				for (int idx = 0; idx < cacheVolWLinRegBandsFeed.Length; idx++)
					if (cacheVolWLinRegBandsFeed[idx] != null && cacheVolWLinRegBandsFeed[idx].LengthMode == lengthMode && cacheVolWLinRegBandsFeed[idx].Length == length && cacheVolWLinRegBandsFeed[idx].IncrementValue == incrementValue && cacheVolWLinRegBandsFeed[idx].StdDevBands == stdDevBands && cacheVolWLinRegBandsFeed[idx].VolumeWeighted == volumeWeighted && cacheVolWLinRegBandsFeed[idx].Visibility == visibility && cacheVolWLinRegBandsFeed[idx].ShowUiBox == showUiBox && cacheVolWLinRegBandsFeed[idx].RegressionDashStyle == regressionDashStyle && cacheVolWLinRegBandsFeed[idx].RegressionWidth == regressionWidth && cacheVolWLinRegBandsFeed[idx].RegressionOpacity == regressionOpacity && cacheVolWLinRegBandsFeed[idx].RegressionVisible == regressionVisible && cacheVolWLinRegBandsFeed[idx].WholeDashStyle == wholeDashStyle && cacheVolWLinRegBandsFeed[idx].WholeWidth == wholeWidth && cacheVolWLinRegBandsFeed[idx].WholeOpacity == wholeOpacity && cacheVolWLinRegBandsFeed[idx].WholeVisible == wholeVisible && cacheVolWLinRegBandsFeed[idx].HalfDashStyle == halfDashStyle && cacheVolWLinRegBandsFeed[idx].HalfWidth == halfWidth && cacheVolWLinRegBandsFeed[idx].HalfOpacity == halfOpacity && cacheVolWLinRegBandsFeed[idx].HalfVisible == halfVisible && cacheVolWLinRegBandsFeed[idx].ThirdDashStyle == thirdDashStyle && cacheVolWLinRegBandsFeed[idx].ThirdWidth == thirdWidth && cacheVolWLinRegBandsFeed[idx].ThirdOpacity == thirdOpacity && cacheVolWLinRegBandsFeed[idx].ThirdVisible == thirdVisible && cacheVolWLinRegBandsFeed[idx].TwoThirdDashStyle == twoThirdDashStyle && cacheVolWLinRegBandsFeed[idx].TwoThirdWidth == twoThirdWidth && cacheVolWLinRegBandsFeed[idx].TwoThirdOpacity == twoThirdOpacity && cacheVolWLinRegBandsFeed[idx].TwoThirdVisible == twoThirdVisible && cacheVolWLinRegBandsFeed[idx].QuarterDashStyle == quarterDashStyle && cacheVolWLinRegBandsFeed[idx].QuarterWidth == quarterWidth && cacheVolWLinRegBandsFeed[idx].QuarterOpacity == quarterOpacity && cacheVolWLinRegBandsFeed[idx].QuarterVisible == quarterVisible && cacheVolWLinRegBandsFeed[idx].ThreeQuarterDashStyle == threeQuarterDashStyle && cacheVolWLinRegBandsFeed[idx].ThreeQuarterWidth == threeQuarterWidth && cacheVolWLinRegBandsFeed[idx].ThreeQuarterOpacity == threeQuarterOpacity && cacheVolWLinRegBandsFeed[idx].ThreeQuarterVisible == threeQuarterVisible && cacheVolWLinRegBandsFeed[idx].SixthDashStyle == sixthDashStyle && cacheVolWLinRegBandsFeed[idx].SixthWidth == sixthWidth && cacheVolWLinRegBandsFeed[idx].SixthOpacity == sixthOpacity && cacheVolWLinRegBandsFeed[idx].SixthVisible == sixthVisible && cacheVolWLinRegBandsFeed[idx].FiveSixthDashStyle == fiveSixthDashStyle && cacheVolWLinRegBandsFeed[idx].FiveSixthWidth == fiveSixthWidth && cacheVolWLinRegBandsFeed[idx].FiveSixthOpacity == fiveSixthOpacity && cacheVolWLinRegBandsFeed[idx].FiveSixthVisible == fiveSixthVisible && cacheVolWLinRegBandsFeed[idx].MiddleDashStyle == middleDashStyle && cacheVolWLinRegBandsFeed[idx].MiddleWidth == middleWidth && cacheVolWLinRegBandsFeed[idx].MiddleOpacity == middleOpacity && cacheVolWLinRegBandsFeed[idx].MiddleVisible == middleVisible && cacheVolWLinRegBandsFeed[idx].EqualsInput(input))
						return cacheVolWLinRegBandsFeed[idx];
			return CacheIndicator<Evan.VolWLinRegBandsFeed>(new Evan.VolWLinRegBandsFeed(){ LengthMode = lengthMode, Length = length, IncrementValue = incrementValue, StdDevBands = stdDevBands, VolumeWeighted = volumeWeighted, Visibility = visibility, ShowUiBox = showUiBox, RegressionDashStyle = regressionDashStyle, RegressionWidth = regressionWidth, RegressionOpacity = regressionOpacity, RegressionVisible = regressionVisible, WholeDashStyle = wholeDashStyle, WholeWidth = wholeWidth, WholeOpacity = wholeOpacity, WholeVisible = wholeVisible, HalfDashStyle = halfDashStyle, HalfWidth = halfWidth, HalfOpacity = halfOpacity, HalfVisible = halfVisible, ThirdDashStyle = thirdDashStyle, ThirdWidth = thirdWidth, ThirdOpacity = thirdOpacity, ThirdVisible = thirdVisible, TwoThirdDashStyle = twoThirdDashStyle, TwoThirdWidth = twoThirdWidth, TwoThirdOpacity = twoThirdOpacity, TwoThirdVisible = twoThirdVisible, QuarterDashStyle = quarterDashStyle, QuarterWidth = quarterWidth, QuarterOpacity = quarterOpacity, QuarterVisible = quarterVisible, ThreeQuarterDashStyle = threeQuarterDashStyle, ThreeQuarterWidth = threeQuarterWidth, ThreeQuarterOpacity = threeQuarterOpacity, ThreeQuarterVisible = threeQuarterVisible, SixthDashStyle = sixthDashStyle, SixthWidth = sixthWidth, SixthOpacity = sixthOpacity, SixthVisible = sixthVisible, FiveSixthDashStyle = fiveSixthDashStyle, FiveSixthWidth = fiveSixthWidth, FiveSixthOpacity = fiveSixthOpacity, FiveSixthVisible = fiveSixthVisible, MiddleDashStyle = middleDashStyle, MiddleWidth = middleWidth, MiddleOpacity = middleOpacity, MiddleVisible = middleVisible }, input, ref cacheVolWLinRegBandsFeed);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.VolWLinRegBandsFeed VolWLinRegBandsFeed(LengthUnit lengthMode, int length, int incrementValue, SdBandCount stdDevBands, bool volumeWeighted, BandVisibility visibility, bool showUiBox, DashStyleHelper regressionDashStyle, int regressionWidth, double regressionOpacity, bool regressionVisible, DashStyleHelper wholeDashStyle, int wholeWidth, double wholeOpacity, bool wholeVisible, DashStyleHelper halfDashStyle, int halfWidth, double halfOpacity, bool halfVisible, DashStyleHelper thirdDashStyle, int thirdWidth, double thirdOpacity, bool thirdVisible, DashStyleHelper twoThirdDashStyle, int twoThirdWidth, double twoThirdOpacity, bool twoThirdVisible, DashStyleHelper quarterDashStyle, int quarterWidth, double quarterOpacity, bool quarterVisible, DashStyleHelper threeQuarterDashStyle, int threeQuarterWidth, double threeQuarterOpacity, bool threeQuarterVisible, DashStyleHelper sixthDashStyle, int sixthWidth, double sixthOpacity, bool sixthVisible, DashStyleHelper fiveSixthDashStyle, int fiveSixthWidth, double fiveSixthOpacity, bool fiveSixthVisible, DashStyleHelper middleDashStyle, int middleWidth, double middleOpacity, bool middleVisible)
		{
			return indicator.VolWLinRegBandsFeed(Input, lengthMode, length, incrementValue, stdDevBands, volumeWeighted, visibility, showUiBox, regressionDashStyle, regressionWidth, regressionOpacity, regressionVisible, wholeDashStyle, wholeWidth, wholeOpacity, wholeVisible, halfDashStyle, halfWidth, halfOpacity, halfVisible, thirdDashStyle, thirdWidth, thirdOpacity, thirdVisible, twoThirdDashStyle, twoThirdWidth, twoThirdOpacity, twoThirdVisible, quarterDashStyle, quarterWidth, quarterOpacity, quarterVisible, threeQuarterDashStyle, threeQuarterWidth, threeQuarterOpacity, threeQuarterVisible, sixthDashStyle, sixthWidth, sixthOpacity, sixthVisible, fiveSixthDashStyle, fiveSixthWidth, fiveSixthOpacity, fiveSixthVisible, middleDashStyle, middleWidth, middleOpacity, middleVisible);
		}

		public Indicators.Evan.VolWLinRegBandsFeed VolWLinRegBandsFeed(ISeries<double> input , LengthUnit lengthMode, int length, int incrementValue, SdBandCount stdDevBands, bool volumeWeighted, BandVisibility visibility, bool showUiBox, DashStyleHelper regressionDashStyle, int regressionWidth, double regressionOpacity, bool regressionVisible, DashStyleHelper wholeDashStyle, int wholeWidth, double wholeOpacity, bool wholeVisible, DashStyleHelper halfDashStyle, int halfWidth, double halfOpacity, bool halfVisible, DashStyleHelper thirdDashStyle, int thirdWidth, double thirdOpacity, bool thirdVisible, DashStyleHelper twoThirdDashStyle, int twoThirdWidth, double twoThirdOpacity, bool twoThirdVisible, DashStyleHelper quarterDashStyle, int quarterWidth, double quarterOpacity, bool quarterVisible, DashStyleHelper threeQuarterDashStyle, int threeQuarterWidth, double threeQuarterOpacity, bool threeQuarterVisible, DashStyleHelper sixthDashStyle, int sixthWidth, double sixthOpacity, bool sixthVisible, DashStyleHelper fiveSixthDashStyle, int fiveSixthWidth, double fiveSixthOpacity, bool fiveSixthVisible, DashStyleHelper middleDashStyle, int middleWidth, double middleOpacity, bool middleVisible)
		{
			return indicator.VolWLinRegBandsFeed(input, lengthMode, length, incrementValue, stdDevBands, volumeWeighted, visibility, showUiBox, regressionDashStyle, regressionWidth, regressionOpacity, regressionVisible, wholeDashStyle, wholeWidth, wholeOpacity, wholeVisible, halfDashStyle, halfWidth, halfOpacity, halfVisible, thirdDashStyle, thirdWidth, thirdOpacity, thirdVisible, twoThirdDashStyle, twoThirdWidth, twoThirdOpacity, twoThirdVisible, quarterDashStyle, quarterWidth, quarterOpacity, quarterVisible, threeQuarterDashStyle, threeQuarterWidth, threeQuarterOpacity, threeQuarterVisible, sixthDashStyle, sixthWidth, sixthOpacity, sixthVisible, fiveSixthDashStyle, fiveSixthWidth, fiveSixthOpacity, fiveSixthVisible, middleDashStyle, middleWidth, middleOpacity, middleVisible);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.VolWLinRegBandsFeed VolWLinRegBandsFeed(LengthUnit lengthMode, int length, int incrementValue, SdBandCount stdDevBands, bool volumeWeighted, BandVisibility visibility, bool showUiBox, DashStyleHelper regressionDashStyle, int regressionWidth, double regressionOpacity, bool regressionVisible, DashStyleHelper wholeDashStyle, int wholeWidth, double wholeOpacity, bool wholeVisible, DashStyleHelper halfDashStyle, int halfWidth, double halfOpacity, bool halfVisible, DashStyleHelper thirdDashStyle, int thirdWidth, double thirdOpacity, bool thirdVisible, DashStyleHelper twoThirdDashStyle, int twoThirdWidth, double twoThirdOpacity, bool twoThirdVisible, DashStyleHelper quarterDashStyle, int quarterWidth, double quarterOpacity, bool quarterVisible, DashStyleHelper threeQuarterDashStyle, int threeQuarterWidth, double threeQuarterOpacity, bool threeQuarterVisible, DashStyleHelper sixthDashStyle, int sixthWidth, double sixthOpacity, bool sixthVisible, DashStyleHelper fiveSixthDashStyle, int fiveSixthWidth, double fiveSixthOpacity, bool fiveSixthVisible, DashStyleHelper middleDashStyle, int middleWidth, double middleOpacity, bool middleVisible)
		{
			return indicator.VolWLinRegBandsFeed(Input, lengthMode, length, incrementValue, stdDevBands, volumeWeighted, visibility, showUiBox, regressionDashStyle, regressionWidth, regressionOpacity, regressionVisible, wholeDashStyle, wholeWidth, wholeOpacity, wholeVisible, halfDashStyle, halfWidth, halfOpacity, halfVisible, thirdDashStyle, thirdWidth, thirdOpacity, thirdVisible, twoThirdDashStyle, twoThirdWidth, twoThirdOpacity, twoThirdVisible, quarterDashStyle, quarterWidth, quarterOpacity, quarterVisible, threeQuarterDashStyle, threeQuarterWidth, threeQuarterOpacity, threeQuarterVisible, sixthDashStyle, sixthWidth, sixthOpacity, sixthVisible, fiveSixthDashStyle, fiveSixthWidth, fiveSixthOpacity, fiveSixthVisible, middleDashStyle, middleWidth, middleOpacity, middleVisible);
		}

		public Indicators.Evan.VolWLinRegBandsFeed VolWLinRegBandsFeed(ISeries<double> input , LengthUnit lengthMode, int length, int incrementValue, SdBandCount stdDevBands, bool volumeWeighted, BandVisibility visibility, bool showUiBox, DashStyleHelper regressionDashStyle, int regressionWidth, double regressionOpacity, bool regressionVisible, DashStyleHelper wholeDashStyle, int wholeWidth, double wholeOpacity, bool wholeVisible, DashStyleHelper halfDashStyle, int halfWidth, double halfOpacity, bool halfVisible, DashStyleHelper thirdDashStyle, int thirdWidth, double thirdOpacity, bool thirdVisible, DashStyleHelper twoThirdDashStyle, int twoThirdWidth, double twoThirdOpacity, bool twoThirdVisible, DashStyleHelper quarterDashStyle, int quarterWidth, double quarterOpacity, bool quarterVisible, DashStyleHelper threeQuarterDashStyle, int threeQuarterWidth, double threeQuarterOpacity, bool threeQuarterVisible, DashStyleHelper sixthDashStyle, int sixthWidth, double sixthOpacity, bool sixthVisible, DashStyleHelper fiveSixthDashStyle, int fiveSixthWidth, double fiveSixthOpacity, bool fiveSixthVisible, DashStyleHelper middleDashStyle, int middleWidth, double middleOpacity, bool middleVisible)
		{
			return indicator.VolWLinRegBandsFeed(input, lengthMode, length, incrementValue, stdDevBands, volumeWeighted, visibility, showUiBox, regressionDashStyle, regressionWidth, regressionOpacity, regressionVisible, wholeDashStyle, wholeWidth, wholeOpacity, wholeVisible, halfDashStyle, halfWidth, halfOpacity, halfVisible, thirdDashStyle, thirdWidth, thirdOpacity, thirdVisible, twoThirdDashStyle, twoThirdWidth, twoThirdOpacity, twoThirdVisible, quarterDashStyle, quarterWidth, quarterOpacity, quarterVisible, threeQuarterDashStyle, threeQuarterWidth, threeQuarterOpacity, threeQuarterVisible, sixthDashStyle, sixthWidth, sixthOpacity, sixthVisible, fiveSixthDashStyle, fiveSixthWidth, fiveSixthOpacity, fiveSixthVisible, middleDashStyle, middleWidth, middleOpacity, middleVisible);
		}
	}
}

#endregion
