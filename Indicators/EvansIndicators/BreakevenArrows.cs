// ============================================================================
//  BreakevenArrows  —  v1.3.0
//  Price markers on the price scale for the open trade on this chart's instrument:
//   - Breakeven (white): the price where closing what's still open brings the WHOLE
//     trade — every scale-in and every partial exit already taken — to zero.
//     No commission. Rounded to the next tick that breaks even or better (up for
//     longs, down for shorts), never a tick that would leave a small loss.
//   - Profit targets (green): the first at breakeven ± First Target (points) in the
//     trade's direction, each further one Target Spacing (points) beyond the last,
//     rounded the same way. Up to MaxTargets.
//  The trade is rebuilt from the account's fills on each redraw (cheap) and checked against
//  NinjaTrader's live position. Each good result is saved, so after a NinjaTrader restart
//  that loses the earlier fills it continues from the saved trade plus any newer fills.
//  A saved trade is only used when it matches the live position; if nothing matches,
//  the position's own average price is used rather than a wrong breakeven.
//  The markers are NinjaTrader's own, painted from plots that are never drawn as lines.
//  v1.2.2: sits at the top of the chart's z-order (int.MaxValue) so its markers are in front of
//  VolWLinRegBandsV2's line markers (V2 sits one step below).
//  v1.3.0: Chart Trader paints its position and order flags on the price scale AFTER every
//  indicator, so no z-order puts these markers in front of them (the breakeven vanished behind
//  the position flag when a round trip netted exactly zero and the breakeven equalled the last
//  entry). When a Chart Trader flag or the last-price marker sits on top of one of these
//  markers, a short dash in the marker's color is drawn inside the chart panel at its right edge,
//  at the marker's price. The dash appears only while the marker is covered; otherwise the
//  chart stays as before.
// ============================================================================

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.NinjaScript;
#endregion

namespace NinjaTrader.NinjaScript.Indicators.Evan
{
	[CategoryOrder("Markers", 1)]
	[CategoryOrder("Account", 2)]
	public class BreakevenArrows : Indicator
	{
		public const string Version = "1.3.0";
		// Plots are fixed in SetDefaults (plots added later break workspace restores):
		// plot 0 = breakeven, plots 1..MaxTargets = profit targets.
		public const int MaxTargets = 10;

		// The open trade as last computed: side, open quantity and the unrounded breakeven.
		private struct TradeLevels
		{
			public bool				HasPosition;
			public MarketPosition	Side;
			public int				Qty;
			public double			Breakeven;
			public bool				FromFills;	// false = fell back to the position's average price
			// Prices where Chart Trader paints a flag on the price scale (position average,
			// working orders) — anything there covers one of our markers.
			public double[]			Covers;
		}

		// Height of a price-scale marker label (px). A Chart Trader flag closer than this to one
		// of our markers hides it, in whole or in part.
		private const float MarkerHeightPx = 16f;
		// The in-panel dash: length and distance in from the panel's right edge (px).
		private const float DashLengthPx = 36f, DashInsetPx = 6f, DashWidthPx = 2f;

		private readonly object		lockObj = new object();
		private TradeLevels			levels;
		private volatile bool		dirty = true;
		private DateTime			lastCompute = DateTime.MinValue;
		private readonly List<Account> subscribed = new List<Account>();

		private string				activeAccountName = string.Empty;
		private DateTime			lastAccountCheck = DateTime.MinValue;
		private bool				cachedChartTraderOn = true;
		private DateTime			lastChartTraderCheck = DateTime.MinValue;

		// Marker prices as last rendered, by plot (NaN = no marker). Guarded by lockObj.
		private readonly double[] markers = Enumerable.Repeat(double.NaN, MaxTargets + 1).ToArray();

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description					= "v" + Version + " — Price-scale markers for the breakeven (whole trade, no commission, rounded to break even or better) and evenly spaced profit targets beyond it.";
				Name						= "BreakevenArrows";
				Calculate					= Calculate.OnPriceChange;
				IsOverlay					= true;
				DisplayInDataBox			= false;
				PaintPriceMarkers			= true;
				IsSuspendedWhileInactive	= true;

