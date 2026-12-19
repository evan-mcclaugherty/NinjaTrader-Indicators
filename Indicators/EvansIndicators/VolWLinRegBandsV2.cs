// ============================================================================
//  VolWLinRegBandsV2  —  v2.20.0
//  Audit-driven rewrite of VolWLinRegBands (v1). v1 is untouched; both can be
//  installed side by side (all v2 enums are prefixed VwlrbV2*).
//
//  CHANGELOG
//  [Phase 1] Core engine + rendering
//   - One regression engine for live ticks, historical bars, backfill and full
//     rebuilds, so they can never disagree.
//   - Engine uses absolute bar index for x with x/y centered on an anchor
//     (big precision gain in the SSE), and supports O(1) add/remove at both
//     window ends — variable window lengths no longer force full rebuilds.
//   - Forming bar is reconciled to its FINAL close/volume when the next bar
//     opens (v1 missed volume-only ticks under OnPriceChange).
//   - All data reads go through Input.GetValueAt (v1 rebuild used Bars.GetClose).
//   - Full-series rebuild is O(bars) (v1 was O(bars x window)).
//   - Optional weighted residual SD when Volume Weighted (matches fitted line).
//   - Window length is frozen per bar (tick/volume bars no longer shift it mid-bar).
//   - Sessions are pre-scanned at DataLoaded so Sessions mode uses one stable
//     length over all history (v1 mixed lengths during history).
//   - "No Look-Ahead" option: per-bar causal window (backtest-safe).
//   - Not-enough-history detection; optional "Allow Partial Window".
//   - Public series LRValue / LRStdDev / LRZScore + GetBand(mult, barsAgo).
//   - One PathGeometry per line (continuous dash patterns, ~1 draw call/line),
//     cached DX brushes/stroke styles, x positions computed once per frame,
//     lines start one bar left of view, regression drawn above bands.
//   - Frozen WPF brushes, Terminated captures ChartControl, dead code removed,
//     only core inputs are [NinjaScriptProperty].
//  [Phase 2] On-chart length box + threading
//   - Length changes from the box are applied on the data thread via
//     TriggerCustomEvent (v1 rebuilt on the UI thread, racing OnBarUpdate and
//     freezing the chart).
//   - Rebuild resets the self-heal baseline, so an Apply no longer triggers a
//     second full rebuild on the next tick.
//   - Box: corner + offset settings, buttons don't steal focus, Shift+digit no
//     longer types digits, Ctrl+A/C/X/V, Up/Down arrows and mouse wheel step the
//     value, typed value applies when focus leaves the box, context-menu paste
//     is sanitized.
//   - Info label updates live (each new bar), shows a not-enough-history warning,
//     and a live z-score readout (throttled to 4 updates/sec).
//  [Phase 3] Highlighting + labels
//   - Triple-click highlight uses the same line table as drawing (v1 kept three
//     hand-maintained copies). Highlighted lines draw on top and are saved with
//     the workspace / template.
//   - Highlight keys use invariant culture (stable across regional settings).
//   - Price labels at the right edge for Regression + Whole lines (or all visible
//     lines), colored like their line, overlap-free; highlighted lines always labeled.
//   - On-chart warning when not enough history is loaded and nothing can be drawn.
//  [Phase 4] Fills, projection, alerts
//   - Optional zone fills: inner (regression to ±1σ) and outer (±1σ to ±2σ),
//     respecting Band Side, split at data gaps, drawn beneath the lines.
//   - Optional forward projection: extends the regression + every visible band
//     N bars right using the current slope (SD held constant), faded.
//   - Band-cross alerts (realtime): configurable σ level, upper/lower, sound,
//     rearm seconds, routed through NinjaTrader's Alerts window.
//  [Phase 5] Final review
//   - Alerts keep running while the chart tab is inactive (suspension is turned
//     off when alerts are enabled; v1-style suspension would silently miss them).
//   - GetBand() returns NaN for bars with no valid value (warmup / short history)
//     instead of a meaningless number.
//   - Alerts and the UI refresh also run on the tick where a self-heal rebuild
//     happens (previously skipped by an early return).
//  [v2.1.0] Price label options
//   - Labels, label padding/offsets and the click hit-test are DPI-scaled (the
//     chart renders in device pixels, so labels were tiny on high-DPI displays).
//   - New "Price Labels" group: font size, Box or Text style, box opacity,
//     anchor (right edge, or N bars ahead of / behind the newest bar), vertical
//     placement (above / centered / below the line) and X/Y pixel offsets.
//   - Labels anchored ahead of price follow the projected line when Projection
//     Bars reaches that far; labels anchored behind price read that bar's values.
//  [v2.1.1] Price-only labels
//   - Labels show just the price (no "LR" / σ text).
//   - Only the regression line and whole-σ lines are labeled in
//     "Regression And Whole" mode — highlighted fraction lines no longer add labels.
//  [v2.2.0] Price-scale markers
//   - Plots are now the regression line and the whole ±1σ…±5σ lines, so
//     NinjaTrader paints native price markers for them on the price scale, in
//     each line's color (Visual > Price marker(s) in the indicator dialog).
//     Hidden lines / bands beyond SD Bands / the hidden Band Side get no marker.
//   - SD and z-score moved off the plots into LRStdDev / LRZScore series
//     (same strategy API).
//   - On-chart labels now default to Off; when used, regression and whole-σ
//     labels win over fraction labels when they would overlap.
//  [v2.3.0] Price markers for every line; text labels removed
//   - One plot per VISIBLE line (regression, whole σ, every enabled fraction and
//     middle line), created in State.Configure and colored like its line, so
//     every line gets a native price-scale marker. Hidden lines get no plot.
//   - Marker plots keep only the latest 256 bars (memory stays tiny even with
//     200+ lines); LRValue / LRStdDev / LRZScore / GetBand use their own
//     full-history series.
//   - The on-chart text label feature and its "Price Labels" settings are removed.
//  [v2.3.1] Price markers rounded to the nearest tick (lines/alerts/strategy
//     series keep full precision).
//  [v2.3.2] Fix: indicator showed no lines after opening a workspace until
//     "Reload NinjaScript". A workspace restore brings back the saved plots, so
//     Values was shorter than Plots and the marker write on bar 0 went out of
//     bounds (logged as "Index was outside the bounds of the array"), which
//     disables the script. Marker values are now indexed from the end of Values
//     and restored plot slots are styled to match their lines.
//  [v2.5.0] Candle colors (built in; replaces the separate VolWLinRegStack)
//   - Optional: colors the candles by how many of 7 EMAs (11 / 22 / 45 / 92 / 184 /
//     364 / 728 by default) the bar closed above — solid RED below all of them,
//     solid GREEN above all of them, one step along a red → amber → green
//     gradient for each EMA in between. The forming candle recolors live.
//   - New "Candle Colors" settings group. (v2.4.0 — a line-sharing registry for
//     the old Stack — was reverted; this builds on v2.3.2.)
//  [v2.5.1] Audit fixes
//   - Candle colors are painted by V2 itself (wick + body over NinjaTrader's candle).
//     v2.5.0 used BarBrushes, which follow MaximumBarsLookBack (256 here, for the
//     marker plots), so history couldn't be colored — and nothing showed when V2
//     ran on a different series than the visible candles.
//   - Candle level compares V2's input series to EMAs of that same series.
//   - No Look-Ahead now defaults to ON for new instances: with it off, every new
//     day / reload could recompute all of history with a new window length (the
//     "lines moved overnight" problem). Existing charts keep their saved setting.
//   - Regression engine verified against a brute-force least-squares fit
//     (70,000 bars, drifting window, intrabar ticks, volume spikes): max error
//     ~1e-11 points for both the line and σ. No calculation changes.
//  [v2.6.0] Context candle colors (new default Color Mode; EMA Count still available)
//   - The family comes from the bigger fractal: EMA 5/6/7 stacked up (green), stacked
//     down (red) or tangled (Range). The shade is how far a counter-move has gone down the
//     EMA ladder: shallow pullback/bounce (EMA 1/2), deep (EMA 3/4), testing the trend
//     (into EMA 5-7, the "middle"), reversal attempt (through all of EMA 5-7 while the
//     stack still says trend). A pullback and a bounce no longer share a color.
//   - An EMA side only flips on a close at least 1 tick through it; the forming candle is
//     judged against the last closed bar, so colors don't flicker.
//   - 10 colors, all settable; Up/Down are reused as the with-trend colors.
//  [v2.6.1] Hollow up bars + exact candle cover
//   - New "Hollow Up Bars" (default on): up bars are an outline in their color, as thick as
//     the wicks, with the inside cleared to the chart background; down bars stay solid.
//     Candles draw without antialiasing so thin outlines stay crisp and full-strength.
//  [v2.7.0] Gradient color mode (new default; Context and EMA Count still available)
//   - Three colors: green, red, and a shared warm-gray neutral.
//   - All 7 EMAs in order (equal is fine, no crosses) = locked solid green / red.
//   - Otherwise the family is EMA 1-3 vs EMA 4: all above = green, all at or below = red,
//     split = unchanged (so it only flips once all three have crossed).
//   - Solid family color down to 1 tick past EMA 4; past that each candle is painted by
//     price, fading to neutral at the slowest EMA — or, while that is still on the wrong
//     side (a young trend), at the move's origin (the fast EMA's extreme before the turn).
//   - The colored candles now use the data series' own candle geometry (outline width,
//     wick width, "wick matches body"), read every frame — thicker outlines/wicks set on
//     the chart no longer show NinjaTrader's colors around the edges.
//  [v2.8.0] Regime color mode (new default; Gradient, Context and EMA Count still available)
//   - Seven colors for what the market is doing: spike, channel, pullback (each way) and
//     trading range. Uses three of the EMAs by role (defaults EMA 1/3/5 = 11/45/184 —
//     roughly quadrupled, so each line has its own job). Distances are in ATR(14).
//   - Spike: the fast EMA rising/falling >= 0.21 ATR a bar (5 bars), the close >= 2.9 ATR
//     from the pullback EMA and beyond the fast EMA. Shows at once.
//   - Range: the trend EMA flat (< 0.014 ATR a bar over 20 bars), or 4+ closes across the
//     pullback EMA in the last 24 bars.
//   - Otherwise a channel in the direction of the trend EMA's slope; a close on the wrong
//     side of the pullback EMA = pullback.
//   - A new state must hold 2 bars before the color changes (spikes excepted).
//   - Thresholds tuned on ES 15m ETH (Dec 2025 - Oct 2026): ~12% spike, 40% channel,
//     13% pullback, 33% range, about half the color changes of the 7-line rules.
//  [v2.9.0] Regime turns and ranges (each part can be switched off; all off = v2.8)
//   - Direction from a live swing: it flips once the close comes back 2.5 ATR from the
//     swing's extreme close, instead of waiting for the trend EMA's slope to turn.
//   - Breakout: a close beyond the high/low of the last 24 bars while range shows turns
//     the channel on at once; range stays off until the close is back inside that box.
//   - Post-spike pause: after a spike, range shows until the close goes 1 ATR past the
//     spike's extreme (continuation, shown at once), retraces 80% back to where the spike
//     left the pullback EMA, or 32 bars pass.
//   - On ES 15m ETH (Nov 2025 - Oct 2026) vs v2.8: a turn shows after a median 15 bars
//     instead of 30, 7% of bars in big swings show the wrong side instead of 12%, half the
//     ranges show gray instead of 38%; ~45% gray and ~40% more color changes.
//  [v2.10.0] The post-spike pause also ends on a sharp reversal: a close back across the
//     pullback EMA at least 4 ATR from the spike's extreme (0 = off). The Oct 18 V-bounce
//     now colors as a channel instead of gray; every bar of the moves v2.9 got right
//     (Oct 14-23) is unchanged. A range test for wide two-sided ranges (Oct 19-20) was
//     tried and left out: each version also delayed the Oct 21 top or other good turns.
//  [v2.11.0] Slow flips: a swing flip that moved less than 2.25 steady ATRs (the larger of ATR
//     and 0.8 x its 200-bar average, so quiet nights don't shrink it) shows the old trend's
//     pullback color while that trend's protected low/high holds (the low of its last real
//     pullback that was followed by a new high), instead of the opposite channel. Fixes slow
//     overnight dips painted as channels (Oct 4-5); fast turns like the Oct 21 top unchanged.
//  [v2.12.0] Strict spikes (default on): the spike colors only on bars that close with the
//     spike — a bar closing against it shows that side's channel color — and a spike's color
//     ends as soon as the spike test fails (no hold). Before, ~40% of spike-colored bars closed
//     against the spike. Only spike bars change; every other color is as in v2.11.
//  [v2.13.0] Shock bars: a bar whose body goes 2 steady ATRs against the color shown is painted
//     the other side's color (its spike color if it is one), and the state it starts shows at
//     once instead of after the hold. ~0.2 bars a day on ES 15m; e.g. the 50-point Oct 14 06:45
//     bar is now red instead of green.
//   - Gray context: when 2/3 of the last 24 bars were range and a bar closes inside those gray
//     bars' high/low, a green bar closing down or a red bar closing up is painted gray (~2 bars a
//     day). Bars of a new trend that has left the range are untouched.
//  [v2.14.0] Regime is the only candle coloring; settings window reorganized
//   - Context, Gradient and EMA Count modes removed with their colors and code. The Regime
//     thresholds are fixed at the tuned values (no longer settings); the trend-EMA rules
//     (pre-v2.9) are gone. Colors are unchanged.
//   - Only the two EMAs Regime uses remain settable: fast (11) and pullback (45).
//   - Settings regrouped: Regression, Candle Colors, Lines (one group, show + style per
//     line), Fills, Highlight, Alerts, Length Box & Projection, Debug. Saved values keep.
//  [v2.15.0] Gradient candle colors (new default Candle Color Mode; Regime still available)
//   - A hidden regression with its own length in calendar days (default 5; same engine, volume
//     weighting, band width and No Look-Ahead behavior as the drawn one) sets the scale: its
//     line is 0% (middle color, yellow), +/- N sigma is 100% (full green / red; N = 3 default),
//     full color beyond. Not per bar: every price on a candle gets its own color (a vertical
//     gradient from high to low), each bar using that bar's regression and sigma.
//   - New groups Candle Colors (mode + candle drawing), Candle Colors — Gradient, Candle
//     Colors — Regime. The mode setting is new (Candle Color Mode) so older saved modes are ignored.
//  [v2.15.1] The hidden regression follows No Look-Ahead like the drawn one. With it off, the
//     gradient used true calendar-day windows anyway, which early in the week (5 days back
//     reaching only Sunday's open) are ~25% shorter with a smaller sigma, so bars between the
//     drawn 1 and 2 sigma lines showed full red. Now both use one bar count from the newest bar.
//  [v2.15.2] The hidden gradient regression is fully independent of the drawn one: it no longer
//     copies No Look-Ahead, Volume Weighted or Volume-Weighted Band Width (on a 364-day chart with
//     No Look-Ahead on, the hidden 5-day window shrank midweek). Always one bar count from the
//     newest bar, volume weighted, weighted band width.
//  [v2.16.0] Regime removed entirely (its rules, state, 7 colors, EMA settings and the Candle Color
//     Mode setting). The gradient is the only candle coloring; its settings are one Candle Colors
//     group. The Regime history above is kept as a record only.
//  [v2.16.1] New-instance defaults: Regression Length 3 calendar days, Full Color at 2.5 sigma.
//  [v2.17.0] Line families. Lines group keeps Regression, Whole and 1/2 plus a Grid switch
//     (Fourths / Thirds). Lines — Fourths: 1/4 and 1/8 families; Lines — Thirds: 1/3, 1/6 and
//     1/12 families. A family is every multiple of its fraction, but a level a stronger line
//     owns is drawn by that line (1/4 family = 1/4, 3/4; Thirds' 1/12 family = 1/12, 3/12, 5/12,
//     7/12, 9/12, 11/12). One show + one style per family; Midpoints removed. Weakest lines draw
//     first. New default style ramp from the regression (magenta, width 3) down to 1/12 (faint dots).
//  [v2.17.1] Line show/style properties renamed (*LineVisible / *LineStroke) so saved charts load
//     the new families and ramp instead of the old per-fraction values (a thirds setup restored
//     1/4 and 1/8 off under the Fourths grid, so no fraction lines drew).
//  [v2.17.2] Price-scale markers use a darkened shade of their line's color so NinjaTrader
//     draws their text white (it picks black on bright boxes like full cyan / magenta).
//     Grid defaults to Thirds.
//  [v2.18.0] Line recording (new Recording group, off by default). With Record Lines on, once
//     history has loaded V2 writes Documents\NinjaTrader 8\LineStudy\<instrument>_<period>_<hours>
//     _bars.csv (time, OHLCV, regression, sigma and a session-start flag for every closed bar
//     with valid lines) and _meta.txt (every setting that moves a line, plus the exact list of
//     visible lines in sigma). The file holds the lines this instance draws, whatever its
//     settings. Realtime bars are not appended: reload (F5) to record again. No calculation changes.
//  [v2.18.1] Two read-only helpers for other scripts on the same chart (a labeling tool's "Snap to
//     lines"): TryGetDrawnLine (a bar's regression and sigma as drawn, read like OnRender does, without
//     forcing an update, so it is safe from the UI thread) and VisibleLineMultipliers (the lines shown,
//     in sigma). No calculation or drawing changes.
//  [v2.18.2] Z-order int.MaxValue - 1 instead of int.MaxValue: still in front of the bars and other
//     indicators, but one step below BreakevenArrows, so its breakeven / target price markers sit in front
//     of V2's line markers on the price scale.
//  [v2.19.0] Audit: settings, alerts, performance
//   - Settings reorganized by how often they are used: Regression, Show Lines (one checkbox per line),
//     Line Colors (one color picker per line, no expanders), Candle Colors, Alerts, Line Widths & Styles,
//     Highlight, Length Box & Projection, Recording, Debug. The per-line Stroke expanders are gone; a
//     saved chart's old line styles are carried over to the new color / width / dash / opacity settings
//     the first time it loads.
//   - No Look-Ahead is always on and no longer a setting (the lines never move once drawn). The
//     "self-heal" rebuild that only ran with it off is removed.
//   - Fills removed (unused).
//   - Alerts redone: hold the Alert Click key (default Ctrl) and left-click a line to arm an alert on
//     it; click again to disarm. Armed lines show a dot in their color at their right end. Fires when
//     price crosses the line (or comes within Approach Ticks of it), through NinjaTrader's Alerts
//     window with the sound; Disarm After Firing (default on) makes each alert one-shot. Armed lines
//     are saved with the workspace. The indicator no longer suspends on inactive tabs, so armed alerts
//     keep working there. The old fixed ±Nσ alert settings are removed.
//   - Candle colors: the hidden regression's length is now in sessions (average bars per session x N)
//     instead of calendar days. With calendar days, 3 days back on a Monday reached only Friday, so the
//     color scale (and every historical candle, which uses the length as of the load) depended on which
//     weekday the chart was loaded. Saved values keep their number (3 days -> 3 sessions).
//   - Performance: the visible-line table is built once (was rebuilt every frame with ~50 allocations);
//     each bar's line y positions come from one regression y and one sigma height per bar on linear
//     scales (was one GetYByValue per bar per line); the candle gradient brushes are cached per bar and
//     only rebuilt when that bar's high / low / regression / sigma changes (was ~2 Direct2D objects
//     created and destroyed per visible candle per frame); the click hit-test uses GetBarIdxByX.
//   - Fixes: the click hit-test subtracted the panel origin from the mouse position, which was only
//     correct while the price panel sat at the top of the chart (NinjaTrader's scale and bar x/y are in
//     chart-control pixels, as a labeling tool on the chart uses them); the chart mouse handler is now attached
//     even when the indicator loads hidden, so clicks work after it is shown.
//  [v2.19.1] Line Colors and Line Widths & Styles merged into one Line Styles group: per line a labeled
//     divider row, then color, width, dash, opacity. Settings keep their saved values.
//  [v2.19.2] Grid gains Both: all five families at once, finest first, with the five Show Lines
//     checkboxes picking which. Ownership crosses grids so a shared level (1/4 = 3/12 = 2/8) is
//     drawn once by the 1/4 line. Saved Thirds / Fourths charts are unchanged.
//  [v2.20.0] Extend 1 Bar at Line Angle (Length Box & Projection, off by default): every visible line
//     continues one bar past the forming bar at the angle of its last drawn segment (the
//     segment from the previous bar to the forming bar), in the line's own color, width, dash and
//     opacity. Unlike Projection Bars, which uses the forming bar's regression slope, this follows the
//     line as it is actually drawn, so the line walks on in the direction it is already going. Both can
//     be on at once. No calculation changes.
// ============================================================================

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

