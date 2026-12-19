// EsDailyBrief v1.1.1 (2026-11-06): one column always; the brief fills the width and scrolls
//
// Shows the ES pre-market brief that the "ES daily brief" cloud routine writes to the private
// GitHub repo your-github-user/es-daily-brief as es-daily.json (format version 2).
//
//   - Fetches the file through the GitHub contents API with a read-only token read from a file
//     (default: Documents\NinjaTrader 8\es-daily-brief\token.txt). The token never lives in code.
//   - Caches the last good file next to the token so the chart still shows yesterday's brief
//     when the connection or GitHub is down.
//   - Draws the brief's levels across the price panel with labels at the right edge, and the
//     brief itself as a word-wrapped text panel. Every section can be switched off, so the
//     indicator can run alone on a dedicated chart showing only what matters.
//
// Nothing here trades or alerts. All times shown are the machine's local time (Mountain).

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using SharpDX;
using SharpDX.DirectWrite;
#endregion

namespace NinjaTrader.NinjaScript.Indicators.Evan
{
	public class EsDailyBrief : Indicator
	{
		private const string Version = "1.1.0";

		private static readonly HttpClient httpClient = CreateHttpClient();

		// ---- state ----
		private Dictionary<string, object>	brief;			// parsed es-daily.json (null until something loads)
		private string						briefRaw;		// raw text of the loaded brief, to skip redundant redraws
		private DateTime					lastFetchUtc = DateTime.MinValue;
		private DateTime					lastGoodFetchUtc = DateTime.MinValue;
		private string						lastError;		// shown on the status line
		private bool						fetching;
		private bool						loadedFromCache;
		private System.Windows.Threading.DispatcherTimer uiTimer;
		private float						scrollPx;		// how far the panel text is scrolled up (pixels)
		private float						overflowPx;		// how much text does not fit the chart height (pixels)
		private bool						wheelHooked;

		// ---- DirectX resources (recreated when the render target changes) ----
		private readonly Dictionary<System.Windows.Media.Brush, SharpDX.Direct2D1.Brush> dxBrushes = new Dictionary<System.Windows.Media.Brush, SharpDX.Direct2D1.Brush>();
		private SharpDX.Direct2D1.StrokeStyle dashStyle;

		// Empty while on a chart so NinjaTrader does not draw its own label over the panel heading.
		public override string DisplayName => State == State.SetDefaults ? Name : string.Empty;

		private RectangleF panelRect;	// where the text panel was drawn this frame (empty when hidden)

		// ================================================================ lifecycle
		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description					= "Shows the daily ES pre-market brief from the es-daily-brief repo: levels on the price panel and the brief as a text panel.";
				Name						= "EsDailyBrief";
				Calculate					= Calculate.OnBarClose;
				IsOverlay					= true;
				IsChartOnly					= true;
				DrawOnPricePanel			= true;
				DisplayInDataBox			= false;
				PaintPriceMarkers			= false;
				IsSuspendedWhileInactive	= false;

				RepoOwner					= "your-github-user";
				RepoName					= "es-daily-brief";
				Branch						= "main";
				FilePath					= "es-daily.json";
				TokenFilePath				= Path.Combine(Core.Globals.UserDataDir, "es-daily-brief", "token.txt");
				RefreshMinutes				= 10;

				ShowLevels					= true;
				MinLevelImportance			= 1;
				ShowLevelLabels				= true;
				ShowAnnotations				= true;
				FullScreen					= false;
				ShowPanel					= true;
				PanelWidthPercent			= 100;
				PanelOpacity				= 88;
				FontFamilyName				= "Segoe UI";
				FontSize					= 12;
				HeadingFontSize				= 13;
				MaxColumns					= 1;

				ShowSummary					= true;
				ShowContext					= true;
				ShowOpenOdds				= true;
				ShowLevelsInPanel			= true;
				ShowEvents					= true;
				ShowFundamental				= true;
				ShowRisks					= true;
				ShowLesson					= true;
				ShowTerms					= true;

