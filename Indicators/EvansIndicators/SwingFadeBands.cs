// SwingFadeBands — draws the swing-overshoot ledges from LineStudy\swing_fade_bt.py (2026-10-30). Lines only.
//
// What it draws
//   For every confirmed pivot low (PivotBars bars on each side) a buy ledge at swing low − Overshoot × ATR, starting at
//   the bar where the pivot became known (no look-ahead). Pivot highs give the mirror sell ledge above. A ledge ends on
//   the first bar that reaches it (a small tick marks that bar) or after SwingLife bars. The nearest unreached ledge on
//   each side of the last close is drawn bold.
//   Drifting (default)  the ledge on bar t uses the ATR of bar t−1, so it moves with volatility (the backtested level).
//   Flat ledges         the ledge is priced once, from the ATR of the bar before it appears, and stays horizontal.
//   ATR                 Wilder on its own series: atr = (atr × (n−1) + TR) / n, seeded with the first bar's range.
//
// Study only: no trades, no entries, no plots. Calculate is forced to OnBarClose so each bar is processed once.
// Defaults are the 5m settings (pivot 8, overshoot 3, life 1380); for 15m use pivot 5, overshoot 2, life 460.
//
// v1.0.0 2026-10-30 first version (ledges, trades, extension band, readout).
// v1.1.x 2026-10-30 RTH-only entries, session flat, last-entry cutoff.
// v1.2.0 2026-11-02 FlatLedges option.
// v2.0.0 2026-11-02 lines only: trades, entries, RTH frame, extension-band plots and readout removed.
// v2.0.1 2026-11-02 swing-level dotted line option removed: the ledges are the whole indicator.