namespace NinjaTrader.NinjaScript.Indicators.Evan
{
	[CategoryOrder("Regression", 1)]
	[CategoryOrder("Show Lines", 2)]
	[CategoryOrder("Line Styles", 3)]
	[CategoryOrder("Candle Colors", 4)]
	[CategoryOrder("Alerts", 5)]
	[CategoryOrder("Highlight", 6)]
	[CategoryOrder("Length Box & Projection", 7)]
	[CategoryOrder("Recording", 8)]
	[CategoryOrder("Debug", 9)]
	public class VolWLinRegBandsV2 : Indicator
	{
		public const string Version = "2.20.0";

		// Marker plots keep this many recent bars (matches MaximumBarsLookBack.TwoHundredFiftySix).
		private const int MarkerPlotBars = 256;

		#region Line table

		// Style ids — index into the DX brush / stroke-style caches.
		private const int LineReg = 0;
		private const int LineWhole = 1;
		private const int LineHalf = 2;
		private const int LineQuarter = 3;
		private const int LineEighth = 4;
		private const int LineThird = 5;
		private const int LineSixth = 6;
		private const int LineTwelfth = 7;
		private const int LineHighlight = 8;
		private const int LineStyleCount = 9;

		// Single source of truth for each grid's fraction families (drawing, hit-testing, labels).
		// Finest first = draw order, so stronger lines sit on top. A family of 1/n owns every k/n
		// that no stronger line in the grid (Whole, 1/2, a coarser family) already draws.
		private static readonly int[] FourthsFamilyIds = { LineEighth, LineQuarter };
		private static readonly int[] FourthsDenominators = { 8, 4 };
		private static readonly int[] ThirdsFamilyIds = { LineTwelfth, LineSixth, LineThird };
		private static readonly int[] ThirdsDenominators = { 12, 6, 3 };
		// Grid = Both (v2.19.2): the five families together, still finest first. Ownership then crosses
		// grids: 3/12 and 2/8 belong to the 1/4 line, so a level is never drawn twice.
		private static readonly int[] BothFamilyIds = { LineTwelfth, LineEighth, LineSixth, LineQuarter, LineThird };
		private static readonly int[] BothDenominators = { 12, 8, 6, 4, 3 };

		private sealed class LineRef
		{
			public double Mult;
			public int StyleId;
			public string Key;
		}

		// One line's drawing style, assembled from the flat color / width / dash / opacity settings.
		private struct LineStyle
		{
			public System.Windows.Media.Brush Brush;
			public int Width;
			public DashStyleHelper Dash;
			public int Opacity;
		}

		#endregion

		#region Regression engine

		// Sliding weighted least-squares over an arbitrary [Start, End] bar window.
		// x is the absolute bar index minus an anchor, y is price minus an anchor —
		// centering keeps the sums small so the SSE doesn't lose precision. Bars can be
		// added/removed at either end in O(1), so a changing window length costs only
		// the bars that actually entered/left. Periodic re-anchoring (full rebuild)
		// caps any accumulated floating-point drift.
		private sealed class RegressionWindow
		{
			private const int MaxIncrementalStep = 256;
			private const int MaxOpsBeforeReanchor = 250000;

			private readonly Func<int, double> yAt;
			private readonly Func<int, double> wAt;

			public bool Ready;
			public int Start = -1;
			public int End = -1;

			private double anchorX;
			private double anchorY;
			private double formY;
			private double formW;
			private int ops;

			private double n, sx, sxx, sy, syy, sxy;
			private double sw, swx, swxx, swy, swyy, swxy;

			public RegressionWindow(Func<int, double> yAt, Func<int, double> wAt)
			{
				this.yAt = yAt;
				this.wAt = wAt;
			}

			public void Invalidate()
			{
				Ready = false;
			}

			public void Advance(int cur, int length, double y, double w, bool reanchor)
			{
				int newStart = cur - length + 1;
				if (!Ready || reanchor || cur < End || cur - End > MaxIncrementalStep
					|| Math.Abs(newStart - Start) > MaxIncrementalStep || ops > MaxOpsBeforeReanchor)
				{
					Rebuild(newStart, cur, y, w);
					return;
				}

				if (cur > End)
				{
					// The previously forming bar is now closed: swap its last-seen contribution
					// for its final value/volume (volume-only ticks never fired OnBarUpdate).
					double fy = yAt(End);
					double fw = wAt(End);
					if (fy != formY || fw != formW)
					{
						Apply(End, formY, formW, -1.0);
						Apply(End, fy, fw, 1.0);
					}
					for (int i = End + 1; i < cur; i++)
						Apply(i, yAt(i), wAt(i), 1.0);
					Apply(cur, y, w, 1.0);
					End = cur;
					formY = y;
					formW = w;
				}
				else if (y != formY || w != formW)
				{
					// Same bar, new tick
					Apply(cur, formY, formW, -1.0);
					Apply(cur, y, w, 1.0);
					formY = y;
					formW = w;
				}

				while (Start < newStart)
				{
					Apply(Start, yAt(Start), wAt(Start), -1.0);
					Start++;
				}
				while (Start > newStart)
				{
					Start--;
					Apply(Start, yAt(Start), wAt(Start), 1.0);
				}
			}

			private void Rebuild(int start, int end, double y, double w)
			{
				n = sx = sxx = sy = syy = sxy = 0.0;
				sw = swx = swxx = swy = swyy = swxy = 0.0;
				anchorX = Math.Floor((start + end) / 2.0);
				anchorY = y;
				for (int i = start; i < end; i++)
					Apply(i, yAt(i), wAt(i), 1.0);
				Apply(end, y, w, 1.0);
				Start = start;
				End = end;
				formY = y;
				formW = w;
				ops = 0;
				Ready = true;
			}

			private void Apply(int idx, double y, double w, double sign)
			{
				double x = idx - anchorX;
				double dy = y - anchorY;
				n += sign;
				sx += sign * x;
				sxx += sign * x * x;
				sy += sign * dy;
				syy += sign * dy * dy;
				sxy += sign * x * dy;
				double ws = sign * w;
				sw += ws;
				swx += ws * x;
				swxx += ws * x * x;
				swy += ws * dy;
				swyy += ws * dy * dy;
				swxy += ws * x * dy;
				ops++;
			}

			public bool Compute(int cur, bool weighted, bool weightedResiduals, out double reg, out double sd, out double slope)
			{
				reg = sd = slope = double.NaN;
				if (!Ready || n < 2.0)
					return false;

				double a, b;
				double denW = sw * swxx - swx * swx;
				bool useW = weighted && sw > 0.0 && denW > 1e-9 * sw * swxx;
				if (useW)
				{
					b = (sw * swxy - swx * swy) / denW;
					a = (swy - b * swx) / sw;
				}
				else
				{
					double den = n * sxx - sx * sx;
					b = den > 1e-9 * n * sxx ? (n * sxy - sx * sy) / den : 0.0;
					a = (sy - b * sx) / n;
				}

				reg = a + b * (cur - anchorX) + anchorY;
				slope = b;

				double sse, wsum;
				if (useW && weightedResiduals)
				{
					sse = swyy - 2.0 * a * swy - 2.0 * b * swxy + a * a * sw + 2.0 * a * b * swx + b * b * swxx;
					wsum = sw;
				}
				else
				{
					sse = syy - 2.0 * a * sy - 2.0 * b * sxy + a * a * n + 2.0 * a * b * sx + b * b * sxx;
					wsum = n;
				}
				sd = sse > 0.0 ? Math.Sqrt(sse / wsum) : 0.0;
				return true;
			}
		}

		#endregion

		#region Private fields

		// Render buffers. Only the data thread writes; growth swaps in a new object so
		// OnRender (UI thread) always works on a consistent snapshot.
		private sealed class SeriesBuffer
		{
			public double[] Reg;
			public double[] Std;
			public double[] Slope;
			public int Size;
		}
		private volatile SeriesBuffer buffer;

		private RegressionWindow window;
		private int lastWrittenBar = -1;

		// Window-length cache (frozen per bar)
		private int perBarRawCacheIdx = -1;
		private int perBarRawCacheLength = -1;
		private int perBarRawCache;

		// Session starts, pre-scanned at DataLoaded and extended live. Data thread only.
		private SessionIterator sessionIterator;
		private readonly List<int> sessionStartBars = new List<int>();
		private readonly HashSet<int> sessionStartSet = new HashSet<int>();

		// Line recording (v2.18.0)
		private System.Text.StringBuilder recRows;
		private int recCount;
		private int recLastBar = -1;
		private int lastScannedBar = -1;

		// Render resources (render-target bound brushes; factory-bound stroke styles)
		private readonly SharpDX.Direct2D1.Brush[] dxLineBrushes = new SharpDX.Direct2D1.Brush[LineStyleCount];
		private readonly StrokeStyle[] strokeStyles = new StrokeStyle[LineStyleCount];
		private readonly DashStyleHelper[] strokeStyleKeys = new DashStyleHelper[LineStyleCount];
		private readonly bool[] strokeStyleBuilt = new bool[LineStyleCount];

		// Per-frame, per-visible-bar caches: x of each bar, and on a linear scale the y of the
		// regression plus the pixel height of one sigma, so every line's y is one multiply-add.
		private float[] xsCache = new float[0];
		private float[] yRegCache = new float[0];
		private float[] ySdCache = new float[0];
		private bool linearScale;

		// Highlight state (UI thread)
		private readonly HashSet<string> highlightedLines = new HashSet<string>();

		// Alerts: lines armed by Alert Click. UI thread arms/disarms, data thread checks and
		// (one-shot) disarms, so both go through alertLock. armedKeys is a read-only snapshot
		// for OnRender.
		private sealed class ArmedLine
		{
			public string Key;
			public double Mult;
			public int LastSide;	// 0 = not yet seen a tick; +1 price above the line; -1 below
			public bool WasNear;
		}
		private readonly object alertLock = new object();
		private readonly Dictionary<string, ArmedLine> armedLines = new Dictionary<string, ArmedLine>();
		private volatile string[] armedKeys = new string[0];

		private struct PendingAlert
		{
			public string Key;
			public string Message;
			public int Direction;	// +1 up through, -1 down through, 0 near
		}

		// Length requested from the on-chart box (UI thread writes, data thread applies)
		private volatile int pendingLength;

		// Info/z-score shown in the box. Computed on the data thread, handed to the UI thread.
		private string uiInfoText = string.Empty;
		private string uiWarningText = string.Empty;
		private double lastZ = double.NaN;
		private DateTime lastUiPushUtc = DateTime.MinValue;

		// On-chart UI (UI thread only)
		private const int MaxLengthDigits = 5;
		private Grid lengthUiRoot;
		private Button lengthMinusButton;
		private Button lengthPlusButton;
		private Button lengthApplyButton;
		private TextBox lengthTextBox;
		private TextBlock lengthInfoLabel;
		private TextBlock zScoreLabel;
		private TextBlock warningLabel;
		private bool lengthUiAdded;

		// Hit-testing (cached from the last render, UI thread)
		private ChartScale cachedChartScale;
		private ChartControl cachedChartControl;

		// On-chart warning
		private volatile string chartWarning;
		private SharpDX.DirectWrite.TextFormat labelFormat;
		private float labelFormatSize = -1f;
		// Device pixels per WPF unit (1.5 at 150% Windows scaling). The chart renders in
		// device pixels, so the warning text and the hit-test radius are scaled by this.
		private float renderDpiScale = 1f;
		private SharpDX.Direct2D1.Brush dxTextLight;
		private SharpDX.Direct2D1.Brush dxWarnBack;
		// The chart's background, to clear NinjaTrader's own candle inside a hollow up bar
		// (rebuilt when the chart background brush changes).
		private SharpDX.Direct2D1.Brush dxChartBack;
		private System.Windows.Media.Brush dxChartBackSource;
		private System.Reflection.PropertyInfo wickMatchesBodyProp, wickWidthProp;
		private Type wickPropsType;

		// Projection
		private float renderBarSpacing;

		// Candle colors (gradient). V2 paints the candles itself in OnRender — NinjaTrader's BarBrushes
		// follow MaximumBarsLookBack (256 here, for the marker plots), so they couldn't color history.
		// A hidden regression with its own length in sessions, independent of the drawn regression
		// and its settings, gives each bar's value and sigma. Data thread writes, OnRender reads a
		// snapshot (growth swaps in a new array).
		private struct GradPoint
		{
			public double Reg;
			public double Sd;		// 0 = not ready (not enough history yet)
		}
		private RegressionWindow gradWindow;
		private volatile GradPoint[] gradPoints = new GradPoint[0];
		private int gradStableBar = -1, gradStableLen;	// one length for the chart, from the newest bar
		private System.Windows.Media.Color gradMidColor, gradUpColor, gradDownColor;

		// Candle brushes, cached per bar. A candle's gradient stops are fractions of its own
		// high-low range, so they don't depend on the chart scale; only the brush's start/end
		// points move with scrolling and zooming. Rebuilt only when the bar's high, low,
		// regression or sigma changes (the forming bar), disposed with the render target.
		private sealed class CandleBrush
		{
			public double High, Low, Reg, Sd;
			public SharpDX.Direct2D1.LinearGradientBrush Grad;
			public SharpDX.Direct2D1.GradientStopCollection Stops;

			public void Dispose()
			{
				if (Grad != null) { Grad.Dispose(); Grad = null; }
				if (Stops != null) { Stops.Dispose(); Stops = null; }
			}
		}
		private readonly Dictionary<int, CandleBrush> candleBrushes = new Dictionary<int, CandleBrush>();
		private SharpDX.Direct2D1.SolidColorBrush dxCandleSolid;

		// Full-history outputs for strategies (plots only keep recent bars — see below)
		private Series<double> regSeries;
		private Series<double> stdDevSeries;
		private Series<double> zScoreSeries;

		// One plot per visible line, created in State.Configure. Plots exist only so
		// NinjaTrader paints native price markers (and Data Box values) for each line;
		// they're never drawn as lines. plotLines[p] -> Values[firstLinePlot + p].
		// It is also THE visible-line table for drawing, hit-testing and alerts (built once;
		// a settings change re-creates the indicator, so it never goes stale).
		private readonly List<LineRef> plotLines = new List<LineRef>();
		private int firstLinePlot;

		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "v" + Version + " — Linear regression with optional volume weighting and standard deviation bands.";
				Name = "VolWLinRegBandsV2";
				Calculate = Calculate.OnPriceChange;
				IsOverlay = true;
				DisplayInDataBox = false;
				DrawOnPricePanel = true;
				PaintPriceMarkers = true;	// native price-scale marker for every visible line
				ScaleJustification = global::NinjaTrader.Gui.Chart.ScaleJustification.Right;
				// Alerts can be armed at any time, and a suspended indicator gets no ticks while
				// its chart tab is inactive — which would silently miss them.
				IsSuspendedWhileInactive = false;
				IsAutoScale = false;
				// Applies to the marker plots only (they need just the latest bars). The
				// strategy-facing series are created explicitly with infinite lookback.
				MaximumBarsLookBack = MaximumBarsLookBack.TwoHundredFiftySix;
				// No plots here — one per visible line is added in State.Configure.

				// Parameters (defaults match v1's saved template)
				LengthMode = VwlrbV2LengthUnit.CalendarDays;
				Length = 364;
				StdDevBands = VwlrbV2BandCount.Two;
				VolumeWeighted = true;
				NoLookAhead = true;	// always on (forced in Configure); kept for the strategy signature
				IncrementValue = 7;
				WeightedStdDev = true;
				BandSide = VwlrbV2BandSide.Both;
				AllowPartialWindow = false;

				// Display
				ShowUiBox = false;
				UiCorner = VwlrbV2UiCorner.BottomLeft;
				UiOffsetX = 5;
				UiOffsetY = 5;
				ProjectionBars = 0;
				ProjectionOpacity = 50;
				ExtendLineAngle = false;

				// Alerts
				AlertClick = VwlrbV2ClickModifier.Ctrl;
				AlertOneShot = true;
				AlertApproachTicks = 0;
				AlertSound = "Alert2.wav";
				AlertRearmSeconds = 60;

				// Highlight
				EnableHighlighting = true;
				HighlightColor = System.Windows.Media.Brushes.White;
				HighlightWidth = 6;
				HighlightDash = DashStyleHelper.Dash;
				HighlightOpacity = 100;

