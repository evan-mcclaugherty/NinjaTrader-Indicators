#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.NinjaScript;
using SharpDX;
#endregion

namespace NinjaTrader.NinjaScript.Indicators.Evan
{
	public enum BarDivisionMode
	{
		Halves,
		Thirds,
		Fourths
	}

	/// <summary>
	/// Price action bar coloring by body-to-range ratio, ATR-based candle body outline, and gap detection.
	/// </summary>
	public class EvansPriceActionColor : Indicator
	{
		#region Private fields
		private ATR								cachedATR;
		private SolidColorBrush[]				bullBrushes;
		private SolidColorBrush[]				bearBrushes;
		private SolidColorBrush					frozenDojiBrush;
		private List<GapInfo>					activeGaps;

		// SharpDX resources
		private SharpDX.Direct2D1.SolidColorBrush	dxAtrBrush;
		private SharpDX.Direct2D1.SolidColorBrush	dxBullGapBrush;
		private SharpDX.Direct2D1.SolidColorBrush	dxBearGapBrush;
		private SharpDX.Direct2D1.StrokeStyle		dxAtrStrokeStyle;
		private SharpDX.Direct2D1.SolidColorBrush	dxPatternBrush;
		private SharpDX.DirectWrite.TextFormat		dxPatternTextFormat;

		// Bar pattern tracking
		private Dictionary<int, string>				barPatternLabels;

		// Bar timing for mid-mark time gate
		private DateTime							_currentBarOpenTime = DateTime.MinValue;
		private DateTime							_lastTickTime       = DateTime.MinValue;
		#endregion

		#region Nested types
		private class GapInfo
		{
			public int		StartBar;		// bar index of the 1st bar forming the gap
			public int		ConfirmBar;		// bar index of the 3rd (confirming) bar
			public double	CurrentTop;
			public double	CurrentBottom;
			public bool		IsBullish;
		}
		#endregion

		#region State management
		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description					= string.Empty;
				Name						= "EvansPriceActionColor";
				Calculate					= Calculate.OnPriceChange;
				IsOverlay					= true;
				DisplayInDataBox			= false;
				DrawOnPricePanel			= true;
				PaintPriceMarkers			= false;
				IsAutoScale					= false;
				ZOrder						= -1;	// Render behind other overlays (e.g. TradePnL)

				// --- 1. Bar Coloring ---
				EnableBarColoring			= true;
				DivisionMode				= BarDivisionMode.Fourths;
				BullWeakColor				= Frozen(System.Windows.Media.Color.FromRgb(180, 225, 180));
				BullStrongColor				= Frozen(System.Windows.Media.Color.FromRgb(0, 130, 0));
				BearWeakColor				= Frozen(System.Windows.Media.Color.FromRgb(255, 185, 185));
				BearStrongColor				= Frozen(System.Windows.Media.Color.FromRgb(185, 0, 0));
				DojiColor					= Frozen(System.Windows.Media.Color.FromRgb(128, 128, 128));
				ColorBarOutline				= true;

				// --- 2. ATR Outline ---
				EnableAtrOutline			= true;
				AtrOutlinePeriod			= 14;
				AtrOutlineMultiplier		= 1.0;
				AtrOutlineColor				= Frozen(Colors.Yellow);
				AtrOutlineWidth				= 2;
				AtrOutlineDashStyle			= DashStyleHelper.Solid;

				// --- 3. Gap Detection ---
				EnableGaps					= true;
				BullGapColor				= Frozen(System.Windows.Media.Color.FromRgb(0, 180, 0));
				BearGapColor				= Frozen(System.Windows.Media.Color.FromRgb(180, 0, 0));
				GapOpacity					= 30;
				GapMaxBars					= 200;

