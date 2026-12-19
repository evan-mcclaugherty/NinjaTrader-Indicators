#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;
#endregion

namespace NinjaTrader.NinjaScript.Indicators.Evan
{
	/// <summary>
	/// Bar-close breakout stop-entry tool with on-chart Buy Up / Sell Down arm buttons.
	///
	/// Arm "BUY UP": when a bar closes up (close &gt; open) with the close in at least the
	/// top MinClosePercent of the bar's range, a Buy StopMarket entry is submitted
	/// StopOffsetTicks above that bar's high.
	/// Arm "SELL DN": mirror logic — bar closes down with the close in at least the bottom
	/// MinClosePercent of the range → Sell StopMarket entry below that bar's low.
	///
	/// If the market has already traded through the stop price at submission time (or the
	/// stop gets rejected), the optional ChaseWithMarket setting enters at market instead.
	/// The button panel floats over the chart, is dragged by its ☰ grip, and remembers its
	/// position. CXL cancels any working entry stops this indicator placed and disarms.
	/// </summary>
	public class EvansBarStopEntry : Indicator
	{
		// ── Arm state (written from UI thread, read from data thread) ──
		private volatile bool			buyArmed;
		private volatile bool			sellArmed;

		// ── Accounts / order tracking ──
		private readonly List<Account>	subscribedAccounts	= new List<Account>();
		private readonly object			trackLock			= new object();
		// orderId → true when the tracked entry stop is a buy (used for the market-chase fallback)
		private readonly Dictionary<string, bool> trackedEntryOrders = new Dictionary<string, bool>();

		// ── UI ──
		private System.Windows.Threading.Dispatcher	uiDispatcher;
		// Chart Trader's account selector, hooked on the UI thread; the selected account is
		// cached here so the data thread can read it without touching WPF.
		private NinjaTrader.Gui.Tools.AccountSelector	chartTraderSelector;
		private volatile Account		chartTraderAccount;
		private Grid					chartGrid;
		private Border					uiPanel;
		private TextBlock				gripText;
		private Button					buyButton;
		private Button					sellButton;
		private Button					cancelButton;
		private bool					isDraggingPanel;
		private System.Windows.Point	panelDragStart;
		private Thickness				panelDragStartMargin;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description					= "Places a breakout StopMarket entry at the close of a qualifying bar. Arm with the on-chart Buy Up / Sell Down buttons.";
				Name						= "EvansBarStopEntry";
				Calculate					= Calculate.OnBarClose;
				IsOverlay					= true;
				DisplayInDataBox			= false;
				PaintPriceMarkers			= false;
				IsSuspendedWhileInactive	= false;

				// ── Group 1: Entry Settings ──
				OrderQuantity				= 1;
				StopOffsetTicks				= 1;
				MinClosePercent				= 50;
				ChaseWithMarket				= true;
				ReArmAfterOrder				= false;
				AccountName					= string.Empty;
				ShowDiagnostics				= true;