				// Lines
				// Strength ramp for the #1E1E1E background: magenta / cyan alternate down the top three,
				// then cyan fades through dashes and dots. Dashed and dotted lines draw at least 2 px
				// wide, so their opacity does the fading.
				LineGrid = VwlrbV2LineGrid.Thirds;
				RegressionLineVisible = true;
				RegressionColor = System.Windows.Media.Brushes.Magenta;
				RegressionWidth = 3;
				RegressionDash = DashStyleHelper.Solid;
				RegressionOpacity = 100;
				WholeLineVisible = true;
				WholeColor = FrozenBrush(0x00, 0xE5, 0xFF);
				WholeWidth = 2;
				WholeDash = DashStyleHelper.Solid;
				WholeOpacity = 100;
				HalfLineVisible = true;
				HalfColor = System.Windows.Media.Brushes.Magenta;
				HalfWidth = 1;
				HalfDash = DashStyleHelper.Solid;
				HalfOpacity = 70;
				QuarterLineVisible = true;
				QuarterColor = FrozenBrush(0x00, 0xE5, 0xFF);
				QuarterWidth = 1;
				QuarterDash = DashStyleHelper.Dash;
				QuarterOpacity = 50;
				EighthLineVisible = true;
				EighthColor = FrozenBrush(0x00, 0xE5, 0xFF);
				EighthWidth = 1;
				EighthDash = DashStyleHelper.Dot;
				EighthOpacity = 28;
				ThirdLineVisible = true;
				ThirdColor = FrozenBrush(0x00, 0xE5, 0xFF);
				ThirdWidth = 1;
				ThirdDash = DashStyleHelper.Dash;
				ThirdOpacity = 50;
				SixthLineVisible = true;
				SixthColor = FrozenBrush(0x00, 0xE5, 0xFF);
				SixthWidth = 1;
				SixthDash = DashStyleHelper.Dot;
				SixthOpacity = 35;
				TwelfthLineVisible = true;
				TwelfthColor = FrozenBrush(0xA0, 0xA0, 0xA0);
				TwelfthWidth = 1;
				TwelfthDash = DashStyleHelper.Dot;
				TwelfthOpacity = 22;

				// Pre-v2.19 per-line Stroke settings: null unless a saved chart still carries them,
				// in which case Configure copies them into the settings above.
				RegressionLineStroke = null;
				WholeLineStroke = null;
				HalfLineStroke = null;
				QuarterLineStroke = null;
				EighthLineStroke = null;
				ThirdLineStroke = null;
				SixthLineStroke = null;
				TwelfthLineStroke = null;
				HighlightStroke = null;

				// Candle colors
				ColorCandles = true;
				GradientDays = 3;		// sessions; best fit to the session's direction for day trading (ES 15m study)
				GradientStdDevs = 2.5;	// ~6% of closes reach full color
				GradientMidBrush = FrozenBrush(0xFF, 0xD6, 0x00);		// yellow at the regression
				GradientUpBrush = FrozenBrush(0x00, 0xE6, 0x76);		// full green at +N sigma
				GradientDownBrush = FrozenBrush(0xFF, 0x17, 0x44);		// full red at -N sigma
				HollowUpBars = true;
				CandleColorOutlines = true;

				DebugLogging = false;

