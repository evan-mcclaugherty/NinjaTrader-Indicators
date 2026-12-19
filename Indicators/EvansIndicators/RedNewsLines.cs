// ============================================================================
//  RedNewsLines  —  v2.5.0
//
//  CHANGELOG
//  [v2.0.0 Phase 1] Data layer
//   - One shared cache of the whole ForexFactory week (all countries/impacts);
//     each chart filters it with its OWN settings. Before, the last chart to fetch
//     overwrote every chart's list with its country filter.
//   - Refresh actually runs every "Refresh (minutes)" (the setting was unused —
//     the feed was fetched once per day) and immediately when a new week starts.
//   - JSON parser handles escaped quotes / unicode in titles, and one malformed
//     entry is skipped instead of wiping the whole week.
//   - Restricted events (prop-firm no-trade list), matched by title regardless of
//     ForexFactory's impact rating: FOMC Statement, Federal Funds Rate, Non-Farm
//     Employment Change, CPI — editable.
//   - 1-second UI timer drives refresh checks and panel updates, so nothing
//     depends on market ticks.
//   - Lifecycle: no panel can be added after the indicator is removed, and the
//     panel, timer and handlers are always cleaned up on the chart's own thread.
//  [v2.1.0 Phase 2] Cards (top-center) replace the news panel and bottom labels
//   - Restricted events: grey heads-up (60 min before the flat-by time) → amber
//     live countdown (15) → red, flashing on each whole minute and every 15 s in
//     the last minute (3) → solid red NO TRADING for the no-trade window (1 min
//     before to 1 min after) → green "trading allowed" until 5 min after → gone.
//   - Other red news: one calm grey card from 15 min before to 3 min after — no
//     flashing; you trade those.
//   - Same-minute releases share one card.
//   - Morning brief on chart load and daily at Brief Time: the restricted events
//     still ahead this week (today's first), "No restricted news today / this
//     week", and today's other red news on one dim line. Click to dismiss.
//   - Amber warning card if the calendar can't be loaded or goes stale — never a
//     silent failure.
//   - Cards never block chart clicks (except the brief, to dismiss it).
//  [v2.2.0 Phase 3] Sound, one chart, market calendar
//   - Sound + NinjaTrader Alerts entry for restricted events only: countdown starts,
//     flat-by (no trading), trading allowed. Only on changes seen live.
//   - Show Cards / One Chart Only: the first chart to load owns the cards and sounds;
//     another takes over if it's removed.
//   - OpEx and holidays / early closes moved into the morning brief (rest of the
//     week); amber card before an early close. All bottom labels and chart drawing
//     removed.
//   - Holiday rules: observed weekdays (Juneteenth, July 4, Christmas on weekends),
//     July 3 / Christmas Eve early closes only Mon–Thu, nth-weekday rules computed.
//   - Test Event In (min): a fake restricted event to rehearse every stage.
//  [v2.2.1] Fix: removing/reloading the indicator could leave its card frozen on
//     the chart (cleanup went through the chart, which can already be detached).
//     The card is now removed from the exact collection it was added to, and a new
//     instance sweeps any of its own leftovers from the chart.
//  [v2.3.0 Phase 4] Final review
//   - Fix: "ADP Non-Farm Employment Change" matched the NFP entry and would have been
//     flagged restricted. Restricted Events supports "!" exclusions; the default
//     (and charts saved with the old default) now include "!ADP".
//   - Restricted matching uses the Country Filter, or USD when it's empty (foreign
//     CPI etc. is never flagged).
//   - Sounds play directly when NinjaTrader isn't in real time (disconnected or
//     loading) — Alert() is ignored outside real time.
//   - The last good calendar is saved to disk; after a restart during a feed outage
//     this week's events still show (with the "out of date" card).
//   - Failed fetches back off to every 5 min after 3 tries; the Output window gets
//     one line on failure and one on recovery instead of one per minute.
//   - Cards stack in time order. Unused fields/usings and the stale class summary
//     removed.
//  [v2.3.1] Sound settings are dropdowns of every .wav in NinjaTrader's sounds folder
//     and Documents\NinjaTrader 8\sounds (your own files; created if missing), plus
//     (none) for silent.
//  [v2.3.2] One sound for all three alerts, picked with NinjaTrader's file browser
//     (… button, .wav only) — the v2.3.1 dropdown didn't show in NinjaTrader's grid.
//  [v2.4.0] New red-news names: a red event (restricted country) with a title never
//     seen before gets a one-time card — "Is this one of your restricted events?"
//     [Yes — restrict it] adds it to Restricted Events (also kept in
//     restricted_added.txt); [No] just remembers it. Seeded with ForexFactory's
//     regular US red events; the first run learns the current week silently.
//  [v2.5.0] One fetcher, cards on every chart
//   - Only one instance (the first chart's) ever calls the calendar API; every other chart
//     reads the shared calendar. If that chart is closed or stops ticking, the next chart
//     takes over the fetching within seconds.
//   - Cards show on every chart with Show Cards on, so switching charts never hides the news.
//     "One Chart Only" now means one chart plays the sounds / Alerts (no duplicate alarms).
//   - Dismissing the brief on one chart dismisses it on all; answering the new-name question
//     on one chart closes it everywhere, and a title restricted there is restricted on every
//     chart right away.
// ============================================================================

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.NinjaScript;
#endregion

namespace NinjaTrader.NinjaScript.Indicators.Evan
{
	/// <summary>
	/// News awareness for a prop-firm trader: top-center cards that count down to the
	/// no-trade window of restricted events (FOMC, NFP, CPI…), calm cards for other red
	/// news, and a morning brief with the week's restricted events, holidays and OpEx.
	/// Data: ForexFactory's weekly calendar via the faireconomy.media JSON mirror.
	/// </summary>
	public class RedNewsLines : Indicator
	{
		public const string Version = "2.5.0";

		#region ── Private state ──

		private const string FeedUrl = "https://nfs.faireconomy.media/ff_calendar_thisweek.json";

		// Shared by every chart: the whole week's feed, unfiltered. Each chart filters it
		// with its own settings in GetEvents().
		private static readonly HttpClient	httpClient = CreateHttpClient();
		private static List<NewsEvent>		allEvents = new List<NewsEvent>();
		private static DateTime				cachedWeekStart = DateTime.MinValue;	// Sunday (local) of the week the cache holds
		private static DateTime				lastSuccessUtc = DateTime.MinValue;
		private static DateTime				lastAttemptUtc = DateTime.MinValue;
		private static int					fetchInProgress;	// 0/1, Interlocked
		private static readonly object		lockObj = new object();

		// Per chart
		private System.Windows.Threading.DispatcherTimer uiTimer;
		private ChartControl				ownerChart;		// chart the panel/timer were added to (for cleanup)
		private string[]					restrictedKeys = new string[0];
		private DateTime					testEventUtc = DateTime.MinValue;	// Test Event (settings), or MinValue

		// One Chart Only: the chart instance that plays the sounds (cards show on every chart).
		private static RedNewsLines			cardOwner;

		// The one instance that calls the calendar API. Every other chart reads the shared cache.
		// It renews its claim each second; if it's removed or stops ticking, another chart takes over.
		private static RedNewsLines			dataOwner;
		private static DateTime				dataOwnerTickUtc = DateTime.MinValue;

		// Shared between charts: a brief dismissed on one chart is dismissed on all; a title
		// restricted from the new-name question reaches every chart's list.
		private static DateTime				briefDismissedUtc = DateTime.MinValue;
		private static int					restrictedVersion;
		private int							seenRestrictedVersion;
		private DateTime					briefShownUtc = DateTime.MinValue;
		private string						namePromptTitle;

		#endregion

		#region ── NewsEvent ──

		private class NewsEvent
		{
			public string	Title;
			public string	Country;
			public string	Impact;		// "High", "Medium", "Low", "Holiday"…
			public DateTime	TimeUtc;
			public bool		Restricted;	// set per chart in GetEvents(): on the prop-firm no-trade list
		}

		#endregion

		public override string DisplayName => State == State.SetDefaults ? Name : string.Empty;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description			= "v" + Version + " — High-impact (red) ForexFactory news, with the prop-firm restricted events flagged.";
				Name				= "RedNewsLines";
				Calculate			= Calculate.OnBarClose;
				IsOverlay			= true;
				IsChartOnly			= true;
				DisplayInDataBox	= false;
				DrawOnPricePanel	= true;

				RefreshMinutes		= 30;
				TextFontSize		= 9;	// retired (hidden)
				BottomLabelYOffset	= 0;	// retired (hidden)

				// Display & sound
				ShowCards			= true;
				OneChartOnly		= true;
				SoundEnabled		= true;
				SoundFile			= Path.Combine(NinjaTrader.Core.Globals.InstallDir, "sounds", "Alert4.wav");
				TestEventMinutes	= 0;

				// Cards / brief
				ShowBrief				= true;
				BriefTime				= "7:00";
				BriefMinutes			= 5;
				BriefEmptySeconds		= 60;
				HeadsUpMinutes			= 60;
				WarningMinutes			= 15;
				FinalMinutes			= 3;
				NoTradeBeforeMinutes	= 1;
				NoTradeAfterMinutes		= 1;
				AfterCardMinutes		= 5;
				ShowOtherNews			= true;
				OtherNewsMinutes		= 15;
				OtherNewsAfterMinutes	= 3;
				CardFontSize			= 13;
				CardTopOffset			= 6;

				// Filter
				FilterCountry		= "USD";

				// Options Expiration
				EnableOpEx				= true;
				OpExLabel				= "Monthly OpEx";

				// Holidays / early closes
				EnableSpecialHours		= true;
				CustomSpecialHours		= string.Empty;