#region Using declarations
using System;
using System.Collections.Generic;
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
	public class SwingFadeBands : Indicator
	{
		public const string Version = "2.0.1";

		private class Ledge
		{
			public double Level;		// the swing price itself
			public double Fixed;		// ledge price at birth (used for everything when FlatLedges is on)
			public int    Side;			// +1 = swing low (buy ledge below it), -1 = swing high (sell ledge above it)
			public int    Born;			// first bar the ledge is active on
			public int    End = -1;		// last bar drawn (touch or expiry bar); -1 while active
			public bool   Touched;
		}

		#region Fields
		private readonly object       sync   = new object();
		private readonly List<double> atr    = new List<double>();
		private readonly List<Ledge>  ledges = new List<Ledge>();		// every ledge ever created (drawing)
		private readonly List<Ledge>  active = new List<Ledge>();		// unreached, unexpired
		private int lastProcessedBar = -1;

		// DX resources (render thread only)
		private SharpDX.Direct2D1.SolidColorBrush dxBuy, dxSell;
		#endregion

		#region State
		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description					= "v" + Version + " — Swing-overshoot ledges: ATR lines below pivot lows / above pivot highs, ending where price reaches them.";
				Name						= "SwingFadeBands";
				Calculate					= Calculate.OnBarClose;
				IsOverlay					= true;
				DisplayInDataBox			= false;
				DrawOnPricePanel			= true;
				PaintPriceMarkers			= false;
				IsSuspendedWhileInactive	= true;
				IsAutoScale					= false;
				BarsRequiredToPlot			= 0;

				PivotBars			= 8;
				AtrPeriod			= 14;
				Overshoot			= 3.0;
				SwingLife			= 1380;
				FlatLedges			= false;

				BuyColor			= Brushes.LimeGreen;
				SellColor			= Brushes.OrangeRed;
				LedgeWidth			= 1;
			}
			else if (State == State.Configure)
			{
				// The state machine must see each bar exactly once.
				Calculate = Calculate.OnBarClose;
			}
			else if (State == State.DataLoaded)
			{
				lock (sync)
				{
					atr.Clear(); ledges.Clear(); active.Clear();
					lastProcessedBar = -1;
				}
			}
			else if (State == State.Terminated)
			{
				ChartControl cc = ChartControl;
				if (cc != null)
					cc.Dispatcher.InvokeAsync(() => DisposeDx());
				else
					DisposeDx();
			}
		}

		public override string DisplayName => State == State.SetDefaults ? Name : string.Empty;
		#endregion

		#region Bar processing
		protected override void OnBarUpdate()
		{
			if (BarsInProgress != 0)
				return;
			int t = CurrentBar;
			if (t <= lastProcessedBar)
				return;
			lastProcessedBar = t;

			double h = High[0], l = Low[0];

			// --- ATR (Wilder, seeded with the first range) ---
			double tr = t == 0 ? h - l : Math.Max(h - l, Math.Max(Math.Abs(h - Close[1]), Math.Abs(l - Close[1])));
			double a = t == 0 ? tr : (atr[t - 1] * (AtrPeriod - 1) + tr) / AtrPeriod;

			lock (sync)
			{
				atr.Add(a);
				if (t < 1)
					return;

				// 1. swings confirmed on bar t-1 (pivot at t-1-N, needs bars up to t-1) become active now
				int p0 = t - 1 - PivotBars;
				if (p0 >= PivotBars)
				{
					double plo = Bars.GetLow(p0), phi = Bars.GetHigh(p0);
					bool isLow = true, isHigh = true;
					for (int j = p0 - PivotBars; j <= p0 + PivotBars && (isLow || isHigh); j++)
					{
						if (j == p0) continue;
						if (Bars.GetLow(j) <= plo) isLow = false;
						if (Bars.GetHigh(j) >= phi) isHigh = false;
					}
					if (isLow)  AddLedge(plo, 1, t - 1);
					if (isHigh) AddLedge(phi, -1, t - 1);
				}

				// 2. expiry
				for (int i = active.Count - 1; i >= 0; i--)
					if (t - active[i].Born > SwingLife)
					{
						active[i].End = t;
						active.RemoveAt(i);
					}

				// 3. a bar reaching a ledge ends it
				for (int i = active.Count - 1; i >= 0; i--)
				{
					Ledge s = active[i];
					double lvl = LevelAt(s, t - 1);
					bool hit = s.Side == 1 ? l <= lvl : h >= lvl;
					if (!hit)
						continue;
					s.Touched = true;
					s.End = t;
					active.RemoveAt(i);
				}
			}
		}

		private void AddLedge(double level, int side, int born)
		{
			// The level on bar b uses the ATR of bar b-1; the fixed price is the ledge's level on its first bar.
			var lg = new Ledge { Level = level, Side = side, Born = born, Fixed = level - side * Overshoot * atr[born - 1] };
			ledges.Add(lg);
			active.Add(lg);
		}

		// Ledge price when the reference ATR is atr[atrIdx] (the level on bar b uses atr[b-1]). Flat ledges ignore the ATR.
		private double LevelAt(Ledge s, int atrIdx)
		{
			return FlatLedges ? s.Fixed : s.Level - s.Side * Overshoot * atr[atrIdx];
		}
		#endregion

		#region DX resources
		public override void OnRenderTargetChanged()
		{
			DisposeDx();
			if (RenderTarget == null)
				return;
			dxBuy  = ToDx(BuyColor, 100);
			dxSell = ToDx(SellColor, 100);
		}

		private void DisposeDx()
		{
			Dispose(ref dxBuy); Dispose(ref dxSell);
		}

		private SharpDX.Direct2D1.SolidColorBrush ToDx(Brush brush, int opacityPct)
		{
			var   col = brush is SolidColorBrush scb ? scb.Color : Colors.White;
			float al  = Math.Max(0, Math.Min(100, opacityPct)) / 100f;
			return new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(col.R / 255f, col.G / 255f, col.B / 255f, al));
		}

		private static void Dispose<T>(ref T res) where T : class, IDisposable
		{
			if (res != null) { res.Dispose(); res = null; }
		}
		#endregion

		#region Rendering
		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			if (RenderTarget == null || ChartBars == null || Bars == null || dxBuy == null)
				return;
			if (ChartBars.FromIndex < 0 || ChartBars.ToIndex < 0)
				return;

			int first = Math.Max(0, ChartBars.FromIndex);
			int last  = Math.Min(ChartBars.ToIndex, Bars.Count - 1);
			if (last < first)
				return;

			lock (sync)
			{
				int lastAtr = atr.Count - 1;
				if (lastAtr < 1)
					return;
				last = Math.Min(last, lastAtr);
				float halfBar = (float)Math.Max(1.0, chartControl.BarWidth / 2.0);
				DrawLedges(chartControl, chartScale, first, last, halfBar);
			}
		}

		private void DrawLedges(ChartControl chartControl, ChartScale chartScale, int first, int last, float halfBar)
		{
			// Which active ledge on each side is nearest the last close (drawn bold)
			Ledge boldBuy = null, boldSell = null;
			double lastClose = Bars.GetClose(last);
			foreach (Ledge s in active)
			{
				double lvl = LevelAt(s, last);
				if (s.Side == 1 && lvl < lastClose && (boldBuy == null || lvl > LevelAt(boldBuy, last)))
					boldBuy = s;
				if (s.Side == -1 && lvl > lastClose && (boldSell == null || lvl < LevelAt(boldSell, last)))
					boldSell = s;
			}

			foreach (Ledge s in ledges)
			{
				int end = s.End < 0 ? last : Math.Min(s.End, last);
				int from = Math.Max(s.Born, first), to = Math.Min(end, last);
				if (to < from)
					continue;
				if (s.End >= 0 && s.End < first)
					continue;
				SharpDX.Direct2D1.Brush brush = s.Side == 1 ? dxBuy : dxSell;
				bool bold = ReferenceEquals(s, boldBuy) || ReferenceEquals(s, boldSell);
				float width = LedgeWidth * (bold ? 2.5f : 1f);

				if (FlatLedges)
				{
					// one horizontal segment from the bar the ledge appeared on to the bar that reached it (or the last bar)
					float y  = chartScale.GetYByValue(s.Fixed);
					float x0 = chartControl.GetXByBarIndex(ChartBars, from), x1 = chartControl.GetXByBarIndex(ChartBars, to);
					if (from == to) { x0 -= halfBar; x1 += halfBar; }
					RenderTarget.DrawLine(new SharpDX.Vector2(x0, y), new SharpDX.Vector2(x1, y), brush, width);
				}
				else
				{
					float prevX = 0f, prevY = 0f;
					for (int b = from; b <= to; b++)
					{
						float x = chartControl.GetXByBarIndex(ChartBars, b);
						float y = chartScale.GetYByValue(LevelAt(s, b - 1));
						if (b > from)
							RenderTarget.DrawLine(new SharpDX.Vector2(prevX, prevY), new SharpDX.Vector2(x, y), brush, width);
						else if (from == to)
							RenderTarget.DrawLine(new SharpDX.Vector2(x - halfBar, y), new SharpDX.Vector2(x + halfBar, y), brush, width);
						prevX = x; prevY = y;
					}
				}
				if (s.Touched && s.End >= first && s.End <= last)
				{
					// small tick where the ledge was reached
					float x = chartControl.GetXByBarIndex(ChartBars, s.End);
					float y = chartScale.GetYByValue(LevelAt(s, s.End - 1));
					RenderTarget.DrawLine(new SharpDX.Vector2(x, y - 4f), new SharpDX.Vector2(x, y + 4f), brush, width);
				}
			}
		}
		#endregion

		#region Properties
		// --- 1. Signal ---
		[Range(1, 50)]
		[Display(Name = "Pivot bars", Description = "A swing low/high needs this many bars on each side. Its ledge appears this many bars after the pivot.", Order = 0, GroupName = "1. Signal")]
		public int PivotBars { get; set; }

		[Range(1, 200)]
		[Display(Name = "ATR period", Description = "Wilder ATR length.", Order = 1, GroupName = "1. Signal")]
		public int AtrPeriod { get; set; }

		[Range(0.0, 20.0)]
		[Display(Name = "Overshoot (ATR)", Description = "The ledge sits this many ATR beyond the swing. Tested best: 3 on 5m RTH, 2 on 15m.", Order = 2, GroupName = "1. Signal")]
		public double Overshoot { get; set; }

		[Range(1, 100000)]
		[Display(Name = "Swing life (bars)", Description = "An unreached ledge expires this many bars after it appears (1380 = five days of 5m ETH, 460 = one week of 15m ETH).", Order = 3, GroupName = "1. Signal")]
		public int SwingLife { get; set; }

		[Display(Name = "Flat ledges", Description = "Price each ledge once, when it appears (swing ± Overshoot × the ATR of the bar before), and keep it horizontal until a bar reaches it or it expires. Off = the ledge drifts with ATR as in the backtest.", Order = 4, GroupName = "1. Signal")]
		public bool FlatLedges { get; set; }

		// --- 2. Ledges ---
		[XmlIgnore]
		[Display(Name = "Buy ledge color", Order = 0, GroupName = "2. Ledges")]
		public Brush BuyColor { get; set; }
		[Browsable(false)]
		public string BuyColorSerialize
		{
			get { return Serialize.BrushToString(BuyColor); }
			set { BuyColor = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Sell ledge color", Order = 1, GroupName = "2. Ledges")]
		public Brush SellColor { get; set; }
		[Browsable(false)]
		public string SellColorSerialize
		{
			get { return Serialize.BrushToString(SellColor); }
			set { SellColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 5)]
		[Display(Name = "Ledge width (px)", Order = 2, GroupName = "2. Ledges")]
		public int LedgeWidth { get; set; }
		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.SwingFadeBands[] cacheSwingFadeBands;
		public Evan.SwingFadeBands SwingFadeBands()
		{
			return SwingFadeBands(Input);
		}

		public Evan.SwingFadeBands SwingFadeBands(ISeries<double> input)
		{
			if (cacheSwingFadeBands != null)
				for (int idx = 0; idx < cacheSwingFadeBands.Length; idx++)
					if (cacheSwingFadeBands[idx] != null &&  cacheSwingFadeBands[idx].EqualsInput(input))
						return cacheSwingFadeBands[idx];
			return CacheIndicator<Evan.SwingFadeBands>(new Evan.SwingFadeBands(), input, ref cacheSwingFadeBands);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.SwingFadeBands SwingFadeBands()
		{
			return indicator.SwingFadeBands(Input);
		}

		public Indicators.Evan.SwingFadeBands SwingFadeBands(ISeries<double> input )
		{
			return indicator.SwingFadeBands(input);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.SwingFadeBands SwingFadeBands()
		{
			return indicator.SwingFadeBands(Input);
		}

		public Indicators.Evan.SwingFadeBands SwingFadeBands(ISeries<double> input )
		{
			return indicator.SwingFadeBands(input);
		}
	}
}

#endregion
