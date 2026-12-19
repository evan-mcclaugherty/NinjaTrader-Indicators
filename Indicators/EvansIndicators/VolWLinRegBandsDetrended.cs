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
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;
using SharpDX;
using SharpDX.Direct2D1;
#endregion

// Stage: visual-analysis companion to VolWLinRegBands. Draws its own panel where the
// regression line is a flat, horizontal zero line and price candles are shown relative to
// it (candle value = real OHLC minus that bar's regression value) — so the dominant trend
// slope is removed and what's left to look at is how price behaves around the channel.
// Deliberately its OWN panel, not an overlay on the real price chart: Chart Trader, order
// placement, and TradePnLTracker's flags are all tied to a real price-backed panel and
// won't work on this custom-rendered one — this is an analysis view, not where you click to
// trade.
//
// Computes the regression itself via RegressionCalculator (a plain C# port of the same
// algorithm VolWLinRegBands/VolWLinRegBandsFeed use — see that file), driven directly from
// this indicator's own OnBarUpdate, rather than hosting a separate VolWLinRegBandsFeed child
// Indicator. That headless-child approach was tried first and its OnBarUpdate never actually
// fired — confirmed via diagnostic logging across two different hosting attempts — so the
// calculation was pulled out to something that doesn't depend on NinjaScript's engine calling
// a second object's OnBarUpdate at all. VolWLinRegBands.cs itself is completely untouched.
//
// The channel-grid line properties below (Whole/Half/Third/.../Middle — color, dash style,
// width, opacity, visible) intentionally mirror VolWLinRegBands' own property names, groups,
// and defaults 1:1, so the two indicators feel the same to configure. The one thing NOT
// ported is VolWLinRegBands' triple-click "highlight a line" mouse interaction — that's wired
// to the real price chart's hit-testing and is a separate, orthogonal feature from line
// styling.
namespace NinjaTrader.NinjaScript.Indicators.Evan
{
	[CategoryOrder("Parameters", 1)]
	[CategoryOrder("Regression", 2)]
	[CategoryOrder("Candles", 3)]
	[CategoryOrder("Whole (1, 2, 3...)", 4)]
	[CategoryOrder("1/2", 5)]
	[CategoryOrder("1/3", 6)]
	[CategoryOrder("2/3", 7)]
	[CategoryOrder("1/4", 8)]
	[CategoryOrder("3/4", 9)]
	[CategoryOrder("1/6", 10)]
	[CategoryOrder("5/6", 11)]
	[CategoryOrder("1/8", 12)]
	[CategoryOrder("3/8", 13)]
	[CategoryOrder("5/8", 14)]
	[CategoryOrder("7/8", 15)]
	[CategoryOrder("Middle Lines", 16)]
	public class VolWLinRegBandsDetrended : Indicator
	{
		private readonly RegressionCalculator calc = new RegressionCalculator();

		// Per-bar detrended OHLC + that bar's std dev, absolute-bar-indexed (same convention
		// VolWLinRegBands itself uses for regValues/stdValues).
		private double[] dOpen;
		private double[] dHigh;
		private double[] dLow;
		private double[] dClose;
		private double[] sdAtBar;
		private DateTime[] barTime;
		private int arraySize;
		// Highest index actually written to in the arrays above — needed because when
		// UseSecondaryBarsForDisplay is on, these arrays are indexed by the secondary series'
		// bar count, not ChartBars/the primary series', so time-based lookups (see
		// GetVisibleDisplayBarRange) need to know how far the populated data actually goes.
		private int lastDisplayBar = -1;

		// Running Heikin-Ashi state — each bar's HA open depends on the PRIOR bar's HA open
		// and close, so (unlike everything else here) this can't be recomputed from a single
		// bar in isolation. Safe as plain instance fields because primary-series bars are
		// always processed strictly in order.
		private double haRunningOpen = double.NaN;
		private double haRunningClose = double.NaN;
		// This bar's HA open, fixed once at IsFirstTickOfBar and held steady across every
		// later tick of the same still-forming bar. Needed now that Calculate is OnPriceChange:
		// without it, recomputing haOpen from haRunningOpen/haRunningClose on every tick would
		// have those feed back into themselves mid-bar (they're also updated every tick, for the
		// live high/low/close), making the open drift within a single forming bar instead of
		// staying fixed like real Heikin-Ashi.
		private double curBarHaOpen = double.NaN;
		// True when the series the candles are drawn from ALREADY contains real Heikin-Ashi
		// values straight from NinjaTrader's own engine, so OnBarUpdate must skip re-applying
		// our own HA formula on top of them. Two ways that happens: the display series was
		// added via AddHeikenAshi (State.Configure), or the chart's OWN primary bars type is
		// set to Heikin-Ashi (checked in State.DataLoaded) — in that second case Open[0]/
		// Close[0] arrive pre-transformed no matter what this indicator does.
		private bool sourceIsNativeHeikinAshi = false;

		#region DX resources
		private SharpDX.Direct2D1.Brush dxUp;
		private SharpDX.Direct2D1.Brush dxDown;
		private SharpDX.Direct2D1.Brush dxZeroLine;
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

		private StrokeStyle ssZeroLine;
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
		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "Visual-analysis companion to VolWLinRegBands: its own panel, showing price candles minus that bar's regression value, so the regression line is a flat horizontal zero-line instead of sloped. Not a trading panel — Chart Trader and order placement don't attach to this custom-drawn panel, only to the real price chart.";
				Name = "VolWLinRegBandsDetrended";
				// OnPriceChange (same as VolWLinRegBands itself) so the rightmost bar updates
				// live as price moves, instead of only refreshing once the bar actually closes.
				Calculate = Calculate.OnPriceChange;
				IsOverlay = false;
				DisplayInDataBox = false;
				PaintPriceMarkers = false;
				IsSuspendedWhileInactive = true;
				// This panel is 100% custom-rendered via OnRender (DirectX) rather than through
				// NinjaScript's standard Plot pipeline, so the ordinary Values-driven autoscale
				// never actually engaged — confirmed via diagnostic: chartScale stayed pinned
				// near [0,0] regardless of what Values[] contained. IsAutoScale + overriding
				// OnCalculateMinMax is NinjaTrader's supported mechanism for exactly this case
				// (same pattern @ZigZag.cs uses for its own custom-drawn extremes).
				IsAutoScale = true;

				LengthMode = LengthUnit.CalendarDays;
				Length = 180;
				VolumeWeighted = false;
				StdDevBands = SdBandCount.Three;
				Visibility = BandVisibility.Both;

				// Off by default: single-series behavior, identical to before this existed. When
				// on, the PRIMARY series (whatever resolution the chart itself is set to) still
				// drives the regression exactly as always, but candles are drawn from a FINER
				// secondary series instead of the primary one — e.g. primary = 60 min (keeps the
				// regression window small regardless of how much history is loaded), secondary =
				// 15 min (what you actually look at). This is the reverse of the usual multi-
				// series pattern (normally you'd add a coarser series for a slow-moving overlay
				// on a fine chart) because here the CHART itself is already the coarse series.

				// Heikin-Ashi by default, matching how this panel has always looked. Lives in the
				// Parameters group (not Candles) so it sits directly above the secondary-bars
				// settings it interacts with — picking Regular here changes which kind of
				// secondary series gets added below, so the two belong side by side.
				CandleType = CandleDisplayType.HeikinAshi;
				UseSecondaryBarsForDisplay = false;
				SecondaryPeriodType = BarsPeriodType.Minute;
				SecondaryPeriodValue = 15;

				UpBrush = Brushes.LimeGreen;
				DownBrush = Brushes.OrangeRed;
				WickWidth = 1;

				ShowDiagnostics = false;

				// Zero (regression) line defaults
				ZeroLineBrush = Brushes.Cyan;
				ZeroLineDashStyle = DashStyleHelper.Dash;
				ZeroLineWidth = 3;
				ZeroLineOpacity = 1.0;
				ZeroLineVisible = true;

				// Band line defaults — mirrors VolWLinRegBands' own defaults exactly.
				WholeBrush = Brushes.Cyan;
				WholeDashStyle = DashStyleHelper.Solid;
				WholeWidth = 2;
				WholeOpacity = 1.0;
				WholeVisible = true;

				HalfBrush = Brushes.Magenta;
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

				QuarterBrush = Brushes.Yellow;
				QuarterDashStyle = DashStyleHelper.Solid;
				QuarterWidth = 1;
				QuarterOpacity = 1.0;
				QuarterVisible = true;

				ThreeQuarterBrush = Brushes.Yellow;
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

				MiddleBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xB3, 0xFF, 0xB3));
				MiddleDashStyle = DashStyleHelper.Solid;
				MiddleWidth = 1;
				MiddleOpacity = 1.0;
				MiddleVisible = false;
			}
			else if (State == State.Configure)
			{
				if (UseSecondaryBarsForDisplay)
				{
					// Matched to the primary series' own instrument + trading-hours template
					// (not just left at instrument defaults) — otherwise the secondary series'
					// session boundaries can land in a different place than the primary/chart's,
					// which is exactly the kind of subtle bar-shape mismatch reported earlier.
					//
					// When Heikin-Ashi is wanted, AddHeikenAshi adds a series that NinjaTrader
					// itself transforms using its own HeikinAshiBarsType — real HA data straight
					// from the engine, not our own re-implementation of the formula. (Our own
					// version, used for single-series/UseSecondaryBarsForDisplay-off mode where
					// there's no way to add a second series at the primary's own resolution, is
					// now verified byte-for-byte against NinjaTrader's actual source, but native
					// is still strictly safer whenever it's available.)
					if (CandleType == CandleDisplayType.HeikinAshi)
					{
						AddHeikenAshi(Instrument.FullName, SecondaryPeriodType, SecondaryPeriodValue, BarsPeriod.MarketDataType, Bars.TradingHours.Name);
						sourceIsNativeHeikinAshi = true;
					}
					else
					{
						AddDataSeries(Instrument.FullName, new BarsPeriod { BarsPeriodType = SecondaryPeriodType, Value = SecondaryPeriodValue }, Bars.TradingHours.Name);
					}
				}
			}
			else if (State == State.DataLoaded)
			{
				calc.LengthMode = LengthMode;
				calc.Length = Length;
				calc.VolumeWeighted = VolumeWeighted;

				// Single-series mode reads the chart's OWN bars straight through, so if the chart
				// itself is set to a Heikin-Ashi bars type then Open[0]/Close[0] are ALREADY
				// HA-transformed by NinjaTrader before this indicator ever sees them. Applying our
				// formula on top would produce HA-of-HA. Nothing can recover real OHLC from that
				// series either, so Regular can't be honored here — see the CandleType description.
				if (!UseSecondaryBarsForDisplay && BarsArray[0]?.BarsPeriod != null
					&& BarsArray[0].BarsPeriod.BarsPeriodType == BarsPeriodType.HeikenAshi)
				{
					sourceIsNativeHeikinAshi = true;
					if (ShowDiagnostics)
						Print("VolWLinRegBandsDetrended: chart's own bars type is Heikin-Ashi — candles are HA regardless of the Candle Type setting. Switch the chart to a normal bars type (or use secondary display bars) to get Regular candles here.");
				}
			}
		}

		// Without this, the panel label shows the raw ToString() of every constructor
		// parameter (instrument, all the brush/style values, etc.) instead of just the name.
		public override string DisplayName => State == State.SetDefaults ? Name : string.Empty;

		private void EnsureArraySize(int needed)
		{
			if (dClose != null && arraySize >= needed) return;
			int newSize = Math.Max(needed, arraySize * 2);
			if (newSize < 4096) newSize = 4096;

			var nOpen = new double[newSize];
			var nHigh = new double[newSize];
			var nLow = new double[newSize];
			var nClose = new double[newSize];
			var nSd = new double[newSize];
			var nTime = new DateTime[newSize];
			if (dClose != null)
			{
				Array.Copy(dOpen, nOpen, arraySize);
				Array.Copy(dHigh, nHigh, arraySize);
				Array.Copy(dLow, nLow, arraySize);
				Array.Copy(dClose, nClose, arraySize);
				Array.Copy(sdAtBar, nSd, arraySize);
				Array.Copy(barTime, nTime, arraySize);
			}
			for (int i = arraySize; i < newSize; i++)
			{
				nOpen[i] = double.NaN;
				nHigh[i] = double.NaN;
				nLow[i] = double.NaN;
				nClose[i] = double.NaN;
				nSd[i] = double.NaN;
			}
			dOpen = nOpen; dHigh = nHigh; dLow = nLow; dClose = nClose; sdAtBar = nSd; barTime = nTime;
			arraySize = newSize;
		}

		private bool loggedFirstBar = false;

		protected override void OnBarUpdate()
		{
			try
			{
				// UseSecondaryBarsForDisplay off: BarsInProgress is always 0 (no secondary series
				// exists) and this one call drives both the regression and the candles below,
				// exactly like before this feature existed.
				//
				// UseSecondaryBarsForDisplay on: the PRIMARY series (BarsInProgress==0, whatever
				// resolution the chart itself is set to) drives the regression ONLY and returns
				// immediately. The SECONDARY series (BarsInProgress==1, the finer one) drives the
				// candles below, reading calc's latest value without re-Update()ing it — giving a
				// step function where every secondary bar within a primary bar's span shares that
				// one regression/std-dev value, same as VolWLinRegBands' own line looks when it's
				// attached to a coarser Data Series than the candles it's drawn over.
				if (UseSecondaryBarsForDisplay)
				{
					if (BarsInProgress == 0)
					{
						calc.Update(CurrentBar, Bars, Input, Volume, Time[0], IsFirstTickOfBar, State == State.Realtime);
						return;
					}
					if (BarsInProgress != 1)
						return;
				}
				else
				{
					calc.Update(CurrentBar, Bars, Input, Volume, Time[0], IsFirstTickOfBar, State == State.Realtime);
				}

				// Display series — the primary in single-series mode, or the secondary (finer)
				// one when UseSecondaryBarsForDisplay is on. Bare indexers are bound to whichever
				// series just triggered this call, so this code doesn't need to know which.
				EnsureArraySize(CurrentBar + 1);

				if (ShowDiagnostics && !loggedFirstBar)
				{
					loggedFirstBar = true;
					Print("VolWLinRegBandsDetrended: OnBarUpdate first fired OK. State=" + State + " CurrentBar=" + CurrentBar + " BarsInProgress=" + BarsInProgress);
				}

				barTime[CurrentBar] = Time[0];
				if (CurrentBar > lastDisplayBar) lastDisplayBar = CurrentBar;

				if (!calc.IsRegressionValueReady(0))
				{
					dOpen[CurrentBar] = double.NaN;
					dHigh[CurrentBar] = double.NaN;
					dLow[CurrentBar] = double.NaN;
					dClose[CurrentBar] = double.NaN;
					sdAtBar[CurrentBar] = double.NaN;
					return;
				}

				double reg = calc.GetRegressionValue(0);
				double sd = calc.GetStdDevValue(0);

				double srcOpen = Open[0], srcHigh = High[0], srcLow = Low[0], srcClose = Close[0];

				if (CandleType == CandleDisplayType.HeikinAshi && !sourceIsNativeHeikinAshi)
				{
					var masterInstrument = Instrument.MasterInstrument;

					if (IsFirstTickOfBar || double.IsNaN(curBarHaOpen))
						curBarHaOpen = double.IsNaN(haRunningOpen)
							? masterInstrument.RoundToTickSize((srcOpen + srcClose) / 2.0)
							: masterInstrument.RoundToTickSize((haRunningOpen + haRunningClose) / 2.0);

					double haOpen = curBarHaOpen;
					double haClose = masterInstrument.RoundToTickSize((srcOpen + srcHigh + srcLow + srcClose) / 4.0);
					// Matches NinjaTrader's own HeikinAshiBarsType.cs exactly (confirmed by reading
					// that file directly): high/low are only compared against haOpen, NOT haClose,
					// despite haClose also being one of the body's edges, and every value is rounded
					// to the instrument's tick size at each step. The commonly-quoted "textbook" HA
					// formula (max against both haOpen and haClose, no rounding) is NOT what
					// NinjaTrader's own chart style actually does, which is why using it produced
					// candles that were close but not pixel-identical to the real Heikin-Ashi chart.
					double haHigh = masterInstrument.RoundToTickSize(Math.Max(srcHigh, haOpen));
					double haLow = masterInstrument.RoundToTickSize(Math.Min(srcLow, haOpen));

					haRunningOpen = haOpen;
					haRunningClose = haClose;

					srcOpen = haOpen; srcHigh = haHigh; srcLow = haLow; srcClose = haClose;
				}

				dOpen[CurrentBar] = srcOpen - reg;
				dHigh[CurrentBar] = srcHigh - reg;
				dLow[CurrentBar] = srcLow - reg;
				dClose[CurrentBar] = srcClose - reg;
				sdAtBar[CurrentBar] = sd;
			}
			catch (Exception ex)
			{
				Print("VolWLinRegBandsDetrended: OnBarUpdate EXCEPTION at CurrentBar=" + CurrentBar + " BarsInProgress=" + BarsInProgress + ": " + ex);
			}
		}

		#region DX resource management

		private void CreateDxBrushes()
		{
			if (RenderTarget == null) return;

			dxUp = UpBrush?.ToDxBrush(RenderTarget);
			dxDown = DownBrush?.ToDxBrush(RenderTarget);
			dxZeroLine = ZeroLineBrush?.ToDxBrush(RenderTarget);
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
		}

		private void DisposeDxBrushes()
		{
			dxUp?.Dispose(); dxUp = null;
			dxDown?.Dispose(); dxDown = null;
			dxZeroLine?.Dispose(); dxZeroLine = null;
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
		}

		private void CreateStrokeStyles()
		{
			if (RenderTarget == null) return;
			var factory = (SharpDX.Direct2D1.Factory)RenderTarget.Factory;

			ssZeroLine = CreateSingleStrokeStyle(ZeroLineDashStyle, factory);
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
		}

		private void DisposeStrokeStyles()
		{
			ssZeroLine?.Dispose(); ssZeroLine = null;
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
		}

		private void DisposeAllDxResources()
		{
			DisposeDxBrushes();
			DisposeStrokeStyles();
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
					DashStyle = SharpDX.Direct2D1.DashStyle.Custom,
					DashCap = CapStyle.Round,
					StartCap = CapStyle.Round,
					EndCap = CapStyle.Round,
				}, new float[] { 0f, 3f });
			}
			if (dashStyle == DashStyleHelper.DashDot)
			{
				return new StrokeStyle(factory, new StrokeStyleProperties
				{
					DashStyle = SharpDX.Direct2D1.DashStyle.Custom,
					DashCap = CapStyle.Round,
					StartCap = CapStyle.Round,
					EndCap = CapStyle.Round,
				}, new float[] { 4f, 3f, 0f, 3f });
			}
			if (dashStyle == DashStyleHelper.DashDotDot)
			{
				return new StrokeStyle(factory, new StrokeStyleProperties
				{
					DashStyle = SharpDX.Direct2D1.DashStyle.Custom,
					DashCap = CapStyle.Round,
					StartCap = CapStyle.Round,
					EndCap = CapStyle.Round,
				}, new float[] { 4f, 3f, 0f, 3f, 0f, 3f });
			}

			return new StrokeStyle(factory, new StrokeStyleProperties { DashStyle = ToDxDashStyle(dashStyle) });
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

		#endregion

		#region OnRender

		private bool loggedFirstRender = false;

		// X-pixel position for one of our own display-indexed bars. Identity (GetXByBarIndex
		// against the primary ChartBars) when not using a secondary display series — otherwise
		// our arrays are indexed by the secondary (finer) series instead, so GetXByTime is used
		// to map that bar's own timestamp onto the primary series' x-axis.
		private float GetXForDisplayBar(ChartControl chartControl, int bar)
		{
			return UseSecondaryBarsForDisplay
				? chartControl.GetXByTime(barTime[bar])
				: chartControl.GetXByBarIndex(ChartBars, bar);
		}

		// Translates the chart's own visible time window (from ChartBars, which always reflects
		// whatever the chart natively displays — the primary series) into a bar-index range
		// within OUR OWN arrays. Identity when not using a secondary display series (our arrays
		// are primary-indexed already, same as ChartBars); otherwise a binary search over
		// barTime[], since our arrays are then indexed by the secondary series instead.
		private void GetVisibleDisplayBarRange(out int firstBar, out int lastBar)
		{
			if (!UseSecondaryBarsForDisplay)
			{
				firstBar = ChartBars.FromIndex;
				lastBar = ChartBars.ToIndex;
				if (lastBar >= arraySize) lastBar = arraySize - 1;
				return;
			}

			firstBar = -1;
			lastBar = -1;
			var primaryBars = BarsArray[0];
			if (primaryBars == null || lastDisplayBar < 0 || ChartBars.FromIndex < 0 || ChartBars.ToIndex < 0)
				return;

			int primaryFrom = Math.Max(0, Math.Min(ChartBars.FromIndex, primaryBars.Count - 1));
			int primaryTo = Math.Max(0, Math.Min(ChartBars.ToIndex, primaryBars.Count - 1));
			if (primaryTo < primaryFrom) return;

			DateTime startTime = primaryBars.GetTime(primaryFrom);
			DateTime endTime = primaryBars.GetTime(primaryTo);

			firstBar = LowerBoundByTime(startTime);
			lastBar = UpperBoundByTime(endTime);
			if (firstBar > lastBar) { firstBar = -1; lastBar = -1; }
		}

		private int LowerBoundByTime(DateTime t)
		{
			int lo = 0, hi = lastDisplayBar;
			while (lo < hi)
			{
				int mid = lo + (hi - lo) / 2;
				if (barTime[mid] < t) lo = mid + 1; else hi = mid;
			}
			return lo;
		}

		private int UpperBoundByTime(DateTime t)
		{
			int lo = 0, hi = lastDisplayBar;
			while (lo < hi)
			{
				int mid = lo + (hi - lo + 1) / 2;
				if (barTime[mid] <= t) lo = mid; else hi = mid - 1;
			}
			return lo;
		}

		// IsAutoScale routes Y-axis scaling through this instead of the standard Plot-Values
		// mechanism — needed because everything here is drawn manually via OnRender/DirectX
		// rather than through NinjaScript's own Plot rendering pipeline, so the ordinary
		// Values-driven autoscale never actually took effect (confirmed via diagnostic: the
		// panel's chartScale stayed pinned near [0,0] no matter what Values[] contained).
		public override void OnCalculateMinMax()
		{
			MinValue = double.MaxValue;
			MaxValue = double.MinValue;

			if (ChartBars == null || dClose == null) return;

			GetVisibleDisplayBarRange(out int firstBar, out int lastBar);
			if (firstBar < 0 || lastBar < 0 || firstBar > lastBar) return;
			if (lastBar >= arraySize) lastBar = arraySize - 1;
			if (lastBar < firstBar) return;

			// Fits the candles only — the SD band lines are free to run off the top/bottom of
			// the panel (exactly like VolWLinRegBands' own bands do on the price panel, which
			// isn't scaled to fit them either). Including band extent here made the panel zoom
			// out to fit whatever band level was configured, squashing the actual candles.
			for (int bar = firstBar; bar <= lastBar; bar++)
			{
				if (double.IsNaN(dClose[bar])) continue;
				MaxValue = Math.Max(MaxValue, dHigh[bar]);
				MinValue = Math.Min(MinValue, dLow[bar]);
			}

			if (MinValue > MaxValue)
			{
				MinValue = -1;
				MaxValue = 1;
			}
		}

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			try
			{
				base.OnRender(chartControl, chartScale);
				if (ShowDiagnostics && !loggedFirstRender)
				{
					loggedFirstRender = true;
					Print("VolWLinRegBandsDetrended: OnRender first fired. RenderTarget=" + (RenderTarget == null ? "null" : "ok")
						+ " ChartPanel=" + (ChartPanel == null ? "null" : "ok")
						+ " ChartBars=" + (ChartBars == null ? "null" : "ok")
						+ " dClose=" + (dClose == null ? "null" : ("len=" + arraySize)));
				}
				if (RenderTarget == null || ChartPanel == null || ChartBars == null || dClose == null)
					return;

				GetVisibleDisplayBarRange(out int firstBar, out int lastBar);
				if (firstBar < 0 || lastBar < 0 || firstBar > lastBar)
					return;
				if (lastBar >= arraySize) lastBar = arraySize - 1;
				if (lastBar < firstBar) return;

				DisposeAllDxResources();
				CreateDxBrushes();
				CreateStrokeStyles();

				try
				{
					int sdCount = (int)StdDevBands;
					bool showUpper = Visibility == BandVisibility.Both || Visibility == BandVisibility.UpperOnly;
					bool showLower = Visibility == BandVisibility.Both || Visibility == BandVisibility.LowerOnly;

					DrawZeroLine(chartControl, chartScale, firstBar, lastBar);

					if (sdCount > 0)
						DrawBands(chartControl, chartScale, firstBar, lastBar, sdCount, showUpper, showLower);

					DrawCandles(chartControl, chartScale, firstBar, lastBar);
				}
				finally
				{
					DisposeAllDxResources();
				}
			}
			catch (Exception ex)
			{
				Print("VolWLinRegBandsDetrended: OnRender EXCEPTION: " + ex);
			}
		}

		private void DrawZeroLine(ChartControl chartControl, ChartScale chartScale, int firstBar, int lastBar)
		{
			if (!ZeroLineVisible || dxZeroLine == null) return;

			// Flat by construction — find the first/last bar with valid data in the visible
			// range and draw one segment between them, rather than looping per bar.
			int validFirst = -1, validLast = -1;
			for (int bar = firstBar; bar <= lastBar; bar++)
			{
				if (double.IsNaN(dClose[bar])) continue;
				if (validFirst < 0) validFirst = bar;
				validLast = bar;
			}
			if (validFirst < 0) return;

			dxZeroLine.Opacity = (float)Math.Max(0.0, Math.Min(1.0, ZeroLineOpacity));
			float x1 = GetXForDisplayBar(chartControl, validFirst);
			float x2 = GetXForDisplayBar(chartControl, validLast);
			float y = chartScale.GetYByValue(0.0);
			float drawWidth = (ssZeroLine != null && ZeroLineWidth < 2) ? 2f : ZeroLineWidth;
			RenderTarget.DrawLine(new Vector2(x1, y), new Vector2(x2, y), dxZeroLine, drawWidth, ssZeroLine);
		}

		private void DrawBands(ChartControl chartControl, ChartScale chartScale, int firstBar, int lastBar, int sdCount, bool showUpper, bool showLower)
		{
			if (WholeVisible && dxWhole != null)
			{
				dxWhole.Opacity = (float)Math.Max(0.0, Math.Min(1.0, WholeOpacity));
				for (int sd = 1; sd <= sdCount; sd++)
				{
					if (showUpper) DrawBandLine(chartControl, chartScale, firstBar, lastBar, sd, dxWhole, WholeWidth, ssWhole);
					if (showLower) DrawBandLine(chartControl, chartScale, firstBar, lastBar, -sd, dxWhole, WholeWidth, ssWhole);
				}
			}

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

		// Finds the midpoint between every pair of adjacent CURRENTLY VISIBLE lines (the zero
		// line/Whole boundaries plus any enabled fraction) within each SD band. Which
		// fractions exist depends entirely on what's checked — mirrors VolWLinRegBands'
		// BuildMiddleMultipliers exactly.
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

				if (band == 0 ? ZeroLineVisible : WholeVisible)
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

		// Detrended space: the regression baseline is always 0, so a band's value at any bar
		// is simply multiplier * that bar's std dev — no regValue offset needed.
		private void DrawBandLine(ChartControl chartControl, ChartScale chartScale, int firstBar, int lastBar, double multiplier, SharpDX.Direct2D1.Brush brush, float width, StrokeStyle ss)
		{
			float drawWidth = (ss != null && width < 2f) ? 2f : width;

			float prevX = float.NaN;
			float prevY = float.NaN;

			for (int bar = firstBar; bar <= lastBar; bar++)
			{
				if (bar < 0 || bar >= arraySize || double.IsNaN(sdAtBar[bar]))
				{
					prevX = float.NaN;
					continue;
				}

				double val = multiplier * sdAtBar[bar];
				float x = GetXForDisplayBar(chartControl, bar);
				float y = chartScale.GetYByValue(val);

				if (!float.IsNaN(prevX))
					RenderTarget.DrawLine(new Vector2(prevX, prevY), new Vector2(x, y), brush, drawWidth, ss);

				prevX = x;
				prevY = y;
			}
		}

		private void DrawCandles(ChartControl chartControl, ChartScale chartScale, int firstBar, int lastBar)
		{
			float barSpacing = lastBar > firstBar
				? Math.Abs(GetXForDisplayBar(chartControl, lastBar) - GetXForDisplayBar(chartControl, firstBar)) / (lastBar - firstBar)
				: 6f;
			float halfBodyW = Math.Max(1f, barSpacing * 0.35f);

			for (int bar = firstBar; bar <= lastBar; bar++)
			{
				if (double.IsNaN(dClose[bar])) continue;

				float x = GetXForDisplayBar(chartControl, bar);
				float yOpen = chartScale.GetYByValue(dOpen[bar]);
				float yHigh = chartScale.GetYByValue(dHigh[bar]);
				float yLow = chartScale.GetYByValue(dLow[bar]);
				float yClose = chartScale.GetYByValue(dClose[bar]);
				bool up = dClose[bar] >= dOpen[bar];
				var brush = up ? dxUp : dxDown;
				if (brush == null) continue;

				RenderTarget.DrawLine(new Vector2(x, yHigh), new Vector2(x, yLow), brush, WickWidth);

				float bodyTop = Math.Min(yOpen, yClose);
				float bodyBottom = Math.Max(yOpen, yClose);
				if (bodyBottom - bodyTop < 1f) bodyBottom = bodyTop + 1f;
				RenderTarget.FillRectangle(new RectangleF(x - halfBodyW, bodyTop, halfBodyW * 2f, bodyBottom - bodyTop), brush);
			}
		}

		public override void OnRenderTargetChanged()
		{
			DisposeAllDxResources();
		}

		#endregion

		#region Properties — Parameters

		[NinjaScriptProperty]
		[Display(Name = "Length Mode", Order = 1, GroupName = "Parameters", Description = "Must match the Length Mode on your VolWLinRegBands chart indicator for the regression to match.")]
		public LengthUnit LengthMode { get; set; }

		[NinjaScriptProperty]
		[Range(2, int.MaxValue)]
		[Display(Name = "Length", Order = 2, GroupName = "Parameters")]
		public int Length { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Volume Weighted", Order = 3, GroupName = "Parameters")]
		public bool VolumeWeighted { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "SD Bands", Order = 4, GroupName = "Parameters")]
		public SdBandCount StdDevBands { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Band Visibility", Order = 5, GroupName = "Parameters")]
		public BandVisibility Visibility { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Candle Type", Order = 6, GroupName = "Parameters", Description = "Regular = the display series' real OHLC, detrended. Heikin-Ashi = HA OHLC computed first, then detrended. Only affects how candles are DRAWN - the regression, zero line and SD bands always come off the primary series' real price either way. Note: if the CHART'S OWN bars type is Heikin-Ashi its bars reach this indicator already transformed, so Regular cannot be honored in single-series mode - turn on Use Secondary Bars For Display, or set the chart to a normal bars type.")]
		public CandleDisplayType CandleType { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Use Secondary Bars For Display", Order = 7, GroupName = "Parameters", Description = "Regression is always computed from the primary series (whatever resolution the chart itself is set to). Check this to draw candles from a FINER secondary series instead of that same primary series — e.g. chart/primary = 60 min (keeps the regression window small no matter how much history is loaded) while candles shown here are 15 min. Requires recompiling/re-adding the indicator after changing (adds a data series).")]
		public bool UseSecondaryBarsForDisplay { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Secondary Bars Period Type", Order = 8, GroupName = "Parameters", Description = "Must be FINER than the chart's own primary resolution.")]
		public BarsPeriodType SecondaryPeriodType { get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "Secondary Bars Period Value", Order = 9, GroupName = "Parameters")]
		public int SecondaryPeriodValue { get; set; }

		#endregion

		#region Properties — Candles

		[XmlIgnore]
		[Display(Name = "Up Candle Color", Order = 1, GroupName = "Candles")]
		public System.Windows.Media.Brush UpBrush { get; set; }
		[NinjaScriptProperty][Browsable(false)]
		public string UpBrushSerialize
		{
			get { return Serialize.BrushToString(UpBrush); }
			set { UpBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Down Candle Color", Order = 2, GroupName = "Candles")]
		public System.Windows.Media.Brush DownBrush { get; set; }
		[NinjaScriptProperty][Browsable(false)]
		public string DownBrushSerialize
		{
			get { return Serialize.BrushToString(DownBrush); }
			set { DownBrush = Serialize.StringToBrush(value); }
		}

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Wick Width", Order = 3, GroupName = "Candles")]
		public int WickWidth { get; set; }

		#endregion

		#region Properties — Diagnostics

		[NinjaScriptProperty]
		[Display(Name = "Show Diagnostics", Order = 1, GroupName = "Diagnostics", Description = "Prints one-time confirmation messages to the Output window when OnBarUpdate/OnRender first fire successfully. Exceptions always print regardless of this setting.")]
		public bool ShowDiagnostics { get; set; }
		#endregion

		#region Properties — Regression (zero line)

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "Regression")]
		public System.Windows.Media.Brush ZeroLineBrush { get; set; }
		[NinjaScriptProperty][Browsable(false)]
		public string ZeroLineBrushSerialize
		{
			get { return Serialize.BrushToString(ZeroLineBrush); }
			set { ZeroLineBrush = Serialize.StringToBrush(value); }
		}

		[NinjaScriptProperty]
		[Display(Name = "Dash Style", Order = 2, GroupName = "Regression")]
		public DashStyleHelper ZeroLineDashStyle { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "Regression")]
		public int ZeroLineWidth { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "Regression")]
		public double ZeroLineOpacity { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Visible", Order = 5, GroupName = "Regression")]
		public bool ZeroLineVisible { get; set; }

		#endregion

		#region Properties — Whole

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "Whole (1, 2, 3...)")]
		public System.Windows.Media.Brush WholeBrush { get; set; }
		[NinjaScriptProperty][Browsable(false)]
		public string WholeBrushSerialize
		{
			get { return Serialize.BrushToString(WholeBrush); }
			set { WholeBrush = Serialize.StringToBrush(value); }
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
		[NinjaScriptProperty][Browsable(false)]
		public string HalfBrushSerialize
		{
			get { return Serialize.BrushToString(HalfBrush); }
			set { HalfBrush = Serialize.StringToBrush(value); }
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
		[NinjaScriptProperty][Browsable(false)]
		public string ThirdBrushSerialize
		{
			get { return Serialize.BrushToString(ThirdBrush); }
			set { ThirdBrush = Serialize.StringToBrush(value); }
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
		[NinjaScriptProperty][Browsable(false)]
		public string TwoThirdBrushSerialize
		{
			get { return Serialize.BrushToString(TwoThirdBrush); }
			set { TwoThirdBrush = Serialize.StringToBrush(value); }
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
		[NinjaScriptProperty][Browsable(false)]
		public string QuarterBrushSerialize
		{
			get { return Serialize.BrushToString(QuarterBrush); }
			set { QuarterBrush = Serialize.StringToBrush(value); }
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
		[NinjaScriptProperty][Browsable(false)]
		public string ThreeQuarterBrushSerialize
		{
			get { return Serialize.BrushToString(ThreeQuarterBrush); }
			set { ThreeQuarterBrush = Serialize.StringToBrush(value); }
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
		[NinjaScriptProperty][Browsable(false)]
		public string SixthBrushSerialize
		{
			get { return Serialize.BrushToString(SixthBrush); }
			set { SixthBrush = Serialize.StringToBrush(value); }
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
		[NinjaScriptProperty][Browsable(false)]
		public string FiveSixthBrushSerialize
		{
			get { return Serialize.BrushToString(FiveSixthBrush); }
			set { FiveSixthBrush = Serialize.StringToBrush(value); }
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
		[NinjaScriptProperty][Browsable(false)]
		public string EighthBrushSerialize
		{
			get { return Serialize.BrushToString(EighthBrush); }
			set { EighthBrush = Serialize.StringToBrush(value); }
		}

		[NinjaScriptProperty]
		[Display(Name = "Dash Style", Order = 2, GroupName = "1/8")]
		public DashStyleHelper EighthDashStyle { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "1/8")]
		public int EighthWidth { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "1/8")]
		public double EighthOpacity { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Visible", Order = 5, GroupName = "1/8")]
		public bool EighthVisible { get; set; }

		#endregion

		#region Properties — 3/8

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "3/8")]
		public System.Windows.Media.Brush ThreeEighthBrush { get; set; }
		[NinjaScriptProperty][Browsable(false)]
		public string ThreeEighthBrushSerialize
		{
			get { return Serialize.BrushToString(ThreeEighthBrush); }
			set { ThreeEighthBrush = Serialize.StringToBrush(value); }
		}

		[NinjaScriptProperty]
		[Display(Name = "Dash Style", Order = 2, GroupName = "3/8")]
		public DashStyleHelper ThreeEighthDashStyle { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "3/8")]
		public int ThreeEighthWidth { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "3/8")]
		public double ThreeEighthOpacity { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Visible", Order = 5, GroupName = "3/8")]
		public bool ThreeEighthVisible { get; set; }

		#endregion

		#region Properties — 5/8

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "5/8")]
		public System.Windows.Media.Brush FiveEighthBrush { get; set; }
		[NinjaScriptProperty][Browsable(false)]
		public string FiveEighthBrushSerialize
		{
			get { return Serialize.BrushToString(FiveEighthBrush); }
			set { FiveEighthBrush = Serialize.StringToBrush(value); }
		}

		[NinjaScriptProperty]
		[Display(Name = "Dash Style", Order = 2, GroupName = "5/8")]
		public DashStyleHelper FiveEighthDashStyle { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "5/8")]
		public int FiveEighthWidth { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "5/8")]
		public double FiveEighthOpacity { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Visible", Order = 5, GroupName = "5/8")]
		public bool FiveEighthVisible { get; set; }

		#endregion

		#region Properties — 7/8

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "7/8")]
		public System.Windows.Media.Brush SevenEighthBrush { get; set; }
		[NinjaScriptProperty][Browsable(false)]
		public string SevenEighthBrushSerialize
		{
			get { return Serialize.BrushToString(SevenEighthBrush); }
			set { SevenEighthBrush = Serialize.StringToBrush(value); }
		}

		[NinjaScriptProperty]
		[Display(Name = "Dash Style", Order = 2, GroupName = "7/8")]
		public DashStyleHelper SevenEighthDashStyle { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Width", Order = 3, GroupName = "7/8")]
		public int SevenEighthWidth { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 1.0)]
		[Display(Name = "Opacity", Order = 4, GroupName = "7/8")]
		public double SevenEighthOpacity { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Visible", Order = 5, GroupName = "7/8")]
		public bool SevenEighthVisible { get; set; }

		#endregion

		#region Properties — Middle Lines

		[XmlIgnore]
		[Display(Name = "Color", Order = 1, GroupName = "Middle Lines", Description = "Single shared color for every midpoint line. Which positions get drawn depends on which other lines (zero line, Whole, and any fraction) are currently visible.")]
		public System.Windows.Media.Brush MiddleBrush { get; set; }
		[NinjaScriptProperty][Browsable(false)]
		public string MiddleBrushSerialize
		{
			get { return Serialize.BrushToString(MiddleBrush); }
			set { MiddleBrush = Serialize.StringToBrush(value); }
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
		[Display(Name = "Visible", Order = 5, GroupName = "Middle Lines", Description = "Draws a line halfway between every pair of currently-visible adjacent lines (zero line/Whole boundaries and any checked fraction). Adjusts automatically as you toggle other lines on/off.")]
		public bool MiddleVisible { get; set; }

		#endregion
	}
}