				// Restricted (prop-firm no-trade) events
				RestrictedEvents		= RestrictedDefault;
			}
			else if (State == State.DataLoaded)
			{
				// Charts saved with the old default list get the ADP exclusion.
				if (string.Equals((RestrictedEvents ?? string.Empty).Trim(), OldRestrictedDefault, StringComparison.OrdinalIgnoreCase))
					RestrictedEvents = RestrictedDefault;
				// Plus any titles you restricted from the "new red news name" question.
				RestrictedEvents = WithAddedRestricted(RestrictedEvents);
				restrictedKeys = ParseRestrictedKeys(RestrictedEvents);
				testEventUtc = TestEventMinutes > 0 ? DateTime.UtcNow.AddMinutes(TestEventMinutes) : DateTime.MinValue;
				lock (lockObj) { seenRestrictedVersion = restrictedVersion; }
				// No fetch here: the data owner's timer fetches (within a second of the first chart loading).
			}
			else if (State == State.Historical)
			{
				ChartControl chartControl = ChartControl;
				if (chartControl != null)
					chartControl.Dispatcher.InvokeAsync(() =>
					{
						// The indicator may already have been removed before this runs.
						if (State >= State.Terminated)
							return;
						ownerChart = chartControl;
						AddCardHost();
						StartUiTimer(chartControl);
					});
			}
			else if (State == State.Terminated)
			{
				// Hand the sounds and the fetching to another chart.
				lock (lockObj)
				{
					if (ReferenceEquals(cardOwner, this))
						cardOwner = null;
					if (ReferenceEquals(dataOwner, this))
						dataOwner = null;
				}

				// Cards and timer belong to the chart's UI thread.
				ChartControl chartControl = ownerChart ?? ChartControl;
				if (chartControl != null)
					chartControl.Dispatcher.InvokeAsync(() =>
					{
						StopUiTimer();
						RemoveCardHost();
					});
			}
		}

		protected override void OnBarUpdate() { }

		#region ── Data fetching ──

		private static HttpClient CreateHttpClient()
		{
			var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
			try { client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (NinjaTrader RedNewsLines)"); }
			catch { }
			return client;
		}

		// Sunday 00:00 (local) of the week containing 'local' — ForexFactory weeks run Sun–Sat.
		private static DateTime WeekStartSunday(DateTime local)
		{
			return local.Date.AddDays(-(int)local.DayOfWeek);
		}

		// Consecutive failed fetches (shared). Retries after 60 s at first, then every 5 min so
		// an outage or rate limit isn't hammered; only the first failure and the recovery are
		// written to the Output window.
		private static int fetchFailures;

		/// <summary>
		/// Starts a background fetch when the shared cache is from another week or older than
		/// Refresh (minutes). Cheap to call every second; at most one fetch runs at a time.
		/// </summary>
		private void EnsureFresh()
		{
			DateTime weekStart = WeekStartSunday(DateTime.Now);
			DateTime nowUtc = DateTime.UtcNow;
			lock (lockObj)
			{
				// After a restart, start from the last calendar saved to disk (this week only).
				if (cachedWeekStart == DateTime.MinValue && !diskCacheTried)
				{
					diskCacheTried = true;
					TryLoadDiskCache(weekStart);
				}

				bool stale = cachedWeekStart != weekStart
					|| (nowUtc - lastSuccessUtc).TotalMinutes >= Math.Max(1, RefreshMinutes);
				double retrySeconds = fetchFailures < 3 ? 60 : 300;
				if (!stale || (nowUtc - lastAttemptUtc).TotalSeconds < retrySeconds)
					return;
				if (System.Threading.Interlocked.CompareExchange(ref fetchInProgress, 1, 0) != 0)
					return;
				lastAttemptUtc = nowUtc;
			}

			System.Threading.Tasks.Task.Run(async () =>
			{
				string failure = null;
				try
				{
					string json = await httpClient.GetStringAsync(FeedUrl).ConfigureAwait(false);
					List<NewsEvent> parsed = ParseFeed(json);
					if (parsed.Count > 0)
					{
						lock (lockObj)
						{
							allEvents = parsed;
							cachedWeekStart = weekStart;
							lastSuccessUtc = DateTime.UtcNow;
						}
						SaveDiskCache(weekStart, json);
					}
					else
						failure = "the feed returned no events";
				}
				catch (Exception ex)
				{
					failure = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
				}
				finally
				{
					System.Threading.Interlocked.Exchange(ref fetchInProgress, 0);
				}

				int failures;
				lock (lockObj)
				{
					fetchFailures = failure == null ? 0 : fetchFailures + 1;
					failures = fetchFailures;
				}
				if (failure != null && failures == 1)
					Print("RedNewsLines: calendar fetch failed (" + failure + ") — retrying; showing the last calendar if there is one.");
				else if (failure == null && failures == 0 && lastLoggedFailure)
					Print("RedNewsLines: calendar fetch recovered.");
				lastLoggedFailure = failure != null;
			});
		}

		private static bool lastLoggedFailure;
		private static bool diskCacheTried;

		// ── Disk cache: the last good calendar, so a restart during a feed outage still knows
		// this week's events. File: Documents\NinjaTrader 8\RedNewsLines\calendar_cache.txt
		// (first line = the week's Sunday, yyyy-MM-dd; the rest = the feed's JSON).

		private static string DiskCachePath()
		{
			string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NinjaTrader 8", "RedNewsLines");
			return Path.Combine(dir, "calendar_cache.txt");
		}

		private static void SaveDiskCache(DateTime weekStart, string json)
		{
			try
			{
				string path = DiskCachePath();
				Directory.CreateDirectory(Path.GetDirectoryName(path));
				File.WriteAllText(path, weekStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "\n" + json);
			}
			catch { }
		}

		// Caller holds lockObj.
		private static void TryLoadDiskCache(DateTime weekStart)
		{
			try
			{
				string path = DiskCachePath();
				if (!File.Exists(path))
					return;
				string text = File.ReadAllText(path);
				int newline = text.IndexOf('\n');
				DateTime fileWeek;
				if (newline <= 0
					|| !DateTime.TryParseExact(text.Substring(0, newline).Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out fileWeek)
					|| fileWeek != weekStart)
					return;
				List<NewsEvent> parsed = ParseFeed(text.Substring(newline + 1));
				if (parsed.Count == 0)
					return;
				allEvents = parsed;
				cachedWeekStart = weekStart;
				lastSuccessUtc = File.GetLastWriteTimeUtc(path);	// its real age: the status card warns if it's old
			}
			catch { }
		}

		/// <summary>
		/// Parses the feed: a JSON array of flat objects ("title", "country", "date", "impact", …).
		/// Strings are fully unescaped, and an entry that can't be read is skipped on its own.
		/// </summary>
		private static List<NewsEvent> ParseFeed(string json)
		{
			var result = new List<NewsEvent>();
			if (string.IsNullOrEmpty(json))
				return result;

			var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			int i = 0, n = json.Length;
			while (i < n)
			{
				int start = json.IndexOf('{', i);
				if (start < 0)
					break;
				i = start + 1;
				fields.Clear();

				bool ok = true;
				while (true)
				{
					SkipWhitespace(json, ref i);
					if (i >= n) { ok = false; break; }
					char c = json[i];
					if (c == '}') { i++; break; }
					if (c == ',') { i++; continue; }
					if (c != '"') { ok = false; break; }

					string key = ReadJsonString(json, ref i);
					SkipWhitespace(json, ref i);
					if (key == null || i >= n || json[i] != ':') { ok = false; break; }
					i++;
					SkipWhitespace(json, ref i);

					string value;
					if (i < n && json[i] == '"')
						value = ReadJsonString(json, ref i);
					else
					{
						int vs = i;
						while (i < n && json[i] != ',' && json[i] != '}')
							i++;
						value = json.Substring(vs, i - vs).Trim();
					}
					if (value == null) { ok = false; break; }
					fields[key] = value;
				}
				if (!ok)
					continue;	// malformed entry: skip just this one

				string title, date, country, impact;
				fields.TryGetValue("title", out title);
				fields.TryGetValue("date", out date);
				fields.TryGetValue("country", out country);
				fields.TryGetValue("impact", out impact);
				if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(date))
					continue;

				// The feed carries a UTC offset (e.g. 08:30:00-04:00), so this is exact.
				DateTimeOffset when;
				if (!DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out when))
					continue;

				result.Add(new NewsEvent
				{
					Title   = title.Trim(),
					Country = country ?? string.Empty,
					Impact  = impact ?? string.Empty,
					TimeUtc = when.UtcDateTime
				});
			}
			result.Sort((a, b) => a.TimeUtc.CompareTo(b.TimeUtc));
			return result;
		}

		private static void SkipWhitespace(string s, ref int i)
		{
			while (i < s.Length && char.IsWhiteSpace(s[i]))
				i++;
		}

		// Reads a JSON string starting at the opening quote; returns null if it never closes.
		private static string ReadJsonString(string s, ref int i)
		{
			var sb = new System.Text.StringBuilder();
			i++;	// opening quote
			while (i < s.Length)
			{
				char c = s[i++];
				if (c == '"')
					return sb.ToString();
				if (c != '\\' || i >= s.Length)
				{
					sb.Append(c);
					continue;
				}
				char e = s[i++];
				switch (e)
				{
					case 'n': sb.Append('\n'); break;
					case 't': sb.Append('\t'); break;
					case 'r': sb.Append('\r'); break;
					case 'b': sb.Append('\b'); break;
					case 'f': sb.Append('\f'); break;
					case 'u':
						int code;
						if (i + 4 <= s.Length && int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
						{
							sb.Append((char)code);
							i += 4;
						}
						break;
					default: sb.Append(e); break;	// \" \\ \/
				}
			}
			return null;
		}

		// "FOMC Statement; CPI" -> ["FOMC Statement", "CPI"]
		private static string[] ParseRestrictedKeys(string text)
		{
			var keys = new List<string>();
			if (!string.IsNullOrWhiteSpace(text))
				foreach (string part in text.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
					if (part.Trim().Length > 0)
						keys.Add(part.Trim());
			return keys.ToArray();
		}

		private bool CountryMatches(NewsEvent ev)
		{
			return string.IsNullOrEmpty(FilterCountry)
				|| string.Equals(ev.Country, FilterCountry.Trim(), StringComparison.OrdinalIgnoreCase);
		}

		// The old default list, before "!ADP" — saved charts carrying it are upgraded.
		private const string OldRestrictedDefault = "FOMC Statement; Federal Funds Rate; Non-Farm Employment Change; CPI";
		private const string RestrictedDefault = "FOMC Statement; Federal Funds Rate; Non-Farm Employment Change; CPI; !ADP";

		// On the no-trade list: the title contains one of the Restricted Events entries and none
		// of the "!" exclusions (e.g. "!ADP" keeps "ADP Non-Farm Employment Change" out), in the
		// Country Filter's country (USD when the filter is empty — your firm's list is US
		// releases). Matched regardless of ForexFactory's impact rating.
		private bool IsRestricted(NewsEvent ev)
		{
			string country = string.IsNullOrWhiteSpace(FilterCountry) ? "USD" : FilterCountry.Trim();
			if (!string.Equals(ev.Country, country, StringComparison.OrdinalIgnoreCase))
				return false;

			bool match = false;
			foreach (string key in restrictedKeys)
			{
				bool exclude = key.StartsWith("!", StringComparison.Ordinal);
				string text = exclude ? key.Substring(1).Trim() : key;
				if (text.Length == 0 || ev.Title.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0)
					continue;
				if (exclude)
					return false;
				match = true;
			}
			return match;
		}

		/// <summary>
		/// This chart's events, sorted by time: high-impact events for its country filter plus
		/// every restricted event, each flagged Restricted or not. Copies — safe to keep.
		/// </summary>
		private List<NewsEvent> GetEvents()
		{
			List<NewsEvent> source;
			lock (lockObj) { source = allEvents; }

			var result = new List<NewsEvent>();
			foreach (NewsEvent ev in source)
			{
				bool restricted = IsRestricted(ev);
				bool high = string.Equals(ev.Impact, "High", StringComparison.OrdinalIgnoreCase);
				if (!restricted && !(high && CountryMatches(ev)))
					continue;
				result.Add(new NewsEvent
				{
					Title      = ev.Title,
					Country    = ev.Country,
					Impact     = ev.Impact,
					TimeUtc    = ev.TimeUtc,
					Restricted = restricted
				});
			}

			// Test Event (settings): a fake restricted event to watch every stage.
			if (testEventUtc != DateTime.MinValue && testEventUtc.AddMinutes(30) > DateTime.UtcNow)
			{
				result.Add(new NewsEvent
				{
					Title      = TestEventTitle,
					Country    = FilterCountry ?? string.Empty,
					Impact     = "High",
					TimeUtc    = testEventUtc,
					Restricted = true
				});
				result.Sort((a, b) => a.TimeUtc.CompareTo(b.TimeUtc));
			}
			return result;
		}

		private static bool FetchInProgress
		{
			get { return System.Threading.Volatile.Read(ref fetchInProgress) != 0; }
		}

		#endregion

		#region ── UI timer ──

		// One tick a second on the chart's UI thread: keeps the calendar fresh and the
		// display current even when the market is quiet (rendering otherwise only happens
		// on ticks).
		private void StartUiTimer(ChartControl chartControl)
		{
			if (uiTimer != null)
				return;
			uiTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, chartControl.Dispatcher)
			{
				Interval = TimeSpan.FromSeconds(1)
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

		// The one chart that fetches: the first to ask, until it's removed or stops ticking for 10 s.
		private bool ClaimData()
		{
			lock (lockObj)
			{
				DateTime nowUtc = DateTime.UtcNow;
				if (dataOwner == null || dataOwner.State >= State.Terminated || (nowUtc - dataOwnerTickUtc).TotalSeconds > 10)
					dataOwner = this;
				if (!ReferenceEquals(dataOwner, this))
					return false;
				dataOwnerTickUtc = nowUtc;
				return true;
			}
		}

		// Sounds. Show Cards off: never. One Chart Only off: every chart. On: the first chart to
		// ask plays them until it's removed, then the next chart takes over.
		private bool ClaimCards()
		{
			lock (lockObj)
			{
				if (!ShowCards)
				{
					if (ReferenceEquals(cardOwner, this))
						cardOwner = null;
					return false;
				}
				if (!OneChartOnly)
					return true;
				if (cardOwner == null || cardOwner.State >= State.Terminated)
					cardOwner = this;
				return ReferenceEquals(cardOwner, this);
			}
		}

		private void OnUiTimerTick(object sender, EventArgs e)
		{
			if (State >= State.Terminated)
			{
				StopUiTimer();
				return;
			}
			try
			{
				// Only the data owner calls the API; the others read the shared calendar.
				if (ClaimData())
					EnsureFresh();

				// A title restricted on another chart: pick it up here too.
				int version;
				lock (lockObj) { version = restrictedVersion; }
				if (version != seenRestrictedVersion)
				{
					seenRestrictedVersion = version;
					RestrictedEvents = WithAddedRestricted(RestrictedEvents);
					restrictedKeys = ParseRestrictedKeys(RestrictedEvents);
				}

				// Cards and countdowns: every second, on every chart with Show Cards on.
				// Sounds: one chart only (see NoteStage).
				ClaimCards();
				if (cardHost != null)
					cardHost.Visibility = ShowCards ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
				if (ShowCards)
					UpdateCards();
			}
			catch (Exception ex)
			{
				Print("RedNewsLines: " + ex.Message);
			}
		}

		#endregion

		#region ── Market calendar: holidays, early closes, OpEx ──

		// A holiday or early close on one date (CME equity index futures conventions).
		private class SpecialHoursEvent
		{
			public DateTime	Date;			// local date
			public DateTime	CloseLocal;		// early-close time (local); unused for full closures
			public bool		FullClose;
			public string	Name;
		}

		/// <summary>Returns the date of the 3rd Friday in the given month.</summary>
		private static DateTime GetThirdFriday(int year, int month)
		{
			return NthWeekday(year, month, DayOfWeek.Friday, 3);
		}

		/// <summary>Anonymous Gregorian algorithm — Easter Sunday for a given year.</summary>
		private static DateTime EasterSunday(int year)
		{
			int a = year % 19, b = year / 100, c = year % 100;
			int d = b / 4, e = b % 4, f = (b + 8) / 25, g = (b - f + 1) / 3;
			int h = (19 * a + b - d - g + 15) % 30;
			int i = c / 4, k = c % 4;
			int l = (32 + 2 * e + 2 * i - h - k) % 7;
			int m = (a + 11 * h + 22 * l) / 451;
			int month = (h + l - 7 * m + 114) / 31;
			int day = ((h + l - 7 * m + 114) % 31) + 1;
			return new DateTime(year, month, day);
		}

		// nth weekday of a month (n = 1..5), or the last one (n = -1).
		private static DateTime NthWeekday(int year, int month, DayOfWeek day, int n)
		{
			if (n > 0)
			{
				var first = new DateTime(year, month, 1);
				int offset = ((int)day - (int)first.DayOfWeek + 7) % 7;
				return first.AddDays(offset + 7 * (n - 1));
			}
			var last = new DateTime(year, month, DateTime.DaysInMonth(year, month));
			int back = ((int)last.DayOfWeek - (int)day + 7) % 7;
			return last.AddDays(-back);
		}

		// Weekend holidays move to the observed weekday: Saturday → Friday, Sunday → Monday.
		private static DateTime Observed(DateTime d)
		{
			if (d.DayOfWeek == DayOfWeek.Saturday) return d.AddDays(-1);
			if (d.DayOfWeek == DayOfWeek.Sunday)   return d.AddDays(1);
			return d;
		}

		/// <summary>
		/// US holidays for CME equity index futures.
		///   Closed:              New Year's Day, Good Friday, Christmas.
		///   Early halt 12:00 CT: MLK, Presidents, Memorial, Juneteenth, Independence Day,
		///                        Labor Day, Thanksgiving.
		///   Early close 12:15 CT: July 3 (Mon–Thu), day after Thanksgiving, Christmas Eve (Mon–Thu).
		/// Weekend holidays use their observed weekday (New Year's on a Saturday is not observed
		/// on the Friday before). Exchange schedules can change — add exceptions in Custom Dates.
		/// </summary>
		private static bool TryGetHoliday(DateTime d, out string name, out bool fullClose, out TimeSpan closeCt)
		{
			name = null; fullClose = false; closeCt = new TimeSpan(12, 0, 0);
			d = d.Date;
			if (d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday)
				return false;
			int y = d.Year;

			var newYear = new DateTime(y, 1, 1);
			if (d == newYear || (newYear.DayOfWeek == DayOfWeek.Sunday && d == newYear.AddDays(1)))
			{ name = d == newYear ? "New Year's Day" : "New Year's Day (observed)"; fullClose = true; return true; }
			if (d == EasterSunday(y).AddDays(-2))
			{ name = "Good Friday"; fullClose = true; return true; }
			var christmas = new DateTime(y, 12, 25);
			if (d == Observed(christmas))
			{ name = d == christmas ? "Christmas" : "Christmas (observed)"; fullClose = true; return true; }

			if (d == NthWeekday(y, 1, DayOfWeek.Monday, 3))		{ name = "MLK Day"; return true; }
			if (d == NthWeekday(y, 2, DayOfWeek.Monday, 3))		{ name = "Presidents Day"; return true; }
			if (d == NthWeekday(y, 5, DayOfWeek.Monday, -1))	{ name = "Memorial Day"; return true; }
			var juneteenth = new DateTime(y, 6, 19);
			if (d == Observed(juneteenth))	{ name = d == juneteenth ? "Juneteenth" : "Juneteenth (observed)"; return true; }
			var july4 = new DateTime(y, 7, 4);
			if (d == Observed(july4))		{ name = d == july4 ? "Independence Day" : "Independence Day (observed)"; return true; }
			if (d == NthWeekday(y, 9, DayOfWeek.Monday, 1))		{ name = "Labor Day"; return true; }
			DateTime thanksgiving = NthWeekday(y, 11, DayOfWeek.Thursday, 4);
			if (d == thanksgiving)			{ name = "Thanksgiving"; return true; }

			closeCt = new TimeSpan(12, 15, 0);
			bool monToThu = d.DayOfWeek >= DayOfWeek.Monday && d.DayOfWeek <= DayOfWeek.Thursday;
			if (d == new DateTime(y, 7, 3) && monToThu)		{ name = "Independence Day eve"; return true; }
			if (d == thanksgiving.AddDays(1))				{ name = "Day after Thanksgiving"; return true; }
			if (d == new DateTime(y, 12, 24) && monToThu)	{ name = "Christmas Eve"; return true; }
			return false;
		}

		/// <summary>Converts a Central-Time-of-day on a given date to the machine's local time.</summary>
		private static DateTime CtToLocal(DateTime date, TimeSpan ctTime)
		{
			try
			{
				var ct = TimeZoneInfo.FindSystemTimeZoneById("Central Standard Time");
				var dtCt = DateTime.SpecifyKind(date.Date + ctTime, DateTimeKind.Unspecified);
				return TimeZoneInfo.ConvertTime(dtCt, ct, TimeZoneInfo.Local);
			}
			catch { return date.Date + ctTime; }
		}

		/// <summary>Built-in holidays plus Custom Dates, for local dates in [from, to).</summary>
		private List<SpecialHoursEvent> GetSpecialHours(DateTime from, DateTime to)
		{
			var list = new List<SpecialHoursEvent>();
			for (DateTime d = from.Date; d < to.Date; d = d.AddDays(1))
			{
				string name; bool fullClose; TimeSpan closeCt;
				if (!TryGetHoliday(d, out name, out fullClose, out closeCt))
					continue;
				list.Add(new SpecialHoursEvent
				{
					Date		= d,
					FullClose	= fullClose,
					Name		= name,
					CloseLocal	= fullClose ? d : CtToLocal(d, closeCt)
				});
			}

			foreach (SpecialHoursEvent sp in ParseCustomSpecialHours())
				if (sp.Date >= from.Date && sp.Date < to.Date)
					list.Add(sp);

			list.Sort((a, b) => a.Date.CompareTo(b.Date));
			return list;
		}

		/// <summary>
		/// Custom Dates: semicolon-separated. "yyyy-MM-dd HH:mm Label" = early close at that LOCAL
		/// time; "yyyy-MM-dd Label" = closed all day.
		/// </summary>
		private List<SpecialHoursEvent> ParseCustomSpecialHours()
		{
			var list = new List<SpecialHoursEvent>();
			if (string.IsNullOrWhiteSpace(CustomSpecialHours))
				return list;

			foreach (string raw in CustomSpecialHours.Split(';'))
			{
				string entry = raw.Trim();
				if (entry.Length == 0)
					continue;
				string[] parts = entry.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
				DateTime date;
				if (parts.Length == 0 || !DateTime.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
					continue;

				TimeSpan time = TimeSpan.Zero;
				bool hasTime = parts.Length > 1 && TimeSpan.TryParseExact(parts[1], new[] { @"h\:mm", @"hh\:mm" }, CultureInfo.InvariantCulture, out time);
				int labelStart = hasTime ? 2 : 1;
				string label = parts.Length > labelStart
					? string.Join(" ", parts, labelStart, parts.Length - labelStart)
					: (hasTime ? "Custom early close" : "Custom closure");

				list.Add(new SpecialHoursEvent
				{
					Date		= date.Date,
					FullClose	= !hasTime,
					Name		= label,
					CloseLocal	= hasTime ? date.Date + time : date.Date
				});
			}
			return list;
		}

		private static string SpecialText(SpecialHoursEvent sp)
		{
			return sp.FullClose
				? "Market closed  ·  " + sp.Name
				: "Early close " + sp.CloseLocal.ToString("h:mm tt", CultureInfo.InvariantCulture) + "  ·  " + sp.Name;
		}

		// Monthly OpEx (3rd Friday) dates within [from, to).
		private static List<DateTime> OpExDates(DateTime from, DateTime to)
		{
			var list = new List<DateTime>();
			for (int m = 0; m <= 1; m++)
			{
				DateTime month = from.Date.AddMonths(m);
				DateTime friday = GetThirdFriday(month.Year, month.Month);
				if (friday >= from.Date && friday < to.Date && !list.Contains(friday))
					list.Add(friday);
			}
			return list;
		}

		#endregion

		#region ── Cards (top-center) ──

		// Restricted events escalate as the "flat by" time (release − No-Trade Before) nears:
		//   HeadsUp (grey) → Warning (amber, mm:ss) → Final (red, flashes on each whole minute
		//   and every 15 s in the last minute) → NoTrade (solid red, the no-trade window) →
		//   Allowed (green, "trading allowed") → gone.
		// Other red news gets one calm grey card around its release — no flashing, no alarm.
		private enum CardStage { None, HeadsUp, Warning, Final, NoTrade, Allowed, Calm }

		private sealed class CardView
		{
			public Border		Root;
			public TextBlock	Title;
			public TextBlock	Status;
			public int			LastSecondsLeft = int.MaxValue;	// for the flash timing
		}

		private sealed class EventGroup
		{
			public DateTime		TimeUtc;
			public List<string>	Titles = new List<string>();
			public bool			Restricted;
		}

		private static SolidColorBrush FrozenArgb(byte a, byte r, byte g, byte b)
		{
			var brush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(a, r, g, b));
			brush.Freeze();
			return brush;
		}

		private static readonly SolidColorBrush CardBack		= FrozenArgb(0xEB, 0x17, 0x19, 0x1D);
		private static readonly SolidColorBrush CardFinalBack	= FrozenArgb(0xF0, 0x4A, 0x14, 0x16);
		private static readonly SolidColorBrush CardFlashBack	= FrozenArgb(0xFF, 0xE5, 0x48, 0x4D);
		private static readonly SolidColorBrush CardNoTradeBack	= FrozenArgb(0xF5, 0xB0, 0x1E, 0x24);
		private static readonly SolidColorBrush CardText		= FrozenArgb(0xFF, 0xF2, 0xF3, 0xF5);
		private static readonly SolidColorBrush CardSubText		= FrozenArgb(0xFF, 0xB4, 0xB9, 0xC2);
		private static readonly SolidColorBrush CardDimText		= FrozenArgb(0xFF, 0x86, 0x8C, 0x96);
		private static readonly SolidColorBrush AccentGrey		= FrozenArgb(0xFF, 0x8A, 0x8F, 0x98);
		private static readonly SolidColorBrush AccentCalm		= FrozenArgb(0xFF, 0x52, 0x58, 0x63);
		private static readonly SolidColorBrush AccentAmber		= FrozenArgb(0xFF, 0xE6, 0xA2, 0x3C);
		private static readonly SolidColorBrush AccentRed		= FrozenArgb(0xFF, 0xE5, 0x48, 0x4D);
		private static readonly SolidColorBrush AccentGreen		= FrozenArgb(0xFF, 0x3F, 0xB9, 0x50);
		private static readonly SolidColorBrush AccentWhite		= FrozenArgb(0xFF, 0xFF, 0xFF, 0xFF);
		private static readonly SolidColorBrush AccentGold		= FrozenArgb(0xFF, 0xD9, 0xB4, 0x4A);

		private Grid								cardHost;
		private StackPanel							cardStack;
		private Border								briefCard;
		private Border								statusCard;		// "calendar unavailable" warning
		private readonly Dictionary<DateTime, CardView> cardViews = new Dictionary<DateTime, CardView>();
		private bool								briefPending = true;	// show once data is in (chart load)
		private DateTime							briefUntilUtc = DateTime.MinValue;
		private DateTime							lastScheduledBriefDay = DateTime.MinValue;
		private DateTime							loadedUtc = DateTime.UtcNow;

		private const string CardHostTag = "RedNewsLines.Cards";

		// Card hosts of live instances (any chart). Anything else carrying CardHostTag is a
		// leftover from an instance that's gone, and is removed when a new one starts.
		private static readonly HashSet<UIElement> liveCardHosts = new HashSet<UIElement>();

		// The collection the host was added to — kept so removal never depends on the chart
		// still being attached during shutdown (v2.2.0 and earlier could leave a frozen card).
		private System.Collections.IList cardHostCollection;

		// UI thread.
		private void AddCardHost()
		{
			if (cardHost != null || ChartControl == null)
				return;
			var collection = UserControlCollection as System.Collections.IList;
			if (collection == null)
				return;

			// Sweep leftovers from removed instances on this chart.
			lock (lockObj)
			{
				for (int i = collection.Count - 1; i >= 0; i--)
				{
					var element = collection[i] as FrameworkElement;
					if (element != null && CardHostTag.Equals(element.Tag) && !liveCardHosts.Contains(element))
						collection.RemoveAt(i);
				}
			}

			cardStack = new StackPanel { Orientation = System.Windows.Controls.Orientation.Vertical };
			cardHost = new Grid
			{
				HorizontalAlignment	= HorizontalAlignment.Center,
				VerticalAlignment	= VerticalAlignment.Top,
				Margin				= new System.Windows.Thickness(0, Math.Max(0, CardTopOffset), 0, 0),
				Tag					= CardHostTag
			};
			cardHost.Children.Add(cardStack);
			collection.Add(cardHost);
			cardHostCollection = collection;
			lock (lockObj) { liveCardHosts.Add(cardHost); }
			loadedUtc = DateTime.UtcNow;
		}

		// UI thread.
		private void RemoveCardHost()
		{
			if (cardHost == null)
				return;
			lock (lockObj) { liveCardHosts.Remove(cardHost); }
			try
			{
				if (briefCard != null)
					briefCard.MouseLeftButtonUp -= OnBriefClicked;
				if (cardHostCollection != null)
					cardHostCollection.Remove(cardHost);
				else
					UserControlCollection.Remove(cardHost);
			}
			catch { }
			cardHostCollection = null;
			namePromptCard = null;
			cardHost = null;
			cardStack = null;
			briefCard = null;
			statusCard = null;
			cardViews.Clear();
		}

		// Called every second by the UI timer.
		private void UpdateCards()
		{
			if (cardStack == null)
				return;
			DateTime nowUtc = DateTime.UtcNow;
			List<NewsEvent> events = GetEvents();
			List<EventGroup> groups = BuildGroups(events);

			DateTime lastSuccess;
			lock (lockObj) { lastSuccess = lastSuccessUtc; }
			bool haveData = lastSuccess != DateTime.MinValue;

			UpdateStatusCard(haveData, lastSuccess, nowUtc);
			UpdateBrief(groups, nowUtc, haveData);
			UpdateNamePrompt(events, haveData);

			var live = new HashSet<DateTime>();
			foreach (EventGroup g in groups)
			{
				CardStage stage = StageFor(g, nowUtc);
				NoteStage(g, stage);	// sounds on stage changes
				if (stage == CardStage.None)
					continue;
				live.Add(g.TimeUtc);
				CardView view;
				if (!cardViews.TryGetValue(g.TimeUtc, out view))
				{
					view = CreateCardView();
					cardViews[g.TimeUtc] = view;
					cardStack.Children.Add(view.Root);
				}
				ApplyStage(view, g, stage, nowUtc);
			}

			// Early close today: a calm amber card for the last Heads-Up minutes before it.
			foreach (SpecialHoursEvent sp in TodaySpecialHours())
			{
				if (sp.FullClose)
					continue;
				DateTime closeUtc = sp.CloseLocal.ToUniversalTime();
				double minutesLeft = (closeUtc - nowUtc).TotalMinutes;
				if (minutesLeft <= 0 || minutesLeft > HeadsUpMinutes)
					continue;
				DateTime key = closeUtc.AddTicks(1);	// can't collide with a news card's minute
				live.Add(key);
				CardView view;
				if (!cardViews.TryGetValue(key, out view))
				{
					view = CreateCardView();
					cardViews[key] = view;
					cardStack.Children.Add(view.Root);
				}
				view.Root.BorderBrush = AccentAmber;
				view.Title.Text = sp.CloseLocal.ToString("h:mm tt", CultureInfo.InvariantCulture) + "    Early close  ·  " + sp.Name;
				view.Status.Foreground = minutesLeft <= WarningMinutes ? AccentAmber : CardSubText;
				view.Status.Text = "Market closes in " + (minutesLeft < 1 ? ClockText(closeUtc - nowUtc) : MinutesText(closeUtc - nowUtc));
			}

			foreach (DateTime key in new List<DateTime>(cardViews.Keys))
				if (!live.Contains(key))
				{
					cardStack.Children.Remove(cardViews[key].Root);
					cardViews.Remove(key);
				}

			KeepCardOrder();
		}

		// Top to bottom: calendar warning, brief, then the cards in time order (they're created
		// whenever each one's window opens, which isn't always time order).
		private void KeepCardOrder()
		{
			var desired = new List<UIElement>();
			if (statusCard != null)
				desired.Add(statusCard);
			if (briefCard != null)
				desired.Add(briefCard);
			if (namePromptCard != null)
				desired.Add(namePromptCard);
			var keys = new List<DateTime>(cardViews.Keys);
			keys.Sort();
			foreach (DateTime key in keys)
				desired.Add(cardViews[key].Root);

			bool same = desired.Count == cardStack.Children.Count;
			for (int i = 0; same && i < desired.Count; i++)
				same = ReferenceEquals(cardStack.Children[i], desired[i]);
			if (same)
				return;
			cardStack.Children.Clear();
			foreach (UIElement element in desired)
				cardStack.Children.Add(element);
		}

		// Today's holidays / early closes, computed once per day.
		private DateTime specialsDay = DateTime.MinValue;
		private List<SpecialHoursEvent> todaySpecials = new List<SpecialHoursEvent>();

		private List<SpecialHoursEvent> TodaySpecialHours()
		{
			if (!EnableSpecialHours)
				return new List<SpecialHoursEvent>();
			DateTime today = DateTime.Now.Date;
			if (specialsDay != today)
			{
				todaySpecials = GetSpecialHours(today, today.AddDays(1));
				specialsDay = today;
			}
			return todaySpecials;
		}

		// ── Sounds ──

		private readonly Dictionary<DateTime, CardStage> lastStages = new Dictionary<DateTime, CardStage>();

		// Restricted events only: a sound (and an entry in NinjaTrader's Alerts window) when
		// the countdown starts, at the flat-by time, and when trading is allowed again. Only on
		// a change seen live — loading the chart mid-window doesn't replay old alerts.
		private void NoteStage(EventGroup g, CardStage stage)
		{
			CardStage previous;
			bool seen = lastStages.TryGetValue(g.TimeUtc, out previous);
			lastStages[g.TimeUtc] = stage;
			if (!seen || previous == stage || !g.Restricted || !SoundEnabled || !ClaimCards())
				return;

			string titles  = string.Join(" · ", g.Titles);
			string flatBy  = g.TimeUtc.AddMinutes(-NoTradeBeforeMinutes).ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture);
			string allowed = g.TimeUtc.AddMinutes(NoTradeAfterMinutes).ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture);
			switch (stage)
			{
				case CardStage.Warning:
					FireNewsAlert("Warn", g, "Restricted news — get flat by " + flatBy + ": " + titles, SoundFile, false);
					break;
				case CardStage.NoTrade:
					FireNewsAlert("NoTrade", g, "NO TRADING until " + allowed + " — " + titles, SoundFile, false);
					break;
				case CardStage.Allowed:
					FireNewsAlert("Allowed", g, "Trading allowed — " + titles + " released", SoundFile, true);
					break;
			}
		}

		private void FireNewsAlert(string kind, EventGroup g, string message, string sound, bool allowed)
		{
			string id = "RedNews" + kind + g.TimeUtc.Ticks;
			string path = ResolveSoundPath(sound);
			System.Windows.Media.Brush back = allowed ? Brushes.DarkGreen : Brushes.DarkRed;

			// NinjaTrader only processes Alert() in real time. Disconnected (or still loading),
			// play the sound directly so the warning is never silent.
			if (State == State.Realtime)
			{
				try
				{
					// Alert() belongs on the data thread.
					TriggerCustomEvent(o => Alert(id, Priority.High, message, path, 0, back, Brushes.White), null);
					return;
				}
				catch { }
			}
			PlaySoundFile(path);
		}

		private static void PlaySoundFile(string path)
		{
			try
			{
				if (!string.IsNullOrEmpty(path) && File.Exists(path))
					new System.Media.SoundPlayer(path).Play();
			}
			catch { }
		}

		// The picked file (full path). A bare file name resolves to NinjaTrader's sounds folder.
		private static string ResolveSoundPath(string sound)
		{
			if (string.IsNullOrWhiteSpace(sound))
				return string.Empty;
			sound = sound.Trim();
			if (Path.IsPathRooted(sound))
				return sound;
			return Path.Combine(NinjaTrader.Core.Globals.InstallDir, "sounds", sound);
		}

		// Events released in the same minute share one card (e.g. CPI m/m + Core CPI m/m).
		private static List<EventGroup> BuildGroups(List<NewsEvent> events)
		{
			var byMinute = new Dictionary<DateTime, EventGroup>();
			var groups = new List<EventGroup>();
			foreach (NewsEvent ev in events)
			{
				DateTime t = ev.TimeUtc;
				DateTime key = new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, DateTimeKind.Utc);
				EventGroup g;
				if (!byMinute.TryGetValue(key, out g))
				{
					g = new EventGroup { TimeUtc = key };
					byMinute[key] = g;
					groups.Add(g);
				}
				if (!g.Titles.Contains(ev.Title))
					g.Titles.Add(ev.Title);
				if (ev.Restricted)
					g.Restricted = true;
			}
			groups.Sort((a, b) => a.TimeUtc.CompareTo(b.TimeUtc));
			return groups;
		}

		private CardStage StageFor(EventGroup g, DateTime nowUtc)
		{
			if (g.Restricted)
			{
				DateTime flatBy  = g.TimeUtc.AddMinutes(-NoTradeBeforeMinutes);
				DateTime allowed = g.TimeUtc.AddMinutes(NoTradeAfterMinutes);
				DateTime end     = g.TimeUtc.AddMinutes(Math.Max(NoTradeAfterMinutes, AfterCardMinutes));
				if (nowUtc >= end)		return CardStage.None;
				if (nowUtc >= allowed)	return CardStage.Allowed;
				if (nowUtc >= flatBy)	return CardStage.NoTrade;
				double toFlat = (flatBy - nowUtc).TotalMinutes;
				if (toFlat <= FinalMinutes)		return CardStage.Final;
				if (toFlat <= WarningMinutes)	return CardStage.Warning;
				if (toFlat <= HeadsUpMinutes)	return CardStage.HeadsUp;
				return CardStage.None;
			}

			if (!ShowOtherNews)
				return CardStage.None;
			double toRelease = (g.TimeUtc - nowUtc).TotalMinutes;
			return toRelease <= OtherNewsMinutes && toRelease > -OtherNewsAfterMinutes ? CardStage.Calm : CardStage.None;
		}

		private CardView CreateCardView()
		{
			var title = new TextBlock
			{
				FontSize	= Math.Max(8, CardFontSize),
				FontWeight	= FontWeights.SemiBold,
				Foreground	= CardText
			};
			var status = new TextBlock
			{
				FontSize	= Math.Max(8, CardFontSize - 1),
				Foreground	= CardSubText,
				Margin		= new System.Windows.Thickness(0, 2, 0, 0)
			};
			var content = new StackPanel();
			content.Children.Add(title);
			content.Children.Add(status);
			var root = new Border
			{
				Background			= CardBack,
				BorderBrush			= AccentGrey,
				BorderThickness		= new System.Windows.Thickness(4, 0, 0, 0),
				CornerRadius		= new CornerRadius(6),
				Padding				= new System.Windows.Thickness(10, 6, 14, 6),
				Margin				= new System.Windows.Thickness(0, 0, 0, 6),
				MinWidth			= 260,
				IsHitTestVisible	= false,	// never blocks clicks on the chart
				Child				= content
			};
			return new CardView { Root = root, Title = title, Status = status };
		}

		private void ApplyStage(CardView view, EventGroup g, CardStage stage, DateTime nowUtc)
		{
			DateTime flatByUtc   = g.TimeUtc.AddMinutes(-NoTradeBeforeMinutes);
			DateTime allowedUtc  = g.TimeUtc.AddMinutes(NoTradeAfterMinutes);
			string flatBy        = flatByUtc.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture);
			string titles        = string.Join("  ·  ", g.Titles);

			view.Title.Text       = g.TimeUtc.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture) + "    " + titles;
			view.Title.Foreground = CardText;
			view.Status.Foreground = CardSubText;
			view.Status.FontWeight = FontWeights.Normal;
			view.Root.Background  = CardBack;
			view.Root.Opacity     = 1.0;

			switch (stage)
			{
				case CardStage.HeadsUp:
					view.Root.BorderBrush = AccentGrey;
					view.Status.Text = "Restricted  ·  flat by " + flatBy + "  ·  in " + MinutesText(flatByUtc - nowUtc);
					break;

				case CardStage.Warning:
					view.Root.BorderBrush = AccentAmber;
					view.Status.Foreground = AccentAmber;
					view.Status.Text = "Restricted  ·  flat by " + flatBy + "  ·  " + ClockText(flatByUtc - nowUtc);
					break;

				case CardStage.Final:
				{
					int secondsLeft = (int)Math.Ceiling((flatByUtc - nowUtc).TotalSeconds);
					bool flash = ShouldFlash(view.LastSecondsLeft, secondsLeft);
					view.LastSecondsLeft = secondsLeft;
					view.Root.BorderBrush = AccentRed;
					view.Root.Background = flash ? CardFlashBack : CardFinalBack;
					view.Status.Foreground = CardText;
					view.Status.Text = "GET FLAT by " + flatBy + "  ·  " + ClockText(flatByUtc - nowUtc);
					break;
				}

				case CardStage.NoTrade:
					view.Root.BorderBrush = AccentWhite;
					view.Root.Background = CardNoTradeBack;
					view.Status.Foreground = CardText;
					view.Status.FontWeight = FontWeights.Bold;
					view.Status.Text = "NO TRADING  ·  " + ClockText(allowedUtc - nowUtc) + " left";
					break;

				case CardStage.Allowed:
					view.Root.BorderBrush = AccentGreen;
					view.Status.Foreground = AccentGreen;
					view.Status.Text = "Trading allowed  ·  released " + AgoText(nowUtc - g.TimeUtc);
					break;

				case CardStage.Calm:
					view.Root.BorderBrush = AccentCalm;
					view.Root.Opacity = 0.9;
					view.Title.Foreground = CardSubText;
					view.Status.Foreground = CardDimText;
					view.Status.Text = g.TimeUtc > nowUtc
						? "Red news  ·  in " + (g.TimeUtc - nowUtc < TimeSpan.FromMinutes(1) ? ClockText(g.TimeUtc - nowUtc) : MinutesText(g.TimeUtc - nowUtc))
						: "Red news  ·  released " + AgoText(nowUtc - g.TimeUtc);
					break;
			}
		}

		// Flash when the countdown passes a whole minute (3:00, 2:00, 1:00) or, in the last
		// minute, every 15 s — and once on entering the final stage. Checks every second it
		// skipped, so a late timer tick can't miss one.
		private static bool ShouldFlash(int lastSecondsLeft, int secondsLeft)
		{
			if (lastSecondsLeft == int.MaxValue)
				return true;
			for (int s = secondsLeft; s < lastSecondsLeft; s++)
				if (s > 0 && (s % 60 == 0 || (s <= 60 && s % 15 == 0)))
					return true;
			return false;
		}

		// "14:32"
		private static string ClockText(TimeSpan span)
		{
			int s = Math.Max(0, (int)Math.Ceiling(span.TotalSeconds));
			return (s / 60) + ":" + (s % 60).ToString("00", CultureInfo.InvariantCulture);
		}

		// "59 min"
		private static string MinutesText(TimeSpan span)
		{
			int m = Math.Max(1, (int)Math.Ceiling(span.TotalMinutes));
			return m + " min";
		}

		// "2 min ago" / "just now"
		private static string AgoText(TimeSpan span)
		{
			int m = (int)Math.Floor(span.TotalMinutes);
			return m < 1 ? "just now" : m + " min ago";
		}

		#endregion

		#region ── New red-news names ──

		// A red (high-impact) event in your restricted country whose title has never been seen
		// gets a one-time question: is it one of your restricted events? Yes adds the title to
		// Restricted Events; either answer remembers it. Catches a ForexFactory rename (e.g. if
		// "CPI m/m" were ever renamed) the first time it appears — without guessing.
		// Files: Documents\NinjaTrader 8\RedNewsLines\known_titles.txt, restricted_added.txt.
		private static readonly HashSet<string> knownTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		private static bool knownTitlesLoaded;
		private static bool knownTitlesSeedPending;	// first run: learn the current week's titles silently
		private Border namePromptCard;

		private const string TestEventTitle = "TEST restricted event";

		// ForexFactory's regular US red events, known from the start so they don't prompt.
		private static readonly string[] SeedTitles =
		{
			"CPI m/m", "CPI y/y", "Core CPI m/m", "Non-Farm Employment Change", "Unemployment Rate",
			"Average Hourly Earnings m/m", "FOMC Statement", "Federal Funds Rate", "FOMC Press Conference",
			"FOMC Economic Projections", "FOMC Meeting Minutes", "Fed Chair Powell Speaks",
			"Advance GDP q/q", "Prelim GDP q/q", "Final GDP q/q", "Core PCE Price Index m/m",
			"PPI m/m", "Core PPI m/m", "Retail Sales m/m", "Core Retail Sales m/m",
			"ISM Manufacturing PMI", "ISM Services PMI", "JOLTS Job Openings", "Unemployment Claims",
			"CB Consumer Confidence", "Prelim UoM Consumer Sentiment", "ADP Non-Farm Employment Change"
		};

		private static string DataDir()
		{
			return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NinjaTrader 8", "RedNewsLines");
		}

		private static string KnownTitlesPath()		{ return Path.Combine(DataDir(), "known_titles.txt"); }
		private static string AddedRestrictedPath()	{ return Path.Combine(DataDir(), "restricted_added.txt"); }

		// Caller holds lockObj.
		private static void EnsureKnownTitlesLoaded()
		{
			if (knownTitlesLoaded)
				return;
			knownTitlesLoaded = true;
			foreach (string title in SeedTitles)
				knownTitles.Add(title);
			try
			{
				string path = KnownTitlesPath();
				if (File.Exists(path))
				{
					foreach (string line in File.ReadAllLines(path))
						if (line.Trim().Length > 0)
							knownTitles.Add(line.Trim());
				}
				else
					knownTitlesSeedPending = true;
			}
			catch { }
		}

		// Caller holds lockObj.
		private static void SaveKnownTitles()
		{
			try
			{
				Directory.CreateDirectory(DataDir());
				var list = new List<string>(knownTitles);
				list.Sort(StringComparer.OrdinalIgnoreCase);
				File.WriteAllLines(KnownTitlesPath(), list);
			}
			catch { }
		}

		private string RestrictedCountry
		{
			get { return string.IsNullOrWhiteSpace(FilterCountry) ? "USD" : FilterCountry.Trim(); }
		}

		private bool IsRedInRestrictedCountry(NewsEvent ev)
		{
			return string.Equals(ev.Impact, "High", StringComparison.OrdinalIgnoreCase)
				&& string.Equals(ev.Country, RestrictedCountry, StringComparison.OrdinalIgnoreCase);
		}

		// Every second (owning chart): ask about the first unknown red title, one at a time.
		private void UpdateNamePrompt(List<NewsEvent> events, bool haveData)
		{
			// Answered on another chart: close it here too
			if (namePromptCard != null && namePromptTitle != null)
			{
				bool answered;
				lock (lockObj) { answered = knownTitles.Contains(namePromptTitle); }
				if (answered && cardStack != null)
				{
					cardStack.Children.Remove(namePromptCard);
					namePromptCard = null;
					namePromptTitle = null;
				}
			}
			if (namePromptCard != null || cardStack == null || !haveData)
				return;

			NewsEvent candidate = null;
			lock (lockObj)
			{
				EnsureKnownTitlesLoaded();
				if (knownTitlesSeedPending)
				{
					foreach (NewsEvent ev in events)
						if (IsRedInRestrictedCountry(ev))
							knownTitles.Add(ev.Title);
					knownTitlesSeedPending = false;
					SaveKnownTitles();
					return;
				}
				foreach (NewsEvent ev in events)
					if (IsRedInRestrictedCountry(ev) && !ev.Restricted && ev.Title != TestEventTitle && !knownTitles.Contains(ev.Title))
					{
						candidate = ev;
						break;
					}
			}
			if (candidate != null)
				ShowNamePrompt(candidate);
		}

		private void ShowNamePrompt(NewsEvent ev)
		{
			DateTime local = ev.TimeUtc.ToLocalTime();
			string title = ev.Title;
			namePromptTitle = title;

			var content = new StackPanel();
			content.Children.Add(new TextBlock
			{
				Text		= "NEW RED NEWS NAME",
				FontSize	= Math.Max(8, CardFontSize - 3),
				FontWeight	= FontWeights.Bold,
				Foreground	= AccentAmber,
				Margin		= new System.Windows.Thickness(0, 0, 0, 4)
			});
			content.Children.Add(BriefLine(local.ToString("ddd M/d  h:mm tt", CultureInfo.InvariantCulture) + "    " + title, CardText, false, true));
			content.Children.Add(BriefLine("ForexFactory hasn't shown this title before. Is it one of your restricted (no-trade) events?", CardSubText, false));

			var yes = PromptButton("Yes — restrict it", AccentRed);
			var no = PromptButton("No", AccentGrey);
			yes.Click += (s, e) => AnswerNamePrompt(title, true);
			no.Click += (s, e) => AnswerNamePrompt(title, false);
			var buttons = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new System.Windows.Thickness(0, 6, 0, 0) };
			buttons.Children.Add(yes);
			buttons.Children.Add(no);
			content.Children.Add(buttons);

			namePromptCard = new Border
			{
				Background		= CardBack,
				BorderBrush		= AccentAmber,
				BorderThickness	= new System.Windows.Thickness(4, 0, 0, 0),
				CornerRadius	= new CornerRadius(6),
				Padding			= new System.Windows.Thickness(12, 8, 16, 8),
				Margin			= new System.Windows.Thickness(0, 0, 0, 6),
				MinWidth		= 260,
				MaxWidth		= 560,
				Child			= content
			};
			cardStack.Children.Add(namePromptCard);
		}

		private Button PromptButton(string text, System.Windows.Media.Brush accent)
		{
			return new Button
			{
				Content			= text,
				FontSize		= Math.Max(8, CardFontSize - 1),
				Padding			= new System.Windows.Thickness(10, 3, 10, 3),
				Margin			= new System.Windows.Thickness(0, 0, 8, 0),
				Background		= CardBack,
				Foreground		= CardText,
				BorderBrush		= accent,
				BorderThickness	= new System.Windows.Thickness(1),
				Cursor			= Cursors.Hand,
				Focusable		= false
			};
		}

		private void AnswerNamePrompt(string title, bool restrict)
		{
			lock (lockObj)
			{
				knownTitles.Add(title);
				SaveKnownTitles();
			}
			if (restrict)
				AddRestrictedTitle(title);
			if (namePromptCard != null && cardStack != null)
				cardStack.Children.Remove(namePromptCard);
			namePromptCard = null;
			namePromptTitle = null;
		}

		// Adds a title to Restricted Events (shown in the settings and saved with the workspace)
		// and to restricted_added.txt, so it survives even if the workspace isn't saved.
		private void AddRestrictedTitle(string title)
		{
			string clean = title.Replace(";", " ").Replace(",", " ").Trim();
			if (clean.Length == 0)
				return;
			RestrictedEvents = MergeRestricted(RestrictedEvents, clean);
			restrictedKeys = ParseRestrictedKeys(RestrictedEvents);
			try
			{
				Directory.CreateDirectory(DataDir());
				File.AppendAllText(AddedRestrictedPath(), clean + Environment.NewLine);
			}
			catch { }
			lock (lockObj)
			{
				restrictedVersion++;	// the other charts merge it on their next tick
				seenRestrictedVersion = restrictedVersion;
			}
		}

		// "a; b" + "c" -> "a; b; c" (unchanged when already listed).
		private static string MergeRestricted(string list, string title)
		{
			foreach (string key in ParseRestrictedKeys(list))
				if (string.Equals(key, title, StringComparison.OrdinalIgnoreCase))
					return list;
			string current = (list ?? string.Empty).Trim().TrimEnd(';').Trim();
			return current.Length == 0 ? title : current + "; " + title;
		}

		// Titles you restricted from the prompt, merged into Restricted Events at load.
		private string WithAddedRestricted(string list)
		{
			try
			{
				string path = AddedRestrictedPath();
				if (File.Exists(path))
					foreach (string line in File.ReadAllLines(path))
						if (line.Trim().Length > 0)
							list = MergeRestricted(list, line.Trim());
			}
			catch { }
			return list;
		}

		#endregion

		#region ── Morning brief ──

		// Shown when the chart loads (once the calendar is in) and every day at Brief Time.
		// Lists the restricted events still ahead this week (Monday shows all; later days show
		// what's left), today's first. Short when there's nothing restricted today.
		private void UpdateBrief(List<EventGroup> groups, DateTime nowUtc, bool haveData)
		{
			DateTime nowLocal = DateTime.Now;
			TimeSpan briefAt;
			if (ShowBrief && lastScheduledBriefDay != nowLocal.Date && TryParseTimeOfDay(BriefTime, out briefAt) && nowLocal.TimeOfDay >= briefAt)
			{
				lastScheduledBriefDay = nowLocal.Date;
				briefPending = true;
			}

			if (briefPending && ShowBrief && haveData)
			{
				briefPending = false;
				ShowBriefCard(groups, nowUtc);
			}

			if (briefCard != null && nowUtc >= briefUntilUtc)
				RemoveBrief();

			// Dismissed on another chart since this one showed it
			DateTime dismissed;
			lock (lockObj) { dismissed = briefDismissedUtc; }
			if (briefCard != null && dismissed > briefShownUtc)
				RemoveBrief();
		}

		private void ShowBriefCard(List<EventGroup> groups, DateTime nowUtc)
		{
			RemoveBrief();

			DateTime nowLocal = DateTime.Now;
			DateTime today = nowLocal.Date;
			DateTime weekEnd = WeekStartSunday(nowLocal).AddDays(7);

			var ahead = new List<EventGroup>();		// restricted, not over yet, this week
			var otherToday = new List<EventGroup>();
			foreach (EventGroup g in groups)
			{
				DateTime local = g.TimeUtc.ToLocalTime();
				if (local >= weekEnd)
					continue;
				if (g.Restricted)
				{
					if (g.TimeUtc.AddMinutes(NoTradeAfterMinutes) > nowUtc)
						ahead.Add(g);
				}
				else if (local.Date == today && g.TimeUtc > nowUtc)
					otherToday.Add(g);
			}
			bool restrictedToday = ahead.Exists(g => g.TimeUtc.ToLocalTime().Date == today);
			bool marketToday = false;	// holiday / early close / OpEx today (set below)

			var content = new StackPanel();
			content.Children.Add(new TextBlock
			{
				Text		= "RESTRICTED NEWS",
				FontSize	= Math.Max(8, CardFontSize - 3),
				FontWeight	= FontWeights.Bold,
				Foreground	= CardDimText,
				Margin		= new System.Windows.Thickness(0, 0, 0, 4)
			});

			if (ahead.Count == 0)
				content.Children.Add(BriefLine("No restricted news this week", CardText, false));
			else
			{
				if (!restrictedToday)
					content.Children.Add(BriefLine("No restricted news today", CardText, true));
				foreach (EventGroup g in ahead)
				{
					DateTime local = g.TimeUtc.ToLocalTime();
					bool isToday = local.Date == today;
					string line = DayText(local.Date, today) + "    " + local.ToString("h:mm tt", CultureInfo.InvariantCulture) + "    " + string.Join("  ·  ", g.Titles);
					content.Children.Add(BriefLine(line, isToday ? CardText : CardSubText, false, isToday));
				}
			}

			// Market hours (holidays / early closes) and monthly OpEx for the rest of the week.
			List<SpecialHoursEvent> specials = EnableSpecialHours ? GetSpecialHours(today, weekEnd) : new List<SpecialHoursEvent>();
			List<DateTime> opExDays = EnableOpEx ? OpExDates(today, weekEnd) : new List<DateTime>();
			marketToday = specials.Exists(sp => sp.Date == today) || opExDays.Contains(today);
			if (specials.Count > 0 || opExDays.Count > 0)
			{
				var spacer = BriefLine(string.Empty, CardDimText, false);
				spacer.FontSize = 4;
				content.Children.Add(spacer);
				foreach (SpecialHoursEvent sp in specials)
				{
					bool isToday = sp.Date == today;
					content.Children.Add(BriefLine(DayText(sp.Date, today) + "    " + SpecialText(sp), AccentAmber, false, isToday));
				}
				string opExText = string.IsNullOrWhiteSpace(OpExLabel) ? "Monthly OpEx" : OpExLabel.Trim();
				foreach (DateTime d in opExDays)
					content.Children.Add(BriefLine(DayText(d, today) + "    " + opExText, AccentGold, false, d == today));
			}

			if (ShowOtherNews && otherToday.Count > 0)
			{
				var parts = new List<string>();
				foreach (EventGroup g in otherToday)
					parts.Add(g.TimeUtc.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture) + " " + string.Join(", ", g.Titles));
				var other = BriefLine("Other red news today:  " + string.Join("   ·   ", parts), CardDimText, false);
				other.Margin = new System.Windows.Thickness(0, 6, 0, 0);
				other.FontSize = Math.Max(8, CardFontSize - 2);
				content.Children.Add(other);
			}

			content.Children.Add(new TextBlock
			{
				Text		= "click to dismiss",
				FontSize	= Math.Max(7, CardFontSize - 4),
				Foreground	= CardDimText,
				Opacity		= 0.7,
				Margin		= new System.Windows.Thickness(0, 6, 0, 0)
			});

			briefCard = new Border
			{
				Background		= CardBack,
				BorderBrush		= restrictedToday ? AccentRed : AccentGrey,
				BorderThickness	= new System.Windows.Thickness(4, 0, 0, 0),
				CornerRadius	= new CornerRadius(6),
				Padding			= new System.Windows.Thickness(12, 8, 16, 8),
				Margin			= new System.Windows.Thickness(0, 0, 0, 6),
				MinWidth		= 260,
				Cursor			= Cursors.Hand,
				Child			= content
			};
			briefCard.MouseLeftButtonUp += OnBriefClicked;
			cardStack.Children.Insert(statusCard != null ? 1 : 0, briefCard);
			briefShownUtc = nowUtc;

			// Nothing restricted (or unusual) today: a short look is enough.
			briefUntilUtc = nowUtc.AddSeconds(restrictedToday || marketToday ? Math.Max(10, BriefMinutes * 60) : Math.Max(5, BriefEmptySeconds));
		}

		private static string DayText(DateTime date, DateTime today)
		{
			return date.Date == today ? "TODAY" : date.ToString("ddd M/d", CultureInfo.InvariantCulture);
		}

		private TextBlock BriefLine(string text, System.Windows.Media.Brush color, bool italic, bool bold = false)
		{
			return new TextBlock
			{
				Text		= text,
				FontSize	= Math.Max(8, CardFontSize - 1),
				Foreground	= color,
				FontStyle	= italic ? FontStyles.Italic : FontStyles.Normal,
				FontWeight	= bold ? FontWeights.SemiBold : FontWeights.Normal,
				Margin		= new System.Windows.Thickness(0, 1, 0, 1)
			};
		}

		private void OnBriefClicked(object sender, MouseButtonEventArgs e)
		{
			lock (lockObj) { briefDismissedUtc = DateTime.UtcNow; }	// every chart's brief goes
			RemoveBrief();
			e.Handled = true;
		}

		private void RemoveBrief()
		{
			if (briefCard == null)
				return;
			briefCard.MouseLeftButtonUp -= OnBriefClicked;
			if (cardStack != null)
				cardStack.Children.Remove(briefCard);
			briefCard = null;
		}

		// "7:00" / "07:00" / "13:30"
		private static bool TryParseTimeOfDay(string text, out TimeSpan time)
		{
			time = TimeSpan.Zero;
			if (string.IsNullOrWhiteSpace(text))
				return false;
			return TimeSpan.TryParseExact(text.Trim(), new[] { @"h\:mm", @"hh\:mm" }, CultureInfo.InvariantCulture, out time)
				&& time >= TimeSpan.Zero && time < TimeSpan.FromDays(1);
		}

		// Never fail silently — this indicator guards a no-trade rule. Shows an amber card when
		// the calendar hasn't loaded within 2 minutes, or hasn't refreshed in a long time.
		private void UpdateStatusCard(bool haveData, DateTime lastSuccess, DateTime nowUtc)
		{
			string message = null;
			if (!haveData && (nowUtc - loadedUtc).TotalMinutes >= 2)
				message = "News calendar unavailable — retrying. Check your internet connection.";
			else if (haveData && (nowUtc - lastSuccess).TotalMinutes >= Math.Max(90, 3 * RefreshMinutes))
				message = "News calendar out of date (last updated " + lastSuccess.ToLocalTime().ToString("ddd h:mm tt", CultureInfo.InvariantCulture) + ") — retrying.";

			if (message == null)
			{
				if (statusCard != null)
				{
					cardStack.Children.Remove(statusCard);
					statusCard = null;
				}
				return;
			}

			if (statusCard == null)
			{
				statusCard = new Border
				{
					Background			= CardBack,
					BorderBrush			= AccentAmber,
					BorderThickness		= new System.Windows.Thickness(4, 0, 0, 0),
					CornerRadius		= new CornerRadius(6),
					Padding				= new System.Windows.Thickness(10, 6, 14, 6),
					Margin				= new System.Windows.Thickness(0, 0, 0, 6),
					IsHitTestVisible	= false,
					Child				= new TextBlock { FontSize = Math.Max(8, CardFontSize - 1), Foreground = AccentAmber }
				};
				cardStack.Children.Insert(0, statusCard);
			}
			((TextBlock)statusCard.Child).Text = message;
		}

		#endregion


		#region ── Properties ──

		[NinjaScriptProperty]
		[Display(Name = "Country Filter", Description = "Filter events by country code (e.g. USD, EUR, GBP). Leave empty for all.", Order = 1, GroupName = "1. Filter")]
		public string FilterCountry { get; set; }

		[NinjaScriptProperty]
		[Range(1, 1440)]
		[Display(Name = "Refresh (minutes)", Description = "How often to re-fetch the calendar data.", Order = 2, GroupName = "1. Filter")]
		public int RefreshMinutes { get; set; }

		[Display(Name = "Restricted Events", Description = "Your prop firm's no-trade events. Semicolon-separated; an event is restricted when its ForexFactory title contains any entry (whatever its impact rating) and none of the \"!\" exclusions — e.g. \"!ADP\" keeps ADP Non-Farm Employment Change out. Add \"FOMC Press Conference\" if your firm restricts it. Country: the Country Filter (USD when empty).", Order = 3, GroupName = "1. Filter")]
		public string RestrictedEvents { get; set; }

		// ── Display & sound ──

		[Display(Name = "Show Cards", Description = "Show the cards on this chart (every chart with the indicator can show them; only one fetches the news). Turn off on charts that shouldn't show news.", Order = 1, GroupName = "2. Display & Sound")]
		public bool ShowCards { get; set; }

		[Display(Name = "Sounds On One Chart Only", Description = "Cards show on every chart; only one chart plays the sounds and Alerts (the first one loaded; another takes over if it's removed), so alarms never double up. Off = every chart with Show Cards on plays them.", Order = 2, GroupName = "2. Display & Sound")]
		public bool OneChartOnly { get; set; }

		[Display(Name = "Sound", Description = "Restricted events only: a sound plus an entry in NinjaTrader's Alerts window when the countdown starts, at the flat-by time, and when trading is allowed again.", Order = 3, GroupName = "2. Display & Sound")]
		public bool SoundEnabled { get; set; }

		[PropertyEditor("NinjaTrader.Gui.Tools.FilePathPicker", Filter = "WAV sound (*.wav)|*.wav")]
		[Display(Name = "Sound File", Description = "One .wav for all three alerts (countdown starts, flat-by, trading allowed) — click … to browse. Turn Sound off for silence.", Order = 4, GroupName = "2. Display & Sound")]
		public string SoundFile { get; set; }

		// Retired with the bottom labels (v2.2.0). Kept hidden only because they are part of
		// NinjaTrader's generated method signature.
		[NinjaScriptProperty][Browsable(false)]
		public int TextFontSize { get; set; }

		[NinjaScriptProperty][Browsable(false)]
		public int BottomLabelYOffset { get; set; }

		// ── Cards / morning brief ──

		[Display(Name = "Show Morning Brief", Description = "When the chart loads and every day at Brief Time: the restricted events still ahead this week (Monday shows all, later days what's left), today's first.", Order = 1, GroupName = "3. Cards")]
		public bool ShowBrief { get; set; }

		[Display(Name = "Brief Time", Description = "Local time for the daily brief, e.g. 7:00 or 13:30 (it also shows whenever the chart loads).", Order = 2, GroupName = "3. Cards")]
		public string BriefTime { get; set; }

		[Range(1, 60)]
		[Display(Name = "Brief Minutes", Description = "How long the brief stays up when there is restricted news today.", Order = 3, GroupName = "3. Cards")]
		public int BriefMinutes { get; set; }

		[Range(5, 600)]
		[Display(Name = "Brief Seconds (nothing today)", Description = "How long the brief stays up when there is no restricted news today.", Order = 4, GroupName = "3. Cards")]
		public int BriefEmptySeconds { get; set; }

		[Range(1, 600)]
		[Display(Name = "Heads-Up (min)", Description = "Restricted events: grey card this many minutes before the flat-by time.", Order = 5, GroupName = "3. Cards")]
		public int HeadsUpMinutes { get; set; }

		[Range(1, 240)]
		[Display(Name = "Warning (min)", Description = "Restricted events: amber card with a live countdown this many minutes before the flat-by time.", Order = 6, GroupName = "3. Cards")]
		public int WarningMinutes { get; set; }

		[Range(1, 60)]
		[Display(Name = "Final (min)", Description = "Restricted events: red card, flashing each minute and every 15 s in the last minute, this many minutes before the flat-by time.", Order = 7, GroupName = "3. Cards")]
		public int FinalMinutes { get; set; }

		[Range(0, 30)]
		[Display(Name = "No-Trade Before (min)", Description = "Your firm's rule: no trading from this many minutes before the release (the flat-by time).", Order = 8, GroupName = "3. Cards")]
		public int NoTradeBeforeMinutes { get; set; }

		[Range(0, 30)]
		[Display(Name = "No-Trade After (min)", Description = "Your firm's rule: no trading until this many minutes after the release.", Order = 9, GroupName = "3. Cards")]
		public int NoTradeAfterMinutes { get; set; }

		[Range(0, 60)]
		[Display(Name = "After-Release Card (min)", Description = "Keep the green \"trading allowed\" card until this many minutes after the release.", Order = 10, GroupName = "3. Cards")]
		public int AfterCardMinutes { get; set; }

		[Display(Name = "Show Other Red News", Description = "A calm grey card (no flashing, no sound) around other high-impact releases, and a line in the brief.", Order = 11, GroupName = "3. Cards")]
		public bool ShowOtherNews { get; set; }

		[Range(1, 240)]
		[Display(Name = "Other News Before (min)", Order = 12, GroupName = "3. Cards")]
		public int OtherNewsMinutes { get; set; }

		[Range(0, 60)]
		[Display(Name = "Other News After (min)", Order = 13, GroupName = "3. Cards")]
		public int OtherNewsAfterMinutes { get; set; }

		[Range(8, 30)]
		[Display(Name = "Card Font Size", Order = 14, GroupName = "3. Cards")]
		public int CardFontSize { get; set; }

		[Range(0, 500)]
		[Display(Name = "Card Top Offset (px)", Description = "Distance of the cards from the top of the chart.", Order = 15, GroupName = "3. Cards")]
		public int CardTopOffset { get; set; }

		// Retired with the old news panel (v2.0.0 Phase 2). Kept hidden only because they are
		// part of NinjaTrader's generated method signature.
		[NinjaScriptProperty][Browsable(false)]
		public bool ShowPanel { get; set; }

		[NinjaScriptProperty][Browsable(false)]
		public int PanelFontSize { get; set; }

		[NinjaScriptProperty][Browsable(false)]
		public double PanelPositionX { get; set; }

		[NinjaScriptProperty][Browsable(false)]
		public double PanelPositionY { get; set; }

		// ── Options Expiration ──

		[NinjaScriptProperty]
		[Display(Name = "Show Monthly OpEx", Description = "List monthly options expiration (3rd Friday) in the morning brief that week.", Order = 1, GroupName = "4. Options Expiration")]
		public bool EnableOpEx { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "OpEx Text", Description = "How OpEx reads in the brief.", Order = 2, GroupName = "4. Options Expiration")]
		public string OpExLabel { get; set; }

		// ── Holidays / Early Closes ──

		[Display(Name = "Show Holidays / Early Closes", Description = "List this week's holidays and early closes (CME equity index futures) in the morning brief, plus an amber card before an early close.", Order = 1, GroupName = "5. Holidays / Early Close")]
		public bool EnableSpecialHours { get; set; }

		[Display(Name = "Custom Dates", Description = "Extra closures, semicolon-separated. \"2026-11-27 12:15 CPU maintenance\" = early close at that local time; \"2026-12-25 Christmas\" = closed all day.", Order = 2, GroupName = "5. Holidays / Early Close")]
		public string CustomSpecialHours { get; set; }

		// ── Testing ──

		[Range(0, 600)]
		[Display(Name = "Test Event In (min)", Description = "Adds a fake restricted event this many minutes after you click OK, so you can watch every stage and hear the sounds. Set back to 0 afterwards. 0 = off.", Order = 1, GroupName = "6. Testing")]
		public int TestEventMinutes { get; set; }

		#endregion
	}

}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.RedNewsLines[] cacheRedNewsLines;
		public Evan.RedNewsLines RedNewsLines(string filterCountry, int refreshMinutes, int textFontSize, int bottomLabelYOffset, bool showPanel, int panelFontSize, double panelPositionX, double panelPositionY, bool enableOpEx, string opExLabel)
		{
			return RedNewsLines(Input, filterCountry, refreshMinutes, textFontSize, bottomLabelYOffset, showPanel, panelFontSize, panelPositionX, panelPositionY, enableOpEx, opExLabel);
		}

		public Evan.RedNewsLines RedNewsLines(ISeries<double> input, string filterCountry, int refreshMinutes, int textFontSize, int bottomLabelYOffset, bool showPanel, int panelFontSize, double panelPositionX, double panelPositionY, bool enableOpEx, string opExLabel)
		{
			if (cacheRedNewsLines != null)
				for (int idx = 0; idx < cacheRedNewsLines.Length; idx++)
					if (cacheRedNewsLines[idx] != null && cacheRedNewsLines[idx].FilterCountry == filterCountry && cacheRedNewsLines[idx].RefreshMinutes == refreshMinutes && cacheRedNewsLines[idx].TextFontSize == textFontSize && cacheRedNewsLines[idx].BottomLabelYOffset == bottomLabelYOffset && cacheRedNewsLines[idx].ShowPanel == showPanel && cacheRedNewsLines[idx].PanelFontSize == panelFontSize && cacheRedNewsLines[idx].PanelPositionX == panelPositionX && cacheRedNewsLines[idx].PanelPositionY == panelPositionY && cacheRedNewsLines[idx].EnableOpEx == enableOpEx && cacheRedNewsLines[idx].OpExLabel == opExLabel && cacheRedNewsLines[idx].EqualsInput(input))
						return cacheRedNewsLines[idx];
			return CacheIndicator<Evan.RedNewsLines>(new Evan.RedNewsLines(){ FilterCountry = filterCountry, RefreshMinutes = refreshMinutes, TextFontSize = textFontSize, BottomLabelYOffset = bottomLabelYOffset, ShowPanel = showPanel, PanelFontSize = panelFontSize, PanelPositionX = panelPositionX, PanelPositionY = panelPositionY, EnableOpEx = enableOpEx, OpExLabel = opExLabel }, input, ref cacheRedNewsLines);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.RedNewsLines RedNewsLines(string filterCountry, int refreshMinutes, int textFontSize, int bottomLabelYOffset, bool showPanel, int panelFontSize, double panelPositionX, double panelPositionY, bool enableOpEx, string opExLabel)
		{
			return indicator.RedNewsLines(Input, filterCountry, refreshMinutes, textFontSize, bottomLabelYOffset, showPanel, panelFontSize, panelPositionX, panelPositionY, enableOpEx, opExLabel);
		}

		public Indicators.Evan.RedNewsLines RedNewsLines(ISeries<double> input , string filterCountry, int refreshMinutes, int textFontSize, int bottomLabelYOffset, bool showPanel, int panelFontSize, double panelPositionX, double panelPositionY, bool enableOpEx, string opExLabel)
		{
			return indicator.RedNewsLines(input, filterCountry, refreshMinutes, textFontSize, bottomLabelYOffset, showPanel, panelFontSize, panelPositionX, panelPositionY, enableOpEx, opExLabel);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.RedNewsLines RedNewsLines(string filterCountry, int refreshMinutes, int textFontSize, int bottomLabelYOffset, bool showPanel, int panelFontSize, double panelPositionX, double panelPositionY, bool enableOpEx, string opExLabel)
		{
			return indicator.RedNewsLines(Input, filterCountry, refreshMinutes, textFontSize, bottomLabelYOffset, showPanel, panelFontSize, panelPositionX, panelPositionY, enableOpEx, opExLabel);
		}

		public Indicators.Evan.RedNewsLines RedNewsLines(ISeries<double> input , string filterCountry, int refreshMinutes, int textFontSize, int bottomLabelYOffset, bool showPanel, int panelFontSize, double panelPositionX, double panelPositionY, bool enableOpEx, string opExLabel)
		{
			return indicator.RedNewsLines(input, filterCountry, refreshMinutes, textFontSize, bottomLabelYOffset, showPanel, panelFontSize, panelPositionX, panelPositionY, enableOpEx, opExLabel);
		}
	}
}

#endregion
