#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;
using NinjaTrader.NinjaScript.Indicators.Evan;
using SharpDX;
using SharpDX.Direct2D1;
#endregion

namespace NinjaTrader.NinjaScript.Indicators.Evan
{
	/// <summary>Visual style for the extreme-volume accent mark.</summary>
	public enum EvanAccentStyle { TopCap, Outline }

	/// <summary>
	/// Draws a continuous interpolated volume percentile strip in its own resizable chart panel.
	/// Each bar's block height and opacity both equal that bar's same-time-slot volume percentile,
	/// so taller and brighter always means relatively more volume. Compares each bar only against
	/// the same time slot from prior sessions — no hardcoded RTH, ETH, or market hours.
	/// Resize the panel by dragging its top edge in the chart.
	/// </summary>
	public class EvanVolumeClassifier : Indicator
	{
		#region ── Nested types ──────────────────────────────────────────────────

		private struct BarData
		{
			public double Percentile;   // 0–100; NaN when insufficient samples
			public int    SampleCount;
			public double HistAvg;
			public double HistMedian;
			public long   RawVolume;
		}

		#endregion

		#region ── Private state ─────────────────────────────────────────────────

		private Dictionary<int, List<long>> _slotHistory;
		private Dictionary<int, long>       _currentSessionVols;
		private Dictionary<int, BarData>    _barData;
		private int                         _completedSessions;
		private DateTime                    _activeSessionBegin = DateTime.MinValue;
		private SessionIterator             _sessionIter;

		// Brushes — primary + accent use Brush.Opacity for per-bar interpolation.
		private SharpDX.Direct2D1.Brush    _primaryDx;
		private System.Windows.Media.Brush _primaryWpf;
		private SharpDX.Direct2D1.Brush    _accentDx;
		private System.Windows.Media.Brush _accentWpf;
		private SharpDX.Direct2D1.Brush    _bandBgDx;
		private System.Windows.Media.Brush _bandBgWpf;
		private SharpDX.Direct2D1.Brush    _bandSepDx;
		private System.Windows.Media.Brush _bandSepWpf;

		#endregion

		#region ── OnStateChange ────────────────────────────────────────────────

		public override string DisplayName => State == State.SetDefaults ? Name : string.Empty;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description              = "Draws a continuous interpolated volume percentile strip in its own panel. Block height and opacity both equal each bar's same-time-slot volume percentile relative to prior sessions. Resize the panel by dragging its top edge.";
				Name                     = "EvanVolumeClassifier";
				Calculate                = Calculate.OnBarClose;
				IsOverlay                = false;
				DisplayInDataBox         = true;
				DrawOnPricePanel         = false;
				PaintPriceMarkers        = false;
				IsAutoScale              = false;
				IsSuspendedWhileInactive = false;

				// ── Group 1: General ──
				LookbackSessions  = 40;
				MinSamples        = 10;
				CalculateIntrabar = false;

