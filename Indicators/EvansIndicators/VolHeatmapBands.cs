#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Windows.Media;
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
	/// <summary>
	/// Rolling volume-at-price heatmap, built either in discrete calendar/bar blocks (Sessions,
	/// Bars, Weeks, Months — weeks start Monday) or as a single continuously-updated aggregate
	/// profile (Composite), matching the period-type breadth of the stock "Order Flow Volume
	/// Profile" indicator's "Profile period" setting. Rendered as discrete color "bricks" instead
	/// of a smooth gradient: rows below a configurable volume threshold aren't drawn at all, and
	/// everything above it is quantized into a configurable number of shade steps between a
	/// low-heat and a high-heat color, so only the busy bands stand out instead of the whole
	/// price range being painted.
	/// </summary>
	[CategoryOrder("Profile Period", 1)]
	[CategoryOrder("Composite", 2)]
	[CategoryOrder("Heatmap", 3)]
	[CategoryOrder("Colors", 4)]
	public class VolHeatmapBands : Indicator
	{
		#region Private fields

		private struct HeatBlock
		{
			public int StartBarIdx;
			public int EndBarIdx;
			public List<(double Low, double High, int Shade)> Spans;
		}

		private double rowSize = 1.0;

		// A Monday in week 0 of a fixed epoch — used to compute an absolute, never-changing week
		// index for Weeks-mode blocks, so grouping by WeeksPerBlock lines up with real calendar
		// weeks regardless of when the indicator happened to load.
		private static readonly DateTime WeekEpoch = new DateTime(2001, 1, 1);

		// Block-mode (Sessions/Bars/Weeks/Months) state — currentBlockKey is whatever the active
		// ProfilePeriod's boundary key is for the in-progress block (grouped session count,
		// grouped bar count, grouped week index, or grouped month index); a block ends the
		// instant this value changes from the previous bar's.
		private long currentBlockKey = long.MinValue;
		private int  currentBlockStartBarIdx = -1;
		private int  sessionsSeenSoFar = -1;
		private DateTime currentTradingDate = DateTime.MinValue;
		private SessionIterator sessionIterator;

		// price (rounded to rowSize) -> accumulated volume in the block currently being formed
		private readonly Dictionary<double, double> liveBlockVolByPrice = new Dictionary<double, double>();
		private double liveBlockMaxVolume;

		// Finished blocks keep their merged spans cached so OnRender doesn't re-walk their whole
		// row history every frame — only the in-progress block gets rebuilt each render.
		private readonly List<HeatBlock> completedBlocks = new List<HeatBlock>();

		// Composite mode — one continuously-updated aggregate profile instead of discrete blocks.
		private readonly Dictionary<double, double> compositeVolByPrice = new Dictionary<double, double>();
		private double compositeMaxVolume;
		private int    compositeAnchorBarIdx = -1;

		// Sliding-window composite (Days/Weeks/Months/Sessions back) needs to drop bars that age
		// out of the window as new ones come in, so each bar's own row contribution is kept around
		// until it leaves — that's what gets subtracted back out, instead of recomputing from
		// scratch. SessionIndex is only used by the Sessions Back window; the date-based windows
		// use Time instead.
		private struct CompositeBarEntry
		{
			public int BarIdx;
			public DateTime Time;
			public int SessionIndex;
			public Dictionary<double, double> RowVolumes;
		}
		private readonly Queue<CompositeBarEntry> compositeWindow = new Queue<CompositeBarEntry>();

		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description			= "Rolling volume-at-price heatmap drawn as discrete color bands above a volume threshold, instead of a smooth full-range gradient.";
				Name				= "VolHeatmapBands";
				Calculate			= Calculate.OnBarClose;
				IsOverlay			= true;
				DisplayInDataBox	= false;
				DrawOnPricePanel	= true;
				PaintPriceMarkers	= false;
				IsSuspendedWhileInactive = true;
				MaximumBarsLookBack = MaximumBarsLookBack.Infinite;

				ProfilePeriod		= HeatmapProfilePeriod.Weeks;
				SessionsPerBlock	= 1;
				BarsPerBlock		= 100;
				WeeksPerBlock		= 1;
				MonthsPerBlock		= 1;

				ComposeBy		= HeatmapComposeBy.WeeksBack;
				SessionsBack	= 3;
				DaysBack		= 5;
				WeeksBack		= 4;
				MonthsBack		= 3;
				StartDate		= DateTime.Now.Date.AddMonths(-1);

				RowTicks		= 4;
				ShadeLevels		= 5;
				MinVolumePct	= 50;
				Opacity			= 0.6;

				LowColorBrush	= Brushes.Yellow;
				HighColorBrush	= Brushes.Red;
			}
			else if (State == State.Historical)
			{
				// Chart bars render at ZOrder 1; indicators default to ZOrder 10001 (on top of
				// bars) unless told otherwise. Any value below 1 draws behind the bars instead.
				SetZOrder(-1);
			}
			else if (State == State.DataLoaded)
			{
				rowSize					= 1.0;
				currentBlockKey			= long.MinValue;
				currentBlockStartBarIdx	= -1;
				sessionsSeenSoFar		= -1;
				currentTradingDate		= DateTime.MinValue;
				sessionIterator			= new SessionIterator(Bars);
				liveBlockVolByPrice.Clear();
				liveBlockMaxVolume		= 0;
				completedBlocks.Clear();
				compositeVolByPrice.Clear();
				compositeMaxVolume		= 0;
				compositeAnchorBarIdx	= -1;
				compositeWindow.Clear();
			}
		}

		protected override void OnBarUpdate()
		{
			// Guard against any additional series added at the chart level, same reasoning as
			// EvansConfluencePanel — without it Close[0]/Volume[0] would mix bars from whatever
			// series is currently being processed into this indicator's own block accumulation.
			if (BarsInProgress != 0)
				return;
			if (CurrentBar < 1)
				return;

			double tickSize = Instrument.MasterInstrument.TickSize;
			rowSize = Math.Max(tickSize, tickSize * RowTicks);

			UpdateTradingDate();

			if (ProfilePeriod == HeatmapProfilePeriod.Composite)
				UpdateComposite();
			else
				UpdateBlock();
		}

		// A "day" boundary for every date-aware mode below (Weeks, Months, and Composite's Days/
		// Weeks/Months Back and Start Date) is defined by wherever the chart's own configured
		// Trading Hours template starts a new session — RTH open, or ETH's reopen time — not
		// literal calendar midnight. SessionIterator already reads that template directly from
		// this instrument's Bars, so a new trading date is only ever stamped the instant a new
		// session actually begins.
		private void UpdateTradingDate()
		{
			bool isNewSession = sessionIterator.IsNewSession(Time[0], IsFirstTickOfBar);
			if (isNewSession || sessionsSeenSoFar < 0)
			{
				sessionIterator.GetNextSession(Time[0], true);
				sessionsSeenSoFar++;
				currentTradingDate = Time[0].Date;
			}
		}

		// ── Discrete-block modes (Sessions / Bars / Weeks / Months) ─────────────────

		private void UpdateBlock()
		{
			long blockKey = GetBlockKey();

			if (blockKey != currentBlockKey)
			{
				if (currentBlockKey != long.MinValue)
					FinalizeCurrentBlock(CurrentBar - 1);

				currentBlockKey			= blockKey;
				currentBlockStartBarIdx	= CurrentBar;
				liveBlockVolByPrice.Clear();
				liveBlockMaxVolume		= 0;
			}

			var contribution = BuildRowContribution(High[0], Low[0], Volume[0]);
			MergeContribution(liveBlockVolByPrice, contribution, 1);
			liveBlockMaxVolume = liveBlockVolByPrice.Count > 0 ? liveBlockVolByPrice.Values.Max() : 0;
		}

		// Boundary key for the active block-based ProfilePeriod — a block ends the instant this
		// changes from the prior bar's. Sessions/Bars group a monotonic counter directly; Weeks/
		// Months group an absolute week/month index, computed off currentTradingDate (the session-
		// defined trading day, not midnight) so WeeksPerBlock/MonthsPerBlock line up with the
		// instrument's actual trading days.
		private long GetBlockKey()
		{
			switch (ProfilePeriod)
			{
				case HeatmapProfilePeriod.Bars:
				{
					int barsPer = Math.Max(1, BarsPerBlock);
					return CurrentBar / barsPer;
				}
				case HeatmapProfilePeriod.Weeks:
				{
					DateTime monday = MondayOf(currentTradingDate);
					long weekIndex = (long)(monday - WeekEpoch).TotalDays / 7;
					int weeksPer = Math.Max(1, WeeksPerBlock);
					return weekIndex / weeksPer;
				}
				case HeatmapProfilePeriod.Months:
				{
					long monthIndex = currentTradingDate.Year * 12L + (currentTradingDate.Month - 1);
					int monthsPer = Math.Max(1, MonthsPerBlock);
					return monthIndex / monthsPer;
				}
				default: // Sessions
				{
					int sessionsPer = Math.Max(1, SessionsPerBlock);
					return sessionsSeenSoFar / sessionsPer;
				}
			}
		}

		private static DateTime MondayOf(DateTime date)
		{
			int daysSinceMonday = ((int)date.DayOfWeek + 6) % 7;
			return date.AddDays(-daysSinceMonday);
		}

		// ── Composite mode — one continuously-updated aggregate profile ─────────────

		private void UpdateComposite()
		{
			switch (ComposeBy)
			{
				case HeatmapComposeBy.DaysBack:
					UpdateSlidingComposite(currentTradingDate.AddDays(-Math.Max(1, DaysBack)));
					break;
				case HeatmapComposeBy.WeeksBack:
					UpdateSlidingComposite(currentTradingDate.AddDays(-7 * Math.Max(1, WeeksBack)));
					break;
				case HeatmapComposeBy.MonthsBack:
					UpdateSlidingComposite(currentTradingDate.AddMonths(-Math.Max(1, MonthsBack)));
					break;
				case HeatmapComposeBy.SessionsBack:
					UpdateSlidingCompositeBySessions(Math.Max(1, SessionsBack));
					break;
				case HeatmapComposeBy.StartDate:
					UpdateAnchoredComposite(StartDate);
					break;
				case HeatmapComposeBy.Chart:
					UpdateAnchoredComposite(DateTime.MinValue);
					break;
				case HeatmapComposeBy.VisibleScreenRange:
					// Recomputed fresh in OnRender from whatever's currently scrolled into view —
					// nothing to accumulate bar-by-bar here.
					break;
			}
		}

		// Monotonic accumulation from a fixed anchor (Start Date, or the very first bar for
		// Chart) — the window only ever grows, so unlike the sliding-window modes nothing ever
		// needs to be subtracted back out. Compared against currentTradingDate (the session-
		// defined trading day), not the raw bar timestamp, for the same reason as GetBlockKey.
		private void UpdateAnchoredComposite(DateTime anchor)
		{
			if (currentTradingDate < anchor)
				return;
			if (compositeAnchorBarIdx < 0)
				compositeAnchorBarIdx = CurrentBar;

			var contribution = BuildRowContribution(High[0], Low[0], Volume[0]);
			MergeContribution(compositeVolByPrice, contribution, 1);
			compositeMaxVolume = compositeVolByPrice.Count > 0 ? compositeVolByPrice.Values.Max() : 0;
		}

		// Rolling lookback window (Days/Weeks/Months back) — each bar's own contribution is kept
		// in a queue until it ages out past the cutoff, at which point it's subtracted back out of
		// the running totals instead of recomputing the whole window from scratch. The window is
		// measured in trading days (currentTradingDate), not raw bar timestamps.
		private void UpdateSlidingComposite(DateTime cutoff)
		{
			if (compositeAnchorBarIdx < 0)
				compositeAnchorBarIdx = CurrentBar;

			var contribution = BuildRowContribution(High[0], Low[0], Volume[0]);
			MergeContribution(compositeVolByPrice, contribution, 1);
			compositeWindow.Enqueue(new CompositeBarEntry { BarIdx = CurrentBar, Time = currentTradingDate, RowVolumes = contribution });

			while (compositeWindow.Count > 0 && compositeWindow.Peek().Time < cutoff)
			{
				var dropped = compositeWindow.Dequeue();
				MergeContribution(compositeVolByPrice, dropped.RowVolumes, -1);
			}

			if (compositeWindow.Count > 0)
				compositeAnchorBarIdx = compositeWindow.Peek().BarIdx;

			compositeMaxVolume = compositeVolByPrice.Count > 0 ? compositeVolByPrice.Values.Max() : 0;
		}

		// Rolling lookback window measured in whole sessions instead of calendar time — keeps the
		// trailing sessionsBack *completed* sessions plus whatever's currently in progress. The
		// strict "> sessionsBack" (not ">=") is what makes the drop happen only once a session
		// actually finishes and the next one begins, rather than the instant the window's session
		// count first reaches sessionsBack: e.g. with sessionsBack=3, sessions 0,1,2 stay fully
		// intact through all of session 3's build-up (current=3, oldest=0, 3-0=3, not >3) — only
		// once session 4 begins (current=4, 4-0=4>3) does session 0 finally drop, leaving 1,2,3,4.
		private void UpdateSlidingCompositeBySessions(int sessionsBack)
		{
			if (compositeAnchorBarIdx < 0)
				compositeAnchorBarIdx = CurrentBar;

			var contribution = BuildRowContribution(High[0], Low[0], Volume[0]);
			MergeContribution(compositeVolByPrice, contribution, 1);
			compositeWindow.Enqueue(new CompositeBarEntry { BarIdx = CurrentBar, SessionIndex = sessionsSeenSoFar, RowVolumes = contribution });

			while (compositeWindow.Count > 0 && sessionsSeenSoFar - compositeWindow.Peek().SessionIndex > sessionsBack)
			{
				var dropped = compositeWindow.Dequeue();
				MergeContribution(compositeVolByPrice, dropped.RowVolumes, -1);
			}

			if (compositeWindow.Count > 0)
				compositeAnchorBarIdx = compositeWindow.Peek().BarIdx;

			compositeMaxVolume = compositeVolByPrice.Count > 0 ? compositeVolByPrice.Values.Max() : 0;
		}

		// ── Volume-at-price (bar Volume distributed across its High..Low range) ─────

		// Per-bar row contribution, kept as its own dictionary (rather than merged in directly)
		// so sliding-window composite mode can later subtract exactly what this bar added once it
		// ages out of the window.
		private Dictionary<double, double> BuildRowContribution(double hi, double lo, double volume)
		{
			var contribution = new Dictionary<double, double>();
			if (hi < lo)
				return contribution;

			double startRow = Math.Floor(lo / rowSize) * rowSize;
			double endRow   = Math.Floor(hi / rowSize) * rowSize;
			int rowCount    = (int)Math.Round((endRow - startRow) / rowSize) + 1;
			if (rowCount < 1) rowCount = 1;

			double volPerRow = volume / rowCount;
			for (int i = 0; i < rowCount; i++)
				contribution[startRow + i * rowSize] = volPerRow;

			return contribution;
		}

		private static void MergeContribution(Dictionary<double, double> target, Dictionary<double, double> contribution, int sign)
		{
			foreach (var kv in contribution)
			{
				double newVol = (target.TryGetValue(kv.Key, out double existing) ? existing : 0) + sign * kv.Value;
				if (newVol <= 1e-9)
					target.Remove(kv.Key);
				else
					target[kv.Key] = newVol;
			}
		}

		private void FinalizeCurrentBlock(int endBarIdx)
		{
			var spans = BuildSpans(liveBlockVolByPrice, liveBlockMaxVolume);
			completedBlocks.Add(new HeatBlock
			{
				StartBarIdx = currentBlockStartBarIdx,
				EndBarIdx	= endBarIdx,
				Spans		= spans
			});

			// Bounded so very small Period values over years of intraday data can't grow this
			// list without limit — old blocks scrolled far off-screen are rarely needed again.
			if (completedBlocks.Count > 500)
				completedBlocks.RemoveAt(0);
		}

		// Groups contiguous, same-shade rows into one span each — this is what produces solid
		// "bricks" of color instead of a row-by-row blend, and keeps the rectangle count low.
		// Rows below MinVolumePct are skipped entirely (shade -1, no span emitted) rather than
		// drawn in the lowest shade, so the low-heat color never paints the whole range.
		private List<(double Low, double High, int Shade)> BuildSpans(Dictionary<double, double> volByPrice, double maxVolume)
		{
			var result = new List<(double Low, double High, int Shade)>();
			if (volByPrice.Count == 0 || maxVolume <= 0)
				return result;

			var rows = volByPrice.OrderBy(kv => kv.Key).ToList();
			int shadeLevels = Math.Max(1, ShadeLevels);
			double minPct = Math.Max(0, Math.Min(99.9, MinVolumePct));
			double aboveRange = Math.Max(1e-6, 100.0 - minPct);

			var shades = new int[rows.Count];
			for (int i = 0; i < rows.Count; i++)
			{
				double pct = rows[i].Value / maxVolume * 100.0;
				if (pct < minPct)
				{
					shades[i] = -1;
					continue;
				}

				double norm = (pct - minPct) / aboveRange;
				int shadeIdx = (int)Math.Floor(norm * shadeLevels);
				shades[i] = Math.Max(0, Math.Min(shadeLevels - 1, shadeIdx));
			}

			int i2 = 0;
			while (i2 < rows.Count)
			{
				if (shades[i2] < 0)
				{
					i2++;
					continue;
				}

				int start = i2;
				int end = i2;
				while (end + 1 < rows.Count && shades[end + 1] == shades[start]
					&& (rows[end + 1].Key - rows[end].Key) <= rowSize * 1.5)
					end++;

				result.Add((rows[start].Key, rows[end].Key + rowSize, shades[start]));
				i2 = end + 1;
			}

			return result;
		}

		#region Rendering

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			base.OnRender(chartControl, chartScale);
			if (RenderTarget == null || ChartBars == null || chartControl == null)
				return;

			float opacity = (float)Math.Max(0.0, Math.Min(1.0, Opacity));
			int shadeLevels = Math.Max(1, ShadeLevels);
			double minVisible = chartScale.MinValue;
			double maxVisible = chartScale.MaxValue;

			System.Windows.Media.Color lowColor  = SolidColorOf(LowColorBrush, System.Windows.Media.Colors.Yellow);
			System.Windows.Media.Color highColor = SolidColorOf(HighColorBrush, System.Windows.Media.Colors.Red);

			if (ProfilePeriod == HeatmapProfilePeriod.Composite)
			{
				RenderComposite(chartControl, chartScale, lowColor, highColor, shadeLevels, opacity, minVisible, maxVisible);
				return;
			}

			foreach (var block in completedBlocks)
			{
				if (block.EndBarIdx < ChartBars.FromIndex || block.StartBarIdx > ChartBars.ToIndex)
					continue;
				DrawBlock(chartControl, chartScale, block.StartBarIdx, block.EndBarIdx, block.Spans,
					lowColor, highColor, shadeLevels, opacity, minVisible, maxVisible);
			}

			if (currentBlockStartBarIdx >= 0)
			{
				var liveSpans = BuildSpans(liveBlockVolByPrice, liveBlockMaxVolume);
				DrawBlock(chartControl, chartScale, currentBlockStartBarIdx, CurrentBar, liveSpans,
					lowColor, highColor, shadeLevels, opacity, minVisible, maxVisible);
			}
		}

		// Visible Screen Range recomputes from scratch every frame from whatever's currently
		// scrolled into view, since that's only known at render time — the other Compose By modes
		// reuse the running totals OnBarUpdate already maintains.
		private void RenderComposite(ChartControl chartControl, ChartScale chartScale, System.Windows.Media.Color lowColor,
			System.Windows.Media.Color highColor, int shadeLevels, float opacity, double minVisible, double maxVisible)
		{
			if (ComposeBy == HeatmapComposeBy.VisibleScreenRange)
			{
				var volByPrice = new Dictionary<double, double>();
				for (int idx = Math.Max(0, ChartBars.FromIndex); idx <= Math.Min(Bars.Count - 1, ChartBars.ToIndex); idx++)
				{
					var contribution = BuildRowContribution(Bars.GetHigh(idx), Bars.GetLow(idx), Bars.GetVolume(idx));
					MergeContribution(volByPrice, contribution, 1);
				}
				double maxVol = volByPrice.Count > 0 ? volByPrice.Values.Max() : 0;
				var spans = BuildSpans(volByPrice, maxVol);
				DrawBlock(chartControl, chartScale, ChartBars.FromIndex, ChartBars.ToIndex, spans,
					lowColor, highColor, shadeLevels, opacity, minVisible, maxVisible);
				return;
			}

			if (compositeAnchorBarIdx < 0)
				return;

			var liveSpans = BuildSpans(compositeVolByPrice, compositeMaxVolume);
			DrawBlock(chartControl, chartScale, compositeAnchorBarIdx, CurrentBar, liveSpans,
				lowColor, highColor, shadeLevels, opacity, minVisible, maxVisible);
		}

		private void DrawBlock(ChartControl chartControl, ChartScale chartScale, int startBarIdx, int endBarIdx,
			List<(double Low, double High, int Shade)> spans, System.Windows.Media.Color lowColor, System.Windows.Media.Color highColor,
			int shadeLevels, float opacity, double minVisible, double maxVisible)
		{
			if (spans == null || spans.Count == 0)
				return;

			int clampedStart = Math.Max(startBarIdx, ChartBars.FromIndex);
			int clampedEnd   = Math.Min(endBarIdx, ChartBars.ToIndex);
			if (clampedStart > clampedEnd)
				return;

			float xLeft  = chartControl.GetXByBarIndex(ChartBars, clampedStart);
			float xRight = chartControl.GetXByBarIndex(ChartBars, clampedEnd);
			if (xRight <= xLeft) xRight = xLeft + 1;

			foreach (var span in spans)
			{
				if (span.High < minVisible || span.Low > maxVisible)
					continue;

				float yTop    = chartScale.GetYByValue(span.High);
				float yBottom = chartScale.GetYByValue(span.Low);
				if (yBottom <= yTop) yBottom = yTop + 1;

				float t = shadeLevels <= 1 ? 1f : (float)span.Shade / (shadeLevels - 1);
				Color4 color = LerpColor4(lowColor, highColor, t);

				using (var brush = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, color))
				{
					brush.Opacity = opacity;
					RenderTarget.FillRectangle(new RectangleF(xLeft, yTop, xRight - xLeft, yBottom - yTop), brush);
				}
			}
		}

		private static System.Windows.Media.Color SolidColorOf(System.Windows.Media.Brush brush, System.Windows.Media.Color fallback)
		{
			return brush is System.Windows.Media.SolidColorBrush scb ? scb.Color : fallback;
		}

		private static Color4 LerpColor4(System.Windows.Media.Color low, System.Windows.Media.Color high, float t)
		{
			t = Math.Max(0f, Math.Min(1f, t));
			byte r = (byte)(low.R + (high.R - low.R) * t);
			byte g = (byte)(low.G + (high.G - low.G) * t);
			byte b = (byte)(low.B + (high.B - low.B) * t);
			return new Color4(r / 255f, g / 255f, b / 255f, 1f);
		}

		#endregion

		#region Properties

		[NinjaScriptProperty]
		[Display(Name = "Profile Period", Description = "How the heatmap is bucketed: Sessions/Bars/Weeks/Months each draw discrete blocks; Composite draws one continuously-updated aggregate profile (see the Composite group below).", Order = 1, GroupName = "Profile Period")]
		public HeatmapProfilePeriod ProfilePeriod { get; set; }

		[NinjaScriptProperty]
		[Range(1, 500)]
		[Display(Name = "Sessions Per Block", Description = "Number of sessions grouped into each heatmap block. Used when Profile Period is Sessions. Not the same as Composite's lookback fields below.", Order = 2, GroupName = "Profile Period")]
		public int SessionsPerBlock { get; set; }

		[NinjaScriptProperty]
		[Range(1, 100000)]
		[Display(Name = "Bars Per Block", Description = "Number of bars grouped into each heatmap block. Used when Profile Period is Bars. Not the same as Composite's lookback fields below.", Order = 3, GroupName = "Profile Period")]
		public int BarsPerBlock { get; set; }

		[NinjaScriptProperty]
		[Range(1, 500)]
		[Display(Name = "Weeks Per Block", Description = "Number of trading weeks (Monday-start) grouped into each heatmap block. Used when Profile Period is Weeks — this is NOT the same field as \"Weeks Back\" under Composite below; that one only applies when Profile Period is Composite.", Order = 4, GroupName = "Profile Period")]
		public int WeeksPerBlock { get; set; }

		[NinjaScriptProperty]
		[Range(1, 120)]
		[Display(Name = "Months Per Block", Description = "Number of trading months grouped into each heatmap block. Used when Profile Period is Months — this is NOT the same field as \"Months Back\" under Composite below; that one only applies when Profile Period is Composite.", Order = 5, GroupName = "Profile Period")]
		public int MonthsPerBlock { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Compose By", Description = "How the single aggregate profile's lookback window is defined. Used only when Profile Period is Composite.", Order = 1, GroupName = "Composite")]
		public HeatmapComposeBy ComposeBy { get; set; }

		[NinjaScriptProperty]
		[Range(1, 500)]
		[Display(Name = "Sessions Back", Description = "Rolling lookback window size, in whole sessions — always anchored to the most current bar, unlike Visible Screen Range. Keeps the trailing N completed sessions plus whatever's currently building; the oldest one only drops once the newest session finishes. Used when Compose By is Sessions Back.", Order = 2, GroupName = "Composite")]
		public int SessionsBack { get; set; }

		[NinjaScriptProperty]
		[Range(1, 3650)]
		[Display(Name = "Days Back", Description = "Rolling lookback window size, in calendar days. Used when Compose By is Days Back.", Order = 3, GroupName = "Composite")]
		public int DaysBack { get; set; }

		[NinjaScriptProperty]
		[Range(1, 520)]
		[Display(Name = "Weeks Back", Description = "Rolling lookback window size, in weeks. Used when Compose By is Weeks Back.", Order = 4, GroupName = "Composite")]
		public int WeeksBack { get; set; }

		[NinjaScriptProperty]
		[Range(1, 120)]
		[Display(Name = "Months Back", Description = "Rolling lookback window size, in months. Used when Compose By is Months Back.", Order = 5, GroupName = "Composite")]
		public int MonthsBack { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Start Date", Description = "Fixed start date the composite profile accumulates from (grows forever, never drops old bars). Used when Compose By is Start Date.", Order = 6, GroupName = "Composite")]
		public DateTime StartDate { get; set; }

		[NinjaScriptProperty]
		[Range(1, 200)]
		[Display(Name = "Row Size (Ticks)", Description = "Price bucket size for volume aggregation, in ticks.", Order = 1, GroupName = "Heatmap")]
		public int RowTicks { get; set; }

		[NinjaScriptProperty]
		[Range(2, 32)]
		[Display(Name = "Shade Levels", Description = "Number of discrete color steps between the low-heat and high-heat colors, instead of a smooth blend.", Order = 2, GroupName = "Heatmap")]
		public int ShadeLevels { get; set; }

		[NinjaScriptProperty]
		[Range(0, 99)]
		[Display(Name = "Min Volume %", Description = "Rows below this percent of the block's busiest row aren't drawn at all.", Order = 3, GroupName = "Heatmap")]
		public double MinVolumePct { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "Heatmap")]
		public double Opacity { get; set; }

		[XmlIgnore]
		[Display(Name = "Low-Heat Color", Order = 1, GroupName = "Colors")]
		public System.Windows.Media.Brush LowColorBrush { get; set; }
		[Browsable(false)]
		public string LowColorBrushSerialize
		{
			get { return Serialize.BrushToString(LowColorBrush); }
			set { LowColorBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "High-Heat Color", Order = 2, GroupName = "Colors")]
		public System.Windows.Media.Brush HighColorBrush { get; set; }
		[Browsable(false)]
		public string HighColorBrushSerialize
		{
			get { return Serialize.BrushToString(HighColorBrush); }
			set { HighColorBrush = Serialize.StringToBrush(value); }
		}

		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.VolHeatmapBands[] cacheVolHeatmapBands;
		public Evan.VolHeatmapBands VolHeatmapBands(HeatmapProfilePeriod profilePeriod, int sessionsPerBlock, int barsPerBlock, int weeksPerBlock, int monthsPerBlock, HeatmapComposeBy composeBy, int daysBack, int weeksBack, int monthsBack, DateTime startDate, int rowTicks, int shadeLevels, double minVolumePct, double opacity)
		{
			return VolHeatmapBands(Input, profilePeriod, sessionsPerBlock, barsPerBlock, weeksPerBlock, monthsPerBlock, composeBy, daysBack, weeksBack, monthsBack, startDate, rowTicks, shadeLevels, minVolumePct, opacity);
		}

		public Evan.VolHeatmapBands VolHeatmapBands(ISeries<double> input, HeatmapProfilePeriod profilePeriod, int sessionsPerBlock, int barsPerBlock, int weeksPerBlock, int monthsPerBlock, HeatmapComposeBy composeBy, int daysBack, int weeksBack, int monthsBack, DateTime startDate, int rowTicks, int shadeLevels, double minVolumePct, double opacity)
		{
			if (cacheVolHeatmapBands != null)
				for (int idx = 0; idx < cacheVolHeatmapBands.Length; idx++)
					if (cacheVolHeatmapBands[idx] != null && cacheVolHeatmapBands[idx].ProfilePeriod == profilePeriod && cacheVolHeatmapBands[idx].SessionsPerBlock == sessionsPerBlock && cacheVolHeatmapBands[idx].BarsPerBlock == barsPerBlock && cacheVolHeatmapBands[idx].WeeksPerBlock == weeksPerBlock && cacheVolHeatmapBands[idx].MonthsPerBlock == monthsPerBlock && cacheVolHeatmapBands[idx].ComposeBy == composeBy && cacheVolHeatmapBands[idx].DaysBack == daysBack && cacheVolHeatmapBands[idx].WeeksBack == weeksBack && cacheVolHeatmapBands[idx].MonthsBack == monthsBack && cacheVolHeatmapBands[idx].StartDate == startDate && cacheVolHeatmapBands[idx].RowTicks == rowTicks && cacheVolHeatmapBands[idx].ShadeLevels == shadeLevels && cacheVolHeatmapBands[idx].MinVolumePct == minVolumePct && cacheVolHeatmapBands[idx].Opacity == opacity && cacheVolHeatmapBands[idx].EqualsInput(input))
						return cacheVolHeatmapBands[idx];
			return CacheIndicator<Evan.VolHeatmapBands>(new Evan.VolHeatmapBands(){ ProfilePeriod = profilePeriod, SessionsPerBlock = sessionsPerBlock, BarsPerBlock = barsPerBlock, WeeksPerBlock = weeksPerBlock, MonthsPerBlock = monthsPerBlock, ComposeBy = composeBy, DaysBack = daysBack, WeeksBack = weeksBack, MonthsBack = monthsBack, StartDate = startDate, RowTicks = rowTicks, ShadeLevels = shadeLevels, MinVolumePct = minVolumePct, Opacity = opacity }, input, ref cacheVolHeatmapBands);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.VolHeatmapBands VolHeatmapBands(HeatmapProfilePeriod profilePeriod, int sessionsPerBlock, int barsPerBlock, int weeksPerBlock, int monthsPerBlock, HeatmapComposeBy composeBy, int daysBack, int weeksBack, int monthsBack, DateTime startDate, int rowTicks, int shadeLevels, double minVolumePct, double opacity)
		{
			return indicator.VolHeatmapBands(Input, profilePeriod, sessionsPerBlock, barsPerBlock, weeksPerBlock, monthsPerBlock, composeBy, daysBack, weeksBack, monthsBack, startDate, rowTicks, shadeLevels, minVolumePct, opacity);
		}

		public Indicators.Evan.VolHeatmapBands VolHeatmapBands(ISeries<double> input , HeatmapProfilePeriod profilePeriod, int sessionsPerBlock, int barsPerBlock, int weeksPerBlock, int monthsPerBlock, HeatmapComposeBy composeBy, int daysBack, int weeksBack, int monthsBack, DateTime startDate, int rowTicks, int shadeLevels, double minVolumePct, double opacity)
		{
			return indicator.VolHeatmapBands(input, profilePeriod, sessionsPerBlock, barsPerBlock, weeksPerBlock, monthsPerBlock, composeBy, daysBack, weeksBack, monthsBack, startDate, rowTicks, shadeLevels, minVolumePct, opacity);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.VolHeatmapBands VolHeatmapBands(HeatmapProfilePeriod profilePeriod, int sessionsPerBlock, int barsPerBlock, int weeksPerBlock, int monthsPerBlock, HeatmapComposeBy composeBy, int daysBack, int weeksBack, int monthsBack, DateTime startDate, int rowTicks, int shadeLevels, double minVolumePct, double opacity)
		{
			return indicator.VolHeatmapBands(Input, profilePeriod, sessionsPerBlock, barsPerBlock, weeksPerBlock, monthsPerBlock, composeBy, daysBack, weeksBack, monthsBack, startDate, rowTicks, shadeLevels, minVolumePct, opacity);
		}

		public Indicators.Evan.VolHeatmapBands VolHeatmapBands(ISeries<double> input , HeatmapProfilePeriod profilePeriod, int sessionsPerBlock, int barsPerBlock, int weeksPerBlock, int monthsPerBlock, HeatmapComposeBy composeBy, int daysBack, int weeksBack, int monthsBack, DateTime startDate, int rowTicks, int shadeLevels, double minVolumePct, double opacity)
		{
			return indicator.VolHeatmapBands(input, profilePeriod, sessionsPerBlock, barsPerBlock, weeksPerBlock, monthsPerBlock, composeBy, daysBack, weeksBack, monthsBack, startDate, rowTicks, shadeLevels, minVolumePct, opacity);
		}
	}
}

#endregion