				BreakevenBrush				= System.Windows.Media.Brushes.White;
				ProfitTargets				= 1;
				ProfitPoints				= 10.5;
				TargetSpacing				= 10.5;
				ProfitBrush					= System.Windows.Media.Brushes.LimeGreen;

				FollowChartTraderAccount	= true;
				AccountName					= string.Empty;
				RequireChartTraderOn		= true;
				PrintDiagnostics			= false;

				// Data carriers for the price markers only — base.OnRender is never called.
				AddPlot(new Stroke(System.Windows.Media.Brushes.White, 1), PlotStyle.Line, "Breakeven");
				for (int t = 1; t <= MaxTargets; t++)
					AddPlot(new Stroke(System.Windows.Media.Brushes.LimeGreen, 1), PlotStyle.Line, "Target " + t);
			}
			else if (State == State.Configure)
			{
				// Markers are all this indicator shows, so they're always on — also for charts
				// saved by v1.0, which had them off.
				PaintPriceMarkers = true;
				// The markers take the colors set under Markers.
				for (int p = 0; p < Plots.Length; p++)
					Plots[p].Brush = p == 0 ? BreakevenBrush : ProfitBrush;
			}
			else if (State == State.DataLoaded)
			{
				Subscribe();
			}
			else if (State == State.Historical)
			{
				// Top of the z-order: these price markers in front of every other indicator's (V2 is one below).
				ChartControl chartControl = ChartControl;
				if (chartControl != null)
					chartControl.Dispatcher.InvokeAsync(() =>
					{
						if (State < State.Terminated)
							SetZOrder(int.MaxValue);
					});
			}
			else if (State == State.Terminated)
			{
				Unsubscribe();
			}
		}

		public override string DisplayName => State == State.SetDefaults ? Name : string.Empty;

		public override string ToString() => Name;

		protected override void OnBarUpdate()
		{
			WriteMarkers();
		}

		// Puts the marker prices on the current bar; a reset value shows no marker.
		private void WriteMarkers()
		{
			if (CurrentBar < 0)
				return;
			double[] prices;
			lock (lockObj)
				prices = (double[])markers.Clone();
			for (int p = 0; p < prices.Length && p < Values.Length; p++)
			{
				if (double.IsNaN(prices[p]))
					Values[p].Reset();
				else
					Values[p][0] = prices[p];
			}
		}

		#region Account events

		private void Subscribe()
		{
			lock (Account.All)
			{
				foreach (Account acct in Account.All)
				{
					if (acct.Name == "Backtest" || acct.Name == "Playback")
						continue;
					acct.ExecutionUpdate += OnExecutionUpdate;
					acct.PositionUpdate += OnPositionUpdate;
					acct.OrderUpdate += OnOrderUpdate;
					subscribed.Add(acct);
				}
			}
		}

		private void Unsubscribe()
		{
			foreach (Account acct in subscribed)
			{
				try
				{
					acct.ExecutionUpdate -= OnExecutionUpdate;
					acct.PositionUpdate -= OnPositionUpdate;
					acct.OrderUpdate -= OnOrderUpdate;
				}
				catch { }
			}
			subscribed.Clear();
		}

		private void OnExecutionUpdate(object sender, ExecutionEventArgs e)
		{
			if (e.Execution != null && IsThisInstrument(e.Execution.Instrument))
				MarkDirty();
		}

		private void OnPositionUpdate(object sender, PositionEventArgs e)
		{
			if (e.Position != null && IsThisInstrument(e.Position.Instrument))
				MarkDirty();
		}

		// Orders move Chart Trader's flags, which decides whether a marker is covered.
		private void OnOrderUpdate(object sender, OrderEventArgs e)
		{
			if (e.Order != null && IsThisInstrument(e.Order.Instrument))
				MarkDirty();
		}

		private bool IsThisInstrument(Instrument instrument)
		{
			return instrument != null && Instrument != null && instrument.FullName == Instrument.FullName;
		}

		private void MarkDirty()
		{
			dirty = true;
			ChartControl chartControl = ChartControl;
			if (chartControl != null)
				chartControl.Dispatcher.InvokeAsync(() => chartControl.InvalidateVisual());
		}

		#endregion

		#region Breakeven

		// Rebuilds the open trade from the account's fills for this instrument and checks it
		// against NinjaTrader's live position. Runs on the UI thread from OnRender (on a change,
		// and at most once a second otherwise, so fills that load late after a restart are
		// picked up). The account's own locks are never held together with lockObj.
		private void Recompute()
		{
			dirty = false;
			lastCompute = DateTime.Now;
			var result = new TradeLevels();

			Account acct = subscribed.FirstOrDefault(a => a.Name == activeAccountName);
			Position pos = null;
			if (acct != null)
			{
				try
				{
					lock (acct.Positions)
						pos = acct.Positions.FirstOrDefault(p => IsThisInstrument(p.Instrument));
				}
				catch { pos = null; }
			}

			if (pos != null && pos.MarketPosition != MarketPosition.Flat && pos.Quantity > 0)
			{
				List<Execution> fills;
				try
				{
					lock (acct.Executions)
						fills = acct.Executions.Where(x => IsThisInstrument(x.Instrument)).ToList();
				}
				catch { fills = new List<Execution>(); }

				// Replay in time order (OrderBy is stable, so same-time fills keep their order).
				List<Execution> ordered = fills.OrderBy(x => x.Time).ToList();

				// 1. The fills alone explain the position: the normal case, and after a reload.
				var fromFills = new TradeBook();
				foreach (Execution x in ordered)
					fromFills.Apply(x);
				TradeBook used = null;
				string how = "position average — neither the fills nor the saved trade match the position";
				if (fromFills.Matches(pos, TickSize))
				{
					used = fromFills;
					how = "from fills";
				}
				else
				{
					// 2. After a NinjaTrader restart the earlier fills may be gone: start from the
					// saved trade and apply only the fills that came after it.
					TradeBook saved = LoadSavedTrade(acct.Name);
					if (saved != null)
					{
						foreach (Execution x in ordered)
							if (x.Time > saved.LastFill)
								saved.Apply(x);
						if (saved.Matches(pos, TickSize))
						{
							used = saved;
							how = "saved trade + later fills";
						}
					}
				}

				result.HasPosition = true;
				result.Side = pos.MarketPosition;
				result.Qty = pos.Quantity;
				result.FromFills = used != null;
				// 3. Neither matches: the position's own average rather than a wrong breakeven.
				// Long or short alike: closing the open qty at this price nets the whole trade to zero.
				result.Breakeven = used != null ? (used.EntryValue - used.ExitValue) / used.Qty : pos.AveragePrice;
				if (used != null)
					SaveTrade(acct.Name, used);

				result.Covers = CoverPrices(acct, pos);

				if (PrintDiagnostics)
					Print(string.Format("BreakevenArrows [{0}] {1} {2} | BE {3:F4} ({4}){5}",
						activeAccountName, pos.MarketPosition, pos.Quantity, result.Breakeven, how,
						used != null ? string.Format(" | entries {0} ({1:F2}) exits {2} ({3:F2})", used.EntryQty, used.EntryValue, used.ExitQty, used.ExitValue) : string.Empty));
			}

			lock (lockObj)
				levels = result;
		}

		// Where Chart Trader paints a flag on the price scale for this instrument: the position's
		// average price and every live order's limit and stop price.
		private double[] CoverPrices(Account acct, Position pos)
		{
			var covers = new List<double> { pos.AveragePrice };
			try
			{
				lock (acct.Orders)
					foreach (Order o in acct.Orders)
					{
						if (!IsThisInstrument(o.Instrument) || !IsLiveOrder(o.OrderState))
							continue;
						if (o.LimitPrice > 0)
							covers.Add(o.LimitPrice);
						if (o.StopPrice > 0)
							covers.Add(o.StopPrice);
					}
			}
			catch { }
			return covers.ToArray();
		}

		private static bool IsLiveOrder(OrderState s)
		{
			return s == OrderState.Working || s == OrderState.Accepted || s == OrderState.Submitted
				|| s == OrderState.ChangePending || s == OrderState.ChangeSubmitted
				|| s == OrderState.TriggerPending || s == OrderState.CancelPending;
		}

		// One trade's running totals, built fill by fill.
		private sealed class TradeBook
		{
			public int Side, Qty, EntryQty, ExitQty;		// Side: +1 long, -1 short, 0 flat
			public double EntryValue, ExitValue;			// sum of price x quantity
			public DateTime LastFill = DateTime.MinValue;

			// A fill's side is its own MarketPosition (Long = buy, Short = sell) — never
			// Order.OrderAction, which is null for fills from orders this session didn't place.
			public void Apply(Execution x)
			{
				int q = x.Quantity;
				if (q <= 0)
					return;
				int dir = x.MarketPosition == MarketPosition.Long ? 1 : -1;
				double px = x.Price;
				LastFill = x.Time;
				if (Qty == 0)
				{
					Side = dir; Qty = q; EntryQty = q; EntryValue = px * q; ExitQty = 0; ExitValue = 0;
				}
				else if (dir == Side)
				{
					Qty += q; EntryQty += q; EntryValue += px * q;	// scale in
				}
				else
				{
					int closing = Math.Min(q, Qty);					// partial or full exit
					Qty -= closing; ExitQty += closing; ExitValue += px * closing;
					int rest = q - closing;
					if (Qty == 0)
					{
						Side = 0; EntryQty = 0; ExitQty = 0; EntryValue = 0; ExitValue = 0;
						if (rest > 0)
						{
							// A reversal: the rest of the fill opens a new trade the other way.
							Side = dir; Qty = rest; EntryQty = rest; EntryValue = px * rest;
						}
					}
				}
			}

			// Same side and size as the live position; with no exits yet, the entries' average
			// must also be the position's average.
			public bool Matches(Position pos, double tickSize)
			{
				int posSide = pos.MarketPosition == MarketPosition.Long ? 1 : -1;
				if (Qty <= 0 || Qty != pos.Quantity || Side != posSide)
					return false;
				return ExitQty > 0 || Math.Abs(EntryValue / EntryQty - pos.AveragePrice) <= tickSize * 0.5;
			}
		}

		#endregion

		#region Saved trade

		// The last trade built from fills, per account + instrument, so a NinjaTrader restart that
		// loses the earlier fills doesn't lose the breakeven. Only ever used when it matches the
		// live position. File: Documents\NinjaTrader 8\BreakevenArrows\trades.txt
		//   account|instrument|side|qty|entryQty|exitQty|entryValue|exitValue|lastFillTicks
		private static readonly object saveFileLock = new object();
		private static readonly Dictionary<string, string> lastSavedLine = new Dictionary<string, string>();

		private static string SaveFilePath
		{
			get
			{
				return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
					"NinjaTrader 8", "BreakevenArrows", "trades.txt");
			}
		}

		private void SaveTrade(string account, TradeBook b)
		{
			string key = account + "|" + Instrument.FullName;
			string line = string.Join("|", account, Instrument.FullName, b.Side.ToString(CultureInfo.InvariantCulture),
				b.Qty.ToString(CultureInfo.InvariantCulture), b.EntryQty.ToString(CultureInfo.InvariantCulture),
				b.ExitQty.ToString(CultureInfo.InvariantCulture), b.EntryValue.ToString("R", CultureInfo.InvariantCulture),
				b.ExitValue.ToString("R", CultureInfo.InvariantCulture), b.LastFill.Ticks.ToString(CultureInfo.InvariantCulture));
			lock (saveFileLock)
			{
				string previous;
				if (lastSavedLine.TryGetValue(key, out previous) && previous == line)
					return;	// unchanged — no disk write
				try
				{
					string path = SaveFilePath;
					System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
					var lines = new List<string>();
					if (System.IO.File.Exists(path))
						foreach (string l in System.IO.File.ReadAllLines(path))
							if (!l.StartsWith(key + "|", StringComparison.Ordinal) && l.Trim().Length > 0)
								lines.Add(l);
					lines.Add(line);
					System.IO.File.WriteAllLines(path, lines);
					lastSavedLine[key] = line;
				}
				catch (Exception ex)
				{
					Print("BreakevenArrows: couldn't save the trade (" + ex.Message + ")");
				}
			}
		}

		private TradeBook LoadSavedTrade(string account)
		{
			string prefix = account + "|" + Instrument.FullName + "|";
			lock (saveFileLock)
			{
				try
				{
					string path = SaveFilePath;
					if (!System.IO.File.Exists(path))
						return null;
					foreach (string l in System.IO.File.ReadAllLines(path))
					{
						if (!l.StartsWith(prefix, StringComparison.Ordinal))
							continue;
						string[] f = l.Split('|');
						if (f.Length < 9)
							return null;
						var inv = CultureInfo.InvariantCulture;
						return new TradeBook
						{
							Side = int.Parse(f[2], inv), Qty = int.Parse(f[3], inv),
							EntryQty = int.Parse(f[4], inv), ExitQty = int.Parse(f[5], inv),
							EntryValue = double.Parse(f[6], inv), ExitValue = double.Parse(f[7], inv),
							LastFill = new DateTime(long.Parse(f[8], inv))
						};
					}
				}
				catch { }
			}
			return null;
		}

		// To the next tick that breaks even or better: up for a long (sell at or above),
		// down for a short (buy at or below).
		private double RoundSafe(double price, bool isLong)
		{
			double tick = TickSize;
			if (tick <= 0)
				return price;
			double ticks = price / tick;
			long whole = isLong ? (long)Math.Ceiling(ticks - 1e-9) : (long)Math.Floor(ticks + 1e-9);
			return Instrument.MasterInstrument.RoundToTickSize(whole * tick);
		}

		#endregion

		#region Account and Chart Trader

		// Which account to show: Chart Trader's selection (when following it), else Account
		// Name, else the first account holding a position on this instrument. Checked twice a second.
		private void UpdateActiveAccount()
		{
			if ((DateTime.Now - lastAccountCheck).TotalMilliseconds < 500)
				return;
			lastAccountCheck = DateTime.Now;

			string name = null;
			if (FollowChartTraderAccount)
			{
				Account ct = GetChartTraderAccount();
				if (ct != null)
					name = ct.Name;
			}
			else if (!string.IsNullOrWhiteSpace(AccountName))
				name = AccountName.Trim();

			if (name == null)
			{
				foreach (Account a in subscribed)
				{
					try
					{
						lock (a.Positions)
							if (a.Positions.Any(p => IsThisInstrument(p.Instrument) && p.MarketPosition != MarketPosition.Flat))
							{
								name = a.Name;
								break;
							}
					}
					catch { }
				}
			}

			if (name != null && name != activeAccountName)
			{
				activeAccountName = name;
				dirty = true;
			}
		}

		private object GetChartTrader()
		{
			if (ChartControl == null)
				return null;
			PropertyInfo ownerProp = ChartControl.GetType().GetProperty("OwnerChart", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			object chart = ownerProp != null ? ownerProp.GetValue(ChartControl) : null;
			if (chart == null)
				return null;
			PropertyInfo ctProp = chart.GetType().GetProperty("ChartTrader", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			return ctProp != null ? ctProp.GetValue(chart) : null;
		}

		private Account GetChartTraderAccount()
		{
			try
			{
				object ct = GetChartTrader();
				if (ct == null)
					return null;
				PropertyInfo acctProp = ct.GetType().GetProperty("Account", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				return acctProp != null ? acctProp.GetValue(ct) as Account : null;
			}
			catch { return null; }
		}

		// Chart Trader On or Hidden counts as on; only Off (collapsed) hides the markers.
		private bool IsChartTraderOn()
		{
			if ((DateTime.Now - lastChartTraderCheck).TotalMilliseconds < 500)
				return cachedChartTraderOn;
			lastChartTraderCheck = DateTime.Now;
			try
			{
				object ct = GetChartTrader();
				var fe = ct as FrameworkElement;
				cachedChartTraderOn = fe != null ? fe.Visibility != Visibility.Collapsed : true;
			}
			catch { cachedChartTraderOn = true; }
			return cachedChartTraderOn;
		}

		#endregion

		#region Rendering

		// base.OnRender is intentionally not called, so the plots never show as lines. It recomputes
		// the trade on the UI thread and, when a marker price changes, writes it to the plots at
		// once instead of waiting for the next tick. The only thing it paints is the in-panel dash
		// for a marker that a Chart Trader flag or the last-price marker is covering.
		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			if (Instrument == null)
				return;

			double[] prices = Enumerable.Repeat(double.NaN, MaxTargets + 1).ToArray();
			double[] covers = null;
			UpdateActiveAccount();
			if (!RequireChartTraderOn || IsChartTraderOn())
			{
				if (dirty || (DateTime.Now - lastCompute).TotalMilliseconds >= 1000)
					Recompute();

				TradeLevels lv;
				lock (lockObj)
					lv = levels;
				if (lv.HasPosition)
				{
					covers = lv.Covers;
					bool isLong = lv.Side == MarketPosition.Long;
					prices[0] = RoundSafe(lv.Breakeven, isLong);
					int targets = Math.Min(ProfitTargets, MaxTargets);
					for (int t = 1; t <= targets; t++)
					{
						double points = ProfitPoints + (t - 1) * TargetSpacing;
						if (points > 0)
							prices[t] = RoundSafe(lv.Breakeven + (isLong ? points : -points), isLong);
					}
				}
			}

			bool changed = false;
			lock (lockObj)
			{
				for (int p = 0; p < prices.Length; p++)
				{
					changed |= !SamePrice(prices[p], markers[p]);
					markers[p] = prices[p];
				}
			}
			if (changed)
				TriggerCustomEvent(o =>
				{
					WriteMarkers();
					ForceRefresh();
				}, null);

			DrawCoveredDashes(chartControl, chartScale, prices, covers);
		}

		// A short dash inside the panel, at its right edge, for each marker that something on the
		// price scale is painted over: a Chart Trader flag (position or order) or the last-price
		// marker. Nothing is drawn for a marker that is in the clear.
		private void DrawCoveredDashes(ChartControl chartControl, ChartScale chartScale, double[] prices, double[] covers)
		{
			if (covers == null || ChartPanel == null || RenderTarget == null)
				return;

			double lastPrice = CurrentBar >= 0 && Close.Count > 0 ? Close[0] : double.NaN;
			float xRight = ChartPanel.X + ChartPanel.W - DashInsetPx;
			float xLeft = xRight - DashLengthPx;
			SharpDX.Direct2D1.Brush beBrush = null, targetBrush = null;
			SharpDX.Direct2D1.AntialiasMode oldMode = RenderTarget.AntialiasMode;
			try
			{
				RenderTarget.AntialiasMode = SharpDX.Direct2D1.AntialiasMode.Aliased;
				for (int p = 0; p < prices.Length; p++)
				{
					if (double.IsNaN(prices[p]))
						continue;
					float y = chartScale.GetYByValue(prices[p]);
					if (!IsCovered(y, chartScale, covers, lastPrice))
						continue;
					if (p == 0)
					{
						if (beBrush == null)
							beBrush = BreakevenBrush.ToDxBrush(RenderTarget);
					}
					else if (targetBrush == null)
						targetBrush = ProfitBrush.ToDxBrush(RenderTarget);
					SharpDX.Direct2D1.Brush brush = p == 0 ? beBrush : targetBrush;
					if (brush != null)
						RenderTarget.DrawLine(new SharpDX.Vector2(xLeft, y), new SharpDX.Vector2(xRight, y), brush, DashWidthPx);
				}
			}
			finally
			{
				RenderTarget.AntialiasMode = oldMode;
				if (beBrush != null) beBrush.Dispose();
				if (targetBrush != null) targetBrush.Dispose();
			}
		}

		// Covered when a flag's label would overlap this marker's label on the scale.
		private static bool IsCovered(float y, ChartScale chartScale, double[] covers, double lastPrice)
		{
			foreach (double c in covers)
				if (c > 0 && Math.Abs(chartScale.GetYByValue(c) - y) < MarkerHeightPx)
					return true;
			return !double.IsNaN(lastPrice) && Math.Abs(chartScale.GetYByValue(lastPrice) - y) < MarkerHeightPx;
		}

		private static bool SamePrice(double a, double b)
		{
			return double.IsNaN(a) ? double.IsNaN(b) : !double.IsNaN(b) && Math.Abs(a - b) < 1e-9;
		}

		#endregion

		#region Properties

		[XmlIgnore]
		[Display(Name = "Breakeven Color", Description = "The whole trade's breakeven: closing what's still open here nets every scale-in and partial exit to zero. No commission. Rounded to the next tick that breaks even or better.", Order = 2, GroupName = "Markers")]
		public System.Windows.Media.Brush BreakevenBrush { get; set; }

		[Browsable(false)]
		public string BreakevenBrushSerialize
		{
			get { return Serialize.BrushToString(BreakevenBrush); }
			set { BreakevenBrush = Serialize.StringToBrush(value); }
		}

		[Range(0, MaxTargets)]
		[Display(Name = "Number of Profit Targets", Description = "How many profit target markers to show (0 = none, up to 10).", Order = 3, GroupName = "Markers")]
		public int ProfitTargets { get; set; }

		[Range(0.0, 10000.0)]
		[Display(Name = "First Target (points)", Description = "Distance of the first target from breakeven, in points, in the trade's direction (above for a long, below for a short). The same for any number of contracts.", Order = 4, GroupName = "Markers")]
		public double ProfitPoints { get; set; }

		[Range(0.0, 10000.0)]
		[Display(Name = "Distance Between Targets (points)", Description = "Points from each target to the next one, further in the trade's direction.", Order = 5, GroupName = "Markers")]
		public double TargetSpacing { get; set; }

		[XmlIgnore]
		[Display(Name = "Profit Target Color", Order = 6, GroupName = "Markers")]
		public System.Windows.Media.Brush ProfitBrush { get; set; }

		[Browsable(false)]
		public string ProfitBrushSerialize
		{
			get { return Serialize.BrushToString(ProfitBrush); }
			set { ProfitBrush = Serialize.StringToBrush(value); }
		}

		[Display(Name = "Follow Chart Trader Account", Description = "Show the trade of whichever account Chart Trader has selected on this chart. Uncheck to use Account Name below.", Order = 1, GroupName = "Account")]
		public bool FollowChartTraderAccount { get; set; }

		[Display(Name = "Account Name", Description = "Used only when Follow Chart Trader Account is unchecked.", Order = 2, GroupName = "Account")]
		public string AccountName { get; set; }

		[Display(Name = "Hide When Chart Trader Is Off", Order = 3, GroupName = "Account")]
		public bool RequireChartTraderOn { get; set; }

		[Display(Name = "Print Diagnostics", Description = "Print the rebuilt trade (entries, exits, breakeven, and whether it came from the fills or the position average) to the NinjaScript Output window.", Order = 4, GroupName = "Account")]
		public bool PrintDiagnostics { get; set; }

		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.BreakevenArrows[] cacheBreakevenArrows;
		public Evan.BreakevenArrows BreakevenArrows()
		{
			return BreakevenArrows(Input);
		}

		public Evan.BreakevenArrows BreakevenArrows(ISeries<double> input)
		{
			if (cacheBreakevenArrows != null)
				for (int idx = 0; idx < cacheBreakevenArrows.Length; idx++)
					if (cacheBreakevenArrows[idx] != null &&  cacheBreakevenArrows[idx].EqualsInput(input))
						return cacheBreakevenArrows[idx];
			return CacheIndicator<Evan.BreakevenArrows>(new Evan.BreakevenArrows(), input, ref cacheBreakevenArrows);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.BreakevenArrows BreakevenArrows()
		{
			return indicator.BreakevenArrows(Input);
		}

		public Indicators.Evan.BreakevenArrows BreakevenArrows(ISeries<double> input )
		{
			return indicator.BreakevenArrows(input);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.BreakevenArrows BreakevenArrows()
		{
			return indicator.BreakevenArrows(Input);
		}

		public Indicators.Evan.BreakevenArrows BreakevenArrows(ISeries<double> input )
		{
			return indicator.BreakevenArrows(input);
		}
	}
}

#endregion