				// ── Group 2: Band ──
				PanelMarginTop         = 2;
				PanelMarginBottom      = 2;
				BandWidthPercent       = 80;
				BandShowBackground     = true;
				BandBackgroundColor    = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(40, 20, 20, 20));
				BandShowSeparator      = true;
				BandSeparatorColor     = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(100, 110, 110, 110));
				BandSeparatorThickness = 1;

				// ── Group 3: Block Style ──
				PrimaryColor      = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(255, 0, 180, 240));
				MaxOpacityPercent = 100;
				MaxHeightPercent  = 100;

				// ── Group 4: Extreme Accent ──
				EnableExtremeAccent     = true;
				ExtremeAccentPercentile = 95.0;
				ExtremeAccentColor      = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(255, 255, 165, 0));
				ExtremeAccentThickness  = 1;
				ExtremeAccentStyle      = EvanAccentStyle.TopCap;
			}
			else if (State == State.Configure)
			{
				Calculate = CalculateIntrabar ? Calculate.OnPriceChange : Calculate.OnBarClose;

				var ghost = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(1, 0, 0, 0));
				ghost.Freeze();
				var ghostStroke = new Stroke(ghost, 1);
				// Kept in 0–100 range so the panel Y-axis stays on a clean percentile scale.
				// Volume / hist median / hist avg are excluded — their magnitude pushes the
				// Y-axis into raw-volume scale, making the panel look like it shows volume.
				AddPlot(ghostStroke, PlotStyle.Dot, "Percentile");      // Values[0]  0–100
				AddPlot(ghostStroke, PlotStyle.Dot, "Samples");         // Values[1]  count
				AddPlot(ghostStroke, PlotStyle.Dot, "Block Height %");  // Values[2]  0–100
				AddPlot(ghostStroke, PlotStyle.Dot, "Block Opacity %"); // Values[3]  0–100
				AddPlot(ghostStroke, PlotStyle.Dot, "Extreme Active");  // Values[4]  0 or 1
			}
			else if (State == State.DataLoaded)
			{
				_slotHistory        = new Dictionary<int, List<long>>();
				_currentSessionVols = new Dictionary<int, long>();
				_barData            = new Dictionary<int, BarData>();
				_completedSessions  = 0;
				_activeSessionBegin = DateTime.MinValue;
				_sessionIter        = new SessionIterator(BarsArray[0]);
			}
			else if (State == State.Terminated)
			{
				DisposeBrushes();
			}
		}

		#endregion

		#region ── OnBarUpdate ──────────────────────────────────────────────────

		protected override void OnBarUpdate()
		{
			if (BarsInProgress != 0) return;

			_sessionIter.GetNextSession(Time[0], true);
			DateTime sessionBegin = _sessionIter.ActualSessionBegin;

			if (sessionBegin != _activeSessionBegin)
			{
				if (_activeSessionBegin != DateTime.MinValue)
					ArchiveCurrentSession();
				_activeSessionBegin = sessionBegin;
				_currentSessionVols.Clear();
			}

			int  slotKey = Time[0].Hour * 60 + Time[0].Minute;
			long vol     = (long)Volume[0];
			_currentSessionVols[slotKey] = vol;

			List<long> hist;
			_slotHistory.TryGetValue(slotKey, out hist);
			int samples = hist != null ? hist.Count : 0;

			BarData data;
			data.RawVolume   = vol;
			data.SampleCount = samples;

			if (samples < MinSamples || hist == null)
			{
				data.Percentile = double.NaN;
				data.HistAvg    = double.NaN;
				data.HistMedian = double.NaN;
			}
			else
			{
				data.Percentile = CalcPercentile(vol, hist);
				data.HistAvg    = hist.Average(v => (double)v);
				data.HistMedian = CalcMedian(hist);
			}

			_barData[CurrentBar] = data;

			double pct = data.Percentile;
			Values[0][0] = double.IsNaN(pct) ? -1 : pct;
			Values[1][0] = data.SampleCount;
			Values[2][0] = double.IsNaN(pct) ? 0 : Math.Min(pct, MaxHeightPercent);
			Values[3][0] = double.IsNaN(pct) ? 0 : Math.Min(pct, MaxOpacityPercent);
			Values[4][0] = (!double.IsNaN(pct) && pct >= ExtremeAccentPercentile) ? 1.0 : 0.0;
		}

		#endregion

		#region ── Session archiving ────────────────────────────────────────────

		private void ArchiveCurrentSession()
		{
			foreach (var kvp in _currentSessionVols)
			{
				int  slot = kvp.Key;
				long vol  = kvp.Value;

				List<long> list;
				if (!_slotHistory.TryGetValue(slot, out list))
				{
					list = new List<long>();
					_slotHistory[slot] = list;
				}

				list.Add(vol);

				if (list.Count > LookbackSessions)
					list.RemoveAt(0);
			}

			_completedSessions++;
		}

		#endregion

		#region ── Math ─────────────────────────────────────────────────────────

		private static double CalcPercentile(long volume, List<long> hist)
		{
			int n = hist.Count;
			if (n == 0) return 0;

			int below = 0, equal = 0;
			foreach (long v in hist)
			{
				if      (v < volume) below++;
				else if (v == volume) equal++;
			}

			return (below + 0.5 * equal) / n * 100.0;
		}

		private static double CalcMedian(List<long> hist)
		{
			int n = hist.Count;
			if (n == 0) return 0;
			long[] s = hist.OrderBy(v => v).ToArray();
			return (n % 2 == 1) ? s[n / 2] : (s[n / 2 - 1] + s[n / 2]) / 2.0;
		}

		#endregion

		#region ── OnRender ─────────────────────────────────────────────────────

		public override void OnRenderTargetChanged()
		{
			DisposeBrushes();
			base.OnRenderTargetChanged();
		}

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			base.OnRender(chartControl, chartScale);
			if (RenderTarget == null || ChartPanel == null || ChartBars == null) return;

			DrawBand(chartControl);
		}

		private void DrawBand(ChartControl chartControl)
		{
			// Derive the drawable area from the live panel dimensions and user margins.
			// The user resizes this panel by dragging its top edge in the chart.
			float areaTop    = ChartPanel.Y + PanelMarginTop;
			float areaBottom = ChartPanel.Y + ChartPanel.H - PanelMarginBottom;
			float areaHeight = areaBottom - areaTop;
			float panelLeft  = ChartPanel.X;
			float panelWidth = ChartPanel.W;

			if (areaHeight <= 0) return;

			if (BandShowBackground)
			{
				EnsureBrush(ref _bandBgDx, ref _bandBgWpf, BandBackgroundColor);
				if (_bandBgDx != null)
					RenderTarget.FillRectangle(new RectangleF(panelLeft, areaTop, panelWidth, areaHeight), _bandBgDx);
			}

			if (BandShowSeparator)
			{
				EnsureBrush(ref _bandSepDx, ref _bandSepWpf, BandSeparatorColor);
				if (_bandSepDx != null)
					RenderTarget.DrawLine(
						new Vector2(panelLeft, areaTop),
						new Vector2(panelLeft + panelWidth, areaTop),
						_bandSepDx, BandSeparatorThickness);
			}

			EnsureBrush(ref _primaryDx, ref _primaryWpf, PrimaryColor);
			if (_primaryDx == null) return;

			bool useAccent = EnableExtremeAccent && ExtremeAccentColor != null;
			if (useAccent)
				EnsureBrush(ref _accentDx, ref _accentWpf, ExtremeAccentColor);

			float barWidth  = (float)chartControl.BarWidth;
			float halfBlock = barWidth / 2f * (BandWidthPercent / 100f);
			float maxH      = MaxHeightPercent  / 100f;
			float maxOp     = MaxOpacityPercent / 100f;

			for (int barIdx = ChartBars.FromIndex; barIdx <= ChartBars.ToIndex; barIdx++)
			{
				BarData data;
				if (!_barData.TryGetValue(barIdx, out data)) continue;
				if (double.IsNaN(data.Percentile)) continue;

				float pctFrac    = (float)(data.Percentile / 100.0);
				float heightFrac = Math.Min(pctFrac, maxH);
				float opacFrac   = Math.Min(pctFrac, maxOp);
				float blockH     = areaHeight * heightFrac;

				if (blockH < 0.5f || halfBlock < 0.5f) continue;

				float barCx    = chartControl.GetXByBarIndex(ChartBars, barIdx);
				float blockTop = areaBottom - blockH;
				var   rect     = new RectangleF(barCx - halfBlock, blockTop, halfBlock * 2f, blockH);

				_primaryDx.Opacity = opacFrac;
				RenderTarget.FillRectangle(rect, _primaryDx);

				if (useAccent && _accentDx != null && data.Percentile >= ExtremeAccentPercentile)
				{
					switch (ExtremeAccentStyle)
					{
						case EvanAccentStyle.TopCap:
							RenderTarget.DrawLine(
								new Vector2(barCx - halfBlock, blockTop),
								new Vector2(barCx + halfBlock, blockTop),
								_accentDx, ExtremeAccentThickness);
							break;
						case EvanAccentStyle.Outline:
							RenderTarget.DrawRectangle(rect, _accentDx, ExtremeAccentThickness);
							break;
					}
				}
			}

			_primaryDx.Opacity = 1f;
		}

		#endregion

		#region ── Brush management ─────────────────────────────────────────────

		private void EnsureBrush(ref SharpDX.Direct2D1.Brush dxBrush,
			ref System.Windows.Media.Brush wpfCached,
			System.Windows.Media.Brush wpfSource)
		{
			if (wpfSource == null) return;
			if (dxBrush == null || !ReferenceEquals(wpfSource, wpfCached))
			{
				dxBrush?.Dispose();
				dxBrush   = wpfSource.ToDxBrush(RenderTarget);
				wpfCached = wpfSource;
			}
		}

		private void DisposeBrushes()
		{
			_primaryDx?.Dispose(); _primaryDx = null; _primaryWpf = null;
			_accentDx?.Dispose();  _accentDx  = null; _accentWpf  = null;
			_bandBgDx?.Dispose();  _bandBgDx  = null; _bandBgWpf  = null;
			_bandSepDx?.Dispose(); _bandSepDx = null; _bandSepWpf = null;
		}

		#endregion

		#region ── Properties ───────────────────────────────────────────────────

		// ════════════════════════════════════════════════════════════════════
		// ── 1. General ──
		// ════════════════════════════════════════════════════════════════════

		[NinjaScriptProperty]
		[Range(1, 252)]
		[Display(Name = "Lookback Sessions", Description = "Number of prior completed sessions used to build the percentile distribution for each time slot.", Order = 1, GroupName = "1. General")]
		public int LookbackSessions { get; set; }

		[NinjaScriptProperty]
		[Range(1, 100)]
		[Display(Name = "Min Samples Required", Description = "Minimum same-slot historical samples required before drawing a block. Bars with fewer samples are skipped.", Order = 2, GroupName = "1. General")]
		public int MinSamples { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Calculate Intrabar", Description = "When true, updates the forming bar live with each tick. When false (default), only updates on bar close.", Order = 3, GroupName = "1. General")]
		public bool CalculateIntrabar { get; set; }

		// ════════════════════════════════════════════════════════════════════
		// ── 2. Band ──
		// ════════════════════════════════════════════════════════════════════

		[NinjaScriptProperty]
		[Range(0, 30)]
		[Display(Name = "Margin Top (px)", Description = "Gap between the top of the chart panel and the top of the drawing area.", Order = 1, GroupName = "2. Band")]
		public int PanelMarginTop { get; set; }

		[NinjaScriptProperty]
		[Range(0, 30)]
		[Display(Name = "Margin Bottom (px)", Description = "Gap between the bottom of the drawing area and the bottom of the chart panel.", Order = 2, GroupName = "2. Band")]
		public int PanelMarginBottom { get; set; }

		[NinjaScriptProperty]
		[Range(10, 100)]
		[Display(Name = "Block Width %", Description = "Width of each bar's block as a percentage of the bar slot width.", Order = 3, GroupName = "2. Band")]
		public int BandWidthPercent { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Show Background", Order = 4, GroupName = "2. Band")]
		public bool BandShowBackground { get; set; }

		[XmlIgnore]
		[Display(Name = "Background Color", Order = 5, GroupName = "2. Band")]
		public System.Windows.Media.Brush BandBackgroundColor { get; set; }
		[NinjaScriptProperty][Browsable(false)]
		public string BandBackgroundColorSerialize
		{
			get { return Serialize.BrushToString(BandBackgroundColor); }
			set { BandBackgroundColor = Serialize.StringToBrush(value); }
		}

		[NinjaScriptProperty]
		[Display(Name = "Show Separator Line", Description = "Draw a line across the top of the drawing area.", Order = 6, GroupName = "2. Band")]
		public bool BandShowSeparator { get; set; }

		[XmlIgnore]
		[Display(Name = "Separator Color", Order = 7, GroupName = "2. Band")]
		public System.Windows.Media.Brush BandSeparatorColor { get; set; }
		[NinjaScriptProperty][Browsable(false)]
		public string BandSeparatorColorSerialize
		{
			get { return Serialize.BrushToString(BandSeparatorColor); }
			set { BandSeparatorColor = Serialize.StringToBrush(value); }
		}

		[NinjaScriptProperty]
		[Range(1, 4)]
		[Display(Name = "Separator Thickness", Order = 8, GroupName = "2. Band")]
		public int BandSeparatorThickness { get; set; }

		// ════════════════════════════════════════════════════════════════════
		// ── 3. Block Style ──
		// ════════════════════════════════════════════════════════════════════

		[XmlIgnore]
		[Display(Name = "Primary Color", Description = "Base color for all band blocks. Use full alpha (255) to let the indicator control opacity entirely via the percentile.", Order = 1, GroupName = "3. Block Style")]
		public System.Windows.Media.Brush PrimaryColor { get; set; }
		[NinjaScriptProperty][Browsable(false)]
		public string PrimaryColorSerialize
		{
			get { return Serialize.BrushToString(PrimaryColor); }
			set { PrimaryColor = Serialize.StringToBrush(value); }
		}

		[NinjaScriptProperty]
		[Range(10, 100)]
		[Display(Name = "Max Opacity %", Description = "Maximum block opacity. At 100 (default), a 100th-percentile bar is fully opaque. Reduce to keep all blocks more transparent.", Order = 2, GroupName = "3. Block Style")]
		public int MaxOpacityPercent { get; set; }

		[NinjaScriptProperty]
		[Range(10, 100)]
		[Display(Name = "Max Height %", Description = "Maximum block height as a percentage of the available panel area. At 100 (default), a 100th-percentile bar fills the full area.", Order = 3, GroupName = "3. Block Style")]
		public int MaxHeightPercent { get; set; }

		// ════════════════════════════════════════════════════════════════════
		// ── 4. Extreme Accent ──
		// ════════════════════════════════════════════════════════════════════

		[NinjaScriptProperty]
		[Display(Name = "Enable Extreme Accent", Description = "Add a visual accent mark when a bar's volume percentile reaches the extreme threshold.", Order = 1, GroupName = "4. Extreme Accent")]
		public bool EnableExtremeAccent { get; set; }

		[NinjaScriptProperty]
		[Range(50.0, 99.9)]
		[Display(Name = "Accent Threshold %", Description = "Bars at or above this percentile receive the extreme accent. Default 95.", Order = 2, GroupName = "4. Extreme Accent")]
		public double ExtremeAccentPercentile { get; set; }

		[XmlIgnore]
		[Display(Name = "Accent Color", Order = 3, GroupName = "4. Extreme Accent")]
		public System.Windows.Media.Brush ExtremeAccentColor { get; set; }
		[NinjaScriptProperty][Browsable(false)]
		public string ExtremeAccentColorSerialize
		{
			get { return Serialize.BrushToString(ExtremeAccentColor); }
			set { ExtremeAccentColor = Serialize.StringToBrush(value); }
		}

		[NinjaScriptProperty]
		[Range(1, 5)]
		[Display(Name = "Accent Thickness", Order = 4, GroupName = "4. Extreme Accent")]
		public int ExtremeAccentThickness { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Accent Style", Description = "TopCap draws a thin line at the top of the block. Outline draws a border around the entire block.", Order = 5, GroupName = "4. Extreme Accent")]
		public EvanAccentStyle ExtremeAccentStyle { get; set; }

		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.EvanVolumeClassifier[] cacheEvanVolumeClassifier;
		public Evan.EvanVolumeClassifier EvanVolumeClassifier(int lookbackSessions, int minSamples, bool calculateIntrabar, int panelMarginTop, int panelMarginBottom, int bandWidthPercent, bool bandShowBackground, string bandBackgroundColorSerialize, bool bandShowSeparator, string bandSeparatorColorSerialize, int bandSeparatorThickness, string primaryColorSerialize, int maxOpacityPercent, int maxHeightPercent, bool enableExtremeAccent, double extremeAccentPercentile, string extremeAccentColorSerialize, int extremeAccentThickness, EvanAccentStyle extremeAccentStyle)
		{
			return EvanVolumeClassifier(Input, lookbackSessions, minSamples, calculateIntrabar, panelMarginTop, panelMarginBottom, bandWidthPercent, bandShowBackground, bandBackgroundColorSerialize, bandShowSeparator, bandSeparatorColorSerialize, bandSeparatorThickness, primaryColorSerialize, maxOpacityPercent, maxHeightPercent, enableExtremeAccent, extremeAccentPercentile, extremeAccentColorSerialize, extremeAccentThickness, extremeAccentStyle);
		}

		public Evan.EvanVolumeClassifier EvanVolumeClassifier(ISeries<double> input, int lookbackSessions, int minSamples, bool calculateIntrabar, int panelMarginTop, int panelMarginBottom, int bandWidthPercent, bool bandShowBackground, string bandBackgroundColorSerialize, bool bandShowSeparator, string bandSeparatorColorSerialize, int bandSeparatorThickness, string primaryColorSerialize, int maxOpacityPercent, int maxHeightPercent, bool enableExtremeAccent, double extremeAccentPercentile, string extremeAccentColorSerialize, int extremeAccentThickness, EvanAccentStyle extremeAccentStyle)
		{
			if (cacheEvanVolumeClassifier != null)
				for (int idx = 0; idx < cacheEvanVolumeClassifier.Length; idx++)
					if (cacheEvanVolumeClassifier[idx] != null && cacheEvanVolumeClassifier[idx].LookbackSessions == lookbackSessions && cacheEvanVolumeClassifier[idx].MinSamples == minSamples && cacheEvanVolumeClassifier[idx].CalculateIntrabar == calculateIntrabar && cacheEvanVolumeClassifier[idx].PanelMarginTop == panelMarginTop && cacheEvanVolumeClassifier[idx].PanelMarginBottom == panelMarginBottom && cacheEvanVolumeClassifier[idx].BandWidthPercent == bandWidthPercent && cacheEvanVolumeClassifier[idx].BandShowBackground == bandShowBackground && cacheEvanVolumeClassifier[idx].BandBackgroundColorSerialize == bandBackgroundColorSerialize && cacheEvanVolumeClassifier[idx].BandShowSeparator == bandShowSeparator && cacheEvanVolumeClassifier[idx].BandSeparatorColorSerialize == bandSeparatorColorSerialize && cacheEvanVolumeClassifier[idx].BandSeparatorThickness == bandSeparatorThickness && cacheEvanVolumeClassifier[idx].PrimaryColorSerialize == primaryColorSerialize && cacheEvanVolumeClassifier[idx].MaxOpacityPercent == maxOpacityPercent && cacheEvanVolumeClassifier[idx].MaxHeightPercent == maxHeightPercent && cacheEvanVolumeClassifier[idx].EnableExtremeAccent == enableExtremeAccent && cacheEvanVolumeClassifier[idx].ExtremeAccentPercentile == extremeAccentPercentile && cacheEvanVolumeClassifier[idx].ExtremeAccentColorSerialize == extremeAccentColorSerialize && cacheEvanVolumeClassifier[idx].ExtremeAccentThickness == extremeAccentThickness && cacheEvanVolumeClassifier[idx].ExtremeAccentStyle == extremeAccentStyle && cacheEvanVolumeClassifier[idx].EqualsInput(input))
						return cacheEvanVolumeClassifier[idx];
			return CacheIndicator<Evan.EvanVolumeClassifier>(new Evan.EvanVolumeClassifier(){ LookbackSessions = lookbackSessions, MinSamples = minSamples, CalculateIntrabar = calculateIntrabar, PanelMarginTop = panelMarginTop, PanelMarginBottom = panelMarginBottom, BandWidthPercent = bandWidthPercent, BandShowBackground = bandShowBackground, BandBackgroundColorSerialize = bandBackgroundColorSerialize, BandShowSeparator = bandShowSeparator, BandSeparatorColorSerialize = bandSeparatorColorSerialize, BandSeparatorThickness = bandSeparatorThickness, PrimaryColorSerialize = primaryColorSerialize, MaxOpacityPercent = maxOpacityPercent, MaxHeightPercent = maxHeightPercent, EnableExtremeAccent = enableExtremeAccent, ExtremeAccentPercentile = extremeAccentPercentile, ExtremeAccentColorSerialize = extremeAccentColorSerialize, ExtremeAccentThickness = extremeAccentThickness, ExtremeAccentStyle = extremeAccentStyle }, input, ref cacheEvanVolumeClassifier);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.EvanVolumeClassifier EvanVolumeClassifier(int lookbackSessions, int minSamples, bool calculateIntrabar, int panelMarginTop, int panelMarginBottom, int bandWidthPercent, bool bandShowBackground, string bandBackgroundColorSerialize, bool bandShowSeparator, string bandSeparatorColorSerialize, int bandSeparatorThickness, string primaryColorSerialize, int maxOpacityPercent, int maxHeightPercent, bool enableExtremeAccent, double extremeAccentPercentile, string extremeAccentColorSerialize, int extremeAccentThickness, EvanAccentStyle extremeAccentStyle)
		{
			return indicator.EvanVolumeClassifier(Input, lookbackSessions, minSamples, calculateIntrabar, panelMarginTop, panelMarginBottom, bandWidthPercent, bandShowBackground, bandBackgroundColorSerialize, bandShowSeparator, bandSeparatorColorSerialize, bandSeparatorThickness, primaryColorSerialize, maxOpacityPercent, maxHeightPercent, enableExtremeAccent, extremeAccentPercentile, extremeAccentColorSerialize, extremeAccentThickness, extremeAccentStyle);
		}

		public Indicators.Evan.EvanVolumeClassifier EvanVolumeClassifier(ISeries<double> input , int lookbackSessions, int minSamples, bool calculateIntrabar, int panelMarginTop, int panelMarginBottom, int bandWidthPercent, bool bandShowBackground, string bandBackgroundColorSerialize, bool bandShowSeparator, string bandSeparatorColorSerialize, int bandSeparatorThickness, string primaryColorSerialize, int maxOpacityPercent, int maxHeightPercent, bool enableExtremeAccent, double extremeAccentPercentile, string extremeAccentColorSerialize, int extremeAccentThickness, EvanAccentStyle extremeAccentStyle)
		{
			return indicator.EvanVolumeClassifier(input, lookbackSessions, minSamples, calculateIntrabar, panelMarginTop, panelMarginBottom, bandWidthPercent, bandShowBackground, bandBackgroundColorSerialize, bandShowSeparator, bandSeparatorColorSerialize, bandSeparatorThickness, primaryColorSerialize, maxOpacityPercent, maxHeightPercent, enableExtremeAccent, extremeAccentPercentile, extremeAccentColorSerialize, extremeAccentThickness, extremeAccentStyle);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.EvanVolumeClassifier EvanVolumeClassifier(int lookbackSessions, int minSamples, bool calculateIntrabar, int panelMarginTop, int panelMarginBottom, int bandWidthPercent, bool bandShowBackground, string bandBackgroundColorSerialize, bool bandShowSeparator, string bandSeparatorColorSerialize, int bandSeparatorThickness, string primaryColorSerialize, int maxOpacityPercent, int maxHeightPercent, bool enableExtremeAccent, double extremeAccentPercentile, string extremeAccentColorSerialize, int extremeAccentThickness, EvanAccentStyle extremeAccentStyle)
		{
			return indicator.EvanVolumeClassifier(Input, lookbackSessions, minSamples, calculateIntrabar, panelMarginTop, panelMarginBottom, bandWidthPercent, bandShowBackground, bandBackgroundColorSerialize, bandShowSeparator, bandSeparatorColorSerialize, bandSeparatorThickness, primaryColorSerialize, maxOpacityPercent, maxHeightPercent, enableExtremeAccent, extremeAccentPercentile, extremeAccentColorSerialize, extremeAccentThickness, extremeAccentStyle);
		}

		public Indicators.Evan.EvanVolumeClassifier EvanVolumeClassifier(ISeries<double> input , int lookbackSessions, int minSamples, bool calculateIntrabar, int panelMarginTop, int panelMarginBottom, int bandWidthPercent, bool bandShowBackground, string bandBackgroundColorSerialize, bool bandShowSeparator, string bandSeparatorColorSerialize, int bandSeparatorThickness, string primaryColorSerialize, int maxOpacityPercent, int maxHeightPercent, bool enableExtremeAccent, double extremeAccentPercentile, string extremeAccentColorSerialize, int extremeAccentThickness, EvanAccentStyle extremeAccentStyle)
		{
			return indicator.EvanVolumeClassifier(input, lookbackSessions, minSamples, calculateIntrabar, panelMarginTop, panelMarginBottom, bandWidthPercent, bandShowBackground, bandBackgroundColorSerialize, bandShowSeparator, bandSeparatorColorSerialize, bandSeparatorThickness, primaryColorSerialize, maxOpacityPercent, maxHeightPercent, enableExtremeAccent, extremeAccentPercentile, extremeAccentColorSerialize, extremeAccentThickness, extremeAccentStyle);
		}
	}
}

#endregion
