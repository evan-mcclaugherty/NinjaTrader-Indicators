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
using System.IO;
using System.Globalization;
using SharpDX;
using SharpDX.Direct2D1;
using SharpDX.DirectWrite;
using System.Media;
#endregion

namespace NinjaTrader.NinjaScript.Indicators.Evan
{
	#region Sound File TypeConverter
	public class SoundFileConverter : TypeConverter
	{
		private static readonly string soundsDir = Path.Combine(NinjaTrader.Core.Globals.InstallDir, "sounds");

		public override bool GetStandardValuesSupported(ITypeDescriptorContext context) => true;
		public override bool GetStandardValuesExclusive(ITypeDescriptorContext context) => false;

		public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext context)
		{
			var files = new List<string>();
			try
			{
				if (Directory.Exists(soundsDir))
					files.AddRange(Directory.GetFiles(soundsDir, "*.wav").OrderBy(f => f));
			}
			catch { }
			return new StandardValuesCollection(files);
		}

		public override object ConvertTo(ITypeDescriptorContext context, CultureInfo culture, object value, Type destinationType)
		{
			if (destinationType == typeof(string) && value is string path)
				return Path.GetFileName(path);
			return base.ConvertTo(context, culture, value, destinationType);
		}

		public override object ConvertFrom(ITypeDescriptorContext context, CultureInfo culture, object value)
		{
			if (value is string s)
			{
				// If it's just a filename, prepend the sounds directory
				if (!Path.IsPathRooted(s))
					return Path.Combine(soundsDir, s);
				return s;
			}
			return base.ConvertFrom(context, culture, value);
		}

		public override bool CanConvertFrom(ITypeDescriptorContext context, Type sourceType)
			=> sourceType == typeof(string) || base.CanConvertFrom(context, sourceType);