				PanelBackBrush				= new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x15, 0x17, 0x1B));
				TextBrush					= Brushes.Gainsboro;
				HeadingBrush				= Brushes.Gold;
				DimBrush					= Brushes.DarkGray;
				BullBrush					= Brushes.LimeGreen;
				BearBrush					= Brushes.Tomato;
				NeutralBrush				= Brushes.Khaki;
				SupportBrush				= Brushes.LimeGreen;
				ResistanceBrush				= Brushes.Tomato;
				PivotBrush					= Brushes.Gold;
				ReferenceBrush				= Brushes.Gray;
				WarnBrush					= Brushes.Orange;
			}
			else if (State == State.DataLoaded)
			{
				LoadCache();
			}
			else if (State == State.Historical)
			{
				ChartControl chartControl = ChartControl;
				if (chartControl != null)
				{
					chartControl.Dispatcher.InvokeAsync(() =>
					{
						if (State >= State.Terminated)
							return;
						StartUiTimer(chartControl);
						if (!wheelHooked)
						{
							chartControl.PreviewMouseWheel += OnChartMouseWheel;
							wheelHooked = true;
						}
						BeginFetch();
					});
				}
			}
			else if (State == State.Terminated)
			{
				ChartControl chartControl = ChartControl;
				if (chartControl != null)
					chartControl.Dispatcher.InvokeAsync(() =>
					{
						StopUiTimer();
						if (wheelHooked)
						{
							chartControl.PreviewMouseWheel -= OnChartMouseWheel;
							wheelHooked = false;
						}
					});
				else
					StopUiTimer();
				DisposeDx();
			}
		}

		protected override void OnBarUpdate()
		{
			// Nothing to compute from bars. Everything comes from the brief file.
		}

		public override void OnRenderTargetChanged()
		{
			DisposeDx();
			base.OnRenderTargetChanged();
		}

		// ================================================================ timer + fetch
		private void StartUiTimer(ChartControl chartControl)
		{
			if (uiTimer != null)
				return;
			uiTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, chartControl.Dispatcher)
			{
				Interval = TimeSpan.FromSeconds(30)
			};
			uiTimer.Tick += OnUiTimerTick;
			uiTimer.Start();
		}

		private void StopUiTimer()
		{
			if (uiTimer == null)
				return;
			uiTimer.Stop();
			uiTimer.Tick -= OnUiTimerTick;
			uiTimer = null;
		}

		/// <summary>
		/// Mouse wheel over the panel scrolls the brief instead of the chart. Elsewhere the chart keeps the wheel.
		/// </summary>
		private void OnChartMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
		{
			if (State >= State.Terminated || ChartControl == null || !ShowPanel || panelRect.Height <= 0 || overflowPx <= 0)
				return;
			System.Windows.Point p = e.GetPosition(ChartControl);
			float x = (float)ChartingExtensions.ConvertToHorizontalPixels(p.X, ChartControl.PresentationSource);
			float y = (float)ChartingExtensions.ConvertToVerticalPixels(p.Y, ChartControl.PresentationSource);
			if (x < panelRect.Left || x > panelRect.Right || y < panelRect.Top || y > panelRect.Bottom)
				return;
			float step = Math.Max(6, FontSize) * 1.5f * 3f;	// about three lines per notch
			scrollPx = Math.Max(0f, Math.Min(overflowPx, scrollPx - Math.Sign(e.Delta) * step));
			e.Handled = true;
			ForceRefresh();
		}

		private void OnUiTimerTick(object sender, EventArgs e)
		{
			if (State >= State.Terminated)
			{
				StopUiTimer();
				return;
			}
			if ((DateTime.UtcNow - lastFetchUtc).TotalMinutes >= Math.Max(1, RefreshMinutes))
				BeginFetch();
		}

		private static HttpClient CreateHttpClient()
		{
			var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
			try
			{
				client.DefaultRequestHeaders.UserAgent.ParseAdd("NinjaTrader-EsDailyBrief/" + Version);
				client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github.raw+json");
				client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
			}
			catch { }
			return client;
		}

		private string CacheFilePath
		{
			get
			{
				string dir = string.IsNullOrWhiteSpace(TokenFilePath) ? Path.Combine(Core.Globals.UserDataDir, "es-daily-brief") : Path.GetDirectoryName(TokenFilePath);
				return Path.Combine(dir ?? Core.Globals.UserDataDir, "es-daily.cache.json");
			}
		}

		private void LoadCache()
		{
			try
			{
				string path = CacheFilePath;
				if (!File.Exists(path))
					return;
				string text = File.ReadAllText(path, Encoding.UTF8);
				var parsed = BriefJson.Parse(text) as Dictionary<string, object>;
				if (parsed == null)
					return;
				brief = parsed;
				briefRaw = text;
				loadedFromCache = true;
			}
			catch (Exception ex)
			{
				lastError = "cache: " + ex.Message;
			}
		}

		private void BeginFetch()
		{
			if (fetching || State >= State.Terminated)
				return;
			fetching = true;
			lastFetchUtc = DateTime.UtcNow;

			string owner = RepoOwner, repo = RepoName, branch = Branch, file = FilePath, tokenPath = TokenFilePath;
			ChartControl chartControl = ChartControl;

			System.Threading.Tasks.Task.Run(async () =>
			{
				string text = null, error = null;
				try
				{
					if (!File.Exists(tokenPath))
						throw new FileNotFoundException("token file not found: " + tokenPath);
					string token = File.ReadAllText(tokenPath, Encoding.UTF8).Trim();
					if (token.Length == 0)
						throw new InvalidOperationException("token file is empty");

					string url = string.Format("https://api.github.com/repos/{0}/{1}/contents/{2}?ref={3}",
						Uri.EscapeDataString(owner), Uri.EscapeDataString(repo), file.Replace("\\", "/"), Uri.EscapeDataString(branch));
					using (var req = new HttpRequestMessage(HttpMethod.Get, url))
					{
						req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
						using (HttpResponseMessage resp = await httpClient.SendAsync(req).ConfigureAwait(false))
						{
							if (!resp.IsSuccessStatusCode)
								throw new HttpRequestException("HTTP " + (int)resp.StatusCode + " " + resp.ReasonPhrase);
							text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
						}
					}
				}
				catch (Exception ex)
				{
					error = ex.Message;
				}

				if (chartControl == null)
				{
					fetching = false;
					return;
				}
				chartControl.Dispatcher.InvokeAsync(() =>
				{
					fetching = false;
					if (State >= State.Terminated)
						return;
					if (error != null)
					{
						lastError = error;
						ForceRefresh();
						return;
					}
					try
					{
						if (text == briefRaw)
						{
							lastError = null;
							lastGoodFetchUtc = DateTime.UtcNow;
							loadedFromCache = false;
							ForceRefresh();
							return;
						}
						var parsed = BriefJson.Parse(text) as Dictionary<string, object>;
						if (parsed == null)
							throw new InvalidOperationException("brief is not a JSON object");
						brief = parsed;
						briefRaw = text;
						loadedFromCache = false;
						lastError = null;
						lastGoodFetchUtc = DateTime.UtcNow;
						scrollPx = 0f;	// a new brief starts at the top
						try
						{
							string cache = CacheFilePath;
							Directory.CreateDirectory(Path.GetDirectoryName(cache));
							File.WriteAllText(cache, text, Encoding.UTF8);
						}
						catch { }
					}
					catch (Exception ex)
					{
						lastError = "parse: " + ex.Message;
					}
					ForceRefresh();
				});
			});
		}

		// ================================================================ render
		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			base.OnRender(chartControl, chartScale);
			if (RenderTarget == null || ChartPanel == null)
				return;

			var old = RenderTarget.AntialiasMode;
			RenderTarget.AntialiasMode = SharpDX.Direct2D1.AntialiasMode.PerPrimitive;
			try
			{
				panelRect = RectangleF.Empty;
				if (ShowPanel || FullScreen)
					RenderPanel();
				if (FullScreen)
					return;		// the brief owns the whole chart; nothing else is drawn
				if (ShowLevels && brief != null)
					RenderLevels(chartScale);
				if (ShowAnnotations && brief != null)
					RenderAnnotations(chartControl, chartScale);
			}
			finally
			{
				RenderTarget.AntialiasMode = old;
			}
		}

		private void RenderLevels(ChartScale chartScale)
		{
			var levels = BriefJson.List(brief, "levels");
			if (levels == null)
				return;

			float left = ChartPanel.X;
			float right = ChartPanel.X + ChartPanel.W;
			var labelFont = new SimpleFont(FontFamilyName, Math.Max(6, FontSize - 1));

			using (TextFormat labelFormat = labelFont.ToDirectWriteTextFormat())
			{
				foreach (object o in levels)
				{
					var L = o as Dictionary<string, object>;
					if (L == null)
						continue;
					double price = BriefJson.Num(L, "price", double.NaN);
					if (double.IsNaN(price))
						continue;
					int importance = (int)BriefJson.Num(L, "importance", 1);
					if (importance < MinLevelImportance)
						continue;
					if (price < chartScale.MinValue || price > chartScale.MaxValue)
						continue;

					string kind = BriefJson.Str(L, "kind");
					System.Windows.Media.Brush wpf = KindBrush(kind);
					SharpDX.Direct2D1.Brush dx = Dx(wpf);
					if (dx == null)
						continue;

					float y = (float)chartScale.GetYByValue(price);
					float width = importance >= 3 ? 2f : 1f;

					// Keep the line (and its label) clear of the text panel: start at the panel's right
					// edge when the level runs through it, and skip it when the panel spans the chart.
					float lineLeft = left;
					if (panelRect.Height > 0 && y >= panelRect.Top && y <= panelRect.Bottom)
						lineLeft = Math.Max(left, panelRect.Right + 4f);
					if (lineLeft >= right - 40f)
						continue;

					if (importance <= 1)
						RenderTarget.DrawLine(new Vector2(lineLeft, y), new Vector2(right, y), dx, width, DashStroke());
					else
						RenderTarget.DrawLine(new Vector2(lineLeft, y), new Vector2(right, y), dx, width);

					if (!ShowLevelLabels)
						continue;
					string stars = importance >= 3 ? " ***" : importance == 2 ? " **" : "";
					string label = price.ToString("0.00", CultureInfo.InvariantCulture) + "  " + BriefJson.Str(L, "label") + stars;
					using (var layout = new TextLayout(Core.Globals.DirectWriteFactory, label, labelFormat, ChartPanel.W, labelFormat.FontSize * 1.4f))
					{
						float x = right - layout.Metrics.Width - 6f;
						float ty = y - layout.Metrics.Height - 1f;
						if (ty < ChartPanel.Y)
							ty = y + 1f;
						SharpDX.Direct2D1.Brush back = Dx(PanelBackBrush);
						if (back != null)
						{
							float oldOp = back.Opacity;
							back.Opacity = 0.75f;
							RenderTarget.FillRectangle(new RectangleF(x - 3f, ty, layout.Metrics.Width + 6f, layout.Metrics.Height), back);
							back.Opacity = oldOp;
						}
						RenderTarget.DrawTextLayout(new Vector2(x, ty), layout, dx);
					}
				}
			}
		}

		/// <summary>
		/// Chart marks: a dot and a short label at each time and price the brief's technical read
		/// talks about (swing points, climax, breakout, overnight high and low), placed on the bar that
		/// contains that time on whatever timeframe this chart uses.
		/// </summary>
		private void RenderAnnotations(ChartControl chartControl, ChartScale chartScale)
		{
			var anns = BriefJson.List(brief, "annotations");
			if (anns == null || anns.Count == 0 || Bars == null || ChartBars == null || Bars.Count == 0)
				return;

			TimeZoneInfo mountain = null;
			try { mountain = TimeZoneInfo.FindSystemTimeZoneById("Mountain Standard Time"); } catch { }
			TimeSpan period = BarPeriodSpan();
			DateTime lastBarTime = Bars.GetTime(Bars.Count - 1);

			var font = new SimpleFont(FontFamilyName, Math.Max(6, FontSize - 1));
			using (TextFormat format = font.ToDirectWriteTextFormat())
			{
				foreach (object o in anns)
				{
					var A = o as Dictionary<string, object>;
					if (A == null)
						continue;
					double price = BriefJson.Num(A, "price", double.NaN);
					DateTime t;
					if (double.IsNaN(price) || !DateTime.TryParseExact(BriefJson.Str(A, "time_mt"), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
						continue;

					// Brief times are Mountain; bar times are in the chart's (machine) time zone.
					DateTime local = t;
					if (mountain != null)
					{
						try { local = TimeZoneInfo.ConvertTimeFromUtc(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(t, DateTimeKind.Unspecified), mountain), TimeZoneInfo.Local); }
						catch { local = t; }
					}
					DateTime probe = local.AddMinutes(1);		// inside the bar that starts at `local`
					if (probe > lastBarTime)
						continue;
					int idx = Bars.GetBar(probe);
					if (idx < 0 || idx >= Bars.Count)
						continue;
					DateTime barClose = Bars.GetTime(idx);
					// Skip marks whose time is not on this chart (for example an overnight mark on an RTH-only chart).
					if (period > TimeSpan.Zero && (barClose - local > period + period || local > barClose))
						continue;
					if (idx < ChartBars.FromIndex || idx > ChartBars.ToIndex)
						continue;
					if (price < chartScale.MinValue || price > chartScale.MaxValue)
						continue;

					string kind = BriefJson.Str(A, "kind");
					bool above = kind == "high" || kind == "open" || kind == "close" || kind == "note";
					System.Windows.Media.Brush wpf = AnnotationBrush(kind);
					SharpDX.Direct2D1.Brush dx = Dx(wpf);
					if (dx == null)
						continue;

					float x = chartControl.GetXByBarIndex(ChartBars, idx);
					float y = (float)chartScale.GetYByValue(price);
					float r = kind == "climax" || kind == "breakout" ? 5f : 3.5f;
					RenderTarget.FillEllipse(new SharpDX.Direct2D1.Ellipse(new Vector2(x, y), r, r), dx);

					string label = BriefJson.Str(A, "label");
					if (label.Length == 0)
						continue;
					using (var layout = new TextLayout(Core.Globals.DirectWriteFactory, label, format, 400f, format.FontSize * 1.4f))
					{
						float w = layout.Metrics.Width, h = layout.Metrics.Height;
						float lx = x - w / 2f;
						lx = Math.Max(ChartPanel.X + 2f, Math.Min(ChartPanel.X + ChartPanel.W - w - 2f, lx));
						float ly = above ? y - r - h - 3f : y + r + 3f;
						if (ly < ChartPanel.Y) ly = y + r + 3f;
						if (ly + h > ChartPanel.Y + ChartPanel.H) ly = y - r - h - 3f;
						SharpDX.Direct2D1.Brush back = Dx(PanelBackBrush);
						if (back != null)
						{
							float oldOp = back.Opacity;
							back.Opacity = 0.8f;
							RenderTarget.FillRectangle(new RectangleF(lx - 3f, ly, w + 6f, h), back);
							back.Opacity = oldOp;
						}
						RenderTarget.DrawTextLayout(new Vector2(lx, ly), layout, dx);
					}
				}
			}
		}

		private TimeSpan BarPeriodSpan()
		{
			if (BarsPeriod == null)
				return TimeSpan.Zero;
			switch (BarsPeriod.BarsPeriodType)
			{
				case BarsPeriodType.Second:	return TimeSpan.FromSeconds(BarsPeriod.Value);
				case BarsPeriodType.Minute:	return TimeSpan.FromMinutes(BarsPeriod.Value);
				case BarsPeriodType.Day:	return TimeSpan.FromDays(BarsPeriod.Value);
				case BarsPeriodType.Week:	return TimeSpan.FromDays(7 * BarsPeriod.Value);
				case BarsPeriodType.Month:	return TimeSpan.FromDays(31 * BarsPeriod.Value);
				default:					return TimeSpan.Zero;	// tick, range, renko: no time tolerance check
			}
		}

		private System.Windows.Media.Brush AnnotationBrush(string kind)
		{
			switch (kind)
			{
				case "high":
				case "open":		return ResistanceBrush ?? Brushes.Tomato;
				case "low":			return SupportBrush ?? Brushes.LimeGreen;
				case "climax":
				case "breakout":	return WarnBrush ?? Brushes.Orange;
				case "close":		return PivotBrush ?? Brushes.Gold;
				default:			return TextBrush ?? Brushes.Gainsboro;
			}
		}

		private System.Windows.Media.Brush KindBrush(string kind)
		{
			switch (kind)
			{
				case "support":		return SupportBrush ?? Brushes.LimeGreen;
				case "resistance":	return ResistanceBrush ?? Brushes.Tomato;
				case "pivot":		return PivotBrush ?? Brushes.Gold;
				default:			return ReferenceBrush ?? Brushes.Gray;
			}
		}

		private System.Windows.Media.Brush BiasBrush(string bias)
		{
			switch (bias)
			{
				case "bullish":	return BullBrush ?? Brushes.LimeGreen;
				case "bearish":	return BearBrush ?? Brushes.Tomato;
				default:		return NeutralBrush ?? Brushes.Khaki;
			}
		}

		private sealed class PanelLine
		{
			public string Text;
			public bool Heading;
			public System.Windows.Media.Brush Brush;
			public float Gap;		// extra space above
		}

		private void RenderPanel()
		{
			List<PanelLine> lines = BuildPanelLines();
			if (lines.Count == 0)
				return;

			float pad = FullScreen ? 14f : 8f;
			float panelW = FullScreen ? ChartPanel.W : Math.Max(120f, ChartPanel.W * Math.Max(20, Math.Min(100, PanelWidthPercent)) / 100f);
			float x0 = ChartPanel.X;
			float y0 = ChartPanel.Y;
			float maxH = ChartPanel.H;
			int maxCols = 1;		// one column, full width, scroll with the wheel (the old Max columns setting is ignored)

			if (FullScreen)
			{
				// Paint the whole chart area solid first so no bars, grid, or lines show through.
				SharpDX.Direct2D1.Brush solid = Dx(PanelBackBrush);
				if (solid != null)
				{
					float oldOp = solid.Opacity;
					solid.Opacity = 1f;
					RenderTarget.FillRectangle(new RectangleF(ChartPanel.X, ChartPanel.Y, ChartPanel.W, ChartPanel.H), solid);
					solid.Opacity = oldOp;
				}
			}

			var bodyFont = new SimpleFont(FontFamilyName, Math.Max(6, FontSize));
			var headFont = new SimpleFont(FontFamilyName, Math.Max(6, HeadingFontSize)) { Bold = true };

			using (TextFormat bodyFormat = bodyFont.ToDirectWriteTextFormat())
			using (TextFormat headFormat = headFont.ToDirectWriteTextFormat())
			{
				bodyFormat.WordWrapping = WordWrapping.Wrap;
				headFormat.WordWrapping = WordWrapping.Wrap;

				var layouts = new List<TextLayout>(lines.Count);
				try
				{
					// 1. Measure. Use the fewest columns that fit the chart height (text re-wraps as columns narrow).
					int cols = 1;
					float colW = panelW;
					while (true)
					{
						colW = panelW / cols;
						float textW = Math.Max(40f, colW - 2 * pad);
						foreach (TextLayout l in layouts)
							l.Dispose();
						layouts.Clear();
						float totalH = 2 * pad;
						foreach (PanelLine ln in lines)
						{
							var layout = new TextLayout(Core.Globals.DirectWriteFactory, ln.Text, ln.Heading ? headFormat : bodyFormat, textW, 100000f);
							layouts.Add(layout);
							totalH += ln.Gap + layout.Metrics.Height + 1f;
						}
						if (cols >= maxCols || totalH <= maxH * cols * 0.95f)
							break;
						cols++;
					}

					// 2. Flow the lines top to bottom, column by column. A heading stays with its first body line.
					var pos = new List<Vector2>(lines.Count);
					int col = 0;
					float y = y0 + pad;
					float bottom = y0 + maxH - pad;
					float maxUsed = 0f;
					for (int i = 0; i < lines.Count; i++)
					{
						PanelLine ln = lines[i];
						float h = layouts[i].Metrics.Height;
						float need = h;
						if (ln.Heading && i + 1 < lines.Count)
							need += lines[i + 1].Gap + layouts[i + 1].Metrics.Height + 1f;
						y += ln.Gap;
						if (col < cols - 1 && y + need > bottom && y > y0 + pad)
						{
							col++;
							y = y0 + pad;
						}
						pos.Add(new Vector2(x0 + col * colW + pad, y));
						y += h + 1f;
						maxUsed = Math.Max(maxUsed, y - y0);
					}
					float contentH = maxUsed + pad;
					overflowPx = Math.Max(0f, contentH - maxH);
					scrollPx = Math.Max(0f, Math.Min(scrollPx, overflowPx));
					float panelH = Math.Min(contentH, maxH);

					// 3. Background, then the text clipped to the panel and shifted by the scroll offset.
					SharpDX.Direct2D1.Brush back = Dx(PanelBackBrush);
					if (back != null && !FullScreen)
					{
						float oldOp = back.Opacity;
						back.Opacity = Math.Max(0, Math.Min(100, PanelOpacity)) / 100f;
						RenderTarget.FillRectangle(new RectangleF(x0, y0, panelW, panelH), back);
						back.Opacity = oldOp;
					}
					panelRect = new RectangleF(x0, y0, panelW, FullScreen ? maxH : panelH);

					RenderTarget.PushAxisAlignedClip(new RectangleF(x0, y0, panelW, panelH), SharpDX.Direct2D1.AntialiasMode.PerPrimitive);
					try
					{
						for (int i = 0; i < lines.Count; i++)
						{
							float dy = pos[i].Y - scrollPx;
							float h = layouts[i].Metrics.Height;
							if (dy + h < y0 || dy > y0 + panelH)
								continue;
							SharpDX.Direct2D1.Brush b = Dx(lines[i].Brush ?? TextBrush ?? Brushes.Gainsboro);
							if (b != null)
								RenderTarget.DrawTextLayout(new Vector2(pos[i].X, dy), layouts[i], b);
						}
					}
					finally
					{
						RenderTarget.PopAxisAlignedClip();
					}

					// 4. Scroll hint when the text does not fit.
					if (overflowPx > 0f)
					{
						string hint = scrollPx < overflowPx - 1f ? "\u25BC more: mouse wheel over the panel" : "\u25B2 end of brief";
						using (var hl = new TextLayout(Core.Globals.DirectWriteFactory, hint, bodyFormat, panelW, 100f))
						{
							float hx = x0 + panelW - hl.Metrics.Width - pad;
							float hy = y0 + panelH - hl.Metrics.Height - 2f;
							SharpDX.Direct2D1.Brush hb = Dx(WarnBrush ?? Brushes.Orange);
							if (back != null)
							{
								float oldOp = back.Opacity;
								back.Opacity = 0.9f;
								RenderTarget.FillRectangle(new RectangleF(hx - 4f, hy, hl.Metrics.Width + 8f, hl.Metrics.Height), back);
								back.Opacity = oldOp;
							}
							if (hb != null)
								RenderTarget.DrawTextLayout(new Vector2(hx, hy), hl, hb);
						}
					}
				}
				finally
				{
					foreach (TextLayout l in layouts)
						l.Dispose();
				}
			}
		}

		private List<PanelLine> BuildPanelLines()
		{
			var lines = new List<PanelLine>();
			System.Windows.Media.Brush text = TextBrush ?? Brushes.Gainsboro;
			System.Windows.Media.Brush head = HeadingBrush ?? Brushes.Gold;
			System.Windows.Media.Brush dim = DimBrush ?? Brushes.DarkGray;
			System.Windows.Media.Brush warn = WarnBrush ?? Brushes.Orange;

			if (brief == null)
			{
				lines.Add(new PanelLine { Text = "ES BRIEF", Heading = true, Brush = head });
				lines.Add(new PanelLine { Text = lastError != null ? "No brief loaded. " + lastError : (fetching ? "Fetching the brief..." : "No brief loaded yet."), Brush = warn });
				return lines;
			}

			// ---- status line ----
			string date = BriefJson.Str(brief, "date");
			string dateText = date;
			DateTime d;
			if (DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
				dateText = d.ToString("dddd, MMM d", CultureInfo.InvariantCulture);
			string gen = "";
			DateTime genUtc;
			if (DateTime.TryParseExact(BriefJson.Str(brief, "generated_at_utc"), "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out genUtc))
				gen = ", written " + genUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
			string fetched = lastGoodFetchUtc > DateTime.MinValue ? ", fetched " + lastGoodFetchUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture) : (loadedFromCache ? ", from cache" : "");
			string status = BriefJson.Str(brief, "status");
			string bias = BriefJson.Str(brief, "bias");
			string conf = BriefJson.Str(brief, "confidence");
			string tone = Pretty(BriefJson.Str(brief, "tone"));

			lines.Add(new PanelLine { Text = "ES brief for " + dateText + gen + fetched + (status == "degraded" ? ". Some data was missing, see the notes at the end." : ""), Heading = true, Brush = head });

			bool stale = DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) && d.Date < DateTime.Now.Date;
			if (stale)
				lines.Add(new PanelLine { Text = "This brief is from " + dateText + ". Today's hasn't been published yet.", Brush = warn });
			if (lastError != null)
				lines.Add(new PanelLine { Text = "Couldn't reach GitHub (" + lastError + "). Showing the last brief I have.", Brush = warn });

			lines.Add(new PanelLine { Text = "Bias " + bias.ToUpperInvariant() + ", " + conf + " confidence. Tone " + tone + ".", Brush = BiasBrush(bias), Gap = 2f });
			lines.Add(new PanelLine { Text = BriefJson.Str(brief, "headline"), Brush = text });

			if (ShowSummary)
				AddBullets(lines, "The big picture", BriefJson.List(brief, "big_picture"), head, text);
			if (ShowContext)
				AddBullets(lines, "Yesterday and overnight", BriefJson.List(brief, "yesterday"), head, text);
			if (ShowOpenOdds)
				AddBullets(lines, "What to expect today", BriefJson.List(brief, "today"), head, text);

			// ---- levels ----
			if (ShowLevelsInPanel)
			{
				var levels = BriefJson.List(brief, "levels");
				if (levels != null && levels.Count > 0)
				{
					lines.Add(new PanelLine { Text = "Levels", Heading = true, Brush = head, Gap = 6f });
					foreach (object o in levels)
					{
						var L = o as Dictionary<string, object>;
						if (L == null) continue;
						int imp = (int)BriefJson.Num(L, "importance", 1);
						if (imp < MinLevelImportance) continue;
						string why = BriefJson.Str(L, "why");
						string stars = imp >= 3 ? "***" : imp == 2 ? "** " : "*  ";
						lines.Add(new PanelLine { Text = stars + " " + Fmt(L, "price") + "  " + BriefJson.Str(L, "label") + (why.Length > 0 ? ", " + why : ""), Brush = KindBrush(BriefJson.Str(L, "kind")) });
					}
				}
			}

			if (ShowFundamental)
				AddBullets(lines, "What's moving the market", BriefJson.List(brief, "drivers"), head, text);

			// ---- events ----
			if (ShowEvents)
			{
				var events = BriefJson.List(brief, "events");
				lines.Add(new PanelLine { Text = "Today's events, Mountain time", Heading = true, Brush = head, Gap = 6f });
				if (events == null || events.Count == 0)
					lines.Add(new PanelLine { Text = "Nothing scheduled.", Brush = dim });
				else
				{
					foreach (object o in events)
					{
						var E = o as Dictionary<string, object>;
						if (E == null) continue;
						string imp = BriefJson.Str(E, "importance");
						var sb = new StringBuilder();
						sb.Append(BriefJson.Str(E, "time_mt")).Append("  ").Append(BriefJson.Str(E, "name"));
						if (imp == "high") sb.Append("  (big one)");
						string c = BriefJson.Str(E, "consensus"), p = BriefJson.Str(E, "prior"), a = BriefJson.Str(E, "actual");
						var parts = new List<string>();
						if (c.Length > 0) parts.Add("expected " + c);
						if (p.Length > 0) parts.Add("last time " + p);
						if (a.Length > 0) parts.Add("came in at " + a);
						if (parts.Count > 0) sb.Append(". ").Append(string.Join(", ", parts)).Append('.');
						lines.Add(new PanelLine { Text = sb.ToString(), Brush = imp == "high" ? warn : text });
						string why = BriefJson.Str(E, "why_today");
						if (why.Length > 0)
							lines.Add(new PanelLine { Text = "      " + why, Brush = dim });
					}
				}
			}

			if (ShowRisks)
				AddBullets(lines, "Risks", BriefJson.List(brief, "risks"), head, text);

			// ---- lessons ----
			if (ShowLesson)
			{
				var lf = BriefJson.Dict(brief, "lesson_fundamentals");
				if (lf != null)
					AddBullets(lines, "Lesson, fundamentals. " + BriefJson.Str(lf, "title"), BriefJson.List(lf, "points"), head, text);
				var lp = BriefJson.Dict(brief, "lesson_price_action");
				if (lp != null)
					AddBullets(lines, "Lesson, price action. " + BriefJson.Str(lp, "title"), BriefJson.List(lp, "points"), head, text);
			}

			// ---- terms ----
			if (ShowTerms)
			{
				var terms = BriefJson.List(brief, "terms");
				if (terms != null && terms.Count > 0)
				{
					lines.Add(new PanelLine { Text = "Terms", Heading = true, Brush = head, Gap = 6f });
					foreach (object o in terms)
					{
						var T = o as Dictionary<string, object>;
						if (T == null) continue;
						lines.Add(new PanelLine { Text = "• " + BriefJson.Str(T, "term") + ". " + BriefJson.Str(T, "meaning"), Brush = text });
					}
				}
			}

			return lines;
		}

		private static void AddBullets(List<PanelLine> lines, string heading, List<object> items, System.Windows.Media.Brush head, System.Windows.Media.Brush text)
		{
			if (items == null || items.Count == 0)
				return;
			lines.Add(new PanelLine { Text = heading, Heading = true, Brush = head, Gap = 6f });
			foreach (object s in items)
				lines.Add(new PanelLine { Text = "• " + Convert.ToString(s, CultureInfo.InvariantCulture), Brush = text });
		}

		private static string Fmt(Dictionary<string, object> d, string key)
		{
			double v = BriefJson.Num(d, key, double.NaN);
			return double.IsNaN(v) ? "-" : v.ToString("0.00", CultureInfo.InvariantCulture);
		}

		private static string FmtSigned(Dictionary<string, object> d, string key)
		{
			double v = BriefJson.Num(d, key, double.NaN);
			return double.IsNaN(v) ? "-" : (v >= 0 ? "+" : "") + v.ToString("0.00", CultureInfo.InvariantCulture);
		}

		private static string Pretty(string s)
		{
			return string.IsNullOrEmpty(s) ? "" : s.Replace('_', ' ');
		}

		// ================================================================ DirectX helpers
		private SharpDX.Direct2D1.Brush Dx(System.Windows.Media.Brush wpf)
		{
			if (RenderTarget == null || wpf == null)
				return null;
			SharpDX.Direct2D1.Brush dx;
			if (dxBrushes.TryGetValue(wpf, out dx) && dx != null)
				return dx;
			var solid = wpf as SolidColorBrush;
			System.Windows.Media.Color c = solid != null ? solid.Color : Brushes.White.Color;
			dx = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new Color4(c.ScR, c.ScG, c.ScB, c.ScA));
			dxBrushes[wpf] = dx;
			return dx;
		}

		private SharpDX.Direct2D1.StrokeStyle DashStroke()
		{
			if (dashStyle == null)
				dashStyle = new SharpDX.Direct2D1.StrokeStyle(Core.Globals.D2DFactory, new SharpDX.Direct2D1.StrokeStyleProperties { DashStyle = SharpDX.Direct2D1.DashStyle.Dash });
			return dashStyle;
		}

		private void DisposeDx()
		{
			foreach (var kv in dxBrushes)
				kv.Value?.Dispose();
			dxBrushes.Clear();
			dashStyle?.Dispose();
			dashStyle = null;
		}

		// ================================================================ minimal JSON reader
		// The brief is a fixed, validated format, so a small recursive-descent reader is enough and
		// avoids depending on how NinjaTrader references System.Text.BriefJson.
		private sealed class BriefJson
		{
			private readonly string s;
			private int i;

			private BriefJson(string text) { s = text ?? ""; }

			public static object Parse(string text)
			{
				var j = new BriefJson(text);
				j.SkipWs();
				object v = j.ReadValue();
				j.SkipWs();
				return v;
			}

			public static Dictionary<string, object> Dict(Dictionary<string, object> d, string key)
			{
				object o;
				return d != null && d.TryGetValue(key, out o) ? o as Dictionary<string, object> : null;
			}

			public static List<object> List(Dictionary<string, object> d, string key)
			{
				object o;
				return d != null && d.TryGetValue(key, out o) ? o as List<object> : null;
			}

			public static string Str(Dictionary<string, object> d, string key)
			{
				object o;
				if (d == null || !d.TryGetValue(key, out o) || o == null)
					return "";
				return o is string ? (string)o : Convert.ToString(o, CultureInfo.InvariantCulture);
			}

			public static double Num(Dictionary<string, object> d, string key, double fallback)
			{
				object o;
				if (d == null || !d.TryGetValue(key, out o) || o == null)
					return fallback;
				if (o is double) return (double)o;
				double v;
				return double.TryParse(Convert.ToString(o, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : fallback;
			}

			private void SkipWs()
			{
				while (i < s.Length && char.IsWhiteSpace(s[i]))
					i++;
			}

			private object ReadValue()
			{
				SkipWs();
				if (i >= s.Length)
					throw new FormatException("unexpected end of JSON");
				char c = s[i];
				if (c == '{') return ReadObject();
				if (c == '[') return ReadArray();
				if (c == '"') return ReadString();
				if (c == 't') { Expect("true"); return true; }
				if (c == 'f') { Expect("false"); return false; }
				if (c == 'n') { Expect("null"); return null; }
				return ReadNumber();
			}

			private void Expect(string word)
			{
				if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0)
					throw new FormatException("bad literal at " + i);
				i += word.Length;
			}

			private Dictionary<string, object> ReadObject()
			{
				var d = new Dictionary<string, object>();
				i++; // {
				SkipWs();
				if (i < s.Length && s[i] == '}') { i++; return d; }
				while (true)
				{
					SkipWs();
					if (i >= s.Length || s[i] != '"')
						throw new FormatException("expected key at " + i);
					string key = ReadString();
					SkipWs();
					if (i >= s.Length || s[i] != ':')
						throw new FormatException("expected ':' at " + i);
					i++;
					d[key] = ReadValue();
					SkipWs();
					if (i < s.Length && s[i] == ',') { i++; continue; }
					if (i < s.Length && s[i] == '}') { i++; return d; }
					throw new FormatException("expected ',' or '}' at " + i);
				}
			}

			private List<object> ReadArray()
			{
				var a = new List<object>();
				i++; // [
				SkipWs();
				if (i < s.Length && s[i] == ']') { i++; return a; }
				while (true)
				{
					a.Add(ReadValue());
					SkipWs();
					if (i < s.Length && s[i] == ',') { i++; continue; }
					if (i < s.Length && s[i] == ']') { i++; return a; }
					throw new FormatException("expected ',' or ']' at " + i);
				}
			}

			private string ReadString()
			{
				var sb = new StringBuilder();
				i++; // opening quote
				while (i < s.Length)
				{
					char c = s[i++];
					if (c == '"')
						return sb.ToString();
					if (c != '\\')
					{
						sb.Append(c);
						continue;
					}
					if (i >= s.Length)
						break;
					char e = s[i++];
					switch (e)
					{
						case '"': sb.Append('"'); break;
						case '\\': sb.Append('\\'); break;
						case '/': sb.Append('/'); break;
						case 'b': sb.Append('\b'); break;
						case 'f': sb.Append('\f'); break;
						case 'n': sb.Append('\n'); break;
						case 'r': sb.Append('\r'); break;
						case 't': sb.Append('\t'); break;
						case 'u':
							if (i + 4 > s.Length)
								throw new FormatException("bad \\u escape");
							sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
							i += 4;
							break;
						default: sb.Append(e); break;
					}
				}
				throw new FormatException("unterminated string");
			}

			private object ReadNumber()
			{
				int start = i;
				while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0)
					i++;
				if (start == i)
					throw new FormatException("unexpected character '" + s[start] + "' at " + start);
				return double.Parse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
			}
		}

		// ================================================================ properties
		#region Properties
		[NinjaScriptProperty]
		[Display(Name = "Repo owner", Description = "GitHub user or organisation that owns the brief repo", Order = 1, GroupName = "1. Source")]
		public string RepoOwner { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Repo name", Order = 2, GroupName = "1. Source")]
		public string RepoName { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Branch", Order = 3, GroupName = "1. Source")]
		public string Branch { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "File path in repo", Order = 4, GroupName = "1. Source")]
		public string FilePath { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Token file", Description = "Text file holding a fine-grained GitHub token with read-only Contents access to the repo. The last good brief is cached in the same folder.", Order = 5, GroupName = "1. Source")]
		public string TokenFilePath { get; set; }

		[NinjaScriptProperty]
		[Range(1, 240)]
		[Display(Name = "Refresh (minutes)", Description = "How often to check GitHub for a new brief", Order = 6, GroupName = "1. Source")]
		public int RefreshMinutes { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Draw level lines", Order = 1, GroupName = "2. Levels")]
		public bool ShowLevels { get; set; }

		[NinjaScriptProperty]
		[Range(1, 3)]
		[Display(Name = "Minimum importance", Description = "3 = must-watch levels only, 1 = everything", Order = 2, GroupName = "2. Levels")]
		public int MinLevelImportance { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Level labels", Order = 3, GroupName = "2. Levels")]
		public bool ShowLevelLabels { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Chart marks", Description = "Dot and label at each time and price the brief's technical read mentions (swings, climax, breakout, overnight high/low)", Order = 1, GroupName = "2b. Chart marks")]
		public bool ShowAnnotations { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Full screen", Description = "The brief owns the whole chart: solid background, full width, no bars, lines or marks drawn. For a chart used only for the report.", Order = 0, GroupName = "3. Panel")]
		public bool FullScreen { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Show panel", Order = 1, GroupName = "3. Panel")]
		public bool ShowPanel { get; set; }

		[NinjaScriptProperty]
		[Range(20, 100)]
		[Display(Name = "Panel width (% of chart)", Order = 2, GroupName = "3. Panel")]
		public int PanelWidthPercent { get; set; }

		[NinjaScriptProperty]
		[Range(0, 100)]
		[Display(Name = "Panel opacity (%)", Order = 3, GroupName = "3. Panel")]
		public int PanelOpacity { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Font family", Order = 4, GroupName = "3. Panel")]
		public string FontFamilyName { get; set; }

		[NinjaScriptProperty]
		[Range(6, 40)]
		[Display(Name = "Font size", Order = 5, GroupName = "3. Panel")]
		public int FontSize { get; set; }

		[NinjaScriptProperty]
		[Range(6, 48)]
		[Display(Name = "Heading font size", Order = 6, GroupName = "3. Panel")]
		public int HeadingFontSize { get; set; }

		// Kept so saved workspaces still load; no longer shown or used (the brief is always one column).
		[Browsable(false)]
		public int MaxColumns { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "The big picture", Order = 1, GroupName = "4. Sections")]
		public bool ShowSummary { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Yesterday and overnight", Order = 2, GroupName = "4. Sections")]
		public bool ShowContext { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "What to expect today", Order = 3, GroupName = "4. Sections")]
		public bool ShowOpenOdds { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Levels list", Order = 4, GroupName = "4. Sections")]
		public bool ShowLevelsInPanel { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Events", Order = 5, GroupName = "4. Sections")]
		public bool ShowEvents { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "What's moving the market", Order = 6, GroupName = "4. Sections")]
		public bool ShowFundamental { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Risks", Order = 7, GroupName = "4. Sections")]
		public bool ShowRisks { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Lessons (fundamentals and price action)", Order = 8, GroupName = "4. Sections")]
		public bool ShowLesson { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Terms", Order = 9, GroupName = "4. Sections")]
		public bool ShowTerms { get; set; }

		[XmlIgnore]
		[Display(Name = "Panel background", Order = 1, GroupName = "5. Colors")]
		public System.Windows.Media.Brush PanelBackBrush { get; set; }
		[Browsable(false)]
		public string PanelBackBrushSerialize { get { return Serialize.BrushToString(PanelBackBrush); } set { PanelBackBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "Text", Order = 2, GroupName = "5. Colors")]
		public System.Windows.Media.Brush TextBrush { get; set; }
		[Browsable(false)]
		public string TextBrushSerialize { get { return Serialize.BrushToString(TextBrush); } set { TextBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "Headings", Order = 3, GroupName = "5. Colors")]
		public System.Windows.Media.Brush HeadingBrush { get; set; }
		[Browsable(false)]
		public string HeadingBrushSerialize { get { return Serialize.BrushToString(HeadingBrush); } set { HeadingBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "Dim text", Order = 4, GroupName = "5. Colors")]
		public System.Windows.Media.Brush DimBrush { get; set; }
		[Browsable(false)]
		public string DimBrushSerialize { get { return Serialize.BrushToString(DimBrush); } set { DimBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "Bullish bias", Order = 5, GroupName = "5. Colors")]
		public System.Windows.Media.Brush BullBrush { get; set; }
		[Browsable(false)]
		public string BullBrushSerialize { get { return Serialize.BrushToString(BullBrush); } set { BullBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "Bearish bias", Order = 6, GroupName = "5. Colors")]
		public System.Windows.Media.Brush BearBrush { get; set; }
		[Browsable(false)]
		public string BearBrushSerialize { get { return Serialize.BrushToString(BearBrush); } set { BearBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "Neutral bias", Order = 7, GroupName = "5. Colors")]
		public System.Windows.Media.Brush NeutralBrush { get; set; }
		[Browsable(false)]
		public string NeutralBrushSerialize { get { return Serialize.BrushToString(NeutralBrush); } set { NeutralBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "Support levels", Order = 8, GroupName = "5. Colors")]
		public System.Windows.Media.Brush SupportBrush { get; set; }
		[Browsable(false)]
		public string SupportBrushSerialize { get { return Serialize.BrushToString(SupportBrush); } set { SupportBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "Resistance levels", Order = 9, GroupName = "5. Colors")]
		public System.Windows.Media.Brush ResistanceBrush { get; set; }
		[Browsable(false)]
		public string ResistanceBrushSerialize { get { return Serialize.BrushToString(ResistanceBrush); } set { ResistanceBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "Pivot levels", Order = 10, GroupName = "5. Colors")]
		public System.Windows.Media.Brush PivotBrush { get; set; }
		[Browsable(false)]
		public string PivotBrushSerialize { get { return Serialize.BrushToString(PivotBrush); } set { PivotBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "Reference levels", Order = 11, GroupName = "5. Colors")]
		public System.Windows.Media.Brush ReferenceBrush { get; set; }
		[Browsable(false)]
		public string ReferenceBrushSerialize { get { return Serialize.BrushToString(ReferenceBrush); } set { ReferenceBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "Warnings", Order = 12, GroupName = "5. Colors")]
		public System.Windows.Media.Brush WarnBrush { get; set; }
		[Browsable(false)]
		public string WarnBrushSerialize { get { return Serialize.BrushToString(WarnBrush); } set { WarnBrush = Serialize.StringToBrush(value); } }
		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.EsDailyBrief[] cacheEsDailyBrief;
		public Evan.EsDailyBrief EsDailyBrief(string repoOwner, string repoName, string branch, string filePath, string tokenFilePath, int refreshMinutes, bool showLevels, int minLevelImportance, bool showLevelLabels, bool showAnnotations, bool fullScreen, bool showPanel, int panelWidthPercent, int panelOpacity, string fontFamilyName, int fontSize, int headingFontSize, bool showSummary, bool showContext, bool showOpenOdds, bool showLevelsInPanel, bool showEvents, bool showFundamental, bool showRisks, bool showLesson, bool showTerms)
		{
			return EsDailyBrief(Input, repoOwner, repoName, branch, filePath, tokenFilePath, refreshMinutes, showLevels, minLevelImportance, showLevelLabels, showAnnotations, fullScreen, showPanel, panelWidthPercent, panelOpacity, fontFamilyName, fontSize, headingFontSize, showSummary, showContext, showOpenOdds, showLevelsInPanel, showEvents, showFundamental, showRisks, showLesson, showTerms);
		}

		public Evan.EsDailyBrief EsDailyBrief(ISeries<double> input, string repoOwner, string repoName, string branch, string filePath, string tokenFilePath, int refreshMinutes, bool showLevels, int minLevelImportance, bool showLevelLabels, bool showAnnotations, bool fullScreen, bool showPanel, int panelWidthPercent, int panelOpacity, string fontFamilyName, int fontSize, int headingFontSize, bool showSummary, bool showContext, bool showOpenOdds, bool showLevelsInPanel, bool showEvents, bool showFundamental, bool showRisks, bool showLesson, bool showTerms)
		{
			if (cacheEsDailyBrief != null)
				for (int idx = 0; idx < cacheEsDailyBrief.Length; idx++)
					if (cacheEsDailyBrief[idx] != null && cacheEsDailyBrief[idx].RepoOwner == repoOwner && cacheEsDailyBrief[idx].RepoName == repoName && cacheEsDailyBrief[idx].Branch == branch && cacheEsDailyBrief[idx].FilePath == filePath && cacheEsDailyBrief[idx].TokenFilePath == tokenFilePath && cacheEsDailyBrief[idx].RefreshMinutes == refreshMinutes && cacheEsDailyBrief[idx].ShowLevels == showLevels && cacheEsDailyBrief[idx].MinLevelImportance == minLevelImportance && cacheEsDailyBrief[idx].ShowLevelLabels == showLevelLabels && cacheEsDailyBrief[idx].ShowAnnotations == showAnnotations && cacheEsDailyBrief[idx].FullScreen == fullScreen && cacheEsDailyBrief[idx].ShowPanel == showPanel && cacheEsDailyBrief[idx].PanelWidthPercent == panelWidthPercent && cacheEsDailyBrief[idx].PanelOpacity == panelOpacity && cacheEsDailyBrief[idx].FontFamilyName == fontFamilyName && cacheEsDailyBrief[idx].FontSize == fontSize && cacheEsDailyBrief[idx].HeadingFontSize == headingFontSize && cacheEsDailyBrief[idx].ShowSummary == showSummary && cacheEsDailyBrief[idx].ShowContext == showContext && cacheEsDailyBrief[idx].ShowOpenOdds == showOpenOdds && cacheEsDailyBrief[idx].ShowLevelsInPanel == showLevelsInPanel && cacheEsDailyBrief[idx].ShowEvents == showEvents && cacheEsDailyBrief[idx].ShowFundamental == showFundamental && cacheEsDailyBrief[idx].ShowRisks == showRisks && cacheEsDailyBrief[idx].ShowLesson == showLesson && cacheEsDailyBrief[idx].ShowTerms == showTerms && cacheEsDailyBrief[idx].EqualsInput(input))
						return cacheEsDailyBrief[idx];
			return CacheIndicator<Evan.EsDailyBrief>(new Evan.EsDailyBrief(){ RepoOwner = repoOwner, RepoName = repoName, Branch = branch, FilePath = filePath, TokenFilePath = tokenFilePath, RefreshMinutes = refreshMinutes, ShowLevels = showLevels, MinLevelImportance = minLevelImportance, ShowLevelLabels = showLevelLabels, ShowAnnotations = showAnnotations, FullScreen = fullScreen, ShowPanel = showPanel, PanelWidthPercent = panelWidthPercent, PanelOpacity = panelOpacity, FontFamilyName = fontFamilyName, FontSize = fontSize, HeadingFontSize = headingFontSize, ShowSummary = showSummary, ShowContext = showContext, ShowOpenOdds = showOpenOdds, ShowLevelsInPanel = showLevelsInPanel, ShowEvents = showEvents, ShowFundamental = showFundamental, ShowRisks = showRisks, ShowLesson = showLesson, ShowTerms = showTerms }, input, ref cacheEsDailyBrief);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.EsDailyBrief EsDailyBrief(string repoOwner, string repoName, string branch, string filePath, string tokenFilePath, int refreshMinutes, bool showLevels, int minLevelImportance, bool showLevelLabels, bool showAnnotations, bool fullScreen, bool showPanel, int panelWidthPercent, int panelOpacity, string fontFamilyName, int fontSize, int headingFontSize, bool showSummary, bool showContext, bool showOpenOdds, bool showLevelsInPanel, bool showEvents, bool showFundamental, bool showRisks, bool showLesson, bool showTerms)
		{
			return indicator.EsDailyBrief(Input, repoOwner, repoName, branch, filePath, tokenFilePath, refreshMinutes, showLevels, minLevelImportance, showLevelLabels, showAnnotations, fullScreen, showPanel, panelWidthPercent, panelOpacity, fontFamilyName, fontSize, headingFontSize, showSummary, showContext, showOpenOdds, showLevelsInPanel, showEvents, showFundamental, showRisks, showLesson, showTerms);
		}

		public Indicators.Evan.EsDailyBrief EsDailyBrief(ISeries<double> input , string repoOwner, string repoName, string branch, string filePath, string tokenFilePath, int refreshMinutes, bool showLevels, int minLevelImportance, bool showLevelLabels, bool showAnnotations, bool fullScreen, bool showPanel, int panelWidthPercent, int panelOpacity, string fontFamilyName, int fontSize, int headingFontSize, bool showSummary, bool showContext, bool showOpenOdds, bool showLevelsInPanel, bool showEvents, bool showFundamental, bool showRisks, bool showLesson, bool showTerms)
		{
			return indicator.EsDailyBrief(input, repoOwner, repoName, branch, filePath, tokenFilePath, refreshMinutes, showLevels, minLevelImportance, showLevelLabels, showAnnotations, fullScreen, showPanel, panelWidthPercent, panelOpacity, fontFamilyName, fontSize, headingFontSize, showSummary, showContext, showOpenOdds, showLevelsInPanel, showEvents, showFundamental, showRisks, showLesson, showTerms);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.EsDailyBrief EsDailyBrief(string repoOwner, string repoName, string branch, string filePath, string tokenFilePath, int refreshMinutes, bool showLevels, int minLevelImportance, bool showLevelLabels, bool showAnnotations, bool fullScreen, bool showPanel, int panelWidthPercent, int panelOpacity, string fontFamilyName, int fontSize, int headingFontSize, bool showSummary, bool showContext, bool showOpenOdds, bool showLevelsInPanel, bool showEvents, bool showFundamental, bool showRisks, bool showLesson, bool showTerms)
		{
			return indicator.EsDailyBrief(Input, repoOwner, repoName, branch, filePath, tokenFilePath, refreshMinutes, showLevels, minLevelImportance, showLevelLabels, showAnnotations, fullScreen, showPanel, panelWidthPercent, panelOpacity, fontFamilyName, fontSize, headingFontSize, showSummary, showContext, showOpenOdds, showLevelsInPanel, showEvents, showFundamental, showRisks, showLesson, showTerms);
		}

		public Indicators.Evan.EsDailyBrief EsDailyBrief(ISeries<double> input , string repoOwner, string repoName, string branch, string filePath, string tokenFilePath, int refreshMinutes, bool showLevels, int minLevelImportance, bool showLevelLabels, bool showAnnotations, bool fullScreen, bool showPanel, int panelWidthPercent, int panelOpacity, string fontFamilyName, int fontSize, int headingFontSize, bool showSummary, bool showContext, bool showOpenOdds, bool showLevelsInPanel, bool showEvents, bool showFundamental, bool showRisks, bool showLesson, bool showTerms)
		{
			return indicator.EsDailyBrief(input, repoOwner, repoName, branch, filePath, tokenFilePath, refreshMinutes, showLevels, minLevelImportance, showLevelLabels, showAnnotations, fullScreen, showPanel, panelWidthPercent, panelOpacity, fontFamilyName, fontSize, headingFontSize, showSummary, showContext, showOpenOdds, showLevelsInPanel, showEvents, showFundamental, showRisks, showLesson, showTerms);
		}
	}
}

#endregion