// Regular vs Heikin-Ashi for the candles this panel draws. Declared in the parent Indicators
// namespace - same as LengthUnit/SdBandCount/BandVisibility at the bottom of VolWLinRegBands.cs -
// so saved workspaces resolve it the same way they already resolve those.
namespace NinjaTrader.NinjaScript.Indicators
{
	public enum CandleDisplayType
	{
		Regular = 0,
		HeikinAshi = 1
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.VolWLinRegBandsDetrended[] cacheVolWLinRegBandsDetrended;
		public Evan.VolWLinRegBandsDetrended VolWLinRegBandsDetrended(LengthUnit lengthMode, int length, bool volumeWeighted, SdBandCount stdDevBands, BandVisibility visibility, CandleDisplayType candleType, bool useSecondaryBarsForDisplay, BarsPeriodType secondaryPeriodType, int secondaryPeriodValue, string upBrushSerialize, string downBrushSerialize, int wickWidth, bool showDiagnostics, string zeroLineBrushSerialize, DashStyleHelper zeroLineDashStyle, int zeroLineWidth, double zeroLineOpacity, bool zeroLineVisible, string wholeBrushSerialize, DashStyleHelper wholeDashStyle, int wholeWidth, double wholeOpacity, bool wholeVisible, string halfBrushSerialize, DashStyleHelper halfDashStyle, int halfWidth, double halfOpacity, bool halfVisible, string thirdBrushSerialize, DashStyleHelper thirdDashStyle, int thirdWidth, double thirdOpacity, bool thirdVisible, string twoThirdBrushSerialize, DashStyleHelper twoThirdDashStyle, int twoThirdWidth, double twoThirdOpacity, bool twoThirdVisible, string quarterBrushSerialize, DashStyleHelper quarterDashStyle, int quarterWidth, double quarterOpacity, bool quarterVisible, string threeQuarterBrushSerialize, DashStyleHelper threeQuarterDashStyle, int threeQuarterWidth, double threeQuarterOpacity, bool threeQuarterVisible, string sixthBrushSerialize, DashStyleHelper sixthDashStyle, int sixthWidth, double sixthOpacity, bool sixthVisible, string fiveSixthBrushSerialize, DashStyleHelper fiveSixthDashStyle, int fiveSixthWidth, double fiveSixthOpacity, bool fiveSixthVisible, string eighthBrushSerialize, DashStyleHelper eighthDashStyle, int eighthWidth, double eighthOpacity, bool eighthVisible, string threeEighthBrushSerialize, DashStyleHelper threeEighthDashStyle, int threeEighthWidth, double threeEighthOpacity, bool threeEighthVisible, string fiveEighthBrushSerialize, DashStyleHelper fiveEighthDashStyle, int fiveEighthWidth, double fiveEighthOpacity, bool fiveEighthVisible, string sevenEighthBrushSerialize, DashStyleHelper sevenEighthDashStyle, int sevenEighthWidth, double sevenEighthOpacity, bool sevenEighthVisible, string middleBrushSerialize, DashStyleHelper middleDashStyle, int middleWidth, double middleOpacity, bool middleVisible)
		{
			return VolWLinRegBandsDetrended(Input, lengthMode, length, volumeWeighted, stdDevBands, visibility, candleType, useSecondaryBarsForDisplay, secondaryPeriodType, secondaryPeriodValue, upBrushSerialize, downBrushSerialize, wickWidth, showDiagnostics, zeroLineBrushSerialize, zeroLineDashStyle, zeroLineWidth, zeroLineOpacity, zeroLineVisible, wholeBrushSerialize, wholeDashStyle, wholeWidth, wholeOpacity, wholeVisible, halfBrushSerialize, halfDashStyle, halfWidth, halfOpacity, halfVisible, thirdBrushSerialize, thirdDashStyle, thirdWidth, thirdOpacity, thirdVisible, twoThirdBrushSerialize, twoThirdDashStyle, twoThirdWidth, twoThirdOpacity, twoThirdVisible, quarterBrushSerialize, quarterDashStyle, quarterWidth, quarterOpacity, quarterVisible, threeQuarterBrushSerialize, threeQuarterDashStyle, threeQuarterWidth, threeQuarterOpacity, threeQuarterVisible, sixthBrushSerialize, sixthDashStyle, sixthWidth, sixthOpacity, sixthVisible, fiveSixthBrushSerialize, fiveSixthDashStyle, fiveSixthWidth, fiveSixthOpacity, fiveSixthVisible, eighthBrushSerialize, eighthDashStyle, eighthWidth, eighthOpacity, eighthVisible, threeEighthBrushSerialize, threeEighthDashStyle, threeEighthWidth, threeEighthOpacity, threeEighthVisible, fiveEighthBrushSerialize, fiveEighthDashStyle, fiveEighthWidth, fiveEighthOpacity, fiveEighthVisible, sevenEighthBrushSerialize, sevenEighthDashStyle, sevenEighthWidth, sevenEighthOpacity, sevenEighthVisible, middleBrushSerialize, middleDashStyle, middleWidth, middleOpacity, middleVisible);
		}

