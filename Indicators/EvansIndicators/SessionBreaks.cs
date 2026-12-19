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
using NinjaTrader.NinjaScript.DrawingTools;
#endregion

namespace NinjaTrader.NinjaScript.Indicators.Evan
{
	[CategoryOrder("Monday",    1)]
	[CategoryOrder("Tuesday",   2)]
	[CategoryOrder("Wednesday", 3)]
	[CategoryOrder("Thursday",  4)]
	[CategoryOrder("Friday",    5)]
	[CategoryOrder("Saturday",  6)]
	[CategoryOrder("Sunday",    7)]
	public class SessionBreaks : Indicator
	{
		private SessionIterator sessionIterator;

		public override string DisplayName => State == State.SetDefaults ? Name : string.Empty;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description		= "Color-coded vertical session break lines and background shading per day of week.";
				Name			= "SessionBreaks";
				Calculate		= Calculate.OnBarClose;
				IsOverlay		= true;
				IsChartOnly		= true;
				DisplayInDataBox = false;
				DrawOnPricePanel = true;
				PaintPriceMarkers = false;
				IsSuspendedWhileInactive = true;
				MaximumBarsLookBack = MaximumBarsLookBack.TwoHundredFiftySix;

				// ── Monday ──
				MonLineEnabled		= true;
				MonShadeEnabled		= false;
				MonLineBrush		= Brushes.Yellow;
				MonLineDashStyle	= DashStyleHelper.Solid;
				MonLineWidth		= 2;
				MonLineOpacity		= 80;
				MonShadeBrush		= Brushes.Yellow;
				MonShadeOpacity		= 10;

				// ── Tuesday ──
				TueLineEnabled		= true;
				TueShadeEnabled		= false;
				TueLineBrush		= Brushes.DimGray;
				TueLineDashStyle	= DashStyleHelper.Dash;
				TueLineWidth		= 1;
				TueLineOpacity		= 60;
				TueShadeBrush		= Brushes.DimGray;
				TueShadeOpacity		= 8;

				// ── Wednesday ──
				WedLineEnabled		= true;
				WedShadeEnabled		= false;
				WedLineBrush		= Brushes.DimGray;
				WedLineDashStyle	= DashStyleHelper.Dash;
				WedLineWidth		= 1;
				WedLineOpacity		= 60;
				WedShadeBrush		= Brushes.DimGray;
				WedShadeOpacity		= 8;

				// ── Thursday ──
				ThuLineEnabled		= true;
				ThuShadeEnabled		= false;
				ThuLineBrush		= Brushes.DimGray;
				ThuLineDashStyle	= DashStyleHelper.Dash;
				ThuLineWidth		= 1;
				ThuLineOpacity		= 60;
				ThuShadeBrush		= Brushes.DimGray;
				ThuShadeOpacity		= 8;

				// ── Friday ──
				FriLineEnabled		= true;
				FriShadeEnabled		= false;
				FriLineBrush		= Brushes.DimGray;
				FriLineDashStyle	= DashStyleHelper.Dash;
				FriLineWidth		= 1;
				FriLineOpacity		= 60;
				FriShadeBrush		= Brushes.DimGray;
				FriShadeOpacity		= 8;

				// ── Saturday ──
				SatLineEnabled		= false;
				SatShadeEnabled		= false;
				SatLineBrush		= Brushes.DarkSlateGray;
				SatLineDashStyle	= DashStyleHelper.Dot;
				SatLineWidth		= 1;
				SatLineOpacity		= 40;
				SatShadeBrush		= Brushes.DarkSlateGray;
				SatShadeOpacity		= 5;

