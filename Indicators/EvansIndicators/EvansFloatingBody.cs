#region Using declarations
using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.NinjaScript;
#endregion

namespace NinjaTrader.NinjaScript.Indicators.Evan
{
	public enum FloatingBodyDivision
	{
		Quarters,   // body = 25 % to 75 % of High-Low range
		Thirds      // body = 33 % to 67 % of High-Low range
	}

	/// <summary>
	/// Renders candles whose body always spans a fixed fraction of the bar's
	/// High-Low range (25-75 % or 33-67 %).  Wicks connect the body to the
	/// actual high / low.  Bull / bear direction colours the body; the original
	/// NinjaTrader bar rendering is suppressed so only these candles are visible.
	/// </summary>
	public class EvansFloatingBody : Indicator
	{
		#region DX resources
		private SharpDX.Direct2D1.SolidColorBrush	dxUpBrush;
		private SharpDX.Direct2D1.SolidColorBrush	dxDownBrush;
		private SharpDX.Direct2D1.SolidColorBrush	dxOutlineUpBrush;
		private SharpDX.Direct2D1.SolidColorBrush	dxOutlineDownBrush;
		private SharpDX.Direct2D1.SolidColorBrush	dxWickBrush;
		private SharpDX.Direct2D1.StrokeStyle		dxWickStrokeStyle;
		private SharpDX.Direct2D1.StrokeStyle		dxOutlineStrokeStyle;
		// Quarter marks + current price
		private SharpDX.Direct2D1.SolidColorBrush	dxMidMarkBrush;
		private SharpDX.Direct2D1.StrokeStyle		dxMidMarkStrokeStyle;
		private SharpDX.Direct2D1.SolidColorBrush	dxCurrentPriceBrush;
		private SharpDX.Direct2D1.StrokeStyle		dxCurrentPriceStrokeStyle;
		// Bar extensions
		private SharpDX.Direct2D1.SolidColorBrush	dxExtBrush;
		private SharpDX.Direct2D1.StrokeStyle		dxExtStrokeStyle;
		#endregion

		#region State
		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description				= "Floating body candle style — body spans a fixed fraction of the bar's range";
				Name					= "EvansFloatingBody";
				Calculate				= Calculate.OnPriceChange;
				IsOverlay				= true;
				DrawOnPricePanel		= true;
				DisplayInDataBox		= false;
				PaintPriceMarkers		= false;
				IsAutoScale				= false;
				ZOrder					= -2;	// render behind other overlays

				Division				= FloatingBodyDivision.Quarters;
				BarWidthPx				= 0;	// 0 = match chart bar width

				UpColor					= Brushes.White;
				DownColor				= Brushes.Black;
				UseCloseVs50Color			= false;
				OutlineMatchesBody			= true;
				OutlineColor			= Brushes.DimGray;
				OutlineWidth			= 1;
				OutlineDashStyle		= DashStyleHelper.Solid;
				WickMatchesBody			= true;
				WickColor				= Brushes.DimGray;
				WickWidth				= 1;
				WickDashStyle			= DashStyleHelper.Solid;
				HideOriginalBars		= true;

				// --- 5. Quarter Marks ---
				EnableMidpointMarks		= false;
				EnableMidMark25			= false;
				EnableMidMark50			= true;
				EnableMidMark75			= false;
				MidMarkColor			= Brushes.White;
				MidMarkWidth			= 1;
				MidMarkDashStyle		= DashStyleHelper.Solid;
				MidMarkMaxBars			= 200;
				MidMarkHalfTimeGate		= true;

				// --- 6. Current Price ---
				EnableCurrentPrice		= false;
				CurrentPriceColor		= Brushes.Yellow;
				CurrentPriceWidth		= 2;
				CurrentPriceDashStyle	= DashStyleHelper.Solid;