				// --- 4. Bar Patterns ---
				EnableBarPatterns			= true;
				ShowIBPattern				= true;
				PatternTextColor			= Frozen(Colors.White);
				PatternFontFamily			= "Arial";
				PatternFontSize				= 16f;
				PatternTextBold				= false;
				PatternYOffset				= 5;
				PatternMaxBars				= 200;

			}
			else if (State == State.DataLoaded)
			{
				if (EnableAtrOutline)
					cachedATR = ATR(AtrOutlinePeriod);
				BuildColorCaches();
				activeGaps = new List<GapInfo>();
				barPatternLabels = new Dictionary<int, string>();
			}
			else if (State == State.Terminated)
			{
				DisposeDxResources();
				cachedATR			= null;
				activeGaps			= null;
				bullBrushes			= null;
				bearBrushes			= null;
				barPatternLabels	= null;
			}
		}

		public override string DisplayName => State == State.SetDefaults ? Name : string.Empty;
		public override string ToString() => Name;
		#endregion

		#region Color helpers
		private static SolidColorBrush Frozen(System.Windows.Media.Color c)
		{
			var b = new SolidColorBrush(c);
			b.Freeze();
			return b;
		}

		private static System.Windows.Media.Color ToColor(Brush brush)
		{
			return brush is SolidColorBrush s ? s.Color : Colors.White;
		}

		private static System.Windows.Media.Color Lerp(System.Windows.Media.Color a, System.Windows.Media.Color b, double t)
		{
			return System.Windows.Media.Color.FromArgb(
				(byte)(a.A + (b.A - a.A) * t),
				(byte)(a.R + (b.R - a.R) * t),
				(byte)(a.G + (b.G - a.G) * t),
				(byte)(a.B + (b.B - a.B) * t));
		}

		private void BuildColorCaches()
		{
			var cBW = ToColor(BullWeakColor);
			var cBS = ToColor(BullStrongColor);
			var cRW = ToColor(BearWeakColor);
			var cRS = ToColor(BearStrongColor);

			if (DivisionMode == BarDivisionMode.Halves)
			{
				bullBrushes = new[] { Frozen(cBW), Frozen(cBS) };
				bearBrushes = new[] { Frozen(cRW), Frozen(cRS) };
			}
			else if (DivisionMode == BarDivisionMode.Thirds)
			{
				bullBrushes = new[] { Frozen(cBW), Frozen(Lerp(cBW, cBS, 0.5)), Frozen(cBS) };
				bearBrushes = new[] { Frozen(cRW), Frozen(Lerp(cRW, cRS, 0.5)), Frozen(cRS) };
			}
			else
			{
				bullBrushes = new[] { Frozen(cBW), Frozen(Lerp(cBW, cBS, 0.333)), Frozen(Lerp(cBW, cBS, 0.667)), Frozen(cBS) };
				bearBrushes = new[] { Frozen(cRW), Frozen(Lerp(cRW, cRS, 0.333)), Frozen(Lerp(cRW, cRS, 0.667)), Frozen(cRS) };
			}

			frozenDojiBrush = Frozen(ToColor(DojiColor));
		}
		#endregion

		#region OnBarUpdate
		protected override void OnBarUpdate()
		{

			if (CurrentBar < 3)
				return;

			if (EnableBarColoring)
				ApplyBarColor();

			if (EnableGaps)
				UpdateGaps();

			if (EnableBarPatterns)
				DetectBarPatterns();
		}

		private void ApplyBarColor()
		{
			double range = High[0] - Low[0];

			// Doji: close exactly equals open, or zero-range bar
			if (Close[0] == Open[0] || range <= 0)
			{
				BarBrushes[0] = frozenDojiBrush;
				if (ColorBarOutline)
					CandleOutlineBrushes[0] = frozenDojiBrush;
				return;
			}

			double ratio = Math.Abs(Close[0] - Open[0]) / range;

			int bucket;
			if (DivisionMode == BarDivisionMode.Halves)
			{
				bucket = ratio < 0.5 ? 0 : 1;
			}
			else if (DivisionMode == BarDivisionMode.Thirds)
			{
				if      (ratio < 0.333) bucket = 0;
				else if (ratio < 0.667) bucket = 1;
				else                    bucket = 2;
			}
			else
			{
				if      (ratio < 0.25) bucket = 0;
				else if (ratio < 0.50) bucket = 1;
				else if (ratio < 0.75) bucket = 2;
				else                   bucket = 3;
			}

			bool isBull = Close[0] > Open[0];
			var brush   = (isBull ? bullBrushes : bearBrushes)[bucket];

			BarBrushes[0] = brush;
			if (ColorBarOutline)
				CandleOutlineBrushes[0] = brush;
		}
		#endregion

		#region Gap detection
		private void UpdateGaps()
		{
			// Detect new gaps using closed bars [1], [2], [3]
			// [3] = 1st bar, [2] = middle bridge, [1] = confirming 3rd bar
			if (IsFirstTickOfBar && CurrentBar >= 3)
			{
				// Determine if the bar[3]→bar[2] boundary crosses a session break.
				// We detect this by checking if the time gap between bar[2] and bar[3]
				// exceeds 4× the normal bar period (time-based bars only).
				// When it does, bar[3] is from the previous session — draw the gap
				// starting at bar[2] (first bar of the new session) instead of bar[3],
				// so the rectangle stays within the new session only.
				bool prevSessionBreak = false;
				if (BarsPeriod.BarsPeriodType == BarsPeriodType.Minute ||
					BarsPeriod.BarsPeriodType == BarsPeriodType.Second)
				{
					double normalSecs = BarsPeriod.BarsPeriodType == BarsPeriodType.Minute
						? BarsPeriod.Value * 60.0
						: (double)BarsPeriod.Value;
					prevSessionBreak = (Time[2] - Time[3]).TotalSeconds > normalSecs * 4.0;
				}

				// Bullish gap: confirming bar's low is entirely above 1st bar's high.
				// Tighten the top boundary with bar[2]'s low only when it is also
				// safely above bar[3]'s high — avoids inverting the zone when bar[2]
				// has a wick that dips all the way back to bar[3].
				if (Low[1] > High[3] && High[2] > High[3])
				{
					double topBound = (Low[2] > High[3]) ? Math.Min(Low[1], Low[2]) : Low[1];
					activeGaps.Add(new GapInfo
					{
						// Overnight gap: draw from last bar of previous session (bar[3])
						// to first bar of new session (bar[2]) — 2 bars only.
						// Intraday gap: draw all 3 bars.
						StartBar		= CurrentBar - 3,
						ConfirmBar		= prevSessionBreak ? CurrentBar - 2 : CurrentBar - 1,
						CurrentTop		= topBound,
						CurrentBottom	= High[3],
						IsBullish		= true
					});
				}

				// Bearish gap: confirming bar's high is entirely below 1st bar's low.
				// Tighten the bottom boundary with bar[2]'s high only when it is also
				// safely below bar[3]'s low — avoids inverting the zone when bar[2]
				// has a wick that pokes all the way back up to bar[3].
				if (High[1] < Low[3] && Low[2] < Low[3])
				{
					double botBound = (High[2] < Low[3]) ? Math.Max(High[1], High[2]) : High[1];
					activeGaps.Add(new GapInfo
					{
						StartBar		= CurrentBar - 3,
						ConfirmBar		= prevSessionBreak ? CurrentBar - 2 : CurrentBar - 1,
						CurrentTop		= Low[3],
						CurrentBottom	= botBound,
						IsBullish		= false
					});
				}
			}

			// Shrink and expire existing gaps
			for (int i = activeGaps.Count - 1; i >= 0; i--)
			{
				var gap = activeGaps[i];

				// Expire after max bars
				if (CurrentBar - gap.ConfirmBar > GapMaxBars)
				{
					activeGaps.RemoveAt(i);
					continue;
				}

				// Only shrink with bars AFTER the gap formed
				if (CurrentBar <= gap.ConfirmBar)
					continue;

				// Shrink gap in real time as price enters the zone
				if (gap.IsBullish)
				{
					if (Low[0] < gap.CurrentTop)
						gap.CurrentTop = Low[0];
				}
				else
				{
					if (High[0] > gap.CurrentBottom)
						gap.CurrentBottom = High[0];
				}

				// Fully filled
				if (gap.CurrentTop <= gap.CurrentBottom)
					activeGaps.RemoveAt(i);
			}
		}
		#endregion

		#region Bar pattern detection
		private void DetectBarPatterns()
		{
			if (!IsFirstTickOfBar || CurrentBar < 3)
				return;

			// --- Inside bar chain: bar[1] fits inside bar[2] ---
			bool bar1InsideBar2 = High[1] <= High[2] && Low[2] <= Low[1];

			if (bar1InsideBar2)
			{
				string prevLabel;
				if (barPatternLabels.TryGetValue(CurrentBar - 2, out prevLabel)
					&& !prevLabel.Contains("o"))
				{
					// Extend consecutive inside bar chain: ib -> ii -> iii -> ...
					// Remove all prior chain labels; only the latest bar keeps the full label
					barPatternLabels.Remove(CurrentBar - 2);

					if (prevLabel == "ib")
						barPatternLabels[CurrentBar - 1] = "ii";
					else
						barPatternLabels[CurrentBar - 1] = prevLabel + "i";
				}
				else
				{
					barPatternLabels[CurrentBar - 1] = ShowIBPattern ? "ib" : "i";
				}
			}

			// --- IOI: bar[3] inside bar[2], bar[1] inside bar[2], bar[2] NOT inside bar[3] ---
			if (CurrentBar >= 4)
			{
				bool bar3InsideBar2 = High[3] <= High[2] && Low[3] >= Low[2];
				bool bar2InsideBar3 = High[2] <= High[3] && Low[2] >= Low[3];

				if (bar3InsideBar2 && bar1InsideBar2 && !bar2InsideBar3)
				{
					barPatternLabels[CurrentBar - 2] = "ioi";
					// Remove ib labels from bars that are part of the IOI
					barPatternLabels.Remove(CurrentBar - 1);
					barPatternLabels.Remove(CurrentBar - 3);
				}
			}

			// Prune old entries beyond PatternMaxBars
			if (barPatternLabels.Count > 0)
			{
				int threshold = CurrentBar - PatternMaxBars;
				if (threshold > 0)
				{
					var keysToRemove = new List<int>();
					foreach (var key in barPatternLabels.Keys)
						if (key < threshold)
							keysToRemove.Add(key);
					foreach (var key in keysToRemove)
						barPatternLabels.Remove(key);
				}
			}
		}
		#endregion

		#region SharpDX rendering
		public override void OnRenderTargetChanged()
		{
			DisposeDxResources();

			if (RenderTarget == null)
				return;

			// ATR outline resources
			if (EnableAtrOutline && AtrOutlineColor is SolidColorBrush atrScb)
			{
				var c = atrScb.Color;
				dxAtrBrush = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget,
					new Color4(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f));

				dxAtrStrokeStyle = new SharpDX.Direct2D1.StrokeStyle(Core.Globals.D2DFactory,
					new SharpDX.Direct2D1.StrokeStyleProperties { DashStyle = ConvertDash(AtrOutlineDashStyle) });
			}

			// Gap fill resources
			if (EnableGaps)
			{
				float opacity = GapOpacity / 100f;

				if (BullGapColor is SolidColorBrush bgScb)
				{
					var c = bgScb.Color;
					dxBullGapBrush = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget,
						new Color4(c.R / 255f, c.G / 255f, c.B / 255f, opacity));
				}

				if (BearGapColor is SolidColorBrush brScb)
				{
					var c = brScb.Color;
					dxBearGapBrush = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget,
						new Color4(c.R / 255f, c.G / 255f, c.B / 255f, opacity));
				}
			}

			// Bar pattern text resources
			if (EnableBarPatterns && PatternTextColor is SolidColorBrush ptScb)
			{
				var c = ptScb.Color;
				dxPatternBrush = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget,
					new Color4(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f));

				float scaledSize = PatternFontSize * 96f / 72f;
				dxPatternTextFormat = new SharpDX.DirectWrite.TextFormat(
					Core.Globals.DirectWriteFactory,
					PatternFontFamily ?? "Arial",
					PatternTextBold ? SharpDX.DirectWrite.FontWeight.Bold : SharpDX.DirectWrite.FontWeight.Normal,
					SharpDX.DirectWrite.FontStyle.Normal,
					SharpDX.DirectWrite.FontStretch.Normal,
					scaledSize);
			}
		}

		private void DisposeDxResources()
		{
			if (dxAtrBrush          != null) { dxAtrBrush.Dispose();          dxAtrBrush          = null; }
			if (dxAtrStrokeStyle    != null) { dxAtrStrokeStyle.Dispose();    dxAtrStrokeStyle    = null; }
			if (dxBullGapBrush      != null) { dxBullGapBrush.Dispose();      dxBullGapBrush      = null; }
			if (dxBearGapBrush      != null) { dxBearGapBrush.Dispose();      dxBearGapBrush      = null; }
			if (dxPatternBrush      != null) { dxPatternBrush.Dispose();      dxPatternBrush      = null; }
			if (dxPatternTextFormat != null) { dxPatternTextFormat.Dispose(); dxPatternTextFormat = null; }
		}

		private static SharpDX.Direct2D1.DashStyle ConvertDash(DashStyleHelper h)
		{
			switch (h)
			{
				case DashStyleHelper.Dash:       return SharpDX.Direct2D1.DashStyle.Dash;
				case DashStyleHelper.DashDot:    return SharpDX.Direct2D1.DashStyle.DashDot;
				case DashStyleHelper.DashDotDot: return SharpDX.Direct2D1.DashStyle.DashDotDot;
				case DashStyleHelper.Dot:        return SharpDX.Direct2D1.DashStyle.Dot;
				default:                         return SharpDX.Direct2D1.DashStyle.Solid;
			}
		}

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			base.OnRender(chartControl, chartScale);

			if (chartControl == null || chartScale == null || RenderTarget == null)
				return;

			// ATR outlines render behind gaps
			if (EnableAtrOutline)
				RenderAtrOutlines(chartControl, chartScale);

			// Gaps render last (in front of bars and ATR outlines)
			if (EnableGaps)
				RenderGaps(chartControl, chartScale);

			// Bar pattern labels
			if (EnableBarPatterns)
				RenderBarPatterns(chartControl, chartScale);
		}

		private void RenderAtrOutlines(ChartControl chartControl, ChartScale chartScale)
		{
			if (dxAtrBrush == null || cachedATR == null)
				return;

			int from = ChartBars.FromIndex;
			int to   = ChartBars.ToIndex;

			for (int idx = from; idx <= to; idx++)
			{
				if (idx < AtrOutlinePeriod)
					continue;

				double range  = High.GetValueAt(idx) - Low.GetValueAt(idx);
				double atrVal = cachedATR.Value.GetValueAt(idx);

				if (atrVal <= 0 || range < AtrOutlineMultiplier * atrVal)
					continue;

				double bodyTop = Math.Max(Open.GetValueAt(idx), Close.GetValueAt(idx));
				double bodyBot = Math.Min(Open.GetValueAt(idx), Close.GetValueAt(idx));

				// Give doji bars a minimum visible height
				if (bodyTop == bodyBot)
				{
					bodyTop += TickSize;
					bodyBot -= TickSize;
				}

				bool isBull = Close.GetValueAt(idx) > Open.GetValueAt(idx);

				float x    = chartControl.GetXByBarIndex(ChartBars, idx);
				float hw   = (float)chartControl.BarWidth;

				if (isBull)
				{
					float yHigh = chartScale.GetYByValue(High.GetValueAt(idx));
					RenderTarget.DrawLine(new Vector2(x - hw, yHigh), new Vector2(x + hw, yHigh), dxAtrBrush, AtrOutlineWidth, dxAtrStrokeStyle);
				}
				else
				{
					float yLow = chartScale.GetYByValue(Low.GetValueAt(idx));
					RenderTarget.DrawLine(new Vector2(x - hw, yLow), new Vector2(x + hw, yLow), dxAtrBrush, AtrOutlineWidth, dxAtrStrokeStyle);
				}
			}
		}

		private void RenderGaps(ChartControl chartControl, ChartScale chartScale)
		{
			if (activeGaps == null || activeGaps.Count == 0)
				return;

			int from = ChartBars.FromIndex;
			int to   = ChartBars.ToIndex;

			for (int i = 0; i < activeGaps.Count; i++)
			{
				var gap = activeGaps[i];

				// Skip gaps entirely outside the visible range
				if (gap.ConfirmBar < from || gap.StartBar > to)
					continue;

				if (gap.CurrentTop <= gap.CurrentBottom)
					continue;

			// Draw from the bridge bar (StartBar+1) to the confirming bar (ConfirmBar).
			// This is 2 bars wide — the bridge bar where price jumped the gap and
			// the confirming bar — without including the pre-gap bar or extending
			// across the whole chart.
			int drawFrom = Math.Max(gap.StartBar, from);
			int drawTo   = Math.Min(gap.ConfirmBar, to);

				float xL  = chartControl.GetXByBarIndex(ChartBars, drawFrom) - (float)chartControl.BarWidth;
				float xR  = chartControl.GetXByBarIndex(ChartBars, drawTo)   + (float)chartControl.BarWidth;
				float yT  = chartScale.GetYByValue(gap.CurrentTop);
				float yB  = chartScale.GetYByValue(gap.CurrentBottom);

				var brush = gap.IsBullish ? dxBullGapBrush : dxBearGapBrush;
				if (brush != null)
					RenderTarget.FillRectangle(new RectangleF(xL, yT, xR - xL, yB - yT), brush);
			}
		}

		private void RenderBarPatterns(ChartControl chartControl, ChartScale chartScale)
		{
			if (dxPatternBrush == null || dxPatternTextFormat == null || barPatternLabels == null || barPatternLabels.Count == 0)
				return;

			int from = ChartBars.FromIndex;
			int to   = ChartBars.ToIndex;

			for (int idx = from; idx <= to; idx++)
			{
				string label;
				if (!barPatternLabels.TryGetValue(idx, out label))
					continue;

				if (label == "i")
					continue;

				if (!ShowIBPattern && label == "ib")
					continue;

				float x    = chartControl.GetXByBarIndex(ChartBars, idx);
				float yLow = chartScale.GetYByValue(Low.GetValueAt(idx));

				using (var textLayout = new SharpDX.DirectWrite.TextLayout(
					Core.Globals.DirectWriteFactory,
					label,
					dxPatternTextFormat,
					200f,
					50f))
				{
					float tw = textLayout.Metrics.Width;
					RenderTarget.DrawTextLayout(
						new Vector2(x - tw / 2f, yLow + PatternYOffset),
						textLayout,
						dxPatternBrush);
				}
			}
		}
		#endregion

		#region Properties

		// ═══════════════════════════════════════════════
		// 1. Bar Coloring
		// ═══════════════════════════════════════════════

		[Display(Name = "Enable Bar Coloring", Order = 0, GroupName = "1. Bar Coloring")]
		public bool EnableBarColoring { get; set; }

		[Display(Name = "Division Mode", Description = "Split body ratio into thirds or fourths", Order = 1, GroupName = "1. Bar Coloring")]
		public BarDivisionMode DivisionMode { get; set; }

		[XmlIgnore]
		[Display(Name = "Bull Weak", Description = "Color for bull bars in the lowest ratio bucket", Order = 2, GroupName = "1. Bar Coloring")]
		public Brush BullWeakColor { get; set; }

		[Browsable(false)]
		public string BullWeakColorSerialize
		{
			get { return Serialize.BrushToString(BullWeakColor); }
			set { BullWeakColor = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Bull Strong", Description = "Color for bull bars in the highest ratio bucket", Order = 3, GroupName = "1. Bar Coloring")]
		public Brush BullStrongColor { get; set; }

		[Browsable(false)]
		public string BullStrongColorSerialize
		{
			get { return Serialize.BrushToString(BullStrongColor); }
			set { BullStrongColor = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Bear Weak", Description = "Color for bear bars in the lowest ratio bucket", Order = 4, GroupName = "1. Bar Coloring")]
		public Brush BearWeakColor { get; set; }

		[Browsable(false)]
		public string BearWeakColorSerialize
		{
			get { return Serialize.BrushToString(BearWeakColor); }
			set { BearWeakColor = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Bear Strong", Description = "Color for bear bars in the highest ratio bucket", Order = 5, GroupName = "1. Bar Coloring")]
		public Brush BearStrongColor { get; set; }

		[Browsable(false)]
		public string BearStrongColorSerialize
		{
			get { return Serialize.BrushToString(BearStrongColor); }
			set { BearStrongColor = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Doji Color", Description = "Color when Close == Open", Order = 6, GroupName = "1. Bar Coloring")]
		public Brush DojiColor { get; set; }

		[Browsable(false)]
		public string DojiColorSerialize
		{
			get { return Serialize.BrushToString(DojiColor); }
			set { DojiColor = Serialize.StringToBrush(value); }
		}

		[Display(Name = "Color Candle Outline", Description = "Also apply the color to the candle outline", Order = 7, GroupName = "1. Bar Coloring")]
		public bool ColorBarOutline { get; set; }

		// ═══════════════════════════════════════════════
		// 2. ATR Outline
		// ═══════════════════════════════════════════════

		[Display(Name = "Enable ATR Outline", Order = 0, GroupName = "2. ATR Outline")]
		public bool EnableAtrOutline { get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "ATR Period", Order = 1, GroupName = "2. ATR Outline")]
		public int AtrOutlinePeriod { get; set; }

		[NinjaScriptProperty]
		[Range(0.01, double.MaxValue)]
		[Display(Name = "ATR Multiplier", Description = "Bar range >= ATR x this value triggers the outline", Order = 2, GroupName = "2. ATR Outline")]
		public double AtrOutlineMultiplier { get; set; }

		[XmlIgnore]
		[Display(Name = "Outline Color", Order = 3, GroupName = "2. ATR Outline")]
		public Brush AtrOutlineColor { get; set; }

		[Browsable(false)]
		public string AtrOutlineColorSerialize
		{
			get { return Serialize.BrushToString(AtrOutlineColor); }
			set { AtrOutlineColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "Outline Width", Order = 4, GroupName = "2. ATR Outline")]
		public int AtrOutlineWidth { get; set; }

		[Display(Name = "Outline Style", Order = 5, GroupName = "2. ATR Outline")]
		public DashStyleHelper AtrOutlineDashStyle { get; set; }

		// ═══════════════════════════════════════════════
		// 3. Gap Detection
		// ═══════════════════════════════════════════════

		[Display(Name = "Enable Gap Detection", Order = 0, GroupName = "3. Gap Detection")]
		public bool EnableGaps { get; set; }

		[XmlIgnore]
		[Display(Name = "Bull Gap Color", Order = 1, GroupName = "3. Gap Detection")]
		public Brush BullGapColor { get; set; }

		[Browsable(false)]
		public string BullGapColorSerialize
		{
			get { return Serialize.BrushToString(BullGapColor); }
			set { BullGapColor = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Bear Gap Color", Order = 2, GroupName = "3. Gap Detection")]
		public Brush BearGapColor { get; set; }

		[Browsable(false)]
		public string BearGapColorSerialize
		{
			get { return Serialize.BrushToString(BearGapColor); }
			set { BearGapColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 100)]
		[Display(Name = "Gap Opacity %", Description = "Transparency of gap rectangles (1–100)", Order = 3, GroupName = "3. Gap Detection")]
		public int GapOpacity { get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "Gap Max Bars", Description = "Remove gap after this many bars if still open", Order = 4, GroupName = "3. Gap Detection")]
		public int GapMaxBars { get; set; }

		// ═══════════════════════════════════════════════
		// 4. Bar Patterns (Inside Bars & IOI)
		// ═══════════════════════════════════════════════

		[Display(Name = "Enable Bar Patterns", Description = "Detect and label inside bars (ii, iii…) and IOI patterns", Order = 0, GroupName = "4. Bar Patterns")]
		public bool EnableBarPatterns { get; set; }

		[Display(Name = "Show IB Pattern", Description = "Show inside bar chain labels such as ib, ii, and iii", Order = 1, GroupName = "4. Bar Patterns")]
		public bool ShowIBPattern { get; set; }

		[XmlIgnore]
		[Display(Name = "Text Color", Order = 2, GroupName = "4. Bar Patterns")]
		public Brush PatternTextColor { get; set; }

		[Browsable(false)]
		public string PatternTextColorSerialize
		{
			get { return Serialize.BrushToString(PatternTextColor); }
			set { PatternTextColor = Serialize.StringToBrush(value); }
		}

		[Display(Name = "Font Family", Order = 3, GroupName = "4. Bar Patterns")]
		public string PatternFontFamily { get; set; }

		[Range(6, 72)]
		[Display(Name = "Font Size", Order = 4, GroupName = "4. Bar Patterns")]
		public float PatternFontSize { get; set; }

		[Display(Name = "Bold", Order = 5, GroupName = "4. Bar Patterns")]
		public bool PatternTextBold { get; set; }

		[Range(-200, 200)]
		[Display(Name = "Y Offset (px)", Description = "Pixel offset below bar low (positive = further below)", Order = 6, GroupName = "4. Bar Patterns")]
		public int PatternYOffset { get; set; }

		[Range(1, int.MaxValue)]
		[Display(Name = "Max Bars", Description = "Only label patterns within this many recent bars", Order = 7, GroupName = "4. Bar Patterns")]
		public int PatternMaxBars { get; set; }

		// ═══════════════════════════════════════════════
		// 5. Midpoint Marks — moved to EvansFloatingBody
		// ═══════════════════════════════════════════════

		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.EvansPriceActionColor[] cacheEvansPriceActionColor;
		public Evan.EvansPriceActionColor EvansPriceActionColor(int atrOutlinePeriod, double atrOutlineMultiplier, int gapMaxBars)
		{
			return EvansPriceActionColor(Input, atrOutlinePeriod, atrOutlineMultiplier, gapMaxBars);
		}

		public Evan.EvansPriceActionColor EvansPriceActionColor(ISeries<double> input, int atrOutlinePeriod, double atrOutlineMultiplier, int gapMaxBars)
		{
			if (cacheEvansPriceActionColor != null)
				for (int idx = 0; idx < cacheEvansPriceActionColor.Length; idx++)
					if (cacheEvansPriceActionColor[idx] != null && cacheEvansPriceActionColor[idx].AtrOutlinePeriod == atrOutlinePeriod && cacheEvansPriceActionColor[idx].AtrOutlineMultiplier == atrOutlineMultiplier && cacheEvansPriceActionColor[idx].GapMaxBars == gapMaxBars && cacheEvansPriceActionColor[idx].EqualsInput(input))
						return cacheEvansPriceActionColor[idx];
			return CacheIndicator<Evan.EvansPriceActionColor>(new Evan.EvansPriceActionColor(){ AtrOutlinePeriod = atrOutlinePeriod, AtrOutlineMultiplier = atrOutlineMultiplier, GapMaxBars = gapMaxBars }, input, ref cacheEvansPriceActionColor);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.EvansPriceActionColor EvansPriceActionColor(int atrOutlinePeriod, double atrOutlineMultiplier, int gapMaxBars)
		{
			return indicator.EvansPriceActionColor(Input, atrOutlinePeriod, atrOutlineMultiplier, gapMaxBars);
		}

		public Indicators.Evan.EvansPriceActionColor EvansPriceActionColor(ISeries<double> input , int atrOutlinePeriod, double atrOutlineMultiplier, int gapMaxBars)
		{
			return indicator.EvansPriceActionColor(input, atrOutlinePeriod, atrOutlineMultiplier, gapMaxBars);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.EvansPriceActionColor EvansPriceActionColor(int atrOutlinePeriod, double atrOutlineMultiplier, int gapMaxBars)
		{
			return indicator.EvansPriceActionColor(Input, atrOutlinePeriod, atrOutlineMultiplier, gapMaxBars);
		}

		public Indicators.Evan.EvansPriceActionColor EvansPriceActionColor(ISeries<double> input , int atrOutlinePeriod, double atrOutlineMultiplier, int gapMaxBars)
		{
			return indicator.EvansPriceActionColor(input, atrOutlinePeriod, atrOutlineMultiplier, gapMaxBars);
		}
	}
}

#endregion