				// ── Sunday ──
				SunLineEnabled		= false;
				SunShadeEnabled		= false;
				SunLineBrush		= Brushes.DarkSlateGray;
				SunLineDashStyle	= DashStyleHelper.Dot;
				SunLineWidth		= 1;
				SunLineOpacity		= 40;
				SunShadeBrush		= Brushes.DarkSlateGray;
				SunShadeOpacity		= 5;
			}
			else if (State == State.DataLoaded)
			{
				sessionIterator = new SessionIterator(Bars);
			}
		}

		protected override void OnBarUpdate()
		{
			if (!Bars.IsFirstBarOfSession)
				return;

			// Use SessionIterator to get the exchange trading day
			// (e.g. Sunday evening session open → Monday trading day)
			sessionIterator.GetNextSession(Time[0], false);
			DayOfWeek dow = sessionIterator.ActualTradingDayExchange.DayOfWeek;

			bool drawLine;
			bool drawShade;
			Brush lineBrush;
			DashStyleHelper lineDash;
			int lineWidth;
			int lineOpacity;
			Brush shadeBrush;
			int shadeOpacity;

			switch (dow)
			{
				case DayOfWeek.Monday:
					drawLine = MonLineEnabled; drawShade = MonShadeEnabled;
					lineBrush = MonLineBrush; lineDash = MonLineDashStyle; lineWidth = MonLineWidth; lineOpacity = MonLineOpacity;
					shadeBrush = MonShadeBrush; shadeOpacity = MonShadeOpacity;
					break;
				case DayOfWeek.Tuesday:
					drawLine = TueLineEnabled; drawShade = TueShadeEnabled;
					lineBrush = TueLineBrush; lineDash = TueLineDashStyle; lineWidth = TueLineWidth; lineOpacity = TueLineOpacity;
					shadeBrush = TueShadeBrush; shadeOpacity = TueShadeOpacity;
					break;
				case DayOfWeek.Wednesday:
					drawLine = WedLineEnabled; drawShade = WedShadeEnabled;
					lineBrush = WedLineBrush; lineDash = WedLineDashStyle; lineWidth = WedLineWidth; lineOpacity = WedLineOpacity;
					shadeBrush = WedShadeBrush; shadeOpacity = WedShadeOpacity;
					break;
				case DayOfWeek.Thursday:
					drawLine = ThuLineEnabled; drawShade = ThuShadeEnabled;
					lineBrush = ThuLineBrush; lineDash = ThuLineDashStyle; lineWidth = ThuLineWidth; lineOpacity = ThuLineOpacity;
					shadeBrush = ThuShadeBrush; shadeOpacity = ThuShadeOpacity;
					break;
				case DayOfWeek.Friday:
					drawLine = FriLineEnabled; drawShade = FriShadeEnabled;
					lineBrush = FriLineBrush; lineDash = FriLineDashStyle; lineWidth = FriLineWidth; lineOpacity = FriLineOpacity;
					shadeBrush = FriShadeBrush; shadeOpacity = FriShadeOpacity;
					break;
				case DayOfWeek.Saturday:
					drawLine = SatLineEnabled; drawShade = SatShadeEnabled;
					lineBrush = SatLineBrush; lineDash = SatLineDashStyle; lineWidth = SatLineWidth; lineOpacity = SatLineOpacity;
					shadeBrush = SatShadeBrush; shadeOpacity = SatShadeOpacity;
					break;
				case DayOfWeek.Sunday:
					drawLine = SunLineEnabled; drawShade = SunShadeEnabled;
					lineBrush = SunLineBrush; lineDash = SunLineDashStyle; lineWidth = SunLineWidth; lineOpacity = SunLineOpacity;
					shadeBrush = SunShadeBrush; shadeOpacity = SunShadeOpacity;
					break;
				default:
					return;
			}

			// ── Vertical line ──
			if (drawLine && lineBrush != null)
			{
				Brush b = ApplyOpacity(lineBrush, lineOpacity);
				Draw.VerticalLine(this, "SB_L_" + CurrentBar, 0, b, lineDash, lineWidth);
			}

			// ── Background shade ──
			if (drawShade && shadeBrush != null)
			{
				BackBrushes[0] = ApplyOpacity(shadeBrush, shadeOpacity);
			}
		}

		#region ── Helpers ──

		private static Brush ApplyOpacity(Brush source, int opacityPercent)
		{
			if (source == null) return null;
			double alpha = Math.Max(0, Math.Min(100, opacityPercent)) / 100.0;
			if (source is SolidColorBrush scb)
			{
				var c = scb.Color;
				return new SolidColorBrush(System.Windows.Media.Color.FromArgb((byte)(alpha * 255), c.R, c.G, c.B));
			}
			Brush clone = source.Clone();
			clone.Opacity = alpha;
			return clone;
		}

		private string SerializeBrush(Brush b)
		{
			return b != null ? Serialize.BrushToString(b) : string.Empty;
		}

		private Brush DeserializeBrush(string s, Brush fallback)
		{
			if (string.IsNullOrWhiteSpace(s)) return fallback;
			return Serialize.StringToBrush(s) ?? fallback;
		}

		#endregion

		#region ══════════════════════ PROPERTIES ══════════════════════

		// ═══════════════════ MONDAY ═══════════════════

		[NinjaScriptProperty]
		[Display(Name = "Show Line", Order = 1, GroupName = "Monday")]
		public bool MonLineEnabled { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Show Shade", Order = 2, GroupName = "Monday")]
		public bool MonShadeEnabled { get; set; }

		[XmlIgnore]
		[Display(Name = "Line Color", Order = 3, GroupName = "Monday")]
		public Brush MonLineBrush { get; set; }

		[Browsable(false)]
		public string MonLineBrushSerialize
		{
			get { return SerializeBrush(MonLineBrush); }
			set { MonLineBrush = DeserializeBrush(value, Brushes.Yellow); }
		}

		[Display(Name = "Line Style", Order = 4, GroupName = "Monday")]
		public DashStyleHelper MonLineDashStyle { get; set; }

		[Range(1, 10)]
		[Display(Name = "Line Width", Order = 5, GroupName = "Monday")]
		public int MonLineWidth { get; set; }

		[Range(1, 100)]
		[Display(Name = "Line Opacity %", Order = 6, GroupName = "Monday")]
		public int MonLineOpacity { get; set; }

		[XmlIgnore]
		[Display(Name = "Shade Color", Order = 7, GroupName = "Monday")]
		public Brush MonShadeBrush { get; set; }

		[Browsable(false)]
		public string MonShadeBrushSerialize
		{
			get { return SerializeBrush(MonShadeBrush); }
			set { MonShadeBrush = DeserializeBrush(value, Brushes.Yellow); }
		}

		[Range(1, 100)]
		[Display(Name = "Shade Opacity %", Order = 8, GroupName = "Monday")]
		public int MonShadeOpacity { get; set; }

		// ═══════════════════ TUESDAY ═══════════════════

		[NinjaScriptProperty]
		[Display(Name = "Show Line", Order = 1, GroupName = "Tuesday")]
		public bool TueLineEnabled { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Show Shade", Order = 2, GroupName = "Tuesday")]
		public bool TueShadeEnabled { get; set; }

		[XmlIgnore]
		[Display(Name = "Line Color", Order = 3, GroupName = "Tuesday")]
		public Brush TueLineBrush { get; set; }

		[Browsable(false)]
		public string TueLineBrushSerialize
		{
			get { return SerializeBrush(TueLineBrush); }
			set { TueLineBrush = DeserializeBrush(value, Brushes.DimGray); }
		}

		[Display(Name = "Line Style", Order = 4, GroupName = "Tuesday")]
		public DashStyleHelper TueLineDashStyle { get; set; }

		[Range(1, 10)]
		[Display(Name = "Line Width", Order = 5, GroupName = "Tuesday")]
		public int TueLineWidth { get; set; }

		[Range(1, 100)]
		[Display(Name = "Line Opacity %", Order = 6, GroupName = "Tuesday")]
		public int TueLineOpacity { get; set; }

		[XmlIgnore]
		[Display(Name = "Shade Color", Order = 7, GroupName = "Tuesday")]
		public Brush TueShadeBrush { get; set; }

		[Browsable(false)]
		public string TueShadeBrushSerialize
		{
			get { return SerializeBrush(TueShadeBrush); }
			set { TueShadeBrush = DeserializeBrush(value, Brushes.DimGray); }
		}

		[Range(1, 100)]
		[Display(Name = "Shade Opacity %", Order = 8, GroupName = "Tuesday")]
		public int TueShadeOpacity { get; set; }

		// ═══════════════════ WEDNESDAY ═══════════════════

		[NinjaScriptProperty]
		[Display(Name = "Show Line", Order = 1, GroupName = "Wednesday")]
		public bool WedLineEnabled { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Show Shade", Order = 2, GroupName = "Wednesday")]
		public bool WedShadeEnabled { get; set; }

		[XmlIgnore]
		[Display(Name = "Line Color", Order = 3, GroupName = "Wednesday")]
		public Brush WedLineBrush { get; set; }

		[Browsable(false)]
		public string WedLineBrushSerialize
		{
			get { return SerializeBrush(WedLineBrush); }
			set { WedLineBrush = DeserializeBrush(value, Brushes.DimGray); }
		}

		[Display(Name = "Line Style", Order = 4, GroupName = "Wednesday")]
		public DashStyleHelper WedLineDashStyle { get; set; }

		[Range(1, 10)]
		[Display(Name = "Line Width", Order = 5, GroupName = "Wednesday")]
		public int WedLineWidth { get; set; }

		[Range(1, 100)]
		[Display(Name = "Line Opacity %", Order = 6, GroupName = "Wednesday")]
		public int WedLineOpacity { get; set; }

		[XmlIgnore]
		[Display(Name = "Shade Color", Order = 7, GroupName = "Wednesday")]
		public Brush WedShadeBrush { get; set; }

		[Browsable(false)]
		public string WedShadeBrushSerialize
		{
			get { return SerializeBrush(WedShadeBrush); }
			set { WedShadeBrush = DeserializeBrush(value, Brushes.DimGray); }
		}

		[Range(1, 100)]
		[Display(Name = "Shade Opacity %", Order = 8, GroupName = "Wednesday")]
		public int WedShadeOpacity { get; set; }

		// ═══════════════════ THURSDAY ═══════════════════

		[NinjaScriptProperty]
		[Display(Name = "Show Line", Order = 1, GroupName = "Thursday")]
		public bool ThuLineEnabled { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Show Shade", Order = 2, GroupName = "Thursday")]
		public bool ThuShadeEnabled { get; set; }

		[XmlIgnore]
		[Display(Name = "Line Color", Order = 3, GroupName = "Thursday")]
		public Brush ThuLineBrush { get; set; }

		[Browsable(false)]
		public string ThuLineBrushSerialize
		{
			get { return SerializeBrush(ThuLineBrush); }
			set { ThuLineBrush = DeserializeBrush(value, Brushes.DimGray); }
		}

		[Display(Name = "Line Style", Order = 4, GroupName = "Thursday")]
		public DashStyleHelper ThuLineDashStyle { get; set; }

		[Range(1, 10)]
		[Display(Name = "Line Width", Order = 5, GroupName = "Thursday")]
		public int ThuLineWidth { get; set; }

		[Range(1, 100)]
		[Display(Name = "Line Opacity %", Order = 6, GroupName = "Thursday")]
		public int ThuLineOpacity { get; set; }

		[XmlIgnore]
		[Display(Name = "Shade Color", Order = 7, GroupName = "Thursday")]
		public Brush ThuShadeBrush { get; set; }

		[Browsable(false)]
		public string ThuShadeBrushSerialize
		{
			get { return SerializeBrush(ThuShadeBrush); }
			set { ThuShadeBrush = DeserializeBrush(value, Brushes.DimGray); }
		}

		[Range(1, 100)]
		[Display(Name = "Shade Opacity %", Order = 8, GroupName = "Thursday")]
		public int ThuShadeOpacity { get; set; }

		// ═══════════════════ FRIDAY ═══════════════════

		[NinjaScriptProperty]
		[Display(Name = "Show Line", Order = 1, GroupName = "Friday")]
		public bool FriLineEnabled { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Show Shade", Order = 2, GroupName = "Friday")]
		public bool FriShadeEnabled { get; set; }

		[XmlIgnore]
		[Display(Name = "Line Color", Order = 3, GroupName = "Friday")]
		public Brush FriLineBrush { get; set; }

		[Browsable(false)]
		public string FriLineBrushSerialize
		{
			get { return SerializeBrush(FriLineBrush); }
			set { FriLineBrush = DeserializeBrush(value, Brushes.DimGray); }
		}

		[Display(Name = "Line Style", Order = 4, GroupName = "Friday")]
		public DashStyleHelper FriLineDashStyle { get; set; }

		[Range(1, 10)]
		[Display(Name = "Line Width", Order = 5, GroupName = "Friday")]
		public int FriLineWidth { get; set; }

		[Range(1, 100)]
		[Display(Name = "Line Opacity %", Order = 6, GroupName = "Friday")]
		public int FriLineOpacity { get; set; }

		[XmlIgnore]
		[Display(Name = "Shade Color", Order = 7, GroupName = "Friday")]
		public Brush FriShadeBrush { get; set; }

		[Browsable(false)]
		public string FriShadeBrushSerialize
		{
			get { return SerializeBrush(FriShadeBrush); }
			set { FriShadeBrush = DeserializeBrush(value, Brushes.DimGray); }
		}

		[Range(1, 100)]
		[Display(Name = "Shade Opacity %", Order = 8, GroupName = "Friday")]
		public int FriShadeOpacity { get; set; }

		// ═══════════════════ SATURDAY ═══════════════════

		[NinjaScriptProperty]
		[Display(Name = "Show Line", Order = 1, GroupName = "Saturday")]
		public bool SatLineEnabled { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Show Shade", Order = 2, GroupName = "Saturday")]
		public bool SatShadeEnabled { get; set; }

		[XmlIgnore]
		[Display(Name = "Line Color", Order = 3, GroupName = "Saturday")]
		public Brush SatLineBrush { get; set; }

		[Browsable(false)]
		public string SatLineBrushSerialize
		{
			get { return SerializeBrush(SatLineBrush); }
			set { SatLineBrush = DeserializeBrush(value, Brushes.DarkSlateGray); }
		}

		[Display(Name = "Line Style", Order = 4, GroupName = "Saturday")]
		public DashStyleHelper SatLineDashStyle { get; set; }

		[Range(1, 10)]
		[Display(Name = "Line Width", Order = 5, GroupName = "Saturday")]
		public int SatLineWidth { get; set; }

		[Range(1, 100)]
		[Display(Name = "Line Opacity %", Order = 6, GroupName = "Saturday")]
		public int SatLineOpacity { get; set; }

		[XmlIgnore]
		[Display(Name = "Shade Color", Order = 7, GroupName = "Saturday")]
		public Brush SatShadeBrush { get; set; }

		[Browsable(false)]
		public string SatShadeBrushSerialize
		{
			get { return SerializeBrush(SatShadeBrush); }
			set { SatShadeBrush = DeserializeBrush(value, Brushes.DarkSlateGray); }
		}

		[Range(1, 100)]
		[Display(Name = "Shade Opacity %", Order = 8, GroupName = "Saturday")]
		public int SatShadeOpacity { get; set; }

		// ═══════════════════ SUNDAY ═══════════════════

		[NinjaScriptProperty]
		[Display(Name = "Show Line", Order = 1, GroupName = "Sunday")]
		public bool SunLineEnabled { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Show Shade", Order = 2, GroupName = "Sunday")]
		public bool SunShadeEnabled { get; set; }

		[XmlIgnore]
		[Display(Name = "Line Color", Order = 3, GroupName = "Sunday")]
		public Brush SunLineBrush { get; set; }

		[Browsable(false)]
		public string SunLineBrushSerialize
		{
			get { return SerializeBrush(SunLineBrush); }
			set { SunLineBrush = DeserializeBrush(value, Brushes.DarkSlateGray); }
		}

		[Display(Name = "Line Style", Order = 4, GroupName = "Sunday")]
		public DashStyleHelper SunLineDashStyle { get; set; }

		[Range(1, 10)]
		[Display(Name = "Line Width", Order = 5, GroupName = "Sunday")]
		public int SunLineWidth { get; set; }

		[Range(1, 100)]
		[Display(Name = "Line Opacity %", Order = 6, GroupName = "Sunday")]
		public int SunLineOpacity { get; set; }

		[XmlIgnore]
		[Display(Name = "Shade Color", Order = 7, GroupName = "Sunday")]
		public Brush SunShadeBrush { get; set; }

		[Browsable(false)]
		public string SunShadeBrushSerialize
		{
			get { return SerializeBrush(SunShadeBrush); }
			set { SunShadeBrush = DeserializeBrush(value, Brushes.DarkSlateGray); }
		}

		[Range(1, 100)]
		[Display(Name = "Shade Opacity %", Order = 8, GroupName = "Sunday")]
		public int SunShadeOpacity { get; set; }

		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.SessionBreaks[] cacheSessionBreaks;
		public Evan.SessionBreaks SessionBreaks(bool monLineEnabled, bool monShadeEnabled, bool tueLineEnabled, bool tueShadeEnabled, bool wedLineEnabled, bool wedShadeEnabled, bool thuLineEnabled, bool thuShadeEnabled, bool friLineEnabled, bool friShadeEnabled, bool satLineEnabled, bool satShadeEnabled, bool sunLineEnabled, bool sunShadeEnabled)
		{
			return SessionBreaks(Input, monLineEnabled, monShadeEnabled, tueLineEnabled, tueShadeEnabled, wedLineEnabled, wedShadeEnabled, thuLineEnabled, thuShadeEnabled, friLineEnabled, friShadeEnabled, satLineEnabled, satShadeEnabled, sunLineEnabled, sunShadeEnabled);
		}

		public Evan.SessionBreaks SessionBreaks(ISeries<double> input, bool monLineEnabled, bool monShadeEnabled, bool tueLineEnabled, bool tueShadeEnabled, bool wedLineEnabled, bool wedShadeEnabled, bool thuLineEnabled, bool thuShadeEnabled, bool friLineEnabled, bool friShadeEnabled, bool satLineEnabled, bool satShadeEnabled, bool sunLineEnabled, bool sunShadeEnabled)
		{
			if (cacheSessionBreaks != null)
				for (int idx = 0; idx < cacheSessionBreaks.Length; idx++)
					if (cacheSessionBreaks[idx] != null && cacheSessionBreaks[idx].MonLineEnabled == monLineEnabled && cacheSessionBreaks[idx].MonShadeEnabled == monShadeEnabled && cacheSessionBreaks[idx].TueLineEnabled == tueLineEnabled && cacheSessionBreaks[idx].TueShadeEnabled == tueShadeEnabled && cacheSessionBreaks[idx].WedLineEnabled == wedLineEnabled && cacheSessionBreaks[idx].WedShadeEnabled == wedShadeEnabled && cacheSessionBreaks[idx].ThuLineEnabled == thuLineEnabled && cacheSessionBreaks[idx].ThuShadeEnabled == thuShadeEnabled && cacheSessionBreaks[idx].FriLineEnabled == friLineEnabled && cacheSessionBreaks[idx].FriShadeEnabled == friShadeEnabled && cacheSessionBreaks[idx].SatLineEnabled == satLineEnabled && cacheSessionBreaks[idx].SatShadeEnabled == satShadeEnabled && cacheSessionBreaks[idx].SunLineEnabled == sunLineEnabled && cacheSessionBreaks[idx].SunShadeEnabled == sunShadeEnabled && cacheSessionBreaks[idx].EqualsInput(input))
						return cacheSessionBreaks[idx];
			return CacheIndicator<Evan.SessionBreaks>(new Evan.SessionBreaks(){ MonLineEnabled = monLineEnabled, MonShadeEnabled = monShadeEnabled, TueLineEnabled = tueLineEnabled, TueShadeEnabled = tueShadeEnabled, WedLineEnabled = wedLineEnabled, WedShadeEnabled = wedShadeEnabled, ThuLineEnabled = thuLineEnabled, ThuShadeEnabled = thuShadeEnabled, FriLineEnabled = friLineEnabled, FriShadeEnabled = friShadeEnabled, SatLineEnabled = satLineEnabled, SatShadeEnabled = satShadeEnabled, SunLineEnabled = sunLineEnabled, SunShadeEnabled = sunShadeEnabled }, input, ref cacheSessionBreaks);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.SessionBreaks SessionBreaks(bool monLineEnabled, bool monShadeEnabled, bool tueLineEnabled, bool tueShadeEnabled, bool wedLineEnabled, bool wedShadeEnabled, bool thuLineEnabled, bool thuShadeEnabled, bool friLineEnabled, bool friShadeEnabled, bool satLineEnabled, bool satShadeEnabled, bool sunLineEnabled, bool sunShadeEnabled)
		{
			return indicator.SessionBreaks(Input, monLineEnabled, monShadeEnabled, tueLineEnabled, tueShadeEnabled, wedLineEnabled, wedShadeEnabled, thuLineEnabled, thuShadeEnabled, friLineEnabled, friShadeEnabled, satLineEnabled, satShadeEnabled, sunLineEnabled, sunShadeEnabled);
		}

		public Indicators.Evan.SessionBreaks SessionBreaks(ISeries<double> input , bool monLineEnabled, bool monShadeEnabled, bool tueLineEnabled, bool tueShadeEnabled, bool wedLineEnabled, bool wedShadeEnabled, bool thuLineEnabled, bool thuShadeEnabled, bool friLineEnabled, bool friShadeEnabled, bool satLineEnabled, bool satShadeEnabled, bool sunLineEnabled, bool sunShadeEnabled)
		{
			return indicator.SessionBreaks(input, monLineEnabled, monShadeEnabled, tueLineEnabled, tueShadeEnabled, wedLineEnabled, wedShadeEnabled, thuLineEnabled, thuShadeEnabled, friLineEnabled, friShadeEnabled, satLineEnabled, satShadeEnabled, sunLineEnabled, sunShadeEnabled);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.SessionBreaks SessionBreaks(bool monLineEnabled, bool monShadeEnabled, bool tueLineEnabled, bool tueShadeEnabled, bool wedLineEnabled, bool wedShadeEnabled, bool thuLineEnabled, bool thuShadeEnabled, bool friLineEnabled, bool friShadeEnabled, bool satLineEnabled, bool satShadeEnabled, bool sunLineEnabled, bool sunShadeEnabled)
		{
			return indicator.SessionBreaks(Input, monLineEnabled, monShadeEnabled, tueLineEnabled, tueShadeEnabled, wedLineEnabled, wedShadeEnabled, thuLineEnabled, thuShadeEnabled, friLineEnabled, friShadeEnabled, satLineEnabled, satShadeEnabled, sunLineEnabled, sunShadeEnabled);
		}

		public Indicators.Evan.SessionBreaks SessionBreaks(ISeries<double> input , bool monLineEnabled, bool monShadeEnabled, bool tueLineEnabled, bool tueShadeEnabled, bool wedLineEnabled, bool wedShadeEnabled, bool thuLineEnabled, bool thuShadeEnabled, bool friLineEnabled, bool friShadeEnabled, bool satLineEnabled, bool satShadeEnabled, bool sunLineEnabled, bool sunShadeEnabled)
		{
			return indicator.SessionBreaks(input, monLineEnabled, monShadeEnabled, tueLineEnabled, tueShadeEnabled, wedLineEnabled, wedShadeEnabled, thuLineEnabled, thuShadeEnabled, friLineEnabled, friShadeEnabled, satLineEnabled, satShadeEnabled, sunLineEnabled, sunShadeEnabled);
		}
	}
}

#endregion