				// --- 7. Bar Extensions ---
				EnableBarExtensions		= false;
				ExtLineColor			= Brushes.DodgerBlue;
				ExtLineWidth			= 1;
				ExtLineDashStyle		= DashStyleHelper.Dash;
			}
		}

		public override string DisplayName => State == State.SetDefaults ? Name : string.Empty;
		public override string ToString() => Name;
		#endregion

		#region OnBarUpdate
		protected override void OnBarUpdate()
		{
			if (!HideOriginalBars)
				return;

			// Make the original bars invisible so only the floating body is shown.
			var transparent = System.Windows.Media.Brushes.Transparent;
			BarBrushes[0]         = transparent;
			CandleOutlineBrushes[0] = transparent;
		}
		#endregion

		#region DX resource management
		public override void OnRenderTargetChanged()
		{
			DisposeDx();
			if (RenderTarget == null)
				return;

			dxUpBrush   = ToDx(UpColor);
			dxDownBrush = ToDx(DownColor);

			if (OutlineMatchesBody)
			{
				dxOutlineUpBrush   = ToDx(UpColor);
				dxOutlineDownBrush = ToDx(DownColor);
			}
			else
			{
				dxOutlineUpBrush   = ToDx(OutlineColor);
				dxOutlineDownBrush = ToDx(OutlineColor);
			}

			dxWickBrush = WickMatchesBody ? null : ToDx(WickColor);

			dxOutlineStrokeStyle = new SharpDX.Direct2D1.StrokeStyle(NinjaTrader.Core.Globals.D2DFactory,
				new SharpDX.Direct2D1.StrokeStyleProperties { DashStyle = ConvertDash(OutlineDashStyle) });
			dxWickStrokeStyle = new SharpDX.Direct2D1.StrokeStyle(NinjaTrader.Core.Globals.D2DFactory,
				new SharpDX.Direct2D1.StrokeStyleProperties { DashStyle = ConvertDash(WickDashStyle) });

			// Quarter mark resources
			if (EnableMidpointMarks && MidMarkColor is SolidColorBrush mmScb)
			{
				var mc = mmScb.Color;
				dxMidMarkBrush = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget,
					new SharpDX.Color4(mc.R / 255f, mc.G / 255f, mc.B / 255f, mc.A / 255f));
				dxMidMarkStrokeStyle = new SharpDX.Direct2D1.StrokeStyle(NinjaTrader.Core.Globals.D2DFactory,
					new SharpDX.Direct2D1.StrokeStyleProperties { DashStyle = ConvertDash(MidMarkDashStyle) });
			}

			// Current price marker resources
			if (EnableCurrentPrice && CurrentPriceColor is SolidColorBrush cpScb)
			{
				var cc = cpScb.Color;
				dxCurrentPriceBrush = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget,
					new SharpDX.Color4(cc.R / 255f, cc.G / 255f, cc.B / 255f, cc.A / 255f));
				dxCurrentPriceStrokeStyle = new SharpDX.Direct2D1.StrokeStyle(NinjaTrader.Core.Globals.D2DFactory,
					new SharpDX.Direct2D1.StrokeStyleProperties { DashStyle = ConvertDash(CurrentPriceDashStyle) });
			}

			// Bar extension resources
			if (EnableBarExtensions && ExtLineColor is SolidColorBrush extScb)
			{
				var ec = extScb.Color;
				dxExtBrush = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget,
					new SharpDX.Color4(ec.R / 255f, ec.G / 255f, ec.B / 255f, ec.A / 255f));
				dxExtStrokeStyle = new SharpDX.Direct2D1.StrokeStyle(NinjaTrader.Core.Globals.D2DFactory,
					new SharpDX.Direct2D1.StrokeStyleProperties { DashStyle = ConvertDash(ExtLineDashStyle) });
			}
		}

		private void DisposeDx()
		{
			Dispose(ref dxUpBrush);
			Dispose(ref dxDownBrush);
			Dispose(ref dxOutlineUpBrush);
			Dispose(ref dxOutlineDownBrush);
			Dispose(ref dxWickBrush);
			DisposeDxStrokeStyle(ref dxWickStrokeStyle);
			DisposeDxStrokeStyle(ref dxOutlineStrokeStyle);
			Dispose(ref dxMidMarkBrush);
			DisposeDxStrokeStyle(ref dxMidMarkStrokeStyle);
			Dispose(ref dxCurrentPriceBrush);
			DisposeDxStrokeStyle(ref dxCurrentPriceStrokeStyle);
			Dispose(ref dxExtBrush);
			DisposeDxStrokeStyle(ref dxExtStrokeStyle);
		}

		private SharpDX.Direct2D1.SolidColorBrush ToDx(Brush brush)
		{
			var c = brush is SolidColorBrush scb ? scb.Color : Colors.White;
			return new SharpDX.Direct2D1.SolidColorBrush(RenderTarget,
				new SharpDX.Color4(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f));
		}

		private static void Dispose<T>(ref T res) where T : class, IDisposable
		{
			if (res != null) { res.Dispose(); res = null; }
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

		private void DisposeDxStrokeStyle(ref SharpDX.Direct2D1.StrokeStyle s) { if (s != null) { s.Dispose(); s = null; } }

		private double GetBarPeriodSeconds()
		{
			switch (BarsPeriod.BarsPeriodType)
			{
				case BarsPeriodType.Minute: return BarsPeriod.Value * 60.0;
				case BarsPeriodType.Second: return (double)BarsPeriod.Value;
				default:                   return 0.0;
			}
		}
		#endregion

		#region Rendering
		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			base.OnRender(chartControl, chartScale);

			if (chartControl == null || chartScale == null || RenderTarget == null)
				return;
			if (dxUpBrush == null)
				return;

			double lowPct  = Division == FloatingBodyDivision.Quarters ? 0.25 : 1.0 / 3.0;
			double highPct = Division == FloatingBodyDivision.Quarters ? 0.75 : 2.0 / 3.0;

			int from = ChartBars.FromIndex;
			int to   = ChartBars.ToIndex;

			for (int idx = from; idx <= to; idx++)
			{
				double highVal  = High.GetValueAt(idx);
				double lowVal   = Low.GetValueAt(idx);
				double openVal  = Open.GetValueAt(idx);
				double closeVal = Close.GetValueAt(idx);
				double range    = highVal - lowVal;

				bool isBull = UseCloseVs50Color
					? (range > 0 ? closeVal >= (lowVal + range * 0.5) : closeVal >= openVal)
					: closeVal >= openVal;

				float x  = chartControl.GetXByBarIndex(ChartBars, idx);
				float hw = BarWidthPx > 0 ? BarWidthPx * 0.5f : (float)chartControl.BarWidth;

				float yHigh = chartScale.GetYByValue(highVal);
				float yLow  = chartScale.GetYByValue(lowVal);

				if (range <= 0)
					continue;

				// Floating body Y coordinates (screen Y: smaller = higher price)
				float yBodyTop    = chartScale.GetYByValue(lowVal + range * highPct);
				float yBodyBottom = chartScale.GetYByValue(lowVal + range * lowPct);

				SharpDX.Direct2D1.SolidColorBrush fillBrush    = isBull ? dxUpBrush    : dxDownBrush;
				SharpDX.Direct2D1.SolidColorBrush outlineBrush = isBull ? dxOutlineUpBrush : dxOutlineDownBrush;
				SharpDX.Direct2D1.SolidColorBrush wickBrush    = WickMatchesBody ? fillBrush : dxWickBrush;

				// Body fill
				var rect = new SharpDX.RectangleF(x - hw + 0.5f, yBodyTop, hw * 2f - 1f, yBodyBottom - yBodyTop);
				RenderTarget.FillRectangle(rect, fillBrush);
				RenderTarget.DrawRectangle(rect, outlineBrush, OutlineWidth, dxOutlineStrokeStyle);

				// High wick: actual high → body top
				RenderTarget.DrawLine(new SharpDX.Vector2(x, yHigh), new SharpDX.Vector2(x, yBodyTop),
					wickBrush, WickWidth, dxWickStrokeStyle);

				// Low wick: body bottom → actual low
				RenderTarget.DrawLine(new SharpDX.Vector2(x, yBodyBottom), new SharpDX.Vector2(x, yLow),
					wickBrush, WickWidth, dxWickStrokeStyle);
			}

			if (EnableMidpointMarks)
				RenderMidpointMarks(chartControl, chartScale);

			if (EnableCurrentPrice)
				RenderCurrentPrice(chartControl, chartScale);

			if (EnableBarExtensions)
				RenderBarExtensions(chartControl, chartScale);
		}

		private void RenderMidpointMarks(ChartControl chartControl, ChartScale chartScale)
		{
			if (dxMidMarkBrush == null)
				return;

			bool draw25 = EnableMidMark25;
			bool draw50 = EnableMidMark50;
			bool draw75 = EnableMidMark75;

			if (!draw25 && !draw50 && !draw75)
				return;

			int    from          = ChartBars.FromIndex;
			int    to            = ChartBars.ToIndex;
			int    minBar        = CurrentBar - MidMarkMaxBars;
			double periodSeconds = GetBarPeriodSeconds();

			for (int idx = from; idx <= to; idx++)
			{
				if (idx < minBar)
					continue;

				if (idx == CurrentBar && MidMarkHalfTimeGate && periodSeconds > 0)
				{
					double secondsElapsed = DateTime.Now.TimeOfDay.TotalSeconds % periodSeconds;
					if (secondsElapsed < periodSeconds * 0.5)
						continue;
				}

				double high  = High.GetValueAt(idx);
				double low   = Low.GetValueAt(idx);
				double range = high - low;
				if (range <= 0) continue;

				float x  = chartControl.GetXByBarIndex(ChartBars, idx);
				float hw = BarWidthPx > 0 ? BarWidthPx * 0.5f : (float)chartControl.BarWidth;

				if (draw25)
				{
					float y25 = chartScale.GetYByValue(low + range * 0.25);
					RenderTarget.DrawLine(new SharpDX.Vector2(x - hw, y25), new SharpDX.Vector2(x + hw, y25),
						dxMidMarkBrush, MidMarkWidth, dxMidMarkStrokeStyle);
				}

				if (draw50)
				{
					float y50 = chartScale.GetYByValue(low + range * 0.50);
					RenderTarget.DrawLine(new SharpDX.Vector2(x - hw, y50), new SharpDX.Vector2(x + hw, y50),
						dxMidMarkBrush, MidMarkWidth, dxMidMarkStrokeStyle);
				}

				if (draw75)
				{
					float y75 = chartScale.GetYByValue(low + range * 0.75);
					RenderTarget.DrawLine(new SharpDX.Vector2(x - hw, y75), new SharpDX.Vector2(x + hw, y75),
						dxMidMarkBrush, MidMarkWidth, dxMidMarkStrokeStyle);
				}
			}
		}

		private void RenderCurrentPrice(ChartControl chartControl, ChartScale chartScale)
		{
			if (dxCurrentPriceBrush == null || CurrentBar < 0)
				return;

			// Only draw on the current (live) bar
			int idx = CurrentBar;
			if (idx < ChartBars.FromIndex || idx > ChartBars.ToIndex)
				return;

			double price = Close.GetValueAt(idx);
			float  y     = chartScale.GetYByValue(price);
			float  x     = chartControl.GetXByBarIndex(ChartBars, idx);
			float  hw    = BarWidthPx > 0 ? BarWidthPx * 0.5f : (float)chartControl.BarWidth;

			RenderTarget.DrawLine(
				new SharpDX.Vector2(x - hw, y),
				new SharpDX.Vector2(x + hw, y),
				dxCurrentPriceBrush, CurrentPriceWidth, dxCurrentPriceStrokeStyle);
		}

		private void RenderBarExtensions(ChartControl chartControl, ChartScale chartScale)
		{
			if (dxExtBrush == null) return;
			if (CurrentBar < 1)    return;

			int prevIdx = CurrentBar - 1;
			int currIdx = CurrentBar;

			// Need at least the previous bar on screen
			if (prevIdx > ChartBars.ToIndex) return;

			double highVal = High.GetValueAt(prevIdx);
			double lowVal  = Low.GetValueAt(prevIdx);
			double range   = highVal - lowVal;
			if (range <= 0) return;

			float xPrev = chartControl.GetXByBarIndex(ChartBars, prevIdx);
			float xCurr = chartControl.GetXByBarIndex(ChartBars, currIdx);

			// Only the 50% midpoint of the stacked extension bar above and below
			float yAbove = chartScale.GetYByValue(highVal + range * 0.5);
			RenderTarget.DrawLine(
				new SharpDX.Vector2(xPrev, yAbove),
				new SharpDX.Vector2(xCurr, yAbove),
				dxExtBrush, ExtLineWidth, dxExtStrokeStyle);

			float yBelow = chartScale.GetYByValue(lowVal - range * 0.5);
			RenderTarget.DrawLine(
				new SharpDX.Vector2(xPrev, yBelow),
				new SharpDX.Vector2(xCurr, yBelow),
				dxExtBrush, ExtLineWidth, dxExtStrokeStyle);
		}
		#endregion

		#region Properties

		// ═══════════════════════════════
		// 1. Body
		// ═══════════════════════════════

		[Display(Name = "Body Division",
			Description = "Quarters: body spans 25%-75% of bar range.  Thirds: body spans 33%-67%.",
			Order = 0, GroupName = "1. Body")]
		public FloatingBodyDivision Division { get; set; }

		[Range(0, 50)]
		[Display(Name = "Bar Width (px, 0=auto)",
			Description = "Half-width of the body in pixels. 0 uses the chart's current bar width setting.",
			Order = 1, GroupName = "1. Body")]
		public int BarWidthPx { get; set; }

		[Display(Name = "Hide Original Bars",
			Description = "Makes the underlying NinjaTrader bars transparent so only the floating body is visible.",
			Order = 2, GroupName = "1. Body")]
		public bool HideOriginalBars { get; set; }

		// ═══════════════════════════════
		// 2. Colors
		// ═══════════════════════════════

		[Display(Name = "Color body by Close vs 50%",
			Description = "When enabled, body color is determined by whether close is above (Up Color) or below (Down Color) the 50% midpoint of the bar's High-Low range, instead of close vs open.",
			Order = 0, GroupName = "2. Colors")]
		public bool UseCloseVs50Color { get; set; }

		[XmlIgnore]
		[Display(Name = "Color for up bars", Order = 1, GroupName = "2. Colors")]
		public Brush UpColor { get; set; }

		[Browsable(false)]
		public string UpColorSerialize
		{
			get { return Serialize.BrushToString(UpColor); }
			set { UpColor = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Color for down bars", Order = 2, GroupName = "2. Colors")]
		public Brush DownColor { get; set; }

		[Browsable(false)]
		public string DownColorSerialize
		{
			get { return Serialize.BrushToString(DownColor); }
			set { DownColor = Serialize.StringToBrush(value); }
		}

		// ═══════════════════════════════
		// 3. Outline
		// ═══════════════════════════════

		[Display(Name = "Outline matches body color", Order = 0, GroupName = "3. Outline")]
		public bool OutlineMatchesBody { get; set; }

		[XmlIgnore]
		[Display(Name = "Outline color", Order = 1, GroupName = "3. Outline")]
		public Brush OutlineColor { get; set; }

		[Browsable(false)]
		public string OutlineColorSerialize
		{
			get { return Serialize.BrushToString(OutlineColor); }
			set { OutlineColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "Outline width", Order = 2, GroupName = "3. Outline")]
		public int OutlineWidth { get; set; }

		[Display(Name = "Outline dash style", Order = 3, GroupName = "3. Outline")]
		public DashStyleHelper OutlineDashStyle { get; set; }

		// ═══════════════════════════════
		// 4. Wicks
		// ═══════════════════════════════

		[Display(Name = "Wick matches body color", Order = 0, GroupName = "4. Wicks")]
		public bool WickMatchesBody { get; set; }

		[XmlIgnore]
		[Display(Name = "Wick color", Order = 1, GroupName = "4. Wicks")]
		public Brush WickColor { get; set; }

		[Browsable(false)]
		public string WickColorSerialize
		{
			get { return Serialize.BrushToString(WickColor); }
			set { WickColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "Wick width", Order = 2, GroupName = "4. Wicks")]
		public int WickWidth { get; set; }

		[Display(Name = "Wick dash style", Order = 3, GroupName = "4. Wicks")]
		public DashStyleHelper WickDashStyle { get; set; }

		// ═══════════════════════════════
		// 5. Quarter Marks
		// ═══════════════════════════════

		[Display(Name = "Enable Quarter Marks", Description = "Master toggle for 25/50/75% lines on each bar", Order = 0, GroupName = "5. Quarter Marks")]
		public bool EnableMidpointMarks { get; set; }

		[Display(Name = "  Show 25%", Description = "Draw a line at 25% of the bar's High-to-Low range", Order = 1, GroupName = "5. Quarter Marks")]
		public bool EnableMidMark25 { get; set; }

		[Display(Name = "  Show 50%", Description = "Draw a line at 50% (midpoint) of the bar's High-to-Low range", Order = 2, GroupName = "5. Quarter Marks")]
		public bool EnableMidMark50 { get; set; }

		[Display(Name = "  Show 75%", Description = "Draw a line at 75% of the bar's High-to-Low range", Order = 3, GroupName = "5. Quarter Marks")]
		public bool EnableMidMark75 { get; set; }

		[XmlIgnore]
		[Display(Name = "Line Color", Order = 4, GroupName = "5. Quarter Marks")]
		public Brush MidMarkColor { get; set; }

		[Browsable(false)]
		public string MidMarkColorSerialize
		{
			get { return Serialize.BrushToString(MidMarkColor); }
			set { MidMarkColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "Line Width", Order = 5, GroupName = "5. Quarter Marks")]
		public int MidMarkWidth { get; set; }

		[Display(Name = "Line Style", Order = 6, GroupName = "5. Quarter Marks")]
		public DashStyleHelper MidMarkDashStyle { get; set; }

		[Range(1, int.MaxValue)]
		[Display(Name = "Max Bars", Description = "Only draw marks within this many recent bars", Order = 7, GroupName = "5. Quarter Marks")]
		public int MidMarkMaxBars { get; set; }

		[Display(Name = "Half-Time Gate", Description = "Only show marks on the live bar after 50% of the bar period has elapsed", Order = 8, GroupName = "5. Quarter Marks")]
		public bool MidMarkHalfTimeGate { get; set; }

		// ═══════════════════════════════
		// 6. Current Price
		// ═══════════════════════════════

		[Display(Name = "Enable Current Price Line", Description = "Draw a line at the current price on the live bar", Order = 0, GroupName = "6. Current Price")]
		public bool EnableCurrentPrice { get; set; }

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "6. Current Price")]
		public Brush CurrentPriceColor { get; set; }

		[Browsable(false)]
		public string CurrentPriceColorSerialize
		{
			get { return Serialize.BrushToString(CurrentPriceColor); }
			set { CurrentPriceColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "Width", Order = 2, GroupName = "6. Current Price")]
		public int CurrentPriceWidth { get; set; }

		[Display(Name = "Style", Order = 3, GroupName = "6. Current Price")]
		public DashStyleHelper CurrentPriceDashStyle { get; set; }

		// ═══════════════════════════════
		// 7. Bar Extensions
		// ═══════════════════════════════

		[Display(Name = "Enable Bar Extensions",
			Description = "Draws extension lines above and below the last closed bar, spanning to the current forming bar. Lines mark the body/mid levels of an identical bar stacked above and below.",
			Order = 0, GroupName = "7. Bar Extensions")]
		public bool EnableBarExtensions { get; set; }

		[XmlIgnore]
		[Display(Name = "Line Color", Order = 1, GroupName = "7. Bar Extensions")]
		public Brush ExtLineColor { get; set; }

		[Browsable(false)]
		public string ExtLineColorSerialize
		{
			get { return Serialize.BrushToString(ExtLineColor); }
			set { ExtLineColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "Line Width", Order = 2, GroupName = "7. Bar Extensions")]
		public int ExtLineWidth { get; set; }

		[Display(Name = "Line Style", Order = 3, GroupName = "7. Bar Extensions")]
		public DashStyleHelper ExtLineDashStyle { get; set; }

		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.EvansFloatingBody[] cacheEvansFloatingBody;
		public Evan.EvansFloatingBody EvansFloatingBody()
		{
			return EvansFloatingBody(Input);
		}

		public Evan.EvansFloatingBody EvansFloatingBody(ISeries<double> input)
		{
			if (cacheEvansFloatingBody != null)
				for (int idx = 0; idx < cacheEvansFloatingBody.Length; idx++)
					if (cacheEvansFloatingBody[idx] != null &&  cacheEvansFloatingBody[idx].EqualsInput(input))
						return cacheEvansFloatingBody[idx];
			return CacheIndicator<Evan.EvansFloatingBody>(new Evan.EvansFloatingBody(), input, ref cacheEvansFloatingBody);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.EvansFloatingBody EvansFloatingBody()
		{
			return indicator.EvansFloatingBody(Input);
		}

		public Indicators.Evan.EvansFloatingBody EvansFloatingBody(ISeries<double> input )
		{
			return indicator.EvansFloatingBody(input);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.EvansFloatingBody EvansFloatingBody()
		{
			return indicator.EvansFloatingBody(Input);
		}

		public Indicators.Evan.EvansFloatingBody EvansFloatingBody(ISeries<double> input )
		{
			return indicator.EvansFloatingBody(input);
		}
	}
}

#endregion