				// ── Group 2: Buttons ──
				ButtonWidth					= 92;
				ButtonHeight				= 34;
				ButtonFontSize				= 13;
				PanelOpacity				= 100;
				PanelPosX					= 10;
				PanelPosY					= 10;
				BuyButtonBrush				= Brushes.DarkGreen;
				SellButtonBrush				= Brushes.Firebrick;
				ArmedBrush					= Brushes.Goldenrod;
				ButtonTextBrush				= Brushes.White;
			}
			else if (State == State.DataLoaded)
			{
				SubscribeToAccounts();

				if (ChartControl != null)
				{
					uiDispatcher = ChartControl.Dispatcher;
					uiDispatcher.InvokeAsync(CreateUI);
				}
			}
			else if (State == State.Terminated)
			{
				UnsubscribeFromAccounts();

				if (uiDispatcher != null)
					uiDispatcher.InvokeAsync(RemoveUI);
			}
		}

		// ──────────────────────────────────────────────────────────────────────
		// Bar-close evaluation
		// ──────────────────────────────────────────────────────────────────────

		protected override void OnBarUpdate()
		{
			if (State != State.Realtime) return;
			if (BarsInProgress != 0) return;
			if (CurrentBar < 1) return;
			if (!buyArmed && !sellArmed) return;

			// Which index holds the just-closed bar depends on the Calculate mode:
			// OnBarClose → this update IS the closed bar (index 0);
			// OnEachTick / OnPriceChange → evaluate once on the first tick of the next bar (index 1).
			int closedBar;
			if (Calculate == Calculate.OnBarClose)
				closedBar = 0;
			else
			{
				if (!IsFirstTickOfBar) return;
				closedBar = 1;
			}

			double o = Open[closedBar], h = High[closedBar], l = Low[closedBar], c = Close[closedBar];
			double range = h - l;
			if (range <= 0)
			{
				Diag("Bar skipped: zero range (O=" + o + " H=" + h + " L=" + l + " C=" + c + ")");
				return;
			}

			double tickSize = Instrument.MasterInstrument.TickSize;

			// Where the close sits in the bar's full range: 100 = closed on the high, 0 = on the low.
			double closeFromLowPct  = (c - l) / range * 100.0;
			double closeFromHighPct = (h - c) / range * 100.0;

			// Direction: open/close relationship, but when close == open (common on tick bars
			// that open and close at the same price) fall back to where the close sits in the
			// range — a doji closing on its low is a down bar, on its high an up bar.
			bool closedUp   = c > o || (c == o && closeFromLowPct  >  50.0);
			bool closedDown = c < o || (c == o && closeFromHighPct >= 50.0);

			if (buyArmed)
			{
				if (!closedUp)
					Diag("BUY UP: bar not an up-close (O=" + o + " C=" + c + ") — no order.");
				else if (closeFromLowPct < MinClosePercent)
					Diag("BUY UP: close at " + closeFromLowPct.ToString("F1") + "% of range, needs >= " + MinClosePercent + "% — no order.");
				else
				{
					double stopPrice = Instrument.MasterInstrument.RoundToTickSize(h + StopOffsetTicks * tickSize);
					Diag("BUY UP: qualified (close at " + closeFromLowPct.ToString("F1") + "% of range) — buy stop @ " + stopPrice);
					PlaceEntry(true, stopPrice);
					if (!ReArmAfterOrder)
					{
						buyArmed = false;
						RefreshButtonVisuals();
					}
				}
			}

			if (sellArmed)
			{
				if (!closedDown)
					Diag("SELL DN: bar not a down-close (O=" + o + " C=" + c + ") — no order.");
				else if (closeFromHighPct < MinClosePercent)
					Diag("SELL DN: close at " + closeFromHighPct.ToString("F1") + "% down the range, needs >= " + MinClosePercent + "% — no order.");
				else
				{
					double stopPrice = Instrument.MasterInstrument.RoundToTickSize(l - StopOffsetTicks * tickSize);
					Diag("SELL DN: qualified (close at " + closeFromHighPct.ToString("F1") + "% down the range) — sell stop @ " + stopPrice);
					PlaceEntry(false, stopPrice);
					if (!ReArmAfterOrder)
					{
						sellArmed = false;
						RefreshButtonVisuals();
					}
				}
			}
		}

		// Prints evaluation details to the NinjaScript Output window while armed, so a
		// bar that doesn't fire shows exactly which condition blocked it.
		private void Diag(string message)
		{
			if (ShowDiagnostics)
				Print(Name + " " + Time[0].ToString("HH:mm:ss") + " | " + message);
		}

		// ──────────────────────────────────────────────────────────────────────
		// Order placement
		// ──────────────────────────────────────────────────────────────────────

		private void PlaceEntry(bool isBuy, double stopPrice)
		{
			Account acct = ResolveAccount();
			if (acct == null)
			{
				Diag("ORDER FAILED: no account available (AccountName='" + AccountName + "').");
				Log("EvansBarStopEntry: no account available to place order.", NinjaTrader.Cbi.LogLevel.Error);
				return;
			}

			try
			{
				// A buy stop must rest above the market and a sell stop below it. If price has
				// already run through the level when the bar closed, the stop would be
				// rejected — optionally chase with a market order instead.
				double ask = GetCurrentAsk();
				double bid = GetCurrentBid();
				if (ask <= 0) ask = Close[0];
				if (bid <= 0) bid = Close[0];

				bool alreadyPast = isBuy ? ask >= stopPrice : bid <= stopPrice;
				if (alreadyPast)
				{
					if (ChaseWithMarket)
					{
						Diag("Market already past " + (isBuy ? "buy" : "sell") + " stop " + stopPrice
							+ " (bid=" + bid + " ask=" + ask + ") — entering at MARKET on " + acct.Name + ".");
						SubmitMarket(acct, isBuy, OrderQuantity);
						Log("EvansBarStopEntry [" + acct.Name + "]: market already past "
							+ (isBuy ? "buy" : "sell") + " stop " + stopPrice + " — entered at market.",
							NinjaTrader.Cbi.LogLevel.Information);
					}
					else
					{
						Diag("Market already past " + (isBuy ? "buy" : "sell") + " stop " + stopPrice
							+ " (bid=" + bid + " ask=" + ask + ") — SKIPPED, chase disabled.");
						Log("EvansBarStopEntry [" + acct.Name + "]: market already past "
							+ (isBuy ? "buy" : "sell") + " stop " + stopPrice + " — order skipped (chase disabled).",
							NinjaTrader.Cbi.LogLevel.Warning);
					}
					return;
				}

				OrderAction action = isBuy ? OrderAction.Buy : OrderAction.SellShort;
				Order order = acct.CreateOrder(Instrument, action, OrderType.StopMarket, OrderEntry.Automated,
					TimeInForce.Day, OrderQuantity, 0.0, stopPrice, string.Empty,
					"EvansBarStop " + (isBuy ? "BuyUp" : "SellDn"), Core.Globals.MaxDate, null);

				lock (trackLock) { trackedEntryOrders[order.OrderId] = isBuy; }

				acct.Submit(new[] { order });
				Diag("Submitted " + (isBuy ? "BUY" : "SELL") + " stop " + OrderQuantity + " @ " + stopPrice + " on " + acct.Name + ".");
			}
			catch (Exception ex)
			{
				Diag("ORDER ERROR: " + ex.Message);
				Log("EvansBarStopEntry place-order error: " + ex.Message, NinjaTrader.Cbi.LogLevel.Error);
			}
		}

		private void SubmitMarket(Account acct, bool isBuy, int qty)
		{
			try
			{
				OrderAction action = isBuy ? OrderAction.Buy : OrderAction.SellShort;
				Order order = acct.CreateOrder(Instrument, action, OrderType.Market, OrderEntry.Automated,
					TimeInForce.Day, qty, 0.0, 0.0, string.Empty,
					"EvansBarStop Mkt" + (isBuy ? "Buy" : "Sell"), Core.Globals.MaxDate, null);
				acct.Submit(new[] { order });
			}
			catch (Exception ex)
			{
				Log("EvansBarStopEntry market-order error: " + ex.Message, NinjaTrader.Cbi.LogLevel.Error);
			}
		}

		// Rejected entry stop → optionally chase with a market order. Terminal states clean
		// up tracking so the dictionary never grows unbounded.
		private void OnAccountOrderUpdate(object sender, OrderEventArgs e)
		{
			if (e.Order == null) return;

			bool isBuy;
			lock (trackLock)
			{
				if (!trackedEntryOrders.TryGetValue(e.Order.OrderId, out isBuy)) return;

				var st = e.Order.OrderState;
				if (st == OrderState.Filled || st == OrderState.Cancelled)
				{
					trackedEntryOrders.Remove(e.Order.OrderId);
					return;
				}
				if (st != OrderState.Rejected) return;
				trackedEntryOrders.Remove(e.Order.OrderId);
			}

			if (!ChaseWithMarket) return;
			var acct = sender as Account;
			if (acct == null) return;

			Log("EvansBarStopEntry [" + acct.Name + "]: entry stop rejected — chasing with market order.",
				NinjaTrader.Cbi.LogLevel.Warning);
			SubmitMarket(acct, isBuy, e.Order.Quantity > 0 ? e.Order.Quantity : OrderQuantity);
		}

		// Cancels every still-working entry stop this indicator placed, on all subscribed accounts.
		private void CancelTrackedEntryOrders()
		{
			List<string> ids;
			lock (trackLock)
			{
				if (trackedEntryOrders.Count == 0) return;
				ids = new List<string>(trackedEntryOrders.Keys);
			}

			foreach (var acct in subscribedAccounts)
			{
				var toCancel = new List<Order>();
				try
				{
					foreach (Order order in acct.Orders)
					{
						if (order == null) continue;
						if (order.OrderState != OrderState.Accepted && order.OrderState != OrderState.Working) continue;
						if (ids.Contains(order.OrderId))
							toCancel.Add(order);
					}
					if (toCancel.Count > 0)
						acct.Cancel(toCancel.ToArray());
				}
				catch (Exception ex)
				{
					Log("EvansBarStopEntry cancel error: " + ex.Message, NinjaTrader.Cbi.LogLevel.Error);
				}
			}
		}

		// ──────────────────────────────────────────────────────────────────────
		// Account handling
		// ──────────────────────────────────────────────────────────────────────

		private void SubscribeToAccounts()
		{
			lock (Account.All)
			{
				foreach (Account acct in Account.All)
				{
					if (acct.Name == "Backtest" || acct.Name == "Playback") continue;
					acct.OrderUpdate += OnAccountOrderUpdate;
					subscribedAccounts.Add(acct);
				}
			}
		}

		private void UnsubscribeFromAccounts()
		{
			foreach (var acct in subscribedAccounts)
			{
				try { acct.OrderUpdate -= OnAccountOrderUpdate; } catch { }
			}
			subscribedAccounts.Clear();
		}

		// Priority: the AccountName property when set (explicit override) → the account
		// selected in Chart Trader → the first connected account.
		private Account ResolveAccount()
		{
			if (!string.IsNullOrWhiteSpace(AccountName))
			{
				foreach (var a in subscribedAccounts)
					if (a.Name == AccountName) return a;
				return null;
			}

			var ctAcct = chartTraderAccount;
			if (ctAcct != null) return ctAcct;

			var connected = subscribedAccounts.FirstOrDefault(a =>
				a.Connection != null && a.Connection.Status == ConnectionStatus.Connected);
			if (connected != null) return connected;

			return subscribedAccounts.Count > 0 ? subscribedAccounts[0] : null;
		}

		// ──────────────────────────────────────────────────────────────────────
		// On-chart button panel (UI thread only)
		// ──────────────────────────────────────────────────────────────────────

		private void CreateUI()
		{
			try
			{
				if (uiPanel != null || ChartControl == null) return;

				// Hook Chart Trader's account selector so orders go to whatever account
				// the user has selected there. Cached into chartTraderAccount because WPF
				// controls can't be read from the data thread at order time.
				try
				{
					var chartWindow = Window.GetWindow(ChartControl.Parent);
					if (chartWindow != null)
					{
						chartTraderSelector = chartWindow.FindFirst("ChartTraderControlAccountSelector") as NinjaTrader.Gui.Tools.AccountSelector;
						if (chartTraderSelector != null)
						{
							chartTraderAccount = chartTraderSelector.SelectedAccount;
							chartTraderSelector.SelectionChanged += OnChartTraderAccountChanged;
						}
					}
				}
				catch { }

				chartGrid = ChartControl.Parent as Grid;
				if (chartGrid == null)
				{
					// Walk up until a Grid ancestor is found.
					DependencyObject cur = ChartControl;
					while (cur != null && !(cur is Grid))
						cur = System.Windows.Media.VisualTreeHelper.GetParent(cur);
					chartGrid = cur as Grid;
				}
				if (chartGrid == null) return;

				var stack = new StackPanel { Orientation = Orientation.Horizontal };

				gripText = new TextBlock
				{
					Text				= "☰",
					FontSize			= Math.Max(10, ButtonFontSize),
					Foreground			= ButtonTextBrush,
					Background			= Brushes.Transparent,
					VerticalAlignment	= VerticalAlignment.Center,
					Padding				= new Thickness(6, 0, 6, 0),
					Cursor				= Cursors.SizeAll,
					ToolTip				= "Drag to move"
				};
				gripText.MouseLeftButtonDown += OnGripMouseDown;
				gripText.MouseMove           += OnGripMouseMove;
				gripText.MouseLeftButtonUp   += OnGripMouseUp;
				stack.Children.Add(gripText);

				buyButton    = MakeButton("BUY UP",  BuyButtonBrush);
				sellButton   = MakeButton("SELL DN", SellButtonBrush);
				cancelButton = MakeButton("CXL",     Brushes.DimGray);
				cancelButton.Width = Math.Max(36, ButtonWidth / 2);

				buyButton.Click    += (s, e) => { buyArmed  = !buyArmed;  RefreshButtonVisuals(); };
				sellButton.Click   += (s, e) => { sellArmed = !sellArmed; RefreshButtonVisuals(); };
				cancelButton.Click += (s, e) =>
				{
					buyArmed  = false;
					sellArmed = false;
					RefreshButtonVisuals();
					CancelTrackedEntryOrders();
				};

				stack.Children.Add(buyButton);
				stack.Children.Add(sellButton);
				stack.Children.Add(cancelButton);

				uiPanel = new Border
				{
					Child				= stack,
					Background			= new SolidColorBrush(Color.FromArgb(160, 20, 20, 20)),
					BorderBrush			= Brushes.Gray,
					BorderThickness		= new Thickness(1),
					CornerRadius		= new CornerRadius(4),
					Padding				= new Thickness(2),
					HorizontalAlignment	= HorizontalAlignment.Left,
					VerticalAlignment	= VerticalAlignment.Top,
					Margin				= new Thickness(Math.Max(0, PanelPosX), Math.Max(0, PanelPosY), 0, 0),
					Opacity				= Math.Max(0.2, Math.Min(100, PanelOpacity) / 100.0)
				};

				Grid.SetRow(uiPanel, 0);
				Grid.SetColumn(uiPanel, 0);
				if (chartGrid.RowDefinitions.Count > 1)    Grid.SetRowSpan(uiPanel, chartGrid.RowDefinitions.Count);
				if (chartGrid.ColumnDefinitions.Count > 1) Grid.SetColumnSpan(uiPanel, chartGrid.ColumnDefinitions.Count);
				System.Windows.Controls.Panel.SetZIndex(uiPanel, 1000);

				chartGrid.Children.Add(uiPanel);
				RefreshButtonVisuals();
			}
			catch (Exception ex)
			{
				Log("EvansBarStopEntry UI error: " + ex.Message, NinjaTrader.Cbi.LogLevel.Error);
			}
		}

		private Button MakeButton(string text, System.Windows.Media.Brush background)
		{
			return new Button
			{
				Content		= text,
				Width		= Math.Max(40, ButtonWidth),
				Height		= Math.Max(20, ButtonHeight),
				FontSize	= Math.Max(8, ButtonFontSize),
				FontWeight	= FontWeights.Bold,
				Foreground	= ButtonTextBrush,
				Background	= background,
				Margin		= new Thickness(2),
				Focusable	= false
			};
		}

		private void RemoveUI()
		{
			try
			{
				if (chartTraderSelector != null)
				{
					chartTraderSelector.SelectionChanged -= OnChartTraderAccountChanged;
					chartTraderSelector = null;
				}
				if (chartGrid != null && uiPanel != null)
					chartGrid.Children.Remove(uiPanel);
				uiPanel   = null;
				chartGrid = null;
			}
			catch { }
		}

		private void OnChartTraderAccountChanged(object sender, SelectionChangedEventArgs e)
		{
			chartTraderAccount = chartTraderSelector != null ? chartTraderSelector.SelectedAccount : null;
		}

		// Safe to call from any thread — marshals to the UI dispatcher.
		private void RefreshButtonVisuals()
		{
			if (uiDispatcher == null) return;
			uiDispatcher.InvokeAsync(() =>
			{
				if (buyButton == null || sellButton == null) return;
				buyButton.Background  = buyArmed  ? ArmedBrush : BuyButtonBrush;
				buyButton.Content     = buyArmed  ? "BUY UP ●"  : "BUY UP";
				sellButton.Background = sellArmed ? ArmedBrush : SellButtonBrush;
				sellButton.Content    = sellArmed ? "SELL DN ●" : "SELL DN";
			});
		}

		// ── Panel dragging via the ☰ grip ──

		private void OnGripMouseDown(object sender, MouseButtonEventArgs e)
		{
			if (uiPanel == null || chartGrid == null) return;
			isDraggingPanel      = true;
			panelDragStart       = e.GetPosition(chartGrid);
			panelDragStartMargin = uiPanel.Margin;
			gripText.CaptureMouse();
			e.Handled = true;
		}

		private void OnGripMouseMove(object sender, MouseEventArgs e)
		{
			if (!isDraggingPanel || uiPanel == null || chartGrid == null) return;
			var pos = e.GetPosition(chartGrid);
			double newLeft = Math.Max(0, panelDragStartMargin.Left + (pos.X - panelDragStart.X));
			double newTop  = Math.Max(0, panelDragStartMargin.Top  + (pos.Y - panelDragStart.Y));
			uiPanel.Margin = new Thickness(newLeft, newTop, 0, 0);
			e.Handled = true;
		}

		private void OnGripMouseUp(object sender, MouseButtonEventArgs e)
		{
			if (!isDraggingPanel) return;
			isDraggingPanel = false;
			gripText.ReleaseMouseCapture();
			if (uiPanel != null)
			{
				// Persist so the panel comes back where it was left.
				PanelPosX = uiPanel.Margin.Left;
				PanelPosY = uiPanel.Margin.Top;
			}
			e.Handled = true;
		}

		// ──────────────────────────────────────────────────────────────────────
		// Properties
		// ──────────────────────────────────────────────────────────────────────

		// ── Group 1: Entry Settings ──

		[NinjaScriptProperty]
		[Range(1, 500)]
		[Display(Name = "Order Quantity", Description = "Contracts per entry order.", Order = 1, GroupName = "1. Entry Settings")]
		public int OrderQuantity { get; set; }

		[NinjaScriptProperty]
		[Range(0, 500)]
		[Display(Name = "Stop Offset (Ticks)", Description = "How many ticks above the high (buy) / below the low (sell) the stop entry is placed.", Order = 2, GroupName = "1. Entry Settings")]
		public int StopOffsetTicks { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 100.0)]
		[Display(Name = "Min Close Position (%)", Description = "Where the close must sit within the bar's full range to qualify. 50 = a bull bar must close in its upper half (bear bar in its lower half).", Order = 3, GroupName = "1. Entry Settings")]
		public double MinClosePercent { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Market If Missed/Rejected", Description = "If price has already run past the stop level at placement time, or the stop order is rejected, enter with a market order instead.", Order = 4, GroupName = "1. Entry Settings")]
		public bool ChaseWithMarket { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Re-Arm After Order", Description = "Keep the button armed after an order is placed so every following qualifying bar also places an order. Off = one order per click.", Order = 5, GroupName = "1. Entry Settings")]
		public bool ReArmAfterOrder { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Account", Description = "Optional override. Leave blank to use the account selected in Chart Trader (falls back to the first connected account if Chart Trader is off).", Order = 6, GroupName = "1. Entry Settings")]
		public string AccountName { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Print Diagnostics", Description = "Print each armed bar-close evaluation (and why it did or didn't fire) to the NinjaScript Output window.", Order = 7, GroupName = "1. Entry Settings")]
		public bool ShowDiagnostics { get; set; }

		// ── Group 2: Buttons ──

		[NinjaScriptProperty]
		[Range(40, 300)]
		[Display(Name = "Button Width", Order = 1, GroupName = "2. Buttons")]
		public int ButtonWidth { get; set; }

		[NinjaScriptProperty]
		[Range(20, 120)]
		[Display(Name = "Button Height", Order = 2, GroupName = "2. Buttons")]
		public int ButtonHeight { get; set; }

		[NinjaScriptProperty]
		[Range(8, 48)]
		[Display(Name = "Button Font Size", Order = 3, GroupName = "2. Buttons")]
		public int ButtonFontSize { get; set; }

		[NinjaScriptProperty]
		[Range(20, 100)]
		[Display(Name = "Panel Opacity (%)", Order = 4, GroupName = "2. Buttons")]
		public int PanelOpacity { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 10000.0)]
		[Display(Name = "Panel X", Description = "Horizontal position of the button panel (pixels from the chart's left edge). Updated automatically when the panel is dragged.", Order = 5, GroupName = "2. Buttons")]
		public double PanelPosX { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 10000.0)]
		[Display(Name = "Panel Y", Description = "Vertical position of the button panel (pixels from the chart's top edge). Updated automatically when the panel is dragged.", Order = 6, GroupName = "2. Buttons")]
		public double PanelPosY { get; set; }

		[XmlIgnore]
		[Display(Name = "Buy Button Color", Order = 7, GroupName = "2. Buttons")]
		public System.Windows.Media.Brush BuyButtonBrush { get; set; }
		[NinjaScriptProperty][Browsable(false)]
		public string BuyButtonBrushSerialize
		{
			get { return Serialize.BrushToString(BuyButtonBrush); }
			set { BuyButtonBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Sell Button Color", Order = 8, GroupName = "2. Buttons")]
		public System.Windows.Media.Brush SellButtonBrush { get; set; }
		[NinjaScriptProperty][Browsable(false)]
		public string SellButtonBrushSerialize
		{
			get { return Serialize.BrushToString(SellButtonBrush); }
			set { SellButtonBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Armed Color", Description = "Button background while armed.", Order = 9, GroupName = "2. Buttons")]
		public System.Windows.Media.Brush ArmedBrush { get; set; }
		[NinjaScriptProperty][Browsable(false)]
		public string ArmedBrushSerialize
		{
			get { return Serialize.BrushToString(ArmedBrush); }
			set { ArmedBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Button Text Color", Order = 10, GroupName = "2. Buttons")]
		public System.Windows.Media.Brush ButtonTextBrush { get; set; }
		[NinjaScriptProperty][Browsable(false)]
		public string ButtonTextBrushSerialize
		{
			get { return Serialize.BrushToString(ButtonTextBrush); }
			set { ButtonTextBrush = Serialize.StringToBrush(value); }
		}
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.EvansBarStopEntry[] cacheEvansBarStopEntry;
		public Evan.EvansBarStopEntry EvansBarStopEntry(int orderQuantity, int stopOffsetTicks, double minClosePercent, bool chaseWithMarket, bool reArmAfterOrder, string accountName, bool showDiagnostics, int buttonWidth, int buttonHeight, int buttonFontSize, int panelOpacity, double panelPosX, double panelPosY, string buyButtonBrushSerialize, string sellButtonBrushSerialize, string armedBrushSerialize, string buttonTextBrushSerialize)
		{
			return EvansBarStopEntry(Input, orderQuantity, stopOffsetTicks, minClosePercent, chaseWithMarket, reArmAfterOrder, accountName, showDiagnostics, buttonWidth, buttonHeight, buttonFontSize, panelOpacity, panelPosX, panelPosY, buyButtonBrushSerialize, sellButtonBrushSerialize, armedBrushSerialize, buttonTextBrushSerialize);
		}

		public Evan.EvansBarStopEntry EvansBarStopEntry(ISeries<double> input, int orderQuantity, int stopOffsetTicks, double minClosePercent, bool chaseWithMarket, bool reArmAfterOrder, string accountName, bool showDiagnostics, int buttonWidth, int buttonHeight, int buttonFontSize, int panelOpacity, double panelPosX, double panelPosY, string buyButtonBrushSerialize, string sellButtonBrushSerialize, string armedBrushSerialize, string buttonTextBrushSerialize)
		{
			if (cacheEvansBarStopEntry != null)
				for (int idx = 0; idx < cacheEvansBarStopEntry.Length; idx++)
					if (cacheEvansBarStopEntry[idx] != null && cacheEvansBarStopEntry[idx].OrderQuantity == orderQuantity && cacheEvansBarStopEntry[idx].StopOffsetTicks == stopOffsetTicks && cacheEvansBarStopEntry[idx].MinClosePercent == minClosePercent && cacheEvansBarStopEntry[idx].ChaseWithMarket == chaseWithMarket && cacheEvansBarStopEntry[idx].ReArmAfterOrder == reArmAfterOrder && cacheEvansBarStopEntry[idx].AccountName == accountName && cacheEvansBarStopEntry[idx].ShowDiagnostics == showDiagnostics && cacheEvansBarStopEntry[idx].ButtonWidth == buttonWidth && cacheEvansBarStopEntry[idx].ButtonHeight == buttonHeight && cacheEvansBarStopEntry[idx].ButtonFontSize == buttonFontSize && cacheEvansBarStopEntry[idx].PanelOpacity == panelOpacity && cacheEvansBarStopEntry[idx].PanelPosX == panelPosX && cacheEvansBarStopEntry[idx].PanelPosY == panelPosY && cacheEvansBarStopEntry[idx].BuyButtonBrushSerialize == buyButtonBrushSerialize && cacheEvansBarStopEntry[idx].SellButtonBrushSerialize == sellButtonBrushSerialize && cacheEvansBarStopEntry[idx].ArmedBrushSerialize == armedBrushSerialize && cacheEvansBarStopEntry[idx].ButtonTextBrushSerialize == buttonTextBrushSerialize && cacheEvansBarStopEntry[idx].EqualsInput(input))
						return cacheEvansBarStopEntry[idx];
			return CacheIndicator<Evan.EvansBarStopEntry>(new Evan.EvansBarStopEntry(){ OrderQuantity = orderQuantity, StopOffsetTicks = stopOffsetTicks, MinClosePercent = minClosePercent, ChaseWithMarket = chaseWithMarket, ReArmAfterOrder = reArmAfterOrder, AccountName = accountName, ShowDiagnostics = showDiagnostics, ButtonWidth = buttonWidth, ButtonHeight = buttonHeight, ButtonFontSize = buttonFontSize, PanelOpacity = panelOpacity, PanelPosX = panelPosX, PanelPosY = panelPosY, BuyButtonBrushSerialize = buyButtonBrushSerialize, SellButtonBrushSerialize = sellButtonBrushSerialize, ArmedBrushSerialize = armedBrushSerialize, ButtonTextBrushSerialize = buttonTextBrushSerialize }, input, ref cacheEvansBarStopEntry);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.EvansBarStopEntry EvansBarStopEntry(int orderQuantity, int stopOffsetTicks, double minClosePercent, bool chaseWithMarket, bool reArmAfterOrder, string accountName, bool showDiagnostics, int buttonWidth, int buttonHeight, int buttonFontSize, int panelOpacity, double panelPosX, double panelPosY, string buyButtonBrushSerialize, string sellButtonBrushSerialize, string armedBrushSerialize, string buttonTextBrushSerialize)
		{
			return indicator.EvansBarStopEntry(Input, orderQuantity, stopOffsetTicks, minClosePercent, chaseWithMarket, reArmAfterOrder, accountName, showDiagnostics, buttonWidth, buttonHeight, buttonFontSize, panelOpacity, panelPosX, panelPosY, buyButtonBrushSerialize, sellButtonBrushSerialize, armedBrushSerialize, buttonTextBrushSerialize);
		}

		public Indicators.Evan.EvansBarStopEntry EvansBarStopEntry(ISeries<double> input , int orderQuantity, int stopOffsetTicks, double minClosePercent, bool chaseWithMarket, bool reArmAfterOrder, string accountName, bool showDiagnostics, int buttonWidth, int buttonHeight, int buttonFontSize, int panelOpacity, double panelPosX, double panelPosY, string buyButtonBrushSerialize, string sellButtonBrushSerialize, string armedBrushSerialize, string buttonTextBrushSerialize)
		{
			return indicator.EvansBarStopEntry(input, orderQuantity, stopOffsetTicks, minClosePercent, chaseWithMarket, reArmAfterOrder, accountName, showDiagnostics, buttonWidth, buttonHeight, buttonFontSize, panelOpacity, panelPosX, panelPosY, buyButtonBrushSerialize, sellButtonBrushSerialize, armedBrushSerialize, buttonTextBrushSerialize);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.EvansBarStopEntry EvansBarStopEntry(int orderQuantity, int stopOffsetTicks, double minClosePercent, bool chaseWithMarket, bool reArmAfterOrder, string accountName, bool showDiagnostics, int buttonWidth, int buttonHeight, int buttonFontSize, int panelOpacity, double panelPosX, double panelPosY, string buyButtonBrushSerialize, string sellButtonBrushSerialize, string armedBrushSerialize, string buttonTextBrushSerialize)
		{
			return indicator.EvansBarStopEntry(Input, orderQuantity, stopOffsetTicks, minClosePercent, chaseWithMarket, reArmAfterOrder, accountName, showDiagnostics, buttonWidth, buttonHeight, buttonFontSize, panelOpacity, panelPosX, panelPosY, buyButtonBrushSerialize, sellButtonBrushSerialize, armedBrushSerialize, buttonTextBrushSerialize);
		}

		public Indicators.Evan.EvansBarStopEntry EvansBarStopEntry(ISeries<double> input , int orderQuantity, int stopOffsetTicks, double minClosePercent, bool chaseWithMarket, bool reArmAfterOrder, string accountName, bool showDiagnostics, int buttonWidth, int buttonHeight, int buttonFontSize, int panelOpacity, double panelPosX, double panelPosY, string buyButtonBrushSerialize, string sellButtonBrushSerialize, string armedBrushSerialize, string buttonTextBrushSerialize)
		{
			return indicator.EvansBarStopEntry(input, orderQuantity, stopOffsetTicks, minClosePercent, chaseWithMarket, reArmAfterOrder, accountName, showDiagnostics, buttonWidth, buttonHeight, buttonFontSize, panelOpacity, panelPosX, panelPosY, buyButtonBrushSerialize, sellButtonBrushSerialize, armedBrushSerialize, buttonTextBrushSerialize);
		}
	}
}

#endregion
