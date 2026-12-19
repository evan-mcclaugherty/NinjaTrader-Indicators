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
	public enum TimeBandMethod
	{
		NarrowestWindow,	// shortest contiguous price range that holds the target % of samples
		ExpandFromMode		// grow outward from the most-visited price until the target % is reached
	}

	/// <summary>
	/// Per-bar bracket "]" on the right side of the bar marking the price range in which the
	/// bar spent a configurable percentage of its time ("where price lived"). Samples come
	/// from a hidden N-second series: one sample per interval = the price at that instant.
	/// The bracket updates while the bar forms and stays on the bar after it closes. Only the
	/// last N sessions are computed (0 = whole chart) to keep load and memory small.
	/// </summary>
	public class EvansTimeBand : Indicator
	{
		private struct Band
		{
			public double Hi;
			public double Lo;
			public double Mode;
			public int    Samples;
		}

		#region Fields
		// Histogram of the bar currently being sampled (tick index -> sample count)
		private readonly Dictionary<int, int>	hist		= new Dictionary<int, int>();
		private int								histBar		= -1;	// primary bar index the histogram belongs to
		private int								histTotal	= 0;
		private int								cursor		= 0;	// primary bar index used to map samples to bars
		private int								firstBarToCompute = 0;

		// Finished bands, primary bar index -> band. Data thread writes, OnRender reads.
		private readonly object					sync		= new object();
		private readonly Dictionary<int, Band>	bands		= new Dictionary<int, Band>();

		// DX resources
		private SharpDX.Direct2D1.SolidColorBrush	dxBracket;
		private SharpDX.Direct2D1.SolidColorBrush	dxMode;
		#endregion

		#region State
		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description				= "Shaded band per bar showing where price spent X% of its time while the bar formed";
				Name					= "EvansTimeBand";
				Calculate				= Calculate.OnBarClose;	// each sample bar fires exactly once
				IsOverlay				= true;
				DrawOnPricePanel		= true;
				DisplayInDataBox		= false;
				PaintPriceMarkers		= false;
				IsAutoScale				= false;
				IsSuspendedWhileInactive = true;
				ZOrder					= 10;	// bracket sits beside the bar; keep it above overlays that paint candles

				// --- 1. Band ---
				PercentOfTime			= 90;
				SampleSeconds			= 5;
				Method					= TimeBandMethod.NarrowestWindow;
				MinSamples				= 10;
				DaysToShow				= 3;

				// --- 2. Bracket ---
				BracketColor			= Brushes.DodgerBlue;
				BracketOpacity			= 100;
				BracketLineWidth		= 1;
				BracketArmLength		= 4;
				BracketGap				= 1;

				// --- 3. Mode tick ---
				ShowModeTick			= false;
				ModeColor				= Brushes.White;
				ModeTickWidth			= 1;
			}
			else if (State == State.Configure)
			{
				// Hidden sampling series: one bar per SampleSeconds, same instrument and session.
				AddDataSeries(BarsPeriodType.Second, SampleSeconds);
				// Samples must be counted exactly once per interval; ignore any Calculate the user picked in the UI.
				Calculate = Calculate.OnBarClose;
			}
			else if (State == State.DataLoaded)
			{
				hist.Clear();
				histBar   = -1;
				histTotal = 0;
				cursor    = 0;
				lock (sync) bands.Clear();

				firstBarToCompute = ComputeFirstBar();
			}
			else if (State == State.Transition)
			{
				// Historical processing is done: publish the last bar's band (it would otherwise
				// wait for the next sample, which never comes on an idle or disconnected chart).
				PublishBand();
			}
			else if (State == State.Terminated)
			{
				hist.Clear();
				lock (sync) bands.Clear();
			}
		}

		public override string DisplayName => State == State.SetDefaults ? Name : string.Empty;
		public override string ToString() => Name;

		/// <summary>Index of the first primary bar inside the last DaysToShow sessions (0 = all).</summary>
		private int ComputeFirstBar()
		{
			Bars prim = BarsArray[0];
			if (prim == null || prim.Count == 0 || DaysToShow <= 0)
				return 0;

			int sessions = 0;
			for (int i = prim.Count - 1; i >= 0; i--)
			{
				if (prim.IsFirstBarOfSessionByIndex(i))
				{
					sessions++;
					if (sessions >= DaysToShow)
						return i;
				}
			}
			return 0;
		}
		#endregion

		#region Sampling
		protected override void OnBarUpdate()
		{
			if (BarsInProgress != 1)
				return;

			Bars prim = BarsArray[0];
			if (prim == null || prim.Count == 0)
				return;

			// Map this sample to the primary bar that contains it: the first primary bar whose
			// (close) timestamp is >= the sample's timestamp. Samples arrive in time order, so a
			// monotonic cursor is enough. In real time the last primary bar is the forming bar.
			DateTime t    = Times[1][0];
			int      last = prim.Count - 1;
			while (cursor < last && prim.GetTime(cursor) < t)
				cursor++;
			int barIdx = cursor;

			if (barIdx < firstBarToCompute)
				return;

			if (barIdx != histBar)
			{
				PublishBand();				// publish the bar we just left
				hist.Clear();
				histTotal = 0;
				histBar   = barIdx;
			}

			int lvl = (int)Math.Round(Closes[1][0] / TickSize);
			int c;
			hist.TryGetValue(lvl, out c);
			hist[lvl] = c + 1;
			histTotal++;

			// Live bar: refresh the band on every sample. Historical: only when the bar changes,
			// or on the very last sample so the newest bar shows up on load.
			if (State == State.Realtime || CurrentBars[1] >= BarsArray[1].Count - 1)
				PublishBand();
		}

		private void PublishBand()
		{
			if (histBar < 0 || histTotal < Math.Max(1, MinSamples))
				return;

			Band b = ComputeBand();
			lock (sync)
				bands[histBar] = b;
		}

		private Band ComputeBand()
		{
			int n = hist.Count;
			var keys = new List<int>(hist.Keys);
			keys.Sort();
			var cnt = new int[n];
			int mode = 0;
			for (int i = 0; i < n; i++)
			{
				cnt[i] = hist[keys[i]];
				if (cnt[i] > cnt[mode])
					mode = i;
			}

			int target = (int)Math.Ceiling(histTotal * PercentOfTime / 100.0);
			if (target < 1)			target = 1;
			if (target > histTotal)	target = histTotal;

			int lo = mode, hi = mode;

			if (Method == TimeBandMethod.NarrowestWindow)
			{
				// Sliding window over sorted levels: shortest price span holding >= target samples.
				// Ties are broken in favour of the window that contains the mode.
				int bestLo = 0, bestHi = n - 1, bestW = int.MaxValue;
				bool bestHasMode = false;
				int i = 0, sum = 0;
				for (int j = 0; j < n; j++)
				{
					sum += cnt[j];
					while (sum - cnt[i] >= target)
					{
						sum -= cnt[i];
						i++;
					}
					if (sum < target)
						continue;

					int  w       = keys[j] - keys[i];
					bool hasMode = i <= mode && mode <= j;
					if (w < bestW || (w == bestW && hasMode && !bestHasMode))
					{
						bestW       = w;
						bestLo      = i;
						bestHi      = j;
						bestHasMode = hasMode;
					}
				}
				lo = bestLo;
				hi = bestHi;
			}
			else
			{
				// Grow from the most-visited level toward the heavier neighbour.
				int sum = cnt[mode];
				while (sum < target && (lo > 0 || hi < n - 1))
				{
					int up = hi < n - 1 ? cnt[hi + 1] : -1;
					int dn = lo > 0     ? cnt[lo - 1] : -1;
					if (up >= dn) { hi++; sum += cnt[hi]; }
					else          { lo--; sum += cnt[lo]; }
				}
			}

			double half = TickSize * 0.5;
			return new Band
			{
				Lo      = keys[lo]   * TickSize - half,
				Hi      = keys[hi]   * TickSize + half,
				Mode    = keys[mode] * TickSize,
				Samples = histTotal
			};
		}
		#endregion

		#region DX resource management
		public override void OnRenderTargetChanged()
		{
			DisposeDx();
			if (RenderTarget == null)
				return;

			dxBracket = ToDx(BracketColor, BracketOpacity);
			dxMode    = ShowModeTick ? ToDx(ModeColor, 100) : null;
		}

		private void DisposeDx()
		{
			Dispose(ref dxBracket);
			Dispose(ref dxMode);
		}

		private SharpDX.Direct2D1.SolidColorBrush ToDx(Brush brush, int opacityPct)
		{
			var   c = brush is SolidColorBrush scb ? scb.Color : Colors.White;
			float a = Math.Max(0, Math.Min(100, opacityPct)) / 100f;
			return new SharpDX.Direct2D1.SolidColorBrush(RenderTarget,
				new SharpDX.Color4(c.R / 255f, c.G / 255f, c.B / 255f, a));
		}

		// Snap a coordinate to the pixel centre so 1 px lines stay crisp (double overload avoids the float/decimal ambiguity).
		private static float Snap(double v) => (float)Math.Floor(v) + 0.5f;

		private static void Dispose<T>(ref T res) where T : class, IDisposable
		{
			if (res != null) { res.Dispose(); res = null; }
		}
		#endregion

		#region Rendering
		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			base.OnRender(chartControl, chartScale);

			if (chartControl == null || chartScale == null || RenderTarget == null || dxBracket == null)
				return;

			// Bracket geometry: "]" to the right of the bar. The arms start at the right edge of
			// the bar body (plus Gap) and run right to the vertical spine.
			float halfBar = Math.Max(1f, (float)chartControl.GetBarPaintWidth(ChartBars)) * 0.5f;
			float arm     = Math.Max(1f, BracketArmLength);
			float lw      = Math.Max(1f, BracketLineWidth);

			int from = ChartBars.FromIndex;
			int to   = ChartBars.ToIndex;

			// Snapshot the visible bands so the data thread can keep writing.
			var visible = new List<KeyValuePair<int, Band>>();
			lock (sync)
			{
				for (int idx = from; idx <= to; idx++)
				{
					Band b;
					if (bands.TryGetValue(idx, out b))
						visible.Add(new KeyValuePair<int, Band>(idx, b));
				}
			}

			foreach (var kv in visible)
			{
				float x      = chartControl.GetXByBarIndex(ChartBars, kv.Key);
				float xLeft  = Snap(x + halfBar + BracketGap);	// arm start (touches body edge)
				float xSpine = xLeft + arm;											// vertical line of the "]"
				float yTop   = Snap(chartScale.GetYByValue(kv.Value.Hi));
				float yBot   = Snap(chartScale.GetYByValue(kv.Value.Lo));
				if (yBot - yTop < 1f)
					yBot = yTop + 1f;

				// Spine
				RenderTarget.DrawLine(new SharpDX.Vector2(xSpine, yTop), new SharpDX.Vector2(xSpine, yBot), dxBracket, lw);
				// Top and bottom arms pointing at the bar
				RenderTarget.DrawLine(new SharpDX.Vector2(xLeft, yTop), new SharpDX.Vector2(xSpine, yTop), dxBracket, lw);
				RenderTarget.DrawLine(new SharpDX.Vector2(xLeft, yBot), new SharpDX.Vector2(xSpine, yBot), dxBracket, lw);

				if (dxMode != null)
				{
					// Short mark on the spine at the most-visited price, half an arm long
					float yMode = Snap(chartScale.GetYByValue(kv.Value.Mode));
					RenderTarget.DrawLine(new SharpDX.Vector2(xSpine - arm * 0.5f, yMode), new SharpDX.Vector2(xSpine, yMode),
						dxMode, ModeTickWidth);
				}
			}
		}
		#endregion

		#region Properties
		// --- 1. Band ---
		[Range(1, 100)]
		[Display(Name = "Percent of time", Description = "The band is the price range holding this % of the bar's time samples",
			Order = 0, GroupName = "1. Band")]
		public int PercentOfTime { get; set; }

		[Range(1, 60)]
		[Display(Name = "Sample interval (seconds)", Description = "One sample per interval. Smaller = finer but more data to load",
			Order = 1, GroupName = "1. Band")]
		public int SampleSeconds { get; set; }

		[Display(Name = "Band method", Description = "NarrowestWindow: tightest range holding the %. ExpandFromMode: grow from the most-visited price",
			Order = 2, GroupName = "1. Band")]
		public TimeBandMethod Method { get; set; }

		[Range(1, 10000)]
		[Display(Name = "Min samples", Description = "Bars with fewer samples get no band",
			Order = 3, GroupName = "1. Band")]
		public int MinSamples { get; set; }

		[Range(0, 365)]
		[Display(Name = "Days to show (0 = all)", Description = "Compute the band only for the last N sessions on the chart",
			Order = 4, GroupName = "1. Band")]
		public int DaysToShow { get; set; }

		// --- 2. Bracket ---
		[XmlIgnore]
		[Display(Name = "Bracket color", Order = 0, GroupName = "2. Bracket")]
		public Brush BracketColor { get; set; }
		[Browsable(false)]
		public string BracketColorSerialize
		{
			get { return Serialize.BrushToString(BracketColor); }
			set { BracketColor = Serialize.StringToBrush(value); }
		}

		[Range(0, 100)]
		[Display(Name = "Bracket opacity (%)", Order = 1, GroupName = "2. Bracket")]
		public int BracketOpacity { get; set; }

		[Range(1, 5)]
		[Display(Name = "Line width (px)", Order = 2, GroupName = "2. Bracket")]
		public int BracketLineWidth { get; set; }

		[Range(1, 20)]
		[Display(Name = "Arm length (px)", Description = "Length of the top and bottom arms, i.e. how far the spine sits from the bar",
			Order = 3, GroupName = "2. Bracket")]
		public int BracketArmLength { get; set; }

		[Range(0, 10)]
		[Display(Name = "Gap from bar (px)", Description = "Space between the bar body's right edge and the start of the arms",
			Order = 4, GroupName = "2. Bracket")]
		public int BracketGap { get; set; }

		// --- 3. Mode tick ---
		[Display(Name = "Show mode tick", Description = "Short mark on the bracket spine at the single most-visited price of the bar",
			Order = 0, GroupName = "3. Mode tick")]
		public bool ShowModeTick { get; set; }

		[XmlIgnore]
		[Display(Name = "Mode tick color", Order = 1, GroupName = "3. Mode tick")]
		public Brush ModeColor { get; set; }
		[Browsable(false)]
		public string ModeColorSerialize
		{
			get { return Serialize.BrushToString(ModeColor); }
			set { ModeColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 5)]
		[Display(Name = "Mode tick width", Order = 2, GroupName = "3. Mode tick")]
		public int ModeTickWidth { get; set; }
		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.EvansTimeBand[] cacheEvansTimeBand;
		public Evan.EvansTimeBand EvansTimeBand()
		{
			return EvansTimeBand(Input);
		}

		public Evan.EvansTimeBand EvansTimeBand(ISeries<double> input)
		{
			if (cacheEvansTimeBand != null)
				for (int idx = 0; idx < cacheEvansTimeBand.Length; idx++)
					if (cacheEvansTimeBand[idx] != null &&  cacheEvansTimeBand[idx].EqualsInput(input))
						return cacheEvansTimeBand[idx];
			return CacheIndicator<Evan.EvansTimeBand>(new Evan.EvansTimeBand(), input, ref cacheEvansTimeBand);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.EvansTimeBand EvansTimeBand()
		{
			return indicator.EvansTimeBand(Input);
		}

		public Indicators.Evan.EvansTimeBand EvansTimeBand(ISeries<double> input )
		{
			return indicator.EvansTimeBand(input);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.EvansTimeBand EvansTimeBand()
		{
			return indicator.EvansTimeBand(Input);
		}

		public Indicators.Evan.EvansTimeBand EvansTimeBand(ISeries<double> input )
		{
			return indicator.EvansTimeBand(input);
		}
	}
}

#endregion