				RecordLines = false;
				RecordTag = string.Empty;
			}
			else if (State == State.Configure)
			{
				// Always on: each bar's window is sized only from data up to that bar, so the
				// lines never move once drawn. Saved charts from before v2.19 may carry false.
				NoLookAhead = true;
				IsSuspendedWhileInactive = false;

				// Saved workspaces may carry the old Infinite setting; markers only need recent bars.
				MaximumBarsLookBack = MaximumBarsLookBack.TwoHundredFiftySix;

				MigrateLegacyStyles();

				// One plot per visible line, colored like the line, so each gets a native
				// price marker. Plots restored from an older saved layout (if any) are left
				// unused rather than mis-mapped.
				firstLinePlot = Plots.Length;
				plotLines.Clear();
				plotLines.AddRange(BuildVisibleLines());
				for (int p = 0; p < plotLines.Count; p++)
				{
					LineRef line = plotLines[p];
					System.Windows.Media.Brush lineBrush = GetStyle(line.StyleId).Brush;
					System.Windows.Media.Brush brush = MarkerBrush(lineBrush ?? System.Windows.Media.Brushes.Gray);
					string name = line.StyleId == LineReg ? "LR" : MultiplierToName(line.Mult);
					AddPlot(new Stroke(brush, 1), PlotStyle.Line, name);

					// A workspace restore brings back the previous session's plots ahead of
					// these, and NinjaTrader may pair our values with those slots instead.
					// Style them identically so markers are correct either way.
					if (p < firstLinePlot)
					{
						Plots[p].Brush = brush;
						Plots[p].Name = name;
					}
				}

				// Armed alerts restored from the workspace: drop any whose line is no longer shown.
				PruneArmedLines();
			}
			else if (State == State.DataLoaded)
			{
				buffer = null;
				EnsureArraySize(Math.Max(4096, Bars.Count + 256));

				regSeries = new Series<double>(this, MaximumBarsLookBack.Infinite);
				stdDevSeries = new Series<double>(this, MaximumBarsLookBack.Infinite);
				zScoreSeries = new Series<double>(this, MaximumBarsLookBack.Infinite);

				window = new RegressionWindow(
					i => Input.GetValueAt(i),
					i => VolumeWeighted ? (double)Bars.GetVolume(i) : 1.0);

				lastWrittenBar = -1;
				perBarRawCacheIdx = -1;

				recRows = RecordLines ? new System.Text.StringBuilder(Bars.Count * 100) : null;
				recCount = 0;
				recLastBar = -1;

				PrescanSessions();

				gradWindow = null;
				gradPoints = new GradPoint[ColorCandles ? Math.Max(4096, Bars.Count + 256) : 0];
				gradStableBar = -1;
				if (ColorCandles)
				{
					// Always volume weighted, whatever the drawn regression uses.
					gradWindow = new RegressionWindow(
						i => Input.GetValueAt(i),
						i => (double)Bars.GetVolume(i));
					gradMidColor = ColorOf(GradientMidBrush, System.Windows.Media.Color.FromRgb(0xFF, 0xD6, 0x00));
					gradUpColor = ColorOf(GradientUpBrush, System.Windows.Media.Color.FromRgb(0x00, 0xE6, 0x76));
					gradDownColor = ColorOf(GradientDownBrush, System.Windows.Media.Color.FromRgb(0xFF, 0x17, 0x44));
				}
			}
			else if (State == State.Historical)
			{
				ChartControl chartControl = ChartControl;
				if (chartControl != null)
					chartControl.Dispatcher.InvokeAsync(() =>
					{
						if (State < State.Terminated)
						{
							// Attached even while hidden, so clicks work once the indicator is shown.
							chartControl.PreviewMouseLeftButtonDown += OnChartMouseDown;
							if (ShowUiBox && IsVisible)
								AddLengthUi();
							// Bars sit at ZOrder 1; this keeps the bands in front of them. One step below the
							// top so BreakevenArrows (int.MaxValue) keeps its price markers in front of V2's.
							SetZOrder(int.MaxValue - 1);
						}
					});
			}
			else if (State == State.Realtime)
			{
				// History is complete: write the recording once.
				if (recRows != null)
					WriteRecording();
				PushUi(true);
			}
			else if (State == State.Terminated)
			{
				ChartControl chartControl = ChartControl;
				if (chartControl != null)
					chartControl.Dispatcher.InvokeAsync(() =>
					{
						chartControl.PreviewMouseLeftButtonDown -= OnChartMouseDown;
						RemoveLengthUi();
						DisposeAllDx();	// on the UI thread, serialized with OnRender
						cachedChartControl = null;
						cachedChartScale = null;
					});
				else
					DisposeAllDx();
			}
		}

		public override string DisplayName => State == State.SetDefaults ? Name : string.Empty;

		public override string ToString() => Name;

		public override void OnRenderTargetChanged()
		{
			DisposeRenderTargetBrushes();
		}

		// Pre-v2.19 charts saved one Stroke per line. Copy each into the flat settings once, then
		// drop it so the flat settings are what gets saved from here on.
		private void MigrateLegacyStyles()
		{
			if (RegressionLineStroke != null)
			{
				RegressionColor = RegressionLineStroke.Brush ?? RegressionColor;
				RegressionWidth = StrokeWidth(RegressionLineStroke);
				RegressionDash = RegressionLineStroke.DashStyleHelper;
				RegressionOpacity = StrokeOpacity(RegressionLineStroke);
				RegressionLineStroke = null;
			}
			if (WholeLineStroke != null)
			{
				WholeColor = WholeLineStroke.Brush ?? WholeColor;
				WholeWidth = StrokeWidth(WholeLineStroke);
				WholeDash = WholeLineStroke.DashStyleHelper;
				WholeOpacity = StrokeOpacity(WholeLineStroke);
				WholeLineStroke = null;
			}
			if (HalfLineStroke != null)
			{
				HalfColor = HalfLineStroke.Brush ?? HalfColor;
				HalfWidth = StrokeWidth(HalfLineStroke);
				HalfDash = HalfLineStroke.DashStyleHelper;
				HalfOpacity = StrokeOpacity(HalfLineStroke);
				HalfLineStroke = null;
			}
			if (QuarterLineStroke != null)
			{
				QuarterColor = QuarterLineStroke.Brush ?? QuarterColor;
				QuarterWidth = StrokeWidth(QuarterLineStroke);
				QuarterDash = QuarterLineStroke.DashStyleHelper;
				QuarterOpacity = StrokeOpacity(QuarterLineStroke);
				QuarterLineStroke = null;
			}
			if (EighthLineStroke != null)
			{
				EighthColor = EighthLineStroke.Brush ?? EighthColor;
				EighthWidth = StrokeWidth(EighthLineStroke);
				EighthDash = EighthLineStroke.DashStyleHelper;
				EighthOpacity = StrokeOpacity(EighthLineStroke);
				EighthLineStroke = null;
			}
			if (ThirdLineStroke != null)
			{
				ThirdColor = ThirdLineStroke.Brush ?? ThirdColor;
				ThirdWidth = StrokeWidth(ThirdLineStroke);
				ThirdDash = ThirdLineStroke.DashStyleHelper;
				ThirdOpacity = StrokeOpacity(ThirdLineStroke);
				ThirdLineStroke = null;
			}
			if (SixthLineStroke != null)
			{
				SixthColor = SixthLineStroke.Brush ?? SixthColor;
				SixthWidth = StrokeWidth(SixthLineStroke);
				SixthDash = SixthLineStroke.DashStyleHelper;
				SixthOpacity = StrokeOpacity(SixthLineStroke);
				SixthLineStroke = null;
			}
			if (TwelfthLineStroke != null)
			{
				TwelfthColor = TwelfthLineStroke.Brush ?? TwelfthColor;
				TwelfthWidth = StrokeWidth(TwelfthLineStroke);
				TwelfthDash = TwelfthLineStroke.DashStyleHelper;
				TwelfthOpacity = StrokeOpacity(TwelfthLineStroke);
				TwelfthLineStroke = null;
			}
			if (HighlightStroke != null)
			{
				HighlightColor = HighlightStroke.Brush ?? HighlightColor;
				HighlightWidth = StrokeWidth(HighlightStroke);
				HighlightDash = HighlightStroke.DashStyleHelper;
				HighlightOpacity = StrokeOpacity(HighlightStroke);
				HighlightStroke = null;
			}
		}

		private static int StrokeWidth(Stroke s)
		{
			return Math.Max(1, Math.Min(10, (int)Math.Round(s.Width)));
		}

		private static int StrokeOpacity(Stroke s)
		{
			return Math.Max(0, Math.Min(100, s.Opacity));
		}

		#region Calculation

		protected override void OnBarUpdate()
		{
			if (BarsInProgress != 0)
				return;

			// Fallback in case TriggerCustomEvent couldn't run the request.
			if (pendingLength > 0)
				ApplyPendingLength();

			EnsureArraySize(CurrentBar + 1);
			TrackSessionsLive();

			// Fill any bars skipped since the last update, then the current bar.
			for (int idx = lastWrittenBar + 1; idx < CurrentBar; idx++)
				Step(idx);
			Step(CurrentBar);
			lastWrittenBar = CurrentBar;

			// Recording: each historical bar once the next one has started (the last one is
			// written when history completes).
			if (recRows != null && State == State.Historical)
				for (int idx = recLastBar + 1; idx < CurrentBar; idx++)
					RecordBar(idx);

			if (State == State.Realtime)
			{
				CheckAlerts();
				PushUi(IsFirstTickOfBar);
			}

			ColorCandle();
		}

		private void ColorCandle()
		{
			if (gradWindow != null)
				GradientUpdate();
		}

		// Candle colors: the hidden regression's value and sigma at this bar (the forming bar updates
		// live). Its own fixed settings, independent of the drawn regression: one bar count for the
		// whole chart (GradientDays sessions x the average bars per session, from the newest bar),
		// volume weighted, band width from volume-weighted residuals.
		private void GradientUpdate()
		{
			int idx = CurrentBar;
			var p = new GradPoint();
			int last = Bars.Count - 1;
			if (last != gradStableBar)
			{
				gradStableLen = SessionsToBarsRaw(GradientDays, last, false);
				gradStableBar = last;
			}
			int len = gradStableLen;
			if (len >= 2 && len <= idx + 1)
			{
				double y = Input.GetValueAt(idx);
				double w = (double)Bars.GetVolume(idx);
				bool reanchor = idx != gradWindow.End && sessionStartSet.Contains(idx);
				gradWindow.Advance(idx, len, y, w, reanchor);
				double reg, sd, slope;
				if (gradWindow.Compute(idx, true, true, out reg, out sd, out slope) && sd > 0.0)
				{
					p.Reg = reg;
					p.Sd = sd;
				}
			}
			else
				gradWindow.Invalidate();

			GradPoint[] cur = gradPoints;
			if (idx >= cur.Length)
			{
				var next = new GradPoint[Math.Max(idx + 1, cur.Length * 2)];
				Array.Copy(cur, next, cur.Length);
				next[idx] = p;
				gradPoints = next;
				return;
			}
			cur[idx] = p;
		}

		// Gradient mode: the color of one price — the middle color at the hidden regression, blending
		// to the up / down color at +/- GradientStdDevs sigma, and full color beyond.
		private SharpDX.Color4 GradientColorAt(GradPoint g, double price)
		{
			double span = GradientStdDevs * g.Sd;
			double f = span > 0.0 ? Math.Max(-1.0, Math.Min(1.0, (price - g.Reg) / span)) : 0.0;
			System.Windows.Media.Color a = gradMidColor, b = f >= 0 ? gradUpColor : gradDownColor;
			double t = Math.Abs(f);
			return new SharpDX.Color4(
				(float)((a.R + (b.R - a.R) * t) / 255.0),
				(float)((a.G + (b.G - a.G) * t) / 255.0),
				(float)((a.B + (b.B - a.B) * t) / 255.0), 1f);
		}

		// The brush for one candle: a vertical gradient from its high to its low with stops at the
		// high, the low, and wherever the regression and +/- GradientStdDevs sigma cross it (the blend
		// is linear between those, so that is exact). Cached per bar; a candle under one pixel tall
		// gets a shared solid brush instead. The returned brush is owned by the cache — don't dispose.
		private SharpDX.Direct2D1.Brush GetCandleBrush(ChartScale chartScale, GradPoint g, int index)
		{
			double high = Bars.GetHigh(index), low = Bars.GetLow(index);
			float yHigh = chartScale.GetYByValue(high), yLow = chartScale.GetYByValue(low);
			if (yLow - yHigh < 1f || !(high > low))
			{
				SharpDX.Color4 c = GradientColorAt(g, (high + low) / 2.0);
				if (dxCandleSolid == null)
					dxCandleSolid = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, c);
				else
					dxCandleSolid.Color = c;
				return dxCandleSolid;
			}

			CandleBrush cb;
			if (!candleBrushes.TryGetValue(index, out cb) || cb.High != high || cb.Low != low || cb.Reg != g.Reg || cb.Sd != g.Sd)
			{
				if (cb != null)
					cb.Dispose();
				cb = BuildCandleBrush(g, high, low);
				candleBrushes[index] = cb;
			}
			cb.Grad.StartPoint = new Vector2(0f, yHigh);
			cb.Grad.EndPoint = new Vector2(0f, yLow);
			return cb.Grad;
		}

		private CandleBrush BuildCandleBrush(GradPoint g, double high, double low)
		{
			double span = GradientStdDevs * g.Sd;
			var prices = new List<double>(5) { high, low };
			foreach (double level in new[] { g.Reg, g.Reg + span, g.Reg - span })
				if (level < high && level > low)
					prices.Add(level);
			prices.Sort((a, b) => b.CompareTo(a));	// high first = top of the gradient

			double range = high - low;
			var gs = new SharpDX.Direct2D1.GradientStop[prices.Count];
			for (int k = 0; k < prices.Count; k++)
				gs[k] = new SharpDX.Direct2D1.GradientStop
				{
					Position = (float)Math.Max(0.0, Math.Min(1.0, (high - prices[k]) / range)),
					Color = GradientColorAt(g, prices[k])
				};
			var cb = new CandleBrush { High = high, Low = low, Reg = g.Reg, Sd = g.Sd };
			cb.Stops = new SharpDX.Direct2D1.GradientStopCollection(RenderTarget, gs);
			cb.Grad = new SharpDX.Direct2D1.LinearGradientBrush(RenderTarget,
				new SharpDX.Direct2D1.LinearGradientBrushProperties { StartPoint = new Vector2(0f, 0f), EndPoint = new Vector2(0f, 1f) },
				cb.Stops);
			return cb;
		}

		// Keeps the candle brush cache near the visible range.
		private void PruneCandleBrushes(int from, int to)
		{
			int visible = Math.Max(1, to - from + 1);
			if (candleBrushes.Count <= Math.Max(1024, 4 * visible))
				return;
			var stale = new List<int>();
			foreach (KeyValuePair<int, CandleBrush> kv in candleBrushes)
				if (kv.Key < from - visible || kv.Key > to + visible)
					stale.Add(kv.Key);
			foreach (int k in stale)
			{
				candleBrushes[k].Dispose();
				candleBrushes.Remove(k);
			}
		}

		private void DisposeCandleBrushes()
		{
			foreach (CandleBrush cb in candleBrushes.Values)
				cb.Dispose();
			candleBrushes.Clear();
			if (dxCandleSolid != null) { dxCandleSolid.Dispose(); dxCandleSolid = null; }
		}

		private static System.Windows.Media.Color ColorOf(System.Windows.Media.Brush brush, System.Windows.Media.Color fallback)
		{
			var scb = brush as System.Windows.Media.SolidColorBrush;
			return scb != null ? scb.Color : fallback;
		}

		#endregion

		#region Alerts

		// Realtime only, data thread: every armed line against the last price, tick to tick.
		private void CheckAlerts()
		{
			if (armedKeys.Length == 0)
				return;

			SeriesBuffer buf = buffer;
			double reg = buf.Reg[CurrentBar];
			double sd = buf.Std[CurrentBar];
			if (double.IsNaN(reg) || double.IsNaN(sd) || sd <= 0.0)
				return;

			double price = Close[0];
			double tick = Instrument != null && Instrument.MasterInstrument != null ? Instrument.MasterInstrument.TickSize : 0.0;
			double nearDist = AlertApproachTicks > 0 && tick > 0.0 ? AlertApproachTicks * tick + tick * 1e-6 : 0.0;

			List<PendingAlert> fired = null;
			lock (alertLock)
			{
				List<string> disarm = null;
				foreach (ArmedLine a in armedLines.Values)
				{
					double level = reg + a.Mult * sd;
					int side = price >= level ? 1 : -1;
					bool near = nearDist > 0.0 && Math.Abs(price - level) <= nearDist;

					string how = null;
					int direction = 0;
					if (a.LastSide != 0)	// first tick after arming only records where price is
					{
						if (side != a.LastSide)
						{
							how = side > 0 ? "crossed up through" : "crossed down through";
							direction = side;
						}
						else if (near && !a.WasNear)
							how = "is within " + AlertApproachTicks + (AlertApproachTicks == 1 ? " tick of" : " ticks of");
					}
					a.LastSide = side;
					a.WasNear = near;

					if (how == null)
						continue;
					if (fired == null)
						fired = new List<PendingAlert>();
					fired.Add(new PendingAlert
					{
						Key = a.Key,
						Direction = direction,
						Message = string.Format("{0}: price {1} the {2} line at {3}",
							Instrument != null ? Instrument.FullName : Name, how, LineName(a.Mult), FormatPrice(level))
					});
					if (AlertOneShot)
					{
						if (disarm == null)
							disarm = new List<string>();
						disarm.Add(a.Key);
					}
				}
				if (disarm != null)
				{
					foreach (string key in disarm)
						armedLines.Remove(key);
					RebuildArmedKeys();
				}
			}

			if (fired == null)
				return;
			foreach (PendingAlert pa in fired)
				Alert("VWLRB2|" + pa.Key, Priority.High, pa.Message, ResolveSoundPath(), AlertRearmSeconds,
					pa.Direction > 0 ? System.Windows.Media.Brushes.SeaGreen
					: pa.Direction < 0 ? System.Windows.Media.Brushes.Firebrick
					: System.Windows.Media.Brushes.DarkGoldenrod,
					System.Windows.Media.Brushes.White);
			ForceRefresh();	// the marker of a one-shot line goes away
		}

		// Bare file names resolve to NinjaTrader's sounds folder.
		private string ResolveSoundPath()
		{
			string sound = AlertSound;
			if (string.IsNullOrWhiteSpace(sound))
				return string.Empty;
			if (System.IO.Path.IsPathRooted(sound))
				return sound;
			return System.IO.Path.Combine(NinjaTrader.Core.Globals.InstallDir, "sounds", sound);
		}

		// UI thread (Alert Click on a line): arm it, or disarm it if it already is.
		private bool ToggleAlert(LineRef line)
		{
			bool armed;
			lock (alertLock)
			{
				if (armedLines.Remove(line.Key))
					armed = false;
				else
				{
					armedLines[line.Key] = new ArmedLine { Key = line.Key, Mult = line.Mult };
					armed = true;
				}
				RebuildArmedKeys();
			}
			return armed;
		}

		// Call under alertLock.
		private void RebuildArmedKeys()
		{
			var keys = new string[armedLines.Count];
			armedLines.Keys.CopyTo(keys, 0);
			armedKeys = keys;
		}

		// Drops armed lines that are not drawn with the current settings.
		private void PruneArmedLines()
		{
			lock (alertLock)
			{
				if (armedLines.Count == 0)
					return;
				var keep = new HashSet<string>();
				foreach (LineRef l in plotLines)
					keep.Add(l.Key);
				var drop = new List<string>();
				foreach (string key in armedLines.Keys)
					if (!keep.Contains(key))
						drop.Add(key);
				foreach (string key in drop)
					armedLines.Remove(key);
				RebuildArmedKeys();
			}
		}

		private bool AlertModifierHeld(ModifierKeys mods)
		{
			switch (AlertClick)
			{
				case VwlrbV2ClickModifier.Shift:     return mods == ModifierKeys.Shift;
				case VwlrbV2ClickModifier.Alt:       return mods == ModifierKeys.Alt;
				case VwlrbV2ClickModifier.CtrlShift: return mods == (ModifierKeys.Control | ModifierKeys.Shift);
				default:                             return mods == ModifierKeys.Control;
			}
		}

		private static string LineName(double mult)
		{
			return mult == 0.0 ? "regression" : MultiplierToName(mult);
		}

		#endregion

		#region Series

		// Computes one bar through the shared engine and stores it everywhere.
		private void Step(int idx)
		{
			SeriesBuffer buf = buffer;
			double reg = double.NaN, sd = double.NaN, slope = double.NaN, z = double.NaN;

			int len = EffectiveLength(idx);
			if (len >= 2)
			{
				double y = Input.GetValueAt(idx);
				double w = VolumeWeighted ? (double)Bars.GetVolume(idx) : 1.0;
				// Re-anchor at each session start to cap floating-point drift.
				bool reanchor = idx != window.End && sessionStartSet.Contains(idx);
				window.Advance(idx, len, y, w, reanchor);
				if (window.Compute(idx, VolumeWeighted, WeightedStdDev, out reg, out sd, out slope))
					z = sd > 0.0 ? (y - reg) / sd : double.NaN;
			}
			else
			{
				window.Invalidate();
			}

			buf.Reg[idx] = reg;
			buf.Std[idx] = sd;
			buf.Slope[idx] = slope;

			if (idx == CurrentBar)
				lastZ = z;

			int ago = CurrentBar - idx;
			if (ago >= 0)
			{
				SetOrReset(regSeries, ago, reg);
				SetOrReset(stdDevSeries, ago, sd);
				SetOrReset(zScoreSeries, ago, z);

				// Marker plots: one per visible line. Only recent bars are kept (markers use
				// the latest value; the Data Box shows the last 256 bars).
				if (ago < MarkerPlotBars)
				{
					// Rounded to the instrument's tick size so markers show tradable prices.
					// Lines, alerts and the strategy series keep full precision.
					// Our plots are always the LAST entries in Values. After a workspace restore,
					// Values can be shorter than Plots (restored plots have no value series), so
					// index from the end — v2.3.0 indexed from Plots.Length and crashed on bar 0
					// at startup, which disabled the indicator until "Reload NinjaScript".
					int baseIdx = Values.Length - plotLines.Count;
					if (baseIdx >= 0)
					{
						bool valid = !double.IsNaN(reg) && !double.IsNaN(sd);
						MasterInstrument mi = Instrument != null ? Instrument.MasterInstrument : null;
						for (int p = 0; p < plotLines.Count; p++)
						{
							double v = valid ? reg + plotLines[p].Mult * sd : double.NaN;
							if (mi != null && !double.IsNaN(v))
								v = mi.RoundToTickSize(v);
							SetOrReset(Values[baseIdx + p], ago, v);
						}
					}
				}
			}
		}

		private static void SetOrReset(Series<double> series, int barsAgo, double value)
		{
			if (double.IsNaN(value))
				series.Reset(barsAgo);
			else
				series[barsAgo] = value;
		}

		// Recomputes the entire trail in one O(bars) pass through the same engine.
		// Must run on the data thread (OnBarUpdate or TriggerCustomEvent).
		private void RebuildSeries()
		{
			if (CurrentBar < 0)
				return;

			EnsureArraySize(CurrentBar + 1);
			window.Invalidate();
			perBarRawCacheIdx = -1;

			for (int idx = 0; idx <= CurrentBar; idx++)
				Step(idx);

			lastWrittenBar = CurrentBar;
		}

		private void EnsureArraySize(int needed)
		{
			SeriesBuffer cur = buffer;
			if (cur != null && cur.Size >= needed)
				return;

			int newSize = Math.Max(needed, cur != null ? cur.Size * 2 : 0);
			if (newSize < 4096)
				newSize = 4096;

			var next = new SeriesBuffer
			{
				Reg = new double[newSize],
				Std = new double[newSize],
				Slope = new double[newSize],
				Size = newSize
			};
			int copied = 0;
			if (cur != null)
			{
				Array.Copy(cur.Reg, next.Reg, cur.Size);
				Array.Copy(cur.Std, next.Std, cur.Size);
				Array.Copy(cur.Slope, next.Slope, cur.Size);
				copied = cur.Size;
			}
			for (int i = copied; i < newSize; i++)
			{
				next.Reg[i] = double.NaN;
				next.Std[i] = double.NaN;
				next.Slope[i] = double.NaN;
			}
			buffer = next;
		}

		#endregion

		#region Window length

		// Bars actually used at idx: 0 when no valid window. Each bar's window is sized only
		// from data up to that bar (causal), so a bar's lines never change once it has closed.
		// A raw length larger than the bars available means "not enough history" — NaN, or
		// an expanding partial window when AllowPartialWindow is on.
		private int EffectiveLength(int idx)
		{
			if (idx != perBarRawCacheIdx || Length != perBarRawCacheLength)
			{
				perBarRawCache = RawLengthAtBar(idx, true);
				perBarRawCacheIdx = idx;
				perBarRawCacheLength = Length;
			}
			int raw = perBarRawCache;

			if (raw > idx + 1)
			{
				if (!AllowPartialWindow)
					return 0;
				raw = idx + 1;
			}
			return raw >= 2 ? raw : 0;
		}

		private int RawLengthAtBar(int barIndex, bool causal)
		{
			int maxBar = Math.Min(barIndex, Bars.Count - 1);
			if (maxBar < 0)
				return int.MaxValue / 2;

			switch (LengthMode)
			{
				case VwlrbV2LengthUnit.Bars:     return Math.Max(2, Length);
				case VwlrbV2LengthUnit.Sessions: return SessionsToBarsRaw(Length, maxBar, causal);
				default:                         return CalendarDaysToBarsRaw(Length, maxBar);
			}
		}

		private int CalendarDaysToBarsRaw(int days, int maxBar)
		{
			DateTime cutoff = Bars.GetTime(maxBar).AddDays(-days);
			if (Bars.GetTime(0) > cutoff)
				return maxBar + 2;	// history doesn't reach back far enough

			// First bar at or after the cutoff
			int lo = 0, hi = maxBar;
			while (lo < hi)
			{
				int mid = lo + (hi - lo) / 2;
				if (Bars.GetTime(mid) < cutoff)
					lo = mid + 1;
				else
					hi = mid;
			}
			return Math.Max(2, maxBar - lo + 1);
		}

		// Average bars/session over up to 60 recent sessions x requested sessions — one
		// fixed-length sliding window (pinning to session starts produced a sawtooth in v1).
		private int SessionsToBarsRaw(int sessions, int maxBar, bool causal)
		{
			int count = causal ? CountAtOrBefore(sessionStartBars, maxBar) : sessionStartBars.Count;
			if (count < 2)
				return maxBar + 2;

			// Skip the first loaded session when possible — it's often partial.
			int firstUsable = count >= 3 ? 1 : 0;
			int sample = Math.Min(count - 1 - firstUsable, 60);
			int fromIdx = count - 1 - sample;
			double avgBarsPerSession = (double)(sessionStartBars[count - 1] - sessionStartBars[fromIdx]) / sample;

			return Math.Max(2, (int)Math.Round(avgBarsPerSession * Math.Max(1, sessions)));
		}

		// Number of entries <= value in an ascending list.
		private static int CountAtOrBefore(List<int> sorted, int value)
		{
			int lo = 0, hi = sorted.Count;
			while (lo < hi)
			{
				int mid = lo + (hi - lo) / 2;
				if (sorted[mid] <= value)
					lo = mid + 1;
				else
					hi = mid;
			}
			return lo;
		}

		private void PrescanSessions()
		{
			sessionStartBars.Clear();
			sessionStartSet.Clear();
			sessionIterator = new SessionIterator(Bars);
			lastScannedBar = -1;
			ScanSessionsThrough(Bars.Count - 1);
		}

		private void TrackSessionsLive()
		{
			if (CurrentBar > lastScannedBar)
				ScanSessionsThrough(CurrentBar);
		}

		// SessionIterator only supports sequential forward calls, so each bar is visited once.
		private void ScanSessionsThrough(int lastBar)
		{
			if (sessionIterator == null)
				return;
			for (int i = lastScannedBar + 1; i <= lastBar; i++)
			{
				DateTime t = Bars.GetTime(i);
				if (sessionIterator.IsNewSession(t, true) || sessionStartBars.Count == 0)
				{
					sessionIterator.GetNextSession(t, true);
					sessionStartBars.Add(i);
					sessionStartSet.Add(i);
				}
			}
			if (lastBar > lastScannedBar)
				lastScannedBar = lastBar;
		}

		#endregion

		#region Length changes (thread hand-off)

		// UI thread: record the request and ask NinjaTrader to run it on the data thread.
		// All calculation state is owned by the data thread — v1 mutated it from the UI
		// thread, racing OnBarUpdate and freezing the chart during the rebuild.
		private void RequestLength(int value)
		{
			int clamped = ClampLength(value);
			SetLengthText(clamped);
			if (clamped == Length && pendingLength <= 0)
				return;

			pendingLength = clamped;
			try
			{
				TriggerCustomEvent(o => ApplyPendingLength(), null);
			}
			catch (Exception ex)
			{
				// Not fatal — OnBarUpdate applies it on the next tick.
				if (DebugLogging)
					Print("VolWLinRegBandsV2: TriggerCustomEvent failed, applying on next tick — " + ex.Message);
			}
		}

		// Data thread (TriggerCustomEvent callback or top of OnBarUpdate).
		private void ApplyPendingLength()
		{
			int requested = pendingLength;
			if (requested <= 0)
				return;
			pendingLength = 0;

			if (requested != Length)
			{
				Length = requested;
				RebuildSeries();
			}
			PushUi(true);
			ForceRefresh();
		}

		private static int ClampLength(int value)
		{
			if (value < 1)
				return 1;
			if (value > 99999)
				return 99999;
			return value;
		}

		// Data thread: optionally recompute the info text, then hand everything to the UI
		// thread. Tick-level pushes (z-score only) are throttled to 4/sec.
		private void PushUi(bool refreshInfo)
		{
			if (refreshInfo)
			{
				string warning;
				uiInfoText = BuildInfoText(out warning);
				uiWarningText = warning;
				// Shown on the chart only when nothing can be drawn (partial window off).
				chartWarning = !string.IsNullOrEmpty(warning) && !AllowPartialWindow ? warning : null;
			}

			ChartControl chartControl = ChartControl;
			if (!ShowUiBox || chartControl == null)
				return;

			DateTime now = DateTime.UtcNow;
			if (!refreshInfo && (now - lastUiPushUtc).TotalMilliseconds < 250)
				return;
			lastUiPushUtc = now;

			string info = uiInfoText;
			string warn = uiWarningText;
			double z = lastZ;
			chartControl.Dispatcher.InvokeAsync(() => ApplyUiTexts(info, warn, z));
		}

		// Data thread (reads sessionStartBars).
		private string BuildInfoText(out string warning)
		{
			warning = string.Empty;
			if (Bars == null || Bars.Count < 2)
				return string.Empty;

			int last = Bars.Count - 1;
			int raw = RawLengthAtBar(last, true);
			int available = last + 1;
			int barCount = Math.Min(raw, available);

			string info;
			if (LengthMode == VwlrbV2LengthUnit.Bars)
			{
				// In Bars mode the typed value IS the bar count — show what it spans instead.
				int startBar = Math.Max(0, last - barCount + 1);
				int days = Math.Max(1, (int)Math.Ceiling((Bars.GetTime(last) - Bars.GetTime(startBar)).TotalDays));
				int sessions = Math.Max(1, CountAtOrBefore(sessionStartBars, last) - CountAtOrBefore(sessionStartBars, startBar) + 1);
				info = "≈ " + sessions + (sessions == 1 ? " session, " : " sessions, ")
					+ days + (days == 1 ? " day" : " days");
			}
			else
			{
				info = barCount + (barCount == 1 ? " bar" : " bars");
			}

			if (raw > available)
			{
				double loadedDays = (Bars.GetTime(last) - Bars.GetTime(0)).TotalDays;
				warning = string.Format("Not enough history: needs {0}; chart has {1} bars ({2:0} days). {3}",
					NeedText(raw), available, loadedDays,
					AllowPartialWindow ? "Showing a partial window." : "Load more days or enable Allow Partial Window.");
			}
			return info;
		}

		private string NeedText(int rawBars)
		{
			switch (LengthMode)
			{
				case VwlrbV2LengthUnit.CalendarDays: return Length + " calendar days";
				case VwlrbV2LengthUnit.Sessions:     return Length + " sessions";
				default:                             return rawBars + " bars";
			}
		}

		#endregion

		#region On-chart length box (UI thread)

		private void AddLengthUi()
		{
			if (lengthUiAdded || ChartControl == null)
				return;
			UserControlCollection.Add(CreateLengthUi());
			lengthUiAdded = true;
		}

		private void RemoveLengthUi()
		{
			if (!lengthUiAdded)
				return;

			if (lengthTextBox != null)
			{
				lengthTextBox.PreviewTextInput -= LengthTextBoxOnPreviewTextInput;
				lengthTextBox.PreviewKeyDown -= LengthTextBoxOnPreviewKeyDown;
				lengthTextBox.PreviewMouseWheel -= LengthTextBoxOnPreviewMouseWheel;
				lengthTextBox.LostKeyboardFocus -= LengthTextBoxOnLostKeyboardFocus;
				DataObject.RemovePastingHandler(lengthTextBox, LengthTextBoxOnPaste);
			}
			if (lengthMinusButton != null)
				lengthMinusButton.Click -= LengthMinusButtonOnClick;
			if (lengthPlusButton != null)
				lengthPlusButton.Click -= LengthPlusButtonOnClick;
			if (lengthApplyButton != null)
				lengthApplyButton.Click -= LengthApplyButtonOnClick;

			UserControlCollection.Remove(lengthUiRoot);
			lengthUiRoot = null;
			lengthMinusButton = null;
			lengthPlusButton = null;
			lengthApplyButton = null;
			lengthTextBox = null;
			lengthInfoLabel = null;
			zScoreLabel = null;
			warningLabel = null;
			lengthUiAdded = false;
		}

		private FrameworkElement CreateLengthUi()
		{
			if (lengthUiRoot != null)
				return lengthUiRoot;

			var background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(255, 20, 20, 20));
			background.Freeze();
			var borderBrush = Application.Current.TryFindResource("BorderThinBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.DimGray;

			lengthMinusButton = CreateBoxButton("-");
			lengthMinusButton.Click += LengthMinusButtonOnClick;

			lengthTextBox = new TextBox
			{
				FontSize = 16,
				Text = ClampLength(Length).ToString(),
				Width = 72,
				Height = 24,
				MaxLength = MaxLengthDigits,
				Margin = new Thickness(0, 0, 4, 0),
				VerticalContentAlignment = VerticalAlignment.Center,
				HorizontalContentAlignment = HorizontalAlignment.Center,
				TextAlignment = TextAlignment.Center
			};
			lengthTextBox.PreviewTextInput += LengthTextBoxOnPreviewTextInput;
			lengthTextBox.PreviewKeyDown += LengthTextBoxOnPreviewKeyDown;
			lengthTextBox.PreviewMouseWheel += LengthTextBoxOnPreviewMouseWheel;
			lengthTextBox.LostKeyboardFocus += LengthTextBoxOnLostKeyboardFocus;
			DataObject.AddPastingHandler(lengthTextBox, LengthTextBoxOnPaste);

			lengthPlusButton = CreateBoxButton("+");
			lengthPlusButton.Click += LengthPlusButtonOnClick;

			lengthApplyButton = CreateBoxButton("✔");
			lengthApplyButton.Click += LengthApplyButtonOnClick;

			lengthInfoLabel = new TextBlock
			{
				FontSize = 12,
				Foreground = System.Windows.Media.Brushes.DarkGray,
				VerticalAlignment = VerticalAlignment.Center,
				Margin = new Thickness(2, 0, 8, 0),
				Text = uiInfoText
			};

			zScoreLabel = new TextBlock
			{
				FontSize = 12,
				Foreground = System.Windows.Media.Brushes.LightGray,
				VerticalAlignment = VerticalAlignment.Center,
				Text = "z —"
			};

			warningLabel = new TextBlock
			{
				FontSize = 11,
				Foreground = System.Windows.Media.Brushes.Orange,
				TextWrapping = TextWrapping.Wrap,
				MaxWidth = 380,
				Margin = new Thickness(0, 3, 0, 0),
				Visibility = System.Windows.Visibility.Collapsed
			};

			var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
			row.Children.Add(lengthMinusButton);
			row.Children.Add(lengthTextBox);
			row.Children.Add(lengthPlusButton);
			row.Children.Add(lengthApplyButton);
			row.Children.Add(lengthInfoLabel);
			row.Children.Add(zScoreLabel);

			var content = new StackPanel { Orientation = Orientation.Vertical };
			content.Children.Add(row);
			content.Children.Add(warningLabel);

			var border = new Border
			{
				Background = background,
				BorderBrush = borderBrush,
				BorderThickness = new Thickness(1),
				Padding = new Thickness(4, 3, 4, 3),
				Child = content,
				ToolTip = "VolWLinRegBands v" + Version + "\nEnter or ✔ applies, Esc reverts\nUp/Down arrows or mouse wheel step by Length Increment"
			};

			bool right = UiCorner == VwlrbV2UiCorner.BottomRight || UiCorner == VwlrbV2UiCorner.TopRight;
			bool top = UiCorner == VwlrbV2UiCorner.TopLeft || UiCorner == VwlrbV2UiCorner.TopRight;
			lengthUiRoot = new Grid
			{
				HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
				VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom,
				Margin = new Thickness(right ? 0 : UiOffsetX, top ? UiOffsetY : 0, right ? UiOffsetX : 0, top ? 0 : UiOffsetY)
			};
			lengthUiRoot.Children.Add(border);
			return lengthUiRoot;
		}

		// Buttons don't take focus, so clicking them doesn't trigger the text box's
		// apply-on-focus-loss.
		private static Button CreateBoxButton(string content)
		{
			return new Button
			{
				Content = content,
				FontSize = 16,
				MinWidth = 24,
				MinHeight = 24,
				Focusable = false,
				Padding = new Thickness(3, 0, 3, 0),
				Margin = new Thickness(0, 0, 4, 0),
				VerticalContentAlignment = VerticalAlignment.Center,
				HorizontalContentAlignment = HorizontalAlignment.Center
			};
		}

		private void ApplyUiTexts(string info, string warning, double z)
		{
			if (lengthInfoLabel != null)
				lengthInfoLabel.Text = info ?? string.Empty;

			if (zScoreLabel != null)
			{
				if (double.IsNaN(z))
				{
					zScoreLabel.Text = "z —";
					zScoreLabel.Foreground = System.Windows.Media.Brushes.LightGray;
				}
				else
				{
					zScoreLabel.Text = "z " + z.ToString("+0.00;-0.00;0.00");
					double az = Math.Abs(z);
					zScoreLabel.Foreground = az >= 2.0 ? System.Windows.Media.Brushes.OrangeRed
						: az >= 1.0 ? System.Windows.Media.Brushes.Gold
						: System.Windows.Media.Brushes.LightGray;
				}
			}

			if (warningLabel != null)
			{
				warningLabel.Text = warning ?? string.Empty;
				warningLabel.Visibility = string.IsNullOrEmpty(warning) ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
			}
		}

		private void LengthMinusButtonOnClick(object sender, RoutedEventArgs e)
		{
			SetLengthText(ClampLength(GetTextBoxValue() - IncrementValue));
		}

		private void LengthPlusButtonOnClick(object sender, RoutedEventArgs e)
		{
			SetLengthText(ClampLength(GetTextBoxValue() + IncrementValue));
		}

		private void LengthApplyButtonOnClick(object sender, RoutedEventArgs e)
		{
			RequestLength(GetTextBoxValue());
		}

		private int GetTextBoxValue()
		{
			int v;
			if (lengthTextBox != null && int.TryParse(lengthTextBox.Text, out v))
				return v;
			return Length;
		}

		private void SetLengthText(int value)
		{
			if (lengthTextBox != null)
				lengthTextBox.Text = value.ToString();
		}

		// Apply a typed value when focus leaves the box (v1 silently dropped it).
		private void LengthTextBoxOnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
		{
			int v;
			int effective = pendingLength > 0 ? pendingLength : Length;
			if (lengthTextBox != null && int.TryParse(lengthTextBox.Text, out v) && ClampLength(v) != effective)
				RequestLength(v);
			else
				SetLengthText(effective);
		}

		private void LengthTextBoxOnPreviewTextInput(object sender, TextCompositionEventArgs e)
		{
			// All character insertion is done manually in PreviewKeyDown.
			e.Handled = true;
		}

		private void LengthTextBoxOnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
		{
			// Handled so the chart doesn't scroll while stepping the value.
			e.Handled = true;
			int step = e.Delta > 0 ? IncrementValue : -IncrementValue;
			SetLengthText(ClampLength(GetTextBoxValue() + step));
		}

		private void LengthTextBoxOnPreviewKeyDown(object sender, KeyEventArgs e)
		{
			// Every key is marked handled so chart hotkeys never fire while typing.
			e.Handled = true;
			if (lengthTextBox == null)
				return;

			ModifierKeys mods = System.Windows.Input.Keyboard.Modifiers;
			bool ctrl = (mods & ModifierKeys.Control) != 0;
			bool shift = (mods & ModifierKeys.Shift) != 0;

			switch (e.Key)
			{
				case Key.Escape:
					SetLengthText(Length);
					System.Windows.Input.Keyboard.ClearFocus();
					return;
				case Key.Enter:
					RequestLength(GetTextBoxValue());
					System.Windows.Input.Keyboard.ClearFocus();
					return;
				case Key.Up:
					SetLengthText(ClampLength(GetTextBoxValue() + IncrementValue));
					lengthTextBox.CaretIndex = lengthTextBox.Text.Length;
					return;
				case Key.Down:
					SetLengthText(ClampLength(GetTextBoxValue() - IncrementValue));
					lengthTextBox.CaretIndex = lengthTextBox.Text.Length;
					return;
				case Key.Back:
					DeleteText(true);
					return;
				case Key.Delete:
					DeleteText(false);
					return;
				case Key.Left:
					if (lengthTextBox.CaretIndex > 0)
						lengthTextBox.CaretIndex--;
					return;
				case Key.Right:
					if (lengthTextBox.CaretIndex < (lengthTextBox.Text ?? string.Empty).Length)
						lengthTextBox.CaretIndex++;
					return;
				case Key.Home:
					lengthTextBox.CaretIndex = 0;
					return;
				case Key.End:
					lengthTextBox.CaretIndex = (lengthTextBox.Text ?? string.Empty).Length;
					return;
			}

			if (ctrl)
			{
				if (e.Key == Key.A)
					lengthTextBox.SelectAll();
				else if (e.Key == Key.C)
					CopySelection(false);
				else if (e.Key == Key.X)
					CopySelection(true);
				else if (e.Key == Key.V)
					PasteFromClipboard();
				return;
			}

			// Shift+digit types a symbol, not a digit (v1 inserted the digit).
			if (shift)
				return;

			char? digit = KeyToDigit(e.Key);
			if (digit.HasValue)
				InsertDigits(digit.Value.ToString());
		}

		private static char? KeyToDigit(Key key)
		{
			if (key >= Key.D0 && key <= Key.D9)
				return (char)('0' + (key - Key.D0));
			if (key >= Key.NumPad0 && key <= Key.NumPad9)
				return (char)('0' + (key - Key.NumPad0));
			return null;
		}

		// Inserts only the digit characters of 'text' at the caret, respecting the max length.
		private void InsertDigits(string text)
		{
			if (lengthTextBox == null || string.IsNullOrEmpty(text))
				return;

			var digits = new System.Text.StringBuilder();
			foreach (char c in text)
				if (c >= '0' && c <= '9')
					digits.Append(c);
			if (digits.Length == 0)
				return;

			string current = lengthTextBox.Text ?? string.Empty;
			int selStart = lengthTextBox.SelectionStart;
			int selLen = lengthTextBox.SelectionLength;
			int room = MaxLengthDigits - (current.Length - selLen);
			if (room <= 0)
				return;

			string insert = digits.ToString();
			if (insert.Length > room)
				insert = insert.Substring(0, room);

			lengthTextBox.Text = current.Substring(0, selStart) + insert + current.Substring(selStart + selLen);
			lengthTextBox.CaretIndex = selStart + insert.Length;
		}

		private void DeleteText(bool backspace)
		{
			string text = lengthTextBox.Text ?? string.Empty;
			int selStart = lengthTextBox.SelectionStart;
			int selLen = lengthTextBox.SelectionLength;

			if (selLen > 0)
			{
				lengthTextBox.Text = text.Remove(selStart, selLen);
				lengthTextBox.CaretIndex = selStart;
			}
			else if (backspace && selStart > 0)
			{
				lengthTextBox.Text = text.Remove(selStart - 1, 1);
				lengthTextBox.CaretIndex = selStart - 1;
			}
			else if (!backspace && selStart < text.Length)
			{
				lengthTextBox.Text = text.Remove(selStart, 1);
				lengthTextBox.CaretIndex = selStart;
			}
		}

		private void CopySelection(bool cut)
		{
			string selected = lengthTextBox.SelectionLength > 0 ? lengthTextBox.SelectedText : lengthTextBox.Text;
			if (string.IsNullOrEmpty(selected))
				return;
			try
			{
				Clipboard.SetText(selected);
			}
			catch
			{
				return;	// clipboard can be locked by another process
			}
			if (cut && lengthTextBox.SelectionLength > 0)
				DeleteText(true);
		}

		private void PasteFromClipboard()
		{
			try
			{
				if (Clipboard.ContainsText())
					InsertDigits(Clipboard.GetText());
			}
			catch
			{
				// clipboard can be locked by another process
			}
		}

		// Covers paste from the context menu: cancel the raw paste and insert digits only.
		private void LengthTextBoxOnPaste(object sender, DataObjectPastingEventArgs e)
		{
			string text = e.SourceDataObject.GetDataPresent(DataFormats.Text, true)
				? e.SourceDataObject.GetData(DataFormats.Text) as string
				: null;
			e.CancelCommand();
			InsertDigits(text);
		}

		#endregion

		#region Recording

		// One row per closed bar: exactly the regression and sigma this instance draws with.
		private void RecordBar(int idx)
		{
			recLastBar = idx;
			SeriesBuffer buf = buffer;
			if (buf == null || idx >= buf.Reg.Length)
				return;
			double reg = buf.Reg[idx], sd = buf.Std[idx];
			if (double.IsNaN(reg) || double.IsInfinity(reg) || double.IsNaN(sd) || !(sd > 0.0))
				return;
			System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
			recRows.Append(Bars.GetTime(idx).ToString("yyyy-MM-dd HH:mm:ss", inv)).Append(',')
				.Append(Bars.GetOpen(idx).ToString("R", inv)).Append(',')
				.Append(Bars.GetHigh(idx).ToString("R", inv)).Append(',')
				.Append(Bars.GetLow(idx).ToString("R", inv)).Append(',')
				.Append(Bars.GetClose(idx).ToString("R", inv)).Append(',')
				.Append(Bars.GetVolume(idx).ToString(inv)).Append(',')
				.Append(reg.ToString("R", inv)).Append(',')
				.Append(sd.ToString("R", inv)).Append(',')
				.Append(sessionStartSet.Contains(idx) ? '1' : '0').Append('\n');
			recCount++;
		}

		private void WriteRecording()
		{
			for (int idx = recLastBar + 1; idx <= CurrentBar; idx++)
				RecordBar(idx);
			System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
			try
			{
				string folder = System.IO.Path.Combine(NinjaTrader.Core.Globals.UserDataDir, "LineStudy");
				System.IO.Directory.CreateDirectory(folder);
				string hours = Bars.TradingHours != null ? Bars.TradingHours.Name : string.Empty;
				string hoursTag = hours.IndexOf("ETH", StringComparison.OrdinalIgnoreCase) >= 0 ? "ETH"
					: hours.IndexOf("RTH", StringComparison.OrdinalIgnoreCase) >= 0 ? "RTH"
					: string.IsNullOrWhiteSpace(hours) ? "NoHours" : hours.Replace(' ', '-');
				string name = Instrument.MasterInstrument.Name + "_" + BarsPeriod.Value + BarsPeriod.BarsPeriodType + "_" + hoursTag;
				if (!string.IsNullOrWhiteSpace(RecordTag))
					name += "_" + RecordTag.Trim();
				foreach (char c in System.IO.Path.GetInvalidFileNameChars())
					name = name.Replace(c, '_');

				string barsPath = System.IO.Path.Combine(folder, name + "_bars.csv");
				System.IO.File.WriteAllText(barsPath, "time,open,high,low,close,volume,reg,sd,session_start\n" + recRows,
					new System.Text.UTF8Encoding(false));

				// The visible lines, in sigma from the regression (line price = reg + sigma x sd).
				double[] mults = VisibleLineMultipliers();
				var lines = new System.Text.StringBuilder();
				foreach (double m in mults)
					lines.Append(lines.Length > 0 ? "," : "").Append(m.ToString("0.######", inv));

				var meta = new System.Text.StringBuilder();
				meta.Append("source=VolWLinRegBandsV2 v").Append(Version).Append('\n');
				meta.Append("exported=").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", inv)).Append('\n');
				meta.Append("instrument=").Append(Instrument.FullName).Append('\n');
				meta.Append("tick_size=").Append(Instrument.MasterInstrument.TickSize.ToString("R", inv)).Append('\n');
				meta.Append("period=").Append(BarsPeriod.Value).Append(' ').Append(BarsPeriod.BarsPeriodType).Append('\n');
				meta.Append("trading_hours=").Append(hours).Append('\n');
				meta.Append("length=").Append(Length).Append(' ').Append(LengthMode).Append('\n');
				meta.Append("sd_bands=").Append(StdDevBands).Append('\n');
				meta.Append("band_side=").Append(BandSide).Append('\n');
				meta.Append("volume_weighted=").Append(VolumeWeighted).Append('\n');
				meta.Append("weighted_band_width=").Append(WeightedStdDev).Append('\n');
				meta.Append("no_look_ahead=True\n");
				meta.Append("allow_partial_window=").Append(AllowPartialWindow).Append('\n');
				meta.Append("grid=").Append(LineGrid).Append('\n');
				meta.Append("shown=regression ").Append(RegressionLineVisible).Append(", whole ").Append(WholeLineVisible)
					.Append(", 1/2 ").Append(HalfLineVisible);
				if (LineGrid != VwlrbV2LineGrid.Fourths)
					meta.Append(", 1/3 ").Append(ThirdLineVisible).Append(", 1/6 ").Append(SixthLineVisible).Append(", 1/12 ").Append(TwelfthLineVisible);
				if (LineGrid != VwlrbV2LineGrid.Thirds)
					meta.Append(", 1/4 ").Append(QuarterLineVisible).Append(", 1/8 ").Append(EighthLineVisible);
				meta.Append('\n');
				meta.Append("lines_sigma=").Append(lines).Append('\n');
				meta.Append("bars=").Append(recCount).Append('\n');
				System.IO.File.WriteAllText(System.IO.Path.Combine(folder, name + "_meta.txt"), meta.ToString(),
					new System.Text.UTF8Encoding(false));

				Print(string.Format(inv, "VolWLinRegBandsV2: recorded {0:N0} bars and {1} lines to {2}", recCount, mults.Length, barsPath));
			}
			catch (Exception ex)
			{
				Print("VolWLinRegBandsV2: recording failed: " + ex);
			}
			recRows = null;
		}

		#endregion

		#region Public outputs

		[Browsable(false)]
		[XmlIgnore]
		public Series<double> LRValue
		{
			get { Update(); return regSeries; }
		}

		[Browsable(false)]
		[XmlIgnore]
		public Series<double> LRStdDev
		{
			get { Update(); return stdDevSeries; }
		}

		[Browsable(false)]
		[XmlIgnore]
		public Series<double> LRZScore
		{
			get { Update(); return zScoreSeries; }
		}

		/// <summary>Band value at regression + multiplier x SD (e.g. 2.0, -0.5). NaN when that bar has no valid value.</summary>
		public double GetBand(double multiplier, int barsAgo)
		{
			Update();
			if (!regSeries.IsValidDataPoint(barsAgo) || !stdDevSeries.IsValidDataPoint(barsAgo))
				return double.NaN;
			return regSeries[barsAgo] + multiplier * stdDevSeries[barsAgo];
		}

		#endregion

		#region Helpers for other scripts on the chart

		/// <summary>The regression and sigma this instance draws at an absolute bar index, read from the same
		/// buffer as OnRender (no update forced, so it can be called from the UI thread). False when that bar
		/// has no valid lines.</summary>
		public bool TryGetDrawnLine(int barIndex, out double reg, out double sd)
		{
			reg = double.NaN;
			sd = double.NaN;
			SeriesBuffer buf = buffer;
			if (buf == null || barIndex < 0 || barIndex >= buf.Reg.Length)
				return false;
			reg = buf.Reg[barIndex];
			sd = buf.Std[barIndex];
			return !double.IsNaN(reg) && !double.IsInfinity(reg) && !double.IsNaN(sd) && sd > 0.0;
		}

		/// <summary>Every line currently shown, in sigma from the regression (line price = reg + m x sd), sorted.</summary>
		public double[] VisibleLineMultipliers()
		{
			var mults = new SortedSet<double>();
			foreach (LineRef l in plotLines)
				mults.Add(Math.Round(l.Mult, 6));
			var result = new double[mults.Count];
			mults.CopyTo(result);
			return result;
		}

		#endregion

		#region Line definitions

		private LineStyle GetStyle(int styleId)
		{
			var s = new LineStyle();
			switch (styleId)
			{
				case LineReg:       s.Brush = RegressionColor; s.Width = RegressionWidth; s.Dash = RegressionDash; s.Opacity = RegressionOpacity; break;
				case LineWhole:     s.Brush = WholeColor;      s.Width = WholeWidth;      s.Dash = WholeDash;      s.Opacity = WholeOpacity;      break;
				case LineHalf:      s.Brush = HalfColor;       s.Width = HalfWidth;       s.Dash = HalfDash;       s.Opacity = HalfOpacity;       break;
				case LineQuarter:   s.Brush = QuarterColor;    s.Width = QuarterWidth;    s.Dash = QuarterDash;    s.Opacity = QuarterOpacity;    break;
				case LineEighth:    s.Brush = EighthColor;     s.Width = EighthWidth;     s.Dash = EighthDash;     s.Opacity = EighthOpacity;     break;
				case LineThird:     s.Brush = ThirdColor;      s.Width = ThirdWidth;      s.Dash = ThirdDash;      s.Opacity = ThirdOpacity;      break;
				case LineSixth:     s.Brush = SixthColor;      s.Width = SixthWidth;      s.Dash = SixthDash;      s.Opacity = SixthOpacity;      break;
				case LineTwelfth:   s.Brush = TwelfthColor;    s.Width = TwelfthWidth;    s.Dash = TwelfthDash;    s.Opacity = TwelfthOpacity;    break;
				case LineHighlight: s.Brush = HighlightColor;  s.Width = HighlightWidth;  s.Dash = HighlightDash;  s.Opacity = HighlightOpacity;  break;
			}
			return s;
		}

		private bool IsLineVisible(int styleId)
		{
			switch (styleId)
			{
				case LineReg:          return RegressionLineVisible;
				case LineWhole:        return WholeLineVisible;
				case LineHalf:         return HalfLineVisible;
				case LineQuarter:      return QuarterLineVisible;
				case LineEighth:       return EighthLineVisible;
				case LineThird:        return ThirdLineVisible;
				case LineSixth:        return SixthLineVisible;
				case LineTwelfth:      return TwelfthLineVisible;
				default:               return false;
			}
		}

		// Every currently visible line, in draw order (bottom -> top):
		// grid families finest first, 1/2, whole SD lines, regression.
		// Called once, in State.Configure (the result is plotLines).
		private List<LineRef> BuildVisibleLines()
		{
			int sdCount = (int)StdDevBands;
			bool up = BandSide != VwlrbV2BandSide.LowerOnly;
			bool lo = BandSide != VwlrbV2BandSide.UpperOnly;
			var list = new List<LineRef>();

			if (sdCount > 0)
			{
				int[] ids = LineGrid == VwlrbV2LineGrid.Both ? BothFamilyIds : LineGrid == VwlrbV2LineGrid.Thirds ? ThirdsFamilyIds : FourthsFamilyIds;
				int[] dens = LineGrid == VwlrbV2LineGrid.Both ? BothDenominators : LineGrid == VwlrbV2LineGrid.Thirds ? ThirdsDenominators : FourthsDenominators;

				for (int f = 0; f < ids.Length; f++)
				{
					if (!IsLineVisible(ids[f]))
						continue;
					int n = dens[f];
					for (int k = 1; k < n; k++)
					{
						if (OwnedByStrongerLine(k, n, dens))
							continue;
						for (int band = 0; band < sdCount; band++)
							AddPair(list, band + (double)k / n, ids[f], up, lo);
					}
				}

				if (HalfLineVisible)
					for (int band = 0; band < sdCount; band++)
						AddPair(list, band + 0.5, LineHalf, up, lo);

				if (WholeLineVisible)
					for (int s = 1; s <= sdCount; s++)
						AddPair(list, s, LineWhole, up, lo);
			}

			if (RegressionLineVisible)
				list.Add(new LineRef { Mult = 0.0, StyleId = LineReg, Key = "reg" });

			return list;
		}

		private static void AddPair(List<LineRef> list, double mult, int styleId, bool up, bool lo)
		{
			if (up)
				list.Add(new LineRef { Mult = mult, StyleId = styleId, Key = MultiplierToKey(mult) });
			if (lo)
				list.Add(new LineRef { Mult = -mult, StyleId = styleId, Key = MultiplierToKey(-mult) });
		}

		// True when k/n sits on the 1/2 line or on a coarser family of the same grid. Ownership is
		// fixed, so hiding a stronger line leaves a gap instead of handing its level down.
		private static bool OwnedByStrongerLine(int k, int n, int[] dens)
		{
			if ((2 * k) % n == 0)
				return true;
			foreach (int m in dens)
				if (m < n && (k * m) % n == 0)
					return true;
			return false;
		}

		// Plot name shown in the Data Box, e.g. "+1.25σ".
		private static string MultiplierToName(double mult)
		{
			return mult.ToString("+0.###;-0.###", System.Globalization.CultureInfo.InvariantCulture) + "σ";
		}

		private static string MultiplierToKey(double mult)
		{
			// Invariant so saved highlight keys survive regional-settings changes.
			return mult.ToString("F6", System.Globalization.CultureInfo.InvariantCulture);
		}

		#endregion

		#region Rendering

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			// Plots are data carriers only — base.OnRender is intentionally not called.
			SeriesBuffer buf = buffer;
			if (RenderTarget == null || ChartBars == null || Bars == null || buf == null)
				return;

			// Cached for the mouse hit-test
			cachedChartScale = chartScale;
			cachedChartControl = chartControl;

			if (ChartBars.FromIndex < 0 || ChartBars.ToIndex < 0)
				return;

			// Start one bar left of the view so lines reach the left edge.
			int first = Math.Max(0, ChartBars.FromIndex - 1);
			int last = Math.Min(ChartBars.ToIndex, Math.Min(Bars.Count - 1, buf.Size - 1));
			if (last < first)
				return;

			try
			{
				PresentationSource source = PresentationSource.FromVisual(chartControl);
				renderDpiScale = source != null && source.CompositionTarget != null
					? (float)source.CompositionTarget.TransformToDevice.M22
					: 1f;

				int count = last - first + 1;
				if (xsCache.Length < count)
				{
					int n = Math.Max(count, xsCache.Length * 2);
					xsCache = new float[n];
					yRegCache = new float[n];
					ySdCache = new float[n];
				}
				// On a linear scale y is affine in price, so every line's y at a bar is the regression's
				// y plus the multiplier times one sigma's pixel height. Logarithmic scales fall back to
				// GetYByValue per line.
				linearScale = chartScale.Properties.YAxisScalingType == YAxisScalingType.Linear;
				for (int i = 0; i < count; i++)
				{
					xsCache[i] = chartControl.GetXByBarIndex(ChartBars, first + i);
					if (!linearScale)
						continue;
					double rv = buf.Reg[first + i];
					double sd = buf.Std[first + i];
					if (double.IsNaN(rv) || double.IsNaN(sd))
					{
						yRegCache[i] = float.NaN;
						ySdCache[i] = float.NaN;
					}
					else
					{
						float y0 = chartScale.GetYByValue(rv);
						yRegCache[i] = y0;
						ySdCache[i] = chartScale.GetYByValue(rv + sd) - y0;
					}
				}

				// Measured bar spacing (used by the projection)
				renderBarSpacing = count > 1
					? (xsCache[count - 1] - xsCache[0]) / (count - 1)
					: (float)chartControl.Properties.BarDistance;

				// Colored candles over NinjaTrader's own, beneath the lines.
				if (ColorCandles)
					DrawCandles(chartControl, chartScale, first, last);

				// Normal lines first, highlighted lines on top.
				for (int pass = 0; pass < 2; pass++)
					foreach (LineRef line in plotLines)
					{
						bool hl = highlightedLines.Contains(line.Key);
						if (hl == (pass == 1))
							DrawLineRef(buf, chartScale, first, last, line, hl);
					}

				DrawAlertMarkers(buf, chartScale, first, last);
				DrawChartWarning(buf, first, last);
			}
			catch (Exception ex)
			{
				DisposeRenderTargetBrushes();
				if (DebugLogging)
					Print("VolWLinRegBandsV2 render error: " + ex.Message);
			}
		}

		// y of the line at multiplier 'mult' on bar i (first <= i <= last, valid bar).
		private float LineY(SeriesBuffer buf, ChartScale chartScale, int first, int i, double mult)
		{
			if (linearScale)
				return yRegCache[i - first] + (float)mult * ySdCache[i - first];
			return chartScale.GetYByValue(buf.Reg[i] + mult * buf.Std[i]);
		}

		private void DrawLineRef(SeriesBuffer buf, ChartScale chartScale, int first, int last, LineRef line, bool highlighted)
		{
			int styleId = highlighted ? LineHighlight : line.StyleId;
			LineStyle style = GetStyle(styleId);
			SharpDX.Direct2D1.Brush brush = GetDxBrush(styleId);
			if (style.Brush == null || brush == null)
				return;

			brush.Opacity = Math.Max(0f, Math.Min(1f, style.Opacity / 100f));
			StrokeStyle ss = GetStrokeStyle(styleId, style.Dash);
			// Dash/dot patterns need a minimum width of 2 to be visible
			float width = (ss != null && style.Width < 2) ? 2f : style.Width;

			using (SharpDX.Direct2D1.PathGeometry geo = BuildLineGeometry(buf, chartScale, first, last, line.Mult))
				if (geo != null)
					RenderTarget.DrawGeometry(geo, brush, width, ss);

			// One more bar to the right at the angle of the last drawn segment (previous bar -> forming
			// bar), measured in pixels so the visual angle is kept on any scale.
			if (ExtendLineAngle && last == Bars.Count - 1 && last >= 1)
			{
				double rv1 = buf.Reg[last], sd1 = buf.Std[last];
				double rv0 = buf.Reg[last - 1], sd0 = buf.Std[last - 1];
				if (!double.IsNaN(rv1) && !double.IsNaN(sd1) && !double.IsNaN(rv0) && !double.IsNaN(sd0))
				{
					float x1 = xsCache[last - first];
					float y1 = chartScale.GetYByValue(rv1 + line.Mult * sd1);
					float y0 = chartScale.GetYByValue(rv0 + line.Mult * sd0);
					RenderTarget.DrawLine(new Vector2(x1, y1), new Vector2(x1 + renderBarSpacing, y1 + (y1 - y0)), brush, width, ss);
				}
			}

			// Forward projection from the newest bar: current slope, SD held constant.
			if (ProjectionBars > 0 && last == Bars.Count - 1)
			{
				double rv = buf.Reg[last];
				double sd = buf.Std[last];
				double slope = buf.Slope[last];
				if (!double.IsNaN(rv) && !double.IsNaN(sd) && !double.IsNaN(slope))
				{
					float x0 = xsCache[last - first];
					float x1 = x0 + renderBarSpacing * ProjectionBars;
					float y0 = chartScale.GetYByValue(rv + line.Mult * sd);
					float y1 = chartScale.GetYByValue(rv + slope * ProjectionBars + line.Mult * sd);
					float baseOpacity = brush.Opacity;
					brush.Opacity = baseOpacity * ProjectionOpacity / 100f;
					RenderTarget.DrawLine(new Vector2(x0, y0), new Vector2(x1, y1), brush, width, ss);
					brush.Opacity = baseOpacity;
				}
			}
		}

		// A dot in the line's color just right of the newest visible bar on every armed line.
		private void DrawAlertMarkers(SeriesBuffer buf, ChartScale chartScale, int first, int last)
		{
			string[] keys = armedKeys;
			if (keys.Length == 0)
				return;

			int bar = -1;
			for (int i = last; i >= first; i--)
				if (!double.IsNaN(buf.Reg[i]) && !double.IsNaN(buf.Std[i]))
				{
					bar = i;
					break;
				}
			if (bar < 0)
				return;

			if (dxTextLight == null)
				dxTextLight = System.Windows.Media.Brushes.White.ToDxBrush(RenderTarget);

			float r = 5f * renderDpiScale;
			float x = Math.Min(xsCache[bar - first] + 14f * renderDpiScale, ChartPanel.X + ChartPanel.W - r - 2f);
			foreach (LineRef line in plotLines)
			{
				if (Array.IndexOf(keys, line.Key) < 0)
					continue;
				SharpDX.Direct2D1.Brush brush = GetDxBrush(line.StyleId);
				if (brush == null)
					continue;
				float keep = brush.Opacity;
				brush.Opacity = 1f;
				var dot = new Ellipse(new Vector2(x, LineY(buf, chartScale, first, bar, line.Mult)), r, r);
				RenderTarget.FillEllipse(dot, brush);
				RenderTarget.DrawEllipse(dot, dxTextLight, 1.5f * renderDpiScale);
				brush.Opacity = keep;
			}
		}

		// Paints each visible candle in its color exactly over NinjaTrader's candle, using the
		// chart's own candle geometry — bar width, outline width and wick width are read from
		// the data series' chart style every frame, so changing them is followed live.
		// Hollow Up Bars: an up bar (close above open) is an outline in its color with the
		// inside cleared to the chart background; down bars stay solid. Color Outlines & Wicks
		// off = NinjaTrader's own wicks stay visible.
		private void DrawCandles(ChartControl chartControl, ChartScale chartScale, int first, int last)
		{
			GradPoint[] grads = gradPoints;

			NinjaTrader.NinjaScript.ChartStyles.ChartStyle style = ChartBars.Properties.ChartStyle;
			float outlineW = style != null && style.Stroke != null ? Math.Max(1f, style.Stroke.Width) : 1f;
			float wickW = WickWidthOf(style);
			float barWidth = Math.Max(1f, (float)chartControl.GetBarPaintWidth(ChartBars));
			SharpDX.Direct2D1.Brush back = HollowUpBars ? ChartBackgroundBrush(chartControl) : null;

			int from = Math.Max(first, ChartBars.FromIndex);
			int to = last;
			// Crisp, full-strength candles: antialiasing smears a thin outline across two pixels at
			// half strength, which makes hollow bars look dim next to the wicks.
			SharpDX.Direct2D1.AntialiasMode oldAa = RenderTarget.AntialiasMode;
			RenderTarget.AntialiasMode = SharpDX.Direct2D1.AntialiasMode.Aliased;
			try
			{
				for (int i = from; i <= to; i++)
				{
					if (i >= grads.Length || !(grads[i].Sd > 0.0))
						continue;
					SharpDX.Direct2D1.Brush brush = GetCandleBrush(chartScale, grads[i], i);

					double open = Bars.GetOpen(i);
					double close = Bars.GetClose(i);
					float x = xsCache[i - first];
					float yOpen = chartScale.GetYByValue(open);
					float yClose = chartScale.GetYByValue(close);
					bool doji = Math.Abs(open - close) < 0.0000000001;
					bool hollow = back != null && close > open;
					// NinjaTrader's body rectangle; its outline is centered on this edge.
					var body = new SharpDX.RectangleF(x - barWidth / 2f + 0.5f, Math.Min(yOpen, yClose), barWidth - 1f, Math.Abs(yClose - yOpen));

					if (CandleColorOutlines)
					{
						// Wicks run from the body out (not through a hollow body), one pixel wider than
						// NinjaTrader's so its antialiased edge is covered.
						float yHigh = chartScale.GetYByValue(Bars.GetHigh(i));
						float yLow = chartScale.GetYByValue(Bars.GetLow(i));
						if (yHigh < body.Top)
							RenderTarget.DrawLine(new Vector2(x, yHigh - 0.5f), new Vector2(x, body.Top), brush, wickW + 1f);
						if (yLow > body.Bottom)
							RenderTarget.DrawLine(new Vector2(x, body.Bottom), new Vector2(x, yLow + 0.5f), brush, wickW + 1f);

						if (doji)
						{
							RenderTarget.DrawLine(new Vector2(body.Left - 0.5f, yClose), new Vector2(body.Right + 0.5f, yClose), brush, outlineW + 1f);
							continue;
						}
						float pad = outlineW / 2f + 0.5f;	// NinjaTrader's outline plus its antialiased edge
						var cover = new SharpDX.RectangleF(body.X - pad, body.Y - pad, body.Width + 2f * pad, body.Height + 2f * pad);
						if (hollow)
						{
							// Clear NinjaTrader's candle, then the hollow outline at the wick's thickness.
							RenderTarget.FillRectangle(cover, back);
							RenderTarget.DrawRectangle(body, brush, wickW);
						}
						else
							RenderTarget.FillRectangle(cover, brush);
					}
					else
					{
						if (doji)
							continue;
						var inner = new SharpDX.RectangleF(body.X + outlineW / 2f, body.Y + outlineW / 2f,
							Math.Max(1f, body.Width - outlineW), Math.Max(1f, body.Height - outlineW));
						if (hollow)
						{
							RenderTarget.FillRectangle(inner, back);
							RenderTarget.DrawRectangle(body, brush, wickW);
						}
						else
							RenderTarget.FillRectangle(inner, brush);
					}
				}
			}
			finally
			{
				RenderTarget.AntialiasMode = oldAa;
			}
			PruneCandleBrushes(from, to);
		}

		// The chart style's wick width: its "wick matches body" width when that option is on,
		// otherwise the Wick stroke. Read by reflection so a style without those options still works.
		private float WickWidthOf(NinjaTrader.NinjaScript.ChartStyles.ChartStyle style)
		{
			if (style == null)
				return 1f;
			try
			{
				if (style.GetType() != wickPropsType)
				{
					wickPropsType = style.GetType();
					wickMatchesBodyProp = wickPropsType.GetProperty("WickMatchesBody");
					wickWidthProp = wickPropsType.GetProperty("WickWidth");
				}
				if (wickMatchesBodyProp != null && wickWidthProp != null && (bool)wickMatchesBodyProp.GetValue(style))
					return Math.Max(1f, Convert.ToSingle(wickWidthProp.GetValue(style)));
			}
			catch
			{
				// fall back to the Wick stroke
			}
			return style.Stroke2 != null ? Math.Max(1f, style.Stroke2.Width) : 1f;
		}

		private SharpDX.Direct2D1.Brush ChartBackgroundBrush(ChartControl chartControl)
		{
			System.Windows.Media.Brush src = chartControl.Properties.ChartBackground;
			if (src == null)
				return null;
			if (dxChartBack == null || !ReferenceEquals(src, dxChartBackSource))
			{
				if (dxChartBack != null)
					dxChartBack.Dispose();
				dxChartBack = src.ToDxBrush(RenderTarget);
				dxChartBackSource = src;
			}
			return dxChartBack;
		}

		// One geometry per line (split at NaN gaps) so dash patterns run continuously
		// instead of restarting every bar. Returns null when nothing is drawable.
		private SharpDX.Direct2D1.PathGeometry BuildLineGeometry(SeriesBuffer buf, ChartScale chartScale, int first, int last, double mult)
		{
			SharpDX.Direct2D1.PathGeometry geo = null;
			SharpDX.Direct2D1.GeometrySink sink = null;
			bool inFigure = false;
			bool anySegment = false;

			for (int i = first; i <= last; i++)
			{
				double rv = buf.Reg[i];
				double sd = buf.Std[i];
				if (double.IsNaN(rv) || double.IsNaN(sd))
				{
					if (inFigure)
					{
						sink.EndFigure(FigureEnd.Open);
						inFigure = false;
					}
					continue;
				}

				var p = new Vector2(xsCache[i - first], LineY(buf, chartScale, first, i, mult));
				if (!inFigure)
				{
					if (geo == null)
					{
						geo = new SharpDX.Direct2D1.PathGeometry(NinjaTrader.Core.Globals.D2DFactory);
						sink = geo.Open();
					}
					sink.BeginFigure(p, FigureBegin.Hollow);
					inFigure = true;
				}
				else
				{
					sink.AddLine(p);
					anySegment = true;
				}
			}

			if (sink != null)
			{
				if (inFigure)
					sink.EndFigure(FigureEnd.Open);
				sink.Close();
				sink.Dispose();
			}

			if (!anySegment)
			{
				if (geo != null)
					geo.Dispose();
				return null;
			}
			return geo;
		}

		#endregion

		#region On-chart warning

		// Shown only while nothing at all is drawable in view — otherwise the UI box carries it.
		private void DrawChartWarning(SeriesBuffer buf, int first, int last)
		{
			string warning = chartWarning;
			if (string.IsNullOrEmpty(warning))
				return;
			for (int i = first; i <= last; i++)
				if (!double.IsNaN(buf.Reg[i]))
					return;

			if (dxWarnBack == null)
			{
				var wpf = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(230, 90, 25, 25));
				wpf.Freeze();
				dxWarnBack = wpf.ToDxBrush(RenderTarget);
			}
			if (dxTextLight == null)
				dxTextLight = System.Windows.Media.Brushes.White.ToDxBrush(RenderTarget);

			float maxWidth = Math.Max(100f, ChartPanel.W - 40f);
			using (var layout = new SharpDX.DirectWrite.TextLayout(NinjaTrader.Core.Globals.DirectWriteFactory,
				"VolWLinRegBands v" + Version + ": " + warning, GetTextFormat(), maxWidth, 200f))
			{
				var rect = new SharpDX.RectangleF(ChartPanel.X + 10f, ChartPanel.Y + 10f, layout.Metrics.Width + 12f, layout.Metrics.Height + 8f);
				RenderTarget.FillRoundedRectangle(new RoundedRectangle { Rect = rect, RadiusX = 3f, RadiusY = 3f }, dxWarnBack);
				RenderTarget.DrawTextLayout(new Vector2(rect.X + 6f, rect.Y + 4f), layout, dxTextLight);
			}
		}

		// 12pt in NinjaTrader UI units, scaled to device pixels.
		private SharpDX.DirectWrite.TextFormat GetTextFormat()
		{
			float size = 12f * renderDpiScale;
			if (labelFormat == null || labelFormatSize != size)
			{
				if (labelFormat != null)
					labelFormat.Dispose();
				labelFormat = new SharpDX.DirectWrite.TextFormat(NinjaTrader.Core.Globals.DirectWriteFactory, "Segoe UI",
					SharpDX.DirectWrite.FontWeight.SemiBold, SharpDX.DirectWrite.FontStyle.Normal, size);
				labelFormatSize = size;
			}
			return labelFormat;
		}

		private string FormatPrice(double value)
		{
			if (Instrument != null && Instrument.MasterInstrument != null)
				return Instrument.MasterInstrument.FormatPrice(Instrument.MasterInstrument.RoundToTickSize(value));
			return value.ToString("0.00");
		}

		#endregion

		#region Mouse: alert click + triple-click highlight (UI thread)

		private void OnChartMouseDown(object sender, MouseButtonEventArgs e)
		{
			try
			{
				if (!IsVisible)
					return;

				// Alert Click = one click with the chosen key held. Highlight = a plain triple-click,
				// so normal chart interaction (double-click opens Properties) is unaffected.
				ModifierKeys mods = System.Windows.Input.Keyboard.Modifiers;
				bool alertClick = e.ClickCount == 1 && AlertModifierHeld(mods);
				bool highlightClick = EnableHighlighting && e.ClickCount == 3 && mods == ModifierKeys.None;
				if (!alertClick && !highlightClick)
					return;

				SeriesBuffer buf = buffer;
				ChartScale chartScale = cachedChartScale;
				ChartControl chartControl = cachedChartControl;
				if (buf == null || chartScale == null || chartControl == null || ChartBars == null || ChartPanel == null)
					return;

				System.Windows.Point devPt = GetDevicePoint(e);
				float mouseX = (float)devPt.X;
				float mouseY = (float)devPt.Y;

				int first = ChartBars.FromIndex;
				int last = Math.Min(ChartBars.ToIndex, buf.Size - 1);
				if (first < 0 || last < first)
					return;

				// Bar under the click
				int barIdx = ChartBars.GetBarIdxByX(chartControl, (int)Math.Round(mouseX));
				if (barIdx < first)
					barIdx = first;
				if (barIdx > last)
					barIdx = last;

				double rv = buf.Reg[barIdx];
				double sd = buf.Std[barIdx];
				if (double.IsNaN(rv) || double.IsNaN(sd))
					return;

				// Same line table the renderer uses — every visible line is clickable.
				float threshold = 8f * Math.Max(1f, renderDpiScale);
				LineRef closest = null;
				float closestDist = float.MaxValue;
				foreach (LineRef line in plotLines)
				{
					float dist = Math.Abs(mouseY - chartScale.GetYByValue(rv + line.Mult * sd));
					if (dist < closestDist)
					{
						closestDist = dist;
						closest = line;
					}
				}
				if (closest == null || closestDist > threshold)
					return;

				if (alertClick)
					ToggleAlert(closest);
				else if (!highlightedLines.Remove(closest.Key))
					highlightedLines.Add(closest.Key);
				ForceRefresh();
				e.Handled = true;
			}
			catch (Exception ex)
			{
				if (DebugLogging)
					Print("VolWLinRegBandsV2 click error: " + ex.Message);
			}
		}

		// Mouse position in the same device-pixel, chart-control space the renderer uses
		// (GetXByBarIndex / GetYByValue), as NinjaTrader's own mouse code converts it.
		private System.Windows.Point GetDevicePoint(MouseEventArgs e)
		{
			System.Windows.Point pt = e.GetPosition(ChartControl);
			double dpiScaleX = 1.0, dpiScaleY = 1.0;
			PresentationSource source = PresentationSource.FromVisual(ChartControl);
			if (source != null && source.CompositionTarget != null)
			{
				dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
				dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
			}
			return new System.Windows.Point(pt.X * dpiScaleX, pt.Y * dpiScaleY);
		}

		#endregion

		#region DX resources

		private SharpDX.Direct2D1.Brush GetDxBrush(int styleId)
		{
			SharpDX.Direct2D1.Brush b = dxLineBrushes[styleId];
			if (b != null)
				return b;
			System.Windows.Media.Brush src = GetStyle(styleId).Brush;
			if (src == null)
				return null;
			b = src.ToDxBrush(RenderTarget);
			dxLineBrushes[styleId] = b;
			return b;
		}

		// Stroke styles are factory resources — cached and only rebuilt when the dash style changes.
		private StrokeStyle GetStrokeStyle(int styleId, DashStyleHelper dash)
		{
			if (strokeStyleBuilt[styleId] && strokeStyleKeys[styleId] == dash)
				return strokeStyles[styleId];

			if (strokeStyles[styleId] != null)
				strokeStyles[styleId].Dispose();
			strokeStyles[styleId] = CreateStrokeStyle(dash);
			strokeStyleKeys[styleId] = dash;
			strokeStyleBuilt[styleId] = true;
			return strokeStyles[styleId];
		}

		private static StrokeStyle CreateStrokeStyle(DashStyleHelper dashStyle)
		{
			SharpDX.Direct2D1.Factory factory = NinjaTrader.Core.Globals.D2DFactory;
			float[] pattern;
			switch (dashStyle)
			{
				case DashStyleHelper.Solid:
					return null;
				case DashStyleHelper.Dot:
					pattern = new float[] { 0f, 3f };
					break;
				case DashStyleHelper.DashDot:
					pattern = new float[] { 4f, 3f, 0f, 3f };
					break;
				case DashStyleHelper.DashDotDot:
					pattern = new float[] { 4f, 3f, 0f, 3f, 0f, 3f };
					break;
				default:
					return new StrokeStyle(factory, new StrokeStyleProperties { DashStyle = SharpDX.Direct2D1.DashStyle.Dash });
			}

			// Round-capped custom patterns so dots are visible at any width
			return new StrokeStyle(factory, new StrokeStyleProperties
			{
				DashStyle = SharpDX.Direct2D1.DashStyle.Custom,
				DashCap = CapStyle.Round,
				StartCap = CapStyle.Round,
				EndCap = CapStyle.Round
			}, pattern);
		}

		private void DisposeRenderTargetBrushes()
		{
			for (int i = 0; i < dxLineBrushes.Length; i++)
			{
				if (dxLineBrushes[i] != null)
					dxLineBrushes[i].Dispose();
				dxLineBrushes[i] = null;
			}
			if (dxTextLight != null) { dxTextLight.Dispose(); dxTextLight = null; }
			if (dxWarnBack != null) { dxWarnBack.Dispose(); dxWarnBack = null; }
			if (dxChartBack != null) { dxChartBack.Dispose(); dxChartBack = null; }
			dxChartBackSource = null;
			DisposeCandleBrushes();
		}

		private void DisposeAllDx()
		{
			DisposeRenderTargetBrushes();
			if (labelFormat != null)
			{
				labelFormat.Dispose();
				labelFormat = null;
				labelFormatSize = -1;
			}
			for (int i = 0; i < strokeStyles.Length; i++)
			{
				if (strokeStyles[i] != null)
					strokeStyles[i].Dispose();
				strokeStyles[i] = null;
				strokeStyleBuilt[i] = false;
			}
		}

		private static System.Windows.Media.SolidColorBrush FrozenBrush(byte r, byte g, byte b)
		{
			var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
			brush.Freeze();
			return brush;
		}

		// Plots only feed the price-scale markers, and NinjaTrader picks black marker text on a bright
		// box and white on a dark one. Darken the line color to a perceived brightness of at most 90
		// (YIQ, 0-255) so the text comes out white; the line itself keeps its own color.
		private static System.Windows.Media.Brush MarkerBrush(System.Windows.Media.Brush lineBrush)
		{
			var solid = lineBrush as System.Windows.Media.SolidColorBrush;
			if (solid == null)
				return lineBrush;
			System.Windows.Media.Color c = solid.Color;
			double brightness = (c.R * 299 + c.G * 587 + c.B * 114) / 1000.0;
			if (brightness <= 90.0)
				return lineBrush;
			double k = 90.0 / brightness;
			return FrozenBrush((byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k));
		}

		#endregion

		#region Properties — Regression

		// Only these core inputs are [NinjaScriptProperty] — keeps the generated
		// strategy/Market Analyzer signature short. Declared first so they lead it.

		[NinjaScriptProperty]
		[Display(Name = "Length Mode", Description = "What Length counts: calendar days, sessions, or bars.", Order = 1, GroupName = "Regression")]
		public VwlrbV2LengthUnit LengthMode { get; set; }

		[NinjaScriptProperty]
		[Range(1, 99999)]
		[Display(Name = "Length", Description = "How far back the regression looks, in the unit chosen by Length Mode (at least 2 bars). Each bar's window is sized from the data up to that bar, so the lines never move once drawn.", Order = 2, GroupName = "Regression")]
		public int Length { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Number of σ Bands", Description = "How many standard-deviation bands to draw on each side (±1σ up to ±5σ).", Order = 3, GroupName = "Regression")]
		public VwlrbV2BandCount StdDevBands { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Volume Weighted", Description = "Weight each bar by its volume when fitting the line.", Order = 5, GroupName = "Regression")]
		public bool VolumeWeighted { get; set; }

		// Always true (forced in Configure). Hidden; kept only because it is part of the generated
		// strategy / Market Analyzer signature below.
		[NinjaScriptProperty]
		[Browsable(false)]
		public bool NoLookAhead { get; set; }

		[Display(Name = "Bands Shown", Description = "Draw the bands above and below the line, or only one side.", Order = 4, GroupName = "Regression")]
		public VwlrbV2BandSide BandSide { get; set; }

		[Display(Name = "Volume-Weighted Band Width", Description = "With Volume Weighted on: measure the band width from volume-weighted residuals too (matches the fitted line). Off = unweighted residuals.", Order = 6, GroupName = "Regression")]
		public bool WeightedStdDev { get; set; }

		[Display(Name = "Allow Partial Window", Description = "When the chart doesn't have enough history for the full Length, draw from the first bar with a growing window instead of drawing nothing.", Order = 7, GroupName = "Regression")]
		public bool AllowPartialWindow { get; set; }

		#endregion

		#region Properties — Show Lines

		[Display(Name = "Grid", Description = "Which fraction families are drawn between the shared lines: Thirds (1/3, 1/6, 1/12), Fourths (1/4, 1/8), or Both. With Both, the five checkboxes below pick the families; a level two families share (1/4 = 3/12) is drawn once, by the coarser line.", Order = 1, GroupName = "Show Lines")]
		public VwlrbV2LineGrid LineGrid { get; set; }

		[Display(Name = "Regression", Order = 2, GroupName = "Show Lines")]
		public bool RegressionLineVisible { get; set; }

		[Display(Name = "Whole σ (±1, ±2…)", Order = 3, GroupName = "Show Lines")]
		public bool WholeLineVisible { get; set; }

		[Display(Name = "1/2 σ", Order = 4, GroupName = "Show Lines")]
		public bool HalfLineVisible { get; set; }

		[Display(Name = "1/3 σ  (Thirds grid)", Description = "1/3, 2/3 of each σ. Drawn when Grid is Thirds or Both.", Order = 5, GroupName = "Show Lines")]
		public bool ThirdLineVisible { get; set; }

		[Display(Name = "1/6 σ  (Thirds grid)", Description = "1/6, 5/6 of each σ. Drawn when Grid is Thirds or Both.", Order = 6, GroupName = "Show Lines")]
		public bool SixthLineVisible { get; set; }

		[Display(Name = "1/12 σ  (Thirds grid)", Description = "1/12, 3/12 (1/4), 5/12, 7/12, 9/12 (3/4), 11/12 of each σ. Drawn when Grid is Thirds or Both (with Both, 3/12 and 9/12 are the 1/4 line's).", Order = 7, GroupName = "Show Lines")]
		public bool TwelfthLineVisible { get; set; }

		[Display(Name = "1/4 σ  (Fourths grid)", Description = "1/4, 3/4 of each σ. Drawn when Grid is Fourths or Both.", Order = 8, GroupName = "Show Lines")]
		public bool QuarterLineVisible { get; set; }

		[Display(Name = "1/8 σ  (Fourths grid)", Description = "1/8, 3/8, 5/8, 7/8 of each σ. Drawn when Grid is Fourths or Both.", Order = 9, GroupName = "Show Lines")]
		public bool EighthLineVisible { get; set; }

		#endregion

		#region Properties — Line Styles

		// One block per line: a labeled divider row, then color, width, dash and opacity.

		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  Regression  ━━━━━━━━", Order = 1, GroupName = "Line Styles")]
		public string RegressionDivider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "Regression color", Order = 2, GroupName = "Line Styles")]
		public System.Windows.Media.Brush RegressionColor { get; set; }

		[Browsable(false)]
		public string RegressionColorSerialize
		{
			get { return Serialize.BrushToString(RegressionColor); }
			set { RegressionColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "Regression width", Order = 3, GroupName = "Line Styles")]
		public int RegressionWidth { get; set; }

		[Display(Name = "Regression dash", Order = 4, GroupName = "Line Styles")]
		public DashStyleHelper RegressionDash { get; set; }

		[Range(0, 100)]
		[Display(Name = "Regression opacity %", Order = 5, GroupName = "Line Styles")]
		public int RegressionOpacity { get; set; }

		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  Whole σ  ━━━━━━━━", Order = 6, GroupName = "Line Styles")]
		public string WholeDivider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "Whole σ color", Order = 7, GroupName = "Line Styles")]
		public System.Windows.Media.Brush WholeColor { get; set; }

		[Browsable(false)]
		public string WholeColorSerialize
		{
			get { return Serialize.BrushToString(WholeColor); }
			set { WholeColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "Whole σ width", Order = 8, GroupName = "Line Styles")]
		public int WholeWidth { get; set; }

		[Display(Name = "Whole σ dash", Order = 9, GroupName = "Line Styles")]
		public DashStyleHelper WholeDash { get; set; }

		[Range(0, 100)]
		[Display(Name = "Whole σ opacity %", Order = 10, GroupName = "Line Styles")]
		public int WholeOpacity { get; set; }

		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  1/2 σ  ━━━━━━━━", Order = 11, GroupName = "Line Styles")]
		public string HalfDivider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "1/2 σ color", Order = 12, GroupName = "Line Styles")]
		public System.Windows.Media.Brush HalfColor { get; set; }

		[Browsable(false)]
		public string HalfColorSerialize
		{
			get { return Serialize.BrushToString(HalfColor); }
			set { HalfColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "1/2 σ width", Order = 13, GroupName = "Line Styles")]
		public int HalfWidth { get; set; }

		[Display(Name = "1/2 σ dash", Order = 14, GroupName = "Line Styles")]
		public DashStyleHelper HalfDash { get; set; }

		[Range(0, 100)]
		[Display(Name = "1/2 σ opacity %", Order = 15, GroupName = "Line Styles")]
		public int HalfOpacity { get; set; }

		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  1/3 σ  ━━━━━━━━", Order = 16, GroupName = "Line Styles")]
		public string ThirdDivider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "1/3 σ color", Order = 17, GroupName = "Line Styles")]
		public System.Windows.Media.Brush ThirdColor { get; set; }

		[Browsable(false)]
		public string ThirdColorSerialize
		{
			get { return Serialize.BrushToString(ThirdColor); }
			set { ThirdColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "1/3 σ width", Order = 18, GroupName = "Line Styles")]
		public int ThirdWidth { get; set; }

		[Display(Name = "1/3 σ dash", Order = 19, GroupName = "Line Styles")]
		public DashStyleHelper ThirdDash { get; set; }

		[Range(0, 100)]
		[Display(Name = "1/3 σ opacity %", Order = 20, GroupName = "Line Styles")]
		public int ThirdOpacity { get; set; }

		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  1/6 σ  ━━━━━━━━", Order = 21, GroupName = "Line Styles")]
		public string SixthDivider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "1/6 σ color", Order = 22, GroupName = "Line Styles")]
		public System.Windows.Media.Brush SixthColor { get; set; }

		[Browsable(false)]
		public string SixthColorSerialize
		{
			get { return Serialize.BrushToString(SixthColor); }
			set { SixthColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "1/6 σ width", Order = 23, GroupName = "Line Styles")]
		public int SixthWidth { get; set; }

		[Display(Name = "1/6 σ dash", Order = 24, GroupName = "Line Styles")]
		public DashStyleHelper SixthDash { get; set; }

		[Range(0, 100)]
		[Display(Name = "1/6 σ opacity %", Order = 25, GroupName = "Line Styles")]
		public int SixthOpacity { get; set; }

		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  1/12 σ  ━━━━━━━━", Order = 26, GroupName = "Line Styles")]
		public string TwelfthDivider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "1/12 σ color", Order = 27, GroupName = "Line Styles")]
		public System.Windows.Media.Brush TwelfthColor { get; set; }

		[Browsable(false)]
		public string TwelfthColorSerialize
		{
			get { return Serialize.BrushToString(TwelfthColor); }
			set { TwelfthColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "1/12 σ width", Order = 28, GroupName = "Line Styles")]
		public int TwelfthWidth { get; set; }

		[Display(Name = "1/12 σ dash", Order = 29, GroupName = "Line Styles")]
		public DashStyleHelper TwelfthDash { get; set; }

		[Range(0, 100)]
		[Display(Name = "1/12 σ opacity %", Order = 30, GroupName = "Line Styles")]
		public int TwelfthOpacity { get; set; }

		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  1/4 σ  ━━━━━━━━", Order = 31, GroupName = "Line Styles")]
		public string QuarterDivider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "1/4 σ color", Order = 32, GroupName = "Line Styles")]
		public System.Windows.Media.Brush QuarterColor { get; set; }

		[Browsable(false)]
		public string QuarterColorSerialize
		{
			get { return Serialize.BrushToString(QuarterColor); }
			set { QuarterColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "1/4 σ width", Order = 33, GroupName = "Line Styles")]
		public int QuarterWidth { get; set; }

		[Display(Name = "1/4 σ dash", Order = 34, GroupName = "Line Styles")]
		public DashStyleHelper QuarterDash { get; set; }

		[Range(0, 100)]
		[Display(Name = "1/4 σ opacity %", Order = 35, GroupName = "Line Styles")]
		public int QuarterOpacity { get; set; }

		[ReadOnly(true)]
		[XmlIgnore]
		[Display(Name = "━━━━━━━━  1/8 σ  ━━━━━━━━", Order = 36, GroupName = "Line Styles")]
		public string EighthDivider { get { return string.Empty; } set { } }

		[XmlIgnore]
		[Display(Name = "1/8 σ color", Order = 37, GroupName = "Line Styles")]
		public System.Windows.Media.Brush EighthColor { get; set; }

		[Browsable(false)]
		public string EighthColorSerialize
		{
			get { return Serialize.BrushToString(EighthColor); }
			set { EighthColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "1/8 σ width", Order = 38, GroupName = "Line Styles")]
		public int EighthWidth { get; set; }

		[Display(Name = "1/8 σ dash", Order = 39, GroupName = "Line Styles")]
		public DashStyleHelper EighthDash { get; set; }

		[Range(0, 100)]
		[Display(Name = "1/8 σ opacity %", Order = 40, GroupName = "Line Styles")]
		public int EighthOpacity { get; set; }

		#endregion

		#region Properties — Candle Colors

		[Display(Name = "Color Candles", Description = "Color every price on each candle by where it sits between a hidden regression (middle color) and +/- N sigma (full above / below color).", Order = 1, GroupName = "Candle Colors")]
		public bool ColorCandles { get; set; }

		[Range(1, 3650)]
		[Display(Name = "Regression Length (sessions)", Description = "Length of the hidden regression the colors are measured from, in trading sessions (the average bars per session x this). It is not drawn and is independent of the Regression settings above: always volume weighted, with one bar count for the whole chart counted back from the newest bar. Bars only color once this much history is loaded.", Order = 2, GroupName = "Candle Colors")]
		public int GradientDays { get; set; }

		[Range(0.25, 20.0)]
		[Display(Name = "Full Color at (σ)", Description = "How many standard deviations from the hidden regression reach the full above / below color. Beyond it stays full color.", Order = 3, GroupName = "Candle Colors")]
		public double GradientStdDevs { get; set; }

		[XmlIgnore]
		[Display(Name = "Middle Color", Description = "The color at the hidden regression line (0%).", Order = 4, GroupName = "Candle Colors")]
		public System.Windows.Media.Brush GradientMidBrush { get; set; }

		[Browsable(false)]
		public string GradientMidBrushSerialize
		{
			get { return Serialize.BrushToString(GradientMidBrush); }
			set { GradientMidBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Above Color", Description = "The full color at +N σ (100% above the regression).", Order = 5, GroupName = "Candle Colors")]
		public System.Windows.Media.Brush GradientUpBrush { get; set; }

		[Browsable(false)]
		public string GradientUpBrushSerialize
		{
			get { return Serialize.BrushToString(GradientUpBrush); }
			set { GradientUpBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Below Color", Description = "The full color at -N σ (100% below the regression).", Order = 6, GroupName = "Candle Colors")]
		public System.Windows.Media.Brush GradientDownBrush { get; set; }

		[Browsable(false)]
		public string GradientDownBrushSerialize
		{
			get { return Serialize.BrushToString(GradientDownBrush); }
			set { GradientDownBrush = Serialize.StringToBrush(value); }
		}

		[Display(Name = "Hollow Up Bars", Description = "Up bars (close above open) are drawn as an outline in their color and down bars solid, so a bar's direction shows whatever its color.", Order = 7, GroupName = "Candle Colors")]
		public bool HollowUpBars { get; set; }

		[Display(Name = "Color Outlines & Wicks", Description = "Color the candle outlines and wicks too (off = only the bodies).", Order = 8, GroupName = "Candle Colors")]
		public bool CandleColorOutlines { get; set; }

		#endregion

		#region Properties — Alerts

		[Display(Name = "Alert Click", Description = "Hold this key and left-click a line to arm an alert on it; click it again to disarm. Armed lines show a dot in their color at their right end and are saved with the workspace. Plain clicks are untouched, so Chart Trader order entry is unaffected.", Order = 1, GroupName = "Alerts")]
		public VwlrbV2ClickModifier AlertClick { get; set; }

		[Display(Name = "Disarm After Firing", Description = "On: an armed line fires once, then disarms itself. Off: it stays armed and fires on every cross (Rearm Seconds apart at most).", Order = 2, GroupName = "Alerts")]
		public bool AlertOneShot { get; set; }

		[Range(0, 1000)]
		[Display(Name = "Approach Ticks", Description = "0 = fire when price crosses the line. N = also fire when price first comes within N ticks of the line.", Order = 3, GroupName = "Alerts")]
		public int AlertApproachTicks { get; set; }

		[Display(Name = "Sound File", Description = "File name in NinjaTrader's sounds folder (e.g. Alert2.wav) or a full path. Blank = silent. Alerts also show in NinjaTrader's Alerts Log window.", Order = 4, GroupName = "Alerts")]
		public string AlertSound { get; set; }

		[Range(0, 86400)]
		[Display(Name = "Rearm Seconds", Description = "Minimum seconds before the same line can alert again.", Order = 5, GroupName = "Alerts")]
		public int AlertRearmSeconds { get; set; }

		// Persists the armed lines with the workspace / template.
		[Browsable(false)]
		public string AlertLinesSerialize
		{
			get
			{
				lock (alertLock)
					return string.Join("|", armedLines.Keys);
			}
			set
			{
				lock (alertLock)
				{
					armedLines.Clear();
					if (!string.IsNullOrEmpty(value))
						foreach (string key in value.Split('|'))
						{
							double mult;
							if (key == "reg")
								mult = 0.0;
							else if (!double.TryParse(key, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out mult))
								continue;
							armedLines[key] = new ArmedLine { Key = key, Mult = mult };
						}
					RebuildArmedKeys();
				}
			}
		}

		#endregion


		#region Properties — Highlight

		[Display(Name = "Enable Highlighting", Description = "Triple-click a line to toggle its highlight. Highlights are saved with the workspace.", Order = 1, GroupName = "Highlight")]
		public bool EnableHighlighting { get; set; }

		[XmlIgnore]
		[Display(Name = "Highlight Color", Order = 2, GroupName = "Highlight")]
		public System.Windows.Media.Brush HighlightColor { get; set; }

		[Browsable(false)]
		public string HighlightColorSerialize
		{
			get { return Serialize.BrushToString(HighlightColor); }
			set { HighlightColor = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "Highlight Width", Order = 3, GroupName = "Highlight")]
		public int HighlightWidth { get; set; }

		[Display(Name = "Highlight Dash", Order = 4, GroupName = "Highlight")]
		public DashStyleHelper HighlightDash { get; set; }

		[Range(0, 100)]
		[Display(Name = "Highlight Opacity %", Order = 5, GroupName = "Highlight")]
		public int HighlightOpacity { get; set; }

		// Persists the highlighted set with the workspace / template.
		[Browsable(false)]
		public string HighlightedLinesSerialize
		{
			get { return string.Join("|", highlightedLines); }
			set
			{
				highlightedLines.Clear();
				if (string.IsNullOrEmpty(value))
					return;
				foreach (string key in value.Split('|'))
					if (key.Length > 0)
						highlightedLines.Add(key);
			}
		}

		#endregion

		#region Properties — Legacy (pre-v2.19 line styles, hidden; migrated in Configure)

		[Browsable(false)] public Stroke RegressionLineStroke { get; set; }
		[Browsable(false)] public Stroke WholeLineStroke { get; set; }
		[Browsable(false)] public Stroke HalfLineStroke { get; set; }
		[Browsable(false)] public Stroke QuarterLineStroke { get; set; }
		[Browsable(false)] public Stroke EighthLineStroke { get; set; }
		[Browsable(false)] public Stroke ThirdLineStroke { get; set; }
		[Browsable(false)] public Stroke SixthLineStroke { get; set; }
		[Browsable(false)] public Stroke TwelfthLineStroke { get; set; }
		[Browsable(false)] public Stroke HighlightStroke { get; set; }

		#endregion

		#region Properties — Length Box & Projection

		[Display(Name = "Show Length Box", Description = "On-chart box for changing Length live, with bar count, history warning and z-score.", Order = 1, GroupName = "Length Box & Projection")]
		public bool ShowUiBox { get; set; }

		[Display(Name = "Box Corner", Order = 2, GroupName = "Length Box & Projection")]
		public VwlrbV2UiCorner UiCorner { get; set; }

		[Range(0, 3000)]
		[Display(Name = "Box Offset X (px)", Description = "Distance from the chosen corner. Use different offsets to stack several copies of the indicator.", Order = 3, GroupName = "Length Box & Projection")]
		public int UiOffsetX { get; set; }

		[Range(0, 3000)]
		[Display(Name = "Box Offset Y (px)", Order = 4, GroupName = "Length Box & Projection")]
		public int UiOffsetY { get; set; }

		[Range(1, 9999)]
		[Display(Name = "Box +/- Step", Description = "How much the box's + and - buttons change Length.", Order = 5, GroupName = "Length Box & Projection")]
		public int IncrementValue { get; set; }

		[Range(0, 5000)]
		[Display(Name = "Projection Bars", Description = "Extend the regression and every visible band this many bars to the right at the current slope (σ held constant). 0 = off.", Order = 6, GroupName = "Length Box & Projection")]
		public int ProjectionBars { get; set; }

		[Range(0, 100)]
		[Display(Name = "Projection Opacity %", Description = "How strong the projected lines are, relative to each line's own opacity.", Order = 7, GroupName = "Length Box & Projection")]
		public int ProjectionOpacity { get; set; }

		[Display(Name = "Extend 1 Bar at Line Angle", Description = "Continue every visible line one bar past the forming bar at the angle of its last drawn segment (previous bar to forming bar), in the line's own style. Follows the line as drawn, unlike Projection Bars, which uses the regression slope.", Order = 8, GroupName = "Length Box & Projection")]
		public bool ExtendLineAngle { get; set; }

		#endregion

		#region Properties — Recording

		[Display(Name = "Record Lines", Description = "Offline study export, not needed for trading. Once history has loaded, writes every closed bar with this instance's lines (regression and sigma) to Documents\\NinjaTrader 8\\LineStudy, plus a meta file with the settings and the visible lines, for the Python line-study scripts. Reload (F5) to record again.", Order = 1, GroupName = "Recording")]
		public bool RecordLines { get; set; }

		[Display(Name = "Extra File Tag", Description = "Optional text added to the file names. Instrument, bar period and RTH/ETH are added automatically.", Order = 2, GroupName = "Recording")]
		public string RecordTag { get; set; }

		#endregion

		#region Properties — Debug

		[Display(Name = "Debug Logging", Description = "Print render and click errors to the Output window.", Order = 1, GroupName = "Debug")]
		public bool DebugLogging { get; set; }

		#endregion
	}
}

// Prefixed so they can't collide with v1 (LengthUnit, SdBandCount, BandVisibility) or
// any third-party script. They live in the parent namespace as NinjaTrader requires.
namespace NinjaTrader.NinjaScript.Indicators
{
	public enum VwlrbV2LengthUnit
	{
		CalendarDays = 0,
		Sessions = 1,
		Bars = 2
	}

	public enum VwlrbV2BandCount
	{
		None = 0,
		One = 1,
		Two = 2,
		Three = 3,
		Four = 4,
		Five = 5
	}

	public enum VwlrbV2BandSide
	{
		Both = 0,
		UpperOnly = 1,
		LowerOnly = 2
	}

	public enum VwlrbV2LineGrid
	{
		Fourths = 0,
		Thirds = 1,
		Both = 2
	}

	public enum VwlrbV2UiCorner
	{
		BottomLeft = 0,
		TopLeft = 1,
		BottomRight = 2,
		TopRight = 3
	}

	public enum VwlrbV2ClickModifier
	{
		Ctrl = 0,
		Shift = 1,
		Alt = 2,
		CtrlShift = 3
	}
}


#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private Evan.VolWLinRegBandsV2[] cacheVolWLinRegBandsV2;
		public Evan.VolWLinRegBandsV2 VolWLinRegBandsV2(VwlrbV2LengthUnit lengthMode, int length, VwlrbV2BandCount stdDevBands, bool volumeWeighted, bool noLookAhead)
		{
			return VolWLinRegBandsV2(Input, lengthMode, length, stdDevBands, volumeWeighted, noLookAhead);
		}

		public Evan.VolWLinRegBandsV2 VolWLinRegBandsV2(ISeries<double> input, VwlrbV2LengthUnit lengthMode, int length, VwlrbV2BandCount stdDevBands, bool volumeWeighted, bool noLookAhead)
		{
			if (cacheVolWLinRegBandsV2 != null)
				for (int idx = 0; idx < cacheVolWLinRegBandsV2.Length; idx++)
					if (cacheVolWLinRegBandsV2[idx] != null && cacheVolWLinRegBandsV2[idx].LengthMode == lengthMode && cacheVolWLinRegBandsV2[idx].Length == length && cacheVolWLinRegBandsV2[idx].StdDevBands == stdDevBands && cacheVolWLinRegBandsV2[idx].VolumeWeighted == volumeWeighted && cacheVolWLinRegBandsV2[idx].NoLookAhead == noLookAhead && cacheVolWLinRegBandsV2[idx].EqualsInput(input))
						return cacheVolWLinRegBandsV2[idx];
			return CacheIndicator<Evan.VolWLinRegBandsV2>(new Evan.VolWLinRegBandsV2(){ LengthMode = lengthMode, Length = length, StdDevBands = stdDevBands, VolumeWeighted = volumeWeighted, NoLookAhead = noLookAhead }, input, ref cacheVolWLinRegBandsV2);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.Evan.VolWLinRegBandsV2 VolWLinRegBandsV2(VwlrbV2LengthUnit lengthMode, int length, VwlrbV2BandCount stdDevBands, bool volumeWeighted, bool noLookAhead)
		{
			return indicator.VolWLinRegBandsV2(Input, lengthMode, length, stdDevBands, volumeWeighted, noLookAhead);
		}

		public Indicators.Evan.VolWLinRegBandsV2 VolWLinRegBandsV2(ISeries<double> input , VwlrbV2LengthUnit lengthMode, int length, VwlrbV2BandCount stdDevBands, bool volumeWeighted, bool noLookAhead)
		{
			return indicator.VolWLinRegBandsV2(input, lengthMode, length, stdDevBands, volumeWeighted, noLookAhead);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.Evan.VolWLinRegBandsV2 VolWLinRegBandsV2(VwlrbV2LengthUnit lengthMode, int length, VwlrbV2BandCount stdDevBands, bool volumeWeighted, bool noLookAhead)
		{
			return indicator.VolWLinRegBandsV2(Input, lengthMode, length, stdDevBands, volumeWeighted, noLookAhead);
		}

		public Indicators.Evan.VolWLinRegBandsV2 VolWLinRegBandsV2(ISeries<double> input , VwlrbV2LengthUnit lengthMode, int length, VwlrbV2BandCount stdDevBands, bool volumeWeighted, bool noLookAhead)
		{
			return indicator.VolWLinRegBandsV2(input, lengthMode, length, stdDevBands, volumeWeighted, noLookAhead);
		}
	}
}

#endregion