		public override bool CanConvertTo(ITypeDescriptorContext context, Type destinationType)
			=> destinationType == typeof(string) || base.CanConvertTo(context, destinationType);
	}
	#endregion

	public class QuickPriceAlert : Indicator
	{
		#region Alert Data
		private class PriceAlert
		{
			public double	Price;
			public bool		Triggered;
			public bool		AlertAbove;		// true = alert when price rises to this level, false = when it falls
		}
		#endregion

		#region Private Fields
		private readonly List<PriceAlert>	alerts			= new List<PriceAlert>();
		private readonly object				alertLock		= new object();
		private ChartScale						savedChartScale;
		private double							lastClose;

		// Label hit-test rects (parallel to alerts list snapshot, stored during OnRender)
		private readonly List<SharpDX.RectangleF> labelRects = new List<SharpDX.RectangleF>();
		private readonly List<PriceAlert>		labelAlerts	 = new List<PriceAlert>();
		private readonly object					hitTestLock	 = new object();
		private readonly List<SharpDX.RectangleF> closeRects = new List<SharpDX.RectangleF>();

		// Drag state
		private PriceAlert						dragAlert;
		private bool							isDragging;

		// Sound timer
		private System.Windows.Threading.DispatcherTimer soundTimer;
		private volatile bool					soundPlaying;
		private SoundPlayer						soundPlayer;
		#endregion

		public override string DisplayName => State == State.SetDefaults ? Name : string.Empty;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description					= "Quick Price Alert — Alt+Click to add alert lines, plays repeating sound when price is reached.";
				Name						= "QuickPriceAlert";
				Calculate					= Calculate.OnEachTick;
				IsOverlay					= true;
				DisplayInDataBox			= false;
				IsSuspendedWhileInactive	= false;
				DrawOnPricePanel			= true;
				IsChartOnly					= true;

				// Defaults
				AlertSoundFile				= System.IO.Path.Combine(NinjaTrader.Core.Globals.InstallDir, "sounds", "Alert1.wav");
				AlertLineColor				= Brushes.Red;
				TriggeredLineColor			= Brushes.Orange;
				AlertLineWidth				= 2;
				RepeatIntervalSeconds		= 3;
				AlertLineDashStyle			= DashStyleHelper.Dash;
				PriceTagOpacity				= 80;
				PriceLabelFontSize			= 20;
			}
			else if (State == State.Historical)
			{
				SetupChartUI();
			}
			else if (State == State.Terminated)
			{
				CleanupChartUI();
			}
		}

		#region Chart Event Setup / Teardown

		private void SetupChartUI()
		{
			if (ChartControl == null) return;

			ChartControl.Dispatcher.InvokeAsync(() =>
			{
				ChartControl.PreviewMouseLeftButtonDown += OnChartMouseDown;
				ChartControl.PreviewMouseMove += OnChartMouseMove;
				ChartControl.PreviewMouseLeftButtonUp += OnChartMouseUp;
			});
		}

		private void CleanupChartUI()
		{
			if (ChartControl == null) return;

			ChartControl.Dispatcher.InvokeAsync(() =>
			{
				StopSound();
				soundPlayer?.Dispose();
				soundPlayer = null;
				isDragging = false;
				dragAlert = null;
				ChartControl.PreviewMouseLeftButtonDown -= OnChartMouseDown;
				ChartControl.PreviewMouseMove -= OnChartMouseMove;
				ChartControl.PreviewMouseLeftButtonUp -= OnChartMouseUp;
			});
		}

		#endregion

		#region Mouse / Button Handlers

		private void OnChartMouseDown(object sender, MouseButtonEventArgs e)
		{
			try
			{
				if (savedChartScale == null || ChartPanel == null) return;

				bool alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
				var devPt = GetDevicePoint(e);
				float devX = (float)devPt.X;
				float devY = (float)devPt.Y;

				if (!alt)
				{
					lock (hitTestLock)
					{
						// Check [X] close buttons first
						for (int i = 0; i < closeRects.Count; i++)
						{
							var rect = closeRects[i];
							if (devX >= rect.Left && devX <= rect.Right && devY >= rect.Top && devY <= rect.Bottom)
							{
								var alertToRemove = labelAlerts[i];
								lock (alertLock)
								{
									alerts.Remove(alertToRemove);
									if (!alerts.Any(a => a.Triggered))
										StopSound();
								}
								ForceRefresh();
								e.Handled = true;
								return;
							}
						}

						// Check label body for drag
						for (int i = 0; i < labelRects.Count; i++)
						{
							var rect = labelRects[i];
							if (devX >= rect.Left && devX <= rect.Right && devY >= rect.Top && devY <= rect.Bottom)
							{
								dragAlert = labelAlerts[i];
								isDragging = true;
								ChartControl.CaptureMouse();
								e.Handled = true;
								return;
							}
						}
					}
					return;
				}

				// Alt+Click to add alert
				double clickPrice = savedChartScale.GetValueByY(devY);
				clickPrice = Instrument.MasterInstrument.RoundToTickSize(clickPrice);

				AddAlertAtPrice(clickPrice);
				e.Handled = true;
			}
			catch { }
		}

		private void AddAlertAtPrice(double price)
		{
			bool above = lastClose < price;

			lock (alertLock)
			{
				alerts.Add(new PriceAlert
				{
					Price		= price,
					Triggered	= false,
					AlertAbove	= above
				});
			}

			ForceRefresh();
		}

		private System.Windows.Point GetDevicePoint(MouseEventArgs e)
		{
			System.Windows.Point pt = e.GetPosition(ChartControl);
			double dpiScaleX = 1.0, dpiScaleY = 1.0;
			var source = System.Windows.PresentationSource.FromVisual(ChartControl);
			if (source != null)
			{
				dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
				dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
			}
			return new System.Windows.Point(
				pt.X * dpiScaleX - ChartPanel.X,
				pt.Y * dpiScaleY - ChartPanel.Y);
		}

		private void OnChartMouseMove(object sender, MouseEventArgs e)
		{
			try
			{
				if (!isDragging || dragAlert == null || savedChartScale == null || ChartPanel == null) return;

				var devPt = GetDevicePoint(e);
				double newPrice = savedChartScale.GetValueByY((float)devPt.Y);
				newPrice = Instrument.MasterInstrument.RoundToTickSize(newPrice);

				lock (alertLock)
				{
					dragAlert.Price = newPrice;
					dragAlert.AlertAbove = lastClose < newPrice;
					if (dragAlert.Triggered)
					{
						dragAlert.Triggered = false;
						if (!alerts.Any(a => a.Triggered))
						{
							soundPlaying = false;
							try { soundPlayer?.Stop(); } catch { }
							soundTimer?.Stop();
						}
					}
				}

				ForceRefresh();
			}
			catch { }
		}

		private void OnChartMouseUp(object sender, MouseButtonEventArgs e)
		{
			if (!isDragging) return;

			isDragging = false;
			dragAlert = null;

			try { ChartControl.ReleaseMouseCapture(); } catch { }
			ForceRefresh();
		}

		#endregion

		#region Sound

		// All playback goes through soundPlayer (never NinjaScript's PlaySound) so that
		// StopSound() can cut the audio mid-clip — PlaySound is fire-and-forget through
		// NT's sound system and cannot be interrupted once a clip has started.
		private void PlayAlertOnce()
		{
			try
			{
				if (soundPlayer == null || soundPlayer.SoundLocation != AlertSoundFile)
				{
					soundPlayer?.Dispose();
					soundPlayer = new SoundPlayer(AlertSoundFile);
				}
				soundPlayer.Play();
			}
			catch { }
		}

		private void StartSound()
		{
			if (soundPlaying) return;
			soundPlaying = true;

			PlayAlertOnce();

			ChartControl?.Dispatcher.InvokeAsync(() =>
			{
				if (soundTimer == null)
				{
					soundTimer = new System.Windows.Threading.DispatcherTimer();
					soundTimer.Tick += (s, ev) =>
					{
						bool anyTriggered;
						lock (alertLock)
							anyTriggered = alerts.Any(a => a.Triggered);

						if (soundPlaying && anyTriggered)
						{
							PlayAlertOnce();
						}
						else
						{
							soundTimer.Stop();
							soundPlaying = false;
						}
					};
				}
				soundTimer.Interval = TimeSpan.FromSeconds(Math.Max(1, RepeatIntervalSeconds));
				soundTimer.Start();
			});
		}

		private void StopSound()
		{
			soundPlaying = false;
			try { soundPlayer?.Stop(); } catch { }
			ChartControl?.Dispatcher.InvokeAsync(() => soundTimer?.Stop());
		}

		#endregion

		#region Alert Checking (OnBarUpdate)

		protected override void OnBarUpdate()
		{
			if (CurrentBar < 1) return;

			lastClose = Close[0];

			bool anyNew = false;

			lock (alertLock)
			{
				foreach (var alert in alerts)
				{
					if (alert.Triggered) continue;
					if (isDragging && alert == dragAlert) continue;

					bool hit = alert.AlertAbove
						? Close[0] >= alert.Price
						: Close[0] <= alert.Price;

					if (hit)
					{
						alert.Triggered = true;
						anyNew = true;
					}
				}
			}

			if (anyNew)
			{
				StartSound();
				ForceRefresh();
			}
		}

		#endregion

		#region Rendering

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			base.OnRender(chartControl, chartScale);

			savedChartScale = chartScale;

			List<PriceAlert> snapshot;
			lock (alertLock)
				snapshot = alerts.ToList();

			if (snapshot.Count == 0 || RenderTarget == null) return;

			// Clear hit-test data before rebuilding
			lock (hitTestLock)
			{
				labelRects.Clear();
				labelAlerts.Clear();
				closeRects.Clear();
			}

			float chartWidth = (float)ChartPanel.W;

			SharpDX.Direct2D1.Brush dxAlertBrush		= null;
			SharpDX.Direct2D1.Brush dxTriggeredBrush	= null;
			StrokeStyle				dxStrokeStyle		= null;
			TextFormat				dxTextFormat		= null;

			try
			{
				dxAlertBrush		= AlertLineColor.ToDxBrush(RenderTarget);
				dxTriggeredBrush	= TriggeredLineColor.ToDxBrush(RenderTarget);

				// Stroke style
				var ssp = new StrokeStyleProperties();
				switch (AlertLineDashStyle)
				{
					case DashStyleHelper.Dash:			ssp.DashStyle = SharpDX.Direct2D1.DashStyle.Dash;		break;
					case DashStyleHelper.DashDot:		ssp.DashStyle = SharpDX.Direct2D1.DashStyle.DashDot;	break;
					case DashStyleHelper.DashDotDot:	ssp.DashStyle = SharpDX.Direct2D1.DashStyle.DashDotDot;	break;
					case DashStyleHelper.Dot:			ssp.DashStyle = SharpDX.Direct2D1.DashStyle.Dot;		break;
					default:							ssp.DashStyle = SharpDX.Direct2D1.DashStyle.Solid;		break;
				}
				dxStrokeStyle = new StrokeStyle(Core.Globals.D2DFactory, ssp);

				dxTextFormat = new TextFormat(Core.Globals.DirectWriteFactory, "Consolas", SharpDX.DirectWrite.FontWeight.Bold,
					SharpDX.DirectWrite.FontStyle.Normal, SharpDX.DirectWrite.FontStretch.Normal, (float)PriceLabelFontSize);

				// Measure close button width once for hit-testing
				float closeButtonWidth;
				using (var closeMeasure = new TextLayout(Core.Globals.DirectWriteFactory, "[X]  ", dxTextFormat, 200, 50))
					closeButtonWidth = closeMeasure.Metrics.Width;

				foreach (var alert in snapshot)
				{
					float y = chartScale.GetYByValue(alert.Price);

					// Skip if far off-screen
					if (y < -50 || y > ChartPanel.H + 50) continue;

					var lineBrush = alert.Triggered ? dxTriggeredBrush : dxAlertBrush;

					// ── Horizontal line across chart ────────────────
					RenderTarget.DrawLine(
						new Vector2(0, y),
						new Vector2(chartWidth, y),
						lineBrush,
						AlertLineWidth,
						dxStrokeStyle);

					// ── Price label tag (centered) ─────────────────
					int decimals	= (int)Math.Max(0, Math.Ceiling(-Math.Log10(Instrument.MasterInstrument.TickSize)));
					string priceFmt	= alert.Price.ToString("F" + decimals);
					string direction = alert.AlertAbove ? "▲" : "▼";
					string status	= alert.Triggered ? " ⚠ ALERT" : "";
					string label	= $"  {direction} {priceFmt}{status}  [X]  ";

					using (var tl = new TextLayout(Core.Globals.DirectWriteFactory, label, dxTextFormat, 600, 50))
					{
						float padX = 16;
						float padY = 10;
						float tw = tl.Metrics.Width  + padX * 2;
						float th = tl.Metrics.Height + padY * 2;
						float tx = (chartWidth - tw) / 2f;	// centered horizontally
						float ty = y - th / 2f;

						// Store hit-test rects (panel-local coordinates)
						lock (hitTestLock)
						{
							labelRects.Add(new SharpDX.RectangleF(tx, ty, tw, th));
							labelAlerts.Add(alert);
							closeRects.Add(new SharpDX.RectangleF(tx + tw - closeButtonWidth - 16f, ty, closeButtonWidth + 16f, th));
						}

						// Tag background
						float alpha = PriceTagOpacity / 100f;
						SharpDX.Color4 bgColor = alert.Triggered
							? new SharpDX.Color4(1f, 0.5f, 0f, alpha)
							: new SharpDX.Color4(0.8f, 0f, 0f, alpha);

						using (var bgBrush = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, bgColor))
							RenderTarget.FillRoundedRectangle(
								new RoundedRectangle
								{
									Rect	= new SharpDX.RectangleF(tx, ty, tw, th),
									RadiusX	= 5,
									RadiusY	= 5
								},
								bgBrush);

						using (var whiteBrush = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, SharpDX.Color.White))
							RenderTarget.DrawTextLayout(new Vector2(tx + padX, ty + padY), tl, whiteBrush);
					}
				}
			}
			finally
			{
				dxAlertBrush?.Dispose();
				dxTriggeredBrush?.Dispose();
				dxStrokeStyle?.Dispose();
				dxTextFormat?.Dispose();
			}
		}

		#endregion

		#region Properties

		[NinjaScriptProperty]
		[TypeConverter(typeof(SoundFileConverter))]
		[Display(Name = "Sound File", Description = "Select a sound file for the alert",
			Order = 1, GroupName = "1. Alert Settings")]
		public string AlertSoundFile { get; set; }

		[NinjaScriptProperty]
		[Range(1, 60)]
		[Display(Name = "Repeat Interval (seconds)", Description = "How often to replay the alert sound while triggered",
			Order = 2, GroupName = "1. Alert Settings")]
		public int RepeatIntervalSeconds { get; set; }

		[XmlIgnore]
		[Display(Name = "Alert Line Color", Order = 1, GroupName = "2. Visual Settings")]
		public System.Windows.Media.Brush AlertLineColor { get; set; }

		[Browsable(false)]
		public string AlertLineColorSerializable
		{
			get { return Serialize.BrushToString(AlertLineColor); }
			set { AlertLineColor = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Triggered Line Color", Order = 2, GroupName = "2. Visual Settings")]
		public System.Windows.Media.Brush TriggeredLineColor { get; set; }

		[Browsable(false)]
		public string TriggeredLineColorSerializable
		{
			get { return Serialize.BrushToString(TriggeredLineColor); }
			set { TriggeredLineColor = Serialize.StringToBrush(value); }
		}

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Line Width", Order = 3, GroupName = "2. Visual Settings")]
		public int AlertLineWidth { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Line Style", Order = 4, GroupName = "2. Visual Settings")]
		public DashStyleHelper AlertLineDashStyle { get; set; }

		[NinjaScriptProperty]
		[Range(10, 100)]
		[Display(Name = "Price Tag Opacity %", Order = 5, GroupName = "2. Visual Settings")]
		public int PriceTagOpacity { get; set; }

		[NinjaScriptProperty]
		[Range(6, 36)]
		[Display(Name = "Price Label Font Size", Order = 6, GroupName = "2. Visual Settings")]
		public int PriceLabelFontSize { get; set; }

		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.QuickPriceAlert[] cacheQuickPriceAlert;
		public Evan.QuickPriceAlert QuickPriceAlert(string alertSoundFile, int repeatIntervalSeconds, int alertLineWidth, DashStyleHelper alertLineDashStyle, int priceTagOpacity, int priceLabelFontSize)
		{
			return QuickPriceAlert(Input, alertSoundFile, repeatIntervalSeconds, alertLineWidth, alertLineDashStyle, priceTagOpacity, priceLabelFontSize);
		}

		public Evan.QuickPriceAlert QuickPriceAlert(ISeries<double> input, string alertSoundFile, int repeatIntervalSeconds, int alertLineWidth, DashStyleHelper alertLineDashStyle, int priceTagOpacity, int priceLabelFontSize)
		{
			if (cacheQuickPriceAlert != null)
				for (int idx = 0; idx < cacheQuickPriceAlert.Length; idx++)
					if (cacheQuickPriceAlert[idx] != null && cacheQuickPriceAlert[idx].AlertSoundFile == alertSoundFile && cacheQuickPriceAlert[idx].RepeatIntervalSeconds == repeatIntervalSeconds && cacheQuickPriceAlert[idx].AlertLineWidth == alertLineWidth && cacheQuickPriceAlert[idx].AlertLineDashStyle == alertLineDashStyle && cacheQuickPriceAlert[idx].PriceTagOpacity == priceTagOpacity && cacheQuickPriceAlert[idx].PriceLabelFontSize == priceLabelFontSize && cacheQuickPriceAlert[idx].EqualsInput(input))
						return cacheQuickPriceAlert[idx];
			return CacheIndicator<Evan.QuickPriceAlert>(new Evan.QuickPriceAlert(){ AlertSoundFile = alertSoundFile, RepeatIntervalSeconds = repeatIntervalSeconds, AlertLineWidth = alertLineWidth, AlertLineDashStyle = alertLineDashStyle, PriceTagOpacity = priceTagOpacity, PriceLabelFontSize = priceLabelFontSize }, input, ref cacheQuickPriceAlert);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.QuickPriceAlert QuickPriceAlert(string alertSoundFile, int repeatIntervalSeconds, int alertLineWidth, DashStyleHelper alertLineDashStyle, int priceTagOpacity, int priceLabelFontSize)
		{
			return indicator.QuickPriceAlert(Input, alertSoundFile, repeatIntervalSeconds, alertLineWidth, alertLineDashStyle, priceTagOpacity, priceLabelFontSize);
		}

		public Indicators.Evan.QuickPriceAlert QuickPriceAlert(ISeries<double> input , string alertSoundFile, int repeatIntervalSeconds, int alertLineWidth, DashStyleHelper alertLineDashStyle, int priceTagOpacity, int priceLabelFontSize)
		{
			return indicator.QuickPriceAlert(input, alertSoundFile, repeatIntervalSeconds, alertLineWidth, alertLineDashStyle, priceTagOpacity, priceLabelFontSize);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.QuickPriceAlert QuickPriceAlert(string alertSoundFile, int repeatIntervalSeconds, int alertLineWidth, DashStyleHelper alertLineDashStyle, int priceTagOpacity, int priceLabelFontSize)
		{
			return indicator.QuickPriceAlert(Input, alertSoundFile, repeatIntervalSeconds, alertLineWidth, alertLineDashStyle, priceTagOpacity, priceLabelFontSize);
		}

		public Indicators.Evan.QuickPriceAlert QuickPriceAlert(ISeries<double> input , string alertSoundFile, int repeatIntervalSeconds, int alertLineWidth, DashStyleHelper alertLineDashStyle, int priceTagOpacity, int priceLabelFontSize)
		{
			return indicator.QuickPriceAlert(input, alertSoundFile, repeatIntervalSeconds, alertLineWidth, alertLineDashStyle, priceTagOpacity, priceLabelFontSize);
		}
	}
}

#endregion