		public Evan.VolWLinRegBandsDetrended VolWLinRegBandsDetrended(ISeries<double> input, LengthUnit lengthMode, int length, bool volumeWeighted, SdBandCount stdDevBands, BandVisibility visibility, CandleDisplayType candleType, bool useSecondaryBarsForDisplay, BarsPeriodType secondaryPeriodType, int secondaryPeriodValue, string upBrushSerialize, string downBrushSerialize, int wickWidth, bool showDiagnostics, string zeroLineBrushSerialize, DashStyleHelper zeroLineDashStyle, int zeroLineWidth, double zeroLineOpacity, bool zeroLineVisible, string wholeBrushSerialize, DashStyleHelper wholeDashStyle, int wholeWidth, double wholeOpacity, bool wholeVisible, string halfBrushSerialize, DashStyleHelper halfDashStyle, int halfWidth, double halfOpacity, bool halfVisible, string thirdBrushSerialize, DashStyleHelper thirdDashStyle, int thirdWidth, double thirdOpacity, bool thirdVisible, string twoThirdBrushSerialize, DashStyleHelper twoThirdDashStyle, int twoThirdWidth, double twoThirdOpacity, bool twoThirdVisible, string quarterBrushSerialize, DashStyleHelper quarterDashStyle, int quarterWidth, double quarterOpacity, bool quarterVisible, string threeQuarterBrushSerialize, DashStyleHelper threeQuarterDashStyle, int threeQuarterWidth, double threeQuarterOpacity, bool threeQuarterVisible, string sixthBrushSerialize, DashStyleHelper sixthDashStyle, int sixthWidth, double sixthOpacity, bool sixthVisible, string fiveSixthBrushSerialize, DashStyleHelper fiveSixthDashStyle, int fiveSixthWidth, double fiveSixthOpacity, bool fiveSixthVisible, string eighthBrushSerialize, DashStyleHelper eighthDashStyle, int eighthWidth, double eighthOpacity, bool eighthVisible, string threeEighthBrushSerialize, DashStyleHelper threeEighthDashStyle, int threeEighthWidth, double threeEighthOpacity, bool threeEighthVisible, string fiveEighthBrushSerialize, DashStyleHelper fiveEighthDashStyle, int fiveEighthWidth, double fiveEighthOpacity, bool fiveEighthVisible, string sevenEighthBrushSerialize, DashStyleHelper sevenEighthDashStyle, int sevenEighthWidth, double sevenEighthOpacity, bool sevenEighthVisible, string middleBrushSerialize, DashStyleHelper middleDashStyle, int middleWidth, double middleOpacity, bool middleVisible)
		{
			if (cacheVolWLinRegBandsDetrended != null)
				for (int idx = 0; idx < cacheVolWLinRegBandsDetrended.Length; idx++)
					if (cacheVolWLinRegBandsDetrended[idx] != null && cacheVolWLinRegBandsDetrended[idx].LengthMode == lengthMode && cacheVolWLinRegBandsDetrended[idx].Length == length && cacheVolWLinRegBandsDetrended[idx].VolumeWeighted == volumeWeighted && cacheVolWLinRegBandsDetrended[idx].StdDevBands == stdDevBands && cacheVolWLinRegBandsDetrended[idx].Visibility == visibility && cacheVolWLinRegBandsDetrended[idx].CandleType == candleType && cacheVolWLinRegBandsDetrended[idx].UseSecondaryBarsForDisplay == useSecondaryBarsForDisplay && cacheVolWLinRegBandsDetrended[idx].SecondaryPeriodType == secondaryPeriodType && cacheVolWLinRegBandsDetrended[idx].SecondaryPeriodValue == secondaryPeriodValue && cacheVolWLinRegBandsDetrended[idx].UpBrushSerialize == upBrushSerialize && cacheVolWLinRegBandsDetrended[idx].DownBrushSerialize == downBrushSerialize && cacheVolWLinRegBandsDetrended[idx].WickWidth == wickWidth && cacheVolWLinRegBandsDetrended[idx].ShowDiagnostics == showDiagnostics && cacheVolWLinRegBandsDetrended[idx].ZeroLineBrushSerialize == zeroLineBrushSerialize && cacheVolWLinRegBandsDetrended[idx].ZeroLineDashStyle == zeroLineDashStyle && cacheVolWLinRegBandsDetrended[idx].ZeroLineWidth == zeroLineWidth && cacheVolWLinRegBandsDetrended[idx].ZeroLineOpacity == zeroLineOpacity && cacheVolWLinRegBandsDetrended[idx].ZeroLineVisible == zeroLineVisible && cacheVolWLinRegBandsDetrended[idx].WholeBrushSerialize == wholeBrushSerialize && cacheVolWLinRegBandsDetrended[idx].WholeDashStyle == wholeDashStyle && cacheVolWLinRegBandsDetrended[idx].WholeWidth == wholeWidth && cacheVolWLinRegBandsDetrended[idx].WholeOpacity == wholeOpacity && cacheVolWLinRegBandsDetrended[idx].WholeVisible == wholeVisible && cacheVolWLinRegBandsDetrended[idx].HalfBrushSerialize == halfBrushSerialize && cacheVolWLinRegBandsDetrended[idx].HalfDashStyle == halfDashStyle && cacheVolWLinRegBandsDetrended[idx].HalfWidth == halfWidth && cacheVolWLinRegBandsDetrended[idx].HalfOpacity == halfOpacity && cacheVolWLinRegBandsDetrended[idx].HalfVisible == halfVisible && cacheVolWLinRegBandsDetrended[idx].ThirdBrushSerialize == thirdBrushSerialize && cacheVolWLinRegBandsDetrended[idx].ThirdDashStyle == thirdDashStyle && cacheVolWLinRegBandsDetrended[idx].ThirdWidth == thirdWidth && cacheVolWLinRegBandsDetrended[idx].ThirdOpacity == thirdOpacity && cacheVolWLinRegBandsDetrended[idx].ThirdVisible == thirdVisible && cacheVolWLinRegBandsDetrended[idx].TwoThirdBrushSerialize == twoThirdBrushSerialize && cacheVolWLinRegBandsDetrended[idx].TwoThirdDashStyle == twoThirdDashStyle && cacheVolWLinRegBandsDetrended[idx].TwoThirdWidth == twoThirdWidth && cacheVolWLinRegBandsDetrended[idx].TwoThirdOpacity == twoThirdOpacity && cacheVolWLinRegBandsDetrended[idx].TwoThirdVisible == twoThirdVisible && cacheVolWLinRegBandsDetrended[idx].QuarterBrushSerialize == quarterBrushSerialize && cacheVolWLinRegBandsDetrended[idx].QuarterDashStyle == quarterDashStyle && cacheVolWLinRegBandsDetrended[idx].QuarterWidth == quarterWidth && cacheVolWLinRegBandsDetrended[idx].QuarterOpacity == quarterOpacity && cacheVolWLinRegBandsDetrended[idx].QuarterVisible == quarterVisible && cacheVolWLinRegBandsDetrended[idx].ThreeQuarterBrushSerialize == threeQuarterBrushSerialize && cacheVolWLinRegBandsDetrended[idx].ThreeQuarterDashStyle == threeQuarterDashStyle && cacheVolWLinRegBandsDetrended[idx].ThreeQuarterWidth == threeQuarterWidth && cacheVolWLinRegBandsDetrended[idx].ThreeQuarterOpacity == threeQuarterOpacity && cacheVolWLinRegBandsDetrended[idx].ThreeQuarterVisible == threeQuarterVisible && cacheVolWLinRegBandsDetrended[idx].SixthBrushSerialize == sixthBrushSerialize && cacheVolWLinRegBandsDetrended[idx].SixthDashStyle == sixthDashStyle && cacheVolWLinRegBandsDetrended[idx].SixthWidth == sixthWidth && cacheVolWLinRegBandsDetrended[idx].SixthOpacity == sixthOpacity && cacheVolWLinRegBandsDetrended[idx].SixthVisible == sixthVisible && cacheVolWLinRegBandsDetrended[idx].FiveSixthBrushSerialize == fiveSixthBrushSerialize && cacheVolWLinRegBandsDetrended[idx].FiveSixthDashStyle == fiveSixthDashStyle && cacheVolWLinRegBandsDetrended[idx].FiveSixthWidth == fiveSixthWidth && cacheVolWLinRegBandsDetrended[idx].FiveSixthOpacity == fiveSixthOpacity && cacheVolWLinRegBandsDetrended[idx].FiveSixthVisible == fiveSixthVisible && cacheVolWLinRegBandsDetrended[idx].EighthBrushSerialize == eighthBrushSerialize && cacheVolWLinRegBandsDetrended[idx].EighthDashStyle == eighthDashStyle && cacheVolWLinRegBandsDetrended[idx].EighthWidth == eighthWidth && cacheVolWLinRegBandsDetrended[idx].EighthOpacity == eighthOpacity && cacheVolWLinRegBandsDetrended[idx].EighthVisible == eighthVisible && cacheVolWLinRegBandsDetrended[idx].ThreeEighthBrushSerialize == threeEighthBrushSerialize && cacheVolWLinRegBandsDetrended[idx].ThreeEighthDashStyle == threeEighthDashStyle && cacheVolWLinRegBandsDetrended[idx].ThreeEighthWidth == threeEighthWidth && cacheVolWLinRegBandsDetrended[idx].ThreeEighthOpacity == threeEighthOpacity && cacheVolWLinRegBandsDetrended[idx].ThreeEighthVisible == threeEighthVisible && cacheVolWLinRegBandsDetrended[idx].FiveEighthBrushSerialize == fiveEighthBrushSerialize && cacheVolWLinRegBandsDetrended[idx].FiveEighthDashStyle == fiveEighthDashStyle && cacheVolWLinRegBandsDetrended[idx].FiveEighthWidth == fiveEighthWidth && cacheVolWLinRegBandsDetrended[idx].FiveEighthOpacity == fiveEighthOpacity && cacheVolWLinRegBandsDetrended[idx].FiveEighthVisible == fiveEighthVisible && cacheVolWLinRegBandsDetrended[idx].SevenEighthBrushSerialize == sevenEighthBrushSerialize && cacheVolWLinRegBandsDetrended[idx].SevenEighthDashStyle == sevenEighthDashStyle && cacheVolWLinRegBandsDetrended[idx].SevenEighthWidth == sevenEighthWidth && cacheVolWLinRegBandsDetrended[idx].SevenEighthOpacity == sevenEighthOpacity && cacheVolWLinRegBandsDetrended[idx].SevenEighthVisible == sevenEighthVisible && cacheVolWLinRegBandsDetrended[idx].MiddleBrushSerialize == middleBrushSerialize && cacheVolWLinRegBandsDetrended[idx].MiddleDashStyle == middleDashStyle && cacheVolWLinRegBandsDetrended[idx].MiddleWidth == middleWidth && cacheVolWLinRegBandsDetrended[idx].MiddleOpacity == middleOpacity && cacheVolWLinRegBandsDetrended[idx].MiddleVisible == middleVisible && cacheVolWLinRegBandsDetrended[idx].EqualsInput(input))
						return cacheVolWLinRegBandsDetrended[idx];
			return CacheIndicator<Evan.VolWLinRegBandsDetrended>(new Evan.VolWLinRegBandsDetrended(){ LengthMode = lengthMode, Length = length, VolumeWeighted = volumeWeighted, StdDevBands = stdDevBands, Visibility = visibility, CandleType = candleType, UseSecondaryBarsForDisplay = useSecondaryBarsForDisplay, SecondaryPeriodType = secondaryPeriodType, SecondaryPeriodValue = secondaryPeriodValue, UpBrushSerialize = upBrushSerialize, DownBrushSerialize = downBrushSerialize, WickWidth = wickWidth, ShowDiagnostics = showDiagnostics, ZeroLineBrushSerialize = zeroLineBrushSerialize, ZeroLineDashStyle = zeroLineDashStyle, ZeroLineWidth = zeroLineWidth, ZeroLineOpacity = zeroLineOpacity, ZeroLineVisible = zeroLineVisible, WholeBrushSerialize = wholeBrushSerialize, WholeDashStyle = wholeDashStyle, WholeWidth = wholeWidth, WholeOpacity = wholeOpacity, WholeVisible = wholeVisible, HalfBrushSerialize = halfBrushSerialize, HalfDashStyle = halfDashStyle, HalfWidth = halfWidth, HalfOpacity = halfOpacity, HalfVisible = halfVisible, ThirdBrushSerialize = thirdBrushSerialize, ThirdDashStyle = thirdDashStyle, ThirdWidth = thirdWidth, ThirdOpacity = thirdOpacity, ThirdVisible = thirdVisible, TwoThirdBrushSerialize = twoThirdBrushSerialize, TwoThirdDashStyle = twoThirdDashStyle, TwoThirdWidth = twoThirdWidth, TwoThirdOpacity = twoThirdOpacity, TwoThirdVisible = twoThirdVisible, QuarterBrushSerialize = quarterBrushSerialize, QuarterDashStyle = quarterDashStyle, QuarterWidth = quarterWidth, QuarterOpacity = quarterOpacity, QuarterVisible = quarterVisible, ThreeQuarterBrushSerialize = threeQuarterBrushSerialize, ThreeQuarterDashStyle = threeQuarterDashStyle, ThreeQuarterWidth = threeQuarterWidth, ThreeQuarterOpacity = threeQuarterOpacity, ThreeQuarterVisible = threeQuarterVisible, SixthBrushSerialize = sixthBrushSerialize, SixthDashStyle = sixthDashStyle, SixthWidth = sixthWidth, SixthOpacity = sixthOpacity, SixthVisible = sixthVisible, FiveSixthBrushSerialize = fiveSixthBrushSerialize, FiveSixthDashStyle = fiveSixthDashStyle, FiveSixthWidth = fiveSixthWidth, FiveSixthOpacity = fiveSixthOpacity, FiveSixthVisible = fiveSixthVisible, EighthBrushSerialize = eighthBrushSerialize, EighthDashStyle = eighthDashStyle, EighthWidth = eighthWidth, EighthOpacity = eighthOpacity, EighthVisible = eighthVisible, ThreeEighthBrushSerialize = threeEighthBrushSerialize, ThreeEighthDashStyle = threeEighthDashStyle, ThreeEighthWidth = threeEighthWidth, ThreeEighthOpacity = threeEighthOpacity, ThreeEighthVisible = threeEighthVisible, FiveEighthBrushSerialize = fiveEighthBrushSerialize, FiveEighthDashStyle = fiveEighthDashStyle, FiveEighthWidth = fiveEighthWidth, FiveEighthOpacity = fiveEighthOpacity, FiveEighthVisible = fiveEighthVisible, SevenEighthBrushSerialize = sevenEighthBrushSerialize, SevenEighthDashStyle = sevenEighthDashStyle, SevenEighthWidth = sevenEighthWidth, SevenEighthOpacity = sevenEighthOpacity, SevenEighthVisible = sevenEighthVisible, MiddleBrushSerialize = middleBrushSerialize, MiddleDashStyle = middleDashStyle, MiddleWidth = middleWidth, MiddleOpacity = middleOpacity, MiddleVisible = middleVisible }, input, ref cacheVolWLinRegBandsDetrended);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.VolWLinRegBandsDetrended VolWLinRegBandsDetrended(LengthUnit lengthMode, int length, bool volumeWeighted, SdBandCount stdDevBands, BandVisibility visibility, CandleDisplayType candleType, bool useSecondaryBarsForDisplay, BarsPeriodType secondaryPeriodType, int secondaryPeriodValue, string upBrushSerialize, string downBrushSerialize, int wickWidth, bool showDiagnostics, string zeroLineBrushSerialize, DashStyleHelper zeroLineDashStyle, int zeroLineWidth, double zeroLineOpacity, bool zeroLineVisible, string wholeBrushSerialize, DashStyleHelper wholeDashStyle, int wholeWidth, double wholeOpacity, bool wholeVisible, string halfBrushSerialize, DashStyleHelper halfDashStyle, int halfWidth, double halfOpacity, bool halfVisible, string thirdBrushSerialize, DashStyleHelper thirdDashStyle, int thirdWidth, double thirdOpacity, bool thirdVisible, string twoThirdBrushSerialize, DashStyleHelper twoThirdDashStyle, int twoThirdWidth, double twoThirdOpacity, bool twoThirdVisible, string quarterBrushSerialize, DashStyleHelper quarterDashStyle, int quarterWidth, double quarterOpacity, bool quarterVisible, string threeQuarterBrushSerialize, DashStyleHelper threeQuarterDashStyle, int threeQuarterWidth, double threeQuarterOpacity, bool threeQuarterVisible, string sixthBrushSerialize, DashStyleHelper sixthDashStyle, int sixthWidth, double sixthOpacity, bool sixthVisible, string fiveSixthBrushSerialize, DashStyleHelper fiveSixthDashStyle, int fiveSixthWidth, double fiveSixthOpacity, bool fiveSixthVisible, string eighthBrushSerialize, DashStyleHelper eighthDashStyle, int eighthWidth, double eighthOpacity, bool eighthVisible, string threeEighthBrushSerialize, DashStyleHelper threeEighthDashStyle, int threeEighthWidth, double threeEighthOpacity, bool threeEighthVisible, string fiveEighthBrushSerialize, DashStyleHelper fiveEighthDashStyle, int fiveEighthWidth, double fiveEighthOpacity, bool fiveEighthVisible, string sevenEighthBrushSerialize, DashStyleHelper sevenEighthDashStyle, int sevenEighthWidth, double sevenEighthOpacity, bool sevenEighthVisible, string middleBrushSerialize, DashStyleHelper middleDashStyle, int middleWidth, double middleOpacity, bool middleVisible)
		{
			return indicator.VolWLinRegBandsDetrended(Input, lengthMode, length, volumeWeighted, stdDevBands, visibility, candleType, useSecondaryBarsForDisplay, secondaryPeriodType, secondaryPeriodValue, upBrushSerialize, downBrushSerialize, wickWidth, showDiagnostics, zeroLineBrushSerialize, zeroLineDashStyle, zeroLineWidth, zeroLineOpacity, zeroLineVisible, wholeBrushSerialize, wholeDashStyle, wholeWidth, wholeOpacity, wholeVisible, halfBrushSerialize, halfDashStyle, halfWidth, halfOpacity, halfVisible, thirdBrushSerialize, thirdDashStyle, thirdWidth, thirdOpacity, thirdVisible, twoThirdBrushSerialize, twoThirdDashStyle, twoThirdWidth, twoThirdOpacity, twoThirdVisible, quarterBrushSerialize, quarterDashStyle, quarterWidth, quarterOpacity, quarterVisible, threeQuarterBrushSerialize, threeQuarterDashStyle, threeQuarterWidth, threeQuarterOpacity, threeQuarterVisible, sixthBrushSerialize, sixthDashStyle, sixthWidth, sixthOpacity, sixthVisible, fiveSixthBrushSerialize, fiveSixthDashStyle, fiveSixthWidth, fiveSixthOpacity, fiveSixthVisible, eighthBrushSerialize, eighthDashStyle, eighthWidth, eighthOpacity, eighthVisible, threeEighthBrushSerialize, threeEighthDashStyle, threeEighthWidth, threeEighthOpacity, threeEighthVisible, fiveEighthBrushSerialize, fiveEighthDashStyle, fiveEighthWidth, fiveEighthOpacity, fiveEighthVisible, sevenEighthBrushSerialize, sevenEighthDashStyle, sevenEighthWidth, sevenEighthOpacity, sevenEighthVisible, middleBrushSerialize, middleDashStyle, middleWidth, middleOpacity, middleVisible);
		}

		public Indicators.Evan.VolWLinRegBandsDetrended VolWLinRegBandsDetrended(ISeries<double> input , LengthUnit lengthMode, int length, bool volumeWeighted, SdBandCount stdDevBands, BandVisibility visibility, CandleDisplayType candleType, bool useSecondaryBarsForDisplay, BarsPeriodType secondaryPeriodType, int secondaryPeriodValue, string upBrushSerialize, string downBrushSerialize, int wickWidth, bool showDiagnostics, string zeroLineBrushSerialize, DashStyleHelper zeroLineDashStyle, int zeroLineWidth, double zeroLineOpacity, bool zeroLineVisible, string wholeBrushSerialize, DashStyleHelper wholeDashStyle, int wholeWidth, double wholeOpacity, bool wholeVisible, string halfBrushSerialize, DashStyleHelper halfDashStyle, int halfWidth, double halfOpacity, bool halfVisible, string thirdBrushSerialize, DashStyleHelper thirdDashStyle, int thirdWidth, double thirdOpacity, bool thirdVisible, string twoThirdBrushSerialize, DashStyleHelper twoThirdDashStyle, int twoThirdWidth, double twoThirdOpacity, bool twoThirdVisible, string quarterBrushSerialize, DashStyleHelper quarterDashStyle, int quarterWidth, double quarterOpacity, bool quarterVisible, string threeQuarterBrushSerialize, DashStyleHelper threeQuarterDashStyle, int threeQuarterWidth, double threeQuarterOpacity, bool threeQuarterVisible, string sixthBrushSerialize, DashStyleHelper sixthDashStyle, int sixthWidth, double sixthOpacity, bool sixthVisible, string fiveSixthBrushSerialize, DashStyleHelper fiveSixthDashStyle, int fiveSixthWidth, double fiveSixthOpacity, bool fiveSixthVisible, string eighthBrushSerialize, DashStyleHelper eighthDashStyle, int eighthWidth, double eighthOpacity, bool eighthVisible, string threeEighthBrushSerialize, DashStyleHelper threeEighthDashStyle, int threeEighthWidth, double threeEighthOpacity, bool threeEighthVisible, string fiveEighthBrushSerialize, DashStyleHelper fiveEighthDashStyle, int fiveEighthWidth, double fiveEighthOpacity, bool fiveEighthVisible, string sevenEighthBrushSerialize, DashStyleHelper sevenEighthDashStyle, int sevenEighthWidth, double sevenEighthOpacity, bool sevenEighthVisible, string middleBrushSerialize, DashStyleHelper middleDashStyle, int middleWidth, double middleOpacity, bool middleVisible)
		{
			return indicator.VolWLinRegBandsDetrended(input, lengthMode, length, volumeWeighted, stdDevBands, visibility, candleType, useSecondaryBarsForDisplay, secondaryPeriodType, secondaryPeriodValue, upBrushSerialize, downBrushSerialize, wickWidth, showDiagnostics, zeroLineBrushSerialize, zeroLineDashStyle, zeroLineWidth, zeroLineOpacity, zeroLineVisible, wholeBrushSerialize, wholeDashStyle, wholeWidth, wholeOpacity, wholeVisible, halfBrushSerialize, halfDashStyle, halfWidth, halfOpacity, halfVisible, thirdBrushSerialize, thirdDashStyle, thirdWidth, thirdOpacity, thirdVisible, twoThirdBrushSerialize, twoThirdDashStyle, twoThirdWidth, twoThirdOpacity, twoThirdVisible, quarterBrushSerialize, quarterDashStyle, quarterWidth, quarterOpacity, quarterVisible, threeQuarterBrushSerialize, threeQuarterDashStyle, threeQuarterWidth, threeQuarterOpacity, threeQuarterVisible, sixthBrushSerialize, sixthDashStyle, sixthWidth, sixthOpacity, sixthVisible, fiveSixthBrushSerialize, fiveSixthDashStyle, fiveSixthWidth, fiveSixthOpacity, fiveSixthVisible, eighthBrushSerialize, eighthDashStyle, eighthWidth, eighthOpacity, eighthVisible, threeEighthBrushSerialize, threeEighthDashStyle, threeEighthWidth, threeEighthOpacity, threeEighthVisible, fiveEighthBrushSerialize, fiveEighthDashStyle, fiveEighthWidth, fiveEighthOpacity, fiveEighthVisible, sevenEighthBrushSerialize, sevenEighthDashStyle, sevenEighthWidth, sevenEighthOpacity, sevenEighthVisible, middleBrushSerialize, middleDashStyle, middleWidth, middleOpacity, middleVisible);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.VolWLinRegBandsDetrended VolWLinRegBandsDetrended(LengthUnit lengthMode, int length, bool volumeWeighted, SdBandCount stdDevBands, BandVisibility visibility, CandleDisplayType candleType, bool useSecondaryBarsForDisplay, BarsPeriodType secondaryPeriodType, int secondaryPeriodValue, string upBrushSerialize, string downBrushSerialize, int wickWidth, bool showDiagnostics, string zeroLineBrushSerialize, DashStyleHelper zeroLineDashStyle, int zeroLineWidth, double zeroLineOpacity, bool zeroLineVisible, string wholeBrushSerialize, DashStyleHelper wholeDashStyle, int wholeWidth, double wholeOpacity, bool wholeVisible, string halfBrushSerialize, DashStyleHelper halfDashStyle, int halfWidth, double halfOpacity, bool halfVisible, string thirdBrushSerialize, DashStyleHelper thirdDashStyle, int thirdWidth, double thirdOpacity, bool thirdVisible, string twoThirdBrushSerialize, DashStyleHelper twoThirdDashStyle, int twoThirdWidth, double twoThirdOpacity, bool twoThirdVisible, string quarterBrushSerialize, DashStyleHelper quarterDashStyle, int quarterWidth, double quarterOpacity, bool quarterVisible, string threeQuarterBrushSerialize, DashStyleHelper threeQuarterDashStyle, int threeQuarterWidth, double threeQuarterOpacity, bool threeQuarterVisible, string sixthBrushSerialize, DashStyleHelper sixthDashStyle, int sixthWidth, double sixthOpacity, bool sixthVisible, string fiveSixthBrushSerialize, DashStyleHelper fiveSixthDashStyle, int fiveSixthWidth, double fiveSixthOpacity, bool fiveSixthVisible, string eighthBrushSerialize, DashStyleHelper eighthDashStyle, int eighthWidth, double eighthOpacity, bool eighthVisible, string threeEighthBrushSerialize, DashStyleHelper threeEighthDashStyle, int threeEighthWidth, double threeEighthOpacity, bool threeEighthVisible, string fiveEighthBrushSerialize, DashStyleHelper fiveEighthDashStyle, int fiveEighthWidth, double fiveEighthOpacity, bool fiveEighthVisible, string sevenEighthBrushSerialize, DashStyleHelper sevenEighthDashStyle, int sevenEighthWidth, double sevenEighthOpacity, bool sevenEighthVisible, string middleBrushSerialize, DashStyleHelper middleDashStyle, int middleWidth, double middleOpacity, bool middleVisible)
		{
			return indicator.VolWLinRegBandsDetrended(Input, lengthMode, length, volumeWeighted, stdDevBands, visibility, candleType, useSecondaryBarsForDisplay, secondaryPeriodType, secondaryPeriodValue, upBrushSerialize, downBrushSerialize, wickWidth, showDiagnostics, zeroLineBrushSerialize, zeroLineDashStyle, zeroLineWidth, zeroLineOpacity, zeroLineVisible, wholeBrushSerialize, wholeDashStyle, wholeWidth, wholeOpacity, wholeVisible, halfBrushSerialize, halfDashStyle, halfWidth, halfOpacity, halfVisible, thirdBrushSerialize, thirdDashStyle, thirdWidth, thirdOpacity, thirdVisible, twoThirdBrushSerialize, twoThirdDashStyle, twoThirdWidth, twoThirdOpacity, twoThirdVisible, quarterBrushSerialize, quarterDashStyle, quarterWidth, quarterOpacity, quarterVisible, threeQuarterBrushSerialize, threeQuarterDashStyle, threeQuarterWidth, threeQuarterOpacity, threeQuarterVisible, sixthBrushSerialize, sixthDashStyle, sixthWidth, sixthOpacity, sixthVisible, fiveSixthBrushSerialize, fiveSixthDashStyle, fiveSixthWidth, fiveSixthOpacity, fiveSixthVisible, eighthBrushSerialize, eighthDashStyle, eighthWidth, eighthOpacity, eighthVisible, threeEighthBrushSerialize, threeEighthDashStyle, threeEighthWidth, threeEighthOpacity, threeEighthVisible, fiveEighthBrushSerialize, fiveEighthDashStyle, fiveEighthWidth, fiveEighthOpacity, fiveEighthVisible, sevenEighthBrushSerialize, sevenEighthDashStyle, sevenEighthWidth, sevenEighthOpacity, sevenEighthVisible, middleBrushSerialize, middleDashStyle, middleWidth, middleOpacity, middleVisible);
		}

		public Indicators.Evan.VolWLinRegBandsDetrended VolWLinRegBandsDetrended(ISeries<double> input , LengthUnit lengthMode, int length, bool volumeWeighted, SdBandCount stdDevBands, BandVisibility visibility, CandleDisplayType candleType, bool useSecondaryBarsForDisplay, BarsPeriodType secondaryPeriodType, int secondaryPeriodValue, string upBrushSerialize, string downBrushSerialize, int wickWidth, bool showDiagnostics, string zeroLineBrushSerialize, DashStyleHelper zeroLineDashStyle, int zeroLineWidth, double zeroLineOpacity, bool zeroLineVisible, string wholeBrushSerialize, DashStyleHelper wholeDashStyle, int wholeWidth, double wholeOpacity, bool wholeVisible, string halfBrushSerialize, DashStyleHelper halfDashStyle, int halfWidth, double halfOpacity, bool halfVisible, string thirdBrushSerialize, DashStyleHelper thirdDashStyle, int thirdWidth, double thirdOpacity, bool thirdVisible, string twoThirdBrushSerialize, DashStyleHelper twoThirdDashStyle, int twoThirdWidth, double twoThirdOpacity, bool twoThirdVisible, string quarterBrushSerialize, DashStyleHelper quarterDashStyle, int quarterWidth, double quarterOpacity, bool quarterVisible, string threeQuarterBrushSerialize, DashStyleHelper threeQuarterDashStyle, int threeQuarterWidth, double threeQuarterOpacity, bool threeQuarterVisible, string sixthBrushSerialize, DashStyleHelper sixthDashStyle, int sixthWidth, double sixthOpacity, bool sixthVisible, string fiveSixthBrushSerialize, DashStyleHelper fiveSixthDashStyle, int fiveSixthWidth, double fiveSixthOpacity, bool fiveSixthVisible, string eighthBrushSerialize, DashStyleHelper eighthDashStyle, int eighthWidth, double eighthOpacity, bool eighthVisible, string threeEighthBrushSerialize, DashStyleHelper threeEighthDashStyle, int threeEighthWidth, double threeEighthOpacity, bool threeEighthVisible, string fiveEighthBrushSerialize, DashStyleHelper fiveEighthDashStyle, int fiveEighthWidth, double fiveEighthOpacity, bool fiveEighthVisible, string sevenEighthBrushSerialize, DashStyleHelper sevenEighthDashStyle, int sevenEighthWidth, double sevenEighthOpacity, bool sevenEighthVisible, string middleBrushSerialize, DashStyleHelper middleDashStyle, int middleWidth, double middleOpacity, bool middleVisible)
		{
			return indicator.VolWLinRegBandsDetrended(input, lengthMode, length, volumeWeighted, stdDevBands, visibility, candleType, useSecondaryBarsForDisplay, secondaryPeriodType, secondaryPeriodValue, upBrushSerialize, downBrushSerialize, wickWidth, showDiagnostics, zeroLineBrushSerialize, zeroLineDashStyle, zeroLineWidth, zeroLineOpacity, zeroLineVisible, wholeBrushSerialize, wholeDashStyle, wholeWidth, wholeOpacity, wholeVisible, halfBrushSerialize, halfDashStyle, halfWidth, halfOpacity, halfVisible, thirdBrushSerialize, thirdDashStyle, thirdWidth, thirdOpacity, thirdVisible, twoThirdBrushSerialize, twoThirdDashStyle, twoThirdWidth, twoThirdOpacity, twoThirdVisible, quarterBrushSerialize, quarterDashStyle, quarterWidth, quarterOpacity, quarterVisible, threeQuarterBrushSerialize, threeQuarterDashStyle, threeQuarterWidth, threeQuarterOpacity, threeQuarterVisible, sixthBrushSerialize, sixthDashStyle, sixthWidth, sixthOpacity, sixthVisible, fiveSixthBrushSerialize, fiveSixthDashStyle, fiveSixthWidth, fiveSixthOpacity, fiveSixthVisible, eighthBrushSerialize, eighthDashStyle, eighthWidth, eighthOpacity, eighthVisible, threeEighthBrushSerialize, threeEighthDashStyle, threeEighthWidth, threeEighthOpacity, threeEighthVisible, fiveEighthBrushSerialize, fiveEighthDashStyle, fiveEighthWidth, fiveEighthOpacity, fiveEighthVisible, sevenEighthBrushSerialize, sevenEighthDashStyle, sevenEighthWidth, sevenEighthOpacity, sevenEighthVisible, middleBrushSerialize, middleDashStyle, middleWidth, middleOpacity, middleVisible);
		}
	}
}

#endregion
